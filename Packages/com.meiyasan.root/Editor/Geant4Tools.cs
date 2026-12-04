using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace RootView.EditorTools
{
    /// <summary>
    /// Geant4, run from Unity.
    ///
    /// Like ROOT it stays out of the editor's process: a small program built against whichever
    /// Geant4 is discovered (<c>g4-bridge</c>) is handed
    ///   - the geometry as it stands here — the GDML file ROOT writes for it at that moment, with
    ///     the changes made to it and, if asked, without the parts that are hidden;
    ///   - the field in use — the same map file, or the uniform field;
    ///   - the primaries — the generator's particles of the events to simulate;
    /// and hands back, for each event, the simulation stage of the event contract: the particles
    /// Geant4 made, their steps, and the energy deposited in each part of the detector. That is put
    /// beside the generator's own particles and ideal paths in one event, so the theory and the
    /// simulation are played, filtered and plotted together.
    ///
    /// It needs a Geant4 built with GDML (it reads the geometry from a file). Which Geant4 is used
    /// is the toolchain's choice: an override in the user's settings, else what is found on PATH.
    /// </summary>
    [InitializeOnLoad]
    public static class Geant4Tools
    {
        static Geant4Tools()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
            // A session's process outlives nothing of the editor's: ended before a script reload
            // (the object holding it does not survive one) and when the editor quits.
            AssemblyReloadEvents.beforeAssemblyReload -= EndSession;
            AssemblyReloadEvents.beforeAssemblyReload += EndSession;
            EditorApplication.quitting -= EndSession;
            EditorApplication.quitting += EndSession;
        }

        // ---- the session: Geant4 kept running between runs -----------------------------------------

        // One g4-bridge serve process for the geometry, field and physics last used: those are read,
        // initialised and warmed once (on a large collider detector about 30 s), after which an event costs only its own
        // physics (1.5 s for six primaries instead of 27 s).
        private static BridgeSession session;

        /// <summary>True while a Geant4 session is running and ready for the geometry, field and physics last used.</summary>
        public static bool SessionReady => session != null && session.Alive && session.Ready != null;

        /// <summary>Ends the Geant4 session, if one is running (the next run starts another).</summary>
        public static void EndSession()
        {
            BridgeSession ending = session;
            session = null;
            ending?.Dispose();
        }

        private static bool BridgeServes => Capabilities?["features"]?.Value<bool?>("serve") == true;

        // ---- which Geant4, and its bridge ---------------------------------------------------------

        private static string askedOf;
        private static bool hasGdml;
        private static JObject capabilities;
        private static string capabilitiesFor;

        public static Tool Geant4 => Toolchain.Get("geant4");

        /// <summary>True if the Geant4 found can read a geometry file.</summary>
        public static bool HasGdml
        {
            get
            {
                Tool tool = Geant4;
                if (tool == null || !tool.Found) return false;
                if (askedOf == tool.Path) return hasGdml;
                askedOf = tool.Path;
                hasGdml = Ask(tool.Path, "--has-feature", "gdml").Trim() == "yes";
                return hasGdml;
            }
        }

        private static string Ask(string program, params string[] arguments)
        {
            try
            {
                var start = new ProcessStartInfo { FileName = program, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                foreach (string argument in arguments) start.ArgumentList.Add(argument);
                using (Process process = Process.Start(start))
                {
                    string said = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(10000);
                    return said;
                }
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception || failure is InvalidOperationException)
            {
                return string.Empty;
            }
        }

        /// <summary>Where the bridge for the discovered Geant4 lives: one for each Geant4 version, side by side.</summary>
        public static string BridgePath
        {
            get
            {
                Tool tool = Geant4;
                if (tool == null || !tool.Found || string.IsNullOrEmpty(tool.Version)) return null;
                return Path.Combine(Toolchain.VarDirectory, "install", "geant4-" + tool.Version, "bin", "g4-bridge");
            }
        }

        public static bool BridgeIsBuilt => BridgePath != null && File.Exists(BridgePath);

        /// <summary>What the built bridge says of itself (its Geant4, the physics lists it offers), or null.</summary>
        public static JObject Capabilities
        {
            get
            {
                string path = BridgePath;
                if (path == null || !File.Exists(path)) return null;
                if (capabilitiesFor == path && capabilities != null) return capabilities;
                BridgeResult result = BridgeClient.Run(path, new[] { "capabilities" });
                capabilitiesFor = path;
                capabilities = result.Ok ? result.Json : null;
                return capabilities;
            }
        }

        /// <summary>The physics lists the built bridge's Geant4 offers; the default one if none is built.</summary>
        public static List<string> PhysicsLists
        {
            get
            {
                var lists = new List<string>();
                if (Capabilities != null && Capabilities["physicsLists"] is JArray offered)
                    foreach (JToken name in offered) lists.Add(name.ToString());
                if (lists.Count == 0) lists.Add(Settings.PhysicsList);
                return lists;
            }
        }

        /// <summary>Why a simulation cannot be run now, or null if it can.</summary>
        public static string Unavailable
        {
            get
            {
                Tool tool = Geant4;
                if (tool == null || !tool.Found) return "Geant4 was not found (no geant4-config). Give its geant4-config below; a Geant4 from conda-forge will do.";
                if (!HasGdml) return $"The Geant4 found ({tool.Version}, {tool.Path}) was built without GDML and cannot read a geometry file. Give the geant4-config of one that was; conda-forge's is.";
                if (!BridgeIsBuilt) return $"The bridge to Geant4 {tool.Version} has not been built yet: Build below.";
                return null;
            }
        }

        /// <summary>Uses a particular Geant4 from now on: kept in the user's settings, never in the package.</summary>
        public static void UseGeant4(string geant4Config)
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            if (string.IsNullOrWhiteSpace(geant4Config)) settings.Overrides.Remove("geant4");
            else settings.Overrides["geant4"] = geant4Config.Trim();
            settings.Save();
            Toolchain.Refresh();
            askedOf = null;
            capabilities = null;
        }

        /// <summary>The external simulator chosen (npsim or ddsim): where it was found or set; null if none is.</summary>
        public static Tool Npsim => Toolchain.Get(ExternalKey);

        /// <summary>"npsim" or "ddsim": the toolchain's key for the external simulator chosen (npsim unless ddsim is).</summary>
        public static string ExternalKey => Settings.Simulator == "ddsim" ? "ddsim" : "npsim";

        /// <summary>Uses an npsim or ddsim the user has (a path), or the one on PATH again (empty). Nothing is installed.</summary>
        public static void UseNpsim(string path)
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            if (string.IsNullOrWhiteSpace(path)) settings.Overrides.Remove(ExternalKey);
            else settings.Overrides[ExternalKey] = path.Trim();
            settings.Save();
            Toolchain.Refresh();
        }

        /// <summary>
        /// The threads Geant4 runs events on: the setting, or one for each core. Measured on a large collider detector
        /// (32 events of 18 primaries, a 16-core Mac): 18.3 s on 1 thread, 6.2 on 4, 3.4 on 8,
        /// 2.1 on 16, the events the same whatever the number. One event is never split.
        /// </summary>
        public static int Threads => Settings.Threads > 0 ? Settings.Threads : Math.Max(1, UnityEngine.SystemInfo.processorCount);

        /// <summary>True while an external simulator (npsim or ddsim) is the simulation chosen.</summary>
        public static bool UsesNpsim => Settings.Simulator == "npsim" || Settings.Simulator == "ddsim";

        /// <summary>Builds the bridge against the discovered Geant4. Returns the build's output.</summary>
        public static string BuildBridge(out bool succeeded)
        {
            succeeded = false;
            Tool tool = Geant4;
            if (tool == null || !tool.Found) return "Geant4 was not found (no geant4-config).";
            string script = Path.Combine(Toolchain.NativeSourceDirectory, "g4", "build.sh");
            if (!File.Exists(script)) return "The Geant4 bridge's sources were not found at " + script;
            var start = new ProcessStartInfo { FileName = "/bin/bash", UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add("--geant4-config");
            start.ArgumentList.Add(tool.Path);
            start.ArgumentList.Add("--var");
            start.ArgumentList.Add(Toolchain.VarDirectory);
            var path = new List<string>();
            foreach (string key in new[] { "cmake", "ninja" })
            {
                Tool helper = Toolchain.Get(key);
                if (helper != null && helper.Found) path.Add(Path.GetDirectoryName(helper.Path));
            }
            path.Add(Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin");
            start.Environment["PATH"] = string.Join(":", path);
            var log = new StringBuilder();
            try
            {
                using (var process = new Process { StartInfo = start })
                {
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (log) log.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) log.AppendLine(e.Data); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(15 * 60 * 1000))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        return log + "\nThe build did not finish within 15 minutes and was stopped.";
                    }
                    process.WaitForExit();
                    succeeded = process.ExitCode == 0;
                }
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception || failure is InvalidOperationException)
            {
                return "Could not run the build script: " + failure.Message;
            }
            capabilities = null;
            return log.ToString();
        }

        [MenuItem("ROOT/Toolchain/Build Geant4 Bridge", priority = 21)]
        private static void BuildFromMenu()
        {
            string output = BuildBridge(out bool succeeded);
            if (succeeded) Debug.Log("RootView: the bridge to Geant4 was built.\n" + output);
            else Debug.LogError("RootView: the bridge to Geant4 was not built.\n" + output);
        }

        // ---- the settings of a run ---------------------------------------------------------------

        public static ToolchainSettings.SavedGeant4 Settings => settings ?? (settings = ToolchainSettings.Load().Geant4 ?? new ToolchainSettings.SavedGeant4());
        private static ToolchainSettings.SavedGeant4 settings;

        public static void KeepSettings()
        {
            ToolchainSettings all = ToolchainSettings.Load();
            all.Geant4 = Settings;
            all.Save();
        }

        // ---- running ---------------------------------------------------------------------------

        public static bool Running => task != null;
        /// <summary>What the last run wrote besides its result (Geant4's own output), whether it finished or not.</summary>
        public static string LastLog { get; private set; } = string.Empty;
        /// <summary>What is happening, or what the last run did.</summary>
        public static string Status { get; private set; } = string.Empty;
        public static bool LastFailed { get; private set; }
        /// <summary>Seconds the run in progress has taken so far.</summary>
        public static double RunningFor => Running ? EditorApplication.timeSinceStartup - startedAt : 0;

        private static Task<BridgeResult> task;
        private static double startedAt;
        private static string outputFile, primariesFile;
        private static List<Physics.Event> generated;
        private static List<Physics.Event> sources; // the kept events simulated: each is replaced by its simulation
        private static string geometrySaid;

        /// <summary>The generator's own particles of an event: what Geant4 is given to start from.</summary>
        // True if an event holds anything of a stage.
        private static bool HasStage(Physics.Event e, Stage stage) =>
            e.Count(ItemKind.Particle, stage) + e.Count(ItemKind.Hit, stage) + e.Count(ItemKind.Track, stage) + e.Count(ItemKind.Cluster, stage) > 0;

        public static List<int> Primaries(Physics.Event source)
        {
            var primaries = new List<int>();
            for (int i = 0; i < source.Particles.Count; i++)
                if (source.Particles.Stage[i] == Stage.Generator && source.Particles.Status[i] == ParticleStatus.Primary) primaries.Add(i);
            return primaries;
        }

        /// <summary>
        /// Simulates some events: their generator primaries, through the detector that is shown, in
        /// the field in use. Returns at once; the events appear in the player when Geant4 is done.
        /// </summary>
        public static bool Simulate(IReadOnlyList<Physics.Event> events)
        {
            if (Running) return false;
            LastFailed = true;
            string why = Unavailable;
            if (why != null)
            {
                Status = why;
                return false;
            }
            DetectorRenderer shown = null;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && renderer.Bundle != null && renderer.LastReport != null && renderer.LastReport.Loaded) shown = renderer;
            if (shown == null)
            {
                Status = "No detector is shown: there is nothing to simulate in.";
                return false;
            }
            string source = shown.Bundle.Source;
            if (!File.Exists(source))
            {
                Status = "The geometry's own file is no longer where it was: " + source;
                return false;
            }

            // ---- the primaries ----
            var number = CultureInfo.InvariantCulture;
            var text = new StringBuilder();
            var kept = new List<Physics.Event>();
            var from = new List<Physics.Event>();
            int count = 0;
            foreach (Physics.Event one in events)
            {
                List<int> primaries = Primaries(one);
                if (primaries.Count == 0) continue;
                // The generator's stage alone is what the simulation is put beside: an event simulated
                // before is simulated afresh, not piled onto (an event simulated twice had held both).
                kept.Add(EventMerge.StageOnly(one, Stage.Generator));
                from.Add(one);
                text.Append("event\n");
                foreach (int i in primaries)
                {
                    Vec3 v = one.Particles.Vertex[i], p = one.Particles.Momentum[i];
                    text.Append(string.Format(number, "{0} {1:R} {2:R} {3:R} {4:R} {5:R} {6:R} {7:R}\n", one.Particles.Pdg[i], v.X, v.Y, v.Z, p.X, p.Y, p.Z, one.Particles.Time[i]));
                    count++;
                }
            }
            if (kept.Count == 0)
            {
                Status = "There are no generator particles to simulate: fire the particle gun first.";
                return false;
            }

            // ---- the geometry, as it stands ----
            GeometryEdits edits = GeometryEdits.For(source);
            List<string> hidden = Settings.WithoutHidden ? GeometryEdits.HiddenParts(shown) : new List<string>();
            string directory = Path.Combine(Toolchain.VarDirectory, "cache", "geant4");
            Directory.CreateDirectory(directory);
            var info = new FileInfo(source);
            string stamp = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{Newtonsoft.Json.JsonConvert.SerializeObject(edits)}|{string.Join(",", hidden)}";
            string gdml = Path.Combine(directory, Path.GetFileNameWithoutExtension(source) + "-" + Hash(stamp) + ".gdml");
            if (!File.Exists(gdml) || !File.Exists(gdml + ".parts"))
            {
                GeometryEdits.ExportResult exported = edits.Export(source, gdml, hidden);
                if (!exported.Ok)
                {
                    Status = "The geometry could not be written for Geant4: " + exported.Problem;
                    return false;
                }
            }
            geometrySaid = Path.GetFileName(source) + (edits.IsEmpty ? "" : ", changed: " + edits.Summary()) +
                           (hidden.Count > 0 ? $", without {hidden.Count} hidden part" + (hidden.Count == 1 ? "" : "s") : "");

            primariesFile = Path.Combine(Path.GetTempPath(), "rootview-primaries-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(primariesFile, text.ToString());
            outputFile = Path.Combine(Path.GetTempPath(), "rootview-geant4-" + Guid.NewGuid().ToString("N") + ".rve");

            // What a session is set up with (and kept for), and what each run asks of it.
            var arguments = new List<string> { "--geometry", gdml, "--parts", gdml + ".parts", "--physics", Settings.PhysicsList, "--threads", Threads.ToString(number) };
            // A seed of 0 asks for one drawn afresh for this run (Geant4's engine itself refuses 0).
            long seedNow = Settings.Seed > 0 ? Settings.Seed : new System.Random().Next(1, int.MaxValue);
            var perRun = new List<string>
            {
                "--primaries", primariesFile, "--out", outputFile, "--seed", seedNow.ToString(number),
                "--min-kinetic", Settings.MinKineticMeV.ToString("R", number), "--max-time", Settings.MaxTimeNs.ToString("R", number),
            };
            // The next run takes the next seed: the same particles sent again give another event, not the same one.
            if (Settings.Seed > 0)
            {
                Settings.Seed++;
                KeepSettings();
            }
            // ---- the field ----
            ToolchainSettings.SavedField field = FieldTools.Settings;
            string fieldSaid = "no field";
            if (field.Source == FieldSource.Map && File.Exists(field.MapPath ?? string.Empty))
            {
                arguments.Add("--map");
                arguments.Add(field.MapPath);
                arguments.Add("--scale");
                arguments.Add(field.Scale.ToString("R", number));
                fieldSaid = Path.GetFileName(field.MapPath);
            }
            else if (field.Source == FieldSource.Uniform)
            {
                arguments.Add("--field");
                arguments.Add("0,0," + field.Tesla.ToString("R", number));
                fieldSaid = $"uniform {field.Tesla:G4} T" + (field.Limited ? " (everywhere: Geant4 is not told of the cylinder)" : "");
            }

            generated = kept;
            sources = from;
            string bridge = BridgePath;
            startedAt = EditorApplication.timeSinceStartup;
            LastFailed = false;
            string what = $"{kept.Count} event" + (kept.Count == 1 ? "" : "s") + $" ({count} primaries) in {geometrySaid}; field: {fieldSaid}";
            if (!BridgeServes)
            {
                // A bridge built before sessions: one process per run, as before.
                var once = new List<string> { "run" };
                once.AddRange(arguments);
                once.AddRange(perRun);
                Status = "Geant4 is simulating " + what;
                task = Task.Run(() => BridgeClient.Run(bridge, once, 60 * 60 * 1000));
                return true;
            }
            var serve = new List<string> { "serve" };
            serve.AddRange(arguments);
            if (session == null || !session.Alive || session.Key != string.Join("\t", serve))
            {
                EndSession(); // another geometry, field or physics list: another session
                session = new BridgeSession(bridge, serve);
            }
            BridgeSession using_ = session;
            bool starting = using_.Ready == null;
            Status = (starting ? "Starting Geant4 (geometry, physics and data, once for this geometry and field), then simulating " : "Geant4 is simulating ") + what;
            var request = new List<string> { "run" };
            request.AddRange(perRun);
            task = Task.Run(() => using_.Request(request, 60 * 60 * 1000));
            return true;
        }

        private static int IndexOf(Physics.Event one)
        {
            for (int i = 0; i < EventPlayer.Events.Count; i++)
                if (ReferenceEquals(EventPlayer.Events[i], one)) return i;
            return -1;
        }

        private static string Hash(string text)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                return BitConverter.ToString(bytes, 0, 5).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        // The run is waited for off the main thread; its result is taken up here, on it.
        private static void Poll()
        {
            if (task == null || !task.IsCompleted) return;
            BridgeResult result = task.Status == TaskStatus.RanToCompletion ? task.Result : new BridgeResult { Error = task.Exception != null ? task.Exception.GetBaseException().Message : "the run was stopped" };
            task = null;
            LastLog = (result.Stderr ?? string.Empty).Trim();
            // a session keeps only the tail of what Geant4 wrote: begin it at a whole line
            int cut = LastLog.IndexOf('\n');
            if (session != null && cut > 0 && cut < 200 && LastLog.Length >= 3900) LastLog = "…" + LastLog.Substring(cut);
            double took = EditorApplication.timeSinceStartup - startedAt;
            try
            {
                if (!result.Ok)
                {
                    LastFailed = true;
                    if (session != null && !session.Alive) EndSession(); // a session that has died is started afresh next time
                    Status = "Geant4 did not finish: " + result.Error;
                    Debug.LogWarning("RootView: " + Status + "\n" + result.Stderr);
                    return;
                }
                List<Physics.Event> simulated = EventIO.Load(outputFile);
                string source = result.Json.Value<string>("source");
                int replaced = 0, beside = 0;
                Physics.Event firstMade = null;
                for (int i = 0; i < simulated.Count && i < generated.Count; i++)
                {
                    // The theory and the simulation of the same particles, as one event — in the place
                    // of the event simulated (it was added beside it, and looked like a copy).
                    // named for both: where the generation came from, and the simulation ("Particle gun + Geant4 …")
                    string from = generated[i].Header.Source ?? string.Empty;
                    int plus = from.IndexOf(" + ", StringComparison.Ordinal);
                    if (plus >= 0) from = from.Substring(0, plus); // simulated again: the earlier simulation's name goes
                    var header = new EventHeader { Run = generated[i].Header.Run, Number = generated[i].Header.Number, Entry = generated[i].Header.Entry, Source = from.Length > 0 ? from + " + " + source : source, TimeOrigin = 0, Process = generated[i].Header.Process, Timestamp = generated[i].Header.Timestamp };
                    // The generator's particles from a file come without paths: traced through the field, as on reading.
                    Paths.BeamLeadCm = EventTools.Gun.Beams.LeadCm;
                    Physics.Event made = Paths.Fill(EventMerge.Combine(generated[i], simulated[i], header), FieldTools.Current, out _);
                    Physics.Event original = i < sources.Count ? sources[i] : null;
                    // a reconstruction the event held comes with it, for the drawing and the outreach
                    // look (it was made from the event's earlier simulation, not this one: its truth links stay behind)
                    if (original != null && HasStage(original, Stage.Reconstruction))
                        made = EventMerge.Combine(made, EventMerge.StageOnly(original, Stage.Reconstruction), header);
                    // an event that had a simulation keeps it, the new one beside it to compare;
                    // one that had none (fired, or a file's generation) is replaced
                    if (original != null && HasStage(original, Stage.Simulation)) { EventPlayer.InsertAfter(original, made); beside++; }
                    else if (original != null && EventPlayer.Replace(original, made)) replaced++;
                    else EventPlayer.Add(made); // no longer kept (forgotten meanwhile): added
                    if (firstMade == null) firstMade = made;
                }
                EventTools.LayerOnDetector();
                EventTools.HitsOnDetector();
                // generation and simulation drawn together: the beams and what was not simulated from
                // the generator, the rest as Geant4 transported it ("simulation takes over")
                if (simulated.Count > 0 && (!EventFilter.Current.Generator || !EventFilter.Current.Simulation))
                {
                    EventFilter.Current.Generator = true;
                    EventFilter.Current.Simulation = true;
                    EventFilter.NotifyChanged();
                }
                int shownAt = firstMade != null ? IndexOf(firstMade) : -1;
                if (shownAt >= 0 && shownAt != EventPlayer.Index) EventPlayer.Show(shownAt);
                JToken seconds = result.Json["seconds"];
                bool reused = result.Json.Value<bool?>("reused") == true;
                string timing = reused
                    ? $"{took:F1} s (Geant4 already running: run {seconds.Value<double>("run"):F1})"
                    : session != null && session.Ready != null
                        ? $"{took:F0} s (Geant4 started: geometry {session.Ready["seconds"]?.Value<double>("geometry"):F1}, first reading of its data {session.Ready["seconds"]?.Value<double>("warm"):F1}; run {seconds.Value<double>("run"):F1})"
                        : $"{took:F0} s (geometry {seconds.Value<double>("geometry"):F1}, run {seconds.Value<double>("run"):F1})";
                Status = $"{source}: {simulated.Count} event" + (simulated.Count == 1 ? "" : "s") + $", {result.Json.Value<long>("particles"):N0} particles, {result.Json.Value<long>("hits"):N0} hits in " +
                         $"{result.Json.Value<int>("collections")} parts, {result.Json.Value<double>("depositedGeV"):F3} GeV deposited; {timing}; {geometrySaid}" +
                         (replaced > 0 ? $"; {replaced} event" + (replaced == 1 ? "" : "s") + " simulated in place" : "") +
                         (beside > 0 ? $"; {beside} beside the simulation " + (beside == 1 ? "it" : "they") + " already had, to compare" : "") +
                         (result.Json.Value<long>("stoppedPastTime") > 0 ? $"; {result.Json.Value<long>("stoppedPastTime"):N0} tracks stopped at {Settings.MaxTimeNs:G4} ns" : "");
                if (result.Json["warnings"] is JArray warnings && warnings.Count > 0) Debug.LogWarning("RootView: Geant4 warned:\n" + string.Join("\n", warnings));
                SceneView.RepaintAll();
            }
            catch (Exception failure)
            {
                LastFailed = true;
                Status = "What Geant4 wrote could not be read: " + failure.Message;
            }
            finally
            {
                foreach (string file in new[] { outputFile, primariesFile })
                    if (!string.IsNullOrEmpty(file) && File.Exists(file)) File.Delete(file);
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
        }
    }
}
