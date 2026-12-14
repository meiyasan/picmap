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
    /// An entry of a stream or a member of a sorted set can be kept (Keep): the trims (XADD's MAXLEN, ZTrimBelow)
    /// pass over it until it is let go, so the seconds round a detection outlive the rolling window.
    /// </summary>
    public sealed class LiveTestRedis : IDisposable
    {
        sealed class Entry
        {
            public long Ms, Seq;
            public string Id;
            public List<KeyValuePair<string, byte[]>> Fields;
            public long Bytes;                                          // its fields' names and values
        }

        // a kept entry or member: kept as many times as Keep was called for it, and the bytes it held when first kept
        sealed class Hold
        {
            public int Count;
            public long Bytes;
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
        readonly Dictionary<string, Dictionary<string, Hold>> kept = new Dictionary<string, Dictionary<string, Hold>>();   // per stream its kept ids, per sorted set its kept members
        readonly List<Client> clients = new List<Client>();
        long lastMs, lastSeq;
        long streamBytes, stringBytes, keptBytes;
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

        /// <summary>About how many bytes the streams' entries hold (their fields' names and values), kept ones
        /// included.</summary>
        public long StreamBytes { get { lock (gate) return streamBytes; } }

        /// <summary>About how many bytes of the streams' entries are kept from the trims (Keep).</summary>
        public long KeptBytes { get { lock (gate) return keptBytes; } }

        /// <summary>How many bytes the strings (SET keys) hold, expired ones not yet let go included.</summary>
        public long StringBytes { get { lock (gate) return stringBytes; } }

        static double Now { get { return (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds; } }

        // ---- the store, for the producer ----------------------------------------------------------------------

        /// <summary>An entry added to a stream, its id returned. With maxLen, the stream is cut back to its newest
        /// maxLen entries once it holds 100 more (as MAXLEN ~ does): kept entries (Keep) are passed over and do
        /// not count.</summary>
        public string XAdd(string stream, List<KeyValuePair<string, byte[]>> fields, int maxLen = 0)
        {
            lock (gate)
            {
                long ms = (long)(Now * 1000);
                if (ms <= lastMs) { ms = lastMs; lastSeq++; }
                else { lastMs = ms; lastSeq = 0; }
                long bytes = 0;
                foreach (var f in fields) bytes += f.Key.Length + (f.Value != null ? f.Value.Length : 0);
                Entry e = new Entry { Ms = ms, Seq = lastSeq, Id = ms + "-" + lastSeq, Fields = fields, Bytes = bytes };
                if (!streams.TryGetValue(stream, out List<Entry> l)) streams[stream] = l = new List<Entry>();
                l.Add(e);
                streamBytes += bytes;
                if (maxLen > 0) TrimLocked(stream, l, maxLen);
                System.Threading.Monitor.PulseAll(gate);
                return e.Id;
            }
        }

        // the oldest entries that are not kept dropped, down to maxLen of them, once more than maxLen + 100 are
        // there (each kept id is one of the stream's: the producer keeps only what it finds)
        void TrimLocked(string stream, List<Entry> l, int maxLen)
        {
            kept.TryGetValue(stream, out var k);
            int held = k != null ? k.Count : 0;
            if (l.Count - held <= maxLen + 100) return;
            int drop = l.Count - held - maxLen, w = 0;
            for (int i = 0; i < l.Count; i++)
            {
                if (drop > 0 && (k == null || !k.ContainsKey(l[i].Id))) { drop--; streamBytes -= l[i].Bytes; continue; }
                l[w++] = l[i];
            }
            l.RemoveRange(w, l.Count - w);
        }

        public void Set(string key, byte[] value, double expireSeconds = 0)
        {
            lock (gate) SetLocked(key, value, expireSeconds > 0 ? Now + expireSeconds : 0);
        }

        void SetLocked(string key, byte[] value, double expireAt)
        {
            if (kv.TryGetValue(key, out var old) && old.Key != null) stringBytes -= old.Key.Length;
            kv[key] = new KeyValuePair<byte[], double>(value, expireAt);
            if (value != null) stringBytes += value.Length;
        }

        public byte[] Get(string key)
        {
            lock (gate) return GetLocked(key);
        }

        byte[] GetLocked(string key)
        {
            if (!kv.TryGetValue(key, out var v)) return null;
            if (v.Value > 0 && Now > v.Value) { kv.Remove(key); if (v.Key != null) stringBytes -= v.Key.Length; return null; }
            return v.Key;
        }

        /// <summary>A key taken away, whatever it holds (a string, a hash, a stream, a sorted set), and what of it
        /// was kept; whether there was one.</summary>
        public bool Del(string key)
        {
            lock (gate)
            {
                bool any = false;
                if (kv.TryGetValue(key, out var v)) { if (v.Key != null) stringBytes -= v.Key.Length; kv.Remove(key); any = true; }
                if (hashes.Remove(key)) any = true;
                if (streams.TryGetValue(key, out var l)) { foreach (Entry e in l) streamBytes -= e.Bytes; streams.Remove(key); any = true; }
                if (zsets.Remove(key)) any = true;
                if (kept.TryGetValue(key, out var k)) { foreach (Hold h in k.Values) keptBytes -= h.Bytes; kept.Remove(key); }
                return any;
            }
        }

        // ---- kept from the trims -------------------------------------------------------------------------------

        /// <summary>An entry of a stream (by its id), or a member of a sorted set, kept from the trims until it is
        /// let go as many times as it was kept (two detections may keep the same second).</summary>
        public void Keep(string key, string id) { lock (gate) KeepLocked(key, id); }

        void KeepLocked(string key, string id)
        {
            if (!kept.TryGetValue(key, out var k)) kept[key] = k = new Dictionary<string, Hold>();
            if (k.TryGetValue(id, out Hold h)) { h.Count++; return; }
            h = new Hold { Count = 1 };
            if (streams.TryGetValue(key, out var l)) { Entry e = Find(l, id); if (e != null) h.Bytes = e.Bytes; }
            k[id] = h;
            keptBytes += h.Bytes;
        }

        /// <summary>A kept entry or member let go once; trimmed as any other once let go as often as it was kept.</summary>
        public void LetGo(string key, string id)
        {
            lock (gate)
            {
                if (!kept.TryGetValue(key, out var k) || !k.TryGetValue(id, out Hold h)) return;
                if (--h.Count > 0) return;
                k.Remove(id);
                keptBytes -= h.Bytes;
                if (k.Count == 0) kept.Remove(key);
            }
        }

        /// <summary>The members of the sorted set `index` scored lo to hi (both in) kept, and the entries of
        /// `stream` they name: a stream's seconds kept through its index (index:&lt;stream&gt;, scored by their
        /// time). The ids kept, by score.</summary>
        public List<string> KeepByScore(string index, string stream, double lo, double hi)
        {
            lock (gate)
            {
                List<string> got = RangeByScoreLocked(index, lo, hi);
                foreach (string id in got) { KeepLocked(index, id); KeepLocked(stream, id); }
                return got;
            }
        }

        /// <summary>Whether an entry of a stream, or a member of a sorted set, is kept.</summary>
        public bool IsKept(string key, string id)
        {
            lock (gate) return kept.TryGetValue(key, out var k) && k.ContainsKey(id);
        }

        /// <summary>How many entries of a stream, or members of a sorted set, are kept.</summary>
        public int KeptIn(string key)
        {
            lock (gate) return kept.TryGetValue(key, out var k) ? k.Count : 0;
        }

        // the entry of that id, by a binary search: a stream's ids only grow
        static Entry Find(List<Entry> l, string id)
        {
            if (!IdKey(id, out long ms, out long seq)) return null;
            int lo = 0, hi = l.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2, c = CmpId(l[mid], ms, seq);
                if (c == 0) return l[mid];
                if (c < 0) lo = mid + 1; else hi = mid - 1;
            }
            return null;
        }

        // ---- read back, as a client would (and a test does) ----------------------------------------------------

        /// <summary>How many entries a stream holds (XLEN).</summary>
        public int XLen(string stream)
        {
            lock (gate) return streams.TryGetValue(stream, out var l) ? l.Count : 0;
        }

        /// <summary>A stream's entry ids, oldest first.</summary>
        public List<string> XIds(string stream)
        {
            lock (gate)
            {
                var ids = new List<string>();
                if (streams.TryGetValue(stream, out var l)) foreach (Entry e in l) ids.Add(e.Id);
                return ids;
            }
        }

        /// <summary>A stream's entries, oldest first: each id with its fields as they were added.</summary>
        public List<KeyValuePair<string, List<KeyValuePair<string, byte[]>>>> XEntries(string stream)
        {
            lock (gate)
            {
                var got = new List<KeyValuePair<string, List<KeyValuePair<string, byte[]>>>>();
                if (streams.TryGetValue(stream, out var l)) foreach (Entry e in l) got.Add(new KeyValuePair<string, List<KeyValuePair<string, byte[]>>>(e.Id, e.Fields));
                return got;
            }
        }

        /// <summary>The members of a sorted set scored lo to hi (both in), by score (ZRANGEBYSCORE).</summary>
        public List<string> ZRangeByScore(string key, double lo, double hi)
        {
            lock (gate) return RangeByScoreLocked(key, lo, hi);
        }

        List<string> RangeByScoreLocked(string key, double lo, double hi)
        {
            var got = new List<string>();
            if (zsets.TryGetValue(key, out var z))
                for (int i = Lower(z, lo, ""); i < z.Count && z[i].Key <= hi; i++) got.Add(z[i].Value);
            return got;
        }

        /// <summary>How many members a sorted set holds (ZCARD).</summary>
        public int ZCard(string key)
        {
            lock (gate) return zsets.TryGetValue(key, out var z) ? z.Count : 0;
        }

        /// <summary>A hash's fields with their values' bytes as stored (a copy); empty when there is none.</summary>
        public Dictionary<string, byte[]> HGetAll(string key)
        {
            lock (gate) return hashes.TryGetValue(key, out var h) ? new Dictionary<string, byte[]>(h) : new Dictionary<string, byte[]>();
        }

        /// <summary>Whether a key holds anything (EXISTS): a string not expired, a hash, a stream or a sorted set.</summary>
        public bool Exists(string key)
        {
            lock (gate) return GetLocked(key) != null || hashes.ContainsKey(key) || streams.ContainsKey(key) || zsets.ContainsKey(key);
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

        /// <summary>The members scored below lo taken away, but for the kept ones (Keep).</summary>
        public void ZTrimBelow(string key, double lo)
        {
            lock (gate)
            {
                if (!zsets.TryGetValue(key, out var z)) return;
                int at = Lower(z, lo, "");
                if (at == 0) return;
                if (!kept.TryGetValue(key, out var k)) { z.RemoveRange(0, at); return; }
                int w = 0;
                for (int i = 0; i < at; i++) if (k.ContainsKey(z[i].Value)) z[w++] = z[i];
                z.RemoveRange(w, at - w);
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
                    SetLocked(Arg(args, 1), args[2], ex > 0 ? Now + ex : 0);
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
                    List<string> got = RangeByScoreLocked(Arg(args, 1), lo, hi);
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
