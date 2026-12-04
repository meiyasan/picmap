using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using RootView.Bridge;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace RootView.EditorTools
{
    /// <summary>One external program RootView knows how to look for, and what was found.</summary>
    public sealed class Tool
    {
        /// <summary>How RootView refers to it: "root", "geant4", "cmake".</summary>
        public string Key;

        /// <summary>The executable looked for: "root-config".</summary>
        public string Executable;

        public bool Found => !string.IsNullOrEmpty(Path);
        public string Path;
        public string Version;

        /// <summary>Install prefix, where the tool can report one.</summary>
        public string Prefix;

        public string[] Features = Array.Empty<string>();

        /// <summary>Where it was found: "override", "environment (ROOTSYS)", "PATH", "login shell".</summary>
        public string FoundVia;

        /// <summary>What it is needed for, shown when it is missing.</summary>
        public string Purpose;

        public bool Required;
    }

    /// <summary>
    /// Finds ROOT, Geant4 and the build tools on this machine, each time it is asked.
    ///
    /// Nothing about an installation is written into the package: not a path, not a version. ROOT
    /// and Geant4 are upgraded, installed side by side, and live somewhere different on every
    /// machine, so each tool is located when needed and asked about itself.
    ///
    /// Search order for each tool:
    ///   1. a per-user override in UserSettings/RootView.json (never committed);
    ///   2. the environment variable that conventionally points at it (ROOTSYS, ...);
    ///   3. the editor's own PATH;
    ///   4. the PATH of the user's login shell.
    ///
    /// The fourth matters most on macOS: an editor started from the Hub or the Dock inherits a
    /// minimal PATH and none of what a terminal has, so "it works in my shell" says nothing about
    /// what the editor can see.
    /// </summary>
    public static class Toolchain
    {
        private sealed class Spec
        {
            public string Key, Executable, EnvironmentHint, EnvironmentSubdir, Purpose;
            public string[] VersionArgs, PrefixArgs, FeatureArgs;
            public bool Required;
        }

        // What to look for and how to ask each tool about itself. Adding a tool is adding a row.
        private static readonly Spec[] Specs =
        {
            new Spec { Key = "root", Executable = "root-config", EnvironmentHint = "ROOTSYS", EnvironmentSubdir = "bin",
                       VersionArgs = new[] { "--version" }, PrefixArgs = new[] { "--prefix" }, FeatureArgs = new[] { "--features" },
                       Required = true, Purpose = "reads geometry, events and histograms; the bridge is built against it" },
            new Spec { Key = "cmake", Executable = "cmake", VersionArgs = new[] { "--version" },
                       Required = true, Purpose = "builds the bridge" },
            new Spec { Key = "ninja", Executable = "ninja", VersionArgs = new[] { "--version" },
                       Purpose = "faster bridge builds (optional; make is used otherwise)" },
            new Spec { Key = "geant4", Executable = "geant4-config", EnvironmentHint = "G4INSTALL", EnvironmentSubdir = "bin",
                       VersionArgs = new[] { "--version" }, PrefixArgs = new[] { "--prefix" },
                       Purpose = "simulates events in the detector through its own bridge (needs a Geant4 built with GDML; optional)" },
            new Spec { Key = "eicrecon", Executable = "eicrecon", VersionArgs = new[] { "--version" },
                       Purpose = "produces reconstruction output to display (optional)" },
            new Spec { Key = "ddsim", Executable = "ddsim", Purpose = "produces simulation output to display (optional)" },
            new Spec { Key = "npsim", Executable = "npsim", Purpose = "produces simulation output to display (optional)" },
            new Spec { Key = "docker", Executable = "docker", VersionArgs = new[] { "--version" },
                       Purpose = "runs an experiment's software container (optional)" },
        };

        private static Dictionary<string, Tool> tools;
        private static string loginShellPath;
        private static bool loginShellPathAsked;

        /// <summary>The tools as last discovered. Discovers on first use.</summary>
        public static IReadOnlyCollection<Tool> Tools
        {
            get
            {
                if (tools == null) Refresh();
                return tools.Values;
            }
        }

        public static Tool Get(string key)
        {
            if (tools == null) Refresh();
            tools.TryGetValue(key, out Tool tool);
            // A tool that was not found is looked for again, now and then: a discovery made while the
            // machine was asleep or the login shell slow to answer found nothing, and "ROOT is not
            // installed" then stood until the editor was restarted (ten tests inconclusive after a
            // run that had slept). Not on every call: asking a login shell takes a moment.
            if ((tool == null || !tool.Found) && UnityEditor.EditorApplication.timeSinceStartup - lastRetry > RetrySeconds)
            {
                lastRetry = UnityEditor.EditorApplication.timeSinceStartup;
                Refresh();
                tools.TryGetValue(key, out tool);
            }
            return tool;
        }

        /// <summary>How long a tool that was not found stays so before it is looked for again, seconds.</summary>
        public const double RetrySeconds = 30;
        private static double lastRetry = double.NegativeInfinity;

        /// <summary>Looks for everything again. Call after installing or switching a tool.</summary>
        public static void Refresh()
        {
            loginShellPathAsked = false;
            loginShellPath = null;
            bridgeCapabilities = null;
            bridgeCapabilitiesFor = null;
            ToolchainSettings settings = ToolchainSettings.Load();
            var found = new Dictionary<string, Tool>();
            foreach (Spec spec in Specs) found[spec.Key] = Discover(spec, settings);
            tools = found;
        }

        // ---- the project's own directories -----------------------------------------------------

        /// <summary>The Unity project folder (the parent of Assets).</summary>
        public static string ProjectDirectory => System.IO.Path.GetDirectoryName(UnityEngine.Application.dataPath);

        /// <summary>Build products and caches: outside Assets and Packages, so Unity never imports them.</summary>
        public static string VarDirectory => System.IO.Path.Combine(ProjectDirectory, "var");

        /// <summary>Where this package is on disk, wherever it was installed from.</summary>
        public static string PackageDirectory
        {
            get
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Toolchain).Assembly);
                return info != null ? info.resolvedPath : null;
            }
        }

        public static string NativeSourceDirectory => System.IO.Path.Combine(PackageDirectory ?? string.Empty, "Native~");

        // ---- the bridge ------------------------------------------------------------------------

        /// <summary>
        /// Where the bridge for the discovered ROOT lives. One bridge per ROOT version, side by
        /// side, so switching ROOT can never run a binary built against another one.
        /// </summary>
        public static string BridgePath
        {
            get
            {
                Tool root = Get("root");
                if (root == null || !root.Found || string.IsNullOrEmpty(root.Version)) return null;
                return System.IO.Path.Combine(VarDirectory, "install", "root-" + root.Version, "bin", "root-bridge");
            }
        }

        public static bool BridgeIsBuilt => BridgePath != null && File.Exists(BridgePath);

        private static Capabilities bridgeCapabilities;
        private static string bridgeCapabilitiesFor;

        /// <summary>What the built bridge reports about itself, or null if there is none or it will not run.</summary>
        public static Capabilities BridgeCapabilities
        {
            get
            {
                string path = BridgePath;
                if (path == null || !File.Exists(path)) return null;
                if (bridgeCapabilities != null && bridgeCapabilitiesFor == path) return bridgeCapabilities;
                bridgeCapabilities = Capabilities.Query(path, out BridgeResult failure);
                bridgeCapabilitiesFor = path;
                if (bridgeCapabilities == null && failure != null)
                    Debug.LogWarning($"RootView: the bridge at {path} did not answer: {failure.Error}\n{failure.Stderr}");
                return bridgeCapabilities;
            }
        }

        /// <summary>Runs a bridge command with the discovered bridge.</summary>
        public static BridgeResult RunBridge(params string[] arguments)
        {
            string path = BridgePath;
            if (path == null)
                return new BridgeResult { Error = "ROOT was not found, so there is no bridge. Open ROOT > Toolchain > Report." };
            if (!File.Exists(path))
                return new BridgeResult { Error = "The bridge has not been built for this ROOT yet. Use ROOT > Toolchain > Build Bridge." };
            return BridgeClient.Run(path, GeometryUnits.Arguments(arguments));
        }

        /// <summary>
        /// Runs a bridge command without holding up the editor. ROOT can take tens of seconds on a
        /// large detector, and an editor whose main thread is waiting on a child process looks dead
        /// to everything talking to it. The bridge's location is resolved here, on the calling
        /// (main) thread; only the waiting happens elsewhere.
        /// </summary>
        public static System.Threading.Tasks.Task<BridgeResult> RunBridgeAsync(params string[] arguments)
        {
            string path = BridgePath;
            if (path == null || !File.Exists(path)) return System.Threading.Tasks.Task.FromResult(RunBridge(arguments));
            arguments = GeometryUnits.Arguments(arguments);
            return System.Threading.Tasks.Task.Run(() => BridgeClient.Run(path, arguments, 30 * 60 * 1000));
        }

        /// <summary>
        /// Builds the bridge against the discovered ROOT by running the package's build script.
        /// Returns the script's combined output; <paramref name="succeeded"/> says how it went.
        /// </summary>
        public static string BuildBridge(out bool succeeded, bool runTests = false)
        {
            succeeded = false;
            Tool root = Get("root"), cmake = Get("cmake"), ninja = Get("ninja");
            if (root == null || !root.Found) return "ROOT was not found (no root-config). " + MissingHint("root");
            if (cmake == null || !cmake.Found) return "CMake was not found. " + MissingHint("cmake");
            string script = System.IO.Path.Combine(NativeSourceDirectory, "build.sh");
            if (!File.Exists(script)) return "The bridge's sources were not found at " + NativeSourceDirectory;

            var start = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add("--root-config");
            start.ArgumentList.Add(root.Path);
            start.ArgumentList.Add("--var");
            start.ArgumentList.Add(VarDirectory);
            if (runTests) start.ArgumentList.Add("--test");

            // The script finds cmake and ninja on PATH; give it the directories they were found in,
            // ahead of whatever minimal PATH the editor has.
            var path = new List<string> { System.IO.Path.GetDirectoryName(cmake.Path) };
            if (ninja != null && ninja.Found) path.Add(System.IO.Path.GetDirectoryName(ninja.Path));
            path.Add(Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin");
            start.Environment["PATH"] = string.Join(":", path.Distinct());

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
            bridgeCapabilities = null;
            return log.ToString();
        }

        // ---- discovery -------------------------------------------------------------------------

        private static Tool Discover(Spec spec, ToolchainSettings settings)
        {
            var tool = new Tool { Key = spec.Key, Executable = spec.Executable, Purpose = spec.Purpose, Required = spec.Required };

            if (settings.Overrides.TryGetValue(spec.Key, out string forced) && IsExecutable(forced))
            {
                tool.Path = forced;
                tool.FoundVia = "override";
            }
            if (!tool.Found && spec.EnvironmentHint != null)
            {
                string home = Environment.GetEnvironmentVariable(spec.EnvironmentHint);
                if (!string.IsNullOrEmpty(home))
                {
                    string candidate = System.IO.Path.Combine(home, spec.EnvironmentSubdir ?? string.Empty, spec.Executable);
                    if (IsExecutable(candidate))
                    {
                        tool.Path = candidate;
                        tool.FoundVia = $"environment ({spec.EnvironmentHint})";
                    }
                }
            }
            if (!tool.Found)
            {
                string onPath = SearchPath(spec.Executable, Environment.GetEnvironmentVariable("PATH"));
                if (onPath != null)
                {
                    tool.Path = onPath;
                    tool.FoundVia = "PATH";
                }
            }
            if (!tool.Found)
            {
                string viaShell = SearchPath(spec.Executable, LoginShellPath());
                if (viaShell != null)
                {
                    tool.Path = viaShell;
                    tool.FoundVia = "login shell";
                }
            }
            if (!tool.Found) return tool;

            if (spec.VersionArgs != null) tool.Version = CleanVersion(Ask(tool.Path, spec.VersionArgs));
            if (spec.PrefixArgs != null)
            {
                // Tools report their prefix however they computed it ("<bin>/.." is common).
                string prefix = FirstLine(Ask(tool.Path, spec.PrefixArgs));
                tool.Prefix = string.IsNullOrEmpty(prefix) ? null : System.IO.Path.GetFullPath(prefix);
            }
            if (spec.FeatureArgs != null)
                tool.Features = (Ask(tool.Path, spec.FeatureArgs) ?? string.Empty)
                    .Split(new[] { ' ', '\n', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            return tool;
        }

        private static bool IsExecutable(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

        private static string SearchPath(string executable, string pathVariable)
        {
            if (string.IsNullOrEmpty(pathVariable)) return null;
            foreach (string directory in pathVariable.Split(System.IO.Path.PathSeparator))
            {
                if (directory.Length == 0) continue;
                string candidate = System.IO.Path.Combine(directory, executable);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        /// <summary>
        /// The PATH a terminal would have. Asked of the user's own shell, run as a login and
        /// interactive shell so that both profile and rc files are read; the value is fenced with
        /// markers because such a shell may print anything else it likes.
        /// </summary>
        private static string LoginShellPath()
        {
            if (loginShellPathAsked) return loginShellPath;
            loginShellPathAsked = true;
            string shell = Environment.GetEnvironmentVariable("SHELL");
            if (string.IsNullOrEmpty(shell) || !File.Exists(shell)) shell = "/bin/zsh";
            if (!File.Exists(shell)) shell = "/bin/bash";
            if (!File.Exists(shell)) return null;

            const string open = "__ROOTVIEW_PATH_BEGIN__", close = "__ROOTVIEW_PATH_END__";
            string output = Ask(shell, new[] { "-l", "-i", "-c", $"printf '{open}%s{close}' \"$PATH\"" }, 15_000);
            if (output == null) return null;
            int a = output.IndexOf(open, StringComparison.Ordinal), b = output.IndexOf(close, StringComparison.Ordinal);
            if (a < 0 || b <= a) return null;
            loginShellPath = output.Substring(a + open.Length, b - a - open.Length);
            return loginShellPath;
        }

        /// <summary>Runs a program and returns what it printed on stdout, or null if it could not be run.</summary>
        private static string Ask(string executable, string[] arguments, int timeoutMs = 10_000)
        {
            var start = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            var output = new StringBuilder();
            try
            {
                using (var process = new Process { StartInfo = start })
                {
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.StandardInput.Close();
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        return null;
                    }
                    process.WaitForExit();
                }
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception || failure is InvalidOperationException)
            {
                return null;
            }
            lock (output) return output.ToString();
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) return trimmed;
            }
            return null;
        }

        /// <summary>
        /// The version number out of whatever a tool prints: "6.39.01", "cmake version 3.30.3",
        /// "Docker version 29.7.2, build ...". ROOT writes patch levels with a slash on older
        /// releases ("6.28/04"); that becomes a dot so the version can name a directory.
        /// </summary>
        private static string CleanVersion(string text)
        {
            string line = FirstLine(text);
            if (line == null) return null;
            foreach (string word in line.Split(' ', ','))
            {
                string candidate = word.Trim().Replace('/', '.');
                if (candidate.Length > 0 && char.IsDigit(candidate[0]) && candidate.Contains(".")) return candidate;
            }
            return line.Replace('/', '.');
        }

        private static string MissingHint(string key) =>
            $"Install it, or point RootView at it by adding \"{key}\": \"/full/path\" under \"overrides\" in {ToolchainSettings.FilePath}.";

        // ---- reporting -------------------------------------------------------------------------

        /// <summary>A plain-text account of what was found, for the console and the MCP tool.</summary>
        public static string Report()
        {
            var text = new StringBuilder();
            text.AppendLine("RootView toolchain");
            foreach (Tool tool in Tools)
            {
                if (tool.Found)
                {
                    text.Append($"  {tool.Key,-9} {tool.Version ?? "?",-10} {tool.Path}  (via {tool.FoundVia})");
                    if (tool.Features.Length > 0) text.Append($"  [{tool.Features.Length} features]");
                    text.AppendLine();
                }
                else
                {
                    text.AppendLine($"  {tool.Key,-9} {(tool.Required ? "MISSING" : "not found"),-10} {tool.Executable}: {tool.Purpose}");
                }
            }
            string bridge = BridgePath;
            if (bridge == null) text.AppendLine("  bridge    none       (needs ROOT)");
            else if (!File.Exists(bridge)) text.AppendLine($"  bridge    not built  {bridge}");
            else
            {
                Capabilities c = BridgeCapabilities;
                if (c == null) text.AppendLine($"  bridge    BROKEN     {bridge}");
                else
                {
                    text.AppendLine($"  bridge    {c.BridgeVersion,-10} {bridge}");
                    text.AppendLine($"            protocol {c.Protocol}, ROOT {c.RootRuntimeVersion}, features: {string.Join(", ", c.Features.OrderBy(f => f))}");
                    if (c.Problem != null) text.AppendLine("            PROBLEM: " + c.Problem);
                }
            }
            return text.ToString();
        }

        [MenuItem("ROOT/Toolchain/Report")]
        private static void ReportMenu()
        {
            Refresh();
            Debug.Log(Report());
        }

        [MenuItem("ROOT/Toolchain/Build Bridge")]
        private static void BuildBridgeMenu()
        {
            Refresh();
            EditorUtility.DisplayProgressBar("RootView", "Building the ROOT bridge…", 0.5f);
            string log;
            bool ok;
            try
            {
                log = BuildBridge(out ok);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            if (ok) Debug.Log("RootView: bridge built.\n" + Report() + "\n" + log);
            else Debug.LogError("RootView: the bridge did not build.\n" + log);
        }
    }

    /// <summary>
    /// Per-user choices and state — where tools are, what was last open — kept in UserSettings (which is not committed): where a
    /// tool is on this machine is nobody else's business and must never reach the repository.
    /// </summary>
    [Serializable]
    public sealed class ToolchainSettings
    {
        /// <summary>Tool key to full path of its executable, for tools that should not be searched for.</summary>
        [JsonProperty("overrides")]
        public Dictionary<string, string> Overrides = new Dictionary<string, string>();

        /// <summary>The geometry bundle last shown, relative to the project, so it can be put back after a restart.</summary>
        [JsonProperty("lastBundle")]
        public string LastBundle;

        [JsonProperty("lastVisLevel")]
        public int LastVisLevel = -1;

        /// <summary>
        /// Scene objects hidden in the Scene view while a detector is shown, as global object ids,
        /// so that closing the detector shows exactly those again and nothing the user hid.
        /// </summary>
        [JsonProperty("hiddenForDetector")]
        public List<string> HiddenForDetector = new List<string>();

        /// <summary>
        /// How the transient detector was last being looked at: its cuts, exploded view and axis.
        /// The view component is not saved with any scene, so this is where it lives between sessions.
        /// </summary>
        [JsonProperty("view")]
        public SavedView View;

        /// <summary>
        /// Where the far views begin along the beam, cm: "Far +z" frames the parts lying wholly beyond
        /// <see cref="FarForwardFromCm"/>, "Far −z" those wholly before <see cref="FarBackwardFromCm"/>
        /// (a negative number). 0: from the detector — twice the half-length of the widest part about
        /// the collision point.
        /// </summary>
        [JsonProperty("farForwardFromCm")] public double FarForwardFromCm;
        [JsonProperty("farBackwardFromCm")] public double FarBackwardFromCm;

        public sealed class SavedView
        {
            [JsonProperty("axis")] public string Axis = "Auto";
            [JsonProperty("sectional")] public bool Sectional;
            [JsonProperty("openingDegrees")] public float OpeningDegrees = 90f;
            [JsonProperty("rotationDegrees")] public float RotationDegrees;
            [JsonProperty("followOffsetDegrees")] public float FollowOffsetDegrees;
            [JsonProperty("openingSide")] public int OpeningSide = 1;
            [JsonProperty("followCamera")] public bool FollowCamera = true;
            [JsonProperty("sectionAxes")] public string SectionAxes = "Auto";
            [JsonProperty("planeOffset")] public float PlaneOffset;
            [JsonProperty("planeFlip")] public bool PlaneFlip;
            [JsonProperty("outlineRemoved")] public bool OutlineRemoved;
            [JsonProperty("outlineInner")] public bool OutlineInner = true;
            [JsonProperty("hasGrid")] public bool HasGrid;
            [JsonProperty("gridFloor")] public bool GridFloor = true;
            [JsonProperty("gridAcross")] public bool GridAcross;
            [JsonProperty("gridAlong")] public bool GridAlong;
            [JsonProperty("floorHeight")] public float FloorHeight;
            [JsonProperty("gridFacing")] public bool GridFacing = true;
            [JsonProperty("outlineColour")] public string OutlineColour = "FFFFFF";
            [JsonProperty("outlineDash")] public float OutlineDash = 9f;
            [JsonProperty("outlineOpacity")] public float OutlineOpacity = 0.8f;
            [JsonProperty("cameraCut")] public bool CameraCut;
            [JsonProperty("cameraCutDistance")] public float CameraCutDistance = 1f;
            [JsonProperty("exploded")] public bool Exploded;
            [JsonProperty("separation")] public float Separation = 0.6f;
            [JsonProperty("explodeAxis")] public string ExplodeAxis = "Auto";
            [JsonProperty("explosionSeconds")] public float ExplosionSeconds = RootView.Rendering.DetectorView.DefaultExplosionSeconds;
            /// <summary>Where the human figure stands (the detector object's frame, metres), for which bundle, and the cut it carries.</summary>
            [JsonProperty("figureFor")] public string FigureFor;
            [JsonProperty("figurePosition")] public float[] FigurePosition;
            [JsonProperty("figureCut")] public bool FigureCut;
            [JsonProperty("figureCutRadius")] public float FigureCutRadius = 1.5f;
            /// <summary>The figure's cut's shape (0 sphere, 1 box, 2 cylinder) and, for a box or cylinder, its proportions.</summary>
            [JsonProperty("figureCutShape")] public int FigureCutShape;
            [JsonProperty("figureCutProportions")] public float[] FigureCutProportions = { 1f, 1f, 1f };
        }

        /// <summary>The magnetic field in use: none, uniform, or a map file.</summary>
        [JsonProperty("field")]
        public SavedField Field;

        public sealed class SavedField
        {
            [JsonProperty("source")] public FieldSource Source = FieldSource.None;
            /// <summary>Uniform: along +z, tesla; optionally only inside a cylinder (cm).</summary>
            [JsonProperty("tesla")] public double Tesla = 1;
            [JsonProperty("limited")] public bool Limited;
            [JsonProperty("radiusCm")] public double RadiusCm = 160;
            [JsonProperty("halfLengthCm")] public double HalfLengthCm = 200;
            /// <summary>Map: the file, and what multiplies it.</summary>
            [JsonProperty("mapPath")] public string MapPath;
            [JsonProperty("scale")] public double Scale = 1;
            /// <summary>Whether the field is drawn in the scene, and how strongly.</summary>
            [JsonProperty("show")] public bool Show = true;
            [JsonProperty("opacity")] public float Opacity = 0.35f;
            [JsonProperty("lines")] public int Lines = 24;
            /// <summary>Isolines, haze or both; the tesla between isolines; their width; the wash between them; the slice they are on.</summary>
            [JsonProperty("look")] public int Look;
            [JsonProperty("isoStep")] public float IsoStep = 0.25f;
            [JsonProperty("isoWidth")] public float IsoWidth = 1.5f;
            [JsonProperty("sliceWash")] public float SliceWash;
            [JsonProperty("slicePlane")] public int SlicePlane = 3; // on the section's cut faces
            /// <summary>
            /// The magnets a detector description defines (a beamline's dipoles and quadrupoles), as
            /// DD4hep evaluated them (dd4hep_fields.C → JSON), added to the field above when on.
            /// </summary>
            [JsonProperty("magnetsPath")] public string MagnetsPath;
            [JsonProperty("magnets")] public bool Magnets = true;
            /// <summary>Whether each magnet's field region is drawn in the scene.</summary>
            [JsonProperty("showMagnets")] public bool ShowMagnets = true;
            /// <summary>Each magnet's name and kind written beside it.</summary>
            [JsonProperty("magnetLabels")] public bool MagnetLabels = true;
            /// <summary>
            /// Further maps added to the field — a dipole's or a quadrupole's own map, standing where its
            /// magnet stands and turned with it (the B0 dipole, the luminosity monitor's): each a file,
            /// where its origin is (cm, detector frame), how it is turned (degrees about x, then y, then z)
            /// and what multiplies it.
            /// </summary>
            [JsonProperty("furtherMaps")] public List<FurtherMap> FurtherMaps = new List<FurtherMap>();
            /// <summary>The palette everything coloured by a value is drawn through (one of ROOT's, by name); empty: ROOT's default.</summary>
            [JsonProperty("palette")] public string Palette = string.Empty;
            /// <summary>Field lines: drawn or not, and how many start points.</summary>
            [JsonProperty("fieldLines")] public bool FieldLines;
            [JsonProperty("fieldLineCount")] public int FieldLineCount = 16;
            /// <summary>The value of each isoline written beside it in the Scene view.</summary>
            [JsonProperty("isoLabels")] public bool IsoLabels = true;
            /// <summary>The isolines themselves (lines of equal |B| on the slice); off with the haze off, only the field lines (if on) are drawn.</summary>
            [JsonProperty("isolines")] public bool Isolines = true;
        }

        public sealed class FurtherMap
        {
            [JsonProperty("path")] public string Path = string.Empty;
            [JsonProperty("on")] public bool On = true;
            [JsonProperty("originCm")] public double[] OriginCm = { 0, 0, 0 };
            [JsonProperty("turnDegrees")] public double[] TurnDegrees = { 0, 0, 0 };
            [JsonProperty("scale")] public double Scale = 1;
        }

        /// <summary>How Geant4 is run from here.</summary>
        [JsonProperty("geant4")]
        public SavedGeant4 Geant4;

        public sealed class SavedGeant4
        {
            [JsonProperty("physicsList")] public string PhysicsList = "FTFP_BERT";
            [JsonProperty("seed")] public long Seed = 1;
            /// <summary>Secondaries born with less kinetic energy than this are not recorded as particles (their deposits still are).</summary>
            [JsonProperty("minKineticMeV")] public double MinKineticMeV = 10;
            /// <summary>Nothing is followed beyond this time, ns (0: no end).</summary>
            [JsonProperty("maxTimeNs")] public double MaxTimeNs = 200;
            /// <summary>Simulate without the parts that are hidden in the scene.</summary>
            [JsonProperty("withoutHidden")] public bool WithoutHidden = true;
            /// <summary>
            /// Which simulation: "geant4", RootView's own run of the discovered Geant4 on the geometry as
            /// shown; or "npsim" / "ddsim", the user's own (their experiment's DD4hep description) — never
            /// installed by RootView, found on PATH or where the user says (the toolchain's override of that name).
            /// </summary>
            [JsonProperty("simulator")] public string Simulator = "geant4";
            /// <summary>Threads Geant4 runs events on (0: one for each core). Several events go in parallel; one event stays on one thread.</summary>
            [JsonProperty("threads")] public int Threads;
            /// <summary>A script sourced before npsim runs (the geometry's own setup script, or a container shell's); empty: npsim as found.</summary>
            [JsonProperty("npsimSetup")] public string NpsimSetup = string.Empty;
            /// <summary>The detector's compact XML for npsim; empty: $DETECTOR_PATH/$DETECTOR_CONFIG.xml from the setup.</summary>
            [JsonProperty("npsimCompact")] public string NpsimCompact = string.Empty;
        }

        /// <summary>Field map files used lately, newest first, as full paths.</summary>
        [JsonProperty("recentFields")]
        public List<string> RecentFields = new List<string>();

        /// <summary>Geometry files opened lately, newest first, as full paths.</summary>
        [JsonProperty("recentGeometry")]
        public List<string> RecentGeometry = new List<string>();

        public static string FilePath => System.IO.Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView.json");

        /// <summary>The last good copy, kept beside the file by every save.</summary>
        public static string BackupPath => FilePath + ".bak";

        public static ToolchainSettings Load()
        {
            if (!File.Exists(FilePath))
            {
                // Gone, though a good copy was kept: something removed the file (it happened twice on
                // 2026-10-07, around test runs, by a hand not found). The copy is taken and put back,
                // rather than starting from defaults that the next save would write over everything.
                if (File.Exists(BackupPath) && TryRead(BackupPath, out ToolchainSettings kept, out _))
                {
                    Debug.LogWarning($"RootView: {FilePath} was missing; the last good copy ({BackupPath}, {File.GetLastWriteTime(BackupPath):yyyy-MM-dd HH:mm:ss}) is used and put back.");
                    try { File.Copy(BackupPath, FilePath, false); }
                    catch (IOException) { }
                    return kept;
                }
                return new ToolchainSettings();
            }
            if (TryRead(FilePath, out ToolchainSettings loaded, out string problem)) return loaded;
            // The file is there but cannot be read — empty, cut short, mangled. Read as "no settings"
            // it once lost every setting at the next save (2026-10-07: the Geant4 override, the
            // field, the last geometry): the last good copy is taken instead, and said so.
            if (File.Exists(BackupPath) && TryRead(BackupPath, out ToolchainSettings backup, out _))
            {
                Debug.LogWarning($"RootView: {FilePath} could not be read ({problem}); the last good copy ({BackupPath}) is used.");
                return backup;
            }
            Debug.LogWarning($"RootView: {FilePath} could not be read ({problem}), and there is no good copy: the settings start from their defaults.");
            return new ToolchainSettings();
        }

        private static bool TryRead(string path, out ToolchainSettings read, out string problem)
        {
            read = null;
            problem = null;
            try
            {
                string text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text))
                {
                    problem = "it is empty";
                    return false;
                }
                read = JsonConvert.DeserializeObject<ToolchainSettings>(text);
                if (read == null)
                {
                    problem = "it holds no settings";
                    return false;
                }
                read.Overrides ??= new Dictionary<string, string>();
                read.HiddenForDetector ??= new List<string>();
                read.RecentGeometry ??= new List<string>();
                read.RecentFields ??= new List<string>();
                return true;
            }
            catch (Exception failure) when (failure is IOException || failure is JsonException || failure is UnauthorizedAccessException)
            {
                problem = failure.Message;
                return false;
            }
        }

        /// <summary>
        /// Written beside and moved into place, so that the file is never seen half written; the copy
        /// it replaces is kept as <see cref="BackupPath"/> if it was good.
        ///
        /// Never from an asset import worker. Unity runs background processes for the project
        /// (AssetImportWorker…) that load the editor's code and run its start-up hooks; RootView's
        /// ran there too — they showed the detector in each worker, and saved the view each had
        /// read at start-up. Two processes saving at once, one deleted the file the other had just
        /// moved into place and then found its own gone: UserSettings/RootView.json vanished
        /// (twice on 2026-10-07; seen in Logs/AssetImportWorker3.log as FileNotFoundException on
        /// RootView.json.partial), and the view kept going back to old values. Every start-up hook
        /// of RootView now returns at once in a worker, and saving is refused there as well.
        /// </summary>
        public void Save()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            // Where the save came from, for the record that is kept while the file's disappearance is not understood.
            string caller = new System.Diagnostics.StackTrace(1, false).GetFrame(0)?.GetMethod() is System.Reflection.MethodBase m ? m.DeclaringType?.Name + "." + m.Name : "?";
            SettingsFileWatch.Note("save from " + caller);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
            string partial = FilePath + ".partial";
            File.WriteAllText(partial, JsonConvert.SerializeObject(this, Formatting.Indented));
            if (File.Exists(FilePath) && TryRead(FilePath, out _, out _)) File.Copy(FilePath, BackupPath, true);
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(partial, FilePath);
            if (!File.Exists(FilePath)) SettingsFileWatch.Note("SAVE ENDED WITHOUT THE FILE");
        }
    }
}
