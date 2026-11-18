using System.Collections.Generic;
using RootView.Geometry;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The detector's geometry as a tree, as ROOT's browser and Geant4's scene tree show it: the
    /// world's daughters — the subsystems — and under each its volumes, as deep as the file goes.
    ///
    /// A subsystem can be hidden and shown, picked out (one click: it is highlighted in the scene
    /// and described in the Inspector) and gone to (two clicks). Any volume, however deep, shows
    /// what it is made of and how it is shaped. The search finds subsystems and volumes by name.
    ///
    /// The tree is read from the bundle as it is opened, one level at a time: a calorimeter's
    /// hundred thousand cells cost nothing until their parent is opened, and then only the first
    /// few hundred are listed.
    /// </summary>
    public sealed class GeometryWindow : EditorWindow
    {
        private const int RowsPerLevel = 150;

        private Vector2 scroll, detailScroll, materialScroll;
        [SerializeField] private int tab;
        [SerializeField] private int materialSort = 3;
        [SerializeField] private bool exportWithoutHidden = true;
        private string selectedMaterial;
        private string lastExport;
        private string search = string.Empty;
        private readonly HashSet<string> open = new HashSet<string>();
        private string selectedPath;
        private int selectedVolume = -1, selectedNode = -1;
        // rebuilt after every reload: a style kept through one keeps what an older version made of it
        [System.NonSerialized] private GUIStyle row, rowSelected, faint;
        private double lastClick;
        private string lastClicked;

        public const int GeometryTab = 0, FieldsTab = 1, ScoredTab = 2, StyleTab = 3;
        /// <summary>The Fields tab (it was called Magnets).</summary>
        public const int MagnetsTab = FieldsTab;
        [SerializeField] private int topTab;
        // The geometry file chosen at the top of the Geometry tab.
        [SerializeField] private string geometryFile;
        [SerializeField] private int visLevel = -1;
        private Vector2 scoredScroll;
        private Vector2 magnetsScroll;
        private FieldWindow field;
        private EventsWindow style; // hidden: its Style section, drawn in the Style tab
        private Vector2 styleScroll;

        // The Detectors window is now the ROOT window's Detector section (RootWindow); these open it there.
        public static void ShowWindow() => ShowWindow(GeometryTab);

        /// <summary>Opens the ROOT window where this tab's content now is (<see cref="GeometryTab"/>, <see cref="FieldsTab"/>, <see cref="ScoredTab"/>, <see cref="StyleTab"/>).</summary>
        public static void ShowWindow(int onTab)
        {
            if (onTab == StyleTab) RootWindow.Open(RootWindow.Section.Physics, RootWindow.StyleTab);
            else RootWindow.Open(RootWindow.Section.Detector, onTab == FieldsTab ? RootWindow.FieldsTab : onTab == ScoredTab ? RootWindow.ScoredTab : RootWindow.GeometryTab);
        }

        // A tab asked for a Detectors window that is a docked Sources tab: taken up at its next drawing.
        internal static int SourcesHosting = -1;

        private void OnEnable() => titleContent = new GUIContent("Detectors", "The detector: its geometry, its fields, the maps scored on it, and how events are drawn in it.");

        private static readonly GUIContent[] TopTabs =
        {
            new GUIContent("Geometry", "The geometry: the file shown, its parts and systems, the volume tree, materials, the changes made and the export."),
            new GUIContent("Fields", "The magnetic field: the map or uniform field, the magnets of the detector description, how the field is drawn, a probe."),
            new GUIContent("Scored maps", "Dose, fluence and the like scored on a grid over the detector (FLUKA USRBIN, Geant4 scoring, ROOT histograms), painted on its surfaces and cut faces."),
            new GUIContent("Style", "How particles are coloured and drawn: presets, rules, a Geant4 vis.mac, colour by a quantity, step markers."),
        };

        private void OnGUI() => DrawWindow(this);

        // the hidden windows whose sections the tabs draw are shared (RootWindow.HostedInstance): left as they are

        /// <summary>The whole window — tabs and the chosen tab — drawn into <paramref name="host"/> (this window, or a Sources tab that hosts it).</summary>
        public void DrawWindow(EditorWindow host)
        {
            if (host is SourcesWindow && SourcesHosting >= 0) { topTab = SourcesHosting; SourcesHosting = -1; }
            // what is drawn — the event, the field, the outreach look — fixed above the tabs, whichever is open
            DisplayBlock();
            topTab = PanelStyle.Tabs(Mathf.Clamp(topTab, 0, TopTabs.Length - 1), TopTabs);
            if (topTab == StyleTab)
            {
                if (style == null) style = RootWindow.HostedInstance<EventsWindow>();
                styleScroll = EditorGUILayout.BeginScrollView(styleScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
                style.StyleContent();
                EditorGUILayout.EndScrollView();
                return;
            }
            if (topTab == ScoredTab)
            {
                scoredScroll = EditorGUILayout.BeginScrollView(scoredScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
                ScoredMapsPanel.Draw();
                EditorGUILayout.EndScrollView();
                return;
            }
            if (topTab == FieldsTab)
            {
                if (field == null) field = RootWindow.HostedInstance<FieldWindow>();
                magnetsScroll = EditorGUILayout.BeginScrollView(magnetsScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
                // which field it is (what of it is drawn is the block above the tabs); the magnets
                // themselves are parts, listed with their fields under Geometry ▸ Parts
                string magnets = MagnetSystem(Shown);
                if (magnets != null)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(new GUIContent($"{magnets} and their fields ▸", "The parts with a field, each with what its field is: Geometry tab, Parts."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                        {
                            topTab = GeometryTab;
                            tab = 0;
                            systemTab = magnets;
                        }
                    }
                EditorGUILayout.Space(6);
                field.DrawContent(true, switchesDrawn: true);
                EditorGUILayout.EndScrollView();
            }
            else DrawContent(false);
        }

        private void OnInspectorUpdate() => Repaint();

        private static bool displayMoreOpen
        {
            get => SessionState.GetBool("RootView.Detectors.DisplayMore", false);
            set => SessionState.SetBool("RootView.Detectors.DisplayMore", value);
        }

        // What is drawn, fixed above the tabs as the Physics window's player is: the event's stages and
        // what of it is shown, the field, the outreach look; the rest folded under More.
        private static void DisplayBlock()
        {
            EditorGUILayout.Space(3);
            EventsWindow.StagesAndShow();
            FieldWindow.FieldRow();
            OutreachRow();
            CameraRow();
            bool open = EditorGUILayout.Foldout(displayMoreOpen, new GUIContent("More", "The tail behind particles, tracks seen through the detector, how hits are drawn, and where every hit of the event went."), true, PanelStyle.SubFoldout);
            if (open != displayMoreOpen) displayMoreOpen = open;
            if (open) EventsWindow.DrawingMore();
            EditorGUILayout.Space(2);
        }

        private static DetectorRenderer Shown
        {
            get
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null && renderer.Bundle != null && renderer.LastReport != null && renderer.LastReport.Loaded) return renderer;
                return null;
            }
        }


        /// <summary>The window's content; <paramref name="hosted"/> inside the Inspector, where the tree gets a height of its own.</summary>
        public void DrawContent(bool hosted) => DrawContent(hosted, false);

        /// <summary>As <see cref="DrawContent(bool)"/>; <paramref name="withFile"/>: the file line too when hosted (the ROOT Viewer's Detector section).</summary>
        public void DrawContent(bool hosted, bool withFile)
        {
            if (row == null)
            {
                // a long name is cut at its own space, never written over what stands beside it
                row = new GUIStyle(EditorStyles.label) { richText = false, padding = new RectOffset(2, 2, 1, 1), clipping = TextClipping.Clip };
                rowSelected = new GUIStyle(row) { fontStyle = FontStyle.Bold };
                faint = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, fixedHeight = 0 };
            }
            DetectorRenderer renderer = Shown;
            // Three groups, each a heading: the file, how the detector is displayed, its parts.
            if (!hosted || withFile)
            {
                PanelStyle.Group("File", "The geometry shown: a GDML file, or a ROOT file holding a TGeoManager.");
                FileBlock(renderer);
            }
            if (renderer == null)
            {
                EditorGUILayout.HelpBox("No geometry is open: choose its file above.", MessageType.Info);
                return;
            }
            DetectorBundle bundle = renderer.Bundle;
            DetectorRenderer.Report report = renderer.LastReport;

            DrawRest(renderer, bundle, report, hosted);
        }

        // The file shown, another to open (a recent one, or browsed for), the level of detail, close,
        // export — one line of buttons — and what is shown, in a line of figures.
        private void FileBlock(DetectorRenderer shown)
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            if (shown != null)
            {
                if (string.IsNullOrEmpty(geometryFile)) geometryFile = shown.Bundle.Source;
                if (visLevel < 0) visLevel = shown.VisLevel;
            }
            // the file: a choice among the recent ones, or another browsed for
            var paths = new List<string>();
            if (!string.IsNullOrEmpty(geometryFile)) paths.Add(geometryFile);
            foreach (string recent in settings.RecentGeometry)
                if (!paths.Contains(recent)) paths.Add(recent);
            var names = new List<GUIContent>();
            foreach (string path in paths) names.Add(new GUIContent(System.IO.Path.GetFileName(path) + (shown != null && path == shown.Bundle.Source ? "  (shown)" : ""), path));
            names.Add(new GUIContent("Another file…"));
            bool exists = !string.IsNullOrEmpty(geometryFile) && System.IO.File.Exists(geometryFile);
            bool compact = exists && System.IO.Path.GetExtension(geometryFile).ToLowerInvariant() == ".xml";
            bool same = shown != null && geometryFile == shown.Bundle.Source;
            using (new EditorGUILayout.HorizontalScope())
            {
                int at = paths.Count == 0 ? names.Count - 1 : 0;
                int picked = EditorGUILayout.Popup(at, names.ToArray(), GUILayout.MinWidth(120));
                if (picked != at)
                {
                    if (picked == names.Count - 1)
                    {
                        string start = exists ? System.IO.Path.GetDirectoryName(geometryFile) : string.Empty;
                        string chosen = EditorUtility.OpenFilePanelWithFilters("Detector geometry", start, new[] { "Detector geometry", "gdml,root,xml", "All files", "*" });
                        if (!string.IsNullOrEmpty(chosen)) geometryFile = chosen;
                        GUIUtility.ExitGUI();
                    }
                    else geometryFile = paths[picked];
                }
                bool levelChanged = shown != null && same && visLevel != shown.VisLevel;
                string open = shown == null || !same ? "Open" : levelChanged ? "Apply level" : "Reload";
                using (new EditorGUI.DisabledScope(!exists || compact || !Toolchain.BridgeIsBuilt))
                    if (GUILayout.Button(new GUIContent(open, shown != null && !same ? "Open this file in place of the one shown." : "Read the file again at the level of detail set."), GUILayout.ExpandWidth(false)))
                    {
                        DetectorImport.OpenWithProgress(geometryFile, visLevel);
                        GUIUtility.ExitGUI();
                    }
                using (new EditorGUI.DisabledScope(shown == null))
                {
                    if (GUILayout.Button(new GUIContent("Close", "Take the detector out of the scene."), GUILayout.ExpandWidth(false)))
                    {
                        DetectorImport.Close();
                        GUIUtility.ExitGUI();
                    }
                    if (GUILayout.Button(new GUIContent("Export…", "Write the geometry out through ROOT — GDML (what Geant4 reads), a ROOT file, or a ROOT macro — with the changes made here in it."), GUILayout.ExpandWidth(false)) && shown != null)
                        Export(shown, shown.Bundle, GeometryEdits.For(shown.Bundle.Source));
                }
            }
            visLevel = EditorGUILayout.IntSlider(new GUIContent("Detail level", "How many levels of the volume tree are drawn, as ROOT's SetVisLevel. Applied by Open / Apply level."), Mathf.Max(visLevel, 1), 1, 8);
            if (shown != null)
            {
                DetectorRenderer.Report report = shown.LastReport;
                int hidden = 0;
                foreach (DetectorRenderer.Subsystem part in shown.Subsystems)
                    if (part.Hidden) hidden++;
                PanelStyle.Note($"{shown.Subsystems.Count} parts" + (hidden > 0 ? $" ({hidden} hidden)" : "") + $" · {report.SolidsDrawn:N0} solids · {report.Triangles:N0} triangles · level {report.VisLevel} · ROOT {shown.Bundle.RootVersion}");
            }
            if (compact)
                EditorGUILayout.HelpBox("A DD4hep compact description (.xml) is not read: ROOT cannot open it without DD4hep. Convert it with DD4hep's own tools and open the TGeo (.root) or GDML export of it.", MessageType.Info);
            if (!Toolchain.BridgeIsBuilt)
                EditorGUILayout.HelpBox("The bridge to ROOT has not been built: ROOT > Toolchain > Build Bridge.", MessageType.Warning);
            else if (!string.IsNullOrEmpty(geometryFile) && !exists)
                EditorGUILayout.HelpBox("There is no file at that path: " + geometryFile, MessageType.Warning);
            if (!string.IsNullOrEmpty(lastExport)) PanelStyle.Note(lastExport);
        }

        /// <summary>
        /// The detector's systems, as its description classifies its parts — Trackers, Calorimeters,
        /// Magnets — each a switch showing those parts alone (together, if several); none chosen,
        /// every part. Drawn here, in the Physics window's Drawing block and on the overlay's Geometry line.
        /// </summary>
        public static void SystemsRow(DetectorRenderer renderer)
        {
            var systems = new GUIContent("Systems", "The systems the detector's parts are grouped into, each a switch; All switches every one on, or — when all are on — off: with none on, no part of the detector is drawn.\n\nWhich systems there are and what puts a part in one is data, not code: the package's rules use only what the detector's description says (type flags, sensitive detectors, where its fields are); yours, in UserSettings/RootView-detector-systems.json, add systems and rules by name. A part's Inspector can place it by hand.");
            float nameWidth = EditorGUIUtility.labelWidth > 0 ? EditorGUIUtility.labelWidth : 60;
            // The buttons at the width their words need, on as many lines as that takes: in a narrow
            // window they wrap under one another instead of being cut short ("racke", "prime").
            var buttons = new List<(GUIContent Content, bool On, bool Any, System.Action Clicked)>();
            bool all = DetectorKinds.AllShown;
            buttons.Add((new GUIContent("All", all ? "Every kind is drawn. Click to draw no part of the detector." : "Draw every kind of part."), all, true, () => DetectorKinds.ToggleAll(renderer)));
            foreach (string system in DetectorKinds.Tops)
            {
                string mine = system;
                int n = DetectorKinds.Count(renderer, system);
                if (n == 0) continue; // a system this detector has nothing of
                bool on = DetectorKinds.IsShown(system);
                string tip = $"{n} parts. " + (on ? "Drawn: click to hide them." : "Hidden: click to draw them.") + "\n\n" + DetectorKinds.Names(renderer, system)
                    + (system == DetectorKinds.Other ? "\n\nNo rule places these: the description says nothing of them. Right-click one in the tree below to put it in a system, or add a rule to UserSettings/RootView-detector-systems.json." : "");
                buttons.Add((new GUIContent($"{system} ({n})", tip), on, true, () => DetectorKinds.Toggle(renderer, mine)));
            }
            if (DetectorKinds.Problem != null) EditorGUILayout.HelpBox(DetectorKinds.Problem, MessageType.Warning);
            // the same row of switches as every other in RootView's windows
            var pills = new List<PanelStyle.Pill>();
            foreach (var button in buttons)
            {
                System.Action clicked = button.Clicked;
                pills.Add(new PanelStyle.Pill { Content = button.Content, On = button.On, Enabled = button.Any, Pressed = clicked });
            }
            PanelStyle.Pills(systems, pills);
        }

        private void DrawRest(DetectorRenderer renderer, DetectorBundle bundle, DetectorRenderer.Report report, bool hosted)
        {
            GeometryEdits edits = GeometryEdits.For(bundle.Source);
            int changes = edits.Materials.Count + edits.Remove.Count + edits.Moves.Count + edits.Turns.Count;
            // one strip: what is listed, and the search that narrows it
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                tab = GUILayout.Toolbar(tab, new[] { new GUIContent("Parts"), new GUIContent("Materials"), new GUIContent(changes == 0 ? "Changes" : $"Changes ({changes})") }, EditorStyles.toolbarButton, GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                search = GUILayout.TextField(search, EditorStyles.toolbarSearchField, GUILayout.Width(160));
            }
            string wanted = search.Trim();
            if (tab == 1)
            {
                Materials(bundle, edits, wanted, hosted);
                return;
            }
            if (tab == 2)
            {
                Changes(renderer, bundle, edits);
                return;
            }
            // One tab per system, as the rules group the parts (a sub-system under its system); Other
            // holds what no rule places, each with its system's button to put it in one.
            List<string> systemTabs = new List<string> { AllParts };
            foreach (string system in DetectorKinds.Tops)
                if (DetectorKinds.Count(renderer, system) > 0) systemTabs.Add(system);
            int shownTab = Mathf.Max(0, systemTabs.IndexOf(systemTab));
            var tabContents = new List<GUIContent>();
            foreach (string system in systemTabs)
                tabContents.Add(new GUIContent(system == AllParts ? $"All {renderer.Subsystems.Count}" : $"{system} {DetectorKinds.Count(renderer, system)}",
                    system == DetectorKinds.Other ? "Parts no rule places. Each row's system button puts it in one." : null));
            shownTab = PanelStyle.Segmented(shownTab, tabContents);
            systemTab = systemTabs[shownTab];
            SystemSwitches(renderer, systemTab, systemTabs);

            if (chosenParts.Count > 1)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent($"Put the {chosenParts.Count} chosen in ▾", "The system or sub-system the chosen parts belong to. The same as a right-click on one of them."), EditorStyles.miniPullDown, GUILayout.ExpandWidth(false)))
                        SystemMenu(renderer, new List<int>(chosenParts)).ShowAsContext();
                    if (GUILayout.Button("Choose none", EditorStyles.miniButton, GUILayout.ExpandWidth(false))) chosenParts.Clear();
                    GUILayout.FlexibleSpace();
                }

            var rows = new List<int>();
            float fieldWidth = 0; // the field column: as wide as its widest entry, none if no part here has a field
            for (int i = 0; i < renderer.Subsystems.Count; i++)
            {
                DetectorRenderer.Subsystem part = renderer.Subsystems[i];
                if (wanted.Length > 0 && part.Name.IndexOf(wanted, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (systemTab != AllParts && DetectorKinds.Top(DetectorKinds.SystemOf(renderer, i)) != systemTab) continue;
                rows.Add(i);
                string brief = DetectorKinds.FieldBrief(renderer, i, out _);
                // the field column only in a system's own tab (on All it would be dashes beside every tracker)
                if (brief != null && systemTab != AllParts) fieldWidth = Mathf.Max(fieldWidth, Mathf.Min(200f, faint.CalcSize(new GUIContent(brief)).x + 6f));
            }
            // titles over the columns of the rows below
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(38);
                GUILayout.Label("Part", EditorStyles.miniLabel, GUILayout.MinWidth(80));
                GUILayout.FlexibleSpace();
                if (fieldWidth > 0) GUILayout.Label("Field", EditorStyles.miniLabel, GUILayout.Width(fieldWidth));
                GUILayout.Label("System", EditorStyles.miniLabel, GUILayout.Width(110));
                GUILayout.Space(14); // the scrollbar
            }
            scroll = hosted ? EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(380)) : EditorGUILayout.BeginScrollView(scroll);
            foreach (int i in rows) SubsystemRow(renderer, bundle, i, renderer.Subsystems[i], fieldWidth);
            // fields the description defines that stand round no part: listed with the parts that have fields
            if (fieldWidth > 0 && wanted.Length == 0)
                foreach (Physics.MultipoleField m in DetectorKinds.FieldsWithoutPart(renderer))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(38);
                        GUILayout.Label(new GUIContent("(no part)", "A field of the description whose region no part of the geometry stands round: " + m.Description), EditorStyles.miniLabel, GUILayout.MinWidth(80));
                        GUILayout.FlexibleSpace();
                        GUILayout.Label(new GUIContent(m.Brief, m.Description), faint, GUILayout.Width(fieldWidth));
                        GUILayout.Space(110 + 4); // under the field column, beside where the system button would be
                    }
            if (rows.Count == 0) PanelStyle.Note(wanted.Length > 0 ? "No part of this system matches the search." : "No part here.");
            if (wanted.Length >= 3) Matches(bundle, wanted);
            EditorGUILayout.EndScrollView();
            // a click in the list that no row took lets go of the parts chosen, and of the one picked out
            Rect list = GUILayoutUtility.GetLastRect();
            UnityEngine.Event pressed = UnityEngine.Event.current;
            if (pressed.type == EventType.MouseDown && pressed.button == 0 && list.Contains(pressed.mousePosition) && (chosenParts.Count > 0 || renderer.Highlighted >= 0))
            {
                chosenParts.Clear();
                DetectorLabels.LetGo();
                pressed.Use();
                Repaint();
            }

            Details(renderer, bundle);
        }

        // One of the world's daughters: shown or hidden, picked out by a click, gone to by two.
        private void SubsystemRow(DetectorRenderer renderer, DetectorBundle bundle, int index, DetectorRenderer.Subsystem part, float fieldWidth)
        {
            string path = index.ToString();
            BundleVolume volume = bundle.Volumes[part.Volume];
            bool isOpen = open.Contains(path);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool visible = GUILayout.Toggle(!part.Hidden, new GUIContent(string.Empty, "Shown in the scene"), GUILayout.Width(16));
                if (visible == part.Hidden)
                {
                    renderer.SetSubsystemVisible(index, visible);
                    SceneView.RepaintAll();
                }
                bool nowOpen = volume.NodeCount > 0 ? GUILayout.Toggle(isOpen, GUIContent.none, EditorStyles.foldout, GUILayout.Width(14)) : isOpen;
                if (volume.NodeCount == 0) GUILayout.Space(18);
                if (nowOpen != isOpen)
                {
                    if (nowOpen) open.Add(path);
                    else open.Remove(path);
                }
                bool picked = renderer.Highlighted == index;
                using (new EditorGUI.DisabledScope(part.Hidden))
                    if (GUILayout.Button(new GUIContent(part.Name, part.Name + (part.Solids > 0 ? $" — {part.Solids:N0} solid" + (part.Solids == 1 ? "" : "s") : " — nothing drawn") + "\n\nClick: pick it out in the scene. Twice: go to it. ⌘ (Ctrl) + click adds it to those chosen, Shift + click a run of them."), picked || chosenParts.Contains(index) ? rowSelected : row, GUILayout.MinWidth(80)))
                    {
                        UnityEngine.Event click = UnityEngine.Event.current;
                        if (click.shift && anchorPart >= 0)
                        {
                            for (int k = Mathf.Min(anchorPart, index); k <= Mathf.Max(anchorPart, index); k++) chosenParts.Add(k);
                        }
                        else if (click.command || click.control)
                        {
                            if (!chosenParts.Remove(index)) chosenParts.Add(index);
                            anchorPart = index;
                        }
                        else
                        {
                            chosenParts.Clear();
                            chosenParts.Add(index);
                            anchorPart = index;
                        }
                        bool twice = lastClicked == path && EditorApplication.timeSinceStartup - lastClick < 0.4;
                        lastClicked = path;
                        lastClick = EditorApplication.timeSinceStartup;
                        Select(path, part.Volume, -1);
                        if (!part.Hidden)
                        {
                            DetectorLabels.Pick(renderer, index, -1);
                            if (twice && SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Frame(renderer.WorldBoundsOf(index), false);
                            SceneView.RepaintAll();
                        }
                    }
                GUILayout.FlexibleSpace();
                if (fieldWidth > 0)
                {
                    string brief = DetectorKinds.FieldBrief(renderer, index, out string whose);
                    Color was = GUI.contentColor;
                    if (brief == null) GUI.contentColor = new Color(was.r, was.g, was.b, 0.5f);
                    GUILayout.Label(new GUIContent(brief ?? "—", brief == null ? "No field attached: the description gives this part none at this setting, and the map is not strongest here." : whose), faint, GUILayout.Width(fieldWidth), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                    GUI.contentColor = was;
                }
                // The system it is in, as a button: choosing another puts it there (one line of the user's file)
                string system = DetectorKinds.SystemOf(renderer, index);
                string sub = system.Contains("/") && system.StartsWith(systemTab + "/") ? system.Substring(systemTab.Length + 1) : system;
                if (GUILayout.Button(new GUIContent(sub, "The system this part is in. Click to put it in another."), EditorStyles.miniPullDown, GUILayout.Width(110)))
                {
                    if (chosenParts.Count > 1 && chosenParts.Contains(index)) SystemMenu(renderer, new List<int>(chosenParts)).ShowAsContext();
                    else SystemMenu(renderer, part.Name, index).ShowAsContext();
                }
            }
            // Right-click: the system the part belongs to, chosen by hand (one line of the user's file)
            // — for every part chosen, if this is one of several.
            Rect whole = GUILayoutUtility.GetLastRect();
            UnityEngine.Event e = UnityEngine.Event.current;
            if (e.type == EventType.Repaint && chosenParts.Count > 1 && chosenParts.Contains(index))
                EditorGUI.DrawRect(whole, new Color(0.3f, 0.55f, 1f, 0.16f));
            if (e.type == EventType.ContextClick && whole.Contains(e.mousePosition))
            {
                if (chosenParts.Count > 1 && chosenParts.Contains(index)) SystemMenu(renderer, new List<int>(chosenParts)).ShowAsContext();
                else SystemMenu(renderer, part.Name, index).ShowAsContext();
                e.Use();
            }
            if (isOpen) Daughters(bundle, part.Volume, path, 1);
        }

        // The system whose parts are listed (by name: the rules decide which there are); All: every part.
        private const string AllParts = "";
        [SerializeField] private string systemTab = AllParts;

        // Whether the parts of the tab shown are drawn: the systems' switches, for that system alone.
        private static void SystemSwitches(DetectorRenderer renderer, string system, List<string> systems)
        {
            var pills = new List<PanelStyle.Pill>();
            if (system == AllParts)
            {
                // two plain actions, not a switch whose state has to be guessed
                pills.Add(PanelStyle.Pill.Switch("Show all", "Draw every part.", false, () => { DetectorKinds.ShowEvery(); renderer.ShowAllSubsystems(); DetectorKinds.Apply(renderer); SceneView.RepaintAll(); }));
                pills.Add(PanelStyle.Pill.Switch("Hide all", "Draw no part of the detector.", false, () => { DetectorKinds.Hidden.Clear(); foreach (string other in systems) if (other != AllParts) DetectorKinds.Hidden.Add(other); DetectorKinds.Apply(renderer); SceneView.RepaintAll(); }));
            }
            else
            {
                pills.Add(PanelStyle.Pill.Switch("Shown", DetectorKinds.IsShown(system) ? $"The {system} are drawn. Click to hide them." : $"The {system} are hidden. Click to draw them.", DetectorKinds.IsShown(system), () => DetectorKinds.Toggle(renderer, system)));
                pills.Add(PanelStyle.Pill.Switch("Only these", $"Draw the {system} alone; every other system hidden.", false, () =>
                {
                    DetectorKinds.Hidden.Clear();
                    foreach (string other in systems)
                        if (other != AllParts && other != system) DetectorKinds.Hidden.Add(other);
                    DetectorKinds.Apply(renderer);
                    SceneView.RepaintAll();
                }));
            }
            if (DetectorKinds.Problem != null) EditorGUILayout.HelpBox(DetectorKinds.Problem, MessageType.Warning);
            PanelStyle.Pills(new GUIContent("Show"), pills);
        }

        // The system the parts with a field are in (the first such part's), or null if none has one.
        private static string MagnetSystem(DetectorRenderer renderer)
        {
            if (renderer == null) return null;
            for (int i = 0; i < renderer.Subsystems.Count; i++)
                if (DetectorKinds.FieldBrief(renderer, i, out _) != null) return DetectorKinds.Top(DetectorKinds.SystemOf(renderer, i));
            return null;
        }

        // The parts chosen in the tree (⌘/Ctrl + click, Shift + click): what a right-click acts on.
        private readonly HashSet<int> chosenParts = new HashSet<int>();
        private int anchorPart = -1;

        /// <summary>
        /// The menu that puts a part in a system: every system and sub-system there is, a new one by
        /// name, or back to what the rules say. What is chosen is one line of the user's systems file.
        /// </summary>
        public static GenericMenu SystemMenu(DetectorRenderer renderer, string partName, int index) => SystemMenu(renderer, new List<int> { index });

        /// <summary>The same for several parts at once: what is chosen is chosen for each.</summary>
        public static GenericMenu SystemMenu(DetectorRenderer renderer, IReadOnlyList<int> parts)
        {
            var menu = new GenericMenu();
            var names = new List<string>();
            foreach (int index in parts)
                if (index >= 0 && index < renderer.Subsystems.Count) names.Add(renderer.Subsystems[index].Name);
            if (names.Count == 0) return menu;
            bool one = names.Count == 1;
            string now = one ? DetectorKinds.SystemOf(renderer, parts[0]) : null;
            bool anyByHand = false;
            foreach (string name in names) anyByHand |= DetectorKinds.ChosenFor(name) != null;
            menu.AddDisabledItem(new GUIContent(one ? names[0] + ":  " + now + (anyByHand ? "  (placed by hand)" : "  (by the rules)") : names.Count + " parts selected"));
            menu.AddSeparator(string.Empty);
            var those = new HashSet<int>(parts);
            menu.AddItem(new GUIContent(one ? "Show only this part" : "Show only these parts"), false, () =>
            {
                for (int i = 0; i < renderer.Subsystems.Count; i++) renderer.SetSubsystemVisible(i, those.Contains(i));
                SceneView.RepaintAll();
            });
            menu.AddItem(new GUIContent("Show every part"), false, () =>
            {
                DetectorKinds.ShowEvery();
                renderer.ShowAllSubsystems();
                SceneView.RepaintAll();
            });
            menu.AddSeparator(string.Empty);
            void Place(string system)
            {
                foreach (string name in names) DetectorKinds.Choose(name, system);
                DetectorKinds.Apply(renderer);
                SceneView.RepaintAll();
            }
            foreach (string system in DetectorKinds.Groups)
            {
                string mine = system;
                // A sub-system is listed under its system; the system itself as "(itself)" beside its sub-systems.
                bool hasSubs = false;
                foreach (string other in DetectorKinds.Groups) hasSubs |= other != system && DetectorKinds.Top(other) == system;
                string label = hasSubs ? system + "/(" + system + " itself)" : system;
                menu.AddItem(new GUIContent("Put in/" + label), now == system, () => Place(mine));
            }
            menu.AddSeparator("Put in/");
            menu.AddItem(new GUIContent("Put in/A new system or sub-system…"), false, () => NameSystemWindow.Ask(one ? names[0] : names.Count + " parts", now, Place));
            if (anyByHand) menu.AddItem(new GUIContent("Back to what the rules say"), false, () => Place(null));
            else menu.AddDisabledItem(new GUIContent("Back to what the rules say"));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Open my systems file"), false, () =>
            {
                if (!System.IO.File.Exists(DetectorKinds.UserPath)) DetectorKinds.Choose(names[0], DetectorKinds.ChosenFor(names[0])); // makes the file
                EditorUtility.OpenWithDefaultApp(DetectorKinds.UserPath);
            });
            return menu;
        }

        // The volumes placed in a volume, each a row that opens onto its own.
        private void Daughters(DetectorBundle bundle, int volumeIndex, string path, int depth)
        {
            BundleVolume volume = bundle.Volumes[volumeIndex];
            int listed = Mathf.Min((int)volume.NodeCount, RowsPerLevel);
            for (int k = 0; k < listed; k++)
            {
                int nodeIndex = (int)volume.FirstNode + k;
                BundleNode node = bundle.Nodes[nodeIndex];
                BundleVolume daughter = bundle.Volumes[node.Volume];
                string here = path + "/" + k;
                bool isOpen = open.Contains(here);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(20 + 14 * depth);
                    if (daughter.NodeCount > 0)
                    {
                        bool nowOpen = GUILayout.Toggle(isOpen, GUIContent.none, EditorStyles.foldout, GUILayout.Width(14));
                        if (nowOpen != isOpen)
                        {
                            if (nowOpen) open.Add(here);
                            else open.Remove(here);
                        }
                    }
                    else GUILayout.Space(18);
                    Swatch(daughter.Rgba);
                    if (GUILayout.Button(bundle.Name(node.Name), selectedPath == here ? rowSelected : row, GUILayout.MinWidth(100))) Select(here, (int)node.Volume, nodeIndex);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(What(bundle, daughter), faint, GUILayout.Width(170));
                }
                if (isOpen) Daughters(bundle, (int)node.Volume, here, depth + 1);
            }
            if (volume.NodeCount > listed)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(38 + 14 * depth);
                    GUILayout.Label($"… and {volume.NodeCount - listed:N0} more of the {volume.NodeCount:N0} placed here", EditorStyles.miniLabel);
                }
        }

        // Volumes anywhere in the file whose name has the searched text.
        private void Matches(DetectorBundle bundle, string wanted)
        {
            int found = 0;
            var lines = new List<int>();
            for (int v = 0; v < bundle.Volumes.Length; v++)
            {
                if (bundle.Name(bundle.Volumes[v].Name).IndexOf(wanted, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                found++;
                if (lines.Count < 60) lines.Add(v);
            }
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(found == 0 ? $"No volume is named like '{wanted}'." : $"Volumes named like '{wanted}': {found:N0}" + (found > lines.Count ? $" (the first {lines.Count})" : ""), EditorStyles.miniBoldLabel);
            foreach (int v in lines)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(20);
                    Swatch(bundle.Volumes[v].Rgba);
                    string key = "volume:" + v;
                    if (GUILayout.Button(bundle.Name(bundle.Volumes[v].Name), selectedPath == key ? rowSelected : row, GUILayout.MinWidth(100))) Select(key, v, -1);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(What(bundle, bundle.Volumes[v]), faint, GUILayout.Width(170));
                }
        }

        private void Select(string path, int volume, int node)
        {
            selectedPath = path;
            selectedVolume = volume;
            selectedNode = node;
        }

        // Where to write the geometry, and writing it: with the changes, and without what is hidden if asked.
        private void Export(DetectorRenderer renderer, DetectorBundle bundle, GeometryEdits edits)
        {
            if (!System.IO.File.Exists(bundle.Source))
            {
                lastExport = "The geometry's own file is no longer where it was: " + bundle.Source;
                return;
            }
            string name = System.IO.Path.GetFileNameWithoutExtension(bundle.Source) + (edits.IsEmpty ? "" : "-changed");
            string output = EditorUtility.SaveFilePanel("Export the geometry", System.IO.Path.GetDirectoryName(bundle.Source), name, "gdml");
            if (string.IsNullOrEmpty(output)) return;
            List<string> hidden = exportWithoutHidden ? GeometryEdits.HiddenParts(renderer) : null;
            GeometryEdits.ExportResult done = edits.Export(bundle.Source, output, hidden);
            lastExport = "Export — " + done;
            if (!done.Ok) Debug.LogWarning("RootView: " + done);
        }

        // Every material of the geometry, as ROOT holds it: what it is made of, how dense, how
        // many volumes are of it. A click shows the rest; the headings sort.
        private void Materials(DetectorBundle bundle, GeometryEdits edits, string wanted, bool hosted)
        {
            List<MaterialInfo> all = edits.MaterialList(bundle.Source, out string problem);
            if (problem != null)
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
                return;
            }
            string[] headings = { "material", "g/cm³", "X₀ cm", "volumes", "made of (by mass)" };
            float[] widths = { 170, 62, 70, 58, 0 };
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                for (int c = 0; c < headings.Length; c++)
                {
                    bool pressed = widths[c] > 0
                        ? GUILayout.Button(headings[c] + (materialSort == c ? " ▼" : ""), EditorStyles.toolbarButton, GUILayout.Width(widths[c]))
                        : GUILayout.Button(headings[c], EditorStyles.toolbarButton, GUILayout.ExpandWidth(false));
                    if (pressed && c < 4) materialSort = c;
                }
            var shown = new List<MaterialInfo>();
            int unused = 0;
            foreach (MaterialInfo one in all)
            {
                if (one.Volumes == 0) unused++;
                if (wanted.Length == 0 || one.Name.IndexOf(wanted, System.StringComparison.OrdinalIgnoreCase) >= 0 || one.Composition.IndexOf(wanted, System.StringComparison.OrdinalIgnoreCase) >= 0) shown.Add(one);
            }
            int by = materialSort;
            shown.Sort((a, b) => by == 0 ? string.CompareOrdinal(a.Name, b.Name) : by == 1 ? b.Density.CompareTo(a.Density) : by == 2 ? a.RadiationLengthCm.CompareTo(b.RadiationLengthCm) : b.Volumes != a.Volumes ? b.Volumes.CompareTo(a.Volumes) : string.CompareOrdinal(a.Name, b.Name));
            materialScroll = hosted ? EditorGUILayout.BeginScrollView(materialScroll, GUILayout.Height(320)) : EditorGUILayout.BeginScrollView(materialScroll);
            foreach (MaterialInfo one in shown)
            {
                Rect line = EditorGUILayout.GetControlRect(false, 17f);
                if (selectedMaterial == one.Name) EditorGUI.DrawRect(line, new Color(0.24f, 0.49f, 0.9f, 0.35f));
                Color was = GUI.color;
                if (one.Volumes == 0) GUI.color = new Color(1f, 1f, 1f, 0.5f);
                float x = line.x;
                string[] cells = { one.Name, one.Density.ToString("G4"), one.RadiationLengthCm.ToString("G4"), one.Volumes.ToString(), one.Composition };
                for (int c = 0; c < cells.Length; c++)
                {
                    float width = widths[c] > 0 ? widths[c] : Mathf.Max(60f, line.xMax - x);
                    GUI.Label(new Rect(x + 2, line.y, width - 4, line.height), cells[c], c == 0 || c == 4 ? EditorStyles.label : faint);
                    x += width;
                }
                GUI.color = was;
                if (Event.current.type == EventType.MouseDown && line.Contains(Event.current.mousePosition))
                {
                    selectedMaterial = selectedMaterial == one.Name ? null : one.Name;
                    Event.current.Use();
                    Repaint();
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField($"{all.Count} materials, {all.Count - unused} used by a volume" + (wanted.Length > 0 ? $"; {shown.Count} match '{wanted}'" : "") + ". Asked of ROOT; lengths in cm.", EditorStyles.miniLabel);

            MaterialInfo picked = all.Find(m => m.Name == selectedMaterial);
            if (picked == null) return;
            detailScroll = EditorGUILayout.BeginScrollView(detailScroll, EditorStyles.helpBox, GUILayout.Height(132));
            EditorGUILayout.LabelField(picked.Name, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Density, state", $"{picked.Density:G5} g/cm³, {picked.State}" + (picked.TemperatureK > 0 ? $", {picked.TemperatureK:G4} K" : ""));
            EditorGUILayout.LabelField("Effective Z, A", $"{picked.Z:G4}, {picked.A:G4};  X₀ = {picked.RadiationLengthCm:G4} cm ({picked.RadiationLengthCm * picked.Density:G4} g/cm²), λ = {picked.InteractionLengthCm:G4} cm");
            var elements = new List<string>();
            foreach ((string element, double z, double a, double fraction) in picked.Elements) elements.Add($"{element} (Z {z:G3}, A {a:G5}) {100 * fraction:0.###} %");
            EditorGUILayout.LabelField("Made of, by mass: " + string.Join(";  ", elements), EditorStyles.wordWrappedMiniLabel);
            // The volumes made of it, from what is loaded.
            var of = new List<string>();
            int more = 0;
            foreach (BundleVolume volume in bundle.Volumes)
            {
                if (volume.Material < 0 || volume.Material >= bundle.Materials.Length || bundle.Name(bundle.Materials[volume.Material].Name) != picked.Name) continue;
                if (of.Count < 30) of.Add(bundle.Name(volume.Name));
                else more++;
            }
            EditorGUILayout.LabelField($"Volumes ({picked.Volumes}): " + (of.Count == 0 ? "none" : string.Join(", ", of) + (more > 0 ? $", … and {more} more" : "")), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        // What has been changed, and keeping it: the changes are a file of their own.
        private void Changes(DetectorRenderer renderer, DetectorBundle bundle, GeometryEdits edits)
        {
            EditorGUILayout.HelpBox("The geometry's own file is never changed. What is changed here is kept beside it, as a small file of its own, and goes into whatever is exported: a GDML file for Geant4, a ROOT file.", MessageType.None);
            if (edits.Materials.Count == 0) EditorGUILayout.LabelField("Materials", "none changed. Pick a volume in the tree and choose another material for it.", EditorStyles.wordWrappedMiniLabel);
            string revert = null;
            foreach (KeyValuePair<string, string> change in edits.Materials)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label($"{change.Key}  →  {change.Value}");
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(new GUIContent("Revert", "As in the file again."), EditorStyles.miniButton, GUILayout.Width(52))) revert = change.Key;
                }
            if (revert != null)
            {
                edits.Materials.Remove(revert);
                edits.Keep(bundle.Source);
            }
            if (edits.Moves.Count == 0 && edits.Turns.Count == 0) EditorGUILayout.LabelField("Moved", "nothing moved or turned. Select a part (click it, or in the Hierarchy) and use the move or rotate tool.", EditorStyles.wordWrappedMiniLabel);
            string back = null;
            foreach (KeyValuePair<string, double[]> move in edits.Moves)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label($"{move.Key}  moved by ({move.Value[0]:F2}, {move.Value[1]:F2}, {move.Value[2]:F2}) cm");
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(new GUIContent("Revert", "Back where the file puts it."), EditorStyles.miniButton, GUILayout.Width(52))) back = move.Key;
                }
            foreach (KeyValuePair<string, double[]> turn in edits.Turns)
                using (new EditorGUILayout.HorizontalScope())
                {
                    Vector3 angles = DetectorFrame.Rotation(RootView.Physics.Rotation3.FromArray(turn.Value)).eulerAngles;
                    GUILayout.Label($"{turn.Key}  turned ({angles.x:F1}°, {angles.y:F1}°, {angles.z:F1}°)");
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(new GUIContent("Revert", "Back where the file puts it."), EditorStyles.miniButton, GUILayout.Width(52))) back = turn.Key;
                }
            if (back != null)
                for (int i = 0; i < renderer.Subsystems.Count; i++)
                    if (renderer.Subsystems[i].Name == back)
                    {
                        renderer.SetSubsystemTurned(i, RootView.Physics.Rotation3.Identity, false);
                        renderer.SetSubsystemMoved(i, RootView.Physics.Vec3.Zero);
                    }
            List<string> hidden = GeometryEdits.HiddenParts(renderer);
            exportWithoutHidden = EditorGUILayout.ToggleLeft(new GUIContent($"Export without the hidden parts ({hidden.Count} now)", "What is hidden in the scene is left out of the exported geometry: what you see is what is written."), exportWithoutHidden);
            if (exportWithoutHidden && hidden.Count > 0) EditorGUILayout.LabelField(string.Join(", ", hidden), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(edits.IsEmpty))
                    if (GUILayout.Button(new GUIContent("Save changes as…", "The changes as a file of their own, to keep or to hand on."), GUILayout.Width(130)))
                    {
                        string path = EditorUtility.SaveFilePanel("Save the geometry's changes", Toolchain.VarDirectory, System.IO.Path.GetFileNameWithoutExtension(bundle.Source) + ".edits", "json");
                        if (!string.IsNullOrEmpty(path)) edits.Save(path);
                    }
                if (GUILayout.Button(new GUIContent("Load changes…", "Replace the changes with those in a file."), GUILayout.Width(110)))
                {
                    string path = EditorUtility.OpenFilePanel("Load changes for this geometry", Toolchain.VarDirectory, "json");
                    if (!string.IsNullOrEmpty(path) && !GeometryEdits.Import(bundle.Source, path)) lastExport = "That file holds no changes that could be read.";
                }
                using (new EditorGUI.DisabledScope(edits.IsEmpty))
                    if (GUILayout.Button(new GUIContent("Revert all", "The geometry as in its file."), GUILayout.Width(80)))
                    {
                        edits.Materials.Clear();
                        edits.Remove.Clear();
                        for (int i = 0; i < renderer.Subsystems.Count; i++)
                        {
                            if (!renderer.Subsystems[i].Turned.IsIdentity) renderer.SetSubsystemTurned(i, RootView.Physics.Rotation3.Identity, false);
                            if (renderer.Subsystems[i].Moved.SqrMagnitude > 0) renderer.SetSubsystemMoved(i, RootView.Physics.Vec3.Zero, false);
                        }
                        edits.Moves.Clear();
                        edits.Turns.Clear();
                        edits.Keep(bundle.Source);
                    }
            }
            EditorGUILayout.LabelField("Kept in " + GeometryEdits.PathFor(bundle.Source), EditorStyles.wordWrappedMiniLabel);
        }

        private static string What(DetectorBundle bundle, BundleVolume volume)
        {
            string shape = volume.Shape >= 0 && volume.Shape < bundle.Shapes.Length ? bundle.Name(bundle.Shapes[volume.Shape].ClassName).Replace("TGeo", string.Empty) : "assembly";
            string material = volume.Material >= 0 && volume.Material < bundle.Materials.Length ? bundle.Name(bundle.Materials[volume.Material].Name) : string.Empty;
            return material.Length > 0 ? $"{shape} · {material}" : shape;
        }

        private static Color ColourOf(uint rgba) =>
            new Color32((byte)(rgba & 0xFF), (byte)((rgba >> 8) & 0xFF), (byte)((rgba >> 16) & 0xFF), (byte)((rgba >> 24) & 0xFF));

        private static void Swatch(uint rgba)
        {
            Rect area = GUILayoutUtility.GetRect(10, 10, GUILayout.Width(10), GUILayout.Height(10));
            area.y += 4;
            Color colour = ColourOf(rgba);
            EditorGUI.DrawRect(area, new Color(colour.r, colour.g, colour.b, 1f));
        }

        // What the selected volume is: its solid, what it is made of, what is placed in it.
        private void Details(DetectorRenderer renderer, DetectorBundle bundle)
        {
            if (selectedVolume < 0 || selectedVolume >= bundle.Volumes.Length) return;
            BundleVolume volume = bundle.Volumes[selectedVolume];
            EditorGUILayout.Space(2);
            detailScroll = EditorGUILayout.BeginScrollView(detailScroll, EditorStyles.helpBox, GUILayout.Height(132));
            string name = bundle.Name(volume.Name);
            if (selectedNode >= 0 && selectedNode < bundle.Nodes.Length)
            {
                BundleNode node = bundle.Nodes[selectedNode];
                EditorGUILayout.LabelField("Placed as", $"{bundle.Name(node.Name)}  (copy {node.CopyNumber}) at ({node.Tx:G5}, {node.Ty:G5}, {node.Tz:G5}) cm in its mother");
            }
            EditorGUILayout.LabelField("Volume", name);
            if (volume.Shape >= 0 && volume.Shape < bundle.Shapes.Length)
            {
                BundleShape shape = bundle.Shapes[volume.Shape];
                EditorGUILayout.LabelField("Solid", $"{bundle.Name(shape.ClassName)}  “{bundle.Name(shape.Name)}”, {shape.IndexCount / 3:N0} triangles; " +
                                                    $"{shape.MaxX - shape.MinX:G4} × {shape.MaxY - shape.MinY:G4} × {shape.MaxZ - shape.MinZ:G4} cm");
            }
            else EditorGUILayout.LabelField("Solid", "none: an assembly, a grouping of what is placed in it");
            if (volume.Material >= 0 && volume.Material < bundle.Materials.Length)
            {
                BundleMaterial material = bundle.Materials[volume.Material];
                EditorGUILayout.LabelField("Material", $"{bundle.Name(material.Name)}: {material.Density:G4} g/cm³, Z = {material.Z:G4}, A = {material.A:G4}; " +
                                                       $"X₀ = {material.RadiationLength:G4} cm, λ = {material.InteractionLength:G4} cm");
                // Given another material: a change kept apart from the file, and in whatever is exported.
                GeometryEdits edits = GeometryEdits.For(bundle.Source);
                List<MaterialInfo> all = edits.MaterialList(bundle.Source, out string problem);
                if (all.Count > 0)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        edits.Materials.TryGetValue(name, out string given);
                        var names = new List<string> { "as in the file: " + bundle.Name(material.Name) };
                        foreach (MaterialInfo one in all) names.Add(one.Name);
                        int at = given != null ? Mathf.Max(0, names.IndexOf(given)) : 0;
                        int chosen = EditorGUILayout.Popup(new GUIContent("Changed to", "Give every volume of this name another of the geometry's materials. The file is not touched: the change is kept beside it and goes into what is exported."), at, names.ToArray());
                        if (chosen != at)
                        {
                            if (chosen == 0) edits.Materials.Remove(name);
                            else edits.Materials[name] = names[chosen];
                            edits.Keep(bundle.Source);
                        }
                    }
                else if (problem != null) EditorGUILayout.LabelField(" ", problem, EditorStyles.wordWrappedMiniLabel);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("Colour");
                Swatch(volume.Rgba);
                Color colour = ColourOf(volume.Rgba);
                GUILayout.Label($"opacity {colour.a:F2}" + (volume.RootColor != 0 ? $", ROOT colour {volume.RootColor}" : ""), EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.LabelField("Holds", volume.NodeCount == 0 ? "nothing placed in it" : $"{volume.NodeCount:N0} placed in it");
            EditorGUILayout.EndScrollView();
        }

        // The Scene view's camera: held to orbiting the detector or Unity's own, about which axis, and
        // which of the detector's cameras it looks through. (The same as the overlay's Orbit line and
        // the Scene view toolbar's camera menu.)
        public static void CameraRow(string label = "Camera")
        {
            bool orbit = OrbitCamera.Locked;
            int axis = OrbitCamera.Axis;
            SceneView view = SceneView.lastActiveSceneView;
            string looking = ExtraViews.Showing(view);
            var pills = new List<PanelStyle.Pill>
            {
                PanelStyle.Pill.Switch("Orbit", "While the detector is selected, hold the Scene view's camera to orbiting it: a drag turns the view round it (the left button with any tool, the right too) and Alt (Option) + drag slides it. It goes round the part selected; clicking that part again, or double clicking the detector, selects the whole detector and goes round the interaction point. Nothing selected, or off: Unity's own camera.",
                    orbit, () => { OrbitCamera.Locked = !orbit; SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch("Free", "Orbit freely about the point it goes round.", orbit && axis < 0, () => { OrbitCamera.Axis = -1; SceneView.RepaintAll(); }, orbit),
            };
            for (int a = 0; a < 3; a++)
            {
                int mine = a;
                pills.Add(PanelStyle.Pill.Switch("XYZ".Substring(a, 1), $"Orbit about the detector's {"xyz"[a]} axis only, through the point it goes round.", orbit && axis == mine, () => { OrbitCamera.Axis = axis == mine ? -1 : mine; SceneView.RepaintAll(); }, orbit));
            }
            pills.Add(PanelStyle.Pill.Switch("Centre", "Look at the point the orbit goes round again: " + OrbitCamera.CentreName + ".", false, () => OrbitCamera.CentreOnInteractionPoint(SceneView.lastActiveSceneView))); // a button: never lit
            pills.Add(PanelStyle.Pill.MenuButton("View: " + looking, "Look through one of the detector's cameras (End, Side, Top, far forward and backward, each cutting its own half away), or back to the view as it was (Main).", ()
                => ExtraViews.CamerasMenu(SceneView.lastActiveSceneView).ShowAsContext()));
            PanelStyle.Pills(new GUIContent(label, "The Scene view's camera: orbiting the detector or Unity's own, and which of the detector's cameras it looks through."), pills);
            if (orbit && !OrbitCamera.Orbiting) PanelStyle.Note("Select the detector or a part of it to orbit it; until then the camera is Unity's own.");
            else if (orbit) PanelStyle.Note("Turning round " + OrbitCamera.CentreName + (axis < 0 ? ", freely" : ", about " + "xyz"[axis]) + ". A drag turns the view; Alt (Option) + drag slides it.");
        }

        /// <summary>The parts chosen in every Detectors window let go (a click on nothing in the Scene view).</summary>
        public static void ChooseNone()
        {
            foreach (GeometryWindow window in Resources.FindObjectsOfTypeAll<GeometryWindow>())
                if (window != null && window.chosenParts.Count > 0)
                {
                    window.chosenParts.Clear();
                    window.Repaint();
                }
        }

        // The outreach display: on, towers, cones, its settings.
        public static void OutreachRow(bool settingsButton = true)
        {
            OutreachDisplay display = OutreachTools.Current;
            bool on = display != null && display.On;
            OutreachLook look = display != null ? display.Look : null;
            OutreachLayer drawn = display != null ? display.GetComponent<OutreachLayer>() : null;
            bool towers = look != null && look.Towers, cones = look != null && look.Jets;
            var pills = new List<PanelStyle.Pill>
            {
                PanelStyle.Pill.Switch("On", "The events as experiments show them to the public: on black, the detector as glass, tracks in one colour, a logo and a caption. One stage at a time.", on, () => { OutreachTools.Switch(!on); SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch(on && drawn != null && towers ? $"Towers ({drawn.Towers})" : "Towers", "Calorimeter towers: the calorimeters' hits summed in cells of η and φ, pointing away from the vertex, as long as their energy.", on && towers, () => { look.Towers = !look.Towers; OutreachTools.Changed(display); SceneView.RepaintAll(); }, on && look != null),
                PanelStyle.Pill.Switch(on && drawn != null && cones ? $"Cones ({drawn.Jets})" : "Cones", "Jet cones from a simple cone finder on the stage shown — a picture, not an analysis.", on && cones, () => { look.Jets = !look.Jets; OutreachTools.Changed(display); SceneView.RepaintAll(); }, on && look != null),
                PanelStyle.Pill.Switch("Attract", "Attract mode: the simulated events kept, played one after another in a random order, in the outreach look with towers and cones, each in the time given, then the next. The view is left as it is. A pause, End or a choice of what happens at the end ends it; off, everything is as it was.",
                    AttractMode.On, () => { AttractMode.Switch(!AttractMode.On); SceneView.RepaintAll(); }, RootView.Physics.EventPlayer.Events.Count > 0),
            };
            // the look's settings in the Inspector (the ROOT window has them on a tab of its own)
            if (settingsButton)
                pills.Add(PanelStyle.Pill.MenuButton("Settings", "The outreach look: colours, logo, caption, towers and cones, in the Inspector.", () =>
                {
                    foreach (DetectorRenderer renderer in DetectorRenderer.All)
                        if (renderer != null) { DetectorViewPanel.Show(DetectorImport.ViewOf(renderer), ViewPanelKind.Outreach); break; }
                }));
            PanelStyle.Pills(new GUIContent("Outreach", "The public's view: the detector as glass, the event in one colour, towers, cones, a logo and a caption; attract mode plays the events in it by themselves."), pills);
            if (AttractMode.On)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(Mathf.Min(EditorGUIUtility.labelWidth, 110f));
                    GUILayout.Label("each event", GUILayout.ExpandWidth(false));
                    double seconds = EditorGUILayout.DoubleField(AttractMode.SecondsPerEvent, GUILayout.Width(44));
                    if (System.Math.Abs(seconds - AttractMode.SecondsPerEvent) > 1e-6 && seconds > 0) AttractMode.SecondsPerEvent = seconds;
                    GUILayout.Label("s", GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();
                }
        }
    }
}
