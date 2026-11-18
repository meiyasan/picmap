using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace RootView.EditorTools
{
    /// <summary>
    /// Events from podio files — EDM4hep, key4hep's common model, and models built on it such as
    /// EDM4eic — read by the ROOT bridge (<c>root-bridge podio</c>) with ROOT alone, no podio library,
    /// from a TTree or an RNTuple, and played like any other: the generator's particles, the
    /// simulation's particles and hits, and the reconstruction's hits, clusters and tracks, each under
    /// its own stage, with the file's truth ↔ reconstruction links. Collections are known by their
    /// types, never by an experiment's names. Which events are read can be chosen by an RDataFrame
    /// selection on the file's own columns. The file is never changed.
    /// </summary>
    [InitializeOnLoad]
    public static class PodioTools
    {
        static PodioTools()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
        }

        /// <summary>The file last chosen, and what it holds (null until asked).</summary>
        public static string File { get; private set; } = EditorPrefs.GetString("RootView.Podio.File", string.Empty);
        public static JObject Holds { get; private set; }

        /// <summary>
        /// How the file is read: "podio" (EDM4hep and models on it, by data type), or "flat" (an
        /// ntuple of any experiment, by a map: <see cref="MapFile"/>). One structure comes out of both.
        /// </summary>
        public static string Provider { get; private set; } = "podio";
        /// <summary>The map a flat file is read by (null for podio).</summary>
        public static string MapFile { get; private set; }

        /// <summary>The user's own maps, for formats the package does not bring: one JSON file each.</summary>
        public static string UserMapsDirectory => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-maps");

        // Every map there is: the package's (beside the bridge), then the user's — "--map FILE" each.
        private static List<string> MapArguments()
        {
            var words = new List<string>();
            var dirs = new List<string>();
            string bridge = Toolchain.BridgePath;
            if (bridge != null) dirs.Add(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(bridge)), "share", "rootview", "maps"));
            dirs.Add(UserMapsDirectory);
            foreach (string dir in dirs)
                if (Directory.Exists(dir))
                    foreach (string map in Directory.GetFiles(dir, "*.json")) { words.Add("--map"); words.Add(map); }
            return words;
        }

        // The command that reads the file chosen, by its provider.
        private static List<string> ReadCommand()
        {
            if (Provider == "flat" && !string.IsNullOrEmpty(MapFile)) return new List<string> { "flat", File, "--map", MapFile };
            var words = new List<string> { "podio", File };
            words.AddRange(TypesArguments());
            return words;
        }
        public static string Status { get; private set; } = string.Empty;
        public static bool LastFailed { get; private set; }
        public static bool Reading => task != null;

        /// <summary>Which events are read: an RDataFrame expression on the file's columns, or empty for all.</summary>
        public static string Where
        {
            get => where;
            set
            {
                where = (value ?? string.Empty).Trim();
                EditorPrefs.SetString("RootView.Podio.Where", where);
                Selected = -1;
            }
        }

        /// <summary>How many events the selection keeps, once counted; -1 until then.</summary>
        public static long Selected { get; private set; } = -1;

        private static string where = EditorPrefs.GetString("RootView.Podio.Where", string.Empty);
        private static Task<BridgeResult> task;
        private static bool counting;
        private static string output;
        private static double startedAt;

        /// <summary>A selection written for the file chosen, from its own collections: an example, not a default.</summary>
        public static string ExampleSelection()
        {
            if (!(Holds?["collections"] is JArray list)) return string.Empty;
            string Named(string kind)
            {
                foreach (JToken c in list)
                    if (c.Value<string>("kind") == kind) return c.Value<string>("name");
                return null;
            }
            string tracks = Named("tracks"), particles = Named("particles");
            if (tracks != null) return $"{tracks}.chi2.size() >= 2";
            if (particles != null) return $"Sum({particles}.generatorStatus == 1) > 10";
            return string.Empty;
        }

        /// <summary>Counts the events the selection keeps, off the main thread.</summary>
        public static bool Select()
        {
            if (Reading || string.IsNullOrEmpty(File) || string.IsNullOrWhiteSpace(Where)) return false;
            if (Provider != "podio") { Status = "Counting a selection's events is for podio files; a flat file's selection applies when its events are read."; return false; }
            string bridge = Toolchain.BridgePath;
            if (bridge == null) return false;
            var list = new List<string> { "podio", File, "--where", Where };
            list.AddRange(TypesArguments());
            string[] arguments = list.ToArray();
            startedAt = EditorApplication.timeSinceStartup;
            counting = true;
            LastFailed = false;
            Status = "Counting the events the selection keeps…";
            task = Task.Run(() => BridgeClient.Run(bridge, arguments, 30 * 60 * 1000));
            return true;
        }

        /// <summary>
        /// The user's own types file: how collections of types the bridge does not know (an
        /// experiment's own data model on top of EDM4hep) are read. Beside the project's other
        /// per-user settings, never in the package.
        /// </summary>
        public static string TypesFile => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-podio-types.json");

        /// <summary>The kinds a type can be read as, as the bridge names them (the EDM4hep kind whose fields are read).</summary>
        public static readonly string[] Kinds =
        {
            "particles", "simTrackerHits", "simCalorimeterHits", "calorimeterContributions", "trackerHits", "calorimeterHits",
            "clusters", "reconstructedParticles", "helixTracks", "tracks", "trackSegments", "associations", "other",
        };

        /// <summary>Element types of a data model in the chosen file that no types file maps.</summary>
        public static IReadOnlyList<string> UnknownTypes
        {
            get
            {
                var found = new List<string>();
                if (Holds?["unknownTypes"] is JArray list)
                    foreach (JToken t in list) found.Add(t.ToString());
                return found;
            }
        }

        /// <summary>What the user's types file says a type is read as, or null.</summary>
        public static string KindOf(string type)
        {
            JObject file = ReadTypesFile();
            return file?["types"]?[type]?.ToString();
        }

        /// <summary>Writes to the user's types file how a type is read, and asks the bridge about the file again.</summary>
        public static void AssignType(string type, string kind)
        {
            JObject file = ReadTypesFile() ?? new JObject();
            if (!(file["types"] is JObject types)) file["types"] = types = new JObject();
            if (string.IsNullOrEmpty(kind)) types.Remove(type);
            else types[type] = kind;
            Directory.CreateDirectory(Path.GetDirectoryName(TypesFile));
            System.IO.File.WriteAllText(TypesFile, file.ToString());
            if (!string.IsNullOrEmpty(File)) Choose(File);
        }

        private static JObject ReadTypesFile()
        {
            try
            {
                return System.IO.File.Exists(TypesFile) ? JObject.Parse(System.IO.File.ReadAllText(TypesFile)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // "--types FILE" when the user has one.
        private static IEnumerable<string> TypesArguments()
        {
            if (System.IO.File.Exists(TypesFile)) return new[] { "--types", TypesFile };
            return new string[0];
        }

        /// <summary>Chooses a file and asks the bridge what it holds (quick: no event is read).</summary>
        public static void Choose(string path)
        {
            File = path ?? string.Empty;
            EditorPrefs.SetString("RootView.Podio.File", File);
            Holds = null;
            Provider = "podio";
            MapFile = null;
            if (string.IsNullOrEmpty(File)) return;
            var words = new List<string> { "podio", File };
            words.AddRange(TypesArguments());
            BridgeResult result = Toolchain.RunBridge(words.ToArray());
            if (!result.Ok)
            {
                // not podio: a flat ntuple, if one of the maps fits it
                var flat = new List<string> { "flat", File };
                flat.AddRange(MapArguments());
                BridgeResult byMap = flat.Count > 2 ? Toolchain.RunBridge(flat.ToArray()) : null;
                if (byMap != null && byMap.Ok && byMap.Json.Value<bool>("fits"))
                {
                    Provider = "flat";
                    MapFile = byMap.Json.Value<string>("map");
                    Holds = byMap.Json;
                    LastFailed = false;
                    Status = Describe(Holds);
                    return;
                }
                LastFailed = true;
                Status = "The file could not be read: " + result.Error +
                         (byMap != null && byMap.Ok ? ". No map fits it either (" + Trees(byMap.Json) + "): a map for it can be written in UserSettings/RootView-maps (see the package's maps beside the bridge)." : "");
                return;
            }
            LastFailed = false;
            Holds = result.Json;
            Status = Describe(Holds);
        }

        // A file's trees in a few words: what a map would have to name.
        private static string Trees(JObject reply)
        {
            var said = new List<string>();
            if (reply?["trees"] is JArray trees)
                foreach (JToken t in trees) said.Add($"tree \"{t.Value<string>("name")}\", {t.Value<long>("entries"):N0} entries, {(t["branches"] as JArray)?.Count ?? 0} branches");
            return said.Count > 0 ? string.Join("; ", said) : "no tree";
        }

        /// <summary>What a file holds, in a line: events, and how many collections of each kind.</summary>
        public static string Describe(JObject holds)
        {
            if (holds == null) return string.Empty;
            if (holds.Value<string>("mapName") is string mapName)
            {
                int problems = (holds["problems"] as JArray)?.Count ?? 0;
                return $"{holds.Value<long>("entries"):N0} events, read by the map \"{mapName}\" ({holds.Value<string>("layout")}): " +
                       $"{(holds["collections"] as JArray)?.Count ?? 0} collections" + (problems > 0 ? $"; {problems} of the map's not in this file" : "");
            }
            var parts = new List<string>();
            if (holds["kinds"] is JObject kinds)
                foreach (JProperty kind in kinds.Properties())
                    if (kind.Name != "other") parts.Add($"{kind.Value} {Words(kind.Name)}");
            string versions = string.Empty;
            if (holds["versions"] is JObject v && v.Count > 0)
            {
                var said = new List<string>();
                foreach (JProperty p in v.Properties()) said.Add(p.Name.Replace("___Version", string.Empty).Replace("PodioBuildVersion", "podio") + " " + p.Value);
                versions = " (" + string.Join(", ", said) + ")";
            }
            string layout = holds.Value<string>("layout");
            return $"{holds.Value<long>("entries"):N0} events{versions}" + (string.IsNullOrEmpty(layout) ? "" : $" in a {layout}") + ": " +
                   (parts.Count > 0 ? string.Join(", ", parts) : "no collection RootView reads");
        }

        private static string Words(string kind)
        {
            switch (kind)
            {
                case "particles": return "particle collection";
                case "simTrackerHits": return "simulated tracker hit collections";
                case "simCalorimeterHits": return "simulated calorimeter hit collections";
                case "calorimeterContributions": return "contribution collections";
                case "trackerHits": return "reconstructed tracker hit collections";
                case "calorimeterHits": return "reconstructed calorimeter hit collections";
                case "clusters": return "cluster collections";
                case "reconstructedParticles": return "reconstructed particle collections";
                case "tracks":
                case "helixTracks": return "track collections";
                case "trackSegments": return "track segment collections";
                case "associations": return "truth ↔ reconstruction link collections";
                default: return kind;
            }
        }

        /// <summary>
        /// The generator stage of some entries of the chosen file, as events of their own (the
        /// file's simulation and reconstruction left out): what Fire generates from when told to take
        /// a file's generation. Read at once (a second or so per entry); null and why if it cannot.
        /// </summary>
        public static List<Event> ReadGeneration(long first, int count, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(File)) { problem = "No event file is chosen (Event file, above)."; return null; }
            if (!System.IO.File.Exists(File)) { problem = "The event file is no longer where it was: " + File; return null; }
            string path = Path.Combine(Path.GetTempPath(), "rootview-generation-" + Guid.NewGuid().ToString("N") + ".rve");
            var number = CultureInfo.InvariantCulture;
            var words = ReadCommand();
            words.AddRange(new[] { "--first", first.ToString(number), "--count", count.ToString(number), "--out", path });
            try
            {
                BridgeResult result = Toolchain.RunBridge(words.ToArray());
                if (!result.Ok) { problem = "The event file could not be read: " + result.Error; return null; }
                var made = new List<Event>();
                IField field = FieldTools.Current;
                foreach (Event one in EventIO.Load(path))
                {
                    // the generation, and the reconstruction if there is one (it completes the drawing and the
                    // outreach look); the file's simulation is what Fire makes again
                    Event generation = EventMerge.Stages(one, s => s != Stage.Simulation);
                    if (generation.Particles.Count == 0) continue;
                    Paths.BeamLeadCm = EventTools.Gun.Beams.LeadCm;
                    made.Add(Paths.Fill(generation, field, out _, out _));
                }
                if (made.Count == 0) problem = $"Entries {first}–{first + count - 1} of {Path.GetFileName(File)} hold no generator particles.";
                return made;
            }
            finally
            {
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        /// <summary>Reads events of the chosen file into the player, off the main thread. False if one is being read or none is chosen.</summary>
        public static bool Read(long first, int count)
        {
            if (Reading || string.IsNullOrEmpty(File)) return false;
            if (!System.IO.File.Exists(File))
            {
                LastFailed = true;
                Status = "The file is no longer where it was: " + File;
                return false;
            }
            string bridge = Toolchain.BridgePath;
            if (bridge == null)
            {
                LastFailed = true;
                Status = "The bridge to ROOT has not been built (ROOT > Toolchain > Build Bridge).";
                return false;
            }
            var number = CultureInfo.InvariantCulture;
            output = Path.Combine(Path.GetTempPath(), "rootview-podio-" + Guid.NewGuid().ToString("N") + ".rve");
            var arguments = ReadCommand();
            arguments.AddRange(new[] { "--first", first.ToString(number), "--count", count.ToString(number), "--out", output });
            if (!string.IsNullOrWhiteSpace(Where)) { arguments.Add("--where"); arguments.Add(Where); }
            // EDM4hep's tracks give a curvature, not a momentum: the field along z at the centre turns one into the other.
            double bz = (FieldTools.Current ?? NoField.Instance).At(new Vec3(0, 0, 0)).Z;
            if (bz != 0) { arguments.Add("--bz"); arguments.Add(bz.ToString("R", number)); }
            startedAt = EditorApplication.timeSinceStartup;
            counting = false;
            LastFailed = false;
            Status = $"Reading {count} event" + (count == 1 ? "" : "s") + (string.IsNullOrWhiteSpace(Where) ? "" : " kept by the selection") + $" from {Path.GetFileName(File)}…";
            string[] words = arguments.ToArray();
            task = Task.Run(() => BridgeClient.Run(bridge, words, 30 * 60 * 1000));
            return true;
        }

        /// <summary>
        /// Every event shown goes through <see cref="ShowStagesHeld"/>: stages carried over from another
        /// experiment's events, or saved before (a stale choice), would otherwise hide all its tracks
        /// until "Show all".
        /// </summary>
        [InitializeOnLoadMethod]
        private static void FollowEventsShown()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EventQueue.Published -= StagesOfEventShown;
            EventQueue.Published += StagesOfEventShown;
        }

        private static void StagesOfEventShown(Event shown)
        {
            if (shown == null || shown.IsEmpty) return;
            ShowStagesHeld(new[] { shown });
        }

        /// <summary>
        /// Events read that hold nothing of the stages shown would draw nothing — a file of
        /// reconstructed objects alone (NanoAOD, an ATLAS or ALICE ntuple) under the generator and
        /// simulation switches. Then the stages they do hold are shown instead (reconstruction alone
        /// if they have it, for one picture at a time); a choice that shows something is left as it is.
        /// </summary>
        public static void ShowStagesHeld(IReadOnlyList<Event> read)
        {
            EventFilter filter = EventFilter.Current;
            bool Has(Event e, Stage s) => e.Count(ItemKind.Particle, s) > 0 || e.Count(ItemKind.Track, s) > 0 ||
                                          e.Count(ItemKind.Hit, s) > 0 || e.Count(ItemKind.Cluster, s) > 0;
            bool generator = false, simulation = false, reconstruction = false;
            foreach (Event e in read)
            {
                generator |= Has(e, Stage.Generator);
                simulation |= Has(e, Stage.Simulation);
                reconstruction |= Has(e, Stage.Reconstruction);
            }
            if (!generator && !simulation && !reconstruction) return;
            if (filter.StagesShown == 0) return; // every stage switched off: the user's choice, kept
            if ((filter.Generator && generator) || (filter.Simulation && simulation) || (filter.Reconstruction && reconstruction)) return;
            if (reconstruction) filter.ShowOnly(Stage.Reconstruction);
            else
            {
                filter.Generator = generator;
                filter.Simulation = simulation;
                filter.Reconstruction = false;
            }
            EventFilter.NotifyChanged();
        }

        private static void Poll()
        {
            if (task == null || !task.IsCompleted) return;
            BridgeResult result = task.Status == TaskStatus.RanToCompletion ? task.Result : new BridgeResult { Error = task.Exception?.GetBaseException().Message ?? "stopped" };
            task = null;
            double took = EditorApplication.timeSinceStartup - startedAt;
            if (counting)
            {
                counting = false;
                LastFailed = !result.Ok;
                if (!result.Ok) Status = "The selection could not be applied: " + result.Error;
                else
                {
                    Selected = result.Json.Value<long>("selected");
                    Status = $"The selection keeps {Selected:N0} of {result.Json.Value<long>("entries"):N0} events ({took:F1} s).";
                }
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                return;
            }
            try
            {
                if (!result.Ok)
                {
                    LastFailed = true;
                    Status = "The events could not be read: " + result.Error;
                    Debug.LogWarning("RootView: " + Status + "\n" + result.Stderr);
                    return;
                }
                List<Event> read = EventIO.Load(output);
                int at = EventPlayer.Events.Count, traced = 0, onHits = 0;
                // The file keeps each particle's vertex and end, not its steps, and a track's fit at the
                // vertex: paths through the field in use (Paths), so that the events can be drawn and played.
                IField field = FieldTools.Current;
                foreach (Event one in read)
                {
                    Paths.BeamLeadCm = EventTools.Gun.Beams.LeadCm; // the file's beams are seen from as far as the gun's
                    EventPlayer.Add(Paths.Fill(one, field, out int some, out int ended));
                    traced += some;
                    onHits += ended;
                }
                EventTools.LayerOnDetector();
                EventTools.HitsOnDetector();
                ShowStagesHeld(read);
                if (EventPlayer.Events.Count > at) EventPlayer.Show(at);
                JObject j = result.Json;
                long tracks = j.Value<long>("tracks"), links = j.Value<long>("links");
                Status = $"{read.Count} event" + (read.Count == 1 ? "" : "s") + $" of {Path.GetFileName(File)} read in {took:F1} s" +
                         (string.IsNullOrWhiteSpace(Where) ? "" : " (kept by the selection: entries " + string.Join(", ", (j["read"] as JArray)?.Values<long>() ?? new long[0]) + ")") + ": " +
                         $"{j.Value<long>("particles"):N0} particles, {j.Value<long>("hits"):N0} hits" +
                         (j.Value<long>("clusters") > 0 ? $", {j.Value<long>("clusters"):N0} clusters" : "") +
                         (tracks > 0 ? $", {tracks:N0} reconstructed tracks ({onHits:N0} followed through the field to their last hit)" : "") +
                         (links > 0 ? $", {links:N0} truth ↔ reconstruction links" : "") +
                         (j.Value<long>("linksUnresolved") > 0 ? $" ({j.Value<long>("linksUnresolved"):N0} associations point to collections the file does not hold)" : "") +
                         (j.Value<long>("tracksWithoutField") > 0 ? $"; {j.Value<long>("tracksWithoutField"):N0} tracks have no momentum: no field is in use to turn their curvature into one" : "") +
                         (j.Value<long>("hitsWithoutParticle") > 0 ? $"; {j.Value<long>("hitsWithoutParticle"):N0} simulated hits without a particle" : "") +
                         $"; {traced:N0} paths traced through the field in use (the file keeps no steps)";
                SceneView.RepaintAll();
            }
            catch (Exception failure)
            {
                LastFailed = true;
                Status = "What the bridge wrote could not be read: " + failure.Message;
            }
            finally
            {
                if (!string.IsNullOrEmpty(output) && System.IO.File.Exists(output)) System.IO.File.Delete(output);
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
        }
    }
}
