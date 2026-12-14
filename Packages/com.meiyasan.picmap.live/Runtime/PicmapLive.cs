using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// Picmap Live: a live glitch producer's results, read from its Redis streams (layout version 1 of
    /// LIVE_PROMPT.md), kept for a range of time and browsed with a cursor - the player - and each trigger
    /// added to the Picmap Viewer's reference map as it comes. Works in the editor without Play. Everything
    /// received stays in memory: nothing is written anywhere.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Picmap/Picmap Live")]
    public class PicmapLive : MonoBehaviour
    {
        /// <summary>Where the triggers come from: the producer's Redis while it runs, or an archive it wrote (a folder
        /// of `<IFO>/triggers.jsonl` and `<IFO>/png/`, or `*.jsonl` files such as a test set's expected glitches).</summary>
        public enum Source { Producer, Archive }
        [Tooltip("The producer's Redis while it runs, or a folder it wrote (triggers and their pictures; no strain).")]
        public Source source = Source.Producer;
        [Tooltip("The archive folder: read where it is, never copied (it may be proprietary).")]
        public string archiveFolder = "";
        [Tooltip("The reference collection and map an archive's positions are in (the producer's live:meta says it otherwise).")]
        public string archiveCollection = "glitches_ssl";
        public string archiveMap = "umap3";

        [Tooltip("The Redis the producer writes to: the mock (Mock~/mock_server.py), or the SSH tunnel to weber (localhost:6380).")]
        public string host = "localhost";
        public int port = 6380;
        [Tooltip("A file holding the password, outside the project; none: no password is sent.")]
        public string passwordFile = "~/.config/picmap/redis.pass";
        [Tooltip("An ssh host (an alias of ~/.ssh/config, fermi-weber for instance): the editor opens a tunnel from Port here (Local Port on the Source page) to Remote Port there (Redis Port There), and keeps it open while this source is followed. Empty: no tunnel (a Redis on this computer, or DevShare's forward).")]
        public string tunnelTo = "";
        [Tooltip("The Redis port on the ssh host the tunnel leads to (weber's producer: 6391).")]
        public int tunnelRemotePort = 6391;
        [Tooltip("Connect as soon as this is on (in the editor too).")]
        public bool connect = true;
        [Tooltip("Connected and running in the editor without Play too. Off: the screen runs only while the game plays, and stands still otherwise.")]
        public bool runOutsidePlay = true;
        /// <summary>Whether the source is followed now: Connect on, and playing or allowed to run without Play.</summary>
        public bool Running { get { return connect && (Application.isPlaying || runOutsidePlay); } }
        [Tooltip("Minutes of data kept to browse; older ones are read back from the streams when browsed to.")]
        [Range(1f, 120f)] public float keptMinutes = 15f;
        [Tooltip("Minutes of wavelet pictures kept (they are the largest part).")]
        [Range(1f, 60f)] public float keptPictureMinutes = 5f;
        [Tooltip("The detector shown in the player, the traces and the wavelet picture: one at a time, each is one R, G, B picture.")]
        public string detector = "H1";
        [Tooltip("The detectors shown, a row each: the name it is shown under, the source's group it shows, shown or not, in the order of their switches. Empty: every detector the source announces, in its order, under its own name; one it announces that no row shows gets a row of its own.")]
        public List<LiveDetectorEntry> detectorEntries = new List<LiveDetectorEntry>();
        [Tooltip("The channels' switches (the betas), a row each: the name it is shown under, the channel of the series and the pictures it stands for, its colour, shown or not. Empty: every channel the source sends, under the source's names, red, green and blue for three.")]
        public List<LiveChannelEntry> channelEntries = new List<LiveChannelEntry>();
        [Tooltip("Seconds of the traces shown, ending at the cursor.")]
        [Range(0.1f, MaxSpan)] public float window = 8f;
        [Tooltip("The map shows the glitches of the traces only: the detections within the span of time the traces show (it moves with the cursor), and not the dataset's own points - the map keeps its fit, its frame and its zoom, as with all of them. What is clicked in the traces is then always on the map.")]
        public bool mapTracesOnly;
        [Header("Zoom")]
        [Tooltip("The span of time a double click on the time axis brings back (seconds).")]
        [Min(0.1f)] public float homeSpan = 8f;
        [Tooltip("The shortest span of time the wheel can zoom in to (seconds).")]
        [Min(0.01f)] public float shortestSpan = 0.25f;
        [Tooltip("The longest span of time the wheel can zoom out to (seconds, 32 at most).")]
        [Range(0.1f, MaxSpan)] public float longestSpan = MaxSpan;
        /// <summary>The longest span of time the plots can show (seconds): longer, the wavelet pictures were drawn
        /// for minutes of data at every frame of a zoom.</summary>
        public const float MaxSpan = 32f;
        [Tooltip("The lowest frequency shown (Hz); 0: the source's own (its pictures' band).")]
        [Min(0f)] public float lowestFrequency = 0f;
        [Tooltip("The highest frequency shown (Hz); 0: the source's own, half its sampling rate. Lower to leave out the top of the band.")]
        [Min(0f)] public float highestFrequency = 0f;
        [Tooltip("How bright the wavelet pictures are drawn: 1, as sent (a byte of 255 is full); more, to bring faint glitches out (the strongest then clip).")]
        [Range(0.25f, 8f)] public float pictureGain = 1f;
        [Tooltip("The top of the scale the range line is drawn on (the stream's units, Mpc): 0 is at the foot of each lane, this value at its head. 0: by itself, from the largest value shown.")]
        [Min(0f)] public float scalarTop = 0f;
        [Header("State vector")]
        [Tooltip("The state vector's bits: place, name, whether the bit set is good, and whether it gets a row of its own under the time series. Empty: the bits the source declares, all drawn.")]
        public List<LiveBit> stateBits = new List<LiveBit>();
        [Tooltip("The names of the bits that say the detector is observing (several: \"observing, physics\"): green where one is set.")]
        public string observingBit = "observing";
        [Tooltip("The names of the bits that say the detector is locked: orange where one is set and it is not observing yet (getting ready); red where neither is set (not locked, an error).")]
        public string lockedBit = "locked";
        [Tooltip("Seconds between the live cursor and the right edge of the traces: the cursor runs that much behind, and the newest second just received shows to its right. 0: the cursor at the edge.")]
        [Min(0f)] public float cursorMargin = 1f;
        /// <summary>Where the live cursor stands in the span shown: 1 the right edge, less by the margin.</summary>
        public float CursorAt { get { return 1f - Mathf.Clamp01(cursorMargin / Mathf.Max(0.01f, window)); } }
        [Tooltip("The wavelet pictures as one (every channel added, each in its colour) or one per channel, stacked: every Live panel shows the same.")]
        [SerializeField] bool splitBetas;
        [Tooltip("The groups (detectors, cameras...) the models were trained on, separated by commas; another group's class and cluster are marked as not to be trusted. Empty: all are trusted.")]
        public string trainedOn = "";
        [Tooltip("Novelty from which a trigger is marked as novel (~1 ordinary, >> 1 unlike anything known).")]
        public float novelFrom = 2f;
        [Tooltip("Detections of the Train Classes in one group, each within this many seconds of the one before, are one train: two or more are counted and listed once, under the Train Name. 0: no trains. To be set from the source's own gaps.")]
        public float blipTrainGap = 2f;
        [Tooltip("The classes one detection of cannot tell apart from a repetition of it (Gravity Spy: Blip, Repeating Blips), separated by commas: they are grouped into trains by their times. Empty: no trains.")]
        public string trainClasses = "Blip,Repeating_Blips";
        [Tooltip("What a train of two or more is called (Gravity Spy: Repeating Blips).")]
        public string trainName = "Repeating_Blips";
        [Tooltip("What one of the Train Classes alone reads as (Gravity Spy: Blip). Empty: its own class.")]
        public string trainSingle = "Blip";
        [Tooltip("The reference dataset's value a trigger's cluster name goes in (to be coloured and filtered with the map's own).")]
        public string classField = "cluster_name";
        [Tooltip("The reference dataset's value holding each glitch's cluster (its number, as text).")]
        public string clusterField = "cluster";
        [Tooltip("The reference dataset's value a trigger's confidence goes in.")]
        public string confidenceField = "cluster_probability";
        [Tooltip("The viewer the triggers are added to; empty: the one on this object.")]
        public PicmapViewer viewer;
        [Tooltip("New glitches placed on the map before the producer is asked to fit it again (its own number, when it gives one, wins). Placing never refits: a refit takes the new ones in.")]
        public int refitAfter = 1024;
        [Tooltip("Ask the producer to refit by itself when that many have come.")]
        public bool askRefit = true;
        [Tooltip("In Play mode and in a build: Space pauses and runs, ← and → go to the previous and next trigger (Space then no longer turns the map's Attract Mode on and off).")]
        public bool playerKeys = true;
        [Header("Demo")]
        [Tooltip("The detections kept for the whole session: none is let go for its age (only Forget, Clear, a source that begins again, an archive read or this component switched off let them go), so the map and the counts hold every one, and any can be gone back to, its data and pictures read back from the source as far as it keeps them. On connecting, every detection the source still holds is read back. The data's seconds and pictures are still kept for Kept Minutes and Kept Picture Minutes (and round the time looked at).")]
        public bool keepWholeSession;

        /// <summary>Something new to show: the windows repaint.</summary>
        public static event Action Changed;

        Dictionary<string, string> manifestRaw;
        LiveManifest manifest = LiveManifest.None;

        /// <summary>What the source says its streams are (its `picmap:manifest`); empty when it says nothing.</summary>
        public LiveManifest Manifest
        {
            get
            {
                if (!ReferenceEquals(manifestRaw, link.Manifest)) { manifestRaw = link.Manifest; manifest = LiveManifest.From(manifestRaw); }
                return manifest;
            }
        }

        /// <summary>The band a group's wavelet pictures cover, low and high (1 Hz to fs/2 for a detector's whole
        /// band): its tiles stream's axis in the manifest, else live:meta's `cwt` (f_lo, f_hi), else 1 to 8192 Hz.</summary>
        public void SourceBand(string group, out double lo, out double hi)
        {
            lo = 1.0; hi = 8192.0;
            Dictionary<string, object> axis = Manifest.Axis(Manifest.StreamOf("tiles", group));
            if (axis != null && axis.Num("to") > axis.Num("from", 0) && axis.Num("from", 0) > 0) { lo = axis.Num("from"); hi = axis.Num("to"); }
            else if (LiveJson.Parse(Meta("cwt", "")) is Dictionary<string, object> cwt && cwt.Num("f_hi") > cwt.Num("f_lo", 0) && cwt.Num("f_lo", 0) > 0) { lo = cwt.Num("f_lo"); hi = cwt.Num("f_hi"); }
        }

        /// <summary>The band shown for a group: its pictures' (<see cref="SourceBand"/>) within the lowest and highest
        /// frequencies the Inspector allows.</summary>
        public void Band(string group, out double lo, out double hi)
        {
            SourceBand(group, out lo, out hi);
            Cap(ref lo, ref hi);
        }

        // the band within what the Inspector allows (never narrower than half an octave)
        void Cap(ref double lo, ref double hi)
        {
            double a = lowestFrequency > 0f ? Math.Max(lo, lowestFrequency) : lo;
            double b = highestFrequency > 0f ? Math.Min(hi, highestFrequency) : hi;
            if (b > a * 1.4) { lo = a; hi = b; }
        }

        float CapSpan(float s) { float a = Mathf.Clamp(shortestSpan, 0.01f, MaxSpan), b = Mathf.Clamp(longestSpan, a, MaxSpan); return Mathf.Clamp(s, a, b); }

        /// <summary>Something shown changed (a setting changed from a panel): every panel is drawn again.</summary>
        public void Touched() { if (Changed != null) Changed(); }

        /// <summary>The wavelet pictures one per beta (R | G | B, stacked) rather than one of them added (RGB).</summary>
        public bool cwtSplit
        {
            get { return splitBetas; }
            set { if (splitBetas == value) return; splitBetas = value; if (Changed != null) Changed(); }
        }

        readonly LiveRedis link = new LiveRedis();
        public readonly LiveStore store = new LiveStore();
        public readonly LivePictures pictures = new LivePictures();
        readonly ConcurrentQueue<LiveEntry> readBack = new ConcurrentQueue<LiveEntry>();     // answers to range / refit reads
        readonly ConcurrentQueue<Action> onMain = new ConcurrentQueue<Action>();               // answers that must touch Unity
        int addedSinceFit;
        bool refitAsked;
        Dictionary<string, string> metaAtRefit;          // live:meta as it was before the last refit: its counts are stale
        readonly Dictionary<int, string> clusterNames = new Dictionary<int, string>();             // the producer's (cluster_names)
        readonly Dictionary<int, KeyValuePair<string, double>> renaming = new Dictionary<int, KeyValuePair<string, double>>();   // asked here, not yet confirmed: name, until when
        int connectionsNamed = -1;
        int metaConnection = -1;          // the connection live:meta was last taken under
        bool namesDue, mapCame;          // a `names` event comes just before a refit's `map`: the names wait for the regrouping
        public const string Unnamed = "(unnamed)";
        Dictionary<string, string> meta;
        readonly List<string> classes = new List<string>();
        readonly List<string> ifos = new List<string>();
        readonly Dictionary<string, double> lag = new Dictionary<string, double>();
        readonly Dictionary<string, double> work = new Dictionary<string, double>();          // seconds of work per second of data, smoothed
        readonly Dictionary<string, long> made = new Dictionary<string, long>();              // the producer's own count of triggers
        string refitStage = "";                           // the producer's refit under way: its stage now, how far
        float refitProgress = -1f;
        readonly Dictionary<string, bool> observing = new Dictionary<string, bool>();
        readonly Dictionary<string, float> seen = new Dictionary<string, float>();         // stream -> when it last brought something
        string referenceCollection = "", referenceMap = "";
        int mapVersion;
        int connectionsSeen;
        float silentDrawn;
        string hostUsed, hostWas;                         // the server read now; the one read last (kept while off)
        int portUsed, portWas;
        float lastTick;

        // the cursor: following the newest data (live), or held where the user put it (browse)
        public bool Following { get; private set; } = true;
        public bool Playing { get; private set; }
        public double Cursor { get; private set; } = double.NaN;
        public float Speed { get; set; } = 1f;
        public string Selected { get; private set; }            // the trigger selected, by id

        public LiveRedis.State State { get { return link.Now; } }
        public string Problem { get { return link.Problem; } }
        public bool Proprietary { get { return source == Source.Archive ? archiveProprietary : Meta("proprietary") == "1"; } }
        public bool LabelsAccepted { get { return Meta("labels") == "1"; } }
        public string Mode { get { return source == Source.Archive ? "archive" : Meta("mode", "?"); } }
        /// <summary>What reading the archive found (or why it could not).</summary>
        public string ArchiveNote { get; private set; } = "";
        bool archiveProprietary;
        string archiveRead;
        Source sourceUsed = (Source)(-1);
        /// <summary>The groups the source announces (live:meta's `ifos`; an archive's, from its triggers, sorted), in
        /// its order, before the Detectors table: what its rows are bound to.</summary>
        public IReadOnlyList<string> SourceDetectors { get { return ifos; } }

        /// <summary>The detectors shown, in the Detectors table's order: each the source's group a row shows (its data
        /// are kept and read under that group). No row kept: every group the source announces, in its order.</summary>
        public IReadOnlyList<string> Detectors { get { Resolve(); return tables.Shown; } }

        /// <summary>The groups a row of the Detectors table can show: those the source announces, then any other its
        /// manifest's streams belong to.</summary>
        public IReadOnlyList<string> DetectorGroups { get { Resolve(); return tables.Groups; } }

        /// <summary>The name a group is shown under: its row's in the Detectors table, else its own.</summary>
        public string DetectorName(string group) { Resolve(); return tables.Name(group); }

        /// <summary>A text of groups ("H1 + L1", "H1,L1", "L1 V1") with each put under its name in the Detectors table.</summary>
        public string DetectorNames(string text) { Resolve(); return tables.Names(text); }

        /// <summary>Whether a detection found by `ifo` is left out: its group's row in the Detectors table is not
        /// shown (its lanes, its switch and its detections, everywhere), or `also` leaves it out (a screen's own
        /// switches). One found by several groups at once ("a,b"): only when each of them is.</summary>
        public bool Hides(string ifo, ICollection<string> also = null) { Resolve(); return tables.Hides(ifo, also); }

        /// <summary>True when the Detectors table leaves some detector out.</summary>
        public bool HidesAny { get { Resolve(); return tables.HidesAny; } }

        /// <summary>The Detectors table as it stands (copies of its rows): the rows kept, then a row for each group the
        /// source announces that none shows. `notes`, when given: for each row why it shows nothing ("" when it does).</summary>
        public List<LiveDetectorEntry> DetectorTable(List<string> notes = null)
        {
            Resolve();
            return tables.DetectorTable(detectorEntries, ifos, notes);
        }

        /// <summary>How many channels the detectors' series and pictures hold: the first detector shown's planes (3
        /// until one comes).</summary>
        public int ChannelCount { get { Resolve(); return tables.ChannelCount; } }

        /// <summary>The channels' switches in the Betas table's order: each row shown, its name and colour filled in.</summary>
        public IReadOnlyList<LiveChannelEntry> ChannelEntries { get { Resolve(); return tables.ShownChannels; } }

        /// <summary>The Betas table as it stands (copies of its rows): the rows kept, then a row for each channel the
        /// source sends that none stands for. `notes`, when given: for each row why it shows nothing ("" when it does).</summary>
        public List<LiveChannelEntry> ChannelTable(List<string> notes = null)
        {
            Resolve();
            return tables.ChannelTable(channelEntries, notes);
        }

        /// <summary>The source's own names of the Betas table's channels (the first detector shown's).</summary>
        public IReadOnlyList<string> ChannelDefaults { get { Resolve(); return tables.ChannelDefaults; } }

        /// <summary>Whether the Betas table shows a channel (by its place, 0 the first); one past the table: shown.</summary>
        public bool ChannelShown(int channel) { Resolve(); return tables.ChannelShown(channel); }

        /// <summary>A channel's name: its row's in the Betas table when it was changed there, else `otherwise` (the
        /// source's, as the place it is drawn in names it).</summary>
        public string ChannelName(int channel, string otherwise)
        {
            Resolve();
            return tables.ChannelName(channel) ?? otherwise;
        }

        /// <summary>A channel's colour: its row's in the Betas table when it was changed there, else `otherwise`.</summary>
        public Color ChannelColour(int channel, Color otherwise) { Resolve(); return tables.ChannelColour(channel, otherwise); }

        /// <summary>True when the Betas table changes some channel's colour (the pictures are then drawn in them).</summary>
        public bool ChannelColoursChanged { get { Resolve(); return tables.HuesChanged; } }

        /// <summary>A channel's name as the source gives it: the stream's own in the manifest (the wavelet tiles' for
        /// the pictures, the bands' for the series), else live:meta's betas, else LiveManifest.DefaultChannels.</summary>
        public string SourceChannelName(string ifo, int channel, bool series)
        {
            int n = series ? store.Channels(ifo) : store.Planes(ifo);
            string stream = series ? "bands:" + ifo : Manifest.StreamOf("tiles", ifo);
            List<string> names = LiveEntries.ChannelNames(Manifest.Channels(stream), betas, n, series);
            return channel >= 0 && channel < names.Count ? names[channel] : "channel " + (channel + 1);
        }

        /// <summary>Counts each change of what the tables resolve to (a row changed, the source announced other groups
        /// or channels, other names): what is built from them is built again. live:meta and the manifest read again
        /// alike leave it as it is.</summary>
        public int TablesVersion { get { Resolve(); return tables.Version; } }

        /// <summary>The tables as resolved, in a few words (the groups shown and their names, the channels' switches):
        /// what changes when the switches are to be made again.</summary>
        public string TablesKey { get { Resolve(); return tables.Key; } }

        // -- the tables resolved: again when what they depend on may have changed (the groups announced and live:meta,
        // the manifest, the rows kept, the first group's planes), looked at whenever they are read ------------------
        readonly LiveTables tables = new LiveTables();
        readonly List<double> betas = new List<double>();             // live:meta's cwt betas
        int announced;                                                // counts each time the groups announced (or live:meta) are read
        int tablesSig = int.MinValue;
        LiveManifest tablesManifest;
        Func<string, List<string>> planeNames;

        void Resolve()
        {
            LiveManifest m = Manifest;
            string first = tables.Shown.Count > 0 ? tables.Shown[0] : null;
            int sig;
            unchecked
            {
                sig = ((17 + announced) * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m)) * 31 + store.Planes(first);
                sig = sig * 31 + (first ?? "").GetHashCode();
                if (detectorEntries != null)
                {
                    sig = sig * 31 + detectorEntries.Count;
                    foreach (LiveDetectorEntry e in detectorEntries)
                        if (e != null) sig = ((sig * 31 + (e.name ?? "").GetHashCode()) * 31 + (e.group ?? "").GetHashCode()) * 31 + (e.shown ? 1 : 2);
                }
                if (channelEntries != null)
                {
                    sig = sig * 31 + channelEntries.Count;
                    foreach (LiveChannelEntry e in channelEntries)
                        if (e != null) sig = (((sig * 31 + (e.name ?? "").GetHashCode()) * 31 + e.channel) * 31 + e.colour.GetHashCode()) * 31 + (e.shown ? 1 : 2);
                }
            }
            if (sig == tablesSig && ReferenceEquals(m, tablesManifest)) return;
            tablesSig = sig;
            tablesManifest = m;
            // (made again even when nothing changed: its version goes up only when what it resolves to does)
            if (planeNames == null) planeNames = PlaneNames;
            tables.Resolve(detectorEntries, ifos, m, channelEntries, planeNames);
            // the detector shown is one of those shown
            if (tables.Shown.Count > 0 && !Contains(tables.Shown, detector)) detector = tables.Shown[0];
        }

        // the source's names of a group's planes: its tiles stream's in the manifest, else live:meta's betas, else
        // the usual ones (no group shown yet: the betas, else the usual three)
        List<string> PlaneNames(string ifo)
        {
            LiveManifest m = Manifest;
            return LiveEntries.ChannelNames(ifo != null ? m.Channels(m.StreamOf("tiles", ifo)) : null, betas, store.Planes(ifo), false);
        }

        /// <summary>What keeps the detections of the detectors the Detectors table leaves out off the map: given to
        /// the viewer (its liveItemShown) when nothing else is. A PicmapLiveHud gives its own in its place, which
        /// leaves them out too, with its own switches.</summary>
        public Predicate<string> MapShown { get { if (mapShown == null) mapShown = ShownOnMap; return mapShown; } }
        Predicate<string> mapShown;
        int mapToldFor = -1;          // the tables' version the map was last told of
        bool mapHid;                  // whether the tables left some detector out then

        // (asked for each detection on the map when it is sorted again: nothing resolved here)
        bool ShownOnMap(string id)
        {
            if (!tables.HidesAny && !mapTracesOnly) return true;
            LiveTrigger t = store.Trigger(id);
            return t == null || (!tables.Hides(t.ifo) && InTraces(t));
        }

        /// <summary>Whether a detection is on the map as far as Map Traces Only goes: always when it is off; when it
        /// is on, while its time is within the span the traces show.</summary>
        public bool InTraces(LiveTrigger t)
        {
            if (!mapTracesOnly || t == null) return true;
            Span(out double start, out double end);
            return double.IsNaN(start) || (t.gps >= start && t.gps <= end);
        }

        // Map Traces Only followed on the map: the dataset's own points hidden (the map kept as fitted) or shown
        // again when it is switched, and the detections sorted again as the traces' span moves (ten times a second
        // at most)
        [NonSerialized] int tracesOnlySaid = -1;
        [NonSerialized] double spanSaid = double.NaN;
        [NonSerialized] float spanSaidAt;
        void FollowTracesOnly()
        {
            PicmapViewer v = Viewer;
            if (v == null) return;
            int want = mapTracesOnly ? 1 : 0;
            if (want != tracesOnlySaid)
            {
                bool first = tracesOnlySaid < 0;
                tracesOnlySaid = want;
                if (first && !mapTracesOnly) return;            // (off from the start: nothing to undo)
                v.HideItems(mapTracesOnly || v.startEmpty);
                v.RefilterLive();
                spanSaid = double.NaN;
            }
            if (!mapTracesOnly) return;
            Span(out double start, out double end);
            float now = Time.realtimeSinceStartup;
            if (double.IsNaN(start) || (!double.IsNaN(spanSaid) && Math.Abs(start - spanSaid) < 0.05) || now - spanSaidAt < 0.1f) return;
            spanSaid = start;
            spanSaidAt = now;
            v.RefilterLive();
        }

        // the map told which detections it leaves out, with this one's choice when no other is given; again when the
        // tables change. The panels are told too when the tables change without a word (an Undo or a Redo of an edit
        // in the Inspector: only the Inspector's own edits say so)
        [NonSerialized] int tablesSaid = -1;
        void TellMap()
        {
            int now = TablesVersion;
            if (now != tablesSaid)
            {
                bool first = tablesSaid < 0;
                tablesSaid = now;
                if (!first && Changed != null) Changed();
            }
            PicmapViewer v = Viewer;
            if (v == null) return;
            if (v.liveItemShown == null) { v.liveItemShown = MapShown; mapToldFor = -1; mapHid = false; }
            if (!ReferenceEquals(v.liveItemShown, mapShown)) return;
            int version = TablesVersion;
            if (version == mapToldFor) return;
            // (sorted again when it leaves some out, or left some out before)
            bool hides = tables.HidesAny;
            if (hides || mapHid) v.RefilterLive();
            mapToldFor = version;
            mapHid = hides;
        }

        public IReadOnlyList<string> Classes { get { return classes; } }
        public string ReferenceMap { get { return referenceMap; } }
        public string ReferenceCollection { get { return referenceCollection; } }
        public int MapVersion { get { return mapVersion; } }
        public long Received { get { return link.Received; } }
        public double Lag(string ifo) { double v; return lag.TryGetValue(ifo, out v) ? v : double.NaN; }
        /// <summary>The GPS up to which a detector's triggers are final (its `stats` `final_to`); NaN when the source
        /// does not say (then every trigger is taken as final when it comes).</summary>
        public double FinalTo(string ifo) { double v; return finalTo.TryGetValue(ifo, out v) ? v : double.NaN; }
        readonly Dictionary<string, double> finalTo = new Dictionary<string, double>();

        /// <summary>Triggers taken back by the source ("retracted") since connecting.</summary>
        public int Retracted { get; private set; }

        /// <summary>The detectors a coincidence still waits for: those whose triggers are not yet final up to its GPS
        /// (their `final_to` before it). None when it is final, or when the source gives no `final_to`.</summary>
        public List<string> AwaitedBy(LiveCoinc c)
        {
            var who = new List<string>();
            if (c == null || c.stage == "final" || c.stage == "") return who;
            foreach (string g in ifos) { double f = FinalTo(g); if (!double.IsNaN(f) && f < c.gps) who.Add(g); }
            return who;
        }

        /// <summary>A coincidence that may still change: sent as preliminary, and some detector not yet final up to
        /// its GPS. Closed on GPS only (every detector's final_to past it), never on a timeout: a detector that stops
        /// moves its final_to past the gap.</summary>
        public bool Pending(LiveCoinc c)
        {
            if (c == null || c.stage != "preliminary") return false;
            bool anySaid = false;
            foreach (string g in ifos) { double f = FinalTo(g); if (double.IsNaN(f)) continue; anySaid = true; if (f < c.gps) return true; }
            return !anySaid;               // (no final_to from any detector: pending until the source says final)
        }

        /// <summary>Seconds a detector's replay was moved by (`live:meta shift:<IFO>`), 0 for none.</summary>
        public double Shift(string ifo) { double v; return shift.TryGetValue(ifo, out v) ? v : 0.0; }
        public bool Shifted(string ifo) { return Shift(ifo) != 0.0; }
        readonly Dictionary<string, double> shift = new Dictionary<string, double>();

        /// <summary>A coincidence that means something: false when one of its detectors is time-shifted (put on another
        /// run's clock), except for software injections, which are made in each detector's data.</summary>
        public bool Physical(LiveTrigger t)
        {
            if (t == null) return true;
            if (t.kind == "software injection") return true;
            if (Shifted(t.ifo)) return t.coinc.Count == 0;
            foreach (string o in t.coinc) { LiveTrigger ot = store.Trigger(o); if (ot != null && Shifted(ot.ifo)) return false; }
            return true;
        }
        /// <summary>Seconds the producer works on each second of a detector's data (smoothed): below 1, it keeps up.</summary>
        public double Work(string ifo) { double v; return work.TryGetValue(ifo, out v) ? v : double.NaN; }
        /// <summary>Triggers the producer has found in a detector's data since it started (its own count).</summary>
        public long Made(string ifo) { long v; return made.TryGetValue(ifo, out v) ? v : -1; }
        /// <summary>The producer's refit under way, as it reports it (`refit` events): its stage ("" when it says
        /// nothing), and how far (0..1, below 0 unknown).</summary>
        public string RefitStage { get { return refitStage; } }
        public float RefitProgress { get { return refitProgress; } }
        /// <summary>Glitches placed since the map was last fitted (the producer's count when it gives one).</summary>
        public int AddedSinceFit
        {
            get
            {
                if (meta == null || meta == metaAtRefit) return addedSinceFit;       // until live:meta is read again after a refit
                // the source's own count when it gives one: it alone knows what came since its fit (the count kept
                // here goes on through recompiles and reconnections, and asked for a refit after every refit)
                if (int.TryParse(Meta("added_since_fit"), out int theirs)) return theirs;
                return addedSinceFit;
            }
        }
        /// <summary>What the last refit changed here, in a few words.</summary>
        public string RefitNote { get { return refitWhat.Length == 0 ? "" : "map v" + mapVersion + ": " + refitWhat + (refitLive.Length > 0 ? ", " + refitLive : ""); } }
        string refitWhat = "", refitLive = "";
        /// <summary>How many make the map due for a refit (the producer's number when it gives one).</summary>
        public int RefitAfter { get { return int.TryParse(Meta("refit_after"), out int theirs) && theirs > 0 ? theirs : Math.Max(1, refitAfter); } }
        public bool RefitAsked { get { return refitAsked; } }
        public bool Observing(string ifo) { bool v; return !observing.TryGetValue(ifo, out v) || v; }
        /// <summary>Whether the producer has said the detector's state (`state` events) at all.</summary>
        // A group's state bits and what they mean, worked out once: asked for every sample drawn (tens of
        // thousands a redraw), so nothing here may allocate. Made again when the manifest or the Inspector's
        // bits and names change (looked at twice a second).
        sealed class StateOfGroup
        {
            public List<LiveBit> bits = new List<LiveBit>();
            public uint observing, locked;
            public string observingName = "", lockedName = "";
        }
        readonly Dictionary<string, StateOfGroup> stateOf = new Dictionary<string, StateOfGroup>();
        string stateKey;
        LiveManifest stateManifest;
        float stateLooked = -1f;

        StateOfGroup StateFor(string ifo)
        {
            float now = Time.realtimeSinceStartup;
            LiveManifest m = Manifest;
            if (now - stateLooked > 0.5f || now < stateLooked || !ReferenceEquals(m, stateManifest))
            {
                stateLooked = now;
                var key = new System.Text.StringBuilder(observingBit).Append('|').Append(lockedBit);
                if (stateBits != null) foreach (LiveBit b in stateBits) key.Append('|').Append(b.bit).Append(b.name).Append(b.good ? '+' : '-').Append(b.shown ? 's' : 'h');
                string k = key.ToString();
                if (k != stateKey || !ReferenceEquals(m, stateManifest)) { stateKey = k; stateManifest = m; stateOf.Clear(); }
            }
            StateOfGroup g;
            if (stateOf.TryGetValue(ifo ?? "", out g)) return g;
            g = new StateOfGroup();
            if (stateBits != null && stateBits.Count > 0) g.bits = stateBits;
            else { string stream = m.StreamOf("flags", ifo); if (stream != null) g.bits = m.BitList(stream); }
            g.observing = MaskOf(g.bits, observingBit, out g.observingName);
            g.locked = MaskOf(g.bits, lockedBit, out g.lockedName);
            stateOf[ifo ?? ""] = g;
            return g;
        }

        /// <summary>The state vector's bits of a group: the Inspector's when it lists some, else the source's.</summary>
        public List<LiveBit> StateBits(string ifo) { return StateFor(ifo).bits; }

        // the bits named in a list ("observing, physics"): their mask, and the first one's name
        static uint MaskOf(List<LiveBit> bits, string names, out string first)
        {
            first = "";
            uint mask = 0;
            foreach (string part in (names ?? "").Split(','))
            {
                string name = part.Trim();
                if (name.Length == 0) continue;
                foreach (LiveBit b in bits)
                    if (string.Equals((b.name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)) { mask |= 1u << (b.bit & 31); if (first.Length == 0) first = b.name.Trim(); }
            }
            return mask;
        }

        /// <summary>A group's state by its state vector: observing (one of the Observing Bits set), getting ready
        /// (not observing, one of the Locked Bits set), down (neither), or unknown (no such bits declared).</summary>
        public LiveState StateOf(string ifo, uint word)
        {
            StateOfGroup g = StateFor(ifo);
            if (g.observing == 0 && g.locked == 0) return LiveState.Unknown;
            if ((word & g.observing) != 0) return LiveState.Observing;
            if ((word & g.locked) != 0) return LiveState.Ready;
            return LiveState.Down;
        }

        /// <summary>The bits that make the state (observing, locked): the others are flags of their own.</summary>
        public uint StateMask(string ifo) { StateOfGroup g = StateFor(ifo); return g.observing | g.locked; }

        /// <summary>A group's state at a time; unknown when no state vector covers it.</summary>
        public LiveState StateAt(string ifo, double t)
        {
            if (double.IsNaN(t)) return LiveState.Unknown;
            LiveSecond sec = store.At(ifo, t);
            if (sec == null || sec.flags == null || sec.FlagCount == 0) return LiveState.Unknown;
            double dt = sec.flagsDt > 0 ? sec.flagsDt : 1.0 / sec.FlagCount;
            int k = Mathf.Clamp((int)((t - sec.t0) / dt), 0, sec.FlagCount - 1);
            return StateOf(ifo, sec.Flag(k));
        }

        /// <summary>A state in words, from the bits' own names: "Observing", "Locked, not observing", "Not locked".</summary>
        public string StateWords(string ifo, LiveState state)
        {
            StateOfGroup g = StateFor(ifo);
            string obs = g.observingName, locked = g.lockedName;
            string Cap(string w) { return w.Length > 0 ? char.ToUpperInvariant(w[0]) + w.Substring(1) : w; }
            switch (state)
            {
                case LiveState.Observing: return Cap(obs);
                case LiveState.Ready: return Cap(locked) + (obs.Length > 0 ? ", not " + obs : "");
                case LiveState.Down: return "Not " + (locked.Length > 0 ? locked : obs);
                default: return "";
            }
        }

        /// <summary>Green observing, orange getting ready, red down.</summary>
        public static Color StateColour(LiveState state)
        {
            return state == LiveState.Observing ? new Color(0.3f, 0.85f, 0.45f) : state == LiveState.Ready ? new Color(1f, 0.62f, 0.2f) : state == LiveState.Down ? new Color(0.95f, 0.3f, 0.22f) : new Color(0.6f, 0.62f, 0.68f);
        }

        public bool StateKnown(string ifo) { return observing.ContainsKey(ifo); }
        /// <summary>Seconds since a stream last brought something ("strain:H1", "bands:H1", "cwt:H1", "triggers",
        /// "events"); below 0: never since connecting.</summary>
        public float Age(string stream) { float t; return seen.TryGetValue(stream, out t) ? Time.realtimeSinceStartup - t : -1f; }

        /// <summary>Seconds without data after which a source is shown as stopped ("no data for N s", "live" off):
        /// more than a producer's gaps between bursts (weber's G1 sends up to 8 s apart).</summary>
        public const float SilentAfter = 10f;

        /// <summary>Seconds since a detector's streams last brought anything; NaN while none has come since connecting.</summary>
        public float SilenceOf(string ifo)
        {
            float best = float.NaN, now = Time.realtimeSinceStartup;
            string tail = ":" + ifo;
            foreach (var kv in seen) if (kv.Key.EndsWith(tail)) { float a = now - kv.Value; if (float.IsNaN(best) || a < best) best = a; }
            return best;
        }

        /// <summary>Seconds since any detector last brought anything (the liveliest one's); NaN while none has come.</summary>
        public float Silence
        {
            get
            {
                float best = float.NaN;
                foreach (string g in ifos) { float a = SilenceOf(g); if (!float.IsNaN(a) && (float.IsNaN(best) || a < best)) best = a; }
                return best;
            }
        }

        /// <summary>The source has stopped: something came once, and nothing for SilentAfter seconds now.</summary>
        public bool Silent { get { float s = Silence; return !float.IsNaN(s) && s >= SilentAfter; } }

        public static string SilenceText(float seconds) { return "no data for " + Mathf.FloorToInt(seconds) + " s"; }

        string Meta(string key, string or = "")
        {
            string v;
            return meta != null && meta.TryGetValue(key, out v) ? v : or;
        }

        /// <summary>The live component to show: the selected object's, else the first enabled.</summary>
        public static PicmapLive Current
        {
            get
            {
#if UNITY_EDITOR
                GameObject sel = UnityEditor.Selection.activeGameObject;
                if (sel != null && sel.GetComponent<PicmapLive>() != null) return sel.GetComponent<PicmapLive>();
#endif
                foreach (PicmapLive l in open) if (l != null && l.isActiveAndEnabled) return l;
                return null;
            }
        }

        // the enabled ones (a search of the scene would miss one kept out of the saved scene)
        static readonly List<PicmapLive> open = new List<PicmapLive>();

        public PicmapViewer Viewer
        {
            // its own object's viewer; on an object of its own, the scene's (the one shown)
            get { if (this == null) return null; if (viewer == null) viewer = GetComponent<PicmapViewer>(); if (viewer == null) viewer = PicmapViewer.Showing; return viewer; }
        }

        void OnEnable()
        {
            window = Mathf.Clamp(window, 0.1f, MaxSpan);          // (a scene saved with a longer one)
            if (!open.Contains(this)) open.Add(this);
            PicmapViewer.LivePicked += Picked;
            lastTick = Time.realtimeSinceStartup;
            pictures.fetch = (key, done) => { link.Get(key, done); return true; };
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorApplication.update += Tick;
#endif
        }

        void OnDisable()
        {
            if (Viewer != null) { Viewer.SpaceTaken = false; Viewer.BackgroundTask = ""; }      // Space turns Attract Mode on and off again
            if (encoder != null) { encoder.Dispose(); encoder = null; }
            open.Remove(this);
            PicmapViewer.LivePicked -= Picked;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= Tick;
#endif
            link.Stop();
            hostUsed = null;
            if (Viewer != null)
            {
                Viewer.ClearLive();
                Viewer.fullPictureFetch = null;
                if (mapShown != null && ReferenceEquals(Viewer.liveItemShown, mapShown)) Viewer.liveItemShown = null;
            }
            store.Clear();
            asked.Clear();
            waiting.Clear();
            pictures.Clear();
            lastLive = null;
            Cleared++;
        }

        void Update()
        {
            if (!Application.isPlaying) return;
            Tick();
            if (Viewer != null) Viewer.SpaceTaken = playerKeys;
            if (playerKeys) Keys();
        }

        // Play mode and a build: the editor windows' keys, from the keyboard (the Input System when the project has it)
        void Keys()
        {
#if PICMAP_INPUT_SYSTEM
            UnityEngine.InputSystem.Keyboard k = UnityEngine.InputSystem.Keyboard.current;
            if (k == null) return;
            if (k.spaceKey.wasPressedThisFrame) TogglePause();
            if (k.leftArrowKey.wasPressedThisFrame) StepTrigger(-1);
            if (k.rightArrowKey.wasPressedThisFrame) StepTrigger(1);
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.Space)) TogglePause();
            if (Input.GetKeyDown(KeyCode.LeftArrow)) StepTrigger(-1);
            if (Input.GetKeyDown(KeyCode.RightArrow)) StepTrigger(1);
