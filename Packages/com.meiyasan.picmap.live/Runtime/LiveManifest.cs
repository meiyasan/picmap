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

    /// <summary>A row of Picmap Live's Detectors table: one detector shown (its switch, its lanes, its lines in the
    /// lists), the name it is shown under, the source's group whose streams it shows, and whether it is shown.</summary>
    [System.Serializable]
    public class LiveDetectorEntry
    {
        [UnityEngine.Tooltip("The name it is shown under: on its switch, its lanes and its lines (L1, Hanford...). Empty, or the group itself: the group's own, which follows the row to another group.")]
        public string name = "";
        [UnityEngine.Tooltip("The source's group (a detector) whose streams it shows: strain:<group>, bands:<group>, cwt:<group>... Empty: none.")]
        public string group = "";
        [UnityEngine.Tooltip("Shown: its switch and its lanes. Off: left out everywhere, its detections too.")]
        public bool shown = true;
    }

    /// <summary>A row of Picmap Live's Betas table: one channel's switch (a beta of the wavelet transform, a Q
    /// plane...), the name it is shown under, the channel of the series and the pictures it stands for, its colour,
    /// and whether it is shown.</summary>
    [System.Serializable]
    public class LiveChannelEntry
    {
        [UnityEngine.Tooltip("The name it is shown under: on its switch, the pictures' planes and the series (β=3...). Empty, or the source's name for its channel: the source's own, which follows the row to another channel.")]
        public string name = "";
        [UnityEngine.Tooltip("The channel it stands for, by its place among the source's: 0 the first series of the bands and the first plane of the wavelet tiles.")]
        [UnityEngine.Min(0)] public int channel;
        [UnityEngine.Tooltip("Its colour: the line under its switch, its series, its plane of the pictures. Not set (clear, alpha 0): the channel's own, which follows the row to another channel.")]
        public UnityEngine.Color colour = Own;
        [UnityEngine.Tooltip("Shown: its switch, its series and its plane. Off: left out of the series and the pictures.")]
        public bool shown = true;

        /// <summary>The colour of a row that leaves it to the source (clear, alpha 0): its channel's own, as
        /// LiveCwtPicture.Hue gives it.</summary>
        public static readonly UnityEngine.Color Own = new UnityEngine.Color(0f, 0f, 0f, 0f);

        /// <summary>Whether its colour is not set: its channel's own.</summary>
        public bool OwnColour { get { return colour.a <= 0f; } }
    }

    /// <summary>
    /// The Detectors and Betas tables as they stand: the rows kept on Picmap Live (the Inspector's), then a row
    /// for each group the source announces, or each channel it sends, that no row stands for yet - so with no row
    /// kept, every detector the source announces is shown in its order under its own name, and every channel under
    /// the source's name in its colour, as they always were. A row stands for its group (or channel) when the
    /// source sends it and no row before stands for it already. A row's name or colour equal to the source's own
    /// (or empty, or not set) is the source's own: it follows the source, and the row to another group or channel.
    /// </summary>
    public static class LiveEntries
    {
        /// <summary>The Detectors table: `kept` rows (copies), then one per group `announced` that none stands for.
        /// `offered`: the groups the source sends streams of. Filled when given: `shown`, the groups shown in the
        /// table's order; `names`, each group's name; `hidden`, the groups a row leaves out; `notes`, for each row
        /// why it shows nothing, or that it was added for the source ("" when it shows as it is).</summary>
        public static List<LiveDetectorEntry> Detectors(IList<LiveDetectorEntry> kept, IList<string> announced, ICollection<string> offered,
            List<string> shown = null, Dictionary<string, string> names = null, HashSet<string> hidden = null, List<string> notes = null)
        {
            var rows = new List<LiveDetectorEntry>();
            if (kept != null) foreach (LiveDetectorEntry e in kept) if (e != null) rows.Add(new LiveDetectorEntry { name = e.name ?? "", group = (e.group ?? "").Trim(), shown = e.shown });
            int keptCount = rows.Count;
            var bound = new HashSet<string>();
            foreach (LiveDetectorEntry e in rows) if (e.group.Length > 0 && offered.Contains(e.group)) bound.Add(e.group);
            if (announced != null) foreach (string g in announced) if (!string.IsNullOrEmpty(g) && !bound.Contains(g)) { rows.Add(new LiveDetectorEntry { name = g, group = g, shown = true }); bound.Add(g); }
            var taken = new Dictionary<string, int>();
            for (int i = 0; i < rows.Count; i++)
            {
                LiveDetectorEntry e = rows[i];
                string note = "";
                if (e.group.Length == 0) note = "shows no stream";
                else if (!offered.Contains(e.group)) note = offered.Count > 0 ? e.group + " is not sent now" : "";
                else if (taken.TryGetValue(e.group, out int first)) note = e.group + " is shown by row " + (first + 1) + " already";
                else
                {
                    taken[e.group] = i;
                    if (names != null) names[e.group] = e.name.Trim().Length > 0 ? e.name.Trim() : e.group;
                    if (e.shown) { if (shown != null) shown.Add(e.group); }
                    else if (hidden != null) hidden.Add(e.group);
                    if (i >= keptCount && keptCount > 0) note = "new from the source";
                }
                if (notes != null) notes.Add(note);
            }
            return rows;
        }

        /// <summary>The Betas table: `kept` rows (copies; a channel the source does not send keeps its row), then one
        /// per channel the source sends that none stands for, under `names` (the source's, one per channel) in its
        /// colour (LiveCwtPicture.Hue). A row standing for its channel gets the source's name when its own is empty,
        /// and its channel's colour when its own is not set. Filled when given: `shown`, the rows shown in the
        /// table's order with their names and colours filled in; `notes`, as for the detectors.</summary>
        public static List<LiveChannelEntry> Channels(IList<LiveChannelEntry> kept, IList<string> names, List<LiveChannelEntry> shown = null, List<string> notes = null)
        {
            int n = names != null ? names.Count : 0;
            var rows = new List<LiveChannelEntry>();
            if (kept != null) foreach (LiveChannelEntry e in kept) if (e != null) rows.Add(new LiveChannelEntry { name = e.name ?? "", channel = e.channel, colour = e.colour, shown = e.shown });
            int keptCount = rows.Count;
            var bound = new HashSet<int>();
            foreach (LiveChannelEntry e in rows) if (e.channel >= 0 && e.channel < n) bound.Add(e.channel);
            for (int k = 0; k < n; k++) if (!bound.Contains(k)) rows.Add(new LiveChannelEntry { name = names[k], channel = k, colour = LiveCwtPicture.Hue(k, n), shown = true });
            var taken = new Dictionary<int, int>();
            for (int i = 0; i < rows.Count; i++)
            {
                LiveChannelEntry e = rows[i];
                string note = "";
                if (e.channel < 0 || e.channel >= n) note = "the source sends " + n + (n == 1 ? " channel" : " channels") + ": no channel " + (e.channel + 1);
                else if (taken.TryGetValue(e.channel, out int first)) note = "channel " + (e.channel + 1) + " is shown by row " + (first + 1) + " already";
                else
                {
                    taken[e.channel] = i;
                    if (e.name.Trim().Length == 0) e.name = names[e.channel];
                    if (e.OwnColour) e.colour = LiveCwtPicture.Hue(e.channel, n);
                    if (e.shown && shown != null) shown.Add(e);
                    if (i >= keptCount && keptCount > 0) note = "new from the source";
                }
                if (notes != null) notes.Add(note);
            }
            return rows;
        }

        /// <summary>The names of n channels: the stream's own when it declares n (`declared`, from the manifest),
        /// else the betas of live:meta's `cwt` when there are n of them ("β=3"; series "R β=3" for three), else
        /// LiveManifest.DefaultChannels.</summary>
        public static List<string> ChannelNames(IList<string> declared, IList<double> betas, int n, bool series)
        {
            List<string> made = LiveManifest.DefaultChannels(n, series);
            if (betas != null && betas.Count == n)
                for (int k = 0; k < n; k++)
                    made[k] = (series && n == 3 ? "RGB"[k] + " " : "") + "β=" + betas[k].ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (declared != null && declared.Count == n) for (int k = 0; k < n; k++) if (!string.IsNullOrEmpty(declared[k])) made[k] = declared[k];
            return made;
        }

        /// <summary>Whether a detection found by `ifo` is left out, its groups left out by `hidden` or by
        /// `alsoHidden` (either may be null). One found by several groups at once ("a,b") is seen in each of them
        /// (LiveTrigger.Seen): it is left out when each of them is. When "a,b" is a group of its own (one of
        /// `groups`: an archive whose records name it so), its own switch alone decides.</summary>
        public static bool LeftOut(string ifo, ICollection<string> hidden, ICollection<string> alsoHidden = null, ICollection<string> groups = null)
        {
            if (string.IsNullOrEmpty(ifo)) return false;
            if (In(hidden, ifo) || In(alsoHidden, ifo)) return true;
            if (ifo.IndexOf(',') < 0 || In(groups, ifo)) return false;
            bool any = false;
            foreach (string one in ifo.Split(','))
            {
                string g = one.Trim();
                if (g.Length == 0) continue;
                if (!In(hidden, g) && !In(alsoHidden, g)) return false;
                any = true;
            }
            return any;
        }

        static bool In(ICollection<string> set, string g) { return set != null && set.Contains(g); }

        // -- a row as the Inspector shows it, edits it and keeps it --------------------------------------------------

        /// <summary>The name a Detectors row shows: its own, else its group's.</summary>
        public static string ShownName(LiveDetectorEntry e)
        {
            string name = (e.name ?? "").Trim();
            return name.Length > 0 ? name : (e.group ?? "").Trim();
        }

        /// <summary>A Detectors row as it is kept: a name that is its group's own kept empty, so that it stays the
        /// group's own (and follows the row to another group).</summary>
        public static LiveDetectorEntry Kept(LiveDetectorEntry e)
        {
            string name = (e.name ?? "").Trim(), group = (e.group ?? "").Trim();
            return new LiveDetectorEntry { name = name == group ? "" : name, group = group, shown = e.shown };
        }

        /// <summary>A Detectors row edited in the table, from `row` as it was: its name, group and shown as they are
        /// there now (the name field showing ShownName). A name left to the source (empty, or the group's own)
        /// follows the row to another group; one typed there stays with the row; one emptied is the group's own.</summary>
        public static LiveDetectorEntry Edited(LiveDetectorEntry row, string name, string group, bool shown)
        {
            string was = ShownName(row), typed = (name ?? "").Trim();
            bool own = was == (row.group ?? "").Trim();
            if (typed != was) own = typed.Length == 0;
            return Kept(new LiveDetectorEntry { name = own ? "" : typed, group = group ?? "", shown = shown });
        }

        /// <summary>The name a Betas row shows: its own, else the source's for its channel (`names`: the source's,
        /// one per channel it sends; "" for a channel it does not send).</summary>
        public static string ShownName(LiveChannelEntry e, IList<string> names)
        {
            string name = (e.name ?? "").Trim();
            return name.Length > 0 ? name : SourceName(e.channel, names);
        }

        /// <summary>The colour a Betas row shows: its own, else its channel's (white for a channel the source does
        /// not send).</summary>
        public static UnityEngine.Color ShownColour(LiveChannelEntry e, IList<string> names)
        {
            return e.OwnColour ? SourceColour(e.channel, names) : e.colour;
        }

        /// <summary>A Betas row as it is kept: a name or a colour that is the source's own for its channel kept
        /// empty or not set, so that it stays the source's (and follows the row to another channel).</summary>
        public static LiveChannelEntry Kept(LiveChannelEntry e, IList<string> names)
        {
            bool sent = Sent(e.channel, names);
            string name = (e.name ?? "").Trim();
            if (sent && name == SourceName(e.channel, names)) name = "";
            UnityEngine.Color colour = e.colour;
            if (sent && !e.OwnColour && colour == SourceColour(e.channel, names)) colour = LiveChannelEntry.Own;
            return new LiveChannelEntry { name = name, channel = e.channel, colour = colour, shown = e.shown };
        }

        /// <summary>A Betas row edited in the table, from `row` as it was: its name, channel, colour and shown as
        /// they are there now (the fields showing ShownName and ShownColour). A name or a colour left to the source
        /// (empty or not set, or the source's own for the channel the row stood for) follows the row to another
        /// channel; one given there stays with the row; a name emptied is the source's own.</summary>
        public static LiveChannelEntry Edited(LiveChannelEntry row, string name, int channel, UnityEngine.Color colour, bool shown, IList<string> names)
        {
            string was = ShownName(row, names), typed = (name ?? "").Trim();
            UnityEngine.Color wasColour = ShownColour(row, names);
            bool ownName = was == SourceName(row.channel, names);
            bool ownColour = row.OwnColour || (Sent(row.channel, names) && wasColour == SourceColour(row.channel, names));
            if (typed != was) ownName = typed.Length == 0;
            if (colour != wasColour) ownColour = false;
            return Kept(new LiveChannelEntry { name = ownName ? "" : typed, channel = channel, colour = ownColour ? LiveChannelEntry.Own : colour, shown = shown }, names);
        }

        static bool Sent(int channel, IList<string> names) { return names != null && channel >= 0 && channel < names.Count; }
        static string SourceName(int channel, IList<string> names) { return Sent(channel, names) ? names[channel] ?? "" : ""; }
        static UnityEngine.Color SourceColour(int channel, IList<string> names) { return Sent(channel, names) ? LiveCwtPicture.Hue(channel, names.Count) : UnityEngine.Color.white; }
    }

    /// <summary>
    /// Picmap Live's Detectors and Betas tables resolved against what the source sends now: the groups shown in the
    /// table's order, their names and the groups left out; the channels' switches, and what the rows change of the
    /// source's names and colours. Resolved again whenever what they depend on may have changed (live:meta and the
    /// manifest are read again every few seconds, as new objects with the same content); <see cref="Version"/> goes
    /// up only when what they resolve to is not what it was, so what is built from them is built again only then.
    /// </summary>
    public sealed class LiveTables
    {
        // (made anew each time, never changed in place: a list being gone through stays as it was)
        List<string> shown = new List<string>(), groups = new List<string>();
        HashSet<string> offered = new HashSet<string>(), hidden = new HashSet<string>();
        Dictionary<string, string> names = new Dictionary<string, string>();
        List<string> channelDefaults = new List<string>();
        List<LiveChannelEntry> shownChannels = new List<LiveChannelEntry>();
        bool[] channelOn = new bool[0], channelHued = new bool[0];
        string[] channelNamed = new string[0];
        UnityEngine.Color[] channelHue = new UnityEngine.Color[0];
        const char Gap = '\u001f';                                    // between the parts of the key

        /// <summary>Counts each change of what the tables resolve to (not each time they are resolved).</summary>
        public int Version { get; private set; }

        /// <summary>What the tables resolve to, in a few words: the same words, the same tables.</summary>
        public string Key { get; private set; } = "";

        /// <summary>The groups shown, in the table's order.</summary>
        public IReadOnlyList<string> Shown { get { return shown; } }

        /// <summary>The groups a row can show: those the source announces, then any other its manifest's streams
        /// belong to.</summary>
        public IReadOnlyList<string> Groups { get { return groups; } }

        /// <summary>True when some group is shown under a name other than its own.</summary>
        public bool Renamed { get; private set; }

        /// <summary>True when a row leaves some group out.</summary>
        public bool HidesAny { get { return hidden.Count > 0; } }

        /// <summary>How many channels the first group shown sends (its planes; 3 until one comes).</summary>
        public int ChannelCount { get; private set; } = 3;

        /// <summary>The source's own names of the channels (the first group shown's).</summary>
        public IReadOnlyList<string> ChannelDefaults { get { return channelDefaults; } }

        /// <summary>The channels' switches in the table's order: each row shown, its name and colour filled in.</summary>
        public IReadOnlyList<LiveChannelEntry> ShownChannels { get { return shownChannels; } }

        /// <summary>True when a row changes some channel's colour.</summary>
        public bool HuesChanged { get; private set; }

        /// <summary>The name a group is shown under: its row's, else its own.</summary>
        public string Name(string group) { return group != null && names.TryGetValue(group, out string n) ? n : group ?? ""; }

        /// <summary>A text of groups ("H1 + L1", "H1,L1", "L1 V1") with each put under its name.</summary>
        public string Names(string text)
        {
            if (!Renamed || string.IsNullOrEmpty(text)) return text ?? "";
            var b = new System.Text.StringBuilder(text.Length + 8);
            int i = 0;
            while (i < text.Length)
            {
                int j = i;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_' || text[j] == '-' || text[j] == '.')) j++;
                if (j == i) { b.Append(text[i]); i++; continue; }
                string word = text.Substring(i, j - i);
                b.Append(names.TryGetValue(word, out string n) ? n : word);
                i = j;
            }
            return b.ToString();
        }

        /// <summary>Whether a detection found by `ifo` is left out: its group's row is not shown, or `also` leaves it
        /// out (a screen's own switches). One found by several groups at once ("a,b"): only when each of them is.</summary>
        public bool Hides(string ifo, ICollection<string> also = null) { return LiveEntries.LeftOut(ifo, hidden, also, offered); }

        /// <summary>Whether a channel is shown (by its place, 0 the first); one past the table: shown.</summary>
        public bool ChannelShown(int channel) { return channel < 0 || channel >= channelOn.Length || channelOn[channel]; }

        /// <summary>A channel's name when a row changes it from the source's, else null.</summary>
        public string ChannelName(int channel) { return channel >= 0 && channel < channelNamed.Length ? channelNamed[channel] : null; }

        /// <summary>A channel's colour when a row changes it from its own, else `otherwise`.</summary>
        public UnityEngine.Color ChannelColour(int channel, UnityEngine.Color otherwise)
        {
            return channel >= 0 && channel < channelHued.Length && channelHued[channel] ? channelHue[channel] : otherwise;
        }

        /// <summary>The Detectors table as it stands for `kept` rows and the groups `announced` (see
        /// LiveEntries.Detectors).</summary>
        public List<LiveDetectorEntry> DetectorTable(IList<LiveDetectorEntry> kept, IList<string> announced, List<string> notes = null)
        {
            return LiveEntries.Detectors(kept, announced, offered, null, null, null, notes);
        }

        /// <summary>The Betas table as it stands for `kept` rows (see LiveEntries.Channels).</summary>
        public List<LiveChannelEntry> ChannelTable(IList<LiveChannelEntry> kept, List<string> notes = null)
        {
            return LiveEntries.Channels(kept, channelDefaults, null, notes);
        }

        /// <summary>The tables resolved anew: `detectors` and `channels`, the rows kept; `announced`, the groups the
        /// source announces, in its order; `manifest`, its streams (null: none); `planeNames`, the source's names of
        /// a group's channels, one per plane it sends, asked for the first group shown (null when none is; null
        /// itself: the usual three). True when what they resolve to changed, and <see cref="Version"/> went up.</summary>
        public bool Resolve(IList<LiveDetectorEntry> detectors, IList<string> announced, LiveManifest manifest, IList<LiveChannelEntry> channels,
            System.Func<string, List<string>> planeNames)
        {
            // the groups a row may show: those announced, then any other the manifest's streams belong to
            var groupsNow = new List<string>();
            var offeredNow = new HashSet<string>();
            if (announced != null) foreach (string g in announced) if (!string.IsNullOrEmpty(g) && offeredNow.Add(g)) groupsNow.Add(g);
            if (manifest != null) foreach (string s in manifest.Names) { string g = manifest.Group(s); if (g.Length > 0 && offeredNow.Add(g)) groupsNow.Add(g); }
            var shownNow = new List<string>();
            var namesNow = new Dictionary<string, string>();
            var hiddenNow = new HashSet<string>();
            LiveEntries.Detectors(detectors, announced, offeredNow, shownNow, namesNow, hiddenNow);
            bool renamed = false;
            foreach (var kv in namesNow) if (kv.Key != kv.Value) renamed = true;

            // the channels: the first group shown's, under the source's names (the usual three when none is known)
            List<string> defaults = planeNames != null ? planeNames(shownNow.Count > 0 ? shownNow[0] : null) : null;
            if (defaults == null) defaults = LiveManifest.DefaultChannels(3, false);
            int count = defaults.Count;
            var channelsNow = new List<LiveChannelEntry>();
            List<LiveChannelEntry> rows = LiveEntries.Channels(channels, defaults, channelsNow);
            var on = new bool[count]; var hued = new bool[count]; var named = new string[count]; var hue = new UnityEngine.Color[count];
            bool huesChanged = false;
            var done = new bool[count];
            foreach (LiveChannelEntry e in rows)
            {
                // (a row that stands for its channel: the first of the rows on a channel the source sends)
                if (e.channel < 0 || e.channel >= count || done[e.channel]) continue;
                int k = e.channel;
                done[k] = true;
                on[k] = e.shown;
                // what the row changes from the source's (an own name or colour is filled in as the source's): the
                // rest stays as each place draws it (the series' own names and colours)
                if (e.name != defaults[k]) named[k] = e.name;
                if (e.colour != LiveCwtPicture.Hue(k, count)) { hued[k] = true; hue[k] = e.colour; huesChanged = true; }
            }

            groups = groupsNow; offered = offeredNow; shown = shownNow; names = namesNow; hidden = hiddenNow; Renamed = renamed;
            ChannelCount = count; channelDefaults = defaults; shownChannels = channelsNow;
            channelOn = on; channelHued = hued; channelNamed = named; channelHue = hue; HuesChanged = huesChanged;

            // what they resolve to, in a few words: the same as before (live:meta or the manifest read again, alike),
            // nothing is built again
            var key = new System.Text.StringBuilder();
            foreach (string g in groupsNow)
                key.Append(g).Append(hiddenNow.Contains(g) ? "-" : "").Append(namesNow.TryGetValue(g, out string under) && under != g ? "=" + under : "").Append(Gap);
            key.Append(Gap);
            foreach (string g in shownNow) key.Append(g).Append(Gap);
            key.Append(Gap).Append(count);
            for (int k = 0; k < count; k++)
                key.Append(Gap).Append(defaults[k]).Append(on[k] ? "+" : "-").Append(named[k] != null ? "=" + named[k] : "")
                   .Append(hued[k] ? "#" + UnityEngine.ColorUtility.ToHtmlStringRGBA(hue[k]) : "");
            key.Append(Gap);
            foreach (LiveChannelEntry e in channelsNow) key.Append(e.channel).Append('=').Append(e.name).Append('#').Append(UnityEngine.ColorUtility.ToHtmlStringRGB(e.colour)).Append(Gap);
            string made = key.ToString();
            if (made == Key) return false;
            Key = made;
            Version++;
            return true;
        }
    }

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
