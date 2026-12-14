using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>A second's worth of one stream, as the store takes it: the entry's text fields parsed into a header
    /// (type, ifo, t0, dt, n, t1, rows, cols, history, ms) and its binary field as the payload.</summary>
    public class LiveMessage
    {
        public Dictionary<string, object> header;
        public byte[] payload;
        public string Type { get { return header.Str("type"); } }
    }

    /// <summary>One second of one detector, as the server sent it.</summary>
    public class LiveSecond
    {
        public double t0, dt = 0.001;
        public float[] strain;        // (min, max) per dt step
        public float[] bands;         // (min, max) of each channel per dt step
        public int channels = 3;      // how many channels `bands` holds (three unless the message says otherwise)
        public byte[] cwt;            // rows x cols x planes, row 0 the highest frequency
        public int planes = 3;        // how many planes a pixel of `cwt` holds (three unless the payload holds more)
        public byte[] reference;      // the reference picture of this second, as sent (a PNG), from a `reference` stream
        public float[] scalar;        // one value a sample, from a `scalar` stream (a detector's range, say)
        public double scalarDt;
        public byte[] flags;          // one byte a sample, each bit a flag, from a `flags` stream (see LiveManifest)
        public double flagsDt;
        public int flagsBytes = 1;    // bytes a sample (1, 2 or 4, low byte first): a state vector of up to 32 bits
        /// <summary>How many samples of flags this second holds.</summary>
        public int FlagCount { get { return flags == null ? 0 : flags.Length / Math.Max(1, flagsBytes); } }
        /// <summary>The state word of sample k.</summary>
        public uint Flag(int k)
        {
            int w = Math.Max(1, flagsBytes), at = k * w;
            uint v = 0;
            for (int i = 0; i < w && i < 4 && at + i < flags.Length; i++) v |= (uint)flags[at + i] << (8 * i);
            return v;
        }
        public int rows, cols;
        public bool history;          // came from a range request
    }

    /// <summary>A trigger: a glitch the server found, where, what it may be, where it goes on the map.</summary>
    public class LiveTrigger
    {
        public string id, ifo, cls, clusterName, run, stripUrl, viewsUrl, overlayUrl;
        public string kind = "";    // what it is, in the source's own words when it says ("gravitational wave"); "": the source's usual thing
        public double gps, t0, t1, fLo, fHi, S, p, novelty;
        public int cluster;
        public Vector3 xyz;
        public bool hasXyz;
        public readonly List<string> neighbors = new List<string>();
        public float[] pcs;           // its principal components in the reference's basis (sent as `pcs`), or null
        public readonly List<KeyValuePair<string, double>> probs = new List<KeyValuePair<string, double>>();   // most likely first
        public readonly List<string> coinc = new List<string>();     // triggers in other detectors within 30 ms
        public bool untrained;        // a detector the models were not trained on: class and cluster not to be trusted
        public bool novel;
        public int mapVersion = 1;    // the fit it was placed in: its xyz and cluster are that fit's
        public string userLabel;      // what the user said it is (sent to the server)
        public string gravityspyId;   // the source's own, when the glitch is one of the Gravity Spy catalogue's
        public string truth;          // what it really is, when the source knows (labelled data): its class's name

        /// <summary>Where it landed on the map shown, when it is scored (a truth, an ordinary glitch, not novel, on
        /// the map; see PicmapLive.PlacedAmong): the class most of its nearest reference glitches have ("" when not
        /// scored), how many of them have it and of how many with a class.</summary>
        public string placedAmong = "";
        public int placedVotes, placedOf;
        /// <summary>Whether it landed among glitches of its own class (its truth); null: not scored.</summary>
        public bool? placedRight;
        [System.NonSerialized] public int placedFor = -1;     // the map's places it was scored on (PicmapLive counts them); -1: to be scored

        /// <summary>Two class names alike: "_" and spaces, case and the ends aside ("Low_Frequency_Blip" is "low frequency blip").</summary>
        public static bool SameClass(string a, string b)
        {
            return string.Equals((a ?? "").Replace('_', ' ').Trim(), (b ?? "").Replace('_', ' ').Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Found by this detector: its own, or one of a list ("a,b": found by several detectors at once).</summary>
        public bool Seen(string by)
        {
            if (ifo == by) return true;
            if (string.IsNullOrEmpty(ifo) || string.IsNullOrEmpty(by) || ifo.IndexOf(',') < 0) return false;
            foreach (string one in ifo.Split(',')) if (one.Trim() == by) return true;
            return false;
        }
        /// <summary>Its stage as the source sends it: "preliminary" (found on a little future data: its box and class
        /// may change, no place on the map yet), "final", or "" (a source that sends each trigger once, final).
        /// The same id sent again replaces it; "retracted" removes it.</summary>
        public string stage = "";
        public bool Preliminary { get { return stage == "preliminary"; } }
        [System.NonSerialized] public bool counted;
        /// <summary>The train of blips it is part of (see LiveTrain), or null.</summary>
        [System.NonSerialized] public LiveTrain train;
        public string coincId;        // the coincidence it is part of (its source's id), or null   // counted once towards the next refit (its first place on the map)

        /// <summary>Its Gravity Spy ID: the catalogue's when the source gives one (`gravityspy_id`), else one made
        /// here in the same form - ten letters and digits - from what the detection is (its detector and time), so
        /// the same detection always gets the same ID.</summary>
        public string GravitySpyId { get { return !string.IsNullOrEmpty(gravityspyId) ? gravityspyId : MadeId(id); } }

        const string IdLetters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

        /// <summary>A Gravity Spy-like ID (ten of [0-9A-Za-z]) made from a key: the same key, the same ID.</summary>
        public static string MadeId(string key)
        {
            ulong h = 14695981039346656037UL;                  // FNV-1a, 64 bits
            foreach (char c in key ?? "") { h ^= c; h *= 1099511628211UL; }
            var id = new char[10];
            for (int k = 0; k < 10; k++)
            {
                if (k == 5) { h ^= h >> 29; h *= 0xbf58476d1ce4e5b9UL; h ^= h >> 32; }       // (a second mix for the last five)
                id[k] = IdLetters[(int)(h % 62UL)];
                h /= 62UL;
            }
            return new string(id);
        }

        /// <summary>What it is, in words: its class; "Unrecognized · Blip?" when it is far from every known
        /// glitch (novel), with the known class it is nearest to; "Between classes" when it is near known glitches that do not agree on one class (the
        /// source's "no cluster"); "New family" for a cluster found live that has no name yet.</summary>
        public string Label
        {
            get
            {
                if (!string.IsNullOrEmpty(userLabel)) return userLabel.Replace('_', ' ');
                // one of several blips in a row in its detector: the repetition is the class, not each blip's own
                if (train != null) return LiveTrain.Name;
                // one alone reads as the single kind, whatever its class says (one cannot show a repetition); it
                // becomes part of a train when another follows within the gap
                string own = OwnLabel;
                return LiveTrain.Single.Length > 0 && LiveTrain.IsMember(own) ? LiveTrain.Single : own;
            }
        }

        /// <summary>In a cluster the source found among the live glitches and nobody has named yet: a suggested
        /// new class, to be named or dismissed.</summary>
        public bool NewFamily { get { return cluster >= 0 && cls == "(unnamed)" && string.IsNullOrEmpty(userLabel); } }

        /// <summary>The word for a glitch far from every known one, in no family: never a class of its own.</summary>
        public const string UnrecognizedName = "Unrecognized";
        /// <summary>Far from every known glitch, in no family, not named by the user.</summary>
        public bool Unrecognized { get { return novel && cluster < 0 && string.IsNullOrEmpty(userLabel); } }
        /// <summary>The known class it is nearest to, as the display reckons it (its reference neighbours'); the
        /// source's most likely class wins when it sends one.</summary>
        public string nearest;
        /// <summary>The known class it is nearest to: the source's most likely, else its neighbours' ("" none).</summary>
        public string Nearest
        {
            get
            {
                string n = probs.Count > 0 ? probs[0].Key : nearest;
                return string.IsNullOrEmpty(n) || n == "no cluster" || n == "(unnamed)" ? "" : n.Replace('_', ' ');
            }
        }

        /// <summary>What it is by itself, without the blips round it (its class; see Label).</summary>
        public string OwnLabel
        {
            get
            {
                if (!string.IsNullOrEmpty(userLabel)) return userLabel.Replace('_', ' ');
                // (far from every known glitch, but perhaps in a family found among the live ones: then that family)
                if (novel && cluster < 0) return Nearest.Length > 0 ? UnrecognizedName + " · " + Nearest + "?" : UnrecognizedName;
                if (string.IsNullOrEmpty(cls) || cls == "no cluster") return "Between classes";
                // a cluster with no name yet: a family found among the live glitches, not one known before
                if (NewFamily) return "New family";
                return cls.Replace('_', ' ');
            }
        }

    }

    /// <summary>
    /// What came in, for the range of time kept: each detector's seconds and every trigger. Held in memory
    /// only - nothing is written anywhere (the data may be proprietary).
    /// </summary>
    public class LiveStore
    {
        readonly Dictionary<string, SortedList<double, LiveSecond>> seconds = new Dictionary<string, SortedList<double, LiveSecond>>();
        readonly List<LiveTrigger> triggers = new List<LiveTrigger>();           // by time
        readonly Dictionary<string, LiveTrigger> byId = new Dictionary<string, LiveTrigger>();

        /// <summary>The newest second's end, and the oldest kept second's start (GPS); NaN when empty.</summary>
        public double Newest { get; private set; } = double.NaN;
        bool fromSeconds;             // Newest set by data seconds; without any (an archive), by the triggers
        readonly Dictionary<string, long> newestMs = new Dictionary<string, long>();
        /// <summary>The stream id (ms) of the newest second of a detector, 0 when none: a past time is found from it.</summary>
        public long NewestMs(string ifo) { long v; return ifo != null && newestMs.TryGetValue(ifo, out v) ? v : 0; }
        public double Oldest
        {
            get
            {
                double o = double.NaN;
                foreach (var s in seconds.Values) if (s.Count > 0 && !(s.Keys[0] >= o)) o = s.Keys[0];
                if (double.IsNaN(o) && triggers.Count > 0) o = Math.Floor(triggers[0].t0) - 1;      // triggers only: their span
                return o;
            }
        }

        /// <summary>How far back the cursor may stand: the oldest kept second, or the oldest kept detection's time
        /// when that is older (detections may be kept longer than the data, for the whole session: one is gone
        /// back to, its data read back there); NaN when nothing is kept.</summary>
        public double Reach
        {
            get
            {
                double o = Oldest;
                if (triggers.Count > 0) { double t = Math.Floor(triggers[0].t0) - 1; if (!(t >= o)) o = t; }
                return o;
            }
        }

        public IReadOnlyList<LiveTrigger> Triggers { get { return triggers; } }
        public IEnumerable<string> Detectors { get { return seconds.Keys; } }

        public void Clear()
        {
            seconds.Clear();
            spectra.Clear();
            triggers.Clear();
            trains.Clear();
            trainsDue = true;
            byId.Clear();
            coincs.Clear();
            Newest = double.NaN;
            fromSeconds = false;
            newestMs.Clear();
        }

        LiveSecond Second(string ifo, double t0)
        {
            SortedList<double, LiveSecond> l;
            if (!seconds.TryGetValue(ifo, out l)) seconds[ifo] = l = new SortedList<double, LiveSecond>();
            LiveSecond s;
            if (!l.TryGetValue(t0, out s)) l[t0] = s = new LiveSecond { t0 = t0 };
            return s;
        }

        static float[] Floats(byte[] b)
        {
            float[] f = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, f, 0, f.Length * 4);
            return f;
        }

        /// <summary>A strain, bands or cwt message taken in.</summary>
        public void Take(LiveMessage m)
        {
            string ifo = m.header.Str("ifo");
            double t0 = m.header.Num("t0");
            if (m.payload == null || ifo.Length == 0) return;
            if (m.Type == "spectrum")
            {
                // a spectrum stands for the time from its t0 until the next one: kept apart from the seconds
                SortedList<double, float[]> sp;
                if (!spectra.TryGetValue(ifo, out sp)) spectra[ifo] = sp = new SortedList<double, float[]>();
                // (kept as log10: a strain PSD, 1e-46 and less, is below what a float holds; sent as float64 then)
                bool wide = (int)m.header.Num("bytes", 4) == 8;
                int count = m.payload.Length / (wide ? 8 : 4);
                float[] logs = new float[count];
                for (int i = 0; i < count; i++)
                {
                    double v = wide ? BitConverter.ToDouble(m.payload, i * 8) : BitConverter.ToSingle(m.payload, i * 4);
                    logs[i] = v > 0 ? (float)Math.Log10(v) : float.NegativeInfinity;
                }
                sp[t0] = logs;
                return;
            }
            LiveSecond s = Second(ifo, t0);
            s.history |= m.header.Bool("history");
            switch (m.Type)
            {
                case "strain": s.strain = Floats(m.payload); s.dt = m.header.Num("dt", 0.001); break;
                case "bands":
                    s.bands = Floats(m.payload); s.dt = m.header.Num("dt", 0.001);
                    // as many channels as the payload holds: (min, max) of each, n times
                    { int n = (int)m.header.Num("n"); if (n > 0 && s.bands.Length >= 2 * n) s.channels = Math.Max(1, s.bands.Length / (2 * n)); }
                    break;
                case "cwt":
                    s.cwt = m.payload; s.rows = (int)m.header.Num("rows"); s.cols = (int)m.header.Num("cols");
                    if (s.rows > 0 && s.cols > 0) s.planes = Math.Max(1, s.cwt.Length / (s.rows * s.cols));
                    break;
                case "reference": s.reference = m.payload; return;                      // these never set the newest time
                case "scalar": s.scalar = Floats(m.payload); s.scalarDt = m.header.Num("dt", 1.0); return;
                case "flags":
                    s.flags = m.payload; s.flagsDt = m.header.Num("dt", 1.0 / 16);
                    { int w = (int)m.header.Num("bytes", 1); s.flagsBytes = w == 2 || w == 4 ? w : 1; }
                    return;
            }
            double end = m.Type == "cwt" ? m.header.Num("t1", t0 + 1) : t0 + m.header.Num("n") * m.header.Num("dt", 0.001);
            if (!s.history && (!(end <= Newest) || !fromSeconds)) { Newest = end; fromSeconds = true; long ms = m.header.Num("ms") > 0 ? (long)m.header.Num("ms") : 0; if (ms > 0) newestMs[ifo] = ms; }
        }

        /// <summary>A trigger taken in (or brought up to date, by its id).</summary>
        public LiveTrigger Take(Dictionary<string, object> h, ICollection<string> trainedOn, double novelFrom)
        {
            string id = h.Str("id");
            LiveTrigger t;
            bool known = byId.TryGetValue(id, out t);
            if (!known) t = new LiveTrigger { id = id };
            // sent again (preliminary, then final): its time may have moved, so it is put in its place again
            if (known && h.Num("gps") != t.gps) { triggers.Remove(t); known = false; byId.Remove(id); }
            t.stage = h.Str("stage");
            t.placedFor = -1;                   // (sent again: its place may have changed, it is scored again)
            t.ifo = h.Str("ifo");
            t.gps = h.Num("gps");
            List<object> span = h.List("t"), band = h.List("f"), xyz = h.List("xyz"), nb = h.List("neighbors");
            t.t0 = span != null && span.Count == 2 ? (double)span[0] : t.gps;
            t.t1 = span != null && span.Count == 2 ? (double)span[1] : t.gps;
            t.fLo = band != null && band.Count == 2 ? (double)band[0] : 0;
            t.fHi = band != null && band.Count == 2 ? (double)band[1] : 0;
            t.S = h.Num("S");
            t.cls = h.Str("class");
            t.kind = h.Str("kind");
            t.p = h.Num("p");
            t.cluster = (int)h.Num("cluster", -1);
            t.clusterName = h.Str("cluster_name");
            t.novelty = h.Num("novelty");
            t.mapVersion = (int)h.Num("map_version", t.mapVersion);
            t.run = h.Str("run");
            t.truth = h.Str("truth_name");
            string gsid = h.Str("gravityspy_id");
            if (gsid.Length > 0) t.gravityspyId = gsid;
            if (xyz != null && xyz.Count == 3) { t.xyz = new Vector3((float)(double)xyz[0], (float)(double)xyz[1], (float)(double)xyz[2]); t.hasXyz = true; }
            t.neighbors.Clear();
            if (nb != null) foreach (object o in nb) t.neighbors.Add(o as string);
            if (h.TryGetValue("pcs", out object pcv) && pcv is float[] pcf) t.pcs = pcf;
            t.probs.Clear();
            Dictionary<string, object> probs = h.Obj("probs");
            if (probs != null) foreach (var p in probs) if (p.Value is double d) t.probs.Add(new KeyValuePair<string, double>(p.Key, d));
            t.probs.Sort((a, b) => b.Value.CompareTo(a.Value));
            List<object> co = h.List("coinc");
            if (co != null) foreach (object o in co) if (o is string c && !t.coinc.Contains(c)) t.coinc.Add(c);
            t.stripUrl = h.Str("strip_url");
            t.viewsUrl = h.Str("views_url");
            t.overlayUrl = h.ContainsKey("overlay_url") ? h.Str("overlay_url") : h.Str("cam_url");      // weber says cam_url
            // one detection may be made from several groups ("left,right"): untrained when one of them is
            t.untrained = false;
            if (trainedOn != null && trainedOn.Count > 0)
                foreach (string g in (t.ifo ?? "").Split(','))
                    if (g.Trim().Length > 0 && !trainedOn.Contains(g.Trim())) { t.untrained = true; break; }
            t.novel = t.novelty >= novelFrom;
            if (!known)
            {
                byId[id] = t;
                int at = triggers.BinarySearch(t, ByTime);
                triggers.Insert(at < 0 ? ~at : at, t);
            }
            if (!fromSeconds && !(Math.Ceiling(t.t1) + 1 <= Newest)) Newest = Math.Ceiling(t.t1) + 1;     // triggers only: their span
            trainsDue = true;
            return t;
        }

        static readonly Comparer<LiveTrigger> ByTime = Comparer<LiveTrigger>.Create((a, b) => a.gps != b.gps ? a.gps.CompareTo(b.gps) : string.CompareOrdinal(a.id, b.id));

        public LiveTrigger Trigger(string id)
        {
            LiveTrigger t;
            return id != null && byId.TryGetValue(id, out t) ? t : null;
        }

        /// <summary>The other detectors that saw the same thing at the same time ("L1 + V1"), "" when none.</summary>
        /// <summary>A trigger taken back by its source ("retracted"): gone from the store, and from the others'
        /// coincidences. False when it was not kept.</summary>
        public bool Remove(string id)
        {
            if (id == null || !byId.TryGetValue(id, out LiveTrigger t)) return false;
            byId.Remove(id);
            triggers.Remove(t);
            trainsDue = true;
            foreach (string other in t.coinc) { LiveTrigger o = Trigger(other); if (o != null) o.coinc.Remove(id); }
            return true;
        }

        // -- trains: blips one after another in one detector ---------------------------------------------------

        readonly List<LiveTrain> trains = new List<LiveTrain>();
        bool trainsDue = true;
        double trainGap = double.NaN;
        public IReadOnlyList<LiveTrain> Trains { get { return trains; } }
        /// <summary>To be called when a detection's class changed in place (a label given): trains are found again.</summary>
        public void Relabelled() { trainsDue = true; }

        /// <summary>Whether a detection is blip-like by itself: a Blip or a Repeating Blips. One detection cannot
        /// tell the two apart (a Repeating Blips glitch's box is one blip: both last 0.05 s, median, in Gravity Spy),
        /// so both are one kind here and the repetition is found from the times.</summary>
        public static bool BlipLike(LiveTrigger t) { return LiveTrain.IsMember(t.OwnLabel); }

        /// <summary>Groups the blip-like detections into trains, when something changed since the last time (or
        /// the gap did): in each detector, a blip-like detection within `gap` seconds of the one before joins its
        /// train; a train of two or more is one Repeating Blips. Other detections between them do not break it.
        /// A gap of 0 or less: no trains.</summary>
        public void Regroup(double gap)
        {
            if (!trainsDue && gap == trainGap) return;
            trainsDue = false;
            trainGap = gap;
            trains.Clear();
            var open = new Dictionary<string, List<LiveTrigger>>();
            foreach (LiveTrigger t in triggers)
            {
                t.train = null;
                if (gap <= 0 || t.ifo == null || !BlipLike(t)) continue;
                if (open.TryGetValue(t.ifo, out List<LiveTrigger> run) && t.gps - run[run.Count - 1].gps <= gap) { run.Add(t); continue; }
                Close(run);
                open[t.ifo] = new List<LiveTrigger> { t };
            }
            foreach (List<LiveTrigger> run in open.Values) Close(run);
        }

        void Close(List<LiveTrigger> run)
        {
            if (run == null || run.Count < 2) return;
            var train = new LiveTrain(run);
            foreach (LiveTrigger t in run) t.train = train;
            trains.Add(train);
        }

        // -- coincidences: the same glitch in several detectors, as the source says (`coinc` events) --------------

        readonly Dictionary<string, LiveCoinc> coincs = new Dictionary<string, LiveCoinc>();
        public IEnumerable<LiveCoinc> Coincs { get { return coincs.Values; } }
        public LiveCoinc Coinc(string id) { return id != null && coincs.TryGetValue(id, out LiveCoinc c) ? c : null; }

        /// <summary>A coincidence as sent (again): its triggers now, its stage, its GPS. The triggers it had and no longer
        /// has are unjoined (returned, as pairs, for the map); one with fewer than two triggers is let go.</summary>
        public List<KeyValuePair<string, string>> TakeCoinc(string cid, List<string> ids, string stage, double gps)
        {
            var parted = new List<KeyValuePair<string, string>>();
            coincs.TryGetValue(cid, out LiveCoinc c);
            if (c != null)
                foreach (string a in c.ids)
                    if (!ids.Contains(a))
                        foreach (string b in c.ids)
                        {
                            if (a == b) continue;
                            LiveTrigger ta = Trigger(a), tb = Trigger(b);
                            if (ta != null) ta.coinc.Remove(b);
                            if (tb != null) tb.coinc.Remove(a);
                            parted.Add(new KeyValuePair<string, string>(a, b));
                        }
            if (ids.Count < 2) { coincs.Remove(cid); return parted; }
            if (c == null) { c = new LiveCoinc { id = cid }; coincs[cid] = c; }
            c.ids.Clear(); c.ids.AddRange(ids);
            c.stage = stage;
            if (double.IsNaN(gps)) { gps = double.NaN; foreach (string a in ids) { LiveTrigger t = Trigger(a); if (t != null && (double.IsNaN(gps) || t.gps < gps)) gps = t.gps; } }
            c.gps = gps;
            foreach (string a in ids)
            {
                LiveTrigger t = Trigger(a);
                if (t == null) continue;
                foreach (string b in ids) if (b != a && !t.coinc.Contains(b)) t.coinc.Add(b);
                t.coincId = cid;
            }
            return parted;
        }

        /// <summary>The coincidence a trigger is part of, or null.</summary>
        public LiveCoinc CoincOf(LiveTrigger t) { return t != null ? Coinc(t.coincId) : null; }

        public string Also(LiveTrigger t)
        {
            var names = new List<string>();
            foreach (string id in t.coinc)
            {
                LiveTrigger o = Trigger(id);
                if (o != null && o.ifo != t.ifo && !names.Contains(o.ifo)) names.Add(o.ifo);
            }
            names.Sort(StringComparer.Ordinal);
            return string.Join(" + ", names);
        }

        readonly Dictionary<string, SortedList<double, float[]>> spectra = new Dictionary<string, SortedList<double, float[]>>();

        /// <summary>The newest spectrum of a group at or before t (the log10 of its values along the stream's axis;
        /// minus infinity where a value is not above 0), and when it was taken; null when there is none.</summary>
        public float[] SpectrumAt(string ifo, double t, out double at)
        {
            at = double.NaN;
            SortedList<double, float[]> sp;
            if (!spectra.TryGetValue(ifo, out sp) || sp.Count == 0) return null;
            int lo = 0, hi = sp.Count - 1, found = -1;
            while (lo <= hi) { int mid = (lo + hi) / 2; if (sp.Keys[mid] <= t) { found = mid; lo = mid + 1; } else hi = mid - 1; }
            if (found < 0) return null;
            at = sp.Keys[found];
            return sp.Values[found];
        }

        /// <summary>A group's scalar value at t (its range, say); NaN when there is none.</summary>
        public float ScalarAt(string ifo, double t)
        {
            LiveSecond s = At(ifo, t);
            if (s == null || s.scalar == null || s.scalar.Length == 0) return float.NaN;
            double dt = s.scalarDt > 0 ? s.scalarDt : 1.0 / s.scalar.Length;
            return s.scalar[Mathf.Clamp((int)((t - s.t0) / dt), 0, s.scalar.Length - 1)];
        }

        /// <summary>The seconds older than `keep` seconds before the newest let go, and their wavelet tiles and reference
        /// pictures after `keepPictures` - but for those within `around` seconds of `near` (the time looked at: kept
        /// whole, however old, so what was read back there stays); the detections older than `keepTriggers` (NaN:
        /// `keep`; infinity: none, the whole session kept), returned to be taken off the map.</summary>
        public List<LiveTrigger> Trim(double keep, double keepPictures, double near = double.NaN, double around = 0, double keepTriggers = double.NaN)
        {
            List<LiveTrigger> gone = new List<LiveTrigger>();
            if (double.IsNaN(Newest)) return gone;
            if (double.IsNaN(keepTriggers)) keepTriggers = keep;
            foreach (var l in seconds.Values)
            {
                // (oldest first: those round the time looked at are stepped over, the others let go)
                for (int k = 0; k < l.Count && l.Keys[k] < Newest - keep;)
                {
                    if (Math.Abs(l.Keys[k] - near) <= around) k++;
                    else l.RemoveAt(k);
                }
                for (int k = 0; k < l.Count && l.Keys[k] < Newest - keepPictures; k++)
                {
                    if (Math.Abs(l.Keys[k] - near) <= around) continue;
                    l.Values[k].cwt = null; l.Values[k].reference = null;
                }
            }
            foreach (var sp in spectra.Values)
                for (int k = 0; sp.Count > 1 && k < sp.Count && sp.Keys[k] < Newest - keep;)
                {
                    if (Math.Abs(sp.Keys[k] - near) <= around) k++;
                    else sp.RemoveAt(k);
                }
            while (triggers.Count > 0 && triggers[0].gps < Newest - keepTriggers)
            {
                gone.Add(triggers[0]);
                byId.Remove(triggers[0].id);
                triggers.RemoveAt(0);
            }
            if (gone.Count > 0) trainsDue = true;
            return gone;
        }

        /// <summary>The second of `ifo` holding time t, or null.</summary>
        public LiveSecond At(string ifo, double t)
        {
            SortedList<double, LiveSecond> l;
            if (ifo == null || !seconds.TryGetValue(ifo, out l) || l.Count == 0) return null;
            int lo = 0, hi = l.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                double a = l.Keys[mid];
                if (t < a) hi = mid - 1;
                else if (t >= a + 1.0) lo = mid + 1;
                else return l.Values[mid];
            }
            return null;
        }

        /// <summary>
        /// One trace between `from` and `to` in `columns` columns: per column the lowest and highest value
        /// (`has` false where nothing was received). lane 0: the strain; 1, 2, 3: R, G, B in time.
        /// </summary>
        public void Envelope(string ifo, int lane, double from, double to, float[] lo, float[] hi, bool[] has)
        {
            int columns = lo.Length;
            for (int c = 0; c < columns; c++) { lo[c] = float.MaxValue; hi[c] = float.MinValue; has[c] = false; }
            SortedList<double, LiveSecond> l;
            if (ifo == null || !seconds.TryGetValue(ifo, out l) || to <= from) return;
            double per = (to - from) / columns;
            for (int k = 0; k < l.Count; k++)
            {
                LiveSecond s = l.Values[k];
                if (s.t0 + 1.0 <= from || s.t0 >= to) continue;
                float[] v = lane == 0 ? s.strain : s.bands;
                if (v == null) continue;
                if (lane > s.channels) continue;
                int stride = lane == 0 ? 2 : 2 * s.channels, off = lane == 0 ? 0 : 2 * (lane - 1);
                int n = v.Length / stride;
                int first = Math.Max(0, (int)((from - s.t0) / s.dt)), last = Math.Min(n - 1, (int)((to - s.t0) / s.dt));
                for (int i = first; i <= last; i++)
                {
                    int c = (int)((s.t0 + i * s.dt - from) / per);
                    if (c < 0 || c >= columns) continue;
                    float a = v[i * stride + off], b = v[i * stride + off + 1];
                    if (a < lo[c]) lo[c] = a;
                    if (b > hi[c]) hi[c] = b;
                    has[c] = true;
                }
            }
        }

        /// <summary>How many planes a detector's wavelet tiles hold (from its newest second that has one; 3 when none).</summary>
        public int Planes(string ifo)
        {
            SortedList<double, LiveSecond> l;
            if (ifo == null || !seconds.TryGetValue(ifo, out l)) return 3;
            for (int k = l.Count - 1; k >= 0 && k >= l.Count - 8; k--) if (l.Values[k].cwt != null) return l.Values[k].planes;
            return 3;
        }

        /// <summary>How many channels a detector's bands hold (from its newest second that has any; 3 when none).</summary>
        public int Channels(string ifo)
        {
            SortedList<double, LiveSecond> l;
            if (ifo == null || !seconds.TryGetValue(ifo, out l)) return 3;
            for (int k = l.Count - 1; k >= 0 && k >= l.Count - 8; k--) if (l.Values[k].bands != null) return l.Values[k].channels;
            return 3;
        }

        /// <summary>The triggers between a and b (of one detector, or of all with null).</summary>
        public IEnumerable<LiveTrigger> Between(double a, double b, string ifo = null)
        {
            foreach (LiveTrigger t in triggers)
            {
                if (t.gps < a) continue;
                if (t.gps > b) yield break;
                if (ifo == null || t.Seen(ifo)) yield return t;
            }
        }

        /// <summary>The first trigger after t (dir 1) or before it (dir -1), of one detector or of all.</summary>
        public LiveTrigger Step(double t, int dir, string ifo = null)
        {
            if (dir > 0) { foreach (LiveTrigger x in triggers) if (x.gps > t + 1e-6 && (ifo == null || x.Seen(ifo))) return x; }
            else for (int k = triggers.Count - 1; k >= 0; k--) if (triggers[k].gps < t - 1e-6 && (ifo == null || triggers[k].Seen(ifo))) return triggers[k];
            return null;
        }
    }

    /// <summary>A coincidence: the same glitch seen by several detectors, as its source sends it. It grows while
    /// detectors' triggers come ("preliminary"), and is closed ("final") when the source says so, or when every
    /// detector's triggers are final past its GPS (their `final_to`): matched on GPS only, never on a timeout.</summary>
    /// <summary>Blips one after another in one detector, each within the gap of the one before (see
    /// LiveStore.Regroup): one Repeating Blips, however many blips it holds.</summary>
    public class LiveTrain
    {
        /// <summary>What a train is called (Gravity Spy: "Repeating Blips"); set from Picmap Live's Trains settings.</summary>
        public static string Name { get; private set; } = "Repeating Blips";
        /// <summary>What one member alone reads as ("Blip"; empty: its own class).</summary>
        public static string Single { get; private set; } = "Blip";
        static HashSet<string> members = new HashSet<string> { "Blip", "Repeating Blips" };
        static string read = "Blip,Repeating Blips|Repeating Blips|Blip";

        /// <summary>The classes that make trains (by name, "_" read as a space; empty: no trains), the train's name and
        /// what one alone reads as. True when this changed what was set.</summary>
        public static bool Configure(string membersCsv, string name, string single)
        {
            string key = (membersCsv ?? "") + "|" + (name ?? "") + "|" + (single ?? "");
            if (key == read) return false;
            read = key;
            members = new HashSet<string>();
            foreach (string m in (membersCsv ?? "").Split(',')) if (m.Trim().Length > 0) members.Add(m.Trim().Replace('_', ' '));
            Name = string.IsNullOrEmpty(name) ? "Repeated" : name.Replace('_', ' ');
            Single = (single ?? "").Replace('_', ' ');
            return true;
        }

        /// <summary>Whether a class (as shown, "_" as spaces) makes trains.</summary>
        public static bool IsMember(string label) { return label != null && members.Count > 0 && (members.Contains(label) || label == Name); }
        public readonly List<LiveTrigger> blips;             // by time
        public LiveTrain(List<LiveTrigger> blips) { this.blips = blips; }
        public string Ifo { get { return blips[0].ifo; } }
        public int Count { get { return blips.Count; } }
        public LiveTrigger First { get { return blips[0]; } }
        public LiveTrigger Last { get { return blips[blips.Count - 1]; } }
        public double Span { get { return Last.gps - First.gps; } }
        /// <summary>The median time between one blip and the next (s).</summary>
        public double Spacing
        {
            get
            {
                var gaps = new List<double>();
                for (int k = 1; k < blips.Count; k++) gaps.Add(blips[k].gps - blips[k - 1].gps);
                gaps.Sort();
                int m = gaps.Count / 2;
                return gaps.Count % 2 == 1 ? gaps[m] : 0.5 * (gaps[m - 1] + gaps[m]);
            }
        }
        /// <summary>"5, every 0.42 s".</summary>
        public string Words { get { return Count + ", every " + Spacing.ToString(Spacing < 1 ? "0.00" : "0.0") + " s"; } }
    }

    public class LiveCoinc
    {
        public string id, stage = "";
        public double gps;
        public readonly List<string> ids = new List<string>();
    }
}