#endif
        }

        void Tick()
        {
            if (this == null) return;
            if (LiveTrain.Configure(trainClasses, trainName, trainSingle)) store.Relabelled();
            store.Regroup(blipTrainGap);
            PlacePending();
            GuessNearest();
            ScorePlacements();
            FollowReference();
            if (Viewer != null)
            {
                // the refit as background work on the map: the producer's stage when it reports one, else waiting
                if ((refitAsked || refitStage.Length > 0) && refitHeard >= 0f && Time.realtimeSinceStartup - refitHeard > RefitSilence)
                    AbandonRefit("no word of the refit for " + RefitSilence.ToString("0") + " s: given up");
                Viewer.BackgroundTask = refitStage.Length > 0 || refitAsked ? "Updating the map" : "";
                Viewer.BackgroundProgress = refitStage.Length > 0 ? refitProgress : -1f;
            }
            TellMap();
            FollowTracesOnly();
            float now = Time.realtimeSinceStartup, dt = Mathf.Clamp(now - lastTick, 0f, 0.25f);
            // the newest time, running with the clock between the seconds that arrive (they come one at a time)
            if (double.IsNaN(store.Newest)) smoothNewest = double.NaN;
            else if (double.IsNaN(smoothNewest) || Math.Abs(store.Newest - smoothNewest) > 3.0) smoothNewest = store.Newest;
            else
            {
                double lag = store.Newest - smoothNewest;
                smoothNewest = Math.Min(store.Newest, smoothNewest + dt * (lag > 1.0 ? 1.0 + 0.5 * (lag - 1.0) : 1.0));
            }
            lastTick = now;
            if (sourceUsed != source) SwitchSource();
            if (source == Source.Archive)
            {
                // an archive: read once (again when the folder changes); no producer, no strain, nothing trimmed
                bool changed = archiveRead != archiveFolder;
                if (changed) LoadArchive();
                bool came = pictures.Poll();
                while (onMain.TryDequeue(out Action a)) { a(); came = true; }
                if (Ease(dt)) came = true;
                if (Stretch(dt)) came = true;
                if (Following) Cursor = store.Newest;
                else if (Step(dt)) came = true;
                if ((changed || came) && Changed != null) Changed();
                return;
            }
            bool connect = Running;          // (not without Play, when the screen is to run only while the game plays)
            if (connect && (hostUsed != host || portUsed != port || link.Now == LiveRedis.State.Off))
            {
                // another server: nothing of the one before is kept (its detectors, seconds, triggers, map points)
                if (hostWas != null && (hostWas != host || portWas != port)) Forget();
                hostUsed = hostWas = host; portUsed = portWas = port;
                link.CatchUpSeconds = (int)(keptMinutes * 60f);
                link.CatchUpPictures = (int)Mathf.Min(keptPictureMinutes * 60f, 32f);
                link.CatchUpTriggers = keepWholeSession ? LiveRedis.SessionTriggers : LiveRedis.UsualTriggers;
                link.Start(host, port, Password());
            }
            else if (!connect && link.Now != LiveRedis.State.Off) { link.Stop(); hostUsed = null; }
            bool any = false;
            // (a new connection may have what the last did not: nothing asked of that one stands)
            if (link.Connections != connectionsSeen) { connectionsSeen = link.Connections; asked.Clear(); any = true; }
            // (the source's live:meta first; a new connection's names and fit are read once its own live:meta is
            // here - it comes a moment after the connection is counted - so they go by this source's fit, not by
            // the one before's)
            if (link.Meta != meta && link.Meta != null) { meta = link.Meta; metaConnection = link.Connections; ReadMeta(); any = true; }
            if (link.Now == LiveRedis.State.Open && connectionsNamed != link.Connections && meta != null && metaConnection == link.Connections)
            {
                connectionsNamed = link.Connections;
                ReadNames();
                if (mapVersion > 1) ApplyVersion(mapVersion);         // refitted before this display came: its places and clusters
            }
            // the names came back empty (read while the source was still starting, or lost): asked again, every few seconds
            if (link.Now == LiveRedis.State.Open && meta != null && clusterNames.Count == 0 && Time.realtimeSinceStartup - namesAsked > 3f) ReadNames();
            if (renaming.Count > 0) GiveUpRenames();
            int budget = 400;                           // entries a frame, so the catch-up on connecting never stalls the editor
            while (budget-- > 0 && link.TryNext(out LiveEntry e)) { Take(e); any = true; }
            // names for new cluster numbers would land on the old groups: after a refit they are read once regrouped
            if (namesDue && !mapCame) ReadNames();
            namesDue = mapCame = false;
            while (budget-- > 0 && readBack.TryDequeue(out LiveEntry e)) { Take(e); any = true; }
            while (onMain.TryDequeue(out Action a)) { a(); any = true; }
            if (pictures.Poll()) any = true;
            // the cursor: following, a play-head gliding with the clock a little behind the newest data (which comes
            // a second at a time), so the plots shift smoothly; moving at the chosen speed while playing
            if (Ease(dt)) any = true;
            if (Stretch(dt)) any = true;
            if (Following) { if (Glide(dt)) any = true; }
            if (ReleaseWaiting()) any = true;
            // the cursor left outside what is kept (the source started again, or the time it stood at was let go): live
            // again (a detection kept, however old, is within reach: the cursor held on it stays)
            if (!Following && !double.IsNaN(Cursor) && !double.IsNaN(store.Newest) && (Cursor > store.Newest + 2.0 || Cursor < store.Reach - 2.0)) { Follow(); any = true; }
            else if (Step(dt)) any = true;
            // a stopped source: drawn again each second, so "no data for N s" counts
            if (Silent && now - silentDrawn >= 1f) { silentDrawn = now; any = true; }
            if (any)
            {
                // the time looked at: where the cursor glides to (what is read back for it comes while it is on its way)
                double looked = !double.IsNaN(glideTo) ? glideTo : Cursor, around = 2.0 * window + 4.0;
                // (the seconds round it stay whole, however old: they are what is looked at)
                foreach (LiveTrigger gone in store.Trim(keptMinutes * 60.0, keptPictureMinutes * 60.0, Following ? double.NaN : looked, around,
                                                        keepWholeSession ? double.PositiveInfinity : keptMinutes * 60.0))
                    if (Viewer != null) Viewer.RemoveLive(gone.id);
                // what was read back somewhere else is let go there: asked again when it is gone back to
                ForgetAsksAway(Following ? double.NaN : looked, around);
                // paused far back: what was let go there is read back (for the time glided to, not on the way; the
                // span shown, once it has its new length, not at each step of its stretch)
                if (!Following && !double.IsNaN(looked) && !WindowMoving) AskIfMissing(looked - window, looked + window);
                if (Changed != null) Changed();
            }
        }

        // from the producer to an archive or back: everything shown so far let go
        void SwitchSource()
        {
            sourceUsed = source;
            Forget();
            if (source == Source.Archive)
                pictures.fetch = (path, done) => { Task.Run(() => { byte[] b = null; try { if (File.Exists(path)) b = File.ReadAllBytes(path); } catch (Exception) { } done(b); }); return true; };
            else pictures.fetch = (key, done) => { link.Get(key, done); return true; };
        }

        /// <summary>Everything shown so far let go and the link closed: a new source, or another server (even at the
        /// same address, a tunnel taking a stopped test stream's port), begins from nothing.</summary>
        int forgotten;                   // counts Forget: an answer asked before it is the last source's

        public void Forget()
        {
            link.Stop();
            forgotten++;
            clearedTo = double.NegativeInfinity;
            while (readBack.TryDequeue(out _)) { }      // what the last source still answered: not this one's
            while (onMain.TryDequeue(out _)) { }
            hostUsed = null;
            hostWas = null;
            archiveRead = null;
            meta = null;
            lastSecond.Clear();
            AbandonRefit("");
            addedSinceFit = 0; askAgainFrom = 0;
            store.Clear();
            asked.Clear();
            waiting.Clear();
            pictures.Clear();
            classes.Clear();
            ifos.Clear();
            betas.Clear();
            announced++;
            clusterNames.Clear();
            renaming.Clear();
            observing.Clear();
            seen.Clear();
            finalTo.Clear();
            lag.Clear();
            shift.Clear();
            Retracted = 0;
            stateOf.Clear();
            pendingPlaces = null;
            lastLive = null;
            mapVersion = 0;
            Selected = null;
            Cleared++;
            Follow();
            if (Viewer != null) { Viewer.ClearLive(); Viewer.fullPictureFetch = null; }
            if (Changed != null) Changed();
        }

        /// <summary>Counts each time what was kept was let go (Forget, ClearData, a source that began again, an archive
        /// read, this component switched off): what a panel made from the data (a decoded picture, kept by its
        /// detector and time) is made again, never shown from what was let go.</summary>
        public int Cleared { get; private set; }

        /// <summary>The detections and the data kept so far deleted - the traces and their pictures, the detections and
        /// their points on the map - the source still followed: what comes next is shown as it comes, and nothing
        /// from before comes back (a range asked again, a new connection's catch-up). The map keeps its reference
        /// glitches.</summary>
        public void ClearData()
        {
            if (!double.IsNaN(store.Newest)) clearedTo = Math.Max(clearedTo, store.Newest);
            while (readBack.TryDequeue(out _)) { }
            if (Viewer != null) Viewer.ClearLive();
            store.Clear();
            asked.Clear();
            waiting.Clear();
            pictures.Clear();
            Selected = null;
            Retracted = 0;
            Cleared++;
            Follow();
            if (Changed != null) Changed();
        }

        // the time before which the data were deleted (ClearData): what comes of them again is left out
        [NonSerialized] double clearedTo = double.NegativeInfinity;

        // an entry's time: a detection's, a second's start (NaN: one without, an event)
        static double TimeOf(LiveEntry e) { return e.stream == "triggers" ? e.Num("gps", e.Num("t0", double.NaN)) : e.Num("t0", double.NaN); }

        /// <summary>The archive read again (its folder may have new triggers).</summary>
        public void ReloadArchive() { archiveRead = null; }

        // every trigger of the archive onto the map: `<IFO>/triggers.jsonl` the producer writes, or `*.jsonl` beside
        // the strain files of a test set; README.json says whether it is proprietary
        void LoadArchive()
        {
            archiveRead = archiveFolder;
            store.Clear();
            asked.Clear();
            waiting.Clear();
            Cleared++;
            classes.Clear();
            ifos.Clear();
            announced++;
            if (Viewer != null) Viewer.ClearLive();
            Selected = null;
            referenceCollection = archiveCollection;
            referenceMap = archiveMap;
            mapVersion = 1;
            archiveProprietary = false;
            string root = (archiveFolder ?? "").Trim();
            if (root.StartsWith("~")) root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + root.Substring(1);
            if (root.Length == 0 || !Directory.Exists(root)) { ArchiveNote = root.Length == 0 ? "no folder chosen" : "no such folder"; return; }
            List<string> files = new List<string>();
            foreach (string d in Directory.GetDirectories(root)) { string f = Path.Combine(d, "triggers.jsonl"); if (File.Exists(f)) files.Add(f); }
            files.AddRange(Directory.GetFiles(root, "*.jsonl"));
            int read = 0, bad = 0, placedHere = 0;
            foreach (string f in files)
                foreach (string line in File.ReadLines(f))
                {
                    if (line.Trim().Length == 0) continue;
                    Dictionary<string, object> rec = null;
                    try { rec = LiveJson.Parse(line) as Dictionary<string, object>; } catch (Exception) { }
                    if (rec == null || rec.Str("id").Length == 0) { bad++; continue; }
                    Dictionary<string, object> h = ArchiveHeader(rec, root);
                    if (!h.ContainsKey("xyz") && File.Exists(h.Str("strip_url")))
                    {
                        LiveEncoder.Placement? p = PlaceStrip(File.ReadAllBytes(h.Str("strip_url")), out float[] pcs, out string why);
                        if (p != null)
                        {
                            h["xyz"] = new List<object> { (double)p.Value.at.x, (double)p.Value.at.y, (double)p.Value.at.z };
                            h["cluster"] = (double)p.Value.cluster;
                            h["novelty"] = (double)p.Value.novelty;
                            h["placed_here"] = true;
                            placedHere++;
                        }
                    }
                    LiveTrigger t = store.Take(h, TrainedOn(), novelFrom);
                    if (t.cluster >= 0) t.cls = t.clusterName = NameOf(t.cluster);
                    if (!classes.Contains(t.cls)) classes.Add(t.cls);
                    if (!ifos.Contains(t.ifo)) ifos.Add(t.ifo);
                    AddToMap(t, false);
                    read++;
                }
            ifos.Sort();
            announced++;
            if (Detectors.Count > 0 && !Contains(Detectors, detector)) detector = Detectors[0];
            string readme = Path.Combine(root, "README.json");
            if (File.Exists(readme))
            {
                Dictionary<string, object> r = null;
                try { r = LiveJson.Parse(File.ReadAllText(readme)) as Dictionary<string, object>; } catch (Exception) { }
                object p = null;
                if (r != null && r.TryGetValue("proprietary", out p)) archiveProprietary = p is bool b ? b : p is double d && d != 0;
            }
            ArchiveNote = read + " triggers from " + files.Count + (files.Count == 1 ? " file" : " files") + " (" + string.Join(" ", ifos) + ")" + (placedHere > 0 ? ", " + placedHere + " placed here by the encoder" : "") + (bad > 0 ? ", " + bad + " lines unreadable" : "");
            Follow();
        }

        // an archive line (the producer's record: arrays as JSON lists) as the store reads a trigger; its pictures
        // where the producer writes them, `<IFO>/png/<id>_strip.png` and `<id>_view_<v>.png`
        Dictionary<string, object> ArchiveHeader(Dictionary<string, object> rec, string root)
        {
            Dictionary<string, object> h = new Dictionary<string, object>(rec);
            h["t"] = new List<object> { rec.Num("t0"), rec.Num("t1") };
            h["f"] = new List<object> { rec.Num("f_lo"), rec.Num("f_hi") };
            h["p"] = rec.Num("conf", rec.Num("p"));
            string name = rec.Str("name");
            int cluster = (int)rec.Num("cluster", -1);
            h["class"] = name.Length > 0 ? name : cluster >= 0 ? "cluster " + cluster : "no cluster";
            h["cluster_name"] = h["class"];
            string png = Path.Combine(root, rec.Str("ifo"), "png");
            h["strip_url"] = Path.Combine(png, rec.Str("id") + "_strip.png");
            h["views_url"] = Path.Combine(png, rec.Str("id") + "_view_{view}.png");
            return h;
        }

        // -- placing here, with the reference collection's encoder ----------------------------------------------

        LiveEncoder encoder;
        string encoderFor;

        /// <summary>The reference collection's folder on this machine.</summary>
        public string ReferenceFolder
        {
            get
            {
                PicmapViewer v = Viewer;
                string root = v != null && !string.IsNullOrEmpty(v.dataRoot) ? v.dataRoot : Path.Combine(Application.streamingAssetsPath, "Picmap");
                return Path.Combine(root, ReferenceCollection.Length > 0 ? ReferenceCollection : archiveCollection);
            }
        }

        /// <summary>The encoder of the reference collection, loaded once (null when it has none, or it is not made
        /// for Unity yet: EncoderProblem says which).</summary>
        public LiveEncoder Encoder
        {
            get
            {
                string folder = ReferenceFolder;
                if (encoder != null && encoderFor == folder) return encoder;
                if (encoder != null) encoder.Dispose();
                encoderFor = folder;
                encoder = new LiveEncoder(folder);
                return encoder;
            }
        }

        /// <summary>Forgets the loaded encoder (after it was made again).</summary>
        public void ReloadEncoder() { if (encoder != null) encoder.Dispose(); encoder = null; }

        // each reference glitch's cluster id, from the collection (the producer's numbering of this fit)
        int[] ReferenceClusters()
        {
            PicmapViewer v = Viewer;
            if (v == null || v.Dataset == null) return null;
            int[] codes = v.CategoryCodes(clusterField, out string[] cats);
            if (codes == null) return null;
            int[] ids = new int[codes.Length];
            for (int i = 0; i < codes.Length; i++) ids[i] = codes[i] >= 0 && codes[i] < cats.Length && int.TryParse(cats[codes[i]], out int id) ? id : -1;
            return ids;
        }

        /// <summary>A strip placed here: its components, its 10 nearest reference glitches, its place on the reference
        /// map as shown now (after a refit too), its cluster and novelty. Null with `problem` when it cannot be.</summary>
        public LiveEncoder.Placement? PlaceStrip(byte[] png, out float[] pcs, out string problem)
        {
            pcs = null;
            problem = "";
            LiveEncoder e = Encoder;
            if (!e.Ready) { problem = e.Problem; return null; }
            PicmapViewer v = Viewer;
            Vector3[] positions = v != null ? v.MapPositions(ReferenceMap.Length > 0 ? ReferenceMap : archiveMap) : null;
            if (positions == null) { problem = "show the reference map first (" + ReferenceCollection + " · " + (ReferenceMap.Length > 0 ? ReferenceMap : archiveMap) + ")"; return null; }
            Texture2D strip = LiveEncoder.ReadStrip(png);
            if (strip == null) { problem = "not a picture"; return null; }
            try
            {
                pcs = e.Encode(strip);
                if (pcs == null) { problem = e.Problem; return null; }
                return e.Place(pcs, positions, ReferenceClusters());
            }
            finally { UnityEngine.Object.DestroyImmediate(strip); }
        }

        /// <summary>Strip pictures of one's own placed on the map as live points (named after their files), each with
        /// what its neighbours say. Returns how many were placed, and why the others were not.</summary>
        public int PlaceStripFiles(IEnumerable<string> files, out string problem)
        {
            problem = "";
            int placed = 0;
            foreach (string f in files)
            {
                byte[] png;
                try { png = File.ReadAllBytes(f); } catch (Exception ex) { problem = ex.Message; continue; }
                LiveEncoder.Placement? p = PlaceStrip(png, out float[] pcs, out string why);
                if (p == null) { problem = why; continue; }
                string id = "strip:" + Path.GetFileNameWithoutExtension(f);
                string name = p.Value.cluster >= 0 ? NameOf(p.Value.cluster) : "no cluster";
                if (Viewer != null)
                    Viewer.AddLive(id, ReferenceMap.Length > 0 ? ReferenceMap : archiveMap, p.Value.at,
                        new Dictionary<string, string> { { classField, name }, { "detector", "strip" } },
                        new Dictionary<string, float> { { "novelty", p.Value.novelty } }, p.Value.novelty >= novelFrom);
                placed++;
            }
            return placed;
        }

        // the password, read when connecting from a file outside the project; never kept or shown
        string Password()
        {
            if (string.IsNullOrEmpty(passwordFile)) return null;
            string path = passwordFile.StartsWith("~") ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + passwordFile.Substring(1) : passwordFile;
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
            catch (Exception) { return null; }
        }

        void ReadMeta()
        {
            ReadList(Meta("ifos"), ifos);
            // the betas the wavelet tiles are made with (cwt's `betas`): the channels' names when the manifest gives none
            betas.Clear();
            object cwt = null;
            try { cwt = LiveJson.Parse(Meta("cwt", "")); } catch (Exception) { }
            List<object> bs = (cwt as Dictionary<string, object>).List("betas");
            if (bs != null) foreach (object b in bs) if (b is double beta) betas.Add(beta);
            announced++;
            shift.Clear();
            foreach (string g in ifos)
                if (double.TryParse(Meta("shift:" + g, "0"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sh) && sh != 0.0) shift[g] = sh;
            Dictionary<string, object> r = LiveJson.Parse(Meta("reference", "{}")) as Dictionary<string, object>;
            string collectionWas = referenceCollection;
            referenceCollection = r.Str("collection");
            referenceMap = r.Str("map");
            // another collection: its clusters are other ones, their names read again (none of the last one's kept)
            if (collectionWas.Length > 0 && referenceCollection != collectionWas) { clusterNames.Clear(); renaming.Clear(); }
            mapVersion = (int)r.Num("map_version", 1);
            if (mapVersion < appliedVersion && (link.Connections != appliedConnection || Restarts != appliedRestarts))
            {
                // the source's map back at an earlier fit than the one put on the map here (it began again from its
                // first fit): the reference glitches back at their places in the map's file, the later fit let go
                // (only for a source connected again or begun again since: within one run a fit never goes back)
                if (Viewer != null) Viewer.ResetMapPositions(appliedMap);
                pendingPlaces = null;
                lastLive = null;
                appliedVersion = 0;
                PlaceAgain(null);
            }
            // (within one run: a live:meta read just before a refit's `map` and taken after it - the fit put on the map
            // stands, or the detections of the next second would be put among their neighbours, "map@v2", for good)
            else if (mapVersion < appliedVersion) mapVersion = appliedVersion;
            if (Detectors.Count > 0 && !Contains(Detectors, detector)) detector = Detectors[0];
            PicmapViewer v = Viewer;
            if (v != null)
            {
                // reference items' full views come from the producer, on request
                v.fullPictureFetch = RequestView;
                v.fullViewsFromSource = new[] { "0.5", "1", "2", "4" };
            }
        }

        // the map the source places its detections on (its live:meta `reference`) is the one shown: its collection
        // opened, then that map, once each time the source names another: the map is the source's, not the
        // scene's. The viewer's other maps stay a click away; the source naming a new one brings it back.
        string followed = "";
        void FollowReference()
        {
            PicmapViewer v = Viewer;
            if (v == null || string.IsNullOrEmpty(referenceMap)) return;
            string key = referenceCollection + "/" + referenceMap;
            if (key == followed) return;
            PicDataset ds = v.Dataset;
            if (!string.IsNullOrEmpty(referenceCollection) && (ds == null || ds.folder != referenceCollection))
            {
                // only a collection the data folder holds: else the viewer keeps what it shows (a source whose
                // collection is not in this folder is placed by its neighbours on the dataset shown)
                PicIndexEntry[] all = v.Datasets;
                if (all == null) return;                         // the folder not read yet
                bool held = false;
                foreach (PicIndexEntry e in all) if (e.folder == referenceCollection) { held = true; break; }
                if (!held) { followed = key; return; }
                if (v.dataset != referenceCollection) v.OpenDataset(referenceCollection);
                return;                                          // shown once it is open
            }
            if (ds == null) return;
            PicMap m = null;
            foreach (PicMap each in ds.maps) if (each.name == referenceMap) { m = each; break; }
            if (m == null) { followed = key; return; }           // not in this collection: nothing to show
            string mapping = PicmapViewer.MappingOf(m);
            if (!string.IsNullOrEmpty(mapping)) v.mapSet = mapping;
            v.map = referenceMap;
            if (v.MapName != referenceMap) v.ShowMap(referenceMap);
            followed = key;
        }

        static void ReadList(string json, List<string> into)
        {
            into.Clear();
            List<object> l = LiveJson.Parse(string.IsNullOrEmpty(json) ? "[]" : json) as List<object>;
            if (l != null) foreach (object o in l) if (o != null) into.Add(o.ToString());
        }

        double smoothNewest = double.NaN;
        /// <summary>The newest data's time as a clock that runs: the data come a second at a time, and a strip drawn
        /// up to the newest second jumps at each one; this follows it without a jump, at most a second behind.</summary>
        public double SmoothNewest { get { return double.IsNaN(smoothNewest) ? store.Newest : smoothNewest; } }

        const double RestartGap = 120.0;      // a stream's new second this far before its last: the source began again
        readonly Dictionary<string, double> lastSecond = new Dictionary<string, double>();      // each strain stream's newest second seen
        /// <summary>How many times the source was seen to begin again at an earlier time.</summary>
        public int Restarts { get; private set; }

        void Take(LiveEntry e)
        {
            string s = e.stream;
            if (!e.history) seen[s] = Time.realtimeSinceStartup;
            // what came before the data were deleted (ClearData): left out - a range asked back, a new connection's
            // catch-up - unless the live stream itself began again well before (a time deleted then comes again)
            if (clearedTo > double.NegativeInfinity && s != "events")
            {
                double at = TimeOf(e);
                if (!double.IsNaN(at) && at < clearedTo)
                {
                    if (e.history || e.catchUp || !s.StartsWith("strain:") || at >= clearedTo - RestartGap) return;
                    clearedTo = double.NegativeInfinity;
                }
            }
            // The source began again at an earlier time (a replay started over, a test server restarted): what was
            // kept is from a time it will not reach for long, so it is let go and the new data followed.
            // (judged stream by stream: on connecting, each stream's last minutes come in turn, oldest first; a
            // caught-up second by the newest of its stream's catch-up, so that a new connection to the same run, whose
            // catch-up begins minutes before the last second seen, is not taken for a run begun again)
            bool again = false;
            if (!e.history && s.StartsWith("strain:") && e.Num("t0") > 0)
            {
                double t0 = e.Num("t0"), last;
                double judged = e.catchUp && !double.IsNaN(e.catchUpNewest) ? e.catchUpNewest : t0;
                again = lastSecond.TryGetValue(s, out last) && judged < last - RestartGap;
                if (again) lastSecond.Clear();
                lastSecond[s] = t0;
            }
            if (again)
            {
                Restarts++;
                AbandonRefit("the source began again: the refit under way was lost");
                addedSinceFit = 0; askAgainFrom = 0;
                if (Viewer != null) Viewer.ClearLive();
                store.Clear();
                asked.Clear();
                waiting.Clear();
                lastLive = null;                    // (the last run's refit: its places are not this one's)
                Cleared++;
                Follow();
            }
            if (s.StartsWith("strain:") || s.StartsWith("bands:") || s.StartsWith("cwt:"))
            {
                string kind = s.Substring(0, s.IndexOf(':'));
                Dictionary<string, object> h = new Dictionary<string, object>
                {
                    { "type", kind }, { "ifo", s.Substring(kind.Length + 1) }, { "t0", e.Num("t0") }, { "dt", e.Num("dt", 0.001) },
                    { "n", e.Num("n") }, { "t1", e.Num("t1", e.Num("t0") + 1) }, { "rows", e.Num("rows") }, { "cols", e.Num("cols") },
                    { "history", e.history }, { "ms", (double)e.Ms }
                };
                store.Take(new LiveMessage { header = h, payload = e.Bytes(kind == "cwt" ? "rgb" : "minmax") });
            }
            else if (Manifest.Kind(s) == "scalar" || Manifest.Kind(s) == "spectrum")
            {
                // one number over time (a range), or a spectrum, of its group
                Dictionary<string, object> h = new Dictionary<string, object>
                {
                    { "type", Manifest.Kind(s) }, { "ifo", Manifest.Group(s) }, { "t0", e.Num("t0") }, { "dt", e.Num("dt", 1.0) }, { "history", e.history },
                    { "bytes", e.Num("bytes", 4) }
                };
                store.Take(new LiveMessage { header = h, payload = e.Bytes("values") });
            }
            else if (Manifest.Kind(s) == "reference" || Manifest.Kind(s) == "flags")
            {
                // a stream the manifest declares: a reference picture, or flags, of a second of its group
                string kind = Manifest.Kind(s);
                Dictionary<string, object> h = new Dictionary<string, object>
                {
                    { "type", kind }, { "ifo", Manifest.Group(s) }, { "t0", e.Num("t0") }, { "dt", e.Num("dt", 1.0 / 16) }, { "history", e.history },
                    { "bytes", e.Num("bytes", 1) }
                };
                store.Take(new LiveMessage { header = h, payload = e.Bytes(kind == "reference" ? "png" : "bits") });
            }
            else if (s == "triggers")
            {
                Dictionary<string, object> th = TriggerHeader(e);
                if (th.Str("stage") == "retracted")
                {
                    // taken back by its source: gone from the list, the map, the counts and the coincidences
                    string id = th.Str("id");
                    if (store.Remove(id))
                    {
                        if (Viewer != null) Viewer.RemoveLive(id);
                        waiting.RemoveAll(w => w.id == id);
                        if (Selected == id) Selected = null;
                        Retracted++;
                    }
                    return;
                }
                LiveTrigger t = store.Take(th, TrainedOn(), novelFrom);
                FromLastRefit(t);                                                   // (placed in a fit before the last one read: that one's place)
                if (t.cluster >= 0) t.cls = t.clusterName = NameOf(t.cluster);      // its cluster's name now, not when it was placed
                if (!classes.Contains(t.cls)) classes.Add(t.cls);
                if (e.history) { if (Viewer != null && t.hasXyz) Viewer.MoveLive(t.id, MapFor(t), t.xyz); }
                else AddToMap(t, !e.catchUp);
            }
            else if (s == "events")
            {
                string kind = e.Str("kind");
                string ifo = e.Str("ifo");
                if (e.catchUp && kind != "stats") { }          // events from before: only their stats (how the producer goes) are still news
                else if (kind == "stats")
                {
                    // how far behind its data are: the whole delay (`latency`, data to trigger) when the source gives
                    // it, else its own lag; each detector its own (weber: K1 about 29 s, G1 37-42 s)
                    double latency = e.Num("latency", double.NaN);
                    lag[ifo] = !double.IsNaN(latency) ? latency : e.Num("lag", double.NaN);
                    // up to where its triggers are final (preliminary ones may still change before it)
                    double fin = e.Num("final_to", double.NaN);
                    if (!double.IsNaN(fin)) finalTo[ifo] = fin;
                    double sec = e.Num("seconds", double.NaN);
                    if (!double.IsNaN(sec)) work[ifo] = work.TryGetValue(ifo, out double was) && !double.IsNaN(was) ? 0.9 * was + 0.1 * sec : sec;
                    double n = e.Num("triggers", double.NaN);
                    if (!double.IsNaN(n)) made[ifo] = (long)n;
                }
                else if (kind == "refit") { refitStage = e.Str("stage", "fitting"); refitProgress = (float)e.Num("progress", -1); refitHeard = Time.realtimeSinceStartup; }
                else if (kind == "state") observing[ifo] = e.Num("observing", 1) > 0;
                else if (kind == "coinc")
                {
                    // the same glitch in several detectors: `ids` its triggers so far; sent again under the same `id` as
                    // detectors' triggers come or vanish ("preliminary"), then "final" (none: a source that sends each
                    // once, final, its id made from its triggers)
                    List<object> got = LiveJson.Parse(e.Str("ids", "[]")) as List<object>;
                    var ids = new List<string>();
                    if (got != null) foreach (object a in got) if (a is string id && !ids.Contains(id)) ids.Add(id);
                    var sorted = new List<string>(ids); sorted.Sort(StringComparer.Ordinal);
                    string cid = e.Str("id", "");
                    if (cid.Length == 0) cid = string.Join("+", sorted);
                    foreach (var part in store.TakeCoinc(cid, ids, e.Str("stage"), e.Num("gps", double.NaN)))
                        if (Viewer != null) Viewer.UnlinkLive(part.Key, part.Value);
                    if (Viewer != null)
                        foreach (string a in ids) foreach (string b in ids) if (a != b) Viewer.LinkLive(a, b);       // joined on the map
                }
                else if (kind == "map") { mapCame = true; Refitted((int)e.Num("map_version", mapVersion + 1)); }
                else if (kind == "names") namesDue = true;
                else if (kind == "dismissed") { Dismissed((int)e.Num("cluster", -1)); namesDue = true; }
            }
        }

        // a trigger entry as the store reads it: text fields parsed, the binary position unpacked
        Dictionary<string, object> TriggerHeader(LiveEntry e)
        {
            Dictionary<string, object> h = new Dictionary<string, object>();
            foreach (string k in new[] { "id", "ifo", "run", "kind", "strip_url", "views_url", "cam_url", "overlay_url", "truth_name" }) if (e.Has(k)) h[k] = e.Str(k);
            foreach (string k in new[] { "gps", "S", "novelty", "cluster", "others" }) if (e.Has(k)) h[k] = e.Num(k);
            h["t"] = new List<object> { e.Num("t0"), e.Num("t1") };
            h["f"] = new List<object> { e.Num("f_lo"), e.Num("f_hi") };
            h["p"] = e.Num("conf", e.Num("p"));
            h["map_version"] = e.Num("map_version", 1);
            string name = e.Str("name");
            int cluster = (int)e.Num("cluster", -1);
            h["class"] = name.Length > 0 ? name : cluster >= 0 ? "cluster " + cluster : "no cluster";
            h["cluster_name"] = h["class"];
            foreach (string k in new[] { "neighbors", "coinc", "probs", "ssq" })
                if (e.Has(k)) { object v = null; try { v = LiveJson.Parse(e.Str(k)); } catch (Exception) { } if (v != null) h[k] = v; }
            byte[] xyz = e.Bytes("xyz");
            if (xyz != null && xyz.Length >= 12)
                h["xyz"] = new List<object> { (double)BitConverter.ToSingle(xyz, 0), (double)BitConverter.ToSingle(xyz, 4), (double)BitConverter.ToSingle(xyz, 8) };
            else if (e.Has("xyz")) { object v = null; try { v = LiveJson.Parse(e.Str("xyz")); } catch (Exception) { } if (v != null) h["xyz"] = v; }
            // its principal components in the reference's basis (float32 each): its exact place on a PCA map
            byte[] pc = e.Bytes("pcs");
            if (pc != null && pc.Length >= 8 && pc.Length % 4 == 0)
            {
                float[] f = new float[pc.Length / 4];
                bool any = false;
                for (int i = 0; i < f.Length; i++) { f[i] = BitConverter.ToSingle(pc, 4 * i); any |= f[i] != 0f; }
                if (any) h["pcs"] = f;                    // all zeros: none given (a place at the origin would be wrong)
            }
            return h;
        }

        HashSet<string> trained;
        string trainedRead;

        ICollection<string> TrainedOn()
        {
            if (trained == null || trainedRead != trainedOn)
            {
                trainedRead = trainedOn;
                trained = new HashSet<string>();
                foreach (string s in (trainedOn ?? "").Split(',')) if (s.Trim().Length > 0) trained.Add(s.Trim());
            }
            return trained;
        }

        readonly List<LiveTrigger> waiting = new List<LiveTrigger>();     // detections ahead of the cursor, not on the map yet

        /// <summary>How many detections are ahead of the cursor, waiting to be put on the map.</summary>
        public int Waiting { get { return waiting.Count; } }

        // those the cursor has reached go on the map (all of them at once when the screen no longer follows the data)
        bool ReleaseWaiting()
        {
            if (waiting.Count == 0) return false;
            bool any = false;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                LiveTrigger t = waiting[i];
                if (Following && !double.IsNaN(Cursor) && t.gps > Cursor) continue;
                waiting.RemoveAt(i);
                if (store.Trigger(t.id) == t) { AddToMap(t, false); any = true; }
            }
            return any;
        }

        // each unrecognized glitch's nearest known class: the one most of its reference neighbours have (once each,
        // when the reference collection is there; a source that sends `probs` is read from them instead)
        void GuessNearest()
        {
            PicmapViewer v = Viewer;
            if (v == null || v.Dataset == null) return;
            foreach (LiveTrigger t in store.Triggers)
            {
                if (t.nearest != null || !t.Unrecognized || t.neighbors.Count == 0 || t.probs.Count > 0) continue;
                var votes = new Dictionary<string, int>(); string best = ""; int most = 0;
                foreach (string each in t.neighbors)
                {
                    int i = v.ItemIndex(each); if (i < 0) continue;
                    string c = Shown(v.ValueOf(classField, i)); if (c == Unnamed) continue;
                    votes.TryGetValue(c, out int n); votes[c] = ++n;
                    if (n > most) { most = n; best = c; }
                }
                t.nearest = best;
            }
        }

        void AddToMap(LiveTrigger t, bool isNew)
        {
            PicmapViewer v = Viewer;
            if (!t.hasXyz) return;
            // placed, never refitted: after enough new ones the producer is asked once to fit the map again
            // (the ones read back on connecting came before: the producer's own count says how many those are)
            if (isNew && !t.counted) addedSinceFit++;           // (a final sent again, or after its preliminary, counts once)
            t.counted = true;
            if (askRefit && !refitAsked && AddedSinceFit >= RefitAfter && AddedSinceFit >= askAgainFrom) RequestRefit();
            if (v == null) return;
            // While the screen follows the data, the cursor is "now": a detection still ahead of it (the stream
            // brings it a few seconds before it gets there) waits, and is put on the map when the cursor reaches it.
            if (isNew && Following && !double.IsNaN(Cursor) && t.gps > Cursor) { if (!waiting.Contains(t)) waiting.Add(t); return; }
            v.AddLive(t.id, MapFor(t), t.xyz,
                new Dictionary<string, string> { { classField, t.cls }, { "detector", t.ifo }, { "run", t.run } },
                new Dictionary<string, float> { { confidenceField, (float)t.p }, { "novelty", (float)t.novelty }, { "S", (float)t.S } }, t.novel);
            if (t.neighbors.Count > 0) v.LiveNear(t.id, t.neighbors);              // its place on the dataset's other maps
            if (t.pcs != null) v.LivePcs(t.id, t.pcs);                              // its exact place on a PCA map
            foreach (string other in t.coinc) v.LinkLive(t.id, other);             // the same glitch in another detector
        }

        /// <summary>The map a detection's place (its xyz) is on: the reference map when it was placed in the fit
        /// shown; else that fit's, "map@v2" - read back after a reconnect, or come late, the map refitted since:
        /// its place would stand off the map as it is now, and the viewer puts it among its neighbours instead.
        /// (One with no neighbours to go by keeps its own place on the reference map.)</summary>
        public string MapFor(LiveTrigger t) { return MapFor(t, referenceMap, mapVersion); }

        /// <summary>The map a detection's place is on, the fit shown being `version` of `map` (see MapFor).</summary>
        public static string MapFor(LiveTrigger t, string map, int version)
        {
            return t.mapVersion == version || t.neighbors.Count == 0 ? map : map + "@v" + t.mapVersion;
        }

        // -- where the detections land ---------------------------------------------------------------
        // A detection whose class is known (its truth, from labelled data) is scored for where it landed on the map
        // shown: among glitches of its own class, or not - the map's own test. Scored as it comes, a few a frame,
        // and all again when the map's places or its classes change.

        /// <summary>How many of a detection's nearest reference glitches on the map say what it landed among.</summary>
        public const int PlacedAmongOf = 10;
        const int ScoredAFrame = 16;            // (a whole session's, after a refit, over a second or so: no stall)
        int placesVersion;                      // counts the map's places or classes changing
        Vector3[] placesOf;                     // the map's places scored on (SetMapPositions gives a new array)
        string placesMap;
        PicDataset placesIn;
        int[] classCodes;                       // the reference glitches' classes (indices into classNames), read once a change
        string[] classNames;
        readonly List<int> nearBy = new List<int>();
        int countedOf = -1, countedClear = -1;

        /// <summary>How many detections kept were scored for where they landed on the map (a truth, an ordinary
        /// glitch, not novel, on the map: see LiveTrigger.placedRight).</summary>
        public int PlacementsScored { get; private set; }
        /// <summary>One more whenever a detection's placement score changed (one scored, scored again, let go): for
        /// what shows the detections by it (the HUD's map with the list's misplaced tile pressed) to sort them again.</summary>
        public int PlacementsVersion { get; private set; }
        /// <summary>How many of those landed among glitches of their own class.</summary>
        public int PlacementsRight { get; private set; }

        /// <summary>Whether a detection is scored for where it landed: its class known (a truth), an ordinary
        /// glitch or a software injection the source says the class of (a merger injected in the data, among the
        /// Chirps: its truth), not novel (far from every known glitch, it is among none), placed. Another kind (a
        /// wave seen, a hardware injection) is no glitch's class.</summary>
        public static bool Scoreable(LiveTrigger t)
        {
            return !string.IsNullOrEmpty(t.truth) && (string.IsNullOrEmpty(t.kind) || t.kind == "software injection") && !t.novel && t.hasXyz;
        }

        // the map's places or the reference glitches' classes changed: every detection scored again
        void PlacesChanged() { placesVersion++; classCodes = null; }

        void ScorePlacements()
        {
            PicmapViewer v = Viewer;
            if (v == null || v.Dataset == null) return;
            // (another map shown, other principal axes, another collection, a fit's places put on it: new places)
            Vector3[] p = v.LivePlaces;
            if (!ReferenceEquals(p, placesOf) || v.MapName != placesMap || !ReferenceEquals(v.Dataset, placesIn))
            {
                placesOf = p; placesMap = v.MapName; placesIn = v.Dataset;
                PlacesChanged();
            }
            if (classCodes == null)
            {
                classCodes = v.CategoryCodes(classField, out classNames);
                // (read only now - the dataset's values came after its places: those left unscored for want of
                // them are scored after all)
                if (classCodes != null) placesVersion++;
            }
            bool changed = false;
            int budget = ScoredAFrame;
            foreach (LiveTrigger t in store.Triggers)
            {
                if (t.placedFor == placesVersion) continue;
                if (classCodes == null || !Scoreable(t))
                {
                    if (t.placedRight.HasValue || t.placedAmong.Length > 0) { Unscored(t); changed = true; }
                    t.placedFor = placesVersion;
                    continue;
                }
                if (budget <= 0) break;
                // (not on the map yet - ahead of the cursor, the map not read: scored when it is)
                if (!v.LiveNearest(t.id, PlacedAmongOf, nearBy)) continue;
                budget--;
                t.placedAmong = PlacedAmong(nearBy, classCodes, classNames, out t.placedVotes, out t.placedOf);
                t.placedRight = t.placedAmong.Length > 0 ? LiveTrigger.SameClass(t.placedAmong, t.truth) : (bool?)null;
                t.placedFor = placesVersion;
                changed = true;
            }
            if (changed || countedOf != store.Triggers.Count || countedClear != Cleared)
            {
                countedOf = store.Triggers.Count;
                countedClear = Cleared;
                int scored = 0, right = 0;
                foreach (LiveTrigger t in store.Triggers) if (t.placedRight.HasValue) { scored++; if (t.placedRight.Value) right++; }
                if (scored != PlacementsScored || right != PlacementsRight) changed = true;
                PlacementsScored = scored;
                PlacementsRight = right;
            }
            if (!changed) return;
            PlacementsVersion++;
            if (v.liveTint != null) v.RedrawLive();          // (coloured right or wrong: drawn again)
            if (Changed != null) Changed();
        }

        static void Unscored(LiveTrigger t) { t.placedAmong = ""; t.placedVotes = t.placedOf = 0; t.placedRight = null; }

        /// <summary>The class most of `nearest` (dataset items, nearest first) have, by their codes in `codes`
        /// (indices into `classes`; below 0, out of range or a class with no name: not counted); "" when none has
        /// one. `votes`: how many have it, `of`: how many have a class. A tie goes to the class of the nearest
        /// item among those tied.</summary>
        public static string PlacedAmong(IReadOnlyList<int> nearest, int[] codes, string[] classes, out int votes, out int of)
        {
            votes = 0; of = 0;
            if (nearest == null || codes == null || classes == null || nearest.Count == 0) return "";
            int n = nearest.Count, kinds = 0;
            int[] kind = new int[n], count = new int[n];              // the classes met, in the order met (nearest first)
            for (int j = 0; j < n; j++)
            {
                int i = nearest[j];
                if (i < 0 || i >= codes.Length) continue;
                int c = codes[i];
                if (c < 0 || c >= classes.Length || Shown(classes[c]) == Unnamed) continue;
                of++;
                int k = 0;
                while (k < kinds && kind[k] != c) k++;
                if (k == kinds) { kind[k] = c; count[k] = 0; kinds++; }
                count[k]++;
            }
            int best = -1;
            for (int k = 0; k < kinds; k++) if (best < 0 || count[k] > count[best]) best = k;      // (strictly more: the first met wins a tie)
            if (best < 0) return "";
            votes = count[best];
            return classes[kind[best]];
        }

        // -- cluster names ---------------------------------------------------------------------------

        /// <summary>A cluster's name now: the one asked here while waiting, else the producer's, else the
        /// reference collection's; "(unnamed)" when it has none.</summary>
        public string NameOf(int cluster)
        {
            if (renaming.TryGetValue(cluster, out var r)) return Shown(r.Key);
            if (clusterNames.TryGetValue(cluster, out string n)) return Shown(n);
            PicmapViewer v = Viewer;
            if (v != null && v.Dataset != null)
            {
                List<int> items = v.ItemsWith(clusterField, cluster.ToString());
                if (items.Count > 0) return Shown(v.ValueOf(classField, items[0]));
            }
            return Unnamed;
        }

        static string Shown(string name) { return string.IsNullOrEmpty(name) || name == "(none)" ? Unnamed : name; }

        /// <summary>The longest name the producer accepts.</summary>
        public const int MaxName = 40;
        /// <summary>Why the last rename was not sent ("" when it was).</summary>
        public string RenameProblem { get; private set; } = "";

        /// <summary>True while a rename asked here waits for the producer.</summary>
        public bool Renaming(int cluster) { return renaming.ContainsKey(cluster); }

        /// <summary>A cluster named (or renamed; empty: unnamed): shown at once everywhere, sent to the producer,
        /// which confirms it (a `names` event) - or the producer's name comes back after a few seconds.</summary>
        public void Rename(int cluster, string name)
        {
            name = (name ?? "").Trim();
            RenameProblem = "";
            if (source == Source.Archive) { RenameProblem = "an archive has no producer to rename with"; return; }
            if (name.Length > MaxName) { RenameProblem = "a name has at most " + MaxName + " characters"; return; }
            foreach (char ch in name) if (char.IsControl(ch)) { RenameProblem = "a name has no control characters"; return; }
            if (cluster < 0 || Shown(name) == NameOf(cluster)) return;
            renaming[cluster] = new KeyValuePair<string, double>(name, NowSeconds() + 8.0);
            ApplyName(cluster, Shown(name), true);
            link.XAdd("requests", new Dictionary<string, string> { { "kind", "rename" }, { "cluster", cluster.ToString() }, { "name", name } });
        }

        static double NowSeconds() { return DateTime.UtcNow.Ticks / 1e7; }

        /// <summary>The new families: clusters the source found among the live glitches with no name yet (suggested
        /// new classes), each with its detections kept, largest first.</summary>
        public List<(int id, int count, LiveTrigger newest)> NewFamilies()
        {
            var by = new Dictionary<int, (int count, LiveTrigger newest)>();
            foreach (LiveTrigger t in store.Triggers)
                if (t.NewFamily) by[t.cluster] = (by.TryGetValue(t.cluster, out var f) ? f.count + 1 : 1, t);
            var all = new List<(int, int, LiveTrigger)>();
            foreach (var kv in by) all.Add((kv.Key, kv.Value.count, kv.Value.newest));
            all.Sort((a, b) => b.Item2 != a.Item2 ? b.Item2.CompareTo(a.Item2) : a.Item1.CompareTo(b.Item1));
            return all;
        }

        /// <summary>A new family said to be no class: its detections back to no cluster here at once, and the source
        /// told (`requests kind dismiss cluster <id>`), which does the same, does not propose it again, and confirms
        /// with a `dismissed` event.</summary>
        public void Dismiss(int cluster)
        {
            RenameProblem = "";
            if (source == Source.Archive) { RenameProblem = "an archive has no producer to dismiss with"; return; }
            if (cluster < 0) return;
            Dismissed(cluster);
            link.XAdd("requests", new Dictionary<string, string> { { "kind", "dismiss" }, { "cluster", cluster.ToString() } });
        }

        // a family dismissed (here, or by the source's `dismissed` event): its detections in no cluster
        void Dismissed(int cluster)
        {
            if (cluster < 0) return;
            clusterNames.Remove(cluster);
            renaming.Remove(cluster);
            PicmapViewer v = Viewer;
            foreach (LiveTrigger t in store.Triggers)
            {
                if (t.cluster != cluster) continue;
                t.cluster = -1;
                t.cls = t.clusterName = "no cluster";
                // (only one on the map already: one still ahead of the cursor is put there when it is reached)
                if (v != null && t.hasXyz && v.HasLive(t.id)) v.AddLive(t.id, MapFor(t), t.xyz, new Dictionary<string, string> { { classField, t.cls } }, null, t.novel);
            }
            if (Changed != null) Changed();
        }

        // the producer's naming read again (on connecting, after a `names` event): every cluster it names shown so
        float namesAsked = -10f;

        void ReadNames()
        {
            namesAsked = Time.realtimeSinceStartup;
            int asked = forgotten;
            link.HGetAll("cluster_names", h =>
            {
                if (asked != forgotten) return;             // the last source's names, come after it was let go
                Dictionary<int, string> got = new Dictionary<int, string>();
                foreach (var kv in h) if (int.TryParse(kv.Key, out int id)) got[id] = kv.Value != null ? System.Text.Encoding.UTF8.GetString(kv.Value) : "";
                onMain.Enqueue(() =>
                {
                    bool any = false;
                    foreach (var kv in got)
                    {
                        // a rename asked here is confirmed when the producer's name is the one asked
                        if (renaming.TryGetValue(kv.Key, out var r)) { if (Shown(r.Key) != Shown(kv.Value)) continue; renaming.Remove(kv.Key); }
                        bool changed = !clusterNames.TryGetValue(kv.Key, out string was) || Shown(was) != Shown(kv.Value);
                        clusterNames[kv.Key] = kv.Value;
                        if (changed) { ApplyName(kv.Key, Shown(kv.Value), false); any = true; }
                    }
                    if (any && Viewer != null) Viewer.RefreshValues();
                });
            });
        }

        // renames the producer did not confirm in time: its name back
        void GiveUpRenames()
        {
            double now = NowSeconds();
            List<int> late = null;
            foreach (var kv in renaming) if (kv.Value.Value < now) (late ??= new List<int>()).Add(kv.Key);
            if (late == null) return;
            foreach (int id in late) { renaming.Remove(id); ApplyName(id, NameOf(id), true); }
        }

        // a cluster's name on its reference glitches (their colouring value) and on its live triggers
        void ApplyName(int cluster, string name, bool refresh)
        {
            PicmapViewer v = Viewer;
            if (v != null && v.Dataset != null)
            {
                List<int> items = v.ItemsWith(clusterField, cluster.ToString());
                if (items.Count > 0) v.SetCategoryOf(classField, items, name, refresh);
            }
            foreach (LiveTrigger t in store.Triggers)
            {
                if (t.cluster != cluster) continue;
                t.cls = name;
                t.clusterName = name;
                if (!classes.Contains(name)) classes.Add(name);
                if (v != null && t.hasXyz && v.HasLive(t.id)) v.AddLive(t.id, MapFor(t), t.xyz, new Dictionary<string, string> { { classField, name } }, null, t.novel);
            }
            PlacesChanged();                                      // (the reference glitches' classes: what the detections landed among)
            if (Changed != null) Changed();
        }

        /// <summary>Every cluster of the reference collection and the live triggers: its name now, how many
        /// reference glitches and live triggers it holds.</summary>
        public List<(int id, string name, int reference, int live)> Clusters()
        {
            Dictionary<int, int> refCount = new Dictionary<int, int>(), liveCount = new Dictionary<int, int>();
            PicmapViewer v = Viewer;
            if (v != null && v.Dataset != null)
            {
                int[] n = v.CountsOf(clusterField, out string[] cats);
                for (int k = 0; k < cats.Length; k++) if (int.TryParse(cats[k], out int id) && n[k] > 0) refCount[id] = n[k];
            }
            foreach (LiveTrigger t in store.Triggers) if (t.cluster >= 0) liveCount[t.cluster] = liveCount.TryGetValue(t.cluster, out int k) ? k + 1 : 1;
            foreach (int id in clusterNames.Keys) if (!refCount.ContainsKey(id)) refCount[id] = 0;
            foreach (int id in liveCount.Keys) if (!refCount.ContainsKey(id)) refCount[id] = 0;
            List<(int, string, int, int)> all = new List<(int, string, int, int)>();
            foreach (var kv in refCount) all.Add((kv.Key, NameOf(kv.Key), kv.Value, liveCount.TryGetValue(kv.Key, out int l) ? l : 0));
            all.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return all;
        }

        // -- refitting ---------------------------------------------------------------------------

        // each reference glitch in its cluster of the new fit, and every cluster's name on it
        void Regroup(int[] ids)
        {
            PicmapViewer v = Viewer;
            if (v == null || v.Dataset == null || ids.Length != v.Dataset.n) return;
            Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
            for (int i = 0; i < ids.Length; i++)
            {
                if (!groups.TryGetValue(ids[i], out List<int> g)) groups[ids[i]] = g = new List<int>();
                g.Add(i);
            }
            foreach (var kv in groups)
            {
                v.SetCategoryOf(clusterField, kv.Value, kv.Key < 0 ? "(none)" : kv.Key.ToString(), false);
                v.SetCategoryOf(classField, kv.Value, kv.Key < 0 ? Unnamed : NameOf(kv.Key), false);
            }
            v.RefreshValues();
            PlacesChanged();
            refitWhat += ", " + groups.Count + " clusters";
            ReadNames();
        }

        /// <summary>Asks the producer to fit the reference map again, taking in the glitches placed since.</summary>
        public void RequestRefit()
        {
            refitAsked = true;
            refitHeard = Time.realtimeSinceStartup;
            link.XAdd("requests", new Dictionary<string, string> { { "kind", "refit" }, { "map_version", mapVersion.ToString() }, { "added", AddedSinceFit.ToString() } });
            if (Changed != null) Changed();
        }

        float refitHeard = -1f;          // when the refit asked for was last heard of (asked, or a stage reported)
        int askAgainFrom;                // a refit given up is asked again only once this many have come
        const float RefitSilence = 45f;  // a refit not heard of for this long is given up

        /// <summary>A refit under way given up: the source stopped (restarted, went away) or never answered. It is
        /// asked again once as many new glitches again have come.</summary>
        public void AbandonRefit(string why)
        {
            if (!refitAsked && refitStage.Length == 0) return;
            refitAsked = false;
            refitStage = "";
            refitProgress = -1f;
            askAgainFrom = AddedSinceFit + RefitAfter;
            refitWhat = why;
            refitLive = "";
            if (Changed != null) Changed();
        }

        // the map was fitted again: the reference glitches' new places (map:<v>:reference, float32 x, y, z each),
        // the live ones' (map:<v>:live, id -> float32 x, y, z); without them, the triggers' entries read again
        void Refitted(int version)
        {
            mapVersion = version;
            addedSinceFit = 0;
            askAgainFrom = 0;
            refitAsked = false;
            refitStage = "";
            refitProgress = -1f;
            metaAtRefit = meta;
            link.RefreshMeta();
            renaming.Clear();                                     // the cluster numbers are new: a rename waiting was for an old one
            ApplyVersion(version);
        }

        // a fit's places and clusters, read from map:<v>:reference, :clusters, :live (names come with cluster_names)
        Vector3[] pendingPlaces;          // a fit's reference places that could not be put on the map yet
        string pendingMap;
        /// <summary>Whether a fit's reference places wait for the map to be shown (for tests).</summary>
        public bool PlacesWaiting { get { return pendingPlaces != null; } }

        // the places waiting put on the map once it is there
        void PlacePending()
        {
            if (pendingPlaces == null || Viewer == null) return;
            if (!Viewer.SetMapPositions(pendingMap, pendingPlaces)) return;
            refitWhat = pendingPlaces.Length + " reference glitches moved";
            pendingPlaces = null;
            if (Changed != null) Changed();
        }

        // the fit last put on the map here (its version, the map, under which connection and run): a source back
        // at an earlier one began again
        int appliedVersion, appliedConnection, appliedRestarts;
        string appliedMap = "";
        // the live detections' places in the last fit read (map:<v>:live): one that comes later, placed in a fit
        // before it (still on its way, read back), is put at its place in this one, not among its neighbours
        Dictionary<string, KeyValuePair<Vector3, int>> lastLive;
        int lastLiveVersion;
        const int NoClusterGiven = int.MinValue;

        void ApplyVersion(int version)
        {
            pendingPlaces = null;
            string map = referenceMap;
            appliedVersion = version;
            appliedMap = map;
            appliedConnection = link.Connections;
            appliedRestarts = Restarts;
            refitWhat = "reading the new places";
            refitLive = "";
            int round = forgotten;
            link.Get("map:" + version + ":reference", b =>
            {
                if (b == null || b.Length % 12 != 0) return;
                Vector3[] p = new Vector3[b.Length / 12];
                for (int i = 0; i < p.Length; i++) p[i] = new Vector3(BitConverter.ToSingle(b, 12 * i), BitConverter.ToSingle(b, 12 * i + 4), BitConverter.ToSingle(b, 12 * i + 8));
                onMain.Enqueue(() =>
                {
                    bool ok = Viewer != null && Viewer.SetMapPositions(map, p);
                    // (the map not shown yet - the fit read on connecting, before the collection was open: kept, and
                    // put on the map as soon as it is there; the detections come in this fit's places meanwhile)
                    if (!ok) { pendingPlaces = p; pendingMap = map; }
                    refitWhat = ok ? p.Length + " reference glitches moved" : "the new places do not fit " + (Viewer != null && Viewer.Dataset != null ? Viewer.Dataset.folder + " (" + Viewer.Dataset.n + ")" : "the viewer") + ": " + p.Length + " for " + map;
                });
            });
            link.Get("map:" + version + ":clusters", b =>
            {
                if (b == null || b.Length % 4 != 0) { ReadNames(); return; }
                int[] ids = new int[b.Length / 4];
                Buffer.BlockCopy(b, 0, ids, 0, b.Length);
                onMain.Enqueue(() => Regroup(ids));
            });
            link.HGetAll("map:" + version + ":live", h =>
            {
                if (h.Count == 0)
                {
                    // (each read again puts itself where its entry says; those kept here meanwhile go among their neighbours)
                    onMain.Enqueue(() => { if (round != forgotten) return; refitLive = "live re-read from the triggers"; PlaceAgain(null); });
                    link.XRevRange("triggers", link.CatchUpTriggers, got => { foreach (LiveEntry x in got) { x.history = true; readBack.Enqueue(x); } });
                    return;
                }
                var places = new Dictionary<string, KeyValuePair<Vector3, int>>();
                foreach (var kv in h)
                {
                    if (kv.Value == null || kv.Value.Length < 12) continue;
                    Vector3 at = new Vector3(BitConverter.ToSingle(kv.Value, 0), BitConverter.ToSingle(kv.Value, 4), BitConverter.ToSingle(kv.Value, 8));
                    places[kv.Key] = new KeyValuePair<Vector3, int>(at, kv.Value.Length >= 16 ? BitConverter.ToInt32(kv.Value, 12) : NoClusterGiven);
                }
                onMain.Enqueue(() =>
                {
                    if (round != forgotten || (lastLive != null && version < lastLiveVersion)) return;     // (the last source's, or an older fit's come late)
                    lastLive = places;
                    lastLiveVersion = version;
                    refitLive = places.Count + " live moved";
                    var renamed = new HashSet<string>();
                    foreach (LiveTrigger t in store.Triggers) if (FromLastRefit(t, true)) renamed.Add(t.id);
                    PlaceAgain(renamed);
                });
            });
            if (Changed != null) Changed();
        }

        // a detection placed in a fit before the last one read: at its place in that one, in its cluster there
        // (`same`: one placed in that fit too, given its place again); true when its class changed
        bool FromLastRefit(LiveTrigger t, bool same = false)
        {
            if (lastLive == null || t.mapVersion > lastLiveVersion || (!same && t.mapVersion == lastLiveVersion)) return false;
            if (!lastLive.TryGetValue(t.id, out KeyValuePair<Vector3, int> at)) return false;
            t.xyz = at.Key;
            t.hasXyz = true;
            t.mapVersion = lastLiveVersion;
            t.placedFor = -1;
            return at.Value != NoClusterGiven && Regrouped(t, at.Value);
        }

        // a detection in its cluster of a new fit, named as that cluster is - but a wave (or another kind of event
        // than the glitches), which is no glitch's family: its class stays; true when its class changed
        bool Regrouped(LiveTrigger t, int cluster)
        {
            if (!string.IsNullOrEmpty(t.kind)) return false;
            string was = t.cls;
            t.cluster = cluster;
            t.cls = t.clusterName = cluster >= 0 ? NameOf(cluster) : "no cluster";
            if (!classes.Contains(t.cls)) classes.Add(t.cls);
            return t.cls != was;
        }

        // every detection on the map put where the fit shown has it: its own place when it was placed in this fit,
        // else among its neighbours (MapFor); those `renamed` with their new class too
        void PlaceAgain(ICollection<string> renamed)
        {
            PicmapViewer v = Viewer;
            if (v != null)
                foreach (LiveTrigger t in store.Triggers)
                {
                    if (!t.hasXyz || !v.HasLive(t.id)) continue;
                    if (renamed != null && renamed.Contains(t.id)) v.AddLive(t.id, MapFor(t), t.xyz, new Dictionary<string, string> { { classField, t.cls } }, null, t.novel);
                    else v.MoveLive(t.id, MapFor(t), t.xyz);
                }
            PlacesChanged();
            if (Changed != null) Changed();
        }

        // -- the player ---------------------------------------------------------------------------

        /// <summary>How far behind the newest data the play-head runs while following: the data come a second at a
        /// time, and a play-head that never waits for them shifts the plots without a jump.</summary>
        public const double Lead = 1.2;
        double playhead = double.NaN;

        /// <summary>How far behind the newest data the cursor runs while live: `Lead`, and the part of the window
        /// shown ahead of it.</summary>
        public double Behind { get { return Lead + (1.0 - CursorAt) * window; } }

        // the play-head one step on: with the clock, eased toward `Lead` behind the newest data; true when it moved
        bool Glide(float dt)
        {
            double newest = store.Newest;
            if (double.IsNaN(newest)) return false;
            double target = newest - Behind, was = playhead;
            if (double.IsNaN(playhead) || Math.Abs(target - playhead) > 5.0) playhead = target;      // starting, or far off: there at once
            else
            {
                playhead += dt;
                playhead += (target - playhead) * Math.Min(1.0, dt * 0.8);                           // eased back in step
            }
            if (playhead > newest) playhead = newest;
            Cursor = playhead;
            return playhead != was;
        }

        double glideTo = double.NaN;          // the cursor on its way to a time pressed: eased there, no jump
        double shuttle;                       // a press held on the traces: seconds of data a second, back or forth
        float shuttleFrom = -1f;              // when that press began; the cursor runs once it is held ShuttleDelay
        const float ShuttleDelay = 0.3f;
        float placed = 1f;                    // where the cursor stands in the traces' span: 1 the right edge (live), 0.5 the middle

        // the cursor's place in the span eased toward its aim: the right edge live, the middle otherwise
        bool Ease(float dt)
        {
            float aim = Following ? CursorAt : 0.5f;
            if (Mathf.Abs(placed - aim) < 1e-3f) { placed = aim; return false; }
            placed += (aim - placed) * (1f - Mathf.Exp(-dt * 5f));          // the same slide at any frame rate
            return true;
        }

        // the cursor one step on when not following: run by a press held, gliding to a time pressed, or playing
        bool Step(float dt)
        {
            if (double.IsNaN(Cursor) || double.IsNaN(store.Newest)) return false;
            if (shuttleFrom >= 0f && Time.realtimeSinceStartup - shuttleFrom >= ShuttleDelay)
            {
                glideTo = double.NaN;
                // (back no further than the oldest second kept - or than where it stands, on a detection older still)
                Cursor = Math.Max(Math.Min(store.Oldest, Cursor), Math.Min(store.Newest, Cursor + shuttle * dt));
                AskIfMissing(Cursor - window, Cursor);
                return true;
            }
            if (!double.IsNaN(glideTo))
            {
                Cursor += (glideTo - Cursor) * (1.0 - Math.Exp(-dt * 8.0));     // ~0.4 s to get there, at any frame rate
                if (Math.Abs(glideTo - Cursor) < 1e-3) { Cursor = glideTo; glideTo = double.NaN; }
                return true;
            }
            if (!Playing) return false;
            Cursor += dt * Speed;
            if (Cursor >= store.Newest - Behind) Follow();
            return true;
        }

        /// <summary>The span of time the plots show, `window` seconds: live, the cursor `cursorMargin` seconds from the right edge,
        /// what is coming ahead of it; browsing, the cursor in the middle. Between the two the cursor's place slides.</summary>
        public void Span(out double start, out double end)
        {
            double c = double.IsNaN(Cursor) ? store.Newest : Cursor;
            end = double.IsNaN(store.Newest) ? c : Math.Min(store.Newest, c + (1f - placed) * window);
            start = end - window;
        }

        /// <summary>Paused, the cursor gliding to t: the plots slide there, with no jump.</summary>
        public void GlideTo(double t)
        {
            if (double.IsNaN(store.Newest)) return;
            aimAbout = double.NaN;
            Following = false;
            Playing = false;
            playhead = double.NaN;
            shuttleFrom = -1f;
            glideTo = Math.Max(store.Reach, Math.Min(store.Newest, t));          // (a detection kept, however old, is gone to)
            if (double.IsNaN(Cursor)) Cursor = glideTo;
            AskIfMissing(glideTo - window, glideTo + window);
            if (Changed != null) Changed();
        }

        /// <summary>A press held: paused at once, then, once it is held a moment, the cursor runs at
        /// `secondsPerSecond` (below 0: back in time) until Release.</summary>
        public void Hold(double secondsPerSecond)
        {
            if (double.IsNaN(store.Newest)) return;
            aimAbout = double.NaN;
            Following = false;
            Playing = false;
            playhead = double.NaN;
            glideTo = double.NaN;
            if (double.IsNaN(Cursor)) Cursor = store.Newest;
            shuttle = secondsPerSecond;
            shuttleFrom = Time.realtimeSinceStartup;
            if (Changed != null) Changed();
        }

        /// <summary>The press let go: true when the cursor ran (a hold, not a click).</summary>
        public bool Release()
        {
            bool ran = shuttleFrom >= 0f && Time.realtimeSinceStartup - shuttleFrom >= ShuttleDelay;
            shuttleFrom = -1f;
            return ran;
        }

        /// <summary>Paused, and the span of time shown made `factor` times as long (below 1: closer), the time
        /// `about` staying where it is on the screen (`at`: its place in the span, 0 the left edge, 1 the right).</summary>
        public void ZoomSpan(double about, float at, float factor)
        {
            if (double.IsNaN(store.Newest)) return;
            Following = false;
            Playing = false;
            playhead = double.NaN;
            glideTo = double.NaN;
            shuttleFrom = -1f;
            // the span is drawn in (or out) over a moment, not at once: what is shown stretches or tightens about
            // the time under the pointer
            windowAim = CapSpan((windowAim > 0f ? windowAim : window) * factor);
            aimAbout = about; aimAt = at;
            if (Changed != null) Changed();
        }

        /// <summary>The span of time shown brought to `seconds` over a moment (what is shown stretches or tightens;
        /// the cursor stays where it is).</summary>
        public void WindowTo(float seconds)
        {
            windowAim = CapSpan(seconds);
            aimAbout = double.NaN;
        }

        /// <summary>True while the span of time shown is on its way to another length.</summary>
        public bool WindowMoving { get { return windowAim > 0f; } }

        float windowAim = -1f;                // the span's length it is on its way to (below 0: none)
        double aimAbout = double.NaN;         // the time kept in place meanwhile (none: the cursor stays)
        float aimAt;

        // the span one step on its way: true when it moved
        bool Stretch(float dt)
        {
            if (windowAim <= 0f) return false;
            window += (windowAim - window) * (1f - Mathf.Exp(-dt * 12f));          // about a quarter second, at any frame rate
            bool there = Mathf.Abs(windowAim - window) < 0.002f * windowAim;
            if (there) window = windowAim;
            if (!double.IsNaN(aimAbout) && !Following && !double.IsNaN(store.Newest))
            {
                // Span puts the end at the cursor + (1 - placed) of the window: the cursor that keeps `aimAbout` at `aimAt`
                double end = Math.Min(store.Newest, aimAbout + (1.0 - aimAt) * window);
                Cursor = Math.Max(store.Reach, end - (1.0 - placed) * window);
                if (there) AskIfMissing(end - window, end);
            }
            if (there) { windowAim = -1f; aimAbout = double.NaN; }
            return true;
        }

        /// <summary>The cursor put at t: browsing from there (past the newest data: following again).</summary>
        public void MoveTo(double t)
        {
            if (double.IsNaN(store.Newest)) return;
            if (t >= store.Newest) { Follow(); return; }
            glideTo = double.NaN;
            Following = false;
            Cursor = Math.Max(t, store.Reach);
            AskIfMissing(Cursor - window, Cursor);
            if (Changed != null) Changed();
        }

        /// <summary>Back to the newest data, following it.</summary>
        public void Follow()
        {
            Following = true;
            Playing = false;
            playhead = Cursor;                    // glides on from where it is (there at once when far off)
            glideTo = double.NaN;
            shuttleFrom = -1f;
            if (Changed != null) Changed();
        }

        /// <summary>True when the cursor stands still: neither following the newest data nor playing.</summary>
        public bool Paused { get { return !Following && !Playing; } }

        /// <summary>Space: paused when running (live or playing), the cursor where it is; running again when paused -
        /// live when the cursor is at the newest data, else playing on from it.</summary>
        public void TogglePause()
        {
            if (!Paused)
            {
                double c = Cursor;
                Following = false;
                Playing = false;
                Cursor = c;
            }
            else if (!double.IsNaN(store.Newest) && !(Cursor < store.Newest - Behind - 0.05)) Follow();
            else Play(true);
            if (Changed != null) Changed();
        }

        public void Play(bool on)
        {
            Playing = on;
            glideTo = double.NaN;
            if (on && Following) { Following = false; Cursor = Math.Max(store.Oldest, store.Newest - window); }
            if (Changed != null) Changed();
        }

        /// <summary>To the next (dir 1) or previous (-1) trigger of the detector shown, selecting it.</summary>
        public void StepTrigger(int dir)
        {
            double from = double.IsNaN(Cursor) ? store.Newest : Cursor;
            LiveTrigger sel = store.Trigger(Selected);
            if (sel != null && sel.ifo == detector) from = sel.gps;
            LiveTrigger t = store.Step(from, dir, detector);
            if (t == null) return;
            Select(t.id);
            HoldAt(t);
        }

        // the cursor glides to the trigger, which then stands in the middle of the traces - however recent it is
        void HoldAt(LiveTrigger t) { GlideTo(t.gps); }

        /// <summary>A trigger selected everywhere: here, and held on the map when it is shown there.</summary>
        public void Select(string id)
        {
            Selected = id;
            if (Viewer != null) Viewer.HoldLive(id);
            if (Changed != null) Changed();
        }

        // a live point clicked on the map: that trigger, its detector shown, the cursor brought to it
        void Picked(PicmapViewer v, string id)
        {
            if (v != Viewer) return;
            LiveTrigger t = store.Trigger(id);
            Selected = t != null ? id : null;
            if (t != null) { detector = DetectorOf(t); HoldAt(t); }
            else if (Changed != null) Changed();
        }

        // a trigger's detector to show: its own, or the first of its list when it was found by several at once ("a,b")
        // (one the Detectors table shows)
        string DetectorOf(LiveTrigger t)
        {
            IReadOnlyList<string> shown = Detectors;
            if (string.IsNullOrEmpty(t.ifo) || Contains(shown, t.ifo)) return string.IsNullOrEmpty(t.ifo) ? detector : t.ifo;
            foreach (string one in t.ifo.Split(',')) if (Contains(shown, one.Trim())) return one.Trim();
            return detector;
        }

        static bool Contains(IReadOnlyList<string> list, string s)
        {
            foreach (string x in list) if (x == s) return true;
            return false;
        }

        // past what is kept here: read back from the streams. Their ids are wall-clock ms, so a GPS time
        // is found from the newest entry's (exact when the producer runs in real time; +-3 s otherwise)

        // every detector's, each with its own record of what was asked: the detector shown can change, and the
        // series show them all. A range asked is not asked again while its answer is on its way (AskAgainAfter: none
        // came, perhaps lost), nor for a while once it came (AnsweredFor) - whole, in part or empty: what the
        // source did not have a moment ago it has not now, and asking again each frame paused there would only
        // load it
        sealed class Ask
        {
            public double from, to, at, answered = double.NaN;      // the seconds asked, when (NowSeconds), when answered
            public int left;                                        // replies still to come (the index's, then each entry's)
        }
        readonly Dictionary<string, List<Ask>> asked = new Dictionary<string, List<Ask>>();
        const double AskAgainAfter = 3.0, AnsweredFor = 60.0;
        const int AsksKept = 32;                                    // a detector's asks remembered (the oldest let go)

        void AskIfMissing(double a, double b)
        {
            var who = new List<string>(ifos);
            if (!who.Contains(detector)) who.Add(detector);
            foreach (string each in who) AskIfMissing(each, a, b);
        }

        // what was read back is kept only round the time looked at (Trim): asks for ranges older than what is kept
        // anyway are let go unless they lie wholly within what Trim keeps round it - gone back to, a range is asked
        // again rather than shown empty (a wide ask, made as the cursor glided there with the window still wide, is
        // let go once the window narrows: Trim has let go of its ends, and a detection a few seconds on would find it
        // answered and be shown empty for a minute)
        void ForgetAsksAway(double near, double around)
        {
            double kept = store.Newest - keptPictureMinutes * 60.0;
            if (double.IsNaN(kept)) return;
            foreach (List<Ask> asks in asked.Values)
                for (int k = asks.Count - 1; k >= 0; k--)
                    if (asks[k].to < kept && !(asks[k].from >= near - around && asks[k].to <= near + around)) asks.RemoveAt(k);
        }

        void AskIfMissing(string ifo, double a, double b)
        {
            if (string.IsNullOrEmpty(ifo)) return;
            if (a < clearedTo) a = clearedTo;                       // (what was deleted is not asked for again)
            if (b <= a) return;
            // there when both ends have their second and its picture
            LiveSecond first = store.At(ifo, a), last = store.At(ifo, b - 0.5);
            bool pictured = Manifest.StreamOf("reference", ifo) == null || (first != null && last != null && first.reference != null && last.reference != null);
            if (first != null && last != null && first.cwt != null && last.cwt != null && pictured) return;
            double now = NowSeconds();
            if (!asked.TryGetValue(ifo, out List<Ask> asks)) asked[ifo] = asks = new List<Ask>();
            foreach (Ask x in asks)
                if (a >= x.from && b <= x.to && (double.IsNaN(x.answered) ? now - x.at < AskAgainAfter : now - x.answered < AnsweredFor)) return;
            double from0 = Math.Floor(a), to0 = Math.Ceiling(b);
            asks.RemoveAll(x => x.from >= from0 && x.to <= to0);                    // (within this one: it says it all)
            if (asks.Count >= AsksKept) asks.RemoveAt(0);
            Ask ask = new Ask { from = from0, to = to0, at = now };
            asks.Add(ask);
            double lo = from0 - 1, hi = to0;
            long newestMs = store.NewestMs(ifo);
            double newest = store.Newest;
            // its series and wavelet tiles, and what else the source declares of it: its reference pictures (a
            // Q-transform), its state (flags), its range (a scalar), its spectrum
            var wanted = new List<string> { "strain:" + ifo, "bands:" + ifo, "cwt:" + ifo };
            foreach (string declared in Manifest.Names)
            {
                string kind = Manifest.Kind(declared);
                if ((kind == "reference" || kind == "flags" || kind == "scalar" || kind == "spectrum") && Manifest.Group(declared) == ifo && !wanted.Contains(declared)) wanted.Add(declared);
            }
            // answered once every reply came (the index's for each stream, then one for each entry it names)
            ask.left = wanted.Count;
            int round = forgotten;
            void Replied()
            {
                if (System.Threading.Interlocked.Decrement(ref ask.left) == 0)
                    onMain.Enqueue(() => { if (round == forgotten && link.Now == LiveRedis.State.Open) ask.answered = NowSeconds(); });
            }
            foreach (string each in wanted)
            {
                string stream = each;
                // the producer's index (score: GPS of the entry's second, member: its stream id) gives each entry
                // exactly; without one, the range is estimated from the newest entry's wall-clock id (+-3 s)
                link.ZRangeByScore("index:" + stream, lo, hi, ids =>
                {
                    if (ids.Count > 0)
                    {
                        System.Threading.Interlocked.Add(ref ask.left, ids.Count);
                        foreach (string id in ids) link.XRange(stream, id, id, 1, got => { foreach (LiveEntry x in got) readBack.Enqueue(x); Replied(); });
                    }
                    else if (newestMs > 0 && !double.IsNaN(newest))
                    {
                        System.Threading.Interlocked.Increment(ref ask.left);
                        long from = newestMs - (long)((newest - from0) * 1000) - 3000, to = newestMs - (long)((newest - to0) * 1000) + 3000;
                        link.XRange(stream, from.ToString(), to.ToString(), 200, got => { foreach (LiveEntry x in got) readBack.Enqueue(x); Replied(); });
                    }
                    Replied();
                });
            }
        }

        /// <summary>The user's label for a trigger (or a reference item), written to the `labels` stream - and only
        /// there - when the producer takes labels (live:meta labels = 1).</summary>
        public void Label(string id, string label)
        {
            LiveTrigger t = store.Trigger(id);
            if (t != null) { t.userLabel = label; store.Relabelled(); }
            if (LabelsAccepted) link.XAdd("labels", new Dictionary<string, string> { { "id", id }, { "label", label } });
            if (Changed != null) Changed();
        }

        // a reference item's full view: asked of the producer (XADD requests), then its answer looked for a while
        bool RequestView(string itemId, string view, Action<byte[]> done)
        {
            if (link.Now != LiveRedis.State.Open) return false;
            link.XAdd("requests", new Dictionary<string, string> { { "kind", "view" }, { "item", itemId }, { "view", view } });
            string key = "item:" + itemId + ":view:" + view;
            int tries = 0;
            void Look()
            {
                link.Get(key, b =>
                {
                    if (b != null) { done(b); return; }
                    if (++tries >= 20) { done(null); return; }
                    System.Threading.Tasks.Task.Delay(500).ContinueWith(_ => Look());
                });
            }
            Look();
            return true;
        }

        /// <summary>A picture's key, as the producer names it (kept for the panels' calls).</summary>
        public string KeyOf(string key) { return key; }

        /// <summary>True when the trigger passes the map's filters (confidence, run, detector, cluster...).</summary>
        public bool Passes(LiveTrigger t)
        {
            return Viewer == null || Viewer.LivePasses(t.id);
        }

        /// <summary>The colour of a cluster name, as the map shows it.</summary>
        /// <summary>A detection's colour: its class's; a train of blips', the Repeating Blips colour; a blip alone, the Blip colour.</summary>
        public Color ColourOf(LiveTrigger t)
        {
            if (!string.IsNullOrEmpty(t.userLabel) || !LiveStore.BlipLike(t)) return ClassColour(t.cls);
            string shown = t.train != null ? LiveTrain.Name : LiveTrain.Single;
            return shown.Length > 0 ? ClassColour(CategoryNamed(shown)) : ClassColour(t.cls);
        }

        // the class field's category shown as `shown` ("_" and spaces alike); `shown` itself when it has none
        string CategoryNamed(string shown)
        {
            PicmapViewer v = Viewer;
            if (v != null && v.Dataset != null && v.Dataset.fields != null)
                foreach (PicField f in v.Dataset.fields)
                    if (f.name == classField && f.categories != null)
                        foreach (string c in f.categories) if (c.Replace('_', ' ') == shown) return c;
            return shown;
        }

                public Color ClassColour(string cls)
        {
            PicmapViewer v = Viewer;
            if (v != null && v.Dataset != null) return v.CategoryColour(classField, cls);
            int k = classes.IndexOf(cls);
            return k >= 0 ? (Color)PicmapViewer.Palette(k) : new Color(0.6f, 0.62f, 0.66f);
        }
    }
}
