using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RootView.Rendering;

namespace RootView.EditorTools
{
    /// <summary>
    /// The systems a detector's parts are grouped into — trackers, calorimeters, magnets, beamline,
    /// and whatever else an experiment has — and which system each part is in.
    ///
    /// Nothing of this is in code. The systems and what puts a part in one are data: the package's
    /// file (<see cref="DefaultPath"/>) uses only what a detector description says of itself — DD4hep's
    /// type flags, its sensitive detectors' types, where its magnetic fields are — and so holds for
    /// any experiment; the user's file (<see cref="UserPath"/>), read first, adds systems and rules of
    /// their own, by name where the description says nothing (a support, a flux return, a magnet
    /// with no field at this setting). A part goes to the first system one of whose conditions it
    /// meets; one that meets none is <see cref="Other"/>. The Inspector of a part can put it in a
    /// system by hand, which writes one line of the user's file.
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    public static class DetectorKinds
    {
        /// <summary>The system of a part no rule places.</summary>
        public const string Other = "Other";

        public static string DefaultPath => Path.GetFullPath("Packages/com.meiyasan.root/Editor/DetectorSystems.json");
        public static string UserPath => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-detector-systems.json");

        static DetectorKinds()
        {
            if (UnityEditor.AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            // The outreach towers ask which calorimeter a point is in (or -1): what the description
            // calls one, whatever the systems are named; and which part at all, to tell "not a
            // calorimeter" from "nowhere the detector knows".
            OutreachLayer.CalorimeterAt = at =>
            {
                DetectorRenderer detector = TheDetector();
                if (detector == null) return -1;
                Classify(detector);
                int part = CollectionPlaces.SubsystemAt(detector, at);
                return part >= 0 && part < calorimeter.Length && calorimeter[part] ? part : -1;
            };
            // Which parts measure: those the description gives a sensitive detector. Without a description, all.
            EventDrawing.PartMeasures = part =>
            {
                DetectorRenderer detector = TheDetector();
                if (detector == null) return true;
                Classify(detector);
                return !anyDescribed || (part >= 0 && part < measuring.Length && measuring[part]);
            };
            OutreachLayer.PartAt = at =>
            {
                DetectorRenderer detector = TheDetector();
                return detector == null ? -1 : CollectionPlaces.SubsystemAt(detector, at);
            };
        }

        private static DetectorRenderer TheDetector()
        {
            DetectorRenderer detector = null;
            foreach (DetectorRenderer one in DetectorRenderer.All) if (one != null) detector = one;
            return detector;
        }

        // ---- the rules ------------------------------------------------------------------------------

        private sealed class Condition
        {
            public string Flag, Sensitive, Type, Name, Part, Field;
            public bool Empty => Flag == null && Sensitive == null && Type == null && Name == null && Part == null && Field == null;
            public bool OnlyPart => Part != null && Flag == null && Sensitive == null && Type == null && Name == null && Field == null;
        }

        private sealed class Rule
        {
            public string System;
            public readonly List<Condition> When = new List<Condition>();
        }

        private static List<Rule> rules;
        private static List<string> groups = new List<string> { Other };
        private static string rulesStamp;

        /// <summary>What is wrong with a systems file, or null.</summary>
        public static string Problem { get; private set; }

        private static string Stamp(string path) => File.Exists(path) ? path + "@" + File.GetLastWriteTimeUtc(path).Ticks : path + "@none";

        private static void LoadRules()
        {
            string stamp = Stamp(UserPath) + "|" + Stamp(DefaultPath);
            if (rules != null && stamp == rulesStamp) return;
            rulesStamp = stamp;
            rules = new List<Rule>();
            Problem = null;
            var shown = new List<string>();
            var named = new List<string>();
            // The user's first: their rules are met before the package's.
            foreach (string path in new[] { UserPath, DefaultPath })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    JObject json = JObject.Parse(File.ReadAllText(path));
                    if (json["show"] is JArray show)
                        foreach (JToken one in show)
                            if (!shown.Contains((string)one)) shown.Add((string)one);
                    if (!(json["systems"] is JArray systems)) continue;
                    foreach (JToken system in systems)
                    {
                        string name = system.Value<string>("name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var rule = new Rule { System = name };
                        if (system["when"] is JArray when)
                            foreach (JToken c in when)
                                rule.When.Add(new Condition
                                {
                                    Flag = c.Value<string>("flag"), Sensitive = c.Value<string>("sensitive"), Type = c.Value<string>("type"),
                                    Name = c.Value<string>("name"), Part = c.Value<string>("part"), Field = c.Value<string>("field"),
                                });
                        rules.Add(rule);
                        if (!named.Contains(name)) named.Add(name);
                    }
                }
                catch (System.Exception failure)
                {
                    Problem = Path.GetFileName(path) + " could not be read: " + failure.Message;
                }
            }
            // In the order asked for ("show"), then any other system named, then Other.
            groups = new List<string>();
            foreach (string name in shown) if (named.Contains(name)) groups.Add(name);
            foreach (string name in named) if (!groups.Contains(name)) groups.Add(name);
            groups.Remove(Other);
            groups.Add(Other);
            classifiedFor = null;
        }

        /// <summary>The systems, in the order they are shown; <see cref="Other"/> last.</summary>
        public static IReadOnlyList<string> Groups
        {
            get
            {
                LoadRules();
                return groups;
            }
        }

        // ---- which system each part is in -------------------------------------------------------------

        private static DetectorRenderer classifiedFor;
        private static MagnetFields classifiedFrom;
        private static Physics.IField classifiedWithMap;
        private static int partsThen;
        private static string[] systemOf = new string[0];
        private static bool[] calorimeter = new bool[0];
        private static bool[] measuring = new bool[0];
        private static bool anyDescribed;
        private static Physics.MultipoleField[] regionOf = new Physics.MultipoleField[0];
        private static bool[] holdsMap = new bool[0];

        /// <summary>The system of each part (as <see cref="DetectorRenderer.Subsystems"/> numbers them).</summary>
        public static string[] Of(DetectorRenderer detector)
        {
            if (detector == null) return new string[0];
            Classify(detector);
            return systemOf;
        }

        private static void Classify(DetectorRenderer detector)
        {
            LoadRules();
            MagnetFields description = string.IsNullOrEmpty(FieldTools.Settings.MagnetsPath) ? null : FieldTools.Magnets;
            Physics.IField baseField = FieldTools.Base;
            if (ReferenceEquals(detector, classifiedFor) && ReferenceEquals(description, classifiedFrom) && ReferenceEquals(baseField, classifiedWithMap) && partsThen == detector.Subsystems.Count) return;
            classifiedFor = detector;
            classifiedFrom = description;
            classifiedWithMap = baseField;
            int n = partsThen = detector.Subsystems.Count;
            systemOf = new string[n];
            calorimeter = new bool[n];
            measuring = new bool[n];
            anyDescribed = false;

            // What the description says of each part.
            var described = new MagnetFields.Detector[n];
            if (description != null)
            {
                var byName = new Dictionary<string, int>();
                for (int i = 0; i < n; i++) byName[detector.Subsystems[i].Name] = i;
                foreach (MagnetFields.Detector d in description.Detectors)
                    if (byName.TryGetValue(d.Placement, out int i)) described[i] = d;
            }
            var measures = new bool[n]; // a tracker or a calorimeter: never the magnet round a field
            for (int i = 0; i < n; i++)
            {
                MagnetFields.Detector d = described[i];
                if (d == null) continue;
                calorimeter[i] = d.Sensitive.Contains("calorimeter") || d.Flags.Contains("calorimeter");
                measuring[i] = d.Sensitive.Count > 0;
                anyDescribed |= measuring[i];
                measures[i] = calorimeter[i] || d.Sensitive.Contains("tracker") || d.Flags.Contains("tracker");
            }
            // Where the fields are: which part stands round each described field's region, and which
            // hold the strongest of the map. Kept, for the rules and for the list of magnets.
            regionOf = AroundRegions(detector, description, measures);
            holdsMap = Strongest(detector, baseField as Physics.GridField, measures);
            var aroundRegion = new bool[n];
            for (int i = 0; i < n; i++) aroundRegion[i] = regionOf[i] != null;
            bool[] strongest = holdsMap;

            for (int i = 0; i < n; i++)
            {
                string name = detector.Subsystems[i].Name;
                MagnetFields.Detector d = described[i];
                string found = null;
                foreach (Rule rule in rules)
                {
                    foreach (Condition c in rule.When)
                    {
                        if (c.Empty) continue;
                        if (c.Part != null && c.Part != name) continue;
                        if (c.Name != null && name.IndexOf(c.Name, System.StringComparison.Ordinal) < 0) continue;
                        if (c.Flag != null && (d == null || !d.Flags.Contains(c.Flag))) continue;
                        if (c.Sensitive != null && (d == null || !d.Sensitive.Contains(c.Sensitive))) continue;
                        if (c.Type != null && (d == null || d.Type == null || d.Type.IndexOf(c.Type, System.StringComparison.Ordinal) < 0)) continue;
                        if (c.Field == "region" && !aroundRegion[i]) continue;
                        if (c.Field == "map" && !strongest[i]) continue;
                        if (c.Field != null && c.Field != "region" && c.Field != "map") continue;
                        found = rule.System;
                        break;
                    }
                    if (found != null) break;
                }
                systemOf[i] = found ?? Other;
            }
        }

        // A field region is a magnet's aperture, where the beam pipe runs: the magnet is what stands
        // round it. Points on rings just outside the region, at three places along it, vote; a part
        // that measures (a tracker, a calorimeter) is not what they are looking for.
        private static Physics.MultipoleField[] AroundRegions(DetectorRenderer detector, MagnetFields description, bool[] measures)
        {
            var around = new Physics.MultipoleField[detector.Subsystems.Count];
            if (description == null) return around;
            foreach (Physics.MultipoleField m in description.Magnets)
            {
                var votes = new Dictionary<int, int>();
                double reach = m.Tube ? m.RMax : System.Math.Max(m.HalfX, m.HalfY);
                foreach (double scale in new[] { 1.25, 1.6 })
                    foreach (double along in new[] { -0.5, 0, 0.5 })
                        for (int k = 0; k < 8; k++)
                        {
                            double a = k * System.Math.PI / 4;
                            var local = new Physics.Vec3(scale * reach * System.Math.Cos(a), scale * reach * System.Math.Sin(a), along * m.HalfZ);
                            int part = CollectionPlaces.SubsystemAt(detector, m.ToDetector(local));
                            if (part < 0) continue;
                            votes.TryGetValue(part, out int count);
                            votes[part] = count + 1;
                        }
                int best = -1, most = 0;
                foreach (KeyValuePair<int, int> v in votes)
                    if (v.Value > most && v.Key < around.Length && !measures[v.Key]) { most = v.Value; best = v.Key; }
                // A part round two regions (two beamlines through one yoke) keeps the stronger.
                if (best >= 0 && (around[best] == null || m.MaxStrength > around[best].MaxStrength)) around[best] = m;
            }
            return around;
        }

        /// <summary>
        /// Fraction of a map's largest strength above which a point counts as "in the coil". Close to
        /// 1: a solenoid's bore is nearly as strong as its coil (MARCO: 1.706 T at the centre, 2.003 at
        /// the coil's end; at 0.85 the whole bore voted, and the trackers and the barrel calorimeter
        /// came out magnets).
        /// </summary>
        public const double CoilFraction = 0.95;

        // A field given as a map has no region to stand round: its magnet is where the map is
        // strongest — the coil. The parts holding the map's strongest points.
        private static bool[] Strongest(DetectorRenderer detector, Physics.GridField map, bool[] measures)
        {
            var strongest = new bool[detector.Subsystems.Count];
            if (map == null || !(map.MaxStrength > 0)) return strongest;
            IReadOnlyList<Physics.GridAxis> axes = map.Axes;
            double threshold = CoilFraction * map.MaxStrength;
            var votes = new Dictionary<int, int>();
            void Vote(Physics.Vec3 at)
            {
                if (map.At(at).Magnitude < threshold) return;
                int part = CollectionPlaces.SubsystemAt(detector, at);
                if (part < 0) return;
                votes.TryGetValue(part, out int count);
                votes[part] = count + 1;
            }
            if (axes.Count == 2)
            {
                // (r, z) about the axis: rings of points.
                for (int i = 0; i < 60; i++)
                    for (int j = 0; j < 120; j++)
                    {
                        double r = axes[0].Min + (axes[0].Max - axes[0].Min) * i / 59.0, z = axes[1].Min + (axes[1].Max - axes[1].Min) * j / 119.0;
                        for (int k = 0; k < 8; k++)
                        {
                            double a = k * System.Math.PI / 4;
                            Vote(map.Origin + new Physics.Vec3(r * System.Math.Cos(a), r * System.Math.Sin(a), z));
                        }
                    }
            }
            else if (axes.Count == 3)
            {
                for (int i = 0; i < 40; i++)
                    for (int j = 0; j < 40; j++)
                        for (int k = 0; k < 40; k++)
                            Vote(map.Origin + new Physics.Vec3(axes[0].Min + (axes[0].Max - axes[0].Min) * i / 39.0, axes[1].Min + (axes[1].Max - axes[1].Min) * j / 39.0, axes[2].Min + (axes[2].Max - axes[2].Min) * k / 39.0));
            }
            int most = 0;
            foreach (KeyValuePair<int, int> v in votes)
                if (v.Key < measures.Length && !measures[v.Key]) most = System.Math.Max(most, v.Value);
            foreach (KeyValuePair<int, int> v in votes)
                if (most > 0 && v.Value * 4 >= most && v.Key < strongest.Length && !measures[v.Key]) strongest[v.Key] = true;
            return strongest;
        }

        // ---- asking -----------------------------------------------------------------------------------

        /// <summary>
        /// The system a (sub-)system belongs to: a name with a slash, "Trackers/Supports", is a
        /// sub-system of what comes before it. Shown, hidden and counted with its system; told apart
        /// in the lists.
        /// </summary>
        public static string Top(string system)
        {
            int slash = system != null ? system.IndexOf('/') : -1;
            return slash > 0 ? system.Substring(0, slash) : system;
        }

        /// <summary>The systems without their sub-systems, in the order they are shown.</summary>
        public static List<string> Tops
        {
            get
            {
                var tops = new List<string>();
                foreach (string system in Groups)
                    if (!tops.Contains(Top(system))) tops.Add(Top(system));
                tops.Remove(Other);
                tops.Add(Other);
                return tops;
            }
        }

        private static bool In(string system, string asked) => system == asked || Top(system) == asked;

        /// <summary>How many parts are in a system, its sub-systems included.</summary>
        public static int Count(DetectorRenderer detector, string system)
        {
            int n = 0;
            foreach (string s in Of(detector)) if (In(s, system)) n++;
            return n;
        }

        /// <summary>The names of the parts of a system, a line each; those of a sub-system say which.</summary>
        public static string Names(DetectorRenderer detector, string system)
        {
            string[] all = Of(detector);
            var names = new List<string>();
            for (int i = 0; i < all.Length && i < detector.Subsystems.Count; i++)
                if (In(all[i], system)) names.Add(detector.Subsystems[i].Name + (all[i] != system ? "   (" + all[i].Substring(system.Length + 1) + ")" : ""));
            return string.Join("\n", names);
        }

        /// <summary>The system a part is in.</summary>
        public static string SystemOf(DetectorRenderer detector, int part)
        {
            string[] all = Of(detector);
            return part >= 0 && part < all.Length ? all[part] : Other;
        }

        /// <summary>
        /// The magnetic field attached to a part, in words: the described field whose region it stands
        /// round, the field map if it holds its strongest part, or null if none is.
        /// </summary>
        public static string FieldOf(DetectorRenderer detector, int part)
        {
            if (detector == null) return null;
            Classify(detector);
            if (part < 0 || part >= regionOf.Length) return null;
            if (regionOf[part] != null) return regionOf[part].MaxStrength > 0 ? $"{regionOf[part].Name}: {regionOf[part].Kind}" : $"{regionOf[part].Name}: off at this setting";
            if (holdsMap[part] && FieldTools.Base is Physics.GridField map) return $"the field map, up to {map.MaxStrength:F2} T";
            return null;
        }

        /// <summary>
        /// The same in a few words for a list ("dipole 1.18 T", "map ≤ 2.00 T", "off"), null if none;
        /// <paramref name="whose"/> says which field it is.
        /// </summary>
        public static string FieldBrief(DetectorRenderer detector, int part, out string whose)
        {
            whose = null;
            if (detector == null) return null;
            Classify(detector);
            if (part < 0 || part >= regionOf.Length) return null;
            if (regionOf[part] != null)
            {
                whose = regionOf[part].Description;
                return regionOf[part].Brief;
            }
            if (holdsMap[part] && FieldTools.Base is Physics.GridField map)
            {
                whose = "The field map: " + map.Description;
                return $"map ≤ {map.MaxStrength:F2} T";
            }
            return null;
        }

        /// <summary>The described fields whose region no part stands round.</summary>
        public static List<Physics.MultipoleField> FieldsWithoutPart(DetectorRenderer detector)
        {
            var loose = new List<Physics.MultipoleField>();
            if (detector == null) return loose;
            Classify(detector);
            MagnetFields description = string.IsNullOrEmpty(FieldTools.Settings.MagnetsPath) ? null : FieldTools.Magnets;
            if (description == null) return loose;
            foreach (Physics.MultipoleField m in description.Magnets)
                if (System.Array.IndexOf(regionOf, m) < 0) loose.Add(m);
            return loose;
        }

        /// <summary>The system a part was put in by hand (the user's file names it exactly), or null.</summary>
        public static string ChosenFor(string partName)
        {
            LoadRules();
            foreach (Rule rule in rules)
                foreach (Condition c in rule.When)
                    if (c.OnlyPart && c.Part == partName) return rule.System;
            return null;
        }

        /// <summary>
        /// Puts a part in a system by hand (null: as the rules say again): one line of the user's file,
        /// read before every rule.
        /// </summary>
        public static void Choose(string partName, string system)
        {
            JObject json;
            try
            {
                json = File.Exists(UserPath) ? JObject.Parse(File.ReadAllText(UserPath)) : new JObject();
            }
            catch
            {
                json = new JObject();
            }
            if (!(json["systems"] is JArray systems)) json["systems"] = systems = new JArray();
            JObject byHand = null;
            foreach (JToken one in systems)
            {
                if (one["when"] is JArray when)
                    for (int k = when.Count - 1; k >= 0; k--)
                        if (when[k] is JObject c && c.Count == 1 && c.Value<string>("part") == partName) when.RemoveAt(k);
                if (system != null && one.Value<string>("name") == system && one.Value<bool?>("byHand") == true) byHand = (JObject)one;
            }
            if (system != null)
            {
                // An entry of its own at the front holds the parts placed by hand, so that they are met before any rule.
                if (byHand == null)
                {
                    byHand = new JObject { ["name"] = system, ["byHand"] = true, ["when"] = new JArray() };
                    systems.Insert(0, byHand);
                }
                ((JArray)byHand["when"]).Add(new JObject { ["part"] = partName });
            }
            Directory.CreateDirectory(Path.GetDirectoryName(UserPath));
            File.WriteAllText(UserPath, json.ToString(Newtonsoft.Json.Formatting.Indented));
            rules = null;
            classifiedFor = null;
        }

        // ---- which systems are drawn ------------------------------------------------------------------

        /// <summary>
        /// The systems not drawn: none to begin with. One state for every surface (the Detector view's
        /// Geometry line, the Detector window, the Physics window).
        /// </summary>
        public static readonly HashSet<string> Hidden = new HashSet<string>();

        public static bool IsShown(string system) => !Hidden.Contains(system) && !Hidden.Contains(Top(system));

        /// <summary>True while every system is drawn.</summary>
        public static bool AllShown
        {
            get
            {
                foreach (string system in Groups) if (!IsShown(system)) return false;
                return true;
            }
        }

        /// <summary>Shows or hides a system.</summary>
        public static void Toggle(DetectorRenderer detector, string system)
        {
            if (!Hidden.Remove(system)) Hidden.Add(system);
            Apply(detector);
        }

        /// <summary>Every system if any is missing; none if all are drawn.</summary>
        public static void ToggleAll(DetectorRenderer detector)
        {
            if (AllShown) foreach (string system in Tops) Hidden.Add(system);
            else Hidden.Clear();
            Apply(detector);
        }

        /// <summary>Every system drawn again (the state only; <see cref="Apply"/> shows the parts).</summary>
        public static void ShowEvery() => Hidden.Clear();

        /// <summary>Shows the parts of the systems drawn, hides the rest.</summary>
        public static void Apply(DetectorRenderer detector)
        {
            if (detector == null) return;
            string[] all = Of(detector);
            for (int i = 0; i < detector.Subsystems.Count && i < all.Length; i++)
                detector.SetSubsystemVisible(i, IsShown(all[i]));
        }
    }
}
