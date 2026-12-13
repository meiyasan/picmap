using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// The Picmap window (Window > Picmap, the Scene view's Picmap toolbar, the Picmap menu): the one window of
    /// Picmap. The map on one side - the open scene's Picmap Viewer drawn here without Play - and one zone of tabs on
    /// the other, beside the map when the window is wide, under it when it is tall, the line between them dragged
    /// at will. The tabs come in groups: Map (the item held, the legend, the selection, the strip), what other
    /// packages add (Picmap Live: its player, traces, wavelet...), and Settings (the display, the viewer, the writer,
    /// and theirs). A .picmap dropped anywhere on it is opened.
    /// </summary>
    public class PicmapMainWindow : EditorWindow
    {
        struct Tab
        {
            public string name, group;
            public int order;
            public Action<PicmapMainWindow> draw;
        }

        /// <summary>The groups of tabs that are Picmap's own: first and last on the bar.</summary>
        public const string MapGroup = "Map", SettingsGroup = "Settings";

        static readonly List<Tab> added = new List<Tab>();

        /// <summary>A tab of another package's, in the group Settings, drawn in the tabs' zone (GUILayout) below the
        /// bar; its width and height are Area's.</summary>
        public static void AddTab(string name, int order, Action<PicmapMainWindow> draw) { AddTab(name, SettingsGroup, order, draw); }

        /// <summary>A tab of another package's, in `group` (Map, Settings, or a group of its own, shown between them).</summary>
        public static void AddTab(string name, string group, int order, Action<PicmapMainWindow> draw)
        {
            added.RemoveAll(t => t.name == name);
            added.Add(new Tab { name = name, group = group, order = order, draw = draw });
        }

        [SerializeField] string chosen = "Item";
        [SerializeField] float split = 0.58f;             // the map's share of the window, along the line between them

        /// <summary>The tab shown.</summary>
        public string Chosen { get { return chosen; } }

        /// <summary>The tabs' zone, its size: what a tab lays itself out in (in place of the window's position).</summary>
        public Rect Area { get; private set; }

        Vector2 scroll;
        Editor viewerEditor, writerEditor;

        [MenuItem("Window/Picmap", false, 2000)]
        public static void Open() { Make(); }

        /// <summary>The window, on one of its tabs (null: the one it shows).</summary>
        public static PicmapMainWindow Open(string tab)
        {
            PicmapMainWindow w = Make();
            if (!string.IsNullOrEmpty(tab) && tab != w.chosen) { w.chosen = tab; w.scroll = Vector2.zero; }
            w.Repaint();
            return w;
        }

        static PicmapMainWindow Make()
        {
            PicmapMainWindow w = GetWindow<PicmapMainWindow>("Picmap");
            w.minSize = new Vector2(420f, 320f);
            return w;
        }

        /// <summary>Every Picmap window open, drawn again.</summary>
        public static void RepaintAll() { foreach (PicmapMainWindow w in Resources.FindObjectsOfTypeAll<PicmapMainWindow>()) w.Repaint(); }

        void OnEnable()
        {
            wantsMouseMove = true;
            PicmapViewer.Changed += Repaint;
        }

        void OnDisable()
        {
            PicmapViewer.Changed -= Repaint;
            CountItem(false);
            if (viewer != null) viewer.SetWindow(null);
            viewer = null;
            if (rt != null) { rt.Release(); DestroyImmediate(rt); rt = null; }
        }

        void OnSelectionChange() { Repaint(); }

        void OnDestroy()
        {
            if (viewerEditor != null) DestroyImmediate(viewerEditor);
            if (writerEditor != null) DestroyImmediate(writerEditor);
        }

        List<Tab> Tabs()
        {
            var all = new List<Tab>
            {
                new Tab { name = "Item", group = MapGroup, order = -40, draw = w => w.ItemTab() },
                new Tab { name = "Legend", group = MapGroup, order = -30, draw = w => w.PanelTab("legend") },
                new Tab { name = "Selection", group = MapGroup, order = -20, draw = w => w.PanelTab("selection") },
                new Tab { name = "Strip", group = MapGroup, order = -10, draw = w => w.PanelTab("strip") },
                new Tab { name = "Display", group = SettingsGroup, order = 0, draw = w => w.PanelTab("settings") },
                new Tab { name = "Viewer", group = SettingsGroup, order = 10, draw = w => w.ViewerTab() },
                new Tab { name = "Writer", group = SettingsGroup, order = 20, draw = w => w.WriterTab() },
            };
            all.AddRange(added);
            all.Sort((a, b) => GroupRank(a.group) != GroupRank(b.group) ? GroupRank(a.group).CompareTo(GroupRank(b.group)) : a.order.CompareTo(b.order));
            return all;
        }

        static int GroupRank(string g) { return g == MapGroup ? 0 : g == SettingsGroup ? 2 : 1; }

        // -- the window: the map, the line between, the tabs ------------------------------------------------------

        const float Line = 5f;
        bool dragging;

        void OnGUI()
        {
            PicmapViewer v = PicmapWindow.Current(viewer);
            if (PicmapPack.HandleDrop(new Rect(), v)) return;          // a .picmap dropped anywhere on the window is opened
            // the map always at the top left (the viewer draws from there); the tabs beside it, or under it
            bool wide = position.width >= position.height * 1.15f;
            float along = wide ? position.width : position.height;
            float mapSize = Mathf.Clamp(Mathf.Round(along * split), 160f, Mathf.Max(160f, along - 260f));
            Rect map = wide ? new Rect(0f, 0f, mapSize, position.height) : new Rect(0f, 0f, position.width, mapSize);
            Rect line = wide ? new Rect(mapSize, 0f, Line, position.height) : new Rect(0f, mapSize, position.width, Line);
            Rect tabs = wide ? new Rect(mapSize + Line, 0f, position.width - mapSize - Line, position.height) : new Rect(0f, mapSize + Line, position.width, position.height - mapSize - Line);
            Area = new Rect(0f, 0f, tabs.width, tabs.height);

            // the tabs first: their clicks are theirs; the map then sees only what fell on it
            GUILayout.BeginArea(tabs);
            TabsZone();
            GUILayout.EndArea();
            Divider(line, wide, along);
            DrawMap(map, v);
        }

        // the line between the map and the tabs: dragged, it moves
        void Divider(Rect r, bool wide, float along)
        {
            EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.6f, 0.6f, 0.6f));
            EditorGUIUtility.AddCursorRect(r, wide ? MouseCursor.ResizeHorizontal : MouseCursor.ResizeVertical);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { dragging = true; e.Use(); }
            else if (dragging && e.type == EventType.MouseDrag)
            {
                split = Mathf.Clamp01(((wide ? e.mousePosition.x : e.mousePosition.y) - Line / 2f) / along);
                e.Use();
                Repaint();
            }
            else if (dragging && e.rawType == EventType.MouseUp) { dragging = false; if (e.type == EventType.MouseUp) e.Use(); }
        }

        // -- the map -----------------------------------------------------------------------------------------------

        PicmapViewer viewer;
        RenderTexture rt;
        bool mapHeld;                        // a press began on the map: its drag and release are the map's

        void DrawMap(Rect r, PicmapViewer now)
        {
            if (now != viewer && viewer != null) viewer.SetWindow(null);
            viewer = now;
            Event e = Event.current;
            bool mouse = e.isMouse || e.type == EventType.ScrollWheel;
            if (e.type == EventType.MouseDown && r.Contains(e.mousePosition)) mapHeld = true;
            bool forMap = !mouse || r.Contains(e.mousePosition) || mapHeld;
            if (e.rawType == EventType.MouseUp) mapHeld = false;
            EventType was = e.type;
            if (!forMap) e.type = EventType.Ignore;               // (a click on the tabs: no control of the map takes it)
            GUI.BeginGroup(r);
            try
            {
                Rect all = new Rect(0f, 0f, r.width, r.height);
                if (viewer == null || Application.isPlaying || viewer.ViewCamera == null)
                {
                    if (viewer != null) viewer.SetWindow(null);
                    EditorGUI.DrawRect(all, new Color(0.13f, 0.13f, 0.13f));
                    GUILayout.BeginArea(new Rect(16f, 16f, Mathf.Max(10f, r.width - 32f), Mathf.Max(10f, r.height - 32f)));
                    GUILayout.Label(viewer == null ? "The open scene has no Picmap Viewer." : Application.isPlaying ? "Playing: the map is shown in the Game view." : "The viewer is not active.", EditorStyles.whiteLargeLabel);
                    if (viewer == null && GUILayout.Button("Add one", GUILayout.Width(120f))) PicmapMenu.Create();
                    GUILayout.EndArea();
                    return;
                }
                EditorGUI.DrawRect(all, Color.black);
                viewer.SetWindow(this);
                if (was == EventType.MouseMove && forMap) Repaint();
                viewer.DrawWindow(r.width, r.height, RenderView, DrawLine);
                if (forMap && (was == EventType.MouseDrag || was == EventType.MouseUp || was == EventType.MouseDown || was == EventType.ScrollWheel)) Repaint();
            }
            finally
            {
                GUI.EndGroup();
                if (e.type == EventType.Ignore) e.type = was;
            }
        }

        /// <summary>The map's area, in interface units at scale `s`: the viewer's camera rendered into a texture of its size in pixels.</summary>
        void RenderView(Rect view, float s)
        {
            int w = Mathf.Max(8, Mathf.RoundToInt(view.width * s)), h = Mathf.Max(8, Mathf.RoundToInt(view.height * s));
            if (rt == null || rt.width != w || rt.height != h)
            {
                if (rt != null) { rt.Release(); DestroyImmediate(rt); }
                rt = new RenderTexture(w, h, 24) { hideFlags = HideFlags.HideAndDontSave };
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
        static void DrawLine(Vector2 a, Vector2 b, Color color)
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

        // -- the tabs ----------------------------------------------------------------------------------------------

        bool countsItem;

        // while the Item tab is shown, the map shows no card over itself (the tab is the item's card)
        void CountItem(bool shown)
        {
            if (shown == countsItem) return;
            countsItem = shown;
            PicmapViewer.ItemViews = Mathf.Max(0, PicmapViewer.ItemViews + (shown ? 1 : -1));
        }

        void TabsZone()
        {
            List<Tab> tabs = Tabs();
            int at = Mathf.Max(0, tabs.FindIndex(t => t.name == chosen));
            var groups = new List<string>();
            foreach (Tab t in tabs) if (!groups.Contains(t.group)) groups.Add(t.group);
            string group = tabs[at].group;
            chosen = tabs[at].name;

            GUILayout.Space(4f);
            // the groups, then the group's tabs (in as many rows as the zone's width needs)
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(6f);
            int g = GUILayout.Toolbar(groups.IndexOf(group), groups.ToArray(), GUILayout.Height(22f), GUILayout.Width(Mathf.Min(Area.width - 12f, 100f * groups.Count)));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            if (groups[g] != group)
            {
                group = groups[g];
                string last = EditorPrefs.GetString("Picmap.Window.Tab." + group, "");
                int keep = tabs.FindIndex(t => t.group == group && t.name == last);
                chosen = keep >= 0 ? last : tabs.Find(t => t.group == group).name;
                scroll = Vector2.zero; GUI.FocusControl(null);
            }
            List<Tab> inGroup = tabs.FindAll(t => t.group == group);
            string[] names = inGroup.ConvertAll(t => t.name).ToArray();
            int here = Mathf.Max(0, inGroup.FindIndex(t => t.name == chosen));
            GUILayout.Space(3f);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(6f);
            int perRow = Mathf.Clamp(Mathf.FloorToInt((Area.width - 12f) / 84f), 1, names.Length);
            int rows = (names.Length + perRow - 1) / perRow;
            int now = GUILayout.SelectionGrid(here, names, perRow, EditorStyles.miniButton, GUILayout.Width(Mathf.Min(Area.width - 12f, 84f * perRow)), GUILayout.Height(18f * rows));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4f);
            if (names[now] != chosen) { chosen = names[now]; scroll = Vector2.zero; GUI.FocusControl(null); }
            if (Event.current.type == EventType.Repaint) EditorPrefs.SetString("Picmap.Window.Tab." + group, chosen);
            CountItem(chosen == "Item");
            inGroup[now].draw(this);
        }

        static PicmapViewer Viewer() { return PicmapWindow.Current(null); }

        /// <summary>True while an Inspector is drawn inside this window: there it shows its sections; in the
        /// Inspector itself only a card leading here (Card), so no setting is shown in two places.</summary>
        public static bool Hosting { get; private set; }

        /// <summary>The Inspector of an object drawn here, whole, kept between draws in e. It is made again when
        /// the object is another or was destroyed (leaving Play makes the scene's objects again), and when the object
        /// goes while it is drawn, the windows are drawn again with the new one, never with a dead one.</summary>
        public static void Host(UnityEngine.Object target, Type type, ref Editor e)
        {
            // (by reference: leaving Play makes the scene's objects again under the same instance ids, so == takes the
            // dead one for the new one and Unity's cache would keep an Inspector of nothing)
            if (e != null && (e.target == null || !ReferenceEquals(e.target, target))) { DestroyImmediate(e); e = null; }
            if (target == null) return;
            Editor.CreateCachedEditor(target, type, ref e);
            Host(e);
            if (e != null && e.target == null) UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>An Inspector drawn here, whole.</summary>
        public static void Host(Editor e)
        {
            Hosting = true;
            try { if (e != null && e.target != null) e.OnInspectorGUI(); }
            finally { Hosting = false; }
        }

        /// <summary>What an Inspector shows of itself outside this window: one line of what it holds, and the way
        /// to its tab here, where its sections are.</summary>
        public static void Card(string holds, string tab)
        {
            EditorGUILayout.LabelField(holds, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Open in the Picmap window", "Its settings, in sections: the Picmap window, " + tab + " tab (also the Scene view's Picmap toolbar, and Window > Picmap)."), GUILayout.Width(190f)))
                Open(tab);
            EditorGUILayout.EndHorizontal();
        }

        // one of the viewer's own panels (legend, selection, strip, display settings), in the editor's colours
        void PanelTab(string panel)
        {
            PicmapViewer v = Viewer();
            if (v == null || v.ViewCamera == null) { GUILayout.Label(v == null ? "The open scene has no Picmap Viewer." : "The viewer is not active.", EditorStyles.boldLabel); return; }
            Rect r = GUILayoutUtility.GetRect(100f, 100f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            GUI.color = Color.white; GUI.backgroundColor = Color.white; GUI.contentColor = Color.white;
            GUILayout.BeginArea(r);
            v.DrawPanel(panel, r.width, r.height);
            GUILayout.EndArea();
            if (Event.current.type == EventType.MouseUp || Event.current.type == EventType.MouseDrag) Repaint();
        }

        // the item held in the map, else the one under the mouse: its picture as large as the zone, its planes, its
        // values and its neighbours
        void ItemTab()
        {
            PicmapViewer v = Viewer();
            if (v == null) { GUILayout.Label("The open scene has no Picmap Viewer.", EditorStyles.boldLabel); return; }
            // its label stays at the top while the rest scrolls; the same margin on both sides
            const float Pad = 12f;
            float w = Mathf.Max(200f, Area.width - 16f - 2f * Pad);
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Space(Pad + 4f);          // the scrolled column's own inset
            v.DrawItemHeader(w);
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            itemScroll = EditorGUILayout.BeginScrollView(itemScroll, GUIStyle.none, GUI.skin.verticalScrollbar);
            GUILayout.BeginHorizontal();
            GUILayout.Space(Pad);
            GUILayout.BeginVertical(GUILayout.Width(w));
            v.itemHeaderApart = true;
            try { v.DrawInline("item", w, Mathf.Min(w, Mathf.Max(240f, Area.height - 200f))); }
            finally { v.itemHeaderApart = false; }
            GUILayout.Space(Pad);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
        }
        Vector2 itemScroll;

        // the viewer's own Inspector, here
        void ViewerTab()
        {
            PicmapViewer v = Viewer();
            if (v == null)
            {
                GUILayout.Label("The open scene has no Picmap Viewer.", EditorStyles.boldLabel);
                if (GUILayout.Button("Add one", GUILayout.Width(120f))) PicmapMenu.Create();
                return;
            }
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(v.name + (v.Dataset != null ? "  ·  " + v.Dataset.folder : ""), EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Select", EditorStyles.miniButton, GUILayout.Width(60f))) Selection.activeGameObject = v.gameObject;
            EditorGUILayout.EndHorizontal();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            Host(v, typeof(PicmapViewerEditor), ref viewerEditor);
            EditorGUILayout.EndScrollView();
        }

        // the writer's own Inspector, here (one is added on the viewer's object when there is none)
        void WriterTab()
        {
            PicmapViewer v = Viewer();
            if (v == null) { GUILayout.Label("The open scene has no Picmap Viewer.", EditorStyles.boldLabel); return; }
            PicmapWriter writer = v.GetComponent<PicmapWriter>();
            if (writer == null)
            {
                GUILayout.Label("No Picmap Writer on " + v.name + ": it makes the dataset's mappings (UMAP, t-SNE) and names its groups.", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Add a Writer", GUILayout.Width(120f))) Undo.AddComponent<PicmapWriter>(v.gameObject);
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            Host(writer, typeof(PicmapWriterEditor), ref writerEditor);
            EditorGUILayout.EndScrollView();
        }
    }

    /// <summary>A window Picmap had before its one window (Picmap Map, Picmap Item, Live Traces...): one still in a
    /// saved layout closes and opens the Picmap window on its tab instead.</summary>
    public abstract class PicmapFormerWindow : EditorWindow
    {
        protected abstract string Tab { get; }

        void OnEnable()
        {
            EditorApplication.delayCall += () =>
            {
                if (this == null) return;
                string tab = Tab;
                Close();
                PicmapMainWindow.Open(tab);
            };
        }

        void OnGUI() { }
    }
}
