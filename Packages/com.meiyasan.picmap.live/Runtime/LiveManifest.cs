using System.Collections.Generic;

namespace Picmap.Live
{
    /// <summary>
    /// What a source says its streams are (the Redis hash `picmap:manifest`): one field per stream, its value a
    /// JSON object - `kind` (series, tiles, reference, flags, scalar, spectrum, events), `group` (the detector or sensor it belongs to),
    /// `label`, `units`, `channels`, `axis` ({label, units, scale, from, to}), and for flags `bits` ([{name, good, bit}]:
    /// good true, the bit set is good; false, the bit set is bad; bit, its place in the word, else the order listed).
    /// A scalar entry holds `values` (float32, n of them, dt apart from t0): one number over time, a detector's range.
    /// A spectrum entry holds `values` (float32, or float64 when the entry says `bytes` 8) spaced evenly along its `axis` (log or linear, from - to) and stands
    /// from its t0 until the next one.
    /// A flags entry holds one word a sample in `bits`, of `bytes` bytes (1, 2 or 4, low byte first; 1 when not said). The field "_" says the rest: `noun` and `nouns`,
    /// the words for what is found ("glitch", "glitches"), `group` and `groups` for what streams belong to
    /// ("detector", "detectors"). Picmap knows no stream by its name: what it shows of
    /// one, and how, comes from here; without a manifest it keeps to the producer layout it has always read.
    /// </summary>
    /// <summary>One bit of a state vector: its place in the word (0 the lowest), its name, whether the bit set is
    /// good, and whether it is drawn as a row of its own under the time series.</summary>
    [System.Serializable]
    public class LiveBit
    {
        [UnityEngine.Tooltip("The bit's place in the word: 0 the lowest, up to 31.")]
        [UnityEngine.Range(0, 31)] public int bit;
        public string name = "";
        [UnityEngine.Tooltip("On: the bit set is good (observing, locked). Off: the bit set is bad (an injection, a fault).")]
        public bool good = true;
        [UnityEngine.Tooltip("Drawn as a row of its own under the time series.")]
        public bool shown = true;
    }

    /// <summary>What a group's state vector says of it: observing, getting ready (locked, not observing yet), down
    /// (not locked, an error), or unknown (no bits say).</summary>
    public enum LiveState { Unknown, Down, Ready, Observing }

    public sealed class LiveManifest
    {
        readonly Dictionary<string, Dictionary<string, object>> streams = new Dictionary<string, Dictionary<string, object>>();
        Dictionary<string, object> about = new Dictionary<string, object>();

        /// <summary>No manifest: nothing declared.</summary>
        public static readonly LiveManifest None = new LiveManifest();

        public bool Empty { get { return streams.Count == 0; } }
        public IEnumerable<string> Names { get { return streams.Keys; } }

        public static LiveManifest From(Dictionary<string, string> raw)
        {
            var m = new LiveManifest();
            if (raw == null) return m;
            foreach (var kv in raw)
            {
                var d = LiveJson.Parse(kv.Value) as Dictionary<string, object>;
                if (d == null) continue;
                if (kv.Key == "_") m.about = d;
                else m.streams[kv.Key] = d;
            }
            return m;
        }

        Dictionary<string, object> Of(string stream) { return stream != null && streams.TryGetValue(stream, out var d) ? d : null; }

        public string Kind(string stream) { return Of(stream).Str("kind"); }

        /// <summary>The group a stream belongs to (a detector): its `group`, else what follows ':' in its name.</summary>
        public string Group(string stream)
        {
            string g = Of(stream).Str("group");
            if (g.Length > 0 || stream == null) return g;
            int at = stream.IndexOf(':');
            return at >= 0 ? stream.Substring(at + 1) : "";
        }

        public string Label(string stream, string or = "") { string l = Of(stream).Str("label"); return l.Length > 0 ? l : or; }
        public string Units(string stream, string or = "") { string u = Of(stream).Str("units"); return u.Length > 0 ? u : or; }
        public Dictionary<string, object> Axis(string stream) { return Of(stream).Obj("axis"); }

        /// <summary>A stream's channel names, as declared (none: empty).</summary>
        public List<string> Channels(string stream)
        {
            var names = new List<string>();
            List<object> l = Of(stream).List("channels");
            if (l != null) foreach (object o in l) names.Add(o as string ?? "");
            return names;
        }

