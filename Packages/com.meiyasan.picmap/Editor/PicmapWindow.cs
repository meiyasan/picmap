using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Picmap > Map: the viewer in a tab of its own, without Play. It draws the open scene's
    /// Picmap Viewer - the map rendered into a texture of the tab's size, the whole interface,
    /// the mouse - and hands it back to the Game view while playing or when closed.
    /// </summary>
    [InitializeOnLoad]
    static class PicmapSelection
    {
        static PicmapSelection()
        {
            // A click on the map in a Scene view selects the viewer: its window comes up with it, and the view
            // that was clicked keeps the keyboard and the mouse (the next drag is for it, not for the new window).
            // A click on the map in a Scene view selects the viewer. Its windows are opened from the menu
            // (the Picmap menu) or from its Inspector, not by that click; one already open follows the selection.
            PicmapViewer.SelectedInScene += v =>
            {
                foreach (PicmapWindow w in Resources.FindObjectsOfTypeAll<PicmapWindow>()) w.Repaint();
            };
        }
    }

    public class PicmapWindow : EditorWindow, ISupportsOverlays
    {
        PicmapViewer viewer;
        RenderTexture rt;

        [MenuItem("Picmap/Map", false, 20)]
        public static void Open()
        {
            PicmapWindow w = GetWindow<PicmapWindow>("Picmap Map");
            w.minSize = new Vector2(320f, 240f);
        }

        /// <summary>The map, and each tool in a window of its own, docked together to start with: drag them where they serve.</summary>
        [MenuItem("Picmap/All Windows", false, 21)]
        public static void OpenAll()
        {
            Open();
            System.Type inspector = typeof(Editor).Assembly.GetType("UnityEditor.InspectorWindow");
            PicmapSettingsWindow first = GetWindow<PicmapSettingsWindow>("Picmap Settings", false, inspector);
            GetWindow<PicmapLegendWindow>("Picmap Legend", false, typeof(PicmapSettingsWindow));
            GetWindow<PicmapSelectionWindow>("Picmap Selection", false, typeof(PicmapSettingsWindow));
            PicmapItemWindow.OpenApart();
            GetWindow<PicmapStripWindow>("Picmap Strip", false, typeof(PicmapWindow));
            first.Focus();
            GetWindow<PicmapWindow>("Picmap Map", true);
        }

        /// <summary>The viewer the windows show: the one showing its map (the selected one, else the first open).</summary>
        public static PicmapViewer Current(PicmapViewer was)
        {
            PicmapViewer shown = PicmapViewer.Showing;
            if (shown != null) return shown;
            return was != null ? was : FindFirstObjectByType<PicmapViewer>();
        }

        /// <summary>Shows the tab without taking the keyboard from the view being worked in.</summary>
        public static void ShowBeside()
        {
            PicmapWindow w = GetWindow<PicmapWindow>("Picmap Map", false);
            w.minSize = new Vector2(320f, 240f);
            w.Repaint();
        }

        void OnSelectionChange()
        {
            Repaint();
        }

        void OnEnable()
        {
            wantsMouseMove = true;
            PicmapViewer.Changed += Repaint;
        }

        void OnDisable()
        {
            PicmapViewer.Changed -= Repaint;
            if (viewer != null) viewer.SetWindow(null);
            if (rt != null) { rt.Release(); DestroyImmediate(rt); rt = null; }
        }

        void OnGUI()
        {
            PicmapViewer now = Current(viewer);
            if (now != viewer && viewer != null) viewer.SetWindow(null);
            viewer = now;
            if (viewer == null)
            {
                GUILayout.Space(20f);
                GUILayout.Label("The open scene has no Picmap Viewer.", EditorStyles.boldLabel);
                if (GUILayout.Button("Add one", GUILayout.Width(120f))) PicmapMenu.Create();
                return;
            }
            if (Application.isPlaying || viewer.ViewCamera == null)
            {
                viewer.SetWindow(null);
                GUILayout.Space(20f);
                GUILayout.Label(Application.isPlaying ? "Playing: Picmap is shown in the Game view." : "The viewer is not active.", EditorStyles.boldLabel);
                return;
            }
            if (PicmapPack.HandleDrop(new Rect(), viewer)) return;          // a .picmap dropped on the map is opened
            EditorGUI.DrawRect(new Rect(0f, 0f, position.width, position.height), Color.black);
            viewer.SetWindow(this);
            Event e = Event.current;
            if (e.type == EventType.MouseMove) Repaint();
            viewer.DrawWindow(position.width, position.height, RenderView, Line);
            if (e.type == EventType.MouseDrag || e.type == EventType.MouseUp || e.type == EventType.MouseDown || e.type == EventType.ScrollWheel) Repaint();
        }

        /// <summary>The map's area, in interface units at scale `s`: the viewer's camera rendered into a texture of its size in pixels.</summary>
        void RenderView(Rect view, float s)
        {
            int w = Mathf.Max(8, Mathf.RoundToInt(view.width * s)), h = Mathf.Max(8, Mathf.RoundToInt(view.height * s));
            if (rt == null || rt.width != w || rt.height != h)
            {
                if (rt != null) { rt.Release(); DestroyImmediate(rt); }
                rt = new RenderTexture(w, h, 24);
                rt.hideFlags = HideFlags.HideAndDontSave;
            }
            Camera cam = viewer.ViewCamera;
            if (cam == null) return;
            cam.rect = new Rect(0f, 0f, 1f, 1f);
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = null;
            GUI.DrawTexture(view, rt, ScaleMode.StretchToFill, false);
        }

        /// <summary>A one-pixel line in interface units, drawn as a rotated strip so it follows the interface's scale and clipping.</summary>
        static void Line(Vector2 a, Vector2 b, Color color)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.5f) return;
            Matrix4x4 m = GUI.matrix;
            Color was = GUI.color;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
            GUI.color = color;
            GUI.DrawTexture(new Rect(a.x, a.y - 0.5f, len, 1f), Texture2D.whiteTexture);
            GUI.color = was;
            GUI.matrix = m;
        }
    }

    /// <summary>One tool of the viewer in a window of its own. The tools talk to the viewer, not to each other,
    /// so any of them can be open, closed or docked anywhere.</summary>
    public abstract class PicmapPanelWindow : EditorWindow
    {
        PicmapViewer viewer;
        protected abstract string Panel { get; }

        protected virtual void Opened() { }
        protected virtual void Closed() { }

        void OnEnable()
        {
            wantsMouseMove = true;
            PicmapViewer.Changed += Repaint;
            Opened();
        }

        void OnDisable()
        {
            PicmapViewer.Changed -= Repaint;
            Closed();
        }

        void OnSelectionChange()
        {
            Repaint();
        }

        void OnGUI()
        {
            viewer = PicmapWindow.Current(viewer);
            // a tool panel is in the editor's own colours; black is for the map (the colours are reset first: one
            // left tinted by another panel's drawing would tint the ground too)
            GUI.color = Color.white; GUI.backgroundColor = Color.white; GUI.contentColor = Color.white;
            EditorGUI.DrawRect(new Rect(0f, 0f, position.width, position.height), EditorGUIUtility.isProSkin ? new Color32(56, 56, 56, 255) : new Color32(194, 194, 194, 255));
            if (viewer == null || viewer.ViewCamera == null)
            {
                GUILayout.Label(viewer == null ? "The open scene has no Picmap Viewer." : "The viewer is not active.", EditorStyles.boldLabel);
                return;
            }
            viewer.DrawPanel(Panel, position.width, position.height);
            if (Event.current.type == EventType.MouseUp || Event.current.type == EventType.MouseDrag) Repaint();
        }
    }

    public class PicmapSettingsWindow : PicmapPanelWindow
    {
        protected override string Panel { get { return "settings"; } }
        [MenuItem("Picmap/Settings", false, 40)]
        public static void Open() { GetWindow<PicmapSettingsWindow>("Picmap Settings"); }
    }

    public class PicmapLegendWindow : PicmapPanelWindow
    {
        protected override string Panel { get { return "legend"; } }
        [MenuItem("Picmap/Legend", false, 41)]
        public static void Open() { GetWindow<PicmapLegendWindow>("Picmap Legend"); }
    }

    public class PicmapSelectionWindow : PicmapPanelWindow
    {
        protected override string Panel { get { return "selection"; } }
        [MenuItem("Picmap/Selection and Collections", false, 42)]
        public static void Open() { GetWindow<PicmapSelectionWindow>("Picmap Selection"); }
    }

    /// <summary>The item under the mouse (or the one picked), in a window of its own. While one is open, the map
    /// shows no card over itself.</summary>
    public class PicmapItemWindow : PicmapPanelWindow
    {
        protected override string Panel { get { return "item"; } }
        protected override void Opened() { PicmapViewer.ItemViews++; }
        protected override void Closed() { PicmapViewer.ItemViews = Mathf.Max(0, PicmapViewer.ItemViews - 1); }
        [MenuItem("Picmap/Item", false, 43)]
        public static void Open() { GetWindow<PicmapItemWindow>("Picmap Item"); }

        /// <summary>The Item window on its own, not a tab among the others: beside the editor's right edge, to be
        /// docked where it serves (the side bar, under the Inspector...).</summary>
        public static void OpenApart()
        {
            PicmapItemWindow[] open = Resources.FindObjectsOfTypeAll<PicmapItemWindow>();
            if (open.Length > 0) { open[0].Focus(); return; }
            PicmapItemWindow w = CreateInstance<PicmapItemWindow>();
            w.titleContent = new GUIContent("Picmap Item");
            Rect main = EditorGUIUtility.GetMainWindowPosition();
            w.position = new Rect(main.xMax - 360f, main.y + 120f, 340f, Mathf.Min(760f, main.height - 160f));
            w.Show();
        }
    }

    public class PicmapStripWindow : PicmapPanelWindow
    {
        protected override string Panel { get { return "strip"; } }
        [MenuItem("Picmap/Strip (Selection in a Row)", false, 44)]
        public static void Open() { GetWindow<PicmapStripWindow>("Picmap Strip"); }
    }
}
