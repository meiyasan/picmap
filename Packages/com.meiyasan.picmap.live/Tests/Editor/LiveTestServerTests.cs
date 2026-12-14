using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace Picmap.Live.Tests
{
    /// <summary>The built-in test stream, stepped a second at a time with no thread and no waiting (Tick, RefitNow)
    /// on a small data folder made for it: three classes, each a ball of its own on the map, and their components
    /// in pcs.bytes. The seconds round a detection are kept past the rolling window and let go past their minutes;
    /// a glitch says which class it was copied from, a wave and a novel glitch do not; the rate is a Poisson count
    /// a detector, no two detectors' glitches within 1 s; a refit turns every detection, the box with the map, and
    /// lets go of the version two before; the components come from pcs.bytes; each detection's pictures are stored
    /// and counted in the memory figure.</summary>
    public class LiveTestServerTests
    {
        static readonly string[] Classes = { "Blip", "Whistle", "Scattered_Light" };
        static readonly string[] PerSecond = { "strain", "bands", "cwt", "qscan", "state", "range", "psd" };
        const int PerClass = 40, Pcs = 5;
        const double Gps = 1000000000.0;
        string root;

        [OneTimeSetUp]
        public void MakeData()
        {
            // a data folder as Picmap writes one: its map, its class field, its ids and its components
            root = Path.Combine(Path.GetTempPath(), "picmap-live-server-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "tiny");
            Directory.CreateDirectory(Path.Combine(folder, "maps"));
            Directory.CreateDirectory(Path.Combine(folder, "fields"));
            int n = Classes.Length * PerClass;
            float[] xyz = new float[3 * n], pcs = new float[n * Pcs];
            int[] code = new int[n];
            var ids = new List<object>();
            var rnd = new Random(3);
            for (int i = 0; i < n; i++)
            {
                int c = i % Classes.Length;                      // the classes' rows mixed through the file
                code[i] = c;
                // each class a ball of its own, 2 apart: one placed beside a row of it is among its own class
                xyz[3 * i] = 2f * c + (float)(rnd.NextDouble() - 0.5) * 0.3f;
                xyz[3 * i + 1] = (float)(rnd.NextDouble() - 0.5) * 0.3f;
                xyz[3 * i + 2] = 1f + (float)(rnd.NextDouble() - 0.5) * 0.3f;
                for (int j = 0; j < Pcs; j++) pcs[i * Pcs + j] = i + 1 + j / 10f;      // row i's own: i + 1, i + 1.1, ...
                ids.Add("g" + i);
            }
            File.WriteAllBytes(Path.Combine(folder, "maps", "m.bytes"), Bytes(xyz));
            File.WriteAllBytes(Path.Combine(folder, "pcs.bytes"), Bytes(pcs));
            byte[] cb = new byte[4 * n];
            Buffer.BlockCopy(code, 0, cb, 0, cb.Length);
            File.WriteAllBytes(Path.Combine(folder, "fields", "class.bytes"), cb);
            File.WriteAllText(Path.Combine(folder, "ids.json"), LiveJson.Write(ids));
            File.WriteAllText(Path.Combine(folder, "dataset.json"), LiveJson.Write(new Dictionary<string, object> {
                { "n", (double)n }, { "n_pcs", (double)Pcs },
                { "maps", new List<object> { new Dictionary<string, object> { { "name", "m" }, { "file", "maps/m.bytes" }, { "dims", 3.0 } } } },
                { "fields", new List<object> { new Dictionary<string, object> { { "name", "class" }, { "type", "category" }, { "file", "fields/class.bytes" }, { "categories", new List<object>(Classes) } } } } }));
        }

        [OneTimeTearDown]
        public void DropData()
        {
            if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
        }

        static byte[] Bytes(float[] f) { byte[] b = new byte[4 * f.Length]; Buffer.BlockCopy(f, 0, b, 0, b.Length); return b; }

        LiveTestReference Reference() { return LiveTestReference.Load(root, "tiny", "m", "class"); }

        static LiveTestOptions Options(string ifos, float rate, float waveEvery = 0f)
        {
            return new LiveTestOptions { ifos = ifos, rate = rate, waveEvery = waveEvery, channels = 3, seed = 11, strips = "", gps = Gps,
                                         keepSeconds = 20, keepAround = 2, keepAroundMinutes = 120f };
        }

        // a producer without each trigger's own pictures, which are most of the work and which these tests do not
        // look at (EachDetectionsPicturesAreStoredAndCounted does)
        static LiveTestProducer Producer(LiveTestRedis redis, LiveTestOptions o, LiveTestReference r)
        {
            return new LiveTestProducer(redis, o, r, null) { Pictures = false };
        }

        static void Run(LiveTestProducer p, long from, long to) { for (long t = from; t < to; t++) p.Tick(t); }

        // a trigger as it was written: its fields by name
        sealed class Sent
        {
            public string Id, Ifo;
            public Dictionary<string, byte[]> F = new Dictionary<string, byte[]>();
            public string Text(string k) { return F.TryGetValue(k, out byte[] v) ? Encoding.UTF8.GetString(v) : null; }
            public double Num(string k) { return double.Parse(Text(k), CultureInfo.InvariantCulture); }
            public double Gps { get { return Num("gps"); } }
            public int Version { get { return (int)Num("map_version"); } }
            public bool Has(string k) { return F.ContainsKey(k); }
            public float[] Floats(string k) { byte[] b = F[k]; float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
        }

        static List<Sent> Triggers(LiveTestRedis redis)
        {
            var got = new List<Sent>();
            foreach (var e in redis.XEntries("triggers"))
            {
                var s = new Sent();
                foreach (var f in e.Value) s.F[f.Key] = f.Value;
                s.Id = s.Text("id");
                s.Ifo = s.Text("ifo");
                got.Add(s);
            }
            return got;
        }

        static double SecondOf(LiveTestRedis redis, string stream, string id)
        {
            foreach (var e in redis.XEntries(stream))
                if (e.Key == id) foreach (var f in e.Value) if (f.Key == "t0") return double.Parse(Encoding.UTF8.GetString(f.Value), CultureInfo.InvariantCulture);
            return double.NaN;
        }

        // the reference row nearest p on the map as it is now
        static int Nearest(LiveTestReference r, float[] p)
        {
            int best = -1;
            double d = double.MaxValue;
            for (int i = 0; i < r.N; i++)
            {
                double dx = r.Xyz[3 * i] - p[0], dy = r.Xyz[3 * i + 1] - p[1], dz = r.Xyz[3 * i + 2] - p[2], e = dx * dx + dy * dy + dz * dz;
                if (e < d) { d = e; best = i; }
            }
            return best;
        }

        // a refit's turn, as the producer turns: 10 degrees about the vertical axis
        static float[] Turned(float[] p, int times)
        {
            double c = Math.Cos(Math.PI / 18), s = Math.Sin(Math.PI / 18);
            float[] v = (float[])p.Clone();
            for (int k = 0; k < times; k++) { double x = v[0], z = v[2]; v[0] = (float)(c * x + s * z); v[2] = (float)(-s * x + c * z); }
            return v;
        }

        [Test]
        public void KeptEntriesOutliveBothTrimsUntilLetGoAsOftenAsKept()
        {
            var redis = new LiveTestRedis();
            var ids = new List<string>();
            for (int t = 0; t < 400; t++)
            {
                ids.Add(redis.XAdd("cwt:H1", new List<KeyValuePair<string, byte[]>> { new KeyValuePair<string, byte[]>("t0", Encoding.UTF8.GetBytes(t.ToString(CultureInfo.InvariantCulture))),
                                                                                     new KeyValuePair<string, byte[]>("rgb", new byte[100]) }, 50));
                redis.ZAdd("index:cwt:H1", t, ids[t]);
                if (t == 10) Assert.That(redis.KeepByScore("index:cwt:H1", "cwt:H1", 8, 10), Is.EqualTo(ids.GetRange(8, 3)), "the seconds 8 to 10 found through the index");
                redis.ZTrimBelow("index:cwt:H1", t - 50);
            }
            redis.Keep("cwt:H1", ids[9]);                                                   // second 9 kept twice (two detections)
            redis.Keep("index:cwt:H1", ids[9]);
            List<string> left = redis.XIds("cwt:H1");
            Assert.That(left.GetRange(0, 3), Is.EqualTo(ids.GetRange(8, 3)), "the kept entries stay, oldest first");
            Assert.That(left, Has.No.Member(ids[7]).And.No.Member(ids[11]).And.No.Member(ids[0]), "the others as old are trimmed");
            Assert.That(left.Count - 3, Is.InRange(50, 150), "the rolling length counts only the entries not kept");
            Assert.That(redis.ZRangeByScore("index:cwt:H1", 0, 348), Is.EqualTo(ids.GetRange(8, 3)), "the index keeps the kept members below its trim");
            Assert.That(redis.ZCard("index:cwt:H1"), Is.EqualTo(3 + 51));
            long sum = 0;
            foreach (var e in redis.XEntries("cwt:H1")) foreach (var f in e.Value) sum += f.Key.Length + f.Value.Length;
            Assert.That(redis.StreamBytes, Is.EqualTo(sum), "the bytes held follow the trims");
            Assert.That(redis.KeptBytes, Is.EqualTo(3 * (2 + 2 + 100 + 3)).Within(3), "the kept bytes, the entries' own");

            foreach (int t in new[] { 8, 9, 10 }) { redis.LetGo("cwt:H1", ids[t]); redis.LetGo("index:cwt:H1", ids[t]); }
            Assert.That(redis.IsKept("cwt:H1", ids[9]), Is.True, "kept twice, let go once: still kept");
            Assert.That(redis.IsKept("cwt:H1", ids[8]), Is.False);
            for (int t = 400; t < 520; t++)
            {
                string id = redis.XAdd("cwt:H1", new List<KeyValuePair<string, byte[]>> { new KeyValuePair<string, byte[]>("t0", Encoding.UTF8.GetBytes(t.ToString(CultureInfo.InvariantCulture))) }, 50);
                redis.ZAdd("index:cwt:H1", t, id);
                redis.ZTrimBelow("index:cwt:H1", t - 50);
            }
            left = redis.XIds("cwt:H1");
            Assert.That(left, Has.Member(ids[9]).And.No.Member(ids[8]).And.No.Member(ids[10]), "let go: trimmed as any other");
            Assert.That(redis.ZRangeByScore("index:cwt:H1", 0, 400), Is.EqualTo(new List<string> { ids[9] }));
            Assert.That(redis.KeptIn("cwt:H1"), Is.EqualTo(1));
        }

        [Test]
        public void TheSecondsRoundADetectionStayPastTheRollingWindowAndTheOthersGo()
        {
            var redis = new LiveTestRedis();
            LiveTestOptions o = Options("H1,L1", 6f);
            var p = Producer(redis, o, Reference());
            const int ticks = 300;
            Run(p, 0, ticks);
            double last = Gps + ticks - 1;
            List<Sent> sent = Triggers(redis);
            Assert.That(sent.Count, Is.GreaterThan(5));
            var seconds = new Dictionary<string, List<double>> { { "H1", new List<double>() }, { "L1", new List<double>() } };
            foreach (Sent t in sent) seconds[t.Ifo].Add(Math.Floor(t.Gps));
            int checkedOld = 0;
            foreach (Sent t in sent)
            {
                double s = Math.Floor(t.Gps);
                if (s > last - o.keepSeconds - 110 || s < Gps + 2) continue;      // (those the rolling window let go, with two seconds before them)
                checkedOld++;
                foreach (string kind in PerSecond)
                {
                    string stream = kind + ":" + t.Ifo;
                    List<string> kept = redis.ZRangeByScore("index:" + stream, s - 2, s + 2);
                    Assert.That(kept.Count, Is.EqualTo(5), stream + " round " + t.Id + ": its second and two on each side");
                    List<string> held = redis.XIds(stream);
                    foreach (string id in kept)
                    {
                        Assert.That(held, Has.Member(id), stream + ": the entry its index names is there");
                        Assert.That(redis.IsKept(stream, id), Is.True);
                        Assert.That(SecondOf(redis, stream, id), Is.InRange(s - 2, s + 2));
                    }
                }
            }
            Assert.That(checkedOld, Is.GreaterThan(3), "detections older than the rolling window");
            // an old second with no detection of that detector near it: gone from the index and from the stream
            int gone = 0;
            foreach (string ifo in seconds.Keys)
                for (double u = Gps + 3; u < last - o.keepSeconds - 110; u++)
                {
                    if (seconds[ifo].Exists(s => Math.Abs(s - u) <= 2)) continue;
                    gone++;
                    foreach (string kind in PerSecond)
                    {
                        string stream = kind + ":" + ifo;
                        Assert.That(redis.ZRangeByScore("index:" + stream, u, u), Is.Empty, stream + " at " + u);
                        Assert.That(redis.XLen(stream) - redis.KeptIn(stream), Is.LessThanOrEqualTo(o.keepSeconds + 100), stream + ": the rolling length");
                    }
                    foreach (var e in redis.XEntries("cwt:" + ifo))
                        foreach (var f in e.Value)
                            if (f.Key == "t0") Assert.That(double.Parse(Encoding.UTF8.GetString(f.Value), CultureInfo.InvariantCulture), Is.Not.EqualTo(u));
                }
            Assert.That(gone, Is.GreaterThan(10), "old seconds with no detection near");
            Assert.That(p.Kept, Is.EqualTo(sent.Count), "every detection's seconds kept (all within the two hours)");
        }

        [Test]
        public void TheSecondsKeptAreLetGoOnceTheirDetectionIsOlderThanItsMinutes()
        {
            var redis = new LiveTestRedis();
            LiveTestOptions o = Options("H1", 12f);
            o.keepSeconds = 10;
            o.keepAround = 1;
            o.keepAroundMinutes = 1f;
            var p = Producer(redis, o, Reference());
            const int ticks = 200;
            Run(p, 0, ticks);
            double last = Gps + ticks - 1;
            var young = new List<double>();
            foreach (Sent t in Triggers(redis)) if (Math.Floor(t.Gps) >= last - 60) young.Add(Math.Floor(t.Gps));
            Assert.That(young.Count, Is.GreaterThan(2));
            Assert.That(p.Kept, Is.EqualTo(young.Count), "only those of the last minute still keep their seconds");
            foreach (string kind in PerSecond)
            {
                string index = "index:" + kind + ":H1";
                foreach (string id in redis.ZRangeByScore(index, double.NegativeInfinity, last - o.keepSeconds - 1))
                {
                    double s = SecondOf(redis, kind + ":H1", id);
                    Assert.That(young.Exists(y => Math.Abs(y - s) <= 1), Is.True, index + ": a second older than the rolling window, " + s + ", is round a detection of the last minute");
                }
            }
            // the minutes set to none while it runs: everything let go at the next second
            var now = new LiveTestOptions();
            now.TakeLive(o);
            now.keepAroundMinutes = 0f;
            o.TakeLive(now);
            p.Tick(ticks);
            Assert.That(p.Kept, Is.Zero);
            foreach (string kind in PerSecond) Assert.That(redis.KeptIn(kind + ":H1") + redis.KeptIn("index:" + kind + ":H1"), Is.Zero, kind);
            Assert.That(redis.KeptBytes, Is.Zero);
        }

        [Test]
        public void AGlitchSaysTheClassItWasCopiedFromAWaveAndANovelOneSayNone()
        {
            var redis = new LiveTestRedis();
            LiveTestReference r = Reference();
            var p = Producer(redis, Options("H1,L1", 20f, 15f), r);
            Run(p, 0, 240);
            int glitches = 0, waves = 0, novel = 0;
            foreach (Sent t in Triggers(redis))
            {
                float[] pcs = t.Floats("pcs");
                Assert.That(pcs.Length, Is.EqualTo(Pcs), "as many components as the reference has");
                if (t.Text("kind") == "software injection")
                {
                    waves++;
                    Assert.That(t.Has("truth_name"), Is.False, t.Id + ": a wave has no true class");
                    Assert.That(pcs, Has.All.EqualTo(0f), "nor components");
                    continue;
                }
                if (t.Num("novelty") >= 2.5)
                {
                    novel++;
                    Assert.That(t.Has("truth_name"), Is.False, t.Id + ": a novel glitch, placed at random, has none");
                    Assert.That(t.Text("name"), Is.Empty);
                    Assert.That(t.Num("cluster"), Is.EqualTo(-1));
                    Assert.That(pcs, Has.All.EqualTo(0f));
                    continue;
                }
                glitches++;
                string truth = t.Text("truth_name");
                Assert.That(truth, Is.Not.Null, t.Id + ": a glitch says its true class");
                // the row it was copied from, by its components (row i's first is i + 1): that row's own class
                int row = (int)Math.Round(pcs[0] - 1);
                Assert.That(pcs[1], Is.EqualTo(row + 1.1f).Within(1e-4), "a reference row's components, whole");
                Assert.That(truth, Is.EqualTo(Classes[r.Code[row]]), t.Id + ": the class of its source row");
                Assert.That(t.Text("name"), Is.EqualTo(truth), "named after its class (no clusters of its own)");
                Assert.That(Classes[r.Code[Nearest(r, t.Floats("xyz"))]], Is.EqualTo(truth), t.Id + ": placed among its own class");
            }
            Assert.That(glitches, Is.GreaterThan(20));
            Assert.That(waves, Is.GreaterThanOrEqualTo(2 * 8), "a wave in both detectors, about every 15 s");
            Assert.That(waves % 2, Is.Zero, "a wave and its twin");
            Assert.That(novel, Is.GreaterThan(0), "some novel glitches (one in twenty)");
        }

        [Test]
        public void TheRateIsAPoissonCountAndNoTwoDetectorsGlitchWithinASecond()
        {
            // one detector: as many as asked, several in a second at times
            var redis = new LiveTestRedis();
            var p = Producer(redis, Options("H1", 30f), Reference());
            const int ticks = 300;
            Run(p, 0, ticks);
            List<Sent> sent = Triggers(redis);
            Assert.That(sent.Count, Is.InRange(120, 180), "30 a minute over 5 minutes: 150");
            var perSecond = new Dictionary<double, int>();
            var ids = new HashSet<string>();
            foreach (Sent t in sent)
            {
                double s = Math.Floor(t.Gps);
                Assert.That(t.Gps - s, Is.GreaterThan(0.0).And.LessThan(1.0), "each at its own time in its second");
                perSecond.TryGetValue(s, out int k);
                perSecond[s] = k + 1;
                Assert.That(ids.Add(t.Id), Is.True, "one id each");
            }
            Assert.That(perSecond.Values, Has.Some.GreaterThanOrEqualTo(2), "several glitches in one second");

            // three detectors: each its own, none within 1 s of another's
            redis = new LiveTestRedis();
            LiveTestOptions o = Options("H1,L1,V1", 30f);
            p = Producer(redis, o, Reference());
            Run(p, 0, 200);
            sent = Triggers(redis);
            foreach (string ifo in new[] { "H1", "L1", "V1" }) Assert.That(sent.FindAll(t => t.Ifo == ifo).Count, Is.GreaterThan(10), ifo);
            for (int a = 0; a < sent.Count; a++)
                for (int b = a + 1; b < sent.Count; b++)
                    if (sent[a].Ifo != sent[b].Ifo)
                        Assert.That(Math.Abs(sent[a].Gps - sent[b].Gps), Is.GreaterThanOrEqualTo(1.0), sent[a].Id + " and " + sent[b].Id);

            // the rate changed while it runs (as the Source page does): from the next second on
            var none = new LiveTestOptions();
            none.TakeLive(o);
            none.rate = 0f;
            none.ifos = "G1";
            o.TakeLive(none);
            Assert.That(o.ifos, Is.EqualTo("H1,L1,V1"), "the detectors wait for the next Start");
            Run(p, 200, 230);
            Assert.That(Triggers(redis).Count, Is.EqualTo(sent.Count), "none since");
        }

        [Test]
        public void ARefitTurnsEveryDetectionAndTheBoxAndLetsGoOfTheVersionTwoBefore()
        {
            var redis = new LiveTestRedis();
            LiveTestReference r = Reference();
            var p = Producer(redis, Options("H1,L1", 20f, 10f), r);
            Run(p, 0, 40);
            float[] lo = (float[])r.Lo.Clone(), hi = (float[])r.Hi.Clone();
            p.RefitNow();
            Assert.That(p.MapVersion, Is.EqualTo(2));
            Dictionary<string, byte[]> live = redis.HGetAll("map:2:live");
            List<Sent> before = Triggers(redis);
            Assert.That(before.Count, Is.GreaterThan(10));
            foreach (Sent t in before)
            {
                Assert.That(live.ContainsKey(t.Id), Is.True, t.Id + " re-placed");
                float[] at = new float[3];
                Buffer.BlockCopy(live[t.Id], 0, at, 0, 12);
                Assert.That(at, Is.EqualTo(Turned(t.Floats("xyz"), 1)).Within(1e-5f), t.Id + ": turned with the map");
            }
            // the box the turned map fills
            var box = new LiveTestReference { N = r.N, Xyz = r.Xyz };
            box.Box();
            Assert.That(r.Lo, Is.EqualTo(box.Lo));
            Assert.That(r.Hi, Is.EqualTo(box.Hi));
            Assert.That(r.Lo[0] != lo[0] || r.Hi[0] != hi[0] || r.Lo[2] != lo[2] || r.Hi[2] != hi[2], Is.True, "the box turned with the map");

            Run(p, 40, 80);
            List<Sent> after = Triggers(redis).FindAll(t => !before.Exists(b => b.Id == t.Id));
            Assert.That(after.Count, Is.GreaterThan(5));
            foreach (Sent t in after)
            {
                Assert.That(t.Version, Is.EqualTo(2), t.Id);
                if (t.Has("truth_name")) Assert.That(Classes[r.Code[Nearest(r, t.Floats("xyz"))]], Is.EqualTo(t.Text("truth_name")), t.Id + ": placed on the turned map");
                float[] w = t.Floats("xyz");
                for (int k = 0; k < 3; k++) Assert.That(w[k], Is.InRange(r.Lo[k] - 0.1f, r.Hi[k] + 0.1f), t.Id + ": within the turned box");
            }
            p.RefitNow();
            p.RefitNow();
            Assert.That(p.MapVersion, Is.EqualTo(4));
            live = redis.HGetAll("map:4:live");
            foreach (Sent t in Triggers(redis))
            {
                Assert.That(live.ContainsKey(t.Id), Is.True, t.Id);
                float[] at = new float[3];
                Buffer.BlockCopy(live[t.Id], 0, at, 0, 12);
                Assert.That(at, Is.EqualTo(Turned(t.Floats("xyz"), 4 - t.Version)).Within(1e-4f), t.Id);
            }
            foreach (string part in new[] { "live", "reference", "cluster_map" })
            {
                Assert.That(redis.Exists("map:2:" + part), Is.False, "map:2:" + part + " let go");
                Assert.That(redis.Exists("map:3:" + part) && redis.Exists("map:4:" + part), Is.True, "map:3 and map:4:" + part + " kept");
            }
        }

        [Test]
        public void RefitsWhileTriggersAreWrittenLeaveNoneBehind()
        {
            // refits on another thread while seconds are made: each trigger goes out in the version it is placed on
            // or turned on to the next, and every one is in the newest map:<v>:live, turned from its own version
            var redis = new LiveTestRedis();
            var p = Producer(redis, Options("H1,L1", 60f, 5f), Reference());
            Exception failed = null;
            int refitted = 0;
            var done = new ManualResetEventSlim(false);
            var refits = new Thread(() =>
            {
                try { while (!done.IsSet) { p.RefitNow(); Interlocked.Increment(ref refitted); Thread.Sleep(2); } }
                catch (Exception e) { failed = e; }
            });
            refits.Start();
            // (40 seconds at least, and on until a few refits came while it ran)
            for (long t = 0; t < 40 || (Volatile.Read(ref refitted) < 4 && t < 4000); t++) p.Tick(t);
            done.Set();
            refits.Join();
            Assert.That(failed, Is.Null);
            Assert.That(refitted, Is.GreaterThan(3), "refits while it ran");
            p.RefitNow();
            int v = p.MapVersion;
            Assert.That(v, Is.EqualTo(2 + refitted));
            Dictionary<string, byte[]> live = redis.HGetAll("map:" + v + ":live");
            List<Sent> sent = Triggers(redis);
            Assert.That(sent.Count, Is.GreaterThan(5));
            foreach (Sent t in sent)
            {
                Assert.That(live.ContainsKey(t.Id), Is.True, t.Id);
                float[] at = new float[3];
                Buffer.BlockCopy(live[t.Id], 0, at, 0, 12);
                Assert.That(at, Is.EqualTo(Turned(t.Floats("xyz"), v - t.Version)).Within(1e-4f), t.Id + " of version " + t.Version);
            }
        }

        [Test]
        public void TheComponentsComeFromPcsBytes()
        {
            LiveTestReference r = Reference();
            Assert.That(r.Pcs, Is.Not.Null, "pcs.bytes read when there is no features_pcs50.bytes");
            Assert.That(r.PcsWidth, Is.EqualTo(Pcs), "as many a glitch as n_pcs says");
            byte[] b = r.PcsOf(7);
            float[] f = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, f, 0, b.Length);
            Assert.That(f, Is.EqualTo(new[] { 8f, 8.1f, 8.2f, 8.3f, 8.4f }).Within(1e-5f));
            Assert.That(r.PcsOf(-1), Has.All.EqualTo((byte)0), "none: zeros");
        }

        [Test]
        public void EachDetectionsPicturesAreStoredAndCounted()
        {
            // with its pictures, as the stream runs: each trigger's strip and four views where its entry says, and
            // the memory figure counting them beside the streams
            var redis = new LiveTestRedis();
            var p = new LiveTestProducer(redis, Options("H1", 60f), Reference(), null);
            Assert.That(p.Pictures, Is.True, "on unless turned off");
            Run(p, 0, 8);
            List<Sent> sent = Triggers(redis);
            Assert.That(sent.Count, Is.GreaterThan(2));
            long pictures = 0;
            foreach (Sent t in sent)
            {
                Assert.That(t.Text("strip_url"), Is.EqualTo("glitch:" + t.Id + ":strip"));
                byte[] strip = redis.Get(t.Text("strip_url"));
                Assert.That(strip, Is.Not.Null, t.Id + ": its strip");
                pictures += strip.Length;
                foreach (string view in new[] { "0.5", "1", "2", "4" })
                {
                    byte[] b = redis.Get(t.Text("views_url").Replace("{view}", view));
                    Assert.That(b, Is.Not.Null, t.Id + ": its view " + view);
                    pictures += b.Length;
                }
            }
            Assert.That(redis.StringBytes, Is.EqualTo(pictures), "the strings held: the pictures alone, before any refit");
            long seconds = 0;
            foreach (string kind in PerSecond) foreach (var e in redis.XEntries(kind + ":H1")) foreach (var f in e.Value) seconds += f.Key.Length + f.Value.Length;
            Assert.That(redis.StreamBytes, Is.GreaterThan(seconds), "the streams held: the seconds, the triggers and the events");
        }
    }
}
