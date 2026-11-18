using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    public enum FieldSource
    {
        None = 0,
        Uniform = 1,
        Map = 2,
    }

    /// <summary>
    /// The magnetic field in use: none, a uniform one, or a map read from a file. One field is
    /// current; the particle gun bends tracks in it and the field's own display shows it.
    ///
    /// A geometry file carries no field, so this is chosen by the user and kept with their settings
    /// (never with the package): which kind, the file, a scale. A map is parsed once and then kept
    /// in binary beside the other caches, stamped with the file's size and date so that a changed
    /// file is read again.
    /// </summary>
    [InitializeOnLoad]
    public static class FieldTools
    {
        static FieldTools()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static ToolchainSettings.SavedField settings;
        private static IField current;
        private static GridField map;

        /// <summary>Raised when the field in use changed.</summary>
        public static event Action Changed;

        public static ToolchainSettings.SavedField Settings => settings ?? (settings = ToolchainSettings.Load().Field ?? new ToolchainSettings.SavedField());

        /// <summary>The map that was read, if the field is one and it could be read.</summary>
        public static GridField Map
        {
            get
            {
                _ = Base;
                return map;
            }
        }

        /// <summary>Why the map could not be used, or null.</summary>
        public static string Problem { get; private set; }

        /// <summary>How the map's layout was worked out and how long reading took; null from the cache.</summary>
        public static string LastRead { get; private set; }

        /// <summary>
        /// The field in use: <see cref="Base"/> and, when switched on, the magnets of the detector's
        /// description (<see cref="Magnets"/>). What tracks are followed through. Never null.
        /// </summary>
        public static IField Current
        {
            get
            {
                if (current != null) return current;
                IField chosen = Base;
                MagnetFields magnets = Settings.Magnets ? Magnets : null;
                List<GridField> further = Further;
                if ((magnets == null || magnets.Magnets.Count == 0) && further.Count == 0) return current = chosen;
                var parts = new List<IField>();
                if (!(chosen is NoField)) parts.Add(chosen);
                if (magnets != null) parts.AddRange(magnets.Magnets);
                parts.AddRange(further);
                return current = new SumOfFields(parts);
            }
        }

        private static IField baseField;
        private static List<GridField> further;

        /// <summary>The further maps switched on, read, placed and turned (<see cref="ToolchainSettings.SavedField.FurtherMaps"/>); what could not be read is said in <see cref="FurtherProblems"/>.</summary>
        public static List<GridField> Further
        {
            get
            {
                if (further != null) return further;
                further = new List<GridField>();
                FurtherProblems = new List<string>();
                if (Settings.FurtherMaps == null) Settings.FurtherMaps = new List<ToolchainSettings.FurtherMap>();
                foreach (ToolchainSettings.FurtherMap m in Settings.FurtherMaps)
                {
                    if (m == null || !m.On || string.IsNullOrEmpty(m.Path)) continue;
                    GridField read = LoadMap(m.Path, out string problem);
                    if (read == null) { FurtherProblems.Add(System.IO.Path.GetFileName(m.Path) + ": " + problem); continue; }
                    read.Origin = new Vec3(m.OriginCm[0], m.OriginCm[1], m.OriginCm[2]);
                    read.Turn = TurnOf(m.TurnDegrees);
                    read.Scale = m.Scale;
                    further.Add(read);
                }
                return further;
            }
        }

        public static List<string> FurtherProblems { get; private set; } = new List<string>();

        /// <summary>Degrees about x, then y, then z (each about the detector's own axes), as one turn.</summary>
        public static Rotation3 TurnOf(double[] degrees)
        {
            if (degrees == null || degrees.Length < 3) return Rotation3.Identity;
            Rotation3 x = Rotation3.About(new Vec3(1, 0, 0), degrees[0]), y = Rotation3.About(new Vec3(0, 1, 0), degrees[1]), z = Rotation3.About(new Vec3(0, 0, 1), degrees[2]);
            return Compose(z, Compose(y, x));
        }

        // a then b applied first: (a ∘ b)(v) = a(b(v)), as rows
        private static Rotation3 Compose(Rotation3 a, Rotation3 b)
        {
            Vec3 c0 = b.Apply(new Vec3(1, 0, 0)), c1 = b.Apply(new Vec3(0, 1, 0)), c2 = b.Apply(new Vec3(0, 0, 1));
            Vec3 d0 = a.Apply(c0), d1 = a.Apply(c1), d2 = a.Apply(c2);
            return new Rotation3(new Vec3(d0.X, d1.X, d2.X), new Vec3(d0.Y, d1.Y, d2.Y), new Vec3(d0.Z, d1.Z, d2.Z));
        }

        /// <summary>The field chosen — none, uniform, or a map — without the magnets: what the haze and isolines draw. Never null.</summary>
        public static IField Base
        {
            get
            {
                if (baseField != null) return baseField;
                ToolchainSettings.SavedField s = Settings;
                Problem = null;
                map = null;
                switch (s.Source)
                {
                    case FieldSource.Uniform:
                        baseField = s.Limited
                            ? new UniformField(new Vec3(0, 0, s.Tesla), s.RadiusCm, s.HalfLengthCm)
                            : new UniformField(new Vec3(0, 0, s.Tesla));
                        break;
                    case FieldSource.Map:
                        map = LoadMap(s.MapPath, out string problem);
                        Problem = problem;
                        if (map != null)
                        {
                            map.Scale = s.Scale;
                            baseField = map;
                        }
                        else baseField = NoField.Instance;
                        break;
                    default:
                        baseField = NoField.Instance;
                        break;
                }
                return baseField;
            }
        }

        private static MagnetFields magnetFields;
        private static string magnetsRead;

        /// <summary>The magnets of the detector's description (read from <see cref="ToolchainSettings.SavedField.MagnetsPath"/>), or null; why not, in <see cref="MagnetsProblem"/>.</summary>
        public static MagnetFields Magnets
        {
            get
            {
                string path = Settings.MagnetsPath;
                if (string.IsNullOrEmpty(path))
                {
                    // forgotten with the stamp, or the same file chosen again (a scene switched back to) is taken as read
                    MagnetsProblem = null;
                    magnetsRead = null;
                    return magnetFields = null;
                }
                string stamp = path + "|" + (File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0);
                if (stamp == magnetsRead) return magnetFields;
                magnetsRead = stamp;
                string problemRead = null;
                magnetFields = File.Exists(path) ? MagnetFields.Read(path, out problemRead) : null;
                MagnetsProblem = File.Exists(path) ? problemRead : "The fields file is no longer where it was: " + path;
                return magnetFields;
            }
        }

        public static string MagnetsProblem { get; private set; }

        /// <summary>Uses a fields file (dd4hep_fields.C's JSON) for the magnets, or none with null.</summary>
        public static void UseMagnets(string path, bool on = true)
        {
            Settings.MagnetsPath = path;
            Settings.Magnets = on && !string.IsNullOrEmpty(path);
            magnetsRead = null;
            Apply();
        }

        /// <summary>Call after changing <see cref="Settings"/>: the field is made anew, and the choice kept.</summary>
        public static void Apply()
        {
            current = null;
            baseField = null;
            further = null;
            ToolchainSettings all = ToolchainSettings.Load();
            all.Field = Settings;
            if (Settings.Source == FieldSource.Map && !string.IsNullOrEmpty(Settings.MapPath))
            {
                all.RecentFields.Remove(Settings.MapPath);
                all.RecentFields.Insert(0, Settings.MapPath);
                if (all.RecentFields.Count > 8) all.RecentFields.RemoveRange(8, all.RecentFields.Count - 8);
            }
            all.Save();
            _ = Current;
            shownField = null; // drawn anew
            VolumeOnDetector();
            Changed?.Invoke();
            SceneView.RepaintAll();
        }

        // ---- the field drawn in the scene ---------------------------------------------------------

        private static IField shownField;
        private static DetectorRenderer shownOn;
        private static double lastLook;

        /// <summary>
        /// Puts the field's volume on the detector that is shown (or takes it off, if the field is
        /// not to be drawn), and returns it. Nothing is rebuilt while the same field is on the same detector.
        /// </summary>
        public static FieldVolume VolumeOnDetector()
        {
            ToolchainSettings.SavedField s = Settings;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null || renderer.LastReport == null || renderer.LastReport.SolidsDrawn == 0) continue;
                FieldVolume volume = renderer.GetComponent<FieldVolume>();
                // Whether it is drawn is the volume's own switch: the field stays on the detector, so that
                // the panel over the game can show it even if it was hidden in the editor.
                bool wanted = s.Source != FieldSource.None && Base.MaxStrength > 0;
                if (!wanted)
                {
                    if (volume != null) UnityEngine.Object.DestroyImmediate(volume);
                    shownField = null;
                    return null;
                }
                if (volume == null)
                {
                    volume = renderer.gameObject.AddComponent<FieldVolume>();
                    volume.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
                    shownField = null;
                }
                if (!ReferenceEquals(shownField, Base) || shownOn != renderer || volume.Field == null)
                {
                    EnsurePalette();
                    volume.Show(Base, renderer.LastReport.DetectorMin, renderer.LastReport.DetectorMax);
                    shownField = Base;
                    shownOn = renderer;
                }
                MagnetsOn(renderer, volume);
                LinesOn(renderer, volume);
                // While playing, the panel over the game sets how the field looks: it is not set back from here.
                if (EditorApplication.isPlaying) return volume;
                // the volume draws the isolines and the haze: with neither, it is not drawn (the field lines are their own)
                bool volumeShown = s.Show && (s.Isolines || s.Look != (int)FieldLook.Isolines);
                if (volume.Visible != volumeShown) volume.Visible = volumeShown;
                if (!Mathf.Approximately(volume.Opacity, s.Opacity)) volume.Opacity = s.Opacity;
                FieldLook wantedLook = !s.Isolines && s.Look == (int)FieldLook.Both ? FieldLook.Haze : (FieldLook)s.Look;
                if (volume.Look != wantedLook) volume.Look = wantedLook;
                if (!Mathf.Approximately(volume.IsoStep, s.IsoStep)) volume.IsoStep = s.IsoStep;
                if (!Mathf.Approximately(volume.IsoWidth, s.IsoWidth)) volume.IsoWidth = s.IsoWidth;
                if (!Mathf.Approximately(volume.SliceWash, s.SliceWash)) volume.SliceWash = s.SliceWash;
                if ((int)volume.SlicePlane != s.SlicePlane) volume.SlicePlane = (FieldSlicePlane)s.SlicePlane;
                MagnetFieldDrawing drawing = renderer.GetComponent<MagnetFieldDrawing>();
                if (drawing != null)
                {
                    float magnetStep = s.Isolines ? s.IsoStep : 0f; // one switch for the map's isolines and the magnets'
                    if (!Mathf.Approximately(drawing.IsoStep, magnetStep)) drawing.IsoStep = magnetStep;
                    drawing.Refresh(); // shown as the field now is
                }
                return volume;
            }
            return null;
        }

        // What the field lines were last drawn for: drawn again only when that changes.
        private static IField linesOf;
        private static int linesCount;
        private static bool linesShown;

        /// <summary>The field lines on the detector, drawn when switched on (<see cref="ToolchainSettings.SavedField.FieldLines"/>).</summary>
        public static FieldLines LinesOn(DetectorRenderer renderer, FieldVolume volume)
        {
            FieldLines lines = renderer.GetComponent<FieldLines>();
            bool wanted = Settings.FieldLines && Settings.Show && Settings.Source != FieldSource.None;
            if (!wanted)
            {
                if (lines != null) UnityEngine.Object.DestroyImmediate(lines);
                linesOf = null;
                return null;
            }
            if (lines == null)
            {
                lines = renderer.gameObject.AddComponent<FieldLines>();
                lines.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
                linesOf = null;
            }
            IField field = Current;
            // The plane(s) the lines start in: the section's cut faces — the wedge's two edges, half-planes
            // through the axis, where an axisymmetric field's lines stay — or, with nothing cut about the
            // beam axis, the x–z plane. Drawn again when the wedge turns (it follows the camera).
            List<double> planes = LinePlanes(renderer, out Vec3 axisAt);
            string planesKey = string.Join(",", planes.ConvertAll(a => (Math.Round(a * 180 / Math.PI / 2) * 2).ToString()));
            if (ReferenceEquals(linesOf, field) && linesCount == Settings.FieldLineCount && linesPlanes == planesKey && lines.Lines > 0) return lines;
            var seeds = new List<Vec3>();
            Vec3 min = volume.BoxMin, max = volume.BoxMax;
            int n = Mathf.Clamp(Settings.FieldLineCount, 2, 200);
            double zMid = 0.5 * (min.Z + max.Z);
            double reach = System.Math.Max(System.Math.Max(System.Math.Abs(min.X), System.Math.Abs(max.X)), System.Math.Max(System.Math.Abs(min.Y), System.Math.Abs(max.Y)));
            if (planes.Count == 0)
                for (int i = 0; i < n; i++)
                {
                    double f = (i + 0.5) / n;
                    seeds.Add(new Vec3(min.X + f * (max.X - min.X), 0.5 * (min.Y + max.Y), zMid));
                }
            else
            {
                int each = Mathf.Max(2, n / planes.Count);
                foreach (double azimuth in planes)
                    for (int i = 0; i < each; i++)
                    {
                        double r = reach * (i + 0.5) / each;
                        seeds.Add(new Vec3(axisAt.X + r * Math.Cos(azimuth), axisAt.Y + r * Math.Sin(azimuth), zMid));
                    }
            }
            foreach (GridField map in Further)
            {
                double mapReach = map.Kind == FieldGridKind.Cylindrical ? map.Axes[0].Max : 0.5 * (map.Axes[0].Max - map.Axes[0].Min);
                for (int i = 0; i < Mathf.Max(2, n / 2); i++)
                {
                    double f = -1 + 2 * (i + 0.5) / Mathf.Max(2, n / 2);
                    Vec3 along = map.Turn.Apply(new Vec3(f * mapReach, 0, 0));
                    seeds.Add(map.Origin + along);
                    Extend(ref min, ref max, map);
                }
            }
            Vec3 margin = (max - min) * 0.05;
            lines.Show(field, seeds, min - margin, max + margin, volume.ScaleTop);
            linesOf = field;
            linesCount = Settings.FieldLineCount;
            linesPlanes = planesKey;
            return lines;
        }

        private static string linesPlanes = string.Empty;

        /// <summary>
        /// The azimuths (radians, detector frame) of the section's two cut faces, as the Scene view sees
        /// them, when a wedge is cut about the beam axis; none otherwise (the lines then start in the x–z
        /// plane). <paramref name="axisAt"/>: where the wedge's axis passes.
        /// </summary>
        public static List<double> LinePlanes(DetectorRenderer renderer, out Vec3 axisAt)
        {
            axisAt = Vec3.Zero;
            var planes = new List<double>();
            DetectorView view = renderer != null ? renderer.GetComponent<DetectorView>() : null;
            Camera camera = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
            if (view == null || camera == null || !view.isActiveAndEnabled) return planes;
            DetectorView.Cuts cuts = view.CutsFor(camera);
            if (cuts.Section.x < 0.5f || cuts.Section.x > 1.5f || Mathf.RoundToInt(cuts.Section.y) != 2) return planes;
            planes.Add(cuts.Section.z - cuts.Section.w);
            planes.Add(cuts.Section.z + cuts.Section.w);
            axisAt = new Vec3(cuts.SectionOrigin.x, cuts.SectionOrigin.y, cuts.SectionOrigin.z);
            return planes;
        }

        // A box taken out to hold a further map's own box, turned and placed.
        private static void Extend(ref Vec3 min, ref Vec3 max, GridField map)
        {
            double r = map.Kind == FieldGridKind.Cylindrical ? map.Axes[0].Max : System.Math.Max(System.Math.Abs(map.Axes[0].Min), System.Math.Abs(map.Axes[0].Max));
            double ylo = map.Kind == FieldGridKind.Cylindrical ? -r : map.Axes[1].Min, yhi = map.Kind == FieldGridKind.Cylindrical ? r : map.Axes[1].Max;
            GridAxis zAxis = map.Axes[map.Kind == FieldGridKind.Cylindrical ? 1 : 2];
            double xlo = map.Kind == FieldGridKind.Cylindrical ? -r : map.Axes[0].Min, xhi = map.Kind == FieldGridKind.Cylindrical ? r : map.Axes[0].Max;
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vec3((c & 1) == 0 ? xlo : xhi, (c & 2) == 0 ? ylo : yhi, (c & 4) == 0 ? zAxis.Min : zAxis.Max);
                Vec3 at = map.Origin + map.Turn.Apply(corner);
                min = new Vec3(System.Math.Min(min.X, at.X), System.Math.Min(min.Y, at.Y), System.Math.Min(min.Z, at.Z));
                max = new Vec3(System.Math.Max(max.X, at.X), System.Math.Max(max.Y, at.Y), System.Math.Max(max.Z, at.Z));
            }
        }

        /// <summary>
        /// Colours the magnets' fields beside the field's volume, on its colour bar, whenever a
        /// description with magnets is in use — fainter if they are not in the field tracks follow.
        /// </summary>
        private static void MagnetsOn(DetectorRenderer renderer, FieldVolume volume)
        {
            MagnetFields magnets = string.IsNullOrEmpty(Settings.MagnetsPath) ? null : Magnets;
            MagnetFieldDrawing drawing = renderer.GetComponent<MagnetFieldDrawing>();
            if (magnets == null || magnets.Magnets.Count == 0)
            {
                if (drawing != null) UnityEngine.Object.DestroyImmediate(drawing);
                return;
            }
            if (drawing == null)
            {
                drawing = renderer.gameObject.AddComponent<MagnetFieldDrawing>();
                drawing.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
            }
            float top = volume.ScaleTop;
            if (!ReferenceEquals(drawing.Magnets, magnets.Magnets) || !Mathf.Approximately(drawing.ScaleTop, top))
            {
                EnsurePalette();
                drawing.Show(magnets.Magnets, top);
            }
            float opacity = Settings.Magnets ? 0.6f : 0.25f;
            if (!Mathf.Approximately(drawing.Opacity, opacity)) drawing.Opacity = opacity;
            float step = Settings.Isolines ? Settings.IsoStep : 0f;
            if (!Mathf.Approximately(drawing.IsoStep, step)) drawing.IsoStep = step;
            drawing.Refresh();
        }

        /// <summary>Draws the field anew with the volume's current settings (what is left out decides the box that is walked).</summary>
        public static void Redraw()
        {
            FieldVolume volume = VolumeOnDetector();
            if (volume == null || shownOn == null) return;
            volume.Show(Base, shownOn.LastReport.DetectorMin, shownOn.LastReport.DetectorMax);
        }

        // A detector opened after the field was chosen, or after a restart: looked for now and then.
        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - lastLook < 0.5) return;
            lastLook = now;
            if (Settings.Source == FieldSource.None) return;
            VolumeOnDetector();
        }

        private const string PalettesKey = "RootView.Palettes";
        private static List<(string Name, Color[] Colours)> palettes;
        private static string defaultPalette = string.Empty, paletteRoot = string.Empty;

        /// <summary>ROOT's palettes, by name, as the installed ROOT has them (asked once per session of the editor); its default first.</summary>
        public static List<(string Name, Color[] Colours)> Palettes
        {
            get
            {
                if (palettes != null) return palettes;
                palettes = new List<(string, Color[])>();
                string kept = SessionState.GetString(PalettesKey, string.Empty);
                if (kept.Length == 0 && Toolchain.BridgeIsBuilt && Toolchain.BridgeCapabilities.Supports("style"))
                {
                    BridgeResult result = Toolchain.RunBridge("style");
                    if (result.Ok)
                    {
                        var all = new JObject
                        {
                            ["default"] = (result.Json["defaultPalette"] as JObject)?.Value<string>("name") ?? string.Empty,
                            ["root"] = result.Json.Value<string>("rootVersion") ?? string.Empty,
                            ["palettes"] = result.Json["palettes"] as JArray ?? new JArray(),
                        };
                        if (((JArray)all["palettes"]).Count == 0 && result.Json["defaultPalette"] is JObject only) ((JArray)all["palettes"]).Add(only);
                        kept = all.ToString(Newtonsoft.Json.Formatting.None);
                        SessionState.SetString(PalettesKey, kept);
                    }
                }
                if (kept.Length == 0) return palettes;
                JObject read = JObject.Parse(kept);
                defaultPalette = read.Value<string>("default") ?? string.Empty;
                paletteRoot = read.Value<string>("root") ?? string.Empty;
                foreach (JToken palette in (JArray)read["palettes"])
                {
                    var colours = new List<Color>();
                    foreach (JToken c in (JArray)palette["colors"]) colours.Add(new Color((float)c[0], (float)c[1], (float)c[2], 1f));
                    if (colours.Count >= 2) palettes.Add((palette.Value<string>("name"), colours.ToArray()));
                }
                palettes.Sort((x, y) => x.Name == defaultPalette ? -1 : y.Name == defaultPalette ? 1 : string.CompareOrdinal(x.Name, y.Name));
                return palettes;
            }
        }

        /// <summary>The palette chosen (<see cref="ToolchainSettings.SavedField.Palette"/>), or ROOT's default, made the one everything is coloured through.</summary>
        public static string EnsurePalette()
        {
            string wanted = string.IsNullOrEmpty(Settings.Palette) ? defaultPalette : Settings.Palette;
            if (RootPalette.Known && RootPalette.Name.StartsWith(wanted + " ") && wanted.Length > 0) return RootPalette.Name;
            List<(string Name, Color[] Colours)> all = Palettes;
            if (all.Count == 0) return RootPalette.Name;
            if (string.IsNullOrEmpty(wanted)) wanted = defaultPalette;
            int at = all.FindIndex(p => p.Name == wanted);
            if (at < 0) at = 0;
            RootPalette.Set($"{all[at].Name} (ROOT {paletteRoot})", all[at].Colours);
            return RootPalette.Name;
        }

        /// <summary>Colours everything drawn by a value through another of ROOT's palettes; kept with the field's settings.</summary>
        public static void UsePalette(string name)
        {
            Settings.Palette = name ?? string.Empty;
            EnsurePalette();
            Apply(); // the field, the magnets and the field lines coloured again
            ScoredMaps.Apply();
            SceneView.RepaintAll();
        }

        /// <summary>Keeps a change to how the field is drawn (not to which field it is): nothing is read or built again.</summary>
        public static void ApplyLook()
        {
            ToolchainSettings all = ToolchainSettings.Load();
            all.Field = Settings;
            all.Save();
            VolumeOnDetector();
            SceneView.RepaintAll();
        }

        public static void UseMap(string path, double scale = 1)
        {
            Settings.Source = FieldSource.Map;
            Settings.MapPath = path;
            Settings.Scale = scale;
            Apply();
        }

        public static void UseUniform(double tesla, bool limited = false, double radiusCm = 160, double halfLengthCm = 200)
        {
            Settings.Source = FieldSource.Uniform;
            Settings.Tesla = tesla;
            Settings.Limited = limited;
            Settings.RadiusCm = radiusCm;
            Settings.HalfLengthCm = halfLengthCm;
            Apply();
        }

        public static IReadOnlyList<string> Recent => ToolchainSettings.Load().RecentFields;

        private static string CacheDirectory => Path.Combine(Toolchain.VarDirectory, "cache", "fields");

        /// <summary>Reads a map, from its binary copy if the file has not changed since that was made.</summary>
        public static GridField LoadMap(string path, out string problem)
        {
            problem = null;
            LastRead = null;
            if (string.IsNullOrEmpty(path))
            {
                problem = "No field map file has been chosen.";
                return null;
            }
            if (!File.Exists(path))
            {
                problem = "The field map file is not there: " + path;
                return null;
            }
            try
            {
                var info = new FileInfo(path);
                string stamp = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
                // a quarter map is read with the files of the other quarters: any of them changing counts
                foreach (string quarter in FieldMapReader.QuadrantFiles(path))
                    if (quarter != null && quarter != path && File.Exists(quarter))
                    {
                        var other = new FileInfo(quarter);
                        stamp += $"|{other.Length}|{other.LastWriteTimeUtc.Ticks}";
                    }
                string cache = Path.Combine(CacheDirectory, Path.GetFileNameWithoutExtension(path) + ".rvf");
                GridField kept = FieldMapReader.LoadCache(cache, stamp);
                if (kept != null) return kept;
                GridField read = FieldMapReader.Read(path, out FieldMapFormat format, out FieldMapReport report);
                LastRead = $"{format.Reason}; {report.Rows:N0} rows in {report.Seconds:F2} s" +
                           (report.Missing > 0 ? $"; {report.Missing:N0} grid points without a value" : "") +
                           (report.Skipped > 0 ? $"; {report.Skipped:N0} lines not used" : "");
                FieldMapReader.SaveCache(cache, read, stamp);
                return read;
            }
            catch (Exception failure)
            {
                problem = "The field map could not be read: " + failure.Message;
                return null;
            }
        }

        /// <summary>The field at a few telling places, for a panel: the origin, along the axis, across the middle.</summary>
        public static string Summary()
        {
            IField field = Current;
            Vec3 origin = field.At(Vec3.Zero);
            return $"at the origin B = ({origin.X:F3}, {origin.Y:F3}, {origin.Z:F4}) T; " +
                   $"on the axis Bz = {field.At(new Vec3(0, 0, -200)).Z:F3} T at z = −2 m, {field.At(new Vec3(0, 0, 200)).Z:F3} T at +2 m; " +
                   $"at r = 2 m, z = 0: Bz = {field.At(new Vec3(200, 0, 0)).Z:F3} T";
        }
    }
}