        /// <summary>The names of n planes a source sends without naming them, as the mock's channel_names(n): three
        /// are its betas (series: "R β=3", "G β=30", "B β=300"; pictures: "β=3", "β=30", "β=300"); any other number
        /// is spread over Q 1 - 316 ("Q 1", "Q 3.16", "Q 10", "Q 31.62", "Q 100", "Q 316.23" for six).</summary>
        public static List<string> DefaultChannels(int n, bool series)
        {
            var names = new List<string>();
            if (n == 3)
            {
                if (series) names.AddRange(new[] { "R β=3", "G β=30", "B β=300" });
                else names.AddRange(new[] { "β=3", "β=30", "β=300" });
                return names;
            }
            for (int j = 0; j < n; j++)
            {
                double q = System.Math.Round(System.Math.Pow(10.0, 2.5 * j / System.Math.Max(1, n - 1)), 2);
                names.Add("Q " + q.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            }
            return names;
        }

        /// <summary>A stream's n channel names: its own when it declares n, else DefaultChannels.</summary>
        public List<string> Channels(string stream, int n, bool series)
        {
            List<string> names = Channels(stream);
            List<string> made = DefaultChannels(n, series);
            if (names.Count == n) for (int k = 0; k < n; k++) if (names[k].Length > 0) made[k] = names[k];
            return made;
        }

        /// <summary>The first stream of a kind in a group, or null.</summary>
        public string StreamOf(string kind, string group)
        {
            foreach (var kv in streams) if (kv.Value.Str("kind") == kind && Group(kv.Key) == group) return kv.Key;
            return null;
        }

        /// <summary>A flags stream's bits: their names and whether the bit set is good.</summary>
        public List<KeyValuePair<string, bool>> Bits(string stream)
        {
            var bits = new List<KeyValuePair<string, bool>>();
            List<object> l = Of(stream).List("bits");
            if (l != null) foreach (object o in l) if (o is Dictionary<string, object> b) bits.Add(new KeyValuePair<string, bool>(b.Str("name"), b.Bool("good", true)));
            return bits;
        }

        /// <summary>A flags stream's bits with their places: `bit` when the source gives it, else the order they
        /// are listed in.</summary>
        public List<LiveBit> BitList(string stream)
        {
            var bits = new List<LiveBit>();
            List<object> l = Of(stream).List("bits");
            if (l != null) foreach (object o in l) if (o is Dictionary<string, object> b)
                bits.Add(new LiveBit { bit = b.ContainsKey("bit") ? (int)b.Num("bit") : bits.Count, name = b.Str("name"), good = b.Bool("good", true), shown = b.Bool("shown", true) });
            return bits;
        }

        /// <summary>Why a state word is bad (the names of its bad bits), "" when it is good; no bits known: 0 is
        /// "no data".</summary>
        public static string Bad(uint word, List<LiveBit> bits)
        {
            if (bits == null || bits.Count == 0) return word == 0 ? "no data" : "";
            string why = "";
            foreach (LiveBit b in bits)
            {
                bool set = (word & (1u << (b.bit & 31))) != 0;
                if (set != b.good) why += (why.Length > 0 ? ", " : "") + (b.good ? "not " + b.name : b.name);
            }
            return why;
        }

        /// <summary>The word for one thing found, and for several: the source's, else "event", "events".</summary>
        public string Noun { get { return about.Str("noun", "event"); } }
        public string Nouns { get { string n = about.Str("nouns"); return n.Length > 0 ? n : Noun + "s"; } }
        /// <summary>The word for a group, and for several: the source's ("detector", "sensor"), else "group".</summary>
        public string GroupNoun { get { return about.Str("group", "group"); } }
        public string GroupNouns { get { string n = about.Str("groups"); return n.Length > 0 ? n : GroupNoun + "s"; } }

        /// <summary>
        /// Why a flags sample is bad (the names of its bad bits), "" when it is good. What the bits mean depends on
        /// the source - a driver's sensor is simply valid or not, a detector's state vector has data-available
        /// first and the rest is its physics - so they come from the manifest. With none declared, a sample is
        /// good when anything is set: 0 is "no data".
        /// </summary>
        public static string Bad(byte sample, List<KeyValuePair<string, bool>> bits)
        {
            if (bits == null || bits.Count == 0) return sample == 0 ? "no data" : "";
            string why = "";
            for (int k = 0; k < bits.Count && k < 8; k++)
            {
                bool set = (sample & (1 << k)) != 0;
                if (set != bits[k].Value) why += (why.Length > 0 ? ", " : "") + (bits[k].Value ? "not " + bits[k].Key : bits[k].Key);
            }
            return why;
        }
    }
}
