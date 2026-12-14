using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Picmap.Live
{
    /// <summary>One entry of a Redis stream: its fields as raw bytes (text ones are read with Str / Num).</summary>
    public class LiveEntry
    {
        public string stream, id;
        public readonly Dictionary<string, byte[]> fields = new Dictionary<string, byte[]>();
        public bool history;                   // read back for a past range, not as it came
        public bool catchUp;                   // read back on connecting: came before this display was there
        public double catchUpNewest = double.NaN; // a caught-up entry's stream: the newest t0 of what was read back of it

        public bool Has(string k) { return fields.ContainsKey(k); }
        public byte[] Bytes(string k) { byte[] b; return fields.TryGetValue(k, out b) ? b : null; }
        public string Str(string k, string or = "") { byte[] b; return fields.TryGetValue(k, out b) && b != null ? Encoding.UTF8.GetString(b) : or; }
        public double Num(string k, double or = 0)
        {
            string s = Str(k, null);
            double v;
            return s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : or;
        }
        /// <summary>The entry id's milliseconds (Redis's own: wall-clock time).</summary>
        public long Ms { get { int dash = id.IndexOf('-'); long v; return long.TryParse(dash > 0 ? id.Substring(0, dash) : id, out v) ? v : 0; } }
    }

    /// <summary>A reply the server sent as an error.</summary>
    public class RespError : Exception { public RespError(string m) : base(m) { } }

    /// <summary>
    /// A Redis client small enough to need no package: RESP2 over a TCP socket. One socket reads the
    /// streams on a thread of its own (XREAD BLOCK) into a queue for Unity's thread; another answers
    /// the display's own questions (GET, XRANGE, XADD) on background tasks. A lost connection is made
    /// again every few seconds. The password is sent and never kept anywhere else.
    /// </summary>
    public class LiveRedis : IDisposable
    {
        public enum State { Off, Connecting, Open, Waiting }

        public State Now { get; private set; }
        public string Problem { get; private set; } = "";
        public long Received { get; private set; }
        public int Connections { get; private set; }
        /// <summary>live:meta as last read (null before the first connection).</summary>
        public Dictionary<string, string> Meta { get; private set; }
        /// <summary>The source's `picmap:manifest` (raw fields), read with live:meta; empty when it has none.</summary>
        public Dictionary<string, string> Manifest { get; private set; } = new Dictionary<string, string>();

        public int CatchUpSeconds = 600;        // strain and bands read back on connecting
        public int CatchUpPictures = 32;        // cwt tiles read back
        public int CatchUpTriggers = UsualTriggers;
        /// <summary>Triggers read back on connecting: as a rule the last minutes' (`UsualTriggers`); every one the
        /// source still holds when the whole session is kept (`SessionTriggers`, as many as the built-in test
        /// stream keeps).</summary>
        public const int UsualTriggers = 500, SessionTriggers = 100000;

        readonly ConcurrentQueue<LiveEntry> inbox = new ConcurrentQueue<LiveEntry>();
        // each connection's number: what a stopped one still reads is dropped, not mixed with the next source's
        readonly object inboxLock = new object();
        int session;
        CancellationTokenSource stop;
        string host, password;
        int port;
        Resp reader;
        readonly object cmdLock = new object();
        Resp cmd;

        public void Start(string host, int port, string password)
        {
            Stop();
            this.host = host; this.port = port; this.password = password;
            stop = new CancellationTokenSource();
            CancellationToken token = stop.Token;
            int mine;
            lock (inboxLock) mine = session;
            Task.Run(() => Run(token, mine));
        }

        bool metaDue;
        /// <summary>live:meta read again at the next turn of the reading loop (within a second).</summary>
        public void RefreshMeta() { metaDue = true; }

        public void Stop()
        {
            if (stop != null) { stop.Cancel(); stop.Dispose(); stop = null; }
            Resp r = reader; reader = null;
            if (r != null) r.Dispose();                       // the blocking read ends with the socket
            lock (cmdLock) { if (cmd != null) { cmd.Dispose(); cmd = null; } }
            lock (inboxLock) { session++; while (inbox.TryDequeue(out _)) { } }
            Now = State.Off;
        }

        public void Dispose() { Stop(); }

        public bool TryNext(out LiveEntry e) { return inbox.TryDequeue(out e); }
        public int Waiting { get { return inbox.Count; } }

        // -- the streams, read on their own thread ----------------------------------------------
        // an entry into the inbox, if its connection is still the current one
        void Put(LiveEntry e, int mine) { lock (inboxLock) if (mine == session) inbox.Enqueue(e); }

        async Task Run(CancellationToken token, int mine)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Now = State.Connecting;
                    using (Resp r = Open())
                    {
                        reader = r;
                        Now = State.Open;
                        Problem = "";
                        Received = 0;
                        Connections++;
                        Meta = ReadMeta(r);
                        Manifest = ReadHash(r, "picmap:manifest");
                        Dictionary<string, string> last = CatchUp(r, mine);
                        double metaAt = Clock();
                        while (!token.IsCancellationRequested)
                        {
                            List<string> args = new List<string> { "XREAD", "BLOCK", "1000", "STREAMS" };
                            args.AddRange(last.Keys);
                            foreach (string k in last.Keys) args.Add(last[k]);
                            object reply = r.Call(args.ToArray());
                            Received = r.Received;
                            foreach (LiveEntry e in Entries(reply, null)) { Put(e, mine); last[e.stream] = e.id; }
                            if (metaDue || Clock() - metaAt > 10.0)
                            {
                                metaDue = false;
                                // new detectors, a refit: live:meta again, and their streams followed too
                                metaAt = Clock();
                                Meta = ReadMeta(r);
                                Manifest = ReadHash(r, "picmap:manifest");
                                foreach (string s in Streams(Meta, Manifest)) if (!last.ContainsKey(s)) last[s] = "$";
                            }
                        }
                    }
                }
                catch (Exception e) { if (!token.IsCancellationRequested) Problem = Short(e); }
                reader = null;
                if (token.IsCancellationRequested) break;
                Now = State.Waiting;
                try { await Task.Delay(2000, token); } catch (OperationCanceledException) { break; }
            }
            Now = State.Off;
        }

        static double Clock() { return DateTime.UtcNow.Ticks / 1e7; }

        // what went wrong, in a few words; a name a DevShare session gives (.test, .local, .localhost) that
        // does not resolve most likely means that session is not joined, or has ended
        string Short(Exception e)
        {
            string m = e.Message;
            if (e is SocketException se)
            {
                string h = host ?? "";
                bool shared = h.EndsWith(".test") || h.EndsWith(".local") || h.EndsWith(".localhost");
                switch (se.SocketErrorCode)
                {
                    case SocketError.HostNotFound:
                    case SocketError.NoData:
                    case SocketError.TryAgain:
                        m = "no computer named " + h + (shared ? ": not joined to the DevShare session, or it has ended?" : ""); break;
                    case SocketError.ConnectionRefused:
                        m = "nothing listening at " + h + ":" + port + (shared ? " (is the service running on the sharing computer?)" : ""); break;
                    case SocketError.TimedOut:
                        m = "no answer from " + h + ":" + port; break;
                    default:
                        m = "no server at " + h + ":" + port; break;
                }
            }
            return m.Length > 160 ? m.Substring(0, 160) : m;
        }

        Resp Open()
        {
            Resp r = new Resp(host, port);
            if (!string.IsNullOrEmpty(password))
            {
                object ok = r.Call("AUTH", password);
                if (ok is RespError) { r.Dispose(); throw new RespError("the server refused the password"); }
            }
            return r;
        }

        static Dictionary<string, string> ReadMeta(Resp r) { return ReadHash(r, "live:meta"); }

        static Dictionary<string, string> ReadHash(Resp r, string key)
        {
            Dictionary<string, string> m = new Dictionary<string, string>();
            List<object> flat = r.Call("HGETALL", key) as List<object>;
            if (flat != null)
                for (int i = 0; i + 1 < flat.Count; i += 2) m[Text(flat[i])] = Text(flat[i + 1]);
            return m;
        }

        // the streams followed: the producer layout's (triggers, events, each detector's strain, bands, cwt), and
        // what the manifest declares besides: reference pictures and flags
        static IEnumerable<string> Streams(Dictionary<string, string> meta, Dictionary<string, string> manifest)
        {
            var given = new HashSet<string> { "triggers", "events" };
            string ifos;
            if (meta != null && meta.TryGetValue("ifos", out ifos) && LiveJson.Parse(ifos) is List<object> l)
                foreach (object o in l) { given.Add("strain:" + o); given.Add("bands:" + o); given.Add("cwt:" + o); }
            foreach (string s in given) yield return s;
            LiveManifest m = LiveManifest.From(manifest);
            foreach (string s in m.Names)
                if (!given.Contains(s) && (m.Kind(s) == "reference" || m.Kind(s) == "flags" || m.Kind(s) == "scalar" || m.Kind(s) == "spectrum")) yield return s;
        }

        // the last minutes of each stream, oldest first; the id to read on from, per stream. The strain streams first:
        // a source that began again is seen on their first second (PicmapLive.Take), and what was kept is let go then,
        // before the new run's triggers come in, not after them.
        Dictionary<string, string> CatchUp(Resp r, int mine)
        {
            Dictionary<string, string> last = new Dictionary<string, string>();
            LiveManifest m = LiveManifest.From(Manifest);
            List<string> streams = new List<string>(), rest = new List<string>();
            foreach (string s in Streams(Meta, Manifest)) (s.StartsWith("strain:") ? streams : rest).Add(s);
            streams.AddRange(rest);
            foreach (string s in streams)
            {
                int count = s == "events" ? 64 : s == "triggers" ? CatchUpTriggers : s.StartsWith("cwt:") || m.Kind(s) == "reference" ? CatchUpPictures : CatchUpSeconds;
                last[s] = "$";
                if (count == 0) continue;
                List<LiveEntry> got = new List<LiveEntry>(RangeEntries(r.Call("XREVRANGE", s, "+", "-", "COUNT", count.ToString()), s));
                got.Reverse();
                double newest = got.Count > 0 ? got[got.Count - 1].Num("t0", double.NaN) : double.NaN;
                foreach (LiveEntry e in got) { e.catchUp = true; e.catchUpNewest = newest; Put(e, mine); }
                if (got.Count > 0) last[s] = got[got.Count - 1].id;
            }
            return last;
        }

        // -- the display's own questions, on background tasks over a second socket -------------------
        object Command(params string[] args)
        {
            lock (cmdLock)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (cmd == null) cmd = Open();
                        return cmd.Call(args);
                    }
                    catch (Exception)
                    {
                        if (cmd != null) { cmd.Dispose(); cmd = null; }
                        if (attempt == 1) throw;
                    }
                }
                return null;
            }
        }

        /// <summary>GET key: the bytes, or null when there is no such key (done runs on a background thread).</summary>
        public void Get(string key, Action<byte[]> done)
        {
            Task.Run(() =>
            {
                byte[] b = null;
                try { b = Command("GET", key) as byte[]; } catch (Exception e) { Problem = Short(e); }
                done(b);
            });
        }

        /// <summary>HGETALL key: its fields as raw bytes (empty when there is no such hash).</summary>
        public void HGetAll(string key, Action<Dictionary<string, byte[]>> done)
        {
            Task.Run(() =>
            {
                Dictionary<string, byte[]> h = new Dictionary<string, byte[]>();
                try
                {
                    List<object> flat = Command("HGETALL", key) as List<object>;
                    if (flat != null) for (int i = 0; i + 1 < flat.Count; i += 2) h[Text(flat[i])] = flat[i + 1] as byte[];
                }
                catch (Exception e) { Problem = Short(e); }
                done(h);
            });
        }

        /// <summary>ZRANGEBYSCORE key min max: the members (text) scored between min and max, in order.</summary>
        public void ZRangeByScore(string key, double min, double max, Action<List<string>> done)
        {
            Task.Run(() =>
            {
                List<string> got = new List<string>();
                try
                {
                    List<object> l = Command("ZRANGEBYSCORE", key, min.ToString("R", CultureInfo.InvariantCulture), max.ToString("R", CultureInfo.InvariantCulture)) as List<object>;
                    if (l != null) foreach (object o in l) got.Add(Text(o));
                }
                catch (Exception e) { Problem = Short(e); }
                done(got);
            });
        }

        /// <summary>XADD stream fields (fire and forget).</summary>
        public void XAdd(string stream, Dictionary<string, string> fields)
        {
            List<string> args = new List<string> { "XADD", stream, "*" };
            foreach (var p in fields) { args.Add(p.Key); args.Add(p.Value); }
            Task.Run(() => { try { Command(args.ToArray()); } catch (Exception e) { Problem = Short(e); } });
        }

        /// <summary>The entries of a stream between two ids (or "-" / "+"), oldest first, marked as history.</summary>
        public void XRange(string stream, string from, string to, int count, Action<List<LiveEntry>> done)
        {
            Task.Run(() =>
            {
                List<LiveEntry> got = new List<LiveEntry>();
                try
                {
                    foreach (LiveEntry e in RangeEntries(Command("XRANGE", stream, from, to, "COUNT", count.ToString()), stream)) { e.history = true; got.Add(e); }
                }
                catch (Exception e) { Problem = Short(e); }
                done(got);
            });
        }

        /// <summary>The newest `count` entries of a stream, oldest first.</summary>
        public void XRevRange(string stream, int count, Action<List<LiveEntry>> done)
        {
            Task.Run(() =>
            {
                List<LiveEntry> got = new List<LiveEntry>();
                try { got.AddRange(RangeEntries(Command("XREVRANGE", stream, "+", "-", "COUNT", count.ToString()), stream)); got.Reverse(); }
                catch (Exception e) { Problem = Short(e); }
                done(got);
            });
        }

        // -- replies into entries --------------------------------------------------------------------
        static string Text(object o) { return o is byte[] b ? Encoding.UTF8.GetString(b) : o == null ? "" : o.ToString(); }

        // XREAD: [[stream, [[id, [k, v, ...]], ...]], ...]
        static IEnumerable<LiveEntry> Entries(object reply, string unused)
        {
            List<object> streams = reply as List<object>;
            if (streams == null) yield break;
            foreach (object so in streams)
            {
                List<object> pair = so as List<object>;
                if (pair == null || pair.Count < 2) continue;
                string stream = Text(pair[0]);
                foreach (LiveEntry e in RangeEntries(pair[1], stream)) yield return e;
            }
        }

        // XRANGE: [[id, [k, v, ...]], ...]
        static IEnumerable<LiveEntry> RangeEntries(object reply, string stream)
        {
            List<object> list = reply as List<object>;
            if (list == null) yield break;
            foreach (object eo in list)
            {
                List<object> pair = eo as List<object>;
                if (pair == null || pair.Count < 2) continue;
                LiveEntry e = new LiveEntry { stream = stream, id = Text(pair[0]) };
                List<object> kv = pair[1] as List<object>;
                if (kv != null) for (int i = 0; i + 1 < kv.Count; i += 2) e.fields[Text(kv[i])] = kv[i + 1] as byte[];
                yield return e;
            }
        }

        /// <summary>RESP2 on one socket: commands written as arrays of bulk strings, replies read back.</summary>
        class Resp : IDisposable
        {
            readonly TcpClient tcp;
            readonly NetworkStream net;
            readonly byte[] buf = new byte[1 << 16];
            int at, end;
            public long Received;

            public Resp(string host, int port)
            {
                tcp = new TcpClient { NoDelay = true, ReceiveTimeout = 15000, SendTimeout = 5000 };
                tcp.Connect(host, port);
                net = tcp.GetStream();
            }

            public void Dispose()
            {
                try { net.Dispose(); } catch (Exception) { }
                try { tcp.Close(); } catch (Exception) { }
            }

            public object Call(params string[] args)
            {
                MemoryStream m = new MemoryStream();
                void Put(string s) { byte[] b = Encoding.UTF8.GetBytes(s); m.Write(b, 0, b.Length); }
                Put("*" + args.Length + "\r\n");
                foreach (string a in args)
                {
                    byte[] b = Encoding.UTF8.GetBytes(a);
                    Put("$" + b.Length + "\r\n");
                    m.Write(b, 0, b.Length);
                    Put("\r\n");
                }
                byte[] all = m.ToArray();
                net.Write(all, 0, all.Length);
                net.Flush();
                return Read();
            }

            int Byte()
            {
                if (at >= end)
                {
                    end = net.Read(buf, 0, buf.Length);
                    at = 0;
                    if (end <= 0) throw new IOException("the connection closed");
                    Received += end;
                }
                return buf[at++];
            }

            string Line()
            {
                StringBuilder s = new StringBuilder();
                while (true)
                {
                    int c = Byte();
                    if (c == '\r') { Byte(); return s.ToString(); }
                    s.Append((char)c);
                }
            }

            byte[] Exactly(int n)
            {
                byte[] b = new byte[n];
                int got = 0;
                while (got < n)
                {
                    if (at >= end) { end = net.Read(buf, 0, buf.Length); at = 0; if (end <= 0) throw new IOException("the connection closed"); Received += end; }
                    int take = Math.Min(n - got, end - at);
                    Buffer.BlockCopy(buf, at, b, got, take);
                    at += take; got += take;
                }
                return b;
            }

            object Read()
            {
                int kind = Byte();
                switch (kind)
                {
                    case '+': return Line();
                    case '-': return new RespError(Line());
                    case ':': return long.Parse(Line(), CultureInfo.InvariantCulture);
                    case '$':
                    {
                        int n = int.Parse(Line(), CultureInfo.InvariantCulture);
                        if (n < 0) return null;
                        byte[] b = Exactly(n);
                        Byte(); Byte();                 // the CRLF after the bulk
                        return b;
                    }
                    case '*':
                    {
                        int n = int.Parse(Line(), CultureInfo.InvariantCulture);
                        if (n < 0) return null;
                        List<object> l = new List<object>(n);
                        for (int i = 0; i < n; i++) l.Add(Read());
                        return l;
                    }
                    default: throw new IOException("not a Redis reply: '" + (char)kind + "'");
                }
            }
        }
    }
}
