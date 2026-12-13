using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap
{
    /// <summary>
    /// The Picmap toolbar of the Scene view: the Picmap window, what the map shows (the dataset, the mapping, 2-D
    /// or 3-D), the writer, and what other packages add - Picmap Live's streams and test stream. Its buttons are every toolbar
    /// element whose id starts with "Picmap/", in the order of their ids, so a package adds one by declaring it.
    /// </summary>
    [Overlay(typeof(SceneView), "picmap-toolbar", "Picmap", defaultDisplay = true, defaultDockZone = DockZone.TopToolbar)]
    public class PicmapToolbar : ToolbarOverlay
    {
        public PicmapToolbar() : base(Ids()) { }

        public override void OnCreated()
        {
            base.OnCreated();
            // an icon in the view's overlay bar, not the name's initials
            collapsedIcon = PicmapIcons.Map;
        }

        /// <summary>A button of the toolbar shown only while the open scene has a Picmap Viewer: without one, the
        /// toolbar is the map's icon alone (it opens the Picmap window, which offers to add one).</summary>
        public static void ShownWithViewer(VisualElement e)
        {
            Action follow = () =>
            {
                DisplayStyle want = PicmapWindow.Current(null) != null ? DisplayStyle.Flex : DisplayStyle.None;
                if (e.style.display != want) e.style.display = want;
            };
            e.schedule.Execute(follow).Every(500);
            follow();
        }

        static string[] Ids()
        {
            var ids = new List<string>();
            foreach (Type t in TypeCache.GetTypesWithAttribute<EditorToolbarElementAttribute>())
                foreach (EditorToolbarElementAttribute a in t.GetCustomAttributes(typeof(EditorToolbarElementAttribute), false))
                    if (a.id.StartsWith("Picmap/")) ids.Add(a.id);
            ids.Sort(string.CompareOrdinal);
            return ids.ToArray();
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapViewerButton : EditorToolbarButton
    {
        public const string Id = "Picmap/10 Viewer";

        public PicmapViewerButton()
        {
            icon = PicmapIcons.Map;
            tooltip = "Picmap: the Picmap window - the map and its tabs (with no Picmap Viewer in the scene, it offers to add one)";
            clicked += () => PicmapMainWindow.Open("Viewer");
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapWriterButton : EditorToolbarButton
    {
        public const string Id = "Picmap/20 Writer";

        public PicmapWriterButton()
        {
            PicmapToolbar.ShownWithViewer(this);
            icon = PicmapIcons.Writer;
            tooltip = "Picmap: the writer - the dataset's mappings (UMAP, t-SNE) and its groups' names";
            clicked += () => PicmapMainWindow.Open("Writer");
        }
    }

    /// <summary>The dataset shown, chosen from the data folder's list (index.json); and that folder pointed
    /// elsewhere. A change is the viewer's own setting, undone and saved with the scene.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapDatasetDropdown : EditorToolbarDropdown
    {
        public const string Id = "Picmap/11 Dataset";

        public PicmapDatasetDropdown()
        {
            PicmapToolbar.ShownWithViewer(this);
            tooltip = "Picmap: the dataset shown, and the folder the datasets are read from";
            clicked += Menu;
            schedule.Execute(Refresh).Every(500);
            Refresh();
        }

        void Refresh()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            string name = v == null ? "no viewer" : "no dataset";
            if (v != null && v.Datasets != null) foreach (PicIndexEntry e in v.Datasets) if (e.folder == v.dataset) name = e.name;
            if (v != null && name == "no dataset" && v.dataset.Length > 0) name = v.dataset;
            PicmapToolbarText.Set(this, PicmapToolbarText.Short(name, 24));
        }

        void Menu()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            if (v == null) return;
            var m = new GenericMenu();
            if (v.Datasets != null)
                foreach (PicIndexEntry e in v.Datasets)
                {
                    PicIndexEntry entry = e;
                    m.AddItem(new GUIContent(entry.name.Replace('/', '∕')), entry.folder == v.dataset, () =>
                    {
                        Undo.RecordObject(v, "Picmap dataset");
                        v.OpenDataset(entry.folder);
                        EditorUtility.SetDirty(v);
                        Refresh();
                    });
                }
            m.AddSeparator("");
            m.AddItem(new GUIContent("Data folder…"), false, () =>
            {
                string from = v.dataRoot.Length > 0 && System.IO.Directory.Exists(v.dataRoot) ? v.dataRoot : Application.streamingAssetsPath;
                string folder = EditorUtility.OpenFolderPanel("The folder holding index.json and the datasets", from, "");
                if (string.IsNullOrEmpty(folder)) return;
                if (!System.IO.File.Exists(System.IO.Path.Combine(folder, "index.json")))
                {
                    EditorUtility.DisplayDialog("Picmap", "There is no index.json in " + folder + ".", "OK");
                    return;
                }
                Undo.RecordObject(v, "Picmap data folder");
                v.UseData(folder, "");                 // (a start from zero ends with it)
                EditorUtility.SetDirty(v);
                v.Reload();
                Refresh();
            });
            if (v.dataRoot.Length > 0) m.AddItem(new GUIContent("The project's data folder"), false, () =>
            {
                Undo.RecordObject(v, "Picmap data folder");
                v.UseData("", "");
                EditorUtility.SetDirty(v);
                v.Reload();
                Refresh();
            });
            m.ShowAsContext();
        }
    }

    /// <summary>The mapping shown (UMAP, PCA, t-SNE... as the dataset and the writer have them).</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapMappingDropdown : EditorToolbarDropdown
    {
        public const string Id = "Picmap/12 Mapping";

        public PicmapMappingDropdown()
        {
            PicmapToolbar.ShownWithViewer(this);
            tooltip = "Picmap: the mapping shown";
            clicked += Menu;
            schedule.Execute(Refresh).Every(500);
            Refresh();
        }

        void Refresh()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            string key = v != null ? v.CurrentMapping : "";
            PicmapToolbarText.Set(this, key.Length > 0 ? PicmapToolbarText.Short(v.MappingShortTitle(key), 26) : "no mapping");
            if (enabledSelf != key.Length > 0) SetEnabled(key.Length > 0);
        }

        void Menu()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            if (v == null) return;
            var m = new GenericMenu();
            string shown = v.CurrentMapping;
            foreach (string key in v.Mappings())
            {
                string k = key;
                m.AddItem(new GUIContent(v.MappingShortTitle(k).Replace('/', '∕')), k == shown, () =>
                {
                    Undo.RecordObject(v, "Picmap mapping");
                    v.ShowMapping(k);
                    EditorUtility.SetDirty(v);
                    Refresh();
                });
            }
            m.ShowAsContext();
        }
    }

    /// <summary>The mapping in 3-D, or in 2-D: on when it has both.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapDimsToggle : EditorToolbarToggle
    {
        public const string Id = "Picmap/13 Dimensions";

        public PicmapDimsToggle()
        {
            PicmapToolbar.ShownWithViewer(this);
            text = "3-D";
            tooltip = "Picmap: the mapping in 3-D (off: 2-D)";
            this.RegisterValueChangedCallback(e =>
            {
                PicmapViewer v = PicmapWindow.Current(null);
                if (v == null) return;
                Undo.RecordObject(v, "Picmap dimensions");
                v.ShowDimensions(e.newValue ? 3 : 2);
                EditorUtility.SetDirty(v);
            });
            schedule.Execute(Refresh).Every(500);
            Refresh();
        }

        void Refresh()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            string key = v != null ? v.CurrentMapping : "";
            List<int> dims = key.Length == 0 ? new List<int>() : v.MappingIsPlanes(key) ? new List<int> { 2, 3 } : v.MappingDims(key);
            // only what changed: re-set, the button is drawn again, and the whole Scene view with it
            bool can = dims.Contains(2) && dims.Contains(3), three = v != null && v.dimensions == 3;
            if (enabledSelf != can) SetEnabled(can);
            if (value != three) SetValueWithoutNotify(three);
        }
    }

    static class PicmapToolbarText
    {
        public static string Short(string s, int most) { return s.Length <= most ? s : s.Substring(0, most - 1) + "…"; }

        /// <summary>A toolbar dropdown's text, set only when it changed: re-set every half second, the dropdown
        /// was drawn again, and with it the whole Scene view.</summary>
        public static void Set(UnityEditor.Toolbars.EditorToolbarDropdown dropdown, string text) { if (dropdown.text != text) dropdown.text = text; }
    }

    /// <summary>The toolbar's icons, drawn here (no image files, the same in every Unity): light strokes on
    /// nothing, at twice the size they are shown, for sharp screens.</summary>
    public static class PicmapIcons
    {
        const int S = 32;
        static readonly Dictionary<string, Texture2D> made = new Dictionary<string, Texture2D>();
        static readonly Color Ink = new Color(0.86f, 0.87f, 0.9f, 1f);

        /// <summary>An icon drawn once by `paint` (given the pixels, S x S, y up), kept under `name`.</summary>
        public static Texture2D Get(string name, Action<Color[]> paint)
        {
            if (made.TryGetValue(name, out Texture2D t) && t != null) return t;
            var px = new Color[S * S];
            paint(px);
            t = new Texture2D(S, S, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            t.SetPixels(px);
            t.Apply(false);
            made[name] = t;
            return t;
        }

        /// <summary>A dot, soft-edged, at (x, y) with radius r, in the icon's colour (alpha a).</summary>
        public static void Dot(Color[] px, float x, float y, float r, float a = 1f, Color? c = null)
        {
            Color ink = c ?? Ink;
            for (int j = (int)(y - r - 1); j <= (int)(y + r + 1); j++)
                for (int i = (int)(x - r - 1); i <= (int)(x + r + 1); i++)
                {
                    if (i < 0 || j < 0 || i >= S || j >= S) continue;
                    float d = Mathf.Sqrt((i + 0.5f - x) * (i + 0.5f - x) + (j + 0.5f - y) * (j + 0.5f - y));
                    float cover = Mathf.Clamp01(r + 0.5f - d) * a;
                    Color was = px[j * S + i];
                    px[j * S + i] = new Color(ink.r, ink.g, ink.b, Mathf.Max(was.a, cover));
                }
        }

        /// <summary>A stroke from (x0, y0) to (x1, y1), `w` wide.</summary>
        public static void Line(Color[] px, float x0, float y0, float x1, float y1, float w, Color? c = null)
        {
            float len = Mathf.Max(1f, Mathf.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)));
            for (float u = 0; u <= len; u += 0.5f) Dot(px, x0 + (x1 - x0) * u / len, y0 + (y1 - y0) * u / len, w / 2f, 1f, c);
        }

        /// <summary>The map: a scatter of points in three groups.</summary>
        public static Texture2D Map => Get("map", px =>
        {
            float[] pts = { 7, 22, 10, 25, 12, 20, 8, 17, 21, 24, 24, 21, 25, 26, 19, 9, 23, 11, 15, 7, 26, 8, 16, 14 };
            for (int k = 0; k < pts.Length; k += 2) Dot(px, pts[k], pts[k + 1], 2.6f);
        });

        /// <summary>The item held: a picture in its frame, a glitch standing in it.</summary>
        public static Texture2D Item => Get("item", px =>
        {
            Line(px, 5, 5, 27, 5, 2f); Line(px, 27, 5, 27, 27, 2f); Line(px, 27, 27, 5, 27, 2f); Line(px, 5, 27, 5, 5, 2f);
            // wide at its foot, thin at its top, as a short glitch is on a time-frequency picture
            Line(px, 11, 10, 21, 10, 2.4f);
            Line(px, 14, 13, 18, 13, 2.2f);
            Line(px, 16, 13, 16, 23, 2.2f);
        });

        /// <summary>Live: a trace running, with a burst in it.</summary>
        public static Texture2D Live => Get("live", px =>
        {
            float[] y = { 16, 16, 17, 15, 16, 21, 8, 25, 11, 18, 15, 16, 17, 16 };
            for (int k = 1; k < y.Length; k++) Line(px, 3f + 2f * (k - 1), y[k - 1], 3f + 2f * k, y[k], 2.2f);
        });

        /// <summary>The writer: a pen over lines.</summary>
        public static Texture2D Writer => Get("writer", px =>
        {
            Line(px, 5, 8, 18, 8, 2f);
            Line(px, 5, 14, 14, 14, 2f);
            Line(px, 13, 9, 26, 24, 4f);
            Line(px, 11, 6, 13, 9, 2f);
        });
    }
}
