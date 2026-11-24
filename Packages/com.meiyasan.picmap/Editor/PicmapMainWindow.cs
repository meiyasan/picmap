using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// The Picmap window (the Scene view's Picmap toolbar; also Window > Picmap): its parts in tabs - the item held
    /// in the map (its picture, as large as the window), the viewer's settings, its writer, and what other packages
    /// add (Picmap Live adds Live: where the data come from and its settings; the time series are Picmap > Live > Traces). The map itself stays in the
    /// Scene view, the Game view and Picmap > Map.
    /// </summary>
    public class PicmapMainWindow : EditorWindow
    {
        struct Tab
        {
            public string name;
            public int order;
            public Action<PicmapMainWindow> draw;
        }

        static readonly List<Tab> added = new List<Tab>();

        /// <summary>A tab of another package's, drawn in this window's flow (GUILayout) below the tabs' bar.</summary>
        public static void AddTab(string name, int order, Action<PicmapMainWindow> draw)
        {
            added.RemoveAll(t => t.name == name);
            added.Add(new Tab { name = name, order = order, draw = draw });
        }

        [SerializeField] string chosen = "Item";

        /// <summary>The tab shown.</summary>
        public string Chosen { get { return chosen; } }
        Vector2 scroll;
        Editor viewerEditor, writerEditor;

        /// <summary>The window's way in when the Scene view's Picmap toolbar is hidden.</summary>
        [MenuItem("Window/Picmap", false, 2000)]
        public static void Open() { GetWindow<PicmapMainWindow>("Picmap").minSize = new Vector2(360f, 300f); }

        /// <summary>The window, on one of its tabs.</summary>
        public static PicmapMainWindow Open(string tab)
        {
            PicmapMainWindow w = GetWindow<PicmapMainWindow>("Picmap");
            w.chosen = tab;
            w.Repaint();
            return w;
        }

        void OnEnable() { PicmapViewer.Changed += Repaint; }
        void OnDisable() { PicmapViewer.Changed -= Repaint; }
        void OnSelectionChange() { Repaint(); }

        List<Tab> Tabs()
        {
            var all = new List<Tab> { new Tab { name = "Item", order = -10, draw = w => w.ItemTab() }, new Tab { name = "Viewer", order = 0, draw = w => w.ViewerTab() }, new Tab { name = "Writer", order = 10, draw = w => w.WriterTab() } };
            all.AddRange(added);
            all.Sort((a, b) => a.order.CompareTo(b.order));
            return all;
        }

        void OnGUI()
        {
            List<Tab> tabs = Tabs();
            int at = Mathf.Max(0, tabs.FindIndex(t => t.name == chosen));
            string[] names = tabs.ConvertAll(t => t.name).ToArray();
            GUILayout.Space(4f);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            int now = GUILayout.Toolbar(at, names, GUILayout.Width(Mathf.Min(position.width - 16f, 110f * names.Length)), GUILayout.Height(22f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4f);
            if (now != at) { chosen = names[now]; scroll = Vector2.zero; GUI.FocusControl(null); }
            tabs[now].draw(this);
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

        // the item held in the map (a click in the Scene view), else the one under the mouse: its picture as large as
        // the window, its planes, its values and its neighbours - the map itself stays in the Scene view
        void ItemTab()
        {
            PicmapViewer v = Viewer();
            if (v == null) { GUILayout.Label("The open scene has no Picmap Viewer.", EditorStyles.boldLabel); return; }
            // its label stays at the top while the rest scrolls
            // the same margin on both sides, for the label above and all that scrolls under it
            const float Pad = 12f;
            float w = Mathf.Max(200f, position.width - 16f - 2f * Pad);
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
            try { v.DrawInline("item", w, Mathf.Min(w, Mathf.Max(240f, position.height - 160f))); }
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
            if (GUILayout.Button("Map window", EditorStyles.miniButton, GUILayout.Width(90f))) PicmapWindow.Open();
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

        void OnDestroy()
        {
            if (viewerEditor != null) DestroyImmediate(viewerEditor);
            if (writerEditor != null) DestroyImmediate(writerEditor);
        }
    }
}
