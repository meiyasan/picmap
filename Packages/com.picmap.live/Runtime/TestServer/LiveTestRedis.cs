using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Picmap.Live
{
    /// <summary>
    /// A small Redis inside Unity, for the built-in test stream: strings with expiry, hashes, sorted sets and
    /// streams, served over RESP2 on a port (one thread a client). It answers what Picmap Live asks (AUTH, PING,
    /// GET, SET, HGETALL, HGET, HSET, EXISTS, ZADD, ZRANGEBYSCORE, ZCARD, XADD, XLEN, XRANGE, XREVRANGE,
    /// XREAD with BLOCK), and MONITOR as Redis does, so redis-cli can watch it. Ids are "&lt;ms&gt;-&lt;seq&gt;".
    /// </summary>
    public sealed class LiveTestRedis : IDisposable
    {
        sealed class Entry
        {
            public long Ms, Seq;
            public string Id;
            public List<KeyValuePair<string, byte[]>> Fields;
        }

        sealed class Client
        {
            public TcpClient Tcp;
            public Stream Net;
            public string Peer;
            public bool Monitor;
        }

        readonly object gate = new object();
        readonly Dictionary<string, KeyValuePair<byte[], double>> kv = new Dictionary<string, KeyValuePair<byte[], double>>();
        readonly Dictionary<string, Dictionary<string, byte[]>> hashes = new Dictionary<string, Dictionary<string, byte[]>>();
        readonly Dictionary<string, List<Entry>> streams = new Dictionary<string, List<Entry>>();
        readonly Dictionary<string, List<KeyValuePair<double, string>>> zsets = new Dictionary<string, List<KeyValuePair<double, string>>>();
        readonly List<Client> clients = new List<Client>();
        long lastMs, lastSeq;
        TcpListener listener;
        Thread accepting;
        volatile bool running;

        /// <summary>The password clients must give (AUTH); empty: none asked, any accepted.</summary>
        public string Password = "";

        /// <summary>An entry added to a stream by a client (XADD): the stream and its fields. Called on the client's
        /// thread, outside the store's lock.</summary>
        public event Action<string, Dictionary<string, byte[]>> Added;

        public int ClientCount { get { lock (clients) return clients.Count; } }
        public long Commands { get; private set; }
        public bool Running { get { return running; } }
        public int Port { get; private set; }

        static double Now { get { return (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds; } }

        // ---- the store, for the producer ----------------------------------------------------------------------

        public string XAdd(string stream, List<KeyValuePair<string, byte[]>> fields, int maxLen = 0)
        {
            lock (gate)
            {
                long ms = (long)(Now * 1000);
                if (ms <= lastMs) { ms = lastMs; lastSeq++; }
                else { lastMs = ms; lastSeq = 0; }
                Entry e = new Entry { Ms = ms, Seq = lastSeq, Id = ms + "-" + lastSeq, Fields = fields };
                if (!streams.TryGetValue(stream, out List<Entry> l)) streams[stream] = l = new List<Entry>();
                l.Add(e);
                if (maxLen > 0 && l.Count > maxLen + 100) l.RemoveRange(0, l.Count - maxLen);
                System.Threading.Monitor.PulseAll(gate);
                return e.Id;
            }
        }

        public void Set(string key, byte[] value, double expireSeconds = 0)
        {
            lock (gate) kv[key] = new KeyValuePair<byte[], double>(value, expireSeconds > 0 ? Now + expireSeconds : 0);
        }

        public byte[] Get(string key)
        {
            lock (gate) return GetLocked(key);
        }

        byte[] GetLocked(string key)
        {
            if (!kv.TryGetValue(key, out var v)) return null;
            if (v.Value > 0 && Now > v.Value) { kv.Remove(key); return null; }
            return v.Key;
        }

        public void HSet(string key, string field, string value) { HSet(key, field, Encoding.UTF8.GetBytes(value ?? "")); }

        public void HSet(string key, string field, byte[] value)
        {
            lock (gate)
            {
                if (!hashes.TryGetValue(key, out var h)) hashes[key] = h = new Dictionary<string, byte[]>();
                h[field] = value;
            }
        }

        /// <summary>A whole hash replaced at once.</summary>
        public void HReplace(string key, Dictionary<string, byte[]> values) { lock (gate) hashes[key] = values; }

        public Dictionary<string, string> HGetAllText(string key)
        {
            lock (gate)
            {
                var d = new Dictionary<string, string>();
                if (hashes.TryGetValue(key, out var h)) foreach (var kv2 in h) d[kv2.Key] = Encoding.UTF8.GetString(kv2.Value);
                return d;
            }
        }

        public void ZAdd(string key, double score, string member)
        {
            lock (gate)
            {
                if (!zsets.TryGetValue(key, out var z)) zsets[key] = z = new List<KeyValuePair<double, string>>();
                int at = Lower(z, score, member);
                z.Insert(at, new KeyValuePair<double, string>(score, member));
            }
        }

        public void ZTrimBelow(string key, double lo)
        {
            lock (gate)
            {
                if (!zsets.TryGetValue(key, out var z)) return;
                int at = Lower(z, lo, "");
                if (at > 0) z.RemoveRange(0, at);
            }
        }

        static int Cmp(KeyValuePair<double, string> a, double score, string member)
        {
            int c = a.Key.CompareTo(score);
            return c != 0 ? c : string.CompareOrdinal(a.Value, member);
        }

        static int Lower(List<KeyValuePair<double, string>> z, double score, string member)
        {
            int lo = 0, hi = z.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (Cmp(z[mid], score, member) < 0) lo = mid + 1; else hi = mid; }
            return lo;
        }

        static bool IdKey(string s, out long ms, out long seq)
        {
            if (s == "-") { ms = -1; seq = -1; return true; }
            if (s == "+") { ms = long.MaxValue; seq = long.MaxValue; return true; }
            int dash = s.IndexOf('-');
            seq = 0;
            if (dash < 0) return long.TryParse(s, out ms);
            return long.TryParse(s.Substring(0, dash), out ms) & long.TryParse(s.Substring(dash + 1), out seq);
        }

        static int CmpId(Entry e, long ms, long seq) { int c = e.Ms.CompareTo(ms); return c != 0 ? c : e.Seq.CompareTo(seq); }

        List<Entry> Range(string stream, string lo, string hi, int count, bool reverse)
        {
            var outList = new List<Entry>();
            if (!streams.TryGetValue(stream, out var l)) return outList;
            bool loOpen = lo.StartsWith("("), hiOpen = hi.StartsWith("(");            // "(id": that id left out
            IdKey(lo.TrimStart('('), out long am, out long aseq);
            IdKey(hi.TrimStart('('), out long bm, out long bseq);
            foreach (Entry e in l)
            {
                int ca = CmpId(e, am, aseq), cb = CmpId(e, bm, bseq);
                if ((loOpen ? ca > 0 : ca >= 0) && (hiOpen ? cb < 0 : cb <= 0)) outList.Add(e);
            }
            if (reverse) outList.Reverse();
            if (count > 0 && outList.Count > count) outList.RemoveRange(count, outList.Count - count);
            return outList;
        }

        List<Entry> After(string stream, string last)
        {
            var outList = new List<Entry>();
            if (!streams.TryGetValue(stream, out var l)) return outList;
            IdKey(last, out long ms, out long seq);
            for (int i = l.Count - 1; i >= 0 && CmpId(l[i], ms, seq) > 0; i--) outList.Add(l[i]);
            outList.Reverse();
            return outList;
        }

        // ---- the server ----------------------------------------------------------------------------------------

        public void Start(string bind, int port)
        {
            listener = new TcpListener(IPAddress.Parse(string.IsNullOrEmpty(bind) ? "127.0.0.1" : bind), port);
            listener.Start();
            Port = port;
            running = true;
            accepting = new Thread(Accept) { IsBackground = true, Name = "Picmap test Redis" };
            accepting.Start();
        }

        public void Dispose()
        {
            running = false;
            try { listener?.Stop(); } catch (Exception) { }
            lock (clients)
            {
                foreach (Client c in clients) try { c.Tcp.Close(); } catch (Exception) { }
                clients.Clear();
            }
            lock (gate) System.Threading.Monitor.PulseAll(gate);
        }

        void Accept()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = listener.AcceptTcpClient(); }
                catch (Exception) { break; }
                tcp.NoDelay = true;
                Client c = new Client { Tcp = tcp, Net = tcp.GetStream(), Peer = tcp.Client.RemoteEndPoint?.ToString() ?? "?" };
                lock (clients) clients.Add(c);
                new Thread(() => Serve(c)) { IsBackground = true, Name = "Picmap test Redis client" }.Start();
            }
        }

        void Serve(Client c)
        {
            bool authed = string.IsNullOrEmpty(Password);
            var input = new BufferedStream(c.Net, 1 << 16);
            try
            {
                while (running)
                {
                    List<byte[]> args = ReadCommand(input);
                    if (args == null) break;
                    if (args.Count == 0) continue;
                    string cmd = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
                    if (!c.Monitor && cmd != "MONITOR") TellMonitors(c, args);
                    var reply = new MemoryStream();
                    Dictionary<string, byte[]> added = null;
                    string addedTo = null;
                    if (cmd == "AUTH")
                    {
                        bool ok = !string.IsNullOrEmpty(Password) && Encoding.UTF8.GetString(args[args.Count - 1]) == Password;
                        authed = authed || ok;
                        if (ok || string.IsNullOrEmpty(Password)) Simple(reply, "OK"); else Error(reply, "WRONGPASS invalid password");
                    }
                    else if (!authed) Error(reply, "NOAUTH Authentication required.");
                    else if (cmd == "MONITOR") { c.Monitor = true; Simple(reply, "OK"); }
                    else
                    {
                        Commands++;
                        lock (gate) Answer(cmd, args, reply, out addedTo, out added);
                    }
                    byte[] bytes = reply.ToArray();
                    if (cmd == "XREAD" && bytes.Length == 0) bytes = XRead(args);
                    lock (c) c.Net.Write(bytes, 0, bytes.Length);
                    if (added != null) Added?.Invoke(addedTo, added);
                }
            }
            catch (Exception) { }
            finally
            {
                lock (clients) clients.Remove(c);
                try { c.Tcp.Close(); } catch (Exception) { }
            }
        }

        static string Arg(List<byte[]> args, int i) { return Encoding.UTF8.GetString(args[i]); }

        // one command answered, the store's lock held (XREAD answers outside it: it may wait)
        void Answer(string cmd, List<byte[]> args, MemoryStream r, out string addedTo, out Dictionary<string, byte[]> added)
        {
            addedTo = null;
            added = null;
            switch (cmd)
            {
                case "PING": Simple(r, "PONG"); return;
                case "SELECT": case "CLIENT": case "HELLO": case "QUIT": Simple(r, "OK"); return;
                case "GET": Bulk(r, GetLocked(Arg(args, 1))); return;
                case "SET":
                {
                    double ex = 0;
                    for (int i = 3; i < args.Count - 1; i++)
                        if (Arg(args, i).ToUpperInvariant() == "EX") double.TryParse(Arg(args, i + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out ex);
                    kv[Arg(args, 1)] = new KeyValuePair<byte[], double>(args[2], ex > 0 ? Now + ex : 0);
                    Simple(r, "OK");
                    return;
                }
                case "EXISTS":
                {
                    string k = Arg(args, 1);
                    Int(r, kv.ContainsKey(k) || streams.ContainsKey(k) || hashes.ContainsKey(k) ? 1 : 0);
                    return;
                }
                case "HGETALL":
                {
                    hashes.TryGetValue(Arg(args, 1), out var h);
                    Array(r, h == null ? 0 : h.Count * 2);
                    if (h != null) foreach (var f in h) { Bulk(r, Encoding.UTF8.GetBytes(f.Key)); Bulk(r, f.Value); }
                    return;
                }
                case "HGET":
                {
                    hashes.TryGetValue(Arg(args, 1), out var h);
                    Bulk(r, h != null && h.TryGetValue(Arg(args, 2), out byte[] v) ? v : null);
                    return;
                }
                case "HSET":
                {
                    string key = Arg(args, 1);
                    if (!hashes.TryGetValue(key, out var h)) hashes[key] = h = new Dictionary<string, byte[]>();
                    int n = 0;
                    for (int i = 2; i + 1 < args.Count; i += 2, n++) h[Arg(args, i)] = args[i + 1];
                    Int(r, n);
                    return;
                }
                case "ZADD":
                {
                    string key = Arg(args, 1);
                    if (!zsets.TryGetValue(key, out var z)) zsets[key] = z = new List<KeyValuePair<double, string>>();
                    int n = 0;
                    for (int i = 2; i + 1 < args.Count; i += 2, n++)
                    {
                        double sc = double.Parse(Arg(args, i), CultureInfo.InvariantCulture);
                        string m = Arg(args, i + 1);
                        z.Insert(Lower(z, sc, m), new KeyValuePair<double, string>(sc, m));
                    }
                    Int(r, n);
                    return;
                }
                case "ZCARD": Int(r, zsets.TryGetValue(Arg(args, 1), out var zc) ? zc.Count : 0); return;
                case "ZRANGEBYSCORE":
                {
                    double lo = Score(Arg(args, 2), double.NegativeInfinity), hi = Score(Arg(args, 3), double.PositiveInfinity);
                    var got = new List<string>();
                    if (zsets.TryGetValue(Arg(args, 1), out var z))
                        for (int i = Lower(z, lo, ""); i < z.Count && z[i].Key <= hi; i++) got.Add(z[i].Value);
                    Array(r, got.Count);
                    foreach (string m in got) Bulk(r, Encoding.UTF8.GetBytes(m));
                    return;
                }
                case "XLEN": Int(r, streams.TryGetValue(Arg(args, 1), out var sl) ? sl.Count : 0); return;
                case "XADD":
                {
                    string stream = Arg(args, 1);
                    int i = 2, maxLen = 0;
                    while (i < args.Count)
                    {
                        string a = Arg(args, i).ToUpperInvariant();
                        if (a == "MAXLEN") { i++; if (Arg(args, i) == "~" || Arg(args, i) == "=") i++; int.TryParse(Arg(args, i), out maxLen); i++; }
                        else if (a == "NOMKSTREAM") i++;
                        else break;
                    }
                    i++;                                                   // the id (*)
                    var fields = new List<KeyValuePair<string, byte[]>>();
                    added = new Dictionary<string, byte[]>();
                    for (; i + 1 < args.Count; i += 2)
                    {
                        fields.Add(new KeyValuePair<string, byte[]>(Arg(args, i), args[i + 1]));
                        added[Arg(args, i)] = args[i + 1];
                    }
                    addedTo = stream;
                    Bulk(r, Encoding.ASCII.GetBytes(XAdd(stream, fields, maxLen)));
                    return;
                }
                case "XRANGE":
                case "XREVRANGE":
                {
                    int count = 0;
                    for (int i = 4; i + 1 < args.Count; i++) if (Arg(args, i).ToUpperInvariant() == "COUNT") int.TryParse(Arg(args, i + 1), out count);
                    string lo = cmd == "XRANGE" ? Arg(args, 2) : Arg(args, 3), hi = cmd == "XRANGE" ? Arg(args, 3) : Arg(args, 2);
                    List<Entry> got = Range(Arg(args, 1), lo, hi, count, cmd == "XREVRANGE");
                    Array(r, got.Count);
                    foreach (Entry e in got) WriteEntry(r, e);
                    return;
                }
                case "XREAD": return;                                  // answered by XRead, outside the lock
                default: Error(r, "unknown command '" + cmd + "'"); return;
            }
        }

        static double Score(string s, double inf)
        {
            if (s == "-inf" || s == "+inf" || s == "inf") return inf;
            return double.Parse(s.TrimStart('('), CultureInfo.InvariantCulture);
        }

        // XREAD [COUNT n] [BLOCK ms] STREAMS a b ... ida idb ...: waits on the store's condition while blocking
        byte[] XRead(List<byte[]> args)
        {
            int count = 0, block = -1, s = -1;
            for (int i = 1; i < args.Count; i++)
            {
                string a = Arg(args, i).ToUpperInvariant();
                if (a == "COUNT" && i + 1 < args.Count) int.TryParse(Arg(args, ++i), out count);
                else if (a == "BLOCK" && i + 1 < args.Count) int.TryParse(Arg(args, ++i), out block);
                else if (a == "STREAMS") { s = i + 1; break; }
            }
            var r = new MemoryStream();
            if (s < 0) { Error(r, "syntax error"); return r.ToArray(); }
            int n = (args.Count - s) / 2;
            string[] names = new string[n], ids = new string[n];
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, block));
            lock (gate)
            {
                for (int k = 0; k < n; k++)
                {
                    names[k] = Arg(args, s + k);
                    ids[k] = Arg(args, s + n + k);
                    if (ids[k] == "$") ids[k] = streams.TryGetValue(names[k], out var l) && l.Count > 0 ? l[l.Count - 1].Id : "0-0";
                }
                while (true)
                {
                    var got = new List<KeyValuePair<string, List<Entry>>>();
                    for (int k = 0; k < n; k++)
                    {
                        List<Entry> e = After(names[k], ids[k]);
                        if (count > 0 && e.Count > count) e.RemoveRange(count, e.Count - count);
                        if (e.Count > 0) got.Add(new KeyValuePair<string, List<Entry>>(names[k], e));
                    }
                    TimeSpan left = deadline - DateTime.UtcNow;
                    if (got.Count > 0 || block < 0 || left <= TimeSpan.Zero || !running)
                    {
                        if (got.Count == 0) { Bulk(r, null); return r.ToArray(); }     // nothing: a nil, as the mock answers
                        Array(r, got.Count);
                        foreach (var g in got)
                        {
                            Array(r, 2);
                            Bulk(r, Encoding.UTF8.GetBytes(g.Key));
                            Array(r, g.Value.Count);
                            foreach (Entry e in g.Value) WriteEntry(r, e);
                        }
                        return r.ToArray();
                    }
                    System.Threading.Monitor.Wait(gate, left);
                }
            }
        }

        static void WriteEntry(MemoryStream r, Entry e)
        {
            Array(r, 2);
            Bulk(r, Encoding.ASCII.GetBytes(e.Id));
            Array(r, e.Fields.Count * 2);
            foreach (var f in e.Fields) { Bulk(r, Encoding.UTF8.GetBytes(f.Key)); Bulk(r, f.Value); }
        }

        // MONITOR: each command told to the monitoring clients as Redis does (a password redacted)
        void TellMonitors(Client from, List<byte[]> args)
        {
            List<Client> watching;
            lock (clients) watching = clients.FindAll(x => x.Monitor);
            if (watching.Count == 0) return;
            var line = new StringBuilder("+");
            line.Append(Now.ToString("0.000000", CultureInfo.InvariantCulture)).Append(" [0 ").Append(from.Peer).Append("]");
            bool auth = Encoding.ASCII.GetString(args[0]).ToUpperInvariant() == "AUTH";
            for (int i = 0; i < args.Count; i++) line.Append(' ').Append(Quoted(auth && i > 0 ? Encoding.ASCII.GetBytes("(redacted)") : args[i]));
            line.Append("\r\n");
            byte[] bytes = Encoding.ASCII.GetBytes(line.ToString());
            foreach (Client m in watching) try { lock (m) m.Net.Write(bytes, 0, bytes.Length); } catch (Exception) { }
        }

        /// <summary>An argument as Redis's MONITOR shows it: quoted, \ and " escaped, other bytes outside printable
        /// ASCII as \n, \r, \t or \xHH.</summary>
        public static string Quoted(byte[] arg)
        {
            var b = new StringBuilder("\"");
            foreach (byte c in arg)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append((char)c);
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c >= 32 && c < 127) b.Append((char)c);
                else b.Append("\\x").Append(c.ToString("x2"));
            }
            return b.Append('"').ToString();
        }

        // ---- RESP2 ---------------------------------------------------------------------------------------------

        static List<byte[]> ReadCommand(Stream s)
        {
            string line = ReadLine(s);
            if (line == null) return null;
            if (!line.StartsWith("*"))                                  // an inline command (redis-cli's PING)
            {
                var parts = new List<byte[]>();
                foreach (string p in line.Split(' ')) if (p.Length > 0) parts.Add(Encoding.UTF8.GetBytes(p));
                return parts;
            }
            int n = int.Parse(line.Substring(1), CultureInfo.InvariantCulture);
            var args = new List<byte[]>(n);
            for (int i = 0; i < n; i++)
            {
                string head = ReadLine(s);
                if (head == null || head.Length < 2 || head[0] != '$') return null;
                int size = int.Parse(head.Substring(1), CultureInfo.InvariantCulture);
                byte[] buf = new byte[size + 2];
                int got = 0;
                while (got < buf.Length)
                {
                    int k = s.Read(buf, got, buf.Length - got);
                    if (k <= 0) return null;
                    got += k;
                }
                byte[] arg = new byte[size];
                Buffer.BlockCopy(buf, 0, arg, 0, size);
                args.Add(arg);
            }
            return args;
        }

        static string ReadLine(Stream s)
        {
            var b = new StringBuilder();
            while (true)
            {
                int c = s.ReadByte();
                if (c < 0) return b.Length > 0 ? b.ToString() : null;
                if (c == '\n') return b.ToString().TrimEnd('\r');
                b.Append((char)c);
            }
        }

        static void Raw(MemoryStream r, string s) { byte[] b = Encoding.UTF8.GetBytes(s); r.Write(b, 0, b.Length); }
        static void Simple(MemoryStream r, string s) { Raw(r, "+" + s + "\r\n"); }
        static void Error(MemoryStream r, string s) { Raw(r, "-ERR " + s + "\r\n"); }
        static void Int(MemoryStream r, long v) { Raw(r, ":" + v.ToString(CultureInfo.InvariantCulture) + "\r\n"); }
        static void Array(MemoryStream r, int n) { Raw(r, "*" + n.ToString(CultureInfo.InvariantCulture) + "\r\n"); }

        static void Bulk(MemoryStream r, byte[] v)
        {
            if (v == null) { Raw(r, "$-1\r\n"); return; }
            Raw(r, "$" + v.Length.ToString(CultureInfo.InvariantCulture) + "\r\n");
            r.Write(v, 0, v.Length);
            Raw(r, "\r\n");
        }
    }
}
