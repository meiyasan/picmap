using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Picmap.Live
{
    /// <summary>The reference collection the test stream places its glitches on: a Picmap data folder's map,
    /// its classes and clusters, a few measured values, its items' names and components.</summary>
    public sealed class LiveTestReference
    {
        public string Collection, Map;
        public float[] Xyz;                                  // 3 a glitch
        public int N;
        public string[] Classes;
        public int[] Code;                                   // each glitch's class (-1 none)
        public int[] Cluster;                                // each glitch's cluster number, or null
        public readonly Dictionary<int, string> ClusterNames = new Dictionary<int, string>();
        public readonly Dictionary<string, float[]> Num = new Dictionary<string, float[]>();
        public byte[] Pcs;                                   // 50 float32 a glitch, or null
        public string[] Ids;
        public readonly Dictionary<string, int> Index = new Dictionary<string, int>();
        public List<int>[] OfClass;
        public float[] Lo = new float[3], Hi = new float[3];

        static float[] Floats(string file)
        {
            byte[] b = File.ReadAllBytes(file);
            float[] f = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, f, 0, f.Length * 4);
            return f;
        }

        static int[] Ints(string file)
        {
            byte[] b = File.ReadAllBytes(file);
            int[] v = new int[b.Length / 4];
            Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
            return v;
        }

        public static LiveTestReference Load(string data, string dataset, string map, string field)
        {
            string folder = Path.Combine(data, dataset);
            var d = LiveJson.Parse(File.ReadAllText(Path.Combine(folder, "dataset.json"))) as Dictionary<string, object>;
            var r = new LiveTestReference { Collection = dataset, Map = map };
            Dictionary<string, object> m = null;
            foreach (object o in d.List("maps")) if (o is Dictionary<string, object> mm && mm.Str("name") == map) m = mm;
            if (m == null) throw new Exception("no map " + map + " in " + dataset);
            r.Xyz = Floats(Path.Combine(folder, m.Str("file")));
            r.N = r.Xyz.Length / 3;
            var fields = new Dictionary<string, Dictionary<string, object>>();
            foreach (object o in d.List("fields")) if (o is Dictionary<string, object> f) fields[f.Str("name")] = f;
            if (!fields.TryGetValue(field, out var cf) || cf.Str("type") != "category") throw new Exception("no category field " + field + " in " + dataset);
            r.Classes = cf.List("categories").ConvertAll(x => x?.ToString() ?? "").ToArray();
            r.Code = Ints(Path.Combine(folder, cf.Str("file")));
            if (fields.TryGetValue("cluster", out var cl) && cl.Str("type") == "category")
            {
                int[] codes = Ints(Path.Combine(folder, cl.Str("file")));
                List<object> cats = cl.List("categories");
                r.Cluster = new int[codes.Length];
                for (int i = 0; i < codes.Length; i++)
                {
                    int c = codes[i];
                    r.Cluster[i] = c >= 0 && c < cats.Count && int.TryParse(cats[c]?.ToString(), out int id) ? id : -1;
                    if (r.Cluster[i] >= 0 && !r.ClusterNames.ContainsKey(r.Cluster[i]))
                    {
                        string nm = r.Code[i] >= 0 ? r.Classes[r.Code[i]] : "";
                        r.ClusterNames[r.Cluster[i]] = nm == "(unnamed)" || nm == "(none)" ? "" : nm;
                    }
                }
            }
            else
            {
                // no clusters of its own (gravityspy_mj6): each class is its cluster, named after it, so that the
                // cluster sent with a glitch names its class wherever it is read
                for (int c = 0; c < r.Classes.Length; c++)
                {
                    string nm = r.Classes[c];
                    r.ClusterNames[c] = nm == "(unnamed)" || nm == "(none)" ? "" : nm;
                }
            }
            foreach (string name in new[] { "duration", "f_low", "f_high", "S" })
                if (fields.TryGetValue(name, out var nf) && nf.Str("type") == "number") r.Num[name] = Floats(Path.Combine(folder, nf.Str("file")));
            string pcs = Path.Combine(folder, "features_pcs50.bytes");
            r.Pcs = File.Exists(pcs) ? File.ReadAllBytes(pcs) : null;
            string ids = Path.Combine(folder, "ids.json");
            if (File.Exists(ids)) r.Ids = (LiveJson.Parse(File.ReadAllText(ids)) as List<object>).ConvertAll(x => x?.ToString() ?? "").ToArray();
            else { r.Ids = new string[r.N]; for (int i = 0; i < r.N; i++) r.Ids[i] = i.ToString(CultureInfo.InvariantCulture); }
            for (int i = 0; i < r.Ids.Length; i++) r.Index[r.Ids[i]] = i;
            r.OfClass = new List<int>[r.Classes.Length];
            for (int c = 0; c < r.OfClass.Length; c++) r.OfClass[c] = new List<int>();
            for (int i = 0; i < r.Code.Length && i < r.N; i++) if (r.Code[i] >= 0 && r.Code[i] < r.OfClass.Length) r.OfClass[r.Code[i]].Add(i);
            for (int k = 0; k < 3; k++) { r.Lo[k] = float.MaxValue; r.Hi[k] = float.MinValue; }
            for (int i = 0; i < r.N; i++)
                for (int k = 0; k < 3; k++) { r.Lo[k] = Math.Min(r.Lo[k], r.Xyz[3 * i + k]); r.Hi[k] = Math.Max(r.Hi[k], r.Xyz[3 * i + k]); }
            return r;
        }

        /// <summary>How far reference glitch i is from the nearest other one on the map.</summary>
        public double Spacing(int i)
        {
            float best = float.MaxValue;
            for (int j = 0; j < N; j++)
            {
                if (j == i) continue;
                float dx = Xyz[3 * j] - Xyz[3 * i], dy = Xyz[3 * j + 1] - Xyz[3 * i + 1], dz = Xyz[3 * j + 2] - Xyz[3 * i + 2];
                best = Math.Min(best, dx * dx + dy * dy + dz * dz);
            }
            return best < float.MaxValue ? Math.Sqrt(best) : 0.0;
        }

        /// <summary>The names of the k reference glitches nearest p on the map.</summary>
        public List<string> Nearest(float[] p, int k = 10)
        {
            float[] dist = new float[N];
            int[] order = new int[N];
            for (int i = 0; i < N; i++)
            {
                float dx = Xyz[3 * i] - p[0], dy = Xyz[3 * i + 1] - p[1], dz = Xyz[3 * i + 2] - p[2];
                dist[i] = dx * dx + dy * dy + dz * dz;
                order[i] = i;
            }
            Array.Sort(dist, order);
            var outList = new List<string>();
            for (int j = 0; j < k && j < N; j++) outList.Add(Ids[order[j]]);
            return outList;
        }

        public byte[] PcsOf(int i)
        {
            byte[] b = new byte[200];
            if (Pcs != null && i >= 0 && (i + 1) * 200 <= Pcs.Length) Buffer.BlockCopy(Pcs, i * 200, b, 0, 200);
            return b;
        }
    }

    /// <summary>
    /// The test stream's producer, as the mock's (Mock~/mock_server.py) and the producer's Redis layout (version
    /// 1, LIVE_PROMPT.md) have it: each second, per detector, the strain, what each beta sees above the noise and
    /// a wavelet tile; now and then a glitch - a real reference glitch's strip when there are strips, else a
    /// drawn stand-in - written as a trigger with its pictures, its place and its neighbours, an injected
    /// gravitational wave now and then, seen by every detector at once (a glitch by one alone); stats every second; view, rename and refit requests answered. Runs on its own thread.
    /// </summary>
    public sealed class LiveTestProducer
    {
        static readonly string[] Views = { "0.5", "1", "2", "4" };
        const int TriggersLen = 100000, EventsLen = 10000;
        const double PngTtl = 86400;

        readonly LiveTestRedis redis;
        readonly LiveTestOptions o;
        readonly LiveTestReference r;
        readonly Action<string> log;
        readonly object state = new object();
        readonly Random rnd;
        readonly string[] ifos;
        readonly Dictionary<int, string> strips = new Dictionary<int, string>();
        readonly Dictionary<int, List<int>> stripRows = new Dictionary<int, List<int>>();
        readonly Dictionary<int, KeyValuePair<byte[], byte[]>> decoded = new Dictionary<int, KeyValuePair<byte[], byte[]>>();
        readonly Queue<int> decodedOrder = new Queue<int>();
        readonly Dictionary<string, List<LiveTestGlitch>> active = new Dictionary<string, List<LiveTestGlitch>>();
        readonly Dictionary<string, int> made = new Dictionary<string, int>();
        readonly List<string> liveOrder = new List<string>();
        readonly Dictionary<string, float[]> liveXyz = new Dictionary<string, float[]>();
        readonly Dictionary<string, int> liveCluster = new Dictionary<string, int>();
        readonly HashSet<string> novelIds = new HashSet<string>();
        Dictionary<string, string> clusterNames = new Dictionary<string, string>();
        int mapVersion = 1, namesVersion = 1, addedSinceFit;
        volatile bool refitting, stop;
        Thread thread;

        public long Seconds { get; private set; }
        public long Triggers { get; private set; }
        public bool Refitting { get { return refitting; } }
        public int MapVersion { get { return mapVersion; } }
        public int Strips { get { return strips.Count; } }

        public LiveTestProducer(LiveTestRedis redis, LiveTestOptions options, LiveTestReference reference, Action<string> log)
        {
            this.redis = redis;
            o = options;
            r = reference;
            this.log = log ?? (s => { });
            rnd = o.seed >= 0 ? new Random(o.seed) : new Random();
            ifos = o.ifos.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string ifo in ifos) { active[ifo] = new List<LiveTestGlitch>(); made[ifo] = 0; }
            string index = string.IsNullOrEmpty(o.strips) ? null : Path.Combine(o.strips, "index.json");
            if (index != null && File.Exists(index))
            {
                var d = LiveJson.Parse(File.ReadAllText(index)) as Dictionary<string, object>;
                var s = d.Obj("strips");
                if (s != null)
                    foreach (var kv in s)
                    {
                        if (!int.TryParse(kv.Key, out int i) || i < 0 || i >= r.Code.Length) continue;
                        strips[i] = Path.Combine(o.strips, kv.Value.ToString());
                        int c = r.Code[i];
                        if (c < 0) continue;
                        if (!stripRows.TryGetValue(c, out var l)) stripRows[c] = l = new List<int>();
                        l.Add(i);
                    }
            }
            foreach (var kv in r.ClusterNames) clusterNames[kv.Key.ToString(CultureInfo.InvariantCulture)] = kv.Value;
            WriteNames();
            redis.HSet("live:meta", "version", "1");
            redis.HSet("live:meta", "mode", "replay");
            redis.HSet("live:meta", "proprietary", o.proprietary ? "1" : "0");
            redis.HSet("live:meta", "ifos", LiveJson.Write(new List<object>(ifos)));
            redis.HSet("live:meta", "refit_after", o.refitAfter.ToString(CultureInfo.InvariantCulture));
            redis.HSet("live:meta", "added_since_fit", "0");
            redis.HSet("live:meta", "names_version", "1");
            var cwt = new Dictionary<string, object> {
                { "rows", (double)LiveTestPictures.Rows }, { "cols_per_s", (double)LiveTestPictures.Cols }, { "f_lo", LiveTestPictures.FLo }, { "f_hi", LiveTestPictures.FHi },
                { "s_floor", 3.0 }, { "s_sat", 100000.0 } };
            if (Planes == 3) cwt["betas"] = new List<object> { 3.0, 30.0, 300.0 };       // (Q planes: named by the manifest)
            redis.HSet("live:meta", "cwt", LiveJson.Write(cwt));
            redis.HSet("live:meta", "reference", Reference());
            redis.HSet("live:meta", "labels", "0");
            WriteManifest();
            foreach (string ifo in ifos) { nextOutage[ifo] = o.gps + Uniform(20, 90); nextInjection[ifo] = o.gps + Uniform(60, 240); }
            nextWave = o.gps + 10;
            redis.Added += Requested;
        }

        // the planes sent each second (bands: a min and a max each; cwt: a picture's planes): made as three - the
        // three betas - and spread over as many as asked (six: the Q planes of gravityspy_mj6, named as it names them)
        int Planes { get { return Math.Max(1, o.channels); } }

        List<object> ChannelNames(bool series)
        {
            if (Planes == 6) return new List<object> { "Q 1", "Q 3.16", "Q 10", "Q 31.6", "Q 100", "Q 316" };
            return new List<object>(LiveManifest.DefaultChannels(Planes, series));
        }

        // `per` values a sample (3 planes, or 3 channels' (min, max) pairs as 3 groups) spread over n: each new one
        // between the two old ones nearest its place, so the first and the last stay what they were (the mock's spread)
        static float[] Spread(float[] values, int per, int n)
        {
            int group = per / 3, samples = values.Length / per;
            float[] outv = new float[samples * n * group];
            int at = 0;
            for (int i = 0; i < samples * per; i += per)
                for (int j = 0; j < n; j++)
                {
                    double u = 2.0 * j / Math.Max(1, n - 1);
                    int k = Math.Min(1, (int)u);
                    double f = u - k;
                    for (int q = 0; q < group; q++) { float a = values[i + k * group + q], b = values[i + (k + 1) * group + q]; outv[at++] = (float)(a + (b - a) * f); }
                }
            return outv;
        }

        static byte[] Spread(byte[] values, int n)
        {
            int samples = values.Length / 3;
            byte[] outv = new byte[samples * n];
            int at = 0;
            for (int i = 0; i < samples * 3; i += 3)
                for (int j = 0; j < n; j++)
                {
                    double u = 2.0 * j / Math.Max(1, n - 1);
                    int k = Math.Min(1, (int)u);
                    double f = u - k;
                    outv[at++] = (byte)(values[i + k] + (values[i + k + 1] - values[i + k]) * f);
                }
            return outv;
        }

        // what the streams are, for a display that knows none by name (LiveManifest): GW words, as this is a GW sample
        void WriteManifest()
        {
            var logAxis = new Dictionary<string, object> { { "label", "frequency" }, { "units", "Hz" }, { "scale", "log" }, { "from", 1.0 }, { "to", 8192.0 } };
            var m = new Dictionary<string, byte[]>
            {
                { "_", B(LiveJson.Write(new Dictionary<string, object> { { "version", 1.0 }, { "noun", "glitch" }, { "nouns", "glitches" }, { "group", "detector" }, { "groups", "detectors" },
                                                                        { "about", "made-up LIGO-like data: Picmap's built-in test stream" } })) },
                { "triggers", B(LiveJson.Write(new Dictionary<string, object> { { "kind", "events" }, { "label", "triggers" } })) },
            };
            foreach (string ifo in ifos)
            {
                m["strain:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "series" }, { "group", ifo }, { "label", "strain (whitened)" }, { "units", "σ" }, { "layout", "minmax" } }));
                m["bands:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "series" }, { "group", ifo }, { "label", "what each beta sees above the noise" }, { "units", "σ" },
                                                                                       { "channels", ChannelNames(true) }, { "layout", "minmax" } }));
                m["cwt:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "tiles" }, { "group", ifo }, { "label", Planes == 3 ? "CWT" : "Q planes" }, { "channels", ChannelNames(false) }, { "axis", logAxis } }));
                m["qscan:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "reference" }, { "group", ifo }, { "label", "Q-transform (made up)" }, { "format", "png" }, { "axis", logAxis } }));
                m["state:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "flags" }, { "group", ifo }, { "label", "state vector" },
                    { "bits", new List<object> { new Dictionary<string, object> { { "name", "observing" }, { "good", true } }, new Dictionary<string, object> { { "name", "hardware injection" }, { "good", false } } } } }));
                // a number over time and a spectrum: the detector's range and its noise spectrum (the mock's)
                m["range:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "scalar" }, { "group", ifo }, { "label", "range" }, { "units", "Mpc" } }));
                m["psd:" + ifo] = B(LiveJson.Write(new Dictionary<string, object> { { "kind", "spectrum" }, { "group", ifo }, { "label", "PSD" }, { "units", "1/Hz" },
                    { "axis", new Dictionary<string, object> { { "label", "frequency" }, { "units", "Hz" }, { "scale", "log" }, { "from", 10.0 }, { "to", 4096.0 } } } }));
            }
            redis.HReplace("picmap:manifest", m);
        }

        // the state vector's made-up history: an outage now and then, a hardware injection more rarely
        readonly Dictionary<string, double> nextOutage = new Dictionary<string, double>(), nextInjection = new Dictionary<string, double>();
        readonly Dictionary<string, double> lastGlitch = new Dictionary<string, double>();   // the second of each detector's last glitch
        double nextWave;
        readonly Dictionary<string, double> outageUntil = new Dictionary<string, double>(), injectionUntil = new Dictionary<string, double>();
        readonly Dictionary<string, double> outageFrom = new Dictionary<string, double>(), injectionFrom = new Dictionary<string, double>();

        byte[] Flags(string ifo, double t0)
        {
            const int n = 16;
            if (t0 >= nextOutage[ifo]) { outageFrom[ifo] = t0 + Uniform(0, 1); outageUntil[ifo] = outageFrom[ifo] + Uniform(4, 8); nextOutage[ifo] = t0 + Uniform(60, 120); }
            if (t0 >= nextInjection[ifo]) { injectionFrom[ifo] = t0 + Uniform(0, 1); injectionUntil[ifo] = injectionFrom[ifo] + 2; nextInjection[ifo] = t0 + Uniform(180, 300); }
            byte[] bits = new byte[n];
            for (int k = 0; k < n; k++)
            {
                double t = t0 + k / (double)n;
                bool out_ = outageFrom.TryGetValue(ifo, out double a) && t >= a && t < outageUntil[ifo];
                bool inj = injectionFrom.TryGetValue(ifo, out double b) && t >= b && t < injectionUntil[ifo];
                bits[k] = (byte)((out_ ? 0 : 1) | (inj ? 2 : 0));
            }
            return bits;
        }

        // a made-up Q-transform of the second: the wavelet tile's energy, smoothed, in viridis
        static readonly UnityEngine.Color32[] Viridis = MakeViridis();

        static UnityEngine.Color32[] MakeViridis()
        {
            float[,] stops = { { 68, 1, 84 }, { 59, 82, 139 }, { 33, 145, 140 }, { 94, 201, 98 }, { 253, 231, 37 } };
            var lut = new UnityEngine.Color32[256];
            for (int i = 0; i < 256; i++)
            {
                float u = i / 255f * 4f;
                int k = Math.Min(3, (int)u);
                float f = u - k;
                lut[i] = new UnityEngine.Color32((byte)(stops[k, 0] + (stops[k + 1, 0] - stops[k, 0]) * f), (byte)(stops[k, 1] + (stops[k + 1, 1] - stops[k, 1]) * f), (byte)(stops[k, 2] + (stops[k + 1, 2] - stops[k, 2]) * f), 255);
            }
            return lut;
        }

        static byte[] QScan(byte[] tile)
        {
            int w = LiveTestPictures.Cols, h = LiveTestPictures.Rows;
            float[] e = new float[w * h];
            for (int i = 0; i < w * h; i++) e[i] = Math.Max(tile[3 * i], Math.Max(tile[3 * i + 1], tile[3 * i + 2]));
            byte[] rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    int n = 0;
                    for (int dy = -3; dy <= 3; dy++) { int yy = y + dy; if (yy < 0 || yy >= h) continue; for (int dx = -1; dx <= 1; dx++) { int xx = x + dx; if (xx < 0 || xx >= w) continue; sum += e[yy * w + xx]; n++; } }
                    float v = Math.Min(1f, Math.Max(0f, (sum / n - 8f) / 170f));
                    UnityEngine.Color32 c = Viridis[(int)(Math.Pow(v, 0.6) * 255)];
                    int k = (y * w + x) * 3;
                    rgb[k] = c.r; rgb[k + 1] = c.g; rgb[k + 2] = c.b;
                }
            return LiveTestPictures.Png(w, h, rgb);
        }

        string Reference()
        {
            return LiveJson.Write(new Dictionary<string, object> { { "collection", r.Collection }, { "map", r.Map }, { "map_version", (double)mapVersion } });
        }

        void WriteNames()
        {
            var h = new Dictionary<string, byte[]>();
            foreach (var kv in clusterNames) h[kv.Key] = Encoding.UTF8.GetBytes(kv.Value);
            redis.HReplace("cluster_names", h);
        }

        public void Start()
        {
            stop = false;
            thread = new Thread(Run) { IsBackground = true, Name = "Picmap test producer" };
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            redis.Added -= Requested;
        }

        // ---- values as the producer writes them ----------------------------------------------------------------

        static byte[] B(string s) { return Encoding.UTF8.GetBytes(s ?? ""); }
        static byte[] B(double v) { return B(v.ToString("R", CultureInfo.InvariantCulture)); }
        static byte[] B(long v) { return B(v.ToString(CultureInfo.InvariantCulture)); }
        static double Round(double v, int digits) { return Math.Round(v, digits, MidpointRounding.ToEven); }
        static KeyValuePair<string, byte[]> F(string k, byte[] v) { return new KeyValuePair<string, byte[]>(k, v); }

        double Uniform(double a, double b) { return a + (b - a) * rnd.NextDouble(); }

        double Gauss(double mu, double sigma)
        {
            double u1 = 1.0 - rnd.NextDouble(), u2 = rnd.NextDouble();
            return mu + sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        static int Seed(string a, double b)
        {
            unchecked
            {
                int h = (int)2166136261;
                foreach (char c in a + "|" + b.ToString("R", CultureInfo.InvariantCulture)) h = (h ^ c) * 16777619;
                return h;
            }
        }

        // ---- glitches ----------------------------------------------------------------------------------------

        // reference glitch i as a glitch of the stream: its strip, its measured duration, band and significance, and
        // per 1 s view column each plane's amplitude above the noise
        LiveTestGlitch RealGlitch(int i, double peak)
        {
            if (!decoded.TryGetValue(i, out var got))
            {
                byte[] data = File.ReadAllBytes(strips[i]);
                byte[] rgb = LiveTestPictures.ReadPng(data, out int w, out int h);
                if (rgb == null || w != 512 || h != 128) return null;
                decoded[i] = got = new KeyValuePair<byte[], byte[]>(data, rgb);
                decodedOrder.Enqueue(i);
                if (decodedOrder.Count > 200) decoded.Remove(decodedOrder.Dequeue());
            }
            byte[] px = got.Value;
            double dur = r.Num.TryGetValue("duration", out var du) ? Math.Min(0.9, Math.Max(0.01, du[i])) : 0.1;
            double fLo = r.Num.TryGetValue("f_low", out var fl) ? fl[i] : 20.0, fHi = r.Num.TryGetValue("f_high", out var fh) ? fh[i] : 500.0;
            var amp = new double[3][];
            for (int p = 0; p < 3; p++)
            {
                amp[p] = new double[128];
                for (int x = 0; x < 128; x++)
                {
                    int top = 0;
                    for (int y = 0; y < 128; y++) top = Math.Max(top, px[(y * 512 + 128 + x) * 3 + p]);
                    amp[p][x] = Math.Max(0, top - 40) / 215.0 * 6.0 * LiveTestPictures.Fade(x);   // what each beta sees above the noise, in sigma
                }
            }
            return new LiveTestGlitch {
                Real = true, Row = i, Png = got.Key, Rgb = px, Amp = amp, Gps = peak, Dur = dur, T0 = peak - dur / 2, T1 = peak + dur / 2,
                FLo = fLo, FHi = fHi, S = r.Num.TryGetValue("S", out var sv) ? Round(sv[i], 1) : 50.0 };
        }

        byte[] View(LiveTestGlitch g, double seconds, int size, string seed)
        {
            byte[] pix = LiveTestPictures.Noise(size, size, Seed(seed, seconds));
            LiveTestPictures.Draw(pix, size, size, g, g.Gps - seconds / 2, g.Gps + seconds / 2);
            return pix;
        }

        sealed class Made
        {
            public string Id;
            public LiveTestGlitch Glitch;
            public int C, Near;
            public bool Novel;
            public float[] Xyz;
            public List<KeyValuePair<string, byte[]>> Entry;
        }

        // a trigger: a class, a reference glitch of it to stand next to, a glitch (real, or a shape from its name)
        Made MakeTrigger(string ifo, double t0, Made twin, bool wave = false)
        {
            LiveTestGlitch g;
            int c, near;
            bool novel;
            if (twin != null)
            {
                // the same wave seen by another detector: within the light's travel time, at its own strength
                g = twin.Glitch.Copy();
                double shift = Uniform(-0.01, 0.01);
                g.Gps += shift; g.T0 += shift; g.T1 += shift;
                g.Amp0 *= Uniform(0.6, 1.1);
                c = twin.C; near = twin.Near; novel = twin.Novel;
            }
            else if (wave)
            {
                // an injected gravitational wave: a binary's inspiral, ending (the merger) late in this second
                double dur = Uniform(0.35, 0.8), peak = t0 + Uniform(dur + 0.05, 0.97);
                g = new LiveTestGlitch { Shape = "chirp", Wave = true, Gps = peak, Dur = dur, T0 = peak - dur, T1 = peak,
                    FLo = Uniform(25, 40), FHi = Uniform(250, 500), S = Round(Uniform(12, 60), 1), Amp0 = Uniform(0.8, 1.6) };
                c = 0; near = -1; novel = false;
            }
            else if (stripRows.Count > 0)
            {
                // a real glitch: one of the reference glitches with a strip, its peak late in this second so its 1 s
                // view spans this second and the next
                novel = rnd.NextDouble() < 0.05;
                var keys = new List<int>(stripRows.Keys);
                c = keys[rnd.Next(keys.Count)];
                near = stripRows[c][rnd.Next(stripRows[c].Count)];
                g = RealGlitch(near, t0 + Uniform(0.5, 0.98));
                if (g == null) return null;
                if (novel) near = -1;
            }
            else
            {
                novel = rnd.NextDouble() < 0.05;
                do c = rnd.Next(r.Classes.Length); while (r.OfClass[c].Count == 0);
                string shape = LiveTestPictures.ShapeOf(r.Classes[c]);
                double dur = shape == "blip" ? Uniform(0.01, 0.08) : shape == "line" ? Uniform(0.4, 0.9) : Uniform(0.5, 0.9);
                double peak = t0 + Uniform(dur / 2 + 0.02, 1 - dur / 2 - 0.02);
                double fLo, fHi;
                if (shape == "blip") { fLo = Uniform(30, 60); fHi = Uniform(300, 2000); }
                else if (shape == "line") { double f0 = new[] { 60.0, 120, 500, 1080, 1400 }[rnd.Next(5)] * Uniform(0.98, 1.02); fLo = f0 * 0.98; fHi = f0 * 1.02; }
                else { fLo = Uniform(10, 20); fHi = Uniform(35, 70); }
                double S = Round(shape != "blip" ? Uniform(8, 300) : Uniform(20, 3000), 1);
                g = new LiveTestGlitch { Shape = shape, Gps = peak, Dur = dur, T0 = peak - dur / 2, T1 = peak + dur / 2, FLo = fLo, FHi = fHi, S = S };
                near = novel ? -1 : r.OfClass[c][rnd.Next(r.OfClass[c].Count)];
            }
            string name = r.Classes[c];
            float[] xyz = new float[3];
            // beside its reference glitch, closer than the glitch nearest that one: among its own kind on the map (a
            // fixed spread put it among another class wherever the map is dense)
            double spread = near >= 0 ? Math.Min(0.015, 0.5 * r.Spacing(near)) : 0.015;
            for (int k = 0; k < 3; k++)
                xyz[k] = twin != null && g.Wave ? (float)(twin.Xyz[k] + Gauss(0, 0.015))          // beside the first detector's
                    : novel || g.Wave ? (float)Uniform(r.Lo[k], r.Hi[k]) : (float)(r.Xyz[3 * near + k] + Gauss(0, spread));
            double conf = g.Wave ? Uniform(0.85, 0.99) : novel ? Uniform(0.3, 0.55) : Uniform(0.6, 1.0);
            string tid = ifo + "-" + g.Gps.ToString("0.0000", CultureInfo.InvariantCulture);
            int cluster = novel || g.Wave ? -1 : (r.Cluster != null ? r.Cluster[near] : c);
            if (novel) novelIds.Add(tid);
            byte[] xyzBytes = new byte[12];
            Buffer.BlockCopy(xyz, 0, xyzBytes, 0, 12);
            string shown;
            lock (state) shown = g.Wave ? "Software Injection" : novel ? "" : clusterNames.TryGetValue(cluster.ToString(CultureInfo.InvariantCulture), out string nm) ? nm : name;
            var entry = new List<KeyValuePair<string, byte[]>> {
                F("id", B(tid)), F("ifo", B(ifo)), F("gps", B(Round(g.Gps, 4))), F("t0", B(Round(g.T0, 4))), F("t1", B(Round(g.T1, 4))),
                F("f_lo", B(Round(g.FLo, 2))), F("f_hi", B(Round(g.FHi, 2))), F("S", B(g.S)), F("conf", B(Round(conf, 3))), F("others", B(0)),
                F("cluster", B(cluster)), F("name", B(shown)), F("novelty", B(Round(novel ? Uniform(2.5, 6.0) : Uniform(0.4, 1.4), 3))),
                F("xyz", xyzBytes), F("pcs", r.PcsOf(near >= 0 ? near : Math.Max(0, g.Row))), F("map_version", B(mapVersion)),
                F("neighbors", B(LiveJson.Write(new List<object>(r.Nearest(xyz, 10))))), F("coinc", B("[]")),
                F("strip_url", B("glitch:" + tid + ":strip")), F("views_url", B("glitch:" + tid + ":view:{view}")) };
            if (g.Wave) entry.Add(F("kind", B("software injection")));        // what it is, when it is not a glitch
            return new Made { Id = tid, Glitch = g, C = c, Near = near, Novel = novel, Xyz = xyz, Entry = entry };
        }

        // one second of a detector: the strain's and each beta's (min, max) per ms, and the wavelet tile
        void Second(string ifo, double t0, List<LiveTestGlitch> glitches, out byte[] strain, out byte[] bands, out byte[] tile)
        {
            const int n = 1000;
            float[] s = new float[2 * n], b = new float[6 * n];
            for (int k = 0; k < n; k++)
            {
                double t = t0 + k * 0.001;
                double a = Gauss(0, 0.35);
                double lo = a - 1.9 - Math.Abs(Gauss(0, 0.3)), hi = a + 1.9 + Math.Abs(Gauss(0, 0.3));
                double[] rb = new double[6];                         // each beta's part above the noise: nothing, between glitches
                foreach (LiveTestGlitch g in glitches)
                {
                    if (g.Real)
                    {
                        int vx = (int)Math.Floor((t - (g.Gps - 0.5)) * 128);
                        if (vx >= 0 && vx < 128)
                        {
                            double e2 = 0;
                            for (int p = 0; p < 3; p++)
                            {
                                double ap = g.Amp[p][vx], w = ap * Math.Sin(2 * Math.PI * (40 + 60 * p) * t + p);
                                rb[2 * p] = Math.Min(-ap, w);
                                rb[2 * p + 1] = Math.Max(ap, w);
                                e2 += ap * ap;
                            }
                            double e = 1.3 * Math.Sqrt(e2);
                            lo -= e; hi += e;
                        }
                        continue;
                    }
                    if (g.Shape == "chirp")
                    {
                        if (g.T0 <= t && t <= g.T1)
                        {
                            // the amplitude grows as the frequency to the 2/3, the wave itself at that frequency
                            double f = LiveTestPictures.ChirpF(g, t), e = g.Amp0 * Math.Pow(f / g.FLo, 2.0 / 3.0);
                            double w = e * Math.Sin(2 * Math.PI * f * (t - g.T0));
                            lo += Math.Min(0.0, w) - 0.2 * e; hi += Math.Max(0.0, w) + 0.2 * e;
                            for (int p = 0; p < 3; p++) { rb[2 * p] -= 0.6 * e; rb[2 * p + 1] += 0.6 * e; }
                        }
                    }
                    else if (g.Shape == "blip")
                    {
                        double e = 9 * Math.Exp(-Math.Pow((t - g.Gps) / Math.Max(g.Dur / 2, 0.003), 2));
                        lo -= e; hi += e;
                        rb[0] -= e; rb[1] += e;
                    }
                    else if (g.T0 <= t && t <= g.T1)
                    {
                        double u = (t - g.T0) / (g.T1 - g.T0), e = 2.5 * Math.Sin(Math.PI * u);
                        lo -= e; hi += e;
                        if (g.Shape == "line") { rb[2] -= e; rb[3] += e; }
                        else
                        {
                            double w = e * Math.Sin(2 * Math.PI * 3 * t);
                            rb[4] += Math.Min(0, w) - 0.5 * e;
                            rb[5] += Math.Max(0, w) + 0.5 * e;
                        }
                    }
                }
                s[2 * k] = (float)lo; s[2 * k + 1] = (float)hi;
                for (int j = 0; j < 6; j++) b[6 * k + j] = (float)rb[j];
            }
            strain = new byte[s.Length * 4];
            Buffer.BlockCopy(s, 0, strain, 0, strain.Length);
            bands = new byte[b.Length * 4];
            Buffer.BlockCopy(b, 0, bands, 0, bands.Length);
            tile = LiveTestPictures.Noise(LiveTestPictures.Cols, LiveTestPictures.Rows, Seed(ifo, t0));
            foreach (LiveTestGlitch g in glitches)
            {
                if (g.Real) LiveTestPictures.Paste(tile, t0, g);
                else LiveTestPictures.Draw(tile, LiveTestPictures.Cols, LiveTestPictures.Rows, g, t0, t0 + 1);
            }
        }

        // ---- the loop ----------------------------------------------------------------------------------------

        void Run()
        {
            var clock = Stopwatch.StartNew();
            long tick = 0;
            try
            {
                while (!stop)
                {
                    double t0 = Round(o.gps + tick, 3);
                    Made wave = null;
                    var waveIds = new List<object>();
                    foreach (string ifo in ifos)
                    {
                        var glitches = new List<LiveTestGlitch>();
                        var entries = new List<Made>();
                        if (wave != null)
                        {
                            // an injected wave goes on to every detector, at the same time with the same shape
                            Made m = MakeTrigger(ifo, t0, wave);
                            m.Entry[m.Entry.FindIndex(x => x.Key == "coinc")] = F("coinc", B(LiveJson.Write(new List<object>(waveIds))));
                            waveIds.Add(m.Id);
                            glitches.Add(m.Glitch);
                            entries.Add(m);
                        }
                        else if (o.waveEvery > 0 && ifo == ifos[0] && t0 >= nextWave)
                        {
                            nextWave = t0 + Uniform(0.6, 1.4) * o.waveEvery;
                            wave = MakeTrigger(ifo, t0, null, true);
                            waveIds.Add(wave.Id);
                            glitches.Add(wave.Glitch);
                            entries.Add(wave);
                        }
                        else if (rnd.NextDouble() < o.rate / 60.0 && Alone(ifo, t0))
                        {
                            // a glitch belongs to one detector: none is copied to another, and none comes within 2 s
                            // of another detector's (its 1 s view spans two seconds): no accidental coincidence
                            Made m = MakeTrigger(ifo, t0, null);
                            if (m != null)
                            {
                                glitches.Add(m.Glitch);
                                entries.Add(m);
                                lastGlitch[ifo] = t0;
                            }
                        }
                        active[ifo].RemoveAll(g => g.Gps + 0.5 <= t0);
                        active[ifo].AddRange(glitches);
                        Second(ifo, t0, active[ifo].FindAll(g => g.Gps - 0.5 < t0 + 1), out byte[] strain, out byte[] bands, out byte[] tile);
                        byte[] qscan = QScan(tile);                                  // (from the three planes made)
                        if (Planes != 3)
                        {
                            tile = Spread(tile, Planes);
                            float[] fb = new float[bands.Length / 4];
                            Buffer.BlockCopy(bands, 0, fb, 0, bands.Length);
                            float[] wide = Spread(fb, 6, Planes);
                            bands = new byte[wide.Length * 4];
                            Buffer.BlockCopy(wide, 0, bands, 0, bands.Length);
                        }
                        Publish("strain", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("dt", B(0.001)), F("n", B(1000)), F("minmax", strain) });
                        Publish("bands", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("dt", B(0.001)), F("n", B(1000)), F("minmax", bands) });
                        Publish("cwt", ifo, t0, new List<KeyValuePair<string, byte[]>> {
                            F("t0", B(t0)), F("t1", B(t0 + 1)), F("rows", B(LiveTestPictures.Rows)), F("cols", B(LiveTestPictures.Cols)), F("rgb", tile) });
                        Publish("qscan", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("t1", B(t0 + 1)), F("png", qscan) });
                        Publish("state", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("dt", B(1.0 / 16)), F("n", B(16)), F("bits", Flags(ifo, t0)) });
                        Publish("range", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("dt", B(1.0)), F("n", B(1)), F("values", BitConverter.GetBytes((float)RangeOf(ifo, t0))) });
                        Publish("psd", ifo, t0, new List<KeyValuePair<string, byte[]>> { F("t0", B(t0)), F("n", B(256)), F("bytes", B(8)), F("values", SpectrumOf(ifo, t0, active[ifo])) });
                        foreach (Made m in entries) Trigger(ifo, m);
                        redis.XAdd("events", new List<KeyValuePair<string, byte[]>> {
                            F("kind", B("stats")), F("ifo", B(ifo)), F("gps", B(t0 + 1)), F("seconds", B(Round(Uniform(0.6, 0.75), 3))),
                            F("triggers", B(made[ifo])), F("lag", B(Round(2 + Uniform(0.5, 1.0), 2))) }, EventsLen);
                    }
                    tick++;
                    Seconds = tick;
                    if (o.seconds > 0 && tick >= o.seconds) { log(tick + " s produced: holding still"); return; }
                    long wait = tick * 1000 - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                }
            }
            catch (Exception e) { log("the producer stopped: " + e.Message); }
        }

        // -- each detector's range and noise spectrum (the mock's range_of, character_of, spectrum_of) ---------------

        static readonly double[] Reaches = { 155.0, 165.0, 55.0, 10.0, 1.2, 80.0, 80.0, 80.0 };
        readonly Dictionary<string, double> wander = new Dictionary<string, double>();

        double Reach(string ifo) { int k = Array.IndexOf(ifos, ifo); return k >= 0 && k < Reaches.Length ? Reaches[k] : 80.0; }
        bool Unlocked(string ifo, double t) { return outageFrom.TryGetValue(ifo, out double a) && t >= a && t < outageUntil[ifo]; }

        // the detector's range this second (Mpc): its reach, wandering by a few percent, 0 while it is not observing
        double RangeOf(string ifo, double t0)
        {
            wander.TryGetValue(ifo, out double w);
            wander[ifo] = w = 0.97 * w + Gauss(0, 0.01);
            return Unlocked(ifo, t0 + 0.5) ? 0.0 : Reach(ifo) * (1.0 + w);
        }

        sealed class Character
        {
            public double seisF, seisP, thermF, shotF, micro, scatter;
            public bool scatterOn;
            public readonly List<double[]> lines = new List<double[]>(), bumps = new List<double[]>();     // (where, width, height)
            public double[] wiggle = new double[3];
        }
        readonly Dictionary<string, Character> character = new Dictionary<string, Character>();

        // each detector's own noise, fixed for the run (from its name, the same every run): where its seismic wall
        // stands and how steep, its thermal and shot noise, a few broad bumps, its mains (60 Hz in America and Japan,
        // 50 Hz in Europe) and harmonics, its violin modes, its calibration lines; and its slow state
        Character CharacterOf(string ifo)
        {
            if (character.TryGetValue(ifo, out Character c)) return c;
            var r = new Random(Seed("psd:" + ifo, 0));
            Func<double, double, double> U = (a, b) => a + (b - a) * r.NextDouble();
            c = new Character();
            double mains = "VG".IndexOf(ifo[0]) >= 0 ? 50.0 : 60.0;
            double violin = ifo[0] == 'H' ? 500.0 : ifo[0] == 'L' ? 505.0 : ifo[0] == 'V' ? 450.0 : ifo[0] == 'K' ? 180.0 : ifo[0] == 'G' ? 650.0 : U(300, 700);
            for (int k = 1; k <= 4; k++) if (r.NextDouble() < (k < 3 ? 1.0 : 0.6)) c.lines.Add(new[] { mains * k, 0.3, U(3, 40) / k });
            for (int k = 1; k <= 3; k++)                                         // violin modes: a cluster of close lines, per harmonic
                for (int j = r.Next(2, 5); j > 0; j--) c.lines.Add(new[] { violin * k * U(0.99, 1.01), 0.4 * k, U(5, 60) / k });
            for (int j = r.Next(3, 7); j > 0; j--) c.lines.Add(new[] { 10 * Math.Pow(300, r.NextDouble()), 0.15, U(2, 30) });     // calibration and stray lines
            for (int j = r.Next(2, 5); j > 0; j--) c.bumps.Add(new[] { 10 * Math.Pow(200, r.NextDouble()), U(0.08, 0.25), U(0.3, 2.5) });
            c.seisF = U(14, 28); c.seisP = U(6, 10); c.thermF = U(35, 90); c.shotF = U(250, 700);
            for (int k = 0; k < 3; k++) c.wiggle[k] = U(0, 6.3);
            character[ifo] = c;
            return c;
        }

        // the noise spectrum at t0 (the power, 1/Hz, as float64: 1e-46 is below a float32) on n points log-spaced from
        // 10 to 4096 Hz, as estimated from a few seconds of data: its own shape; its state now - the microseism rising
        // and falling, scattered light coming and going, the lines breathing; the glitches and waves of these seconds
        // as excess power in their band; much higher while it is not locked; the scatter of an 8-average estimate
        byte[] SpectrumOf(string ifo, double t0, List<LiveTestGlitch> glitches, int n = 256)
        {
            Character c = CharacterOf(ifo);
            c.micro = 0.98 * c.micro + Gauss(0, 0.12);
            if (rnd.NextDouble() < (c.scatterOn ? 0.04 : 0.02)) c.scatterOn = !c.scatterOn;
            c.scatter += ((c.scatterOn ? 1.0 : 0.0) - c.scatter) * 0.15;
            wander.TryGetValue(ifo, out double w0);
            double floor = 4e-24 * 160.0 / Math.Max(1.0, Reach(ifo)) * (1.0 - w0);
            bool unlocked = Unlocked(ifo, t0 + 0.5);
            double seis = Math.Exp(c.micro);
            var recent = glitches.FindAll(g => t0 - 2 <= g.Gps && g.Gps <= t0 + 1);
            byte[] outb = new byte[n * 8];
            for (int i = 0; i < n; i++)
            {
                double f = 10.0 * Math.Pow(4096.0 / 10.0, i / (double)(n - 1)), lf = Math.Log(f);
                double v2 = Math.Pow(seis * Math.Pow(c.seisF / f, c.seisP), 2) + Math.Pow(Math.Pow(c.thermF / f, 2), 2) + 1.0 + Math.Pow(f / c.shotF, 2);
                foreach (double[] b in c.bumps) v2 *= 1.0 + b[2] * Math.Exp(-0.5 * Math.Pow((lf - Math.Log(b[0])) / b[1], 2));
                if (c.scatter > 0.01)
                {
                    // scattered light: a hump from 10 to 30-60 Hz whose reach follows the ground's motion
                    double top = 25.0 + 20.0 * seis;
                    v2 *= 1.0 + 40.0 * c.scatter * seis * Math.Pow(Math.Max(0.0, 1.0 - f / top), 2);
                }
                double v = floor * Math.Sqrt(v2);
                for (int k = 0; k < c.lines.Count; k++)
                {
                    double[] l = c.lines[k];
                    double width = Math.Max(l[1], 0.012 * l[0]);                 // at least about one bin wide
                    double breathe = 1.0 + 0.4 * Math.Sin(t0 / (20.0 + 7 * k) + c.wiggle[k % 3]);
                    v *= 1.0 + l[2] * breathe * Math.Exp(-0.5 * Math.Pow((f - l[0]) / width, 2));
                }
                foreach (LiveTestGlitch g in recent)
                    if (g.FLo * 0.8 <= f && f <= g.FHi * 1.25)
                        v *= 1.0 + Math.Min(30.0, 0.15 * Math.Sqrt(g.S > 0 ? g.S : 20.0)) * (g.Wave ? 0.6 : 1.0);
                if (unlocked) v *= 30.0 * (1.0 + Math.Pow(40.0 / f, 2));
                double est = 0;                                                  // an estimate from 8 averages: gamma(8, 1/8)
                for (int k = 0; k < 8; k++) est -= Math.Log(1.0 - rnd.NextDouble());
                Buffer.BlockCopy(BitConverter.GetBytes(v * v * est / 8.0), 0, outb, i * 8, 8);
            }
            return outb;
        }

        // no other detector's glitch in this second or the one before
        bool Alone(string ifo, double t0)
        {
            foreach (var kv in lastGlitch) if (kv.Key != ifo && t0 - kv.Value < 2) return false;
            return true;
        }

        void Publish(string kind, string ifo, double t0, List<KeyValuePair<string, byte[]>> fields)
        {
            string stream = kind + ":" + ifo;
            string id = redis.XAdd(stream, fields, o.keepSeconds);
            redis.ZAdd("index:" + stream, t0, id);
            redis.ZTrimBelow("index:" + stream, t0 - o.keepSeconds);
        }

        void Trigger(string ifo, Made m)
        {
            string tid = m.Id;
            LiveTestGlitch g = m.Glitch;
            if (g.Real)
            {
                // the glitch's own strip as stored; its four views enlarged to 512 (weber renders them at 512)
                redis.Set("glitch:" + tid + ":strip", g.Png, PngTtl);
                for (int k = 0; k < Views.Length; k++)
                {
                    byte[] big = new byte[512 * 512 * 3];
                    for (int y = 0; y < 512; y++)
                        for (int x = 0; x < 512; x++)
                        {
                            int src = ((y / 4) * 512 + k * 128 + x / 4) * 3, dst = (y * 512 + x) * 3;
                            big[dst] = g.Rgb[src]; big[dst + 1] = g.Rgb[src + 1]; big[dst + 2] = g.Rgb[src + 2];
                        }
                    redis.Set("glitch:" + tid + ":view:" + Views[k], LiveTestPictures.Png(512, 512, big), PngTtl);
                }
            }
            else
            {
                byte[] strip = new byte[512 * 128 * 3];
                for (int k = 0; k < Views.Length; k++)
                {
                    byte[] pix = View(g, double.Parse(Views[k], CultureInfo.InvariantCulture), 128, tid);
                    for (int y = 0; y < 128; y++) Buffer.BlockCopy(pix, y * 128 * 3, strip, (y * 512 + k * 128) * 3, 128 * 3);
                }
                redis.Set("glitch:" + tid + ":strip", LiveTestPictures.Png(512, 128, strip), PngTtl);
                foreach (string v in Views) redis.Set("glitch:" + tid + ":view:" + v, LiveTestPictures.Png(512, 512, View(g, double.Parse(v, CultureInfo.InvariantCulture), 512, tid)), PngTtl);
            }
            redis.XAdd("triggers", m.Entry, TriggersLen);
            made[ifo]++;
            Triggers++;
            lock (state)
            {
                if (!liveXyz.ContainsKey(tid)) liveOrder.Add(tid);
                liveXyz[tid] = m.Xyz;
                liveCluster[tid] = m.Novel || m.Glitch.Wave ? -1 : (r.Cluster != null ? r.Cluster[m.Near] : m.C);
                while (liveOrder.Count > 5000) { liveXyz.Remove(liveOrder[0]); liveCluster.Remove(liveOrder[0]); liveOrder.RemoveAt(0); }
                addedSinceFit++;
                redis.HSet("live:meta", "added_since_fit", addedSinceFit.ToString(CultureInfo.InvariantCulture));
            }
            if (o.autoRefit && addedSinceFit >= o.refitAfter) StartRefit();
            string coinc = Encoding.UTF8.GetString(m.Entry.Find(x => x.Key == "coinc").Value);
            if (coinc != "[]")
            {
                var ids = new List<object> { tid };
                ids.AddRange(LiveJson.Parse(coinc) as List<object>);
                redis.XAdd("events", new List<KeyValuePair<string, byte[]>> { F("kind", B("coinc")), F("ids", B(LiveJson.Write(ids))) }, EventsLen);
            }
        }

        // ---- requests from the display -----------------------------------------------------------------------

        static string Text(Dictionary<string, byte[]> f, string key, string or = "") { return f.TryGetValue(key, out byte[] v) ? Encoding.UTF8.GetString(v) : or; }

        void Requested(string stream, Dictionary<string, byte[]> f)
        {
            if (stream == "labels") { log("label: " + Text(f, "id") + " -> " + Text(f, "label")); return; }
            if (stream != "requests") return;
            string kind = Text(f, "kind", "view");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (kind == "view") AnswerView(Text(f, "item"), Text(f, "view", "4"));
                    else if (kind == "rename") Rename(Text(f, "cluster"), Text(f, "name").Trim());
                    else if (kind == "refit") { log("refit asked: map version " + Text(f, "map_version", "?") + " with " + Text(f, "added", "?") + " new"); StartRefit(); }
                }
                catch (Exception e) { log("a request failed: " + e.Message); }
            });
        }

        // a reference item's full view, answered after a moment as the producer would
        void AnswerView(string item, string view)
        {
            if (!r.Index.TryGetValue(item, out int i) || Array.IndexOf(Views, view) < 0) return;
            Thread.Sleep(300);
            string name = r.Code[i] >= 0 ? r.Classes[r.Code[i]] : "";
            string shape = LiveTestPictures.ShapeOf(name);
            double dur = shape == "blip" ? 0.04 : 0.8;
            double fLo = shape == "blip" ? 40 : shape == "line" ? 1060 : 12, fHi = shape == "blip" ? 1200 : shape == "line" ? 1100 : 50;
            var g = new LiveTestGlitch { Shape = shape, Gps = 0, Dur = dur, T0 = -dur / 2, T1 = dur / 2, FLo = fLo, FHi = fHi };
            redis.Set("item:" + item + ":view:" + view, LiveTestPictures.Png(512, 512, View(g, double.Parse(view, CultureInfo.InvariantCulture), 512, item)), 3600);
            log("view request answered: " + item + " " + view);
        }

        // a cluster named from the display: checked (it must exist), written, confirmed with a `names` event
        void Rename(string cid, string name)
        {
            bool printable = true;
            foreach (char ch in name) if (char.IsControl(ch)) printable = false;
            lock (state)
            {
                if (!clusterNames.ContainsKey(cid) || name.Length > 40 || !printable) { log("rename refused: " + cid + " '" + name + "'"); return; }
            }
            Thread.Sleep(300);
            lock (state)
            {
                clusterNames[cid] = name;
                namesVersion++;
                WriteNames();
                redis.HSet("live:meta", "names_version", namesVersion.ToString(CultureInfo.InvariantCulture));
            }
            redis.XAdd("events", new List<KeyValuePair<string, byte[]>> {
                F("kind", B("names")), F("names_version", B(namesVersion)), F("changed", B("[" + cid + "]")) }, EventsLen);
            log("cluster " + cid + " renamed '" + name + "' (names v" + namesVersion + ")");
        }

        void StartRefit()
        {
            if (refitting) return;
            refitting = true;
            new Thread(Refit) { IsBackground = true, Name = "Picmap test refit" }.Start();
        }

        // the map fitted again: here, turned 10 degrees about its vertical axis, the new glitches taken in, a new
        // family found and every cluster numbered anew; published as the producer should, with its progress
        void Refit()
        {
            try
            {
                double total = Math.Max(1.0, o.refitSeconds);
                var stages = new[] {
                    ("gather: " + addedSinceFit + " new glitches", -1.0, 0.05), ("map: UMAP 3-D", 0.05, 0.6),
                    ("cluster: UMAP 10-D + HDBSCAN", 0.6, 0.9), ("match: ids and names", 0.9, 0.95), ("publish", 0.95, 1.0) };
                foreach (var (stage, a, b) in stages)
                {
                    double span = b - Math.Max(0, a);
                    int steps = Math.Max(1, (int)Math.Round(span * total / 0.5));
                    for (int k = 0; k < steps && !stop; k++)
                    {
                        double p = a < 0 ? -1 : a + (b - a) * k / steps;
                        redis.XAdd("events", new List<KeyValuePair<string, byte[]>> {
                            F("kind", B("refit")), F("stage", B(stage)), F("progress", B(p.ToString("0.000", CultureInfo.InvariantCulture))), F("map_version", B(mapVersion + 1)) }, EventsLen);
                        Thread.Sleep((int)(span * total / steps * 1000));
                    }
                }
                if (stop) return;
                lock (state)
                {
                    double c = Math.Cos(Math.PI / 18), s = Math.Sin(Math.PI / 18);
                    void Turn(float[] v, int at) { double x = v[at], z = v[at + 2]; v[at] = (float)(c * x + s * z); v[at + 2] = (float)(-s * x + c * z); }
                    for (int i = 0; i < r.N; i++) Turn(r.Xyz, 3 * i);
                    foreach (string tid in liveOrder) Turn(liveXyz[tid], 0);
                    int newId = int.MinValue;
                    if (r.Cluster != null)
                    {
                        // a family found: the 120 reference glitches nearest a novel live glitch (or a random one)
                        newId = 0;
                        foreach (int v in r.Cluster) newId = Math.Max(newId, v + 1);
                        float[] centre = null;
                        for (int k = liveOrder.Count - 1; k >= 0 && centre == null; k--) if (novelIds.Contains(liveOrder[k])) centre = liveXyz[liveOrder[k]];
                        if (centre == null) { int j = rnd.Next(r.N); centre = new[] { r.Xyz[3 * j], r.Xyz[3 * j + 1], r.Xyz[3 * j + 2] }; }
                        float[] dist = new float[r.N];
                        int[] order = new int[r.N];
                        for (int i = 0; i < r.N; i++)
                        {
                            float dx = r.Xyz[3 * i] - centre[0], dy = r.Xyz[3 * i + 1] - centre[1], dz = r.Xyz[3 * i + 2] - centre[2];
                            dist[i] = dx * dx + dy * dy + dz * dz;
                            order[i] = i;
                        }
                        Array.Sort(dist, order);
                        for (int j = 0; j < 120 && j < r.N; j++) r.Cluster[order[j]] = newId;
                    }
                    // every cluster numbered anew (HDBSCAN numbers them arbitrarily at each fit); cluster_map says which
                    // old cluster each new one continues ("" for the new family), and the names follow the new numbers
                    // (a collection without clusters of its own keeps each class as its cluster, numbered and named as
                    // before: the cluster sent with a glitch is its class)
                    var old = new SortedSet<int>();
                    if (r.Cluster != null) { foreach (int v in r.Cluster) if (v >= 0) old.Add(v); }
                    else foreach (var kv in r.ClusterNames) old.Add(kv.Key);
                    var oldIds = new List<int>(old);
                    var perm = new List<int>();
                    for (int k = 0; k < oldIds.Count; k++) perm.Add(r.Cluster != null ? k : oldIds[k]);
                    if (r.Cluster != null)
                        for (int k = perm.Count - 1; k > 0; k--) { int j = rnd.Next(k + 1); int t = perm[k]; perm[k] = perm[j]; perm[j] = t; }
                    var renumber = new Dictionary<int, int>();
                    for (int k = 0; k < oldIds.Count; k++) renumber[oldIds[k]] = perm[k];
                    var clusterMap = new Dictionary<string, byte[]>();
                    var names = new Dictionary<string, string>();
                    foreach (var kv in renumber)
                    {
                        string nw = kv.Value.ToString(CultureInfo.InvariantCulture), od = kv.Key.ToString(CultureInfo.InvariantCulture);
                        clusterMap[nw] = B(kv.Key == newId ? "" : od);
                        names[nw] = kv.Key == newId ? "" : clusterNames.TryGetValue(od, out string nm) ? nm : "";
                    }
                    if (r.Cluster != null) for (int i = 0; i < r.Cluster.Length; i++) r.Cluster[i] = r.Cluster[i] >= 0 ? renumber[r.Cluster[i]] : -1;
                    foreach (string tid in liveOrder) liveCluster[tid] = renumber.TryGetValue(liveCluster[tid], out int to) ? to : -1;
                    mapVersion++;
                    int ver = mapVersion;
                    byte[] reference = new byte[r.N * 12];
                    Buffer.BlockCopy(r.Xyz, 0, reference, 0, reference.Length);
                    redis.Set("map:" + ver + ":reference", reference, 86400);
                    if (r.Cluster != null)
                    {
                        byte[] cl = new byte[r.Cluster.Length * 4];
                        Buffer.BlockCopy(r.Cluster, 0, cl, 0, cl.Length);
                        redis.Set("map:" + ver + ":clusters", cl, 86400);
                    }
                    redis.HReplace("map:" + ver + ":cluster_map", clusterMap);
                    var live = new Dictionary<string, byte[]>();
                    foreach (string tid in liveOrder)
                    {
                        byte[] v = new byte[16];
                        Buffer.BlockCopy(liveXyz[tid], 0, v, 0, 12);
                        Buffer.BlockCopy(BitConverter.GetBytes(liveCluster[tid]), 0, v, 12, 4);
                        live[tid] = v;
                    }
                    redis.HReplace("map:" + ver + ":live", live);
                    clusterNames = names;
                    WriteNames();
                    redis.HSet("live:meta", "reference", Reference());
                    addedSinceFit = 0;
                    redis.HSet("live:meta", "added_since_fit", "0");
                    namesVersion++;
                    redis.HSet("live:meta", "names_version", namesVersion.ToString(CultureInfo.InvariantCulture));
                    var changed = new List<int>();
                    foreach (string k in names.Keys) changed.Add(int.Parse(k, CultureInfo.InvariantCulture));
                    changed.Sort();
                    redis.XAdd("events", new List<KeyValuePair<string, byte[]>> {
                        F("kind", B("names")), F("names_version", B(namesVersion)), F("changed", B("[" + string.Join(",", changed) + "]")) }, EventsLen);
                    redis.XAdd("events", new List<KeyValuePair<string, byte[]>> { F("kind", B("map")), F("map_version", B(ver)) }, EventsLen);
                    log("map refitted: version " + ver + " (" + r.N + " reference, " + liveOrder.Count + " live)");
                }
            }
            catch (Exception e) { log("the refit failed: " + e.Message); }
            finally { refitting = false; }
        }
    }
}
