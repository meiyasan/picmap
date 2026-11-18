using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using RootView.Plots;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The Detectors window's "Scored maps" tab: a map of dose, fluence or the like, read from FLUKA's
    /// USRBIN (as text), Geant4's command-based scoring (its CSV dump) or a ROOT histogram (TH2 / TH3,
    /// through the bridge), painted on the detector's surfaces and cut faces through a colour bar, with
    /// the value under the Scene view's pointer read out. What the quantity is and its unit are as the
    /// file says; the normalisation (a scale and what it is per) is the user's.
    /// </summary>
    [InitializeOnLoad]
    public static class ScoredMapsPanel
    {
        [Serializable]
        private sealed class Saved
        {
            public string File = string.Empty;
            public string Format = string.Empty;   // "fluka" | "geant4" | "root"
            public int Which;                       // which binning / histogram of the file
            public string RootObject = string.Empty;
            public int RootAxes;                    // a TH2: 0 x→z, y→r (an r–z map); 1 x→r, y→z; 2 x, y (a z = 0 slice)
            public bool Shown = true;
            public double Scale = 1;
            public string Normalisation = string.Empty;
            public string Unit = string.Empty;
            public double OriginX, OriginY, OriginZ;
            public bool MeshCylinder;
            public double HalfX = 100, HalfY = 100, HalfZ = 100;
            public ScoredLook Look = new ScoredLook();
        }

        private static string SettingsPath => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-scored.json");
        private static Saved saved;
        private static List<ScoredField> fields = new List<ScoredField>();
        private static List<string> rootList = new List<string>();
        private static string problem, readFile;

        /// <summary>The map shown now, if any (for checking over MCP).</summary>
        public static ScoredField Current => fields.Count > 0 && saved != null ? fields[Mathf.Clamp(saved.Which, 0, fields.Count - 1)] : null;
        /// <summary>The file the maps were read from, or empty.</summary>
        public static string MapFile { get { Load(); return saved.File; } }

        /// <summary>Whether the map shown is painted on the detector (it stays read either way).</summary>
        public static bool Painted
        {
            get { Load(); return saved.Shown; }
            set { Load(); if (saved.Shown == value) return; saved.Shown = value; Save(); Paint(false); }
        }

        /// <summary>The maps of the file read, by name (and quantity), in the file's order.</summary>
        public static List<string> MapNames
        {
            get
            {
                Load();
                var names = new List<string>();
                if (saved.Format == "root") names.AddRange(rootList);
                else foreach (ScoredField f in fields) names.Add(f.Name + (f.Quantity.Length > 0 ? "   (" + f.Quantity + ")" : ""));
                return names;
            }
        }

        /// <summary>Which of <see cref="MapNames"/> is shown; set to show another.</summary>
        public static int Which
        {
            get { Load(); return saved.Which; }
            set
            {
                Load();
                if (value == saved.Which) return;
                saved.Which = value;
                saved.Look.Low = 0;
                Save();
                if (saved.Format == "root") Read(); else Paint(true);
            }
        }

        /// <summary>The unit the map is shown in: the one given, else the file's.</summary>
        public static string Unit { get { Load(); return !string.IsNullOrEmpty(saved.Unit) ? saved.Unit : Current?.Unit ?? string.Empty; } }

        /// <summary>The value under the Scene view's pointer, and where (detector frame, cm), as last read.</summary>
        public static double ProbeValue { get; private set; } = double.NaN;
        public static double ProbeError { get; private set; } = double.NaN;
        public static Vec3 ProbePoint { get; private set; }
        public static string ProbePart { get; private set; }

        static ScoredMapsPanel()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            SceneView.duringSceneGui -= Probe;
            SceneView.duringSceneGui += Probe;
            // painted again after a reload, as it was
            EditorApplication.delayCall += () => { Load(); if (!string.IsNullOrEmpty(saved.File) && File.Exists(saved.File)) Read(); };
        }

        private static void Load()
        {
            if (saved != null) return;
            try { saved = File.Exists(SettingsPath) ? JsonUtility.FromJson<Saved>(File.ReadAllText(SettingsPath)) : null; }
            catch (Exception) { saved = null; }
            if (saved == null) saved = new Saved();
            if (saved.Look == null) saved.Look = new ScoredLook();
        }

        private static void Save()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            try { File.WriteAllText(SettingsPath, JsonUtility.ToJson(saved, true)); }
            catch (Exception e) { Debug.LogWarning("RootView: the scored map's settings were not saved: " + e.Message); }
        }

        private static string Guess(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".root") return "root";
            string head;
            try { using (var reader = new StreamReader(path)) { var buffer = new char[4096]; head = new string(buffer, 0, reader.Read(buffer, 0, buffer.Length)); } }
            catch (Exception) { return ext == ".csv" ? "geant4" : "fluka"; }
            if (head.Contains("# mesh name") || head.Contains("total(value)")) return "geant4";
            return "fluka";
        }

        /// <summary>Reads the chosen file (all its maps), paints the chosen one.</summary>
        public static void Read()
        {
            Load();
            fields = new List<ScoredField>();
            problem = null;
            readFile = saved.File;
            try
            {
                if (saved.Format == "root") ReadRoot();
                else if (saved.Format == "geant4")
                {
                    var mesh = new Geant4Scoring.Mesh { Cylinder = saved.MeshCylinder, Half = new Vec3(saved.HalfX, saved.HalfY, saved.HalfZ), Centre = new Vec3(saved.OriginX, saved.OriginY, saved.OriginZ) };
                    ScoredField one = Geant4Scoring.Read(File.ReadAllText(saved.File), mesh, Path.GetFileName(saved.File), out problem);
                    if (one != null) fields.Add(one);
                }
                else
                {
                    // FLUKA's own (binary) output begins with a record of 116 to 128 bytes; its text conversion with letters
                    byte[] bytes = File.ReadAllBytes(saved.File);
                    int first = bytes.Length >= 4 ? BitConverter.ToInt32(bytes, 0) : 0;
                    fields = first >= 116 && first <= 128
                        ? FlukaUsrbin.ReadBinary(bytes, Path.GetFileName(saved.File), out problem)
                        : FlukaUsrbin.Read(System.Text.Encoding.ASCII.GetString(bytes), Path.GetFileName(saved.File), out problem);
                }
            }
            catch (Exception e) { problem = "could not be read: " + e.Message; }
            foreach (ScoredField f in fields)
                if (saved.Format != "geant4") f.Origin = new Vec3(saved.OriginX, saved.OriginY, saved.OriginZ);
            Paint(true);
        }

        private static void ReadRoot()
        {
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("scoredHist")) { problem = "the bridge to ROOT is not built, or was built before it could read maps: ROOT > Toolchain > Build Bridge"; return; }
            BridgeResult listed = Toolchain.RunBridge(new[] { "scored", saved.File });
            rootList = new List<string>();
            if (listed.Json?["histograms"] is JArray all)
                foreach (JToken h in all) rootList.Add(h.Value<string>("path") + "   " + h.Value<string>("class") + "  \"" + h.Value<string>("title") + "\"");
            if (rootList.Count == 0) { problem = listed.Error ?? "this file holds no TH2 or TH3"; return; }
            saved.Which = Mathf.Clamp(saved.Which, 0, rootList.Count - 1);
            string path = ((JArray)listed.Json["histograms"])[saved.Which].Value<string>("path");
            BridgeResult dumped = Toolchain.RunBridge(new[] { "scored", saved.File, "--object", path });
            JObject h2 = dumped.Json;
            if (h2 == null || h2["contents"] == null) { problem = dumped.Error ?? "ROOT gave no bins for " + path; return; }
            double[] Edges(string axis) => h2[axis]?["edges"]?.ToObject<double[]>() ?? new[] { 0.0, 1.0 };
            float[] contents = h2["contents"].ToObject<float[]>(), errors = h2["errors"].ToObject<float[]>();
            int dims = h2.Value<int>("dimensions");
            var field = new ScoredField { Name = h2.Value<string>("title"), Quantity = h2.Value<string>("title"), Source = Path.GetFileName(saved.File) + " (ROOT " + h2.Value<string>("class") + " " + path + ")" };
            if (field.Name.Length == 0) field.Name = path;
            if (dims == 3)
            {
                field.Grid = ScoredGrid.Cartesian;
                field.Edges0 = Edges("x"); field.Edges1 = Edges("y"); field.Edges2 = Edges("z");
                field.Values = contents;
            }
            else
            {
                double[] ex = Edges("x"), ey = Edges("y");
                int nx = ex.Length - 1, ny = ey.Length - 1;
                if (saved.RootAxes == 2)
                {
                    // x and y, one slab through z = 0 a centimetre thick each way
                    field.Grid = ScoredGrid.Cartesian;
                    field.Edges0 = ex; field.Edges1 = ey; field.Edges2 = new[] { -1.0, 1.0 };
                    field.Values = contents;
                }
                else
                {
                    // an r–z map: the same at every φ; r along the histogram's y (0) or x (1)
                    bool rOnX = saved.RootAxes == 1;
                    field.Grid = ScoredGrid.Cylindrical;
                    field.Edges0 = rOnX ? ex : ey;
                    field.Edges1 = ScoredField.Uniform(-Math.PI, Math.PI, 1);
                    field.Edges2 = rOnX ? ey : ex;
                    field.Values = new float[contents.Length];
                    var rel = new float[contents.Length];
                    for (int j = 0; j < ny; j++)
                        for (int i = 0; i < nx; i++)
                        {
                            int from = i + nx * j, r = rOnX ? i : j, z = rOnX ? j : i;
                            int to = field.Index(r, 0, z);
                            field.Values[to] = contents[from];
                            rel[to] = contents[from] != 0 ? Math.Abs(errors[from] / contents[from]) : float.NaN;
                        }
                    field.Errors = rel;
                }
            }
            if (field.Errors == null && errors.Length == field.Cells)
            {
                field.Errors = new float[errors.Length];
                for (int i = 0; i < errors.Length; i++) field.Errors[i] = field.Values[i] != 0 ? Math.Abs(errors[i] / field.Values[i]) : float.NaN;
            }
            problem = field.Check();
            if (problem == null) fields.Add(field);
        }

        private static void Paint(bool newMap)
        {
            ScoredField f = Current;
            if (f != null)
            {
                f.Scale = saved.Scale != 0 ? saved.Scale : 1;
                f.Normalisation = saved.Normalisation;
                if (!string.IsNullOrEmpty(saved.Unit)) f.Unit = saved.Unit;
                if (newMap && saved.Look.Low <= 0 || newMap && !(saved.Look.High > saved.Look.Low))
                {
                    f.Range(out double low, out double high);
                    saved.Look.Low = double.IsInfinity(low) ? 1e-6 : low;
                    saved.Look.High = double.IsInfinity(high) || high <= low ? saved.Look.Low * 10 : high;
                }
            }
            if (f != null && saved.Shown) ScoredMaps.Show(f, saved.Look);
            else ScoredMaps.Hide();
            SceneView.RepaintAll();
        }

        /// <summary>The tab.</summary>
        public static void Draw()
        {
            Load();
            PanelStyle.Header("Scored maps", "What radiation studies produce — dose, 1 MeV-neutron-equivalent fluence, hadron fluence, energy deposited — on a grid over the detector, painted on its surfaces and cut faces.", first: true);
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                saved.File = EditorGUILayout.TextField(new GUIContent("File", "FLUKA USRBIN as text (usbrea or flair), a Geant4 scoring dump (/score/dumpQuantityToFile), or a ROOT file of TH2/TH3 maps."), saved.File);
                if (GUILayout.Button("Browse…", GUILayout.Width(70)))
                {
                    string picked = EditorUtility.OpenFilePanelWithFilters("A scored map", string.IsNullOrEmpty(saved.File) ? "" : Path.GetDirectoryName(saved.File),
                        new[] { "Scored maps", "txt,lis,dat,csv,root,bnn,usrbin", "All files", "*" });
                    if (!string.IsNullOrEmpty(picked)) { saved.File = picked; saved.Format = Guess(picked); saved.Which = 0; saved.Look.Low = 0; Save(); Read(); }
                    GUIUtility.ExitGUI();
                }
            }
            string[] formats = { "fluka", "geant4", "root" };
            string[] formatNames = { "FLUKA USRBIN (binary, or its text)", "Geant4 scoring (CSV)", "ROOT histogram (TH2, TH3)" };
            int format = Mathf.Max(0, Array.IndexOf(formats, saved.Format));
            format = EditorGUILayout.Popup(new GUIContent("Read as", "Found from the file; change it if it was taken for the wrong kind."), format, formatNames);
            saved.Format = formats[format];
            if (saved.Format == "geant4")
            {
                PanelStyle.Note("A Geant4 dump does not say where its mesh is or how large: give them as they were given to /score/create.");
                saved.MeshCylinder = EditorGUILayout.Popup("Mesh", saved.MeshCylinder ? 1 : 0, new[] { "box (boxMesh)", "cylinder (cylinderMesh)" }) == 1;
                if (saved.MeshCylinder)
                {
                    saved.HalfX = EditorGUILayout.DoubleField("Radius (cm)", saved.HalfX);
                    saved.HalfZ = EditorGUILayout.DoubleField("Half-length along z (cm)", saved.HalfZ);
                }
                else
                {
                    Vector3 half = EditorGUILayout.Vector3Field("Half-lengths (cm)", new Vector3((float)saved.HalfX, (float)saved.HalfY, (float)saved.HalfZ));
                    saved.HalfX = half.x; saved.HalfY = half.y; saved.HalfZ = half.z;
                }
            }
            Vector3 origin = EditorGUILayout.Vector3Field(new GUIContent(saved.Format == "geant4" ? "Mesh centre (cm)" : "Grid origin (cm)", "Where the map's own origin is in the detector's frame. A map scored in another frame shows as dose lying beside the part: this puts it right."),
                new Vector3((float)saved.OriginX, (float)saved.OriginY, (float)saved.OriginZ));
            saved.OriginX = origin.x; saved.OriginY = origin.y; saved.OriginZ = origin.z;
            if (saved.Format == "root")
                saved.RootAxes = EditorGUILayout.Popup(new GUIContent("A TH2's axes", "What a two-dimensional histogram's axes are; read from its axis titles if in doubt. A TH3's are x, y, z."), saved.RootAxes, new[] { "x is z, y is r (an r–z map)", "x is r, y is z (an r–z map)", "x and y (a slice at z = 0)" });
            bool reread = EditorGUI.EndChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(saved.File) || !File.Exists(saved.File)))
                    if (GUILayout.Button(fields.Count > 0 && readFile == saved.File ? "Read again" : "Read", GUILayout.ExpandWidth(false))) { Save(); Read(); GUIUtility.ExitGUI(); }
                using (new EditorGUI.DisabledScope(fields.Count == 0))
                    if (GUILayout.Button("Close the map", GUILayout.Width(110))) { fields.Clear(); saved.File = string.Empty; Save(); Paint(false); GUIUtility.ExitGUI(); }
            }
            if (reread) Save();
            if (problem != null) EditorGUILayout.HelpBox(problem, fields.Count > 0 ? MessageType.Info : MessageType.Warning);

            // which map of the file
            List<string> names = MapNames;
            if (names.Count > 1) Which = EditorGUILayout.Popup("Map", Mathf.Clamp(saved.Which, 0, names.Count - 1), names.ToArray());
            ScoredField shown = Current;
            if (shown == null)
            {
                if (string.IsNullOrEmpty(saved.File)) PanelStyle.Note("No map read. A map read here is painted on the detector, and its cells are read out under the Scene view's pointer.");
                return;
            }

            // what it is
            EditorGUILayout.Space(4);
            string grid = shown.Grid == ScoredGrid.Cartesian
                ? $"x {shown.Edges0[0]:G4} … {shown.Edges0[shown.N0]:G4}, y {shown.Edges1[0]:G4} … {shown.Edges1[shown.N1]:G4}, z {shown.Edges2[0]:G4} … {shown.Edges2[shown.N2]:G4} cm"
                : $"r {shown.Edges0[0]:G4} … {shown.Edges0[shown.N0]:G4} cm, φ {shown.N1} bin{(shown.N1 == 1 ? "" : "s")}, z {shown.Edges2[0]:G4} … {shown.Edges2[shown.N2]:G4} cm";
            PanelStyle.Note($"{shown.Name}: {shown.N0} × {shown.N1} × {shown.N2} cells ({(shown.Grid == ScoredGrid.Cartesian ? "x y z" : "r φ z")}), {grid}. {shown.Source}." +
                            (shown.Errors != null ? " Statistical errors: in the file." : " Statistical errors: unknown (the file has none).") +
                            (ScoredMaps.Resampled ? " Its bins are not uniform: laid on a finer uniform grid for drawing, nearest cell." : ""));

            EditorGUI.BeginChangeCheck();
            saved.Shown = EditorGUILayout.Toggle(new GUIContent("Painted on the detector", "Off: the detector as it is; the map stays read."), saved.Shown);
            using (new EditorGUILayout.HorizontalScope())
            {
                saved.Scale = EditorGUILayout.DoubleField(new GUIContent("Scale", "What a stored value is multiplied by: to go from per primary to per fb⁻¹, per year …"), saved.Scale);
                saved.Normalisation = EditorGUILayout.TextField(saved.Normalisation, GUILayout.MinWidth(60));
            }
            PanelStyle.Note("Beside the scale: what the result is per (\"per fb⁻¹ at 10 GeV × 100 GeV\"), shown with the colour bar.");
            saved.Unit = EditorGUILayout.TextField(new GUIContent("Unit", "As the file states it, or as you know it (FLUKA's text output does not state one)."), string.IsNullOrEmpty(saved.Unit) ? shown.Unit : saved.Unit);
            saved.Look.Log = EditorGUILayout.Popup("Colour bar", saved.Look.Log ? 0 : 1, new[] { "logarithmic", "linear" }) == 0;
            using (new EditorGUILayout.HorizontalScope())
            {
                saved.Look.Low = EditorGUILayout.DoubleField("From", saved.Look.Low);
                saved.Look.High = EditorGUILayout.DoubleField(saved.Look.High, GUILayout.MinWidth(60));
                if (GUILayout.Button(new GUIContent("Data", "The bar's ends from the map's own smallest value above zero and largest."), EditorStyles.miniButton, GUILayout.Width(44)))
                {
                    shown.Range(out double low, out double high);
                    saved.Look.Low = low; saved.Look.High = high;
                    GUI.changed = true;
                }
            }
            saved.Look.Opacity = EditorGUILayout.Slider(new GUIContent("Paint", "How much of a surface's own colour the map replaces."), saved.Look.Opacity, 0f, 1f);
            saved.Look.Contours = EditorGUILayout.IntSlider(new GUIContent(saved.Look.Log ? "Contours per decade" : "Contours", "Lines of equal value on the surfaces and cut faces — the 1 kGy line and its like: so many per decade on a logarithmic bar, across the bar on a linear one. 0: none."), saved.Look.Contours, 0, 10);
            if (EditorGUI.EndChangeCheck()) { Save(); Paint(false); }
            ColourBar(shown);

            PerPart(shown);
            SliceAndProfile(shown);

            // the value under the pointer
            EditorGUILayout.Space(4);
            if (double.IsNaN(ProbeValue)) PanelStyle.Note("Point at the detector in the Scene view: the value of the cell there is read out here and beside the pointer.");
            else PanelStyle.Note($"Under the pointer ({ProbePart ?? "the detector"}, at x {ProbePoint.X:0.#}, y {ProbePoint.Y:0.#}, z {ProbePoint.Z:0.#} cm): {ProbeValue:G4} {saved.Unit}" +
                                 (double.IsNaN(ProbeError) ? ", error unknown" : $" ± {100 * ProbeError:0.#} %"));
            PanelStyle.Note("A grid knows nothing of materials: a cell straddling steel and air holds their average. The map is placed by the frame it declares (and the origin above); dose beside a part means the frames differ. On an exploded view the map is painted where the parts are drawn, not where they belong.");
        }

        // ---- per part ------------------------------------------------------------------------------
        private static List<ScoredParts.Row> parts;
        private static ScoredField partsOf;
        private static int partsStep, partsOutside;
        private static double partsMs;
        private static Vector2 partsScroll;

        private static void PerPart(ScoredField shown)
        {
            EditorGUILayout.Space(6);
            PanelStyle.Header("Per part", "The map over each part of the detector: the mean (by volume), the largest value, and the integral (value × volume). A cell counts for the part whose smallest volume's box holds its middle.");
            DetectorRenderer detector = null;
            foreach (DetectorRenderer r in DetectorRenderer.All) if (r != null && r.Bundle != null) { detector = r; break; }
            if (detector == null) { PanelStyle.Note("No detector is shown."); return; }
            if (GUILayout.Button(partsOf == shown ? "Work it out again" : "Work it out for each part", GUILayout.ExpandWidth(false)))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                parts = ScoredParts.Of(shown, detector, 200000, out partsStep, out partsOutside);
                partsMs = watch.Elapsed.TotalMilliseconds;
                partsOf = shown;
            }
            if (partsOf != shown || parts == null) return;
            PanelStyle.Note($"{parts.Count} parts, in {partsMs:0} ms" + (partsStep > 1 ? $"; every {partsStep}th cell along each axis sampled" : "; every cell") +
                            (partsOutside > 0 ? $"; {partsOutside:N0} samples in no part (outside the detector or in the world's air)" : "") + ".");
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("part", EditorStyles.miniBoldLabel, GUILayout.MinWidth(80));
                GUILayout.Label("mean", EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label("largest", EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label("integral", EditorStyles.miniBoldLabel, GUILayout.Width(80));
            }
            partsScroll = EditorGUILayout.BeginScrollView(partsScroll, GUILayout.Height(Mathf.Min(220f, 18f * parts.Count + 6f)));
            foreach (ScoredParts.Row row in parts)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent(row.Name, $"{row.Cells:N0} cells sampled, {row.Volume / 1e6:G3} m³. Click: pick the part out."), EditorStyles.label, GUILayout.MinWidth(80)))
                        DetectorLabels.Pick(detector, row.Subsystem, -1);
                    GUILayout.Label(row.Mean.ToString("G3"), EditorStyles.miniLabel, GUILayout.Width(70));
                    GUILayout.Label(row.Max.ToString("G3"), EditorStyles.miniLabel, GUILayout.Width(70));
                    GUILayout.Label(row.Integral.ToString("G3"), EditorStyles.miniLabel, GUILayout.Width(80));
                }
            EditorGUILayout.EndScrollView();
            PanelStyle.Note($"In {(string.IsNullOrEmpty(saved.Unit) ? "the map's unit" : saved.Unit)} {saved.Normalisation}; the integral times cm³.");
        }

        // ---- a slice and a profile, as plots -------------------------------------------------------
        private static readonly PlotPainter slicePainter = new PlotPainter { Statistics = false, LogZ = true };
        private static readonly PlotPainter profilePainter = new PlotPainter { Statistics = false, LogY = true };
        private static int slicePlane; // Cartesian: 0 x–y at z, 1 z–x at y, 2 z–y at x; cylindrical: 0 z–r (at φ)
        private static float slicePosition = 0.5f, profileAt = 0.5f;

        private static void SliceAndProfile(ScoredField f)
        {
            EditorGUILayout.Space(6);
            PanelStyle.Header("Slice and profile", "The map's cells on a plane through the grid, as a TH2 (COLZ), and along a line, as a TH1 — the plots ROOT would draw of it.");
            bool cyl = f.Grid == ScoredGrid.Cylindrical;
            string[] planes = cyl ? new[] { "z–r" } : new[] { "x–y (across the beam)", "z–x (along it, seen from above)", "z–y (along it, from the side)" };
            using (new EditorGUILayout.HorizontalScope())
            {
                slicePlane = Mathf.Clamp(EditorGUILayout.Popup(slicePlane, planes, GUILayout.MinWidth(0)), 0, planes.Length - 1);
                if (!cyl || f.N1 > 1) slicePosition = EditorGUILayout.Slider(slicePosition, 0f, 1f);
            }
            // the axes of the plane (a, b) and the one across it (c), as axis numbers 0, 1, 2
            int a = cyl ? 2 : slicePlane == 0 ? 0 : 2, b = cyl ? 0 : slicePlane == 0 ? 1 : slicePlane == 1 ? 0 : 1, c = 3 - a - b;
            double[][] edges = { f.Edges0, f.Edges1, f.Edges2 };
            int[] n = { f.N0, f.N1, f.N2 };
            int across = Mathf.Clamp((int)(slicePosition * n[c]), 0, n[c] - 1);
            string[] names = cyl ? new[] { "r", "φ", "z" } : new[] { "x", "y", "z" };
            string[] units = cyl ? new[] { "cm", "rad", "cm" } : new[] { "cm", "cm", "cm" };
            var slice = new Hist2D("slice", new Binning(n[a], edges[a][0], edges[a][n[a]]), new Binning(n[b], edges[b][0], edges[b][n[b]]))
            {
                Title = $"{f.Name} at {names[c]} = {0.5 * (edges[c][across] + edges[c][across + 1]):G4} {units[c]}",
                XLabel = $"{names[a]} [{units[a]}]", YLabel = $"{names[b]} [{units[b]}]",
            };
            int[] index = new int[3];
            index[c] = across;
            for (int i = 0; i < n[a]; i++)
                for (int j = 0; j < n[b]; j++)
                {
                    index[a] = i; index[b] = j;
                    float v = f.Values[f.Index(index[0], index[1], index[2])];
                    if (v > 0) slice.Fill(0.5 * (edges[a][i] + edges[a][i + 1]), 0.5 * (edges[b][j] + edges[b][j + 1]), v * f.Scale);
                }
            slicePainter.Draw(GUILayoutUtility.GetRect(100f, 230f, GUILayout.ExpandWidth(true)), slice);
            if (Mathf.Abs(f.N0 * f.N1 * f.N2) > 0 && !UniformAll(f)) PanelStyle.Note("The grid's bins are not uniform: drawn on uniform bins, each value at its cell's middle.");
            // the profile: along the plane's first axis, at a place along its second
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Profile along {names[a]}, at {names[b]}", GUILayout.ExpandWidth(false));
                profileAt = EditorGUILayout.Slider(profileAt, 0f, 1f);
            }
            int at = Mathf.Clamp((int)(profileAt * n[b]), 0, n[b] - 1);
            var profile = new Hist1D("profile", new Binning(n[a], edges[a][0], edges[a][n[a]]))
            {
                Title = $"{f.Name} along {names[a]}, at {names[b]} = {0.5 * (edges[b][at] + edges[b][at + 1]):G4} {units[b]}, {names[c]} = {0.5 * (edges[c][across] + edges[c][across + 1]):G4} {units[c]}",
                XLabel = $"{names[a]} [{units[a]}]", YLabel = string.IsNullOrEmpty(saved.Unit) ? "value" : saved.Unit,
            };
            index[b] = at;
            for (int i = 0; i < n[a]; i++) { index[a] = i; profile.Fill(0.5 * (edges[a][i] + edges[a][i + 1]), f.Values[f.Index(index[0], index[1], index[2])] * f.Scale); }
            profilePainter.Draw(GUILayoutUtility.GetRect(100f, 190f, GUILayout.ExpandWidth(true)), profile);
            using (new EditorGUILayout.HorizontalScope())
            {
                slicePainter.LogZ = GUILayout.Toggle(slicePainter.LogZ, " slice in log", GUILayout.Width(100));
                profilePainter.LogY = GUILayout.Toggle(profilePainter.LogY, " profile in log y", GUILayout.Width(120));
            }
        }

        private static bool UniformAll(ScoredField f)
        {
            foreach (double[] e in new[] { f.Edges0, f.Edges1, f.Edges2 })
            {
                double step = (e[e.Length - 1] - e[0]) / (e.Length - 1);
                for (int i = 1; i < e.Length; i++) if (Math.Abs(e[i] - e[0] - i * step) > 1e-6 * Math.Abs(step)) return false;
            }
            return true;
        }

        private static void ColourBar(ScoredField shown)
        {
            Rect bar = GUILayoutUtility.GetRect(100f, 14f, GUILayout.ExpandWidth(true));
            bar.xMin += 4; bar.xMax -= 4;
            if (UnityEngine.Event.current.type == EventType.Repaint) GUI.DrawTexture(bar, RootPalette.Ramp, ScaleMode.StretchToFill);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{saved.Look.Low:G3}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label((saved.Look.Log ? "log  " : "") + (string.IsNullOrEmpty(saved.Unit) ? "" : saved.Unit + " ") + saved.Normalisation, EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{saved.Look.High:G3}", EditorStyles.miniLabel);
            }
        }

        // The cell under the Scene view's pointer: the detector picked there (through the cuts), its point
        // looked up in the map. Also written beside the pointer.
        private static void Probe(SceneView view)
        {
            ScoredField f = ScoredMaps.Shown;
            if (f == null) { ProbeValue = double.NaN; return; }
            UnityEngine.Event e = UnityEngine.Event.current;
            if (e.type == EventType.MouseMove)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                if (DetectorSceneInput.TryPick(view.camera, ray, out Vector3 _, out DetectorRenderer met, out DetectorRenderer.Hit hit))
                {
                    ProbePoint = hit.Point;
                    ProbeValue = f.ValueAt(hit.Point);
                    ProbeError = f.ErrorAt(hit.Point);
                    ProbePart = met != null && hit.Subsystem >= 0 && hit.Subsystem < met.Subsystems.Count ? met.Subsystems[hit.Subsystem].Name : null;
                }
                else ProbeValue = double.NaN;
                view.Repaint();
            }
            if (e.type == EventType.Repaint && !double.IsNaN(ProbeValue))
            {
                Handles.BeginGUI();
                var text = new GUIContent($"{ProbeValue:G4} {saved?.Unit}" + (double.IsNaN(ProbeError) ? "" : $" ± {100 * ProbeError:0.#} %"));
                Vector2 size = EditorStyles.helpBox.CalcSize(text);
                GUI.Label(new Rect(e.mousePosition.x + 16, e.mousePosition.y + 12, size.x + 4, size.y), text, EditorStyles.helpBox);
                Handles.EndGUI();
            }
        }
    }
}
