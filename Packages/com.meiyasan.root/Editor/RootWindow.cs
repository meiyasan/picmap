using System;
using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// RootView in one window, laid out as the Inspector lays out components: Player, Physics, Camera,
    /// Display, Detector, one under another. Each folds: folded, its header says in a line what it
    /// holds; unfolded, it shows its most used switches and, where it has more than one page, tabs.
    ///
    ///   Player   — the event shown, playing it; Fire, and the events kept
    ///   Physics  — where events come from (file, gun, generation, simulation) and the events kept again;
    ///              their particles and hits, the filter, the particle style
    ///   Camera   — orbiting, the detector's cameras; the section, the camera's cut, the exploded view, grids
    ///   Display  — what of the event is drawn (stages, tracks, hits), the field drawn, the outreach look
    ///   Detector — the geometry and its parts, which field, scored maps
    ///
    /// The plots are a window of their own (ROOT Plot). What each page draws is the code the separate
    /// windows had (Physics, Detectors, Field), hosted here unseen.
    /// </summary>
    public sealed class RootWindow : EditorWindow
    {
        public enum Section { Player, Camera, Display, Physics, Detector }

        public const int CameraSectionTab = 0, CameraCutTab = 1, ExplodedTab = 2, GridTab = 3;
        public const int DisplayEventTab = 0, DisplayFieldTab = 1, DisplayOutreachTab = 2;
        public const int SourceTab = 0, ParticlesTab = 1, HitsTab = 2, FilterTab = 3, StyleTab = 4;
        public const int GeometryTab = 0, FieldsTab = 1, ScoredTab = 2;

        // the order they are drawn in
        private static readonly Section[] Order = { Section.Player, Section.Physics, Section.Camera, Section.Display, Section.Detector };

        private static readonly string[] Titles = { "Player", "Camera", "Display", "Physics", "Detector" };

        private static readonly string[] Tips =
        {
            "The event shown and playing it; Fire for new events, and the events kept.",
            "The Scene view's camera — orbiting, the detector's cameras — and the ways the detector is opened: section, camera cut, exploded view; grids and background.",
            "What is drawn: the event's stages, tracks and hits, the magnetic field, the outreach look and attract mode.",
            "Where events come from — an event file, the particle gun, generation and simulation — and the events kept; the event's particles and hits, the filter, how particles are styled.",
            "The detector: its geometry and parts, which magnetic field, the maps scored on it.",
        };

        private static readonly GUIContent[][] Tabs =
        {
            null,
            new[]
            {
                new GUIContent("Section", "A wedge or a plane removed about an axis, following the camera or fixed."),
                new GUIContent("Camera cut", "Everything nearer than a plane in front of the camera removed."),
                new GUIContent("Exploded", "The subsystems moved apart along the beam."),
                new GUIContent("Grid", "The detector's grids, its cameras and the background."),
            },
            new[]
            {
                new GUIContent("Event", "The tail behind particles, tracks seen through the detector, how hits are drawn, and where every hit went."),
                new GUIContent("Field", "How the field drawn looks: isolines, wash, slice, opacity, field lines, palette, range."),
                new GUIContent("Outreach", "The outreach look: colours, logo, caption, towers and cones."),
            },
            new[]
            {
                new GUIContent("Source", "An event file, the particle gun, generation and simulation; the events kept."),
                new GUIContent("Particles", "The particles of the event shown."),
                new GUIContent("Hits", "The hits of the event shown, by collection."),
                new GUIContent("Filter", "What of the event is left out: charges, particles, ranges, a selection, collections."),
                new GUIContent("Style", "How particles are coloured and drawn: presets, rules, a Geant4 vis.mac."),
            },
            new[]
            {
                new GUIContent("Geometry", "The geometry file, its parts and systems, the volume tree, materials, changes and export."),
                new GUIContent("Fields", "Which magnetic field: none, uniform or a map, further maps, a probe."),
                new GUIContent("Scored maps", "Dose, fluence and the like scored on a grid over the detector."),
            },
        };

        [SerializeField] private int[] tabs = new int[5];
        [SerializeField] private Vector2 scroll;
        [NonSerialized] private Section? scrollTo;

        // the separate windows' code, hosted unseen
        [NonSerialized] private EventsWindow physics;
        [NonSerialized] private GeometryWindow detector;
        [NonSerialized] private FieldWindow field;

        private static GUIStyle headerTitle, headerSummary, body;

        [MenuItem("Window/ROOT/Viewer", priority = 3000)]
        public static void ShowWindow() => Open(Section.Player);

        /// <summary>Opens the window with a section unfolded (and on a tab, if one is given), scrolled to it.</summary>
        public static RootWindow Open(Section section, int onTab = -1)
        {
            bool existed = HasOpenInstances<RootWindow>();
            object dock = existed ? null : DockToJoin();
            var window = GetWindow<RootWindow>("ROOT Viewer", true);
            if (!existed) Join(window, dock);
            SetOpen(section, true);
            if (onTab >= 0) window.tabs[(int)section] = onTab;
            window.scrollTo = section;
            window.Show();
            window.Repaint();
            CloseReplacedWindows();
            return window;
        }

        private static readonly System.Reflection.FieldInfo ParentField = typeof(EditorWindow).GetField("m_Parent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        // Where the window goes the first time: beside a window it replaces that is still shown, else
        // beside the Inspector. (GetWindow's "dock next to" can find one of the hidden hosted windows
        // and leave this one floating.)
        private static object DockToJoin()
        {
            if (ParentField == null) return null;
            object inspectorDock = null;
            foreach (EditorWindow one in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (one == null) continue;
                object dock = ParentField.GetValue(one);
                if (dock == null) continue;
                if (one is EventsWindow || one is GeometryWindow || one is SourcesWindow) return dock;
                if (inspectorDock == null && one.GetType().Name == "InspectorWindow") inspectorDock = dock;
            }
            return inspectorDock;
        }

        private static void Join(EditorWindow window, object dock)
        {
            if (dock == null || ParentField == null) return;
            try
            {
                object mine = ParentField.GetValue(window);
                if (mine == null || ReferenceEquals(mine, dock)) return;
                var remove = mine.GetType().GetMethod("RemoveTab", new[] { typeof(EditorWindow), typeof(bool), typeof(bool) });
                var add = dock.GetType().GetMethod("AddTab", new[] { typeof(EditorWindow), typeof(bool) });
                if (remove == null || add == null) return;
                remove.Invoke(mine, new object[] { window, true, false });
                add.Invoke(dock, new object[] { window, true });
            }
            catch (Exception e)
            {
                Debug.LogWarning("RootView: the ROOT window could not join a dock and stays where it is: " + e.Message);
            }
        }

        /// <summary>The windows this one replaces, if any is still open (docked in a saved layout): closed.</summary>
        public static void CloseReplacedWindows()
        {
            var parent = ParentField;
            foreach (EditorWindow one in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (one == null) continue;
                if (!(one is EventsWindow || one is GeometryWindow || one is FieldWindow || one is EventBrowserWindow || one is SourcesWindow)) continue;
                // only those shown: the hidden ones are the pages hosted here and in the Inspector
                if (parent == null || parent.GetValue(one) == null) continue;
                one.Close();
            }
        }

        private static string OpenKey(Section section) => "RootView.Root.Open." + section;
        private static bool IsOpen(Section section) => EditorPrefs.GetBool(OpenKey(section), section == Section.Player);
        private static void SetOpen(Section section, bool open) => EditorPrefs.SetBool(OpenKey(section), open);

        private void OnEnable()
        {
            titleContent = new GUIContent("ROOT Viewer", "RootView: the player, the camera, what is drawn, physics and the detector.");
            wantsMouseMove = true; // the events table lights the row under the pointer
            if (tabs == null || tabs.Length != 5) tabs = new int[5];
        }

        // what the pages show moves with the clock and with work done elsewhere
        private void OnInspectorUpdate() => Repaint();

        private T Hosted<T>(ref T kept) where T : EditorWindow
        {
            if (kept == null) kept = HostedInstance<T>();
            return kept;
        }

        /// <summary>
        /// The one hidden instance of a window whose pages are drawn elsewhere (here, in the Inspector):
        /// the one already made, or a new one. Hidden instances outlive a script reload while the
        /// references to them do not; making one each time had them pile up.
        /// </summary>
        public static T HostedInstance<T>() where T : EditorWindow
        {
            T found = null;
            foreach (T one in Resources.FindObjectsOfTypeAll<T>())
            {
                if (one == null || (one.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave) continue;
                if (ParentField != null && ParentField.GetValue(one) != null) continue; // shown: not one of the hidden ones
                if (found == null) found = one;
                else DestroyImmediate(one); // a duplicate left by an earlier reload
            }
            if (found == null)
            {
                found = CreateInstance<T>();
                found.hideFlags = HideFlags.HideAndDontSave;
            }
            return found;
        }

        private void OnGUI()
        {
            if (headerTitle == null)
            {
                headerTitle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleLeft };
                headerSummary = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip };
                body = new GUIStyle { padding = new RectOffset(10, 8, 6, 10) };
            }
            if (EventPlayer.Playing || FireRun.Running || PodioTools.Reading) Repaint();
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            scroll.x = 0f; // up and down only: a line wider than a narrow window slid the whole window sideways
            // Held to the window's width, less the scroll bar: what is wider is cut at the edge, not scrolled to.
            // (A width of its own, not a largest one: one row too wide no longer widens every other row with it.)
            float room = Mathf.Max(100f, position.width - 14f);
            float labelWas = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(room * 0.42f, 96f, 170f); // a narrow window's fields keep some room
            EditorGUILayout.BeginVertical(GUILayout.Width(room));
            foreach (Section section in Order)
            {
                bool open = Header(section);
                if (!open) continue;
                EditorGUILayout.BeginVertical(body);
                try { Body(section); }
                finally { EditorGUILayout.EndVertical(); }
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndVertical();
            EditorGUIUtility.labelWidth = labelWas;
            EditorGUILayout.EndScrollView();
        }

        // A section's header, the width of the window: fold arrow, title, what it holds; a click folds it.
        private bool Header(Section section)
        {
            bool open = IsOpen(section);
            Rect bar = GUILayoutUtility.GetRect(0, 24, GUILayout.ExpandWidth(true));
            bar.xMin = 0;
            bar.xMax = position.width;
            UnityEngine.Event e = UnityEngine.Event.current;
            if (e.type == EventType.Repaint)
            {
                bool dark = EditorGUIUtility.isProSkin;
                EditorGUI.DrawRect(bar, dark ? new Color(0.24f, 0.24f, 0.24f) : new Color(0.80f, 0.80f, 0.80f));
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width, 1), dark ? new Color(0.10f, 0.10f, 0.10f) : new Color(0.60f, 0.60f, 0.60f));
                if (bar.Contains(e.mousePosition)) EditorGUI.DrawRect(bar, new Color(1f, 1f, 1f, dark ? 0.04f : 0.15f));
                EditorStyles.foldout.Draw(new Rect(bar.x + 6, bar.y + 4, 14, 16), GUIContent.none, false, false, open, false);
                if (scrollTo == section)
                {
                    scroll.y = bar.y;
                    scrollTo = null;
                    Repaint();
                }
            }
            var title = new GUIContent(Titles[(int)section], Tips[(int)section]);
            float titleWidth = headerTitle.CalcSize(title).x;
            GUI.Label(new Rect(bar.x + 22, bar.y, titleWidth + 4, bar.height), title, headerTitle);
            string summary = Summary(section);
            GUI.Label(new Rect(bar.x + 30 + titleWidth, bar.y, bar.width - titleWidth - 40, bar.height), new GUIContent(summary, summary), headerSummary);
            if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition))
            {
                SetOpen(section, !open);
                e.Use();
                Repaint();
            }
            // folded or unfolded from the next frame: this one's passes must all lay out the same
            return open;
        }

        // ---- what each section's header says while folded or not ------------------------------------

        private static string Summary(Section section)
        {
            switch (section)
            {
                case Section.Player:
                {
                    int kept = EventPlayer.Events.Count;
                    if (kept == 0) return "no event";
                    if (EventPlayer.Index < 0) return "none shown";
                    return $"{EventPlayer.Index + 1} / {kept} · " + (EventPlayer.Playing ? "playing" : EventPlayer.AtEnd ? "at its end" : "paused") + (AttractMode.On ? " · attract" : "");
                }
                case Section.Camera:
                {
                    var parts = new List<string> { !OrbitCamera.Locked ? "Unity's camera" : !OrbitCamera.Orbiting ? "orbit on selection" : "orbit " + (OrbitCamera.Axis < 0 ? "free" : "about " + "xyz"[OrbitCamera.Axis]) };
                    string looking = ExtraViews.Showing(SceneView.lastActiveSceneView);
                    if (looking != "Main") parts.Add(looking);
                    DetectorView view = View;
                    if (view != null)
                    {
                        if (view.Sectional) parts.Add($"section {view.OpeningDegrees:0}°");
                        if (view.CameraCut) parts.Add("camera cut");
                        if (view.Exploded) parts.Add("exploded");
                    }
                    return string.Join(" · ", parts);
                }
                case Section.Display:
                {
                    EventFilter f = EventFilter.Current;
                    var stages = new List<string>();
                    if (f.Generator) stages.Add("Gen");
                    if (f.Simulation) stages.Add("Sim");
                    if (f.Reconstruction) stages.Add("Reco");
                    var parts = new List<string> { stages.Count == 0 ? "no stage" : string.Join("+", stages) };
                    var shown = new List<string>();
                    if (EventDrawing.ShowTracks) shown.Add("tracks");
                    if (EventDrawing.ShowHits) shown.Add("hits");
                    if (shown.Count > 0) parts.Add(string.Join(", ", shown));
                    if (FieldTools.Settings.Source != FieldSource.None && FieldTools.Settings.Show) parts.Add("field");
                    OutreachDisplay display = OutreachTools.Current;
                    if (display != null && display.On) parts.Add("outreach");
                    return string.Join(" · ", parts);
                }
                case Section.Physics:
                {
                    // how many events are kept (the one shown is the Player's)
                    int kept = EventPlayer.Events.Count;
                    return kept == 0 ? "no events" : kept == 1 ? "1 event" : $"{kept} events";
                }
                default:
                {
                    DetectorRenderer shown = Shown;
                    if (shown == null || shown.Bundle == null) return "no geometry";
                    string field = FieldTools.Settings.Source == FieldSource.Map ? System.IO.Path.GetFileNameWithoutExtension(FieldTools.Settings.MapPath)
                        : FieldTools.Settings.Source == FieldSource.Uniform ? $"{FieldTools.Settings.Tesla:G3} T" : "no field";
                    if (field != null && field.Length > 24) field = field.Substring(0, 24) + "…";
                    return $"{System.IO.Path.GetFileNameWithoutExtension(shown.Bundle.Source)} · {shown.Subsystems.Count} parts · {field}";
                }
            }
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

        private static DetectorView View => Shown != null ? DetectorImport.ViewOf(Shown) : null;

        // ---- each section unfolded: its quick switches, then its tabs -------------------------------

        private void Body(Section section)
        {
            switch (section)
            {
                case Section.Player:
                    // the event shown and playing it; Fire, and the events kept (as under Physics > Simulation)
                    EventsWindow.PlayControls(EventQueue.Current);
                    Hosted(ref physics).EventList();
                    return;

                case Section.Camera:
                    GeometryWindow.CameraRow("Scene view");
                    if (!Tabbed(section)) return;
                    DetectorViewPanelEditor.DrawView(View, CameraKind(tabs[(int)section]));
                    return;

                case Section.Display:
                    EventsWindow.StagesAndShow();
                    FieldWindow.FieldRow();
                    GeometryWindow.OutreachRow(settingsButton: false);
                    if (!Tabbed(section)) return;
                    switch (tabs[(int)section])
                    {
                        case DisplayEventTab:
                            EventsWindow.DrawingMore();
                            break;
                        case DisplayFieldTab:
                            if (FieldTools.Settings.Source == FieldSource.None) PanelStyle.Note("No field is chosen: Detector section, Fields tab.");
                            else if (!FieldTools.Settings.Show) PanelStyle.Note("The field is not drawn: switch Field ▸ Shown on above.");
                            else Hosted(ref field).DrawLook();
                            break;
                        default:
                            if (OutreachTools.Current == null) PanelStyle.Note("No detector is shown.");
                            else OutreachTools.Draw(OutreachTools.Current);
                            break;
                    }
                    return;

                case Section.Physics:
                {
                    if (!Tabbed(section)) return;
                    EventsWindow events = Hosted(ref physics);
                    switch (tabs[(int)section])
                    {
                        case SourceTab:
                            events.EventFileSection();
                            events.GunSection();
                            events.FireSection();
                            events.Geant4Section();
                            events.EventList(titled: true);
                            break;
                        case ParticlesTab:
                            events.Browser.DrawContent(EventBrowserWindow.Table.Particles, 340f);
                            break;
                        case HitsTab:
                            events.Browser.DrawContent(EventBrowserWindow.Table.Hits, 340f);
                            break;
                        case FilterTab:
                            events.Filter(EventQueue.Current, EventTools.LayerOnDetector());
                            break;
                        default:
                            events.StyleContent();
                            break;
                    }
                    return;
                }

                default:
                    if (!Tabbed(section)) return;
                    switch (tabs[(int)section])
                    {
                        case GeometryTab:
                            Hosted(ref detector).DrawContent(true, withFile: true);
                            break;
                        case FieldsTab:
                            Hosted(ref field).DrawField();
                            break;
                        default:
                            ScoredMapsPanel.Draw();
                            break;
                    }
                    return;
            }
        }

        // The section's tabs, with a little room above them; false if it has none.
        private bool Tabbed(Section section)
        {
            GUIContent[] names = Tabs[(int)section];
            if (names == null) return false;
            EditorGUILayout.Space(6);
            tabs[(int)section] = PanelStyle.Tabs(Mathf.Clamp(tabs[(int)section], 0, names.Length - 1), names);
            EditorGUILayout.Space(4);
            return true;
        }

        private static ViewPanelKind CameraKind(int tab) =>
            tab == CameraSectionTab ? ViewPanelKind.Section : tab == CameraCutTab ? ViewPanelKind.CameraCut : tab == ExplodedTab ? ViewPanelKind.Exploded : ViewPanelKind.Grid;
    }

    /// <summary>
    /// A layout saved with the windows the ROOT window replaces brings them back: once the editor is
    /// up, the ROOT window takes their place (docked where the first of them is) and they close. (A
    /// static class of its own: a window class's static constructor runs while Unity reads windows back.)
    /// </summary>
    [InitializeOnLoad]
    internal static class RootWindowTakeover
    {
        static RootWindowTakeover()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update += TakeOverOnce;
        }

        private static void TakeOverOnce()
        {
            EditorApplication.update -= TakeOverOnce;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var parent = typeof(EditorWindow).GetField("m_Parent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            foreach (EditorWindow one in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if ((one is EventsWindow || one is GeometryWindow) && parent != null && parent.GetValue(one) != null)
                {
                    RootWindow.Open(one is EventsWindow ? RootWindow.Section.Physics : RootWindow.Section.Detector);
                    return;
                }
        }
    }
}
