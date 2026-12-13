using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace Picmap
{
    /// <summary>
    /// The viewer: add it to an empty GameObject (GameObject > Picmap Viewer). It works in the
    /// editor as it does in play: the map is drawn in the Scene and Game views, the interface
    /// in the Game view, and the dataset, map and display are also set in the Inspector.
    /// This file holds the data and the logic; PicmapViewer.Gui.cs draws the interface.
    /// </summary>
    [ExecuteAlways]
    public partial class PicmapViewer : MonoBehaviour
    {
        [Serializable] public class TextEvent : UnityEvent<string> { }
        [Serializable] public class ItemEvent : UnityEvent<int> { }

        [Tooltip("Folder (or web address) holding index.json. Empty: StreamingAssets/Picmap. Without its whole path: a folder of the project, beside Assets.")]
        public string dataRoot = "";
        [Tooltip("The open dataset's maps without its points: they stay (a live source places its detections on them), its own points are hidden. The live points already there stay too: Actions > Start from zero also takes them away. Off: the dataset's points shown again.")]
        public bool startEmpty;
        [Tooltip("Folder name of the dataset to open (e.g. mnist). Empty: the list of datasets.")]
        [FormerlySerializedAs("openAtStart")]
        [FormerlySerializedAs("collection")]
        public string dataset = "";
        [Tooltip("Name of the map to show (e.g. umap2, tsne3). Empty: the dataset's own choice.")]
        public string map = "";
        [Tooltip("What colours the items: a value's name, \"labels\" or \"honesty\". Empty: the dataset's own choice.")]
        public string colourBy = "";
        [Tooltip("Only the items passing every filter are shown: a number kept in a range, a category with classes left out. A filter on a value the dataset does not have does nothing.")]
        public List<PicFilter> filters = new List<PicFilter>();
        [Tooltip("Each item as its own picture instead of a dot.")]
        public bool showPictures;

        [Range(0.5f, 24f)]
        public float pointSize = 3f;
        [Tooltip("Light adds up where items pile up: fine points whose density reads as brightness.")]
        public bool glow;
        [Range(0.05f, 1f)]
        public float opacity = 1f;
        [Tooltip("The Scene views' background (sky or grey) replaced by Background while the viewer is on.")]
        public bool backdrop = true;
        [Tooltip("Hide Unity's own grid in the Scene views, so only the map's grid shows. It comes back when this is unticked or the viewer is switched off.")]
        public bool hideSceneGrid = true;

        /// <summary>The interface drawn over the map in the Game view and in a player.
        /// Classic: every tool, in two panels. Explorer: the map and one side panel showing the item under
        /// the mouse. Zoo: a shape, its slider and the other shapes. None: the map alone (your own interface,
        /// or the editor's Picmap windows).</summary>
        public enum Hud { Classic, Explorer, Zoo, None }
        public Hud hud = Hud.Classic;
        [Tooltip("The frame around the map: grid, ticks, their values and the axes' names.")]
        public bool showAxes = true;

        // What Compute() works out, and with what settings: held by the Picmap Writer on the same object
        // when there is one. Without one they are kept here, for this session only.
        PicmapWriter writer;
        string ownMethod = "umap";
        int ownDimensions = 2, ownNeighbours = 15;
        float ownMinDistance = 0.1f;
        Vector3 ownWeights = Vector3.one;

        /// <summary>The Picmap Writer on this object, if it has one.</summary>
        public PicmapWriter Writer
        {
            get { if (writer == null) writer = GetComponent<PicmapWriter>(); return writer; }
        }

        void Touched()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying && Writer != null) UnityEditor.EditorUtility.SetDirty(Writer);
#endif
        }

        public string computeMethod
        {
            get { return Writer != null ? Writer.method : ownMethod; }
            set { if (Writer != null) { Writer.method = value; Touched(); } else ownMethod = value; }
        }
        public int computeDimensions
        {
            get { return Writer != null ? Writer.dimensions : ownDimensions; }
            set { if (Writer != null) { Writer.dimensions = value; Touched(); } else ownDimensions = value; }
        }
        public int computeNeighbours
        {
            get { return Writer != null ? Writer.neighbours : ownNeighbours; }
            set { if (Writer != null) { Writer.neighbours = value; Touched(); } else ownNeighbours = value; }
        }
        public float computeMinDistance
        {
            get { return Writer != null ? Writer.minDistance : ownMinDistance; }
            set { if (Writer != null) { Writer.minDistance = value; Touched(); } else ownMinDistance = value; }
        }
        public Vector3 computeWeights
        {
            get { return Writer != null ? Writer.planeWeights : ownWeights; }
            set { if (Writer != null) { Writer.planeWeights = value; Touched(); } else ownWeights = value; }
        }
        [Tooltip("Interface scale. 0: chosen from the screen height.")]
        public float uiScale = 0f;
        public Color background = Color.black;

        [Tooltip("A dataset was opened: its folder name.")]
        [FormerlySerializedAs("onCollectionOpened")]
        public TextEvent onDatasetOpened = new TextEvent();
        [Tooltip("Another map is shown: its name.")]
        public TextEvent onMapChanged = new TextEvent();
        [Tooltip("An item was clicked: its number (-1: none).")]
        public ItemEvent onItemPicked = new ItemEvent();
        [Tooltip("The selection changed: how many items it holds.")]
        public ItemEvent onSelectionChanged = new ItemEvent();

        [Serializable]
        public class SavedContour
        {
            public string name;
            public string map;
            public float[] x;        // the outline, in the map's own coordinates (2-D maps)
            public float[] y;
            public int[] items;
        }

        [Serializable]
        public class GroupFile
        {
            public string dataset;
            public SavedContour[] groups;
        }

        [Serializable]
        public class SavedLabel
        {
            public int item;
            public string label;
        }

        [Serializable]
        public class Export
        {
            public string dataset;
            public SavedLabel[] labels;
            public SavedContour[] contours;
        }

        // -- data ---------------------------------------------------------------
        PicmapSource src;
        [NonSerialized] PicIndex index;
        [NonSerialized] PicIndexEntry opening;
        [NonSerialized] PicDataset ds;
        string status = "", error = "";
        readonly Dictionary<string, Vector3[]> maps = new Dictionary<string, Vector3[]>();
        readonly Dictionary<string, float[]> honesty = new Dictionary<string, float[]>();
        [NonSerialized] int[][] cat;
        [NonSerialized] float[][] num;
        [NonSerialized] int[] label;
        [NonSerialized] float[] pcs;
        [NonSerialized] int[] nn;
        [NonSerialized] Texture2D[] atlasTex;
        [NonSerialized] Color32[][] atlasPix;            // the pictures as loaded, before any contrast change
        Vector3 gain = Vector3.one;      // each colour of the pictures multiplied by this...
        float brightness = 1f;           // ...and all three by this: shown at once, the data untouched

        // -- what is shown ------------------------------------------------------
        Camera cam;
        readonly PicmapCloud cloud = new PicmapCloud();
        [NonSerialized] Vector3[] cur, from, to;
        float anim = 1f;
        string mapName = "";
        bool livePca;
        readonly int[] pcAxis = { 0, 1, -1 };
        float yaw, pitch, zoom = 1.25f, rotateSpeed = 6f, pointPx = 5f, morph;
        Vector2 pan;
        bool outreachTurn, pictures, names = true, dirty = true, explore, playMorph;
        string morphTarget = "";
        Rect view = new Rect(0, 0, 100, 100);

        // -- colour -------------------------------------------------------------
        const int ByLabel = -1, ByHonesty = -2;
        int colorBy = ByLabel;
        [NonSerialized] bool[] hidden = new bool[0];
        [NonSerialized] int[] counts = new int[0];
        [NonSerialized] Color32[] color;
        [NonSerialized] float[] scale;

        // -- filters ------------------------------------------------------------
        /// <summary>A filter on one value of the items: a number kept between min and max, or a category with
        /// some of its classes left out (by name, so it holds across datasets that share the value).</summary>
        [Serializable]
        public class PicFilter
        {
            public string field;
            public float min, max;
            public string[] off = new string[0];
        }

        [NonSerialized] bool[] kept;        // passes every filter

        /// <summary>How many items pass the filters (all of them with none).</summary>
        public int KeptCount { get; private set; }

        /// <summary>True when item i passes every filter.</summary>
        public bool Kept(int i) { return kept == null || i < 0 || i >= kept.Length || kept[i]; }

        /// <summary>The filter on a value, or null.</summary>
        public PicFilter FilterOn(string field)
        {
            foreach (PicFilter f in filters) if (f != null && f.field == field) return f;
            return null;
        }

        /// <summary>A filter on a value, letting everything through to start with (a number's whole range).</summary>
        public PicFilter AddFilter(string field)
        {
            PicFilter f = FilterOn(field);
            if (f != null) return f;
            int k = FieldIndex(field);
            f = new PicFilter { field = field };
            if (k >= 0) { f.min = ds.fields[k].min; f.max = ds.fields[k].max; }
            filters.Add(f);
            FiltersChanged();
            return f;
        }

        /// <summary>A number kept between min and max.</summary>
        public void FilterRange(string field, float min, float max)
        {
            int k = FieldIndex(field);
            if (k < 0 || ds.fields[k].type != "number") return;
            PicFilter f = AddFilter(field);
            f.min = min; f.max = max;
            FiltersChanged();
        }

        /// <summary>One class of a category shown or left out.</summary>
        public void FilterClass(string field, string category, bool shown)
        {
            if (FieldIndex(field) < 0) return;
            PicFilter f = AddFilter(field);
            List<string> off = new List<string>(f.off ?? new string[0]);
            off.Remove(category);
            if (!shown) off.Add(category);
            f.off = off.ToArray();
            FiltersChanged();
        }

        /// <summary>The filter on a value removed.</summary>
        public void RemoveFilter(string field)
        {
            filters.RemoveAll(f => f == null || f.field == field);
            FiltersChanged();
        }

        public void ClearFilters()
        {
            filters.Clear();
            FiltersChanged();
        }

        int FieldIndex(string field)
        {
            if (ds == null || ds.fields == null) return -1;
            for (int k = 0; k < ds.fields.Length; k++) if (ds.fields[k].name == field) return k;
            return -1;
        }

        void FiltersChanged()
        {
            Recolor();
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(this);
#endif
            if (Changed != null) Changed();
        }

        // which items pass every filter: an item with no value for a filtered number does not, one with no class does
        void Refilter()
        {
            int n = ds.n;
            if (kept == null || kept.Length != n) kept = new bool[n];
            for (int i = 0; i < n; i++) kept[i] = true;
            foreach (PicFilter f in filters)
            {
                int k = f != null ? FieldIndex(f.field) : -1;
                if (k < 0) continue;
                PicField field = ds.fields[k];
                if (field.type == "number" && num[k] != null)
                {
                    float[] v = num[k];
                    for (int i = 0; i < n; i++) if (!(v[i] >= f.min && v[i] <= f.max)) kept[i] = false;
                }
                else if (field.type == "category" && cat[k] != null && field.categories != null && f.off != null && f.off.Length > 0)
                {
                    bool[] left = new bool[field.categories.Length];
                    foreach (string o in f.off) { int c = Array.IndexOf(field.categories, o); if (c >= 0) left[c] = true; }
                    int[] codes = cat[k];
                    for (int i = 0; i < n; i++) { int c = codes[i]; if (c >= 0 && c < left.Length && left[c]) kept[i] = false; }
                }
            }
            if (tlArrival != null && tlPos >= 0f && tlArrival.Length == n)
                for (int i = 0; i < n; i++) if (tlArrival[i] > tlUntil) kept[i] = false;     // the timeline has not reached it yet
            int count = 0;
            for (int i = 0; i < n; i++) if (kept[i]) count++;
            KeptCount = count;
        }


        // -- selection, contours ------------------------------------------------
        [NonSerialized] bool[] sel;
        readonly List<int> selList = new List<int>();
        int focus = -1, tool, selMode;
        readonly List<Vector2> lasso = new List<Vector2>();
        [NonSerialized] Vector2[] lastOutline;
        readonly List<SavedContour> contours = new List<SavedContour>();
        Texture2D meanTex;
        readonly List<Action> deferred = new List<Action>();

        // -- what other scripts and the Inspector may ask -----------------------------
        public PicIndexEntry[] Datasets { get { return index != null ? index.datasets : null; } }
        public PicDataset Dataset { get { return ds; } }
        public string MapName { get { return ds != null ? mapName : ""; } }
        public bool HasPictures { get { return cloud.HasPictures; } }
        public string Status { get { return status; } }
        public string Error { get { return error; } }
        public int Picked { get { return focus; } }
        public IList<int> Selection { get { return selList.AsReadOnly(); } }
        public bool Computing { get { return job != null; } }

        // -- clusters of the map shown, found and named -------------------------------------------
        public class Tag
        {
            public Vector3 at;       // the middle of the cluster, in the map's own space
            public float spread;     // how far its items lie from that middle, typically
            public string text;
            public Color colour;
            public int[] items;
        }

        readonly List<Tag> tags = new List<Tag>();
        string tagsFor = "", tagField = "";

        /// <summary>The clusters found by TagClusters, while the map they were found on is the one shown.</summary>
        public IList<Tag> Tags { get { return tags.AsReadOnly(); } }
        bool TagsShown { get { return ds != null && tags.Count > 0 && !livePca && !Presenting && tagsFor == mapName; } }

        public void ClearTags()
        {
            tags.Clear();
            tagsFor = "";
            dirty = true;
        }

        /// <summary>Finds the dense groups of the map shown and names each after what most of its items are: by the
        /// value that colours the map if it is a class, else by the dataset's own class, else "cluster 1, 2...".
        /// Dense groups: the map is cut into small cells, the cells holding their share of items are kept, and
        /// cells that touch make one group. No setting; small groups (under 0.4 % of the items) are left out.</summary>
        public void TagClusters()
        {
            if (ds == null || to == null || livePca) return;
            Vector3[] p = anim < 1f ? to : cur;
            int n = p.Length;
            bool flat = Flat();
            int G = flat ? 72 : 28, D = flat ? 2 : 3;
            Vector3 lo = p[0], hi = p[0];
            for (int i = 1; i < n; i++) { lo = Vector3.Min(lo, p[i]); hi = Vector3.Max(hi, p[i]); }
            Vector3 span = hi - lo;
            float cell = Mathf.Max(span.x, Mathf.Max(span.y, flat ? 0f : span.z), 1e-6f) / G;
            int Gz = flat ? 1 : G + 1, Gs = G + 1;
            int[] count = new int[Gs * Gs * Gz];
            int[] cellOf = new int[n];
            for (int i = 0; i < n; i++)
            {
                int x = Mathf.Min(G, (int)((p[i].x - lo.x) / cell)), y = Mathf.Min(G, (int)((p[i].y - lo.y) / cell));
                int z = flat ? 0 : Mathf.Min(G, (int)((p[i].z - lo.z) / cell));
                cellOf[i] = (z * Gs + y) * Gs + x;
                count[cellOf[i]]++;
            }
            int used = 0;
            foreach (int c in count) if (c > 0) used++;
            float need = Mathf.Max(2f, 0.3f * n / Mathf.Max(1, used));         // a cell with less is thin air between groups
            int[] group = new int[count.Length];
            int groups = 0;
            Stack<int> stack = new Stack<int>();
            for (int c0 = 0; c0 < count.Length; c0++)
            {
                if (count[c0] < need || group[c0] != 0) continue;
                groups++;
                group[c0] = groups;
                stack.Push(c0);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    int x = c % Gs, y = (c / Gs) % Gs, z = c / (Gs * Gs);
                    for (int dz = D == 3 ? -1 : 0; dz <= (D == 3 ? 1 : 0); dz++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int xx = x + dx, yy = y + dy, zz = z + dz;
                                if (xx < 0 || yy < 0 || zz < 0 || xx >= Gs || yy >= Gs || zz >= Gz) continue;
                                int o = (zz * Gs + yy) * Gs + xx;
                                if (count[o] < need || group[o] != 0) continue;
                                group[o] = groups;
                                stack.Push(o);
                            }
                }
            }
            List<int>[] members = new List<int>[groups + 1];
            for (int g = 1; g <= groups; g++) members[g] = new List<int>();
            for (int i = 0; i < n; i++) if (group[cellOf[i]] > 0 && scale[i] > 0f) members[group[cellOf[i]]].Add(i);

            // what names a cluster: the value chosen, else the classes colouring the map, else the dataset's own class
            int[] codes = null;
            string[] nm = new string[0];
            tagField = "";
            if (tagBy == "labels") { codes = label; nm = ds.choices; tagField = "your labels"; }
            for (int f = 0; f < ds.fields.Length && codes == null && !string.IsNullOrEmpty(tagBy); f++)
                if (ds.fields[f].type == "category" && ds.fields[f].name == tagBy) { codes = cat[f]; nm = ds.fields[f].categories; tagField = ds.fields[f].Shown; }
            if (codes == null)
            {
                codes = ColorCodes(); nm = ColorNames();
                tagField = colorBy == ByLabel ? "your labels" : colorBy >= 0 ? ds.fields[colorBy].Shown : "";
            }
            if (codes == null || nm.Length == 0 || (codes == label && Array.TrueForAll(label, l => l < 0)))
            {
                codes = null; tagField = "";
                for (int f = 0; f < ds.fields.Length && codes == null; f++)
                    if (ds.fields[f].type == "category" && (ds.fields[f].name == ds.default_color || ds.default_color == "")) { codes = cat[f]; nm = ds.fields[f].categories; tagField = ds.fields[f].Shown; }
                for (int f = 0; f < ds.fields.Length && codes == null; f++)
                    if (ds.fields[f].type == "category") { codes = cat[f]; nm = ds.fields[f].categories; tagField = ds.fields[f].Shown; }
            }
            tags.Clear();
            List<int> order = new List<int>();
            for (int g = 1; g <= groups; g++) if (members[g].Count >= Mathf.Max(20, 0.004f * n)) order.Add(g);
            order.Sort((a, b) => members[b].Count.CompareTo(members[a].Count));
            int rank = 0, unnamed = 0, minimum = Mathf.Max(20, Mathf.RoundToInt(0.004f * n));
            foreach (int g in order)
            {
                if (++rank > 60) break;
                List<int> m = members[g];
                Vector3 mid = Vector3.zero;
                foreach (int i in m) mid += p[i];
                Tag t = new Tag { at = mid / m.Count, items = m.ToArray(), text = "cluster " + rank, colour = new Color(0.75f, 0.78f, 0.84f) };
                if (codes == null) { tags.Add(t); continue; }
                int[] votes = new int[nm.Length + 1];
                foreach (int i in m) votes[codes[i] >= 0 && codes[i] < nm.Length ? codes[i] : nm.Length]++;
                int top = 0;
                for (int k = 1; k < nm.Length; k++) if (votes[k] > votes[top]) top = k;
                float share = (float)votes[top] / m.Count;
                if (votes[top] > 0 && share >= 0.6f)
                {
                    // the name, and how much of the group it is when that is not nearly all of it
                    t.text = nm[top].Replace('_', ' ') + (share < 0.9f ? "  " + Mathf.RoundToInt(100f * share) + " %" : "");
                    t.colour = Palette(top);
                    tags.Add(t);
                    continue;
                }
                // A group that is not mostly one class: classes that touch on the map come out as one dense group.
                // Each class with a real part of it gets its own tag, at the middle of its own items there.
                int floor = Mathf.Max(minimum, Mathf.RoundToInt(0.1f * m.Count)), parts = 0;
                for (int k = 0; k < nm.Length; k++)
                {
                    if (votes[k] < floor) continue;
                    List<int> part = new List<int>();
                    Vector3 pm = Vector3.zero;
                    foreach (int i in m) if (codes[i] == k) { part.Add(i); pm += p[i]; }
                    tags.Add(new Tag { at = pm / part.Count, items = part.ToArray(), text = nm[k].Replace('_', ' ') + "  " + Mathf.RoundToInt(100f * part.Count / m.Count) + " %", colour = Palette(k) });
                    parts++;
                }
                if (votes[nm.Length] >= Mathf.Max(floor, 0.5f * m.Count) || parts == 0)
                {
                    // mostly items with no class: a group the classes do not explain
                    List<int> rest = new List<int>();
                    Vector3 rm = Vector3.zero;
                    foreach (int i in m) if (codes[i] < 0 || codes[i] >= nm.Length) { rest.Add(i); rm += p[i]; }
                    if (rest.Count > 0) tags.Add(new Tag { at = rm / rest.Count, items = rest.ToArray(), text = "no class " + (++unnamed) + "  " + Mathf.RoundToInt(100f * rest.Count / m.Count) + " %", colour = new Color(0.6f, 0.62f, 0.68f) });
                    else { t.text = "mixed " + rank; tags.Add(t); }
                }
            }
            foreach (Tag t in tags)
            {
                float sq = 0f;
                int stride = Mathf.Max(1, t.items.Length / 400);
                int used2 = 0;
                for (int k = 0; k < t.items.Length; k += stride) { sq += (p[t.items[k]] - t.at).sqrMagnitude; used2++; }
                t.spread = Mathf.Sqrt(sq / Mathf.Max(1, used2));
            }
            tagsFor = mapName;
            names = true;
            status = tags.Count + " clusters tagged on " + MapOf(mapName).title + " " + MapOf(mapName).dims + "-D";
            dirty = true;
        }

        /// <summary>Each tagged cluster becomes a collection of that name (kept, highlighted, exported like the others).</summary>
        public void TagsToCollections()
        {
            if (!TagsShown) return;
            Dictionary<string, int> seen = new Dictionary<string, int>();
            foreach (Tag t in tags)
            {
                int k;
                seen.TryGetValue(t.text, out k);
                seen[t.text] = k + 1;
                SavedContour c = new SavedContour { name = k == 0 ? t.text : t.text + " (" + (k + 1) + ")", map = mapName, items = t.items, x = new float[0], y = new float[0] };
                contours.RemoveAll(o => o.name == c.name);
                contours.Add(c);
            }
            SaveGroups();
            status = tags.Count + " collections made from the clusters";
        }

        /// <summary>The groups made from selections (name, items, outline), kept on this machine per dataset.</summary>
        public IList<SavedContour> Collections { get { return contours.AsReadOnly(); } }

        /// <summary>Selects (highlights) a group's items; "" clears the selection.</summary>
        public void HighlightCollection(string name)
        {
            if (ds == null) return;
            shownGroup = -1;
            for (int g = 0; g < contours.Count; g++) if (contours[g].name == name) shownGroup = g;
            if (shownGroup < 0) { ClearSelection(); return; }
            int keep = shownGroup;
            Select(new List<int>(contours[keep].items), 0);
            shownGroup = keep;
        }

        /// <summary>Makes a group of the current selection and returns its name ("" when nothing is selected).</summary>
        public string NewCollection()
        {
            if (ds == null || selList.Count == 0) return "";
            SaveContour(lastOutline == null);
            shownGroup = contours.Count - 1;
            return contours[shownGroup].name;
        }

        static string GroupPath(string folder)
        {
            return Path.Combine(Application.persistentDataPath, "picmap_collections_" + folder + ".json");
        }

        void SaveGroups()
        {
            if (ds == null) return;
            try
            {
                GroupFile f = new GroupFile { dataset = ds.folder, groups = contours.ToArray() };
                File.WriteAllText(GroupPath(ds.folder), JsonUtility.ToJson(f));
            }
            catch (Exception e) { error = "could not save the groups: " + e.Message; }
        }

        void LoadGroups()
        {
            contours.Clear();
            shownGroup = -1;
            string path = GroupPath(ds.folder);
            if (!File.Exists(path)) return;
            try
            {
                GroupFile f = JsonUtility.FromJson<GroupFile>(File.ReadAllText(path));
                if (f != null && f.groups != null)
                    foreach (SavedContour c in f.groups)
                    {
                        if (c == null || c.items == null) continue;
                        bool fits = true;
                        foreach (int i in c.items) if (i < 0 || i >= ds.n) fits = false;
                        if (fits) contours.Add(c);
                    }
            }
            catch (Exception e) { Debug.LogWarning("Picmap: could not read " + path + " (" + e.Message + ")"); }
        }
        public Camera ViewCamera { get { return cam; } }

        /// <summary>How many Item windows are open in the editor: while there is one, the item under the mouse is
        /// shown there and not in a card over the map.</summary>
        public static int ItemViews;

        /// <summary>How many Compute windows or overlays are open in the editor: while there is one, the Settings
        /// panel leaves computing to it.</summary>
        public static int ComputeViews;

        [Tooltip("The card of the item under the mouse, drawn over the map. Off: only the Item panel shows it.")]
        public bool hoverCard = true;

        bool CardOverMap { get { return hoverCard && ItemViews <= 0; } }

        /// <summary>The outreach presentation is on: the map fills the view, turning, with one slider between
        /// its 3-D and its flat form. Always so for a shape dataset; switched on and off for the others.</summary>
        public bool Presenting { get { return ds != null && explore && (ds.mode == "outreach" || presenting); } }

        /// <summary>Starts the outreach presentation of a standard dataset: its 3-D map morphing into its flat one.</summary>
        public void StartOutreach()
        {
            if (ds == null || ds.mode == "outreach") return;
            PicMap now = MapOf(mapName), m3 = null, m2 = null;
            foreach (PicMap m in ds.maps)
            {
                if (!string.IsNullOrEmpty(m.group) || m.method == "shape") continue;
                bool better = m.method == now.method;
                if (m.dims == 3 && (m3 == null || better)) m3 = m;
                if (m.dims == 2 && (m2 == null || better)) m2 = m;
            }
            if (m3 == null || m2 == null) { status = "this dataset has no 3-D map and flat map to go between"; return; }
            string a = m3.name, b = m2.name;
            beforeOutreach = new ViewBefore
            {
                map = mapName, live = livePca, axes = (int[])pcAxis.Clone(), yaw = yaw, pitch = pitch, zoom = zoom, pan = pan,
                shift = turnShift, kept = pivotKept, keptAt = pivotKeptAt, anchor = anchor, anchorKey = anchorKey, planes = Planes
            };
            Run(LoadMap(ds.folder, ds, a, v => { }, e => error = e));
            Run(LoadMap(ds.folder, ds, b, v => { }, e => error = e));
            if (!maps.ContainsKey(a) || !maps.ContainsKey(b)) return;
            maps[Turned] = TurnedOnto(maps[a], maps[b]);
            morphFrom = Turned; morphTarget = b;
            presenting = true; explore = true; playMorph = true; outreachTurn = true;
            morph = 0f; shownMorph = -1f; anim = 1f; livePca = false;
            zoom = 1.85f; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0;
            ClearSelection();
            dirty = true;
        }

        const string Turned = "(3-D, turned onto the flat map)";

        /// <summary>The 3-D positions turned (a rotation, nothing else) so that seen from the front they lie as
        /// close as possible to the flat ones: then going from one to the other flattens the cloud, where two
        /// unrelated layouts would cross through each other.</summary>
        static Vector3[] TurnedOnto(Vector3[] solid, Vector3[] flat)
        {
            int n = Mathf.Min(solid.Length, flat.Length);
            double[] m = new double[6];                          // sum of solid (3) x flat (2)
            for (int i = 0; i < n; i++)
            {
                Vector3 p = solid[i]; Vector3 q = flat[i];
                m[0] += p.x * q.x; m[1] += p.x * q.y;
                m[2] += p.y * q.x; m[3] += p.y * q.y;
                m[4] += p.z * q.x; m[5] += p.z * q.y;
            }
            // the closest pair of perpendicular unit axes to m: m (m'm)^(-1/2)
            double sa = m[0] * m[0] + m[2] * m[2] + m[4] * m[4], sb = m[0] * m[1] + m[2] * m[3] + m[4] * m[5], sc = m[1] * m[1] + m[3] * m[3] + m[5] * m[5];
            double det = Math.Max(sa * sc - sb * sb, 1e-30), root = Math.Sqrt(det), t = Math.Sqrt(sa + sc + 2 * root);
            double ra = (sa + root) / t, rb = sb / t, rc = (sc + root) / t, rdet = Math.Max(ra * rc - rb * rb, 1e-30);
            double ia = rc / rdet, ib = -rb / rdet, ic = ra / rdet;
            Vector3 x = new Vector3((float)(m[0] * ia + m[1] * ib), (float)(m[2] * ia + m[3] * ib), (float)(m[4] * ia + m[5] * ib));
            Vector3 y = new Vector3((float)(m[0] * ib + m[1] * ic), (float)(m[2] * ib + m[3] * ic), (float)(m[4] * ib + m[5] * ic));
            if (x.sqrMagnitude < 1e-12f || y.sqrMagnitude < 1e-12f) return (Vector3[])solid.Clone();
            x.Normalize();
            y = (y - Vector3.Dot(y, x) * x).normalized;
            Vector3 z = Vector3.Cross(x, y);
            Vector3[] turned = new Vector3[solid.Length];
            for (int i = 0; i < solid.Length; i++) turned[i] = new Vector3(Vector3.Dot(solid[i], x), Vector3.Dot(solid[i], y), Vector3.Dot(solid[i], z));
            return turned;
        }

        public void StopOutreach()
        {
            if (!presenting) return;
            presenting = false; playMorph = false;
            ViewBefore b = beforeOutreach;
            beforeOutreach = null;
            if (b != null)
            {
                // the view as it was before: its map (or components), its turn, zoom and place, its layout
                yaw = b.yaw; pitch = b.pitch; zoom = b.zoom; pan = panGoal = b.pan;
                turnShift = b.shift; pivotKept = b.kept; pivotKeptAt = b.keptAt; anchor = b.anchor; anchorKey = b.anchorKey;
                Array.Copy(b.axes, pcAxis, 3);
                if (b.live) ShowPca();
                else
                {
                    Vector3[] back;
                    if (cur != null && maps.TryGetValue(b.map, out back)) { mapName = b.map; Glide(back); }
                    if (b.planes != PlaneLayout.One) SetPlanes(b.planes);
                }
                FollowViewer();
            }
            else
            {
                Vector3[] back;
                if (cur != null && maps.TryGetValue(mapName, out back)) Glide(back);
            }
            dirty = true;
        }

        class ViewBefore
        {
            public string map;
            public bool live, kept;
            public int[] axes;
            public float yaw, pitch, zoom;
            public Vector2 pan;
            public Vector3 shift, keptAt, anchor;
            public int anchorKey;
            public PlaneLayout planes;
        }
        ViewBefore beforeOutreach;

        /// <summary>Fired in the editor whenever something was drawn or done, so a window showing the viewer repaints.</summary>
        public static event Action Changed;

        /// <summary>Fired in the editor when a click on the map in a Scene view selected the viewer's object.</summary>
        public static event Action<PicmapViewer> SelectedInScene;

        /// <summary>The editor window that shows the viewer, or null: then the Game view does. While a window
        /// drives it, its camera renders only into that window.</summary>
        public void SetWindow(UnityEngine.Object w)
        {
            if (window == w) return;
            window = w;
            if (cam != null) cam.enabled = !offstage && window == null && !stoodDown && InGameView;
            dirty = true;
        }

        /// <summary>The whole interface drawn into a window of w x h pixels: `renderView` draws the map into the
        /// given area (in interface units, with the scale), `line` draws one line of an overlay.</summary>
        public void DrawWindow(float w, float h, Action<Rect, float> renderView, Action<Vector2, Vector2, Color> line)
        {
            if (cam == null) return;
            viewRenderer = renderView;
            lineDrawer = line;
            try { Gui(w, h, true); }
            finally { viewRenderer = null; lineDrawer = null; }
        }
        public string ComputeStatus { get { return job != null ? job.stage + "  " + Mathf.RoundToInt(100f * job.progress) + " %" : ""; } }

        /// <summary>Work for this map done in the background somewhere else - a refit by a server, say: what it
        /// is now and how far (0..1; below 0: under way, how far unknown). Empty: none. Map panels show it.</summary>
        public string BackgroundTask { get; set; } = "";
        public float BackgroundProgress { get; set; } = -1f;

        /// <summary>Background work on this map, its own (a map being computed here) first: what, and how far
        /// (below 0: unknown). False when there is none.</summary>
        public bool Busy(out string what, out float progress)
        {
            if (job != null) { what = job.stage; progress = job.progress; return true; }
            what = BackgroundTask ?? "";
            progress = BackgroundProgress;
            return what.Length > 0;
        }

        /// <summary>Works out a map here, from the items' pictures (or their stored components when there
        /// are none), as the compute* fields say. It runs in the background and is shown as it forms.</summary>
        public void Compute()
        {
            if (ds == null) return;
            CancelCompute();
            float[] X; int d;
            if (!Features(out X, out d)) { error = "This dataset has neither pictures nor components to compute a map from."; return; }
            string m = computeMethod == "pca" ? "pca" : computeMethod == "tsne" ? "tsne" : "umap";
            int D = Mathf.Clamp(computeDimensions, 2, 3);
            bool parts = m != "pca" && atlasTex != null && !ds.glyph;
            Vector3 w = new Vector3(Mathf.Max(0f, computeWeights.x), Mathf.Max(0f, computeWeights.y), Mathf.Max(0f, computeWeights.z));
            if (parts && w == Vector3.zero) { error = "Give at least one colour plane a weight above 0."; return; }
            string mix = parts ? "_w" + w.x.ToString("0.##") + "-" + w.y.ToString("0.##") + "-" + w.z.ToString("0.##") : "";
            liveName = m == "pca" ? "here_pca" + D : m == "tsne" ? "here_tsne" + D + "_p" + computeNeighbours + mix
                     : "here_umap" + D + "_n" + computeNeighbours + "_d" + computeMinDistance.ToString("0.##") + mix;
            liveMix = parts ? "planes " + w.x.ToString("0.##") + " / " + w.y.ToString("0.##") + " / " + w.z.ToString("0.##") : "";
            liveTo = new Vector3[ds.n];
            liveShown = false;
            jobSeen = 0;
            error = "";
            job = new PicmapCompute(X, ds.n, d, m, D, computeNeighbours, computeMinDistance);
            if (parts)
            {
                job.partWeights = new[] { w.x, w.y, w.z };
                job.partNames = ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
            }
            job.Start();
        }

        public void CancelCompute()
        {
            queue.Clear();
            queueRunning = false;
            liveSilent = false;
            if (job == null) return;
            job.cancel = true;
            job = null;
            status = "";
        }

        /// <summary>One row of values per item, from its picture. A glyph (white on nothing): its 28 x 28 levels at
        /// most. A colour picture: its red, green and blue planes kept apart, 16 x 16 each at most, since the
        /// three planes are three measurements (three wavelets, three bands...) and not one brightness.</summary>
        bool Features(out float[] X, out int d, float[] timeWindows = null)
        {
            X = null; d = 0;
            int n = ds.n;
            if (atlasTex != null)
            {
                int planes = ds.glyph ? 1 : 3;
                int t = ds.atlases[0].tile, f = Mathf.Max(1, Mathf.CeilToInt(t / (ds.glyph ? 28f : 16f))), side = t / f;
                int per1 = side * side;
                d = per1 * planes;
                X = new float[n * d];
                float per = 1f / (255f * f * f);
                for (int a = 0; a < ds.atlases.Length; a++)
                {
                    if (atlasPix[a] == null)
                    {
                        try { atlasPix[a] = atlasTex[a].GetPixels32(0); }
                        catch (Exception) { X = null; return false; }
                    }
                    Color32[] pix = atlasPix[a];
                    PicAtlas at = ds.atlases[a];
                    int W = atlasTex[a].width, H = atlasTex[a].height;
                    for (int inside = 0; inside < at.count; inside++)
                    {
                        int i = at.first + inside;
                        if (i >= n) break;
                        int x0 = (inside % at.columns) * t, y0 = H - (inside / at.columns + 1) * t;
                        for (int y = 0; y < side; y++)
                            for (int x = 0; x < side; x++)
                            {
                                float r = 0f, g = 0f, b = 0f, al = 0f;
                                for (int yy = 0; yy < f; yy++)
                                    for (int xx = 0; xx < f; xx++)
                                    {
                                        Color32 c = pix[(y0 + y * f + yy) * W + x0 + x * f + xx];
                                        r += c.r; g += c.g; b += c.b; al += c.a;
                                    }
                                int o = i * d + y * side + x;
                                if (ds.glyph) X[o] = al * per;
                                else { X[o] = r * per; X[o + per1] = g * per; X[o + 2 * per1] = b * per; }
                            }
                    }
                }
                if (pictureAxes != null) FixRange(ref X, ref d, n, side, planes);
                if (pictureAxes != null && timeWindows != null && timeWindows.Length > 0) FixTime(ref X, ref d, n, d / (planes * side), side, planes, timeWindows);
                return true;
            }
            if (pcs != null && ds.n_pcs > 0) { X = (float[])pcs.Clone(); d = ds.n_pcs; return true; }
            return false;
        }

        /// <summary>Every picture laid on the one upright range all the dataset's pictures cover (a fixed frequency
        /// axis), before any map is computed from them. A picture is a tile cut around its item and covers its own
        /// band: taken as they are, the same row would be one frequency in one picture and another in the next,
        /// and a map would sort items by how they were cut. Rows outside a picture's band stay dark.</summary>
        void FixRange(ref float[] X, ref int d, int n, int side, int planes)
        {
            int rows = 2 * side, perTile = side * side, perFixed = rows * side;
            bool log = ds.picture_axes.y != null && ds.picture_axes.y.log && axesLo.y > 0f && axesHi.y > axesLo.y;
            float span = log ? Mathf.Log(axesHi.y / axesLo.y) : Mathf.Max(axesHi.y - axesLo.y, 1e-9f);
            float[] F = new float[n * perFixed * planes];
            for (int i = 0; i < n; i++)
            {
                float b0 = pictureAxes[4 * i + 2], b1 = pictureAxes[4 * i + 3];
                float lo = log ? Mathf.Log(Mathf.Max(b0, 1e-9f) / axesLo.y) / span : (b0 - axesLo.y) / span;
                float hi = log ? Mathf.Log(Mathf.Max(b1, 1e-9f) / axesLo.y) / span : (b1 - axesLo.y) / span;
                float mid = (lo + hi) / 2f;
                int nearest = Mathf.Clamp((int)(mid * rows), 0, rows - 1);
                bool any = false;
                for (int pass = 0; pass < 2 && !any; pass++)
                    for (int r = 0; r < rows; r++)
                    {
                        float c = (r + 0.5f) / rows;
                        bool inside = pass == 0 ? c >= lo && c <= hi : r == nearest;      // a band thinner than a row: its nearest row
                        if (!inside) continue;
                        any = true;
                        int src = Mathf.Clamp((int)((c - lo) / Mathf.Max(hi - lo, 1e-9f) * side), 0, side - 1);
                        for (int p = 0; p < planes; p++)
                            Array.Copy(X, i * d + p * perTile + src * side, F, i * perFixed * planes + p * perFixed + r * side, side);
                    }
            }
            X = F;
            d = perFixed * planes;
        }

        /// <summary>True when the pictures have their own time (or other) axis across: each covers its own stretch of it,
        /// and a mapping can lay them all on one fixed window of it (FixTime).</summary>
        public bool HasTimeAxis { get { return pictureAxes != null && atlasTex != null && ds.picture_axes != null && ds.picture_axes.x != null; } }

        /// <summary>What the pictures' axis across is called and measured in: "time in the window (s)".</summary>
        public string TimeAxisName { get { return HasTimeAxis ? ds.picture_axes.x.title + (string.IsNullOrEmpty(ds.picture_axes.x.unit) ? "" : " (" + ds.picture_axes.x.unit + ")") : ""; } }

        /// <summary>Every picture laid on one fixed time window, `window` seconds about its middle, as FixRange lays
        /// them on one frequency range. A picture covers its own stretch of time (0.1 s for a blip, the whole 2 s
        /// for a long glitch) on as many columns as any other: taken as they are, a short glitch is stretched and a
        /// long one squeezed, and a map sorts them by how they were cut. On the fixed window a second is as many
        /// columns in every picture: a short glitch is narrow, a long one is cut to the window; time outside the
        /// picture stays dark. Each column of the window is the mean of the picture's columns it covers.
        /// Several windows (time slices: 0.5, 1, 2, 4 s) lay each picture on each of them, side by side: a blip is
        /// seen finely on the shortest, a long glitch whole on the longest, and the map is made from all of them.
        /// They are kept plane by plane - each plane's slices together - so that a plane alone, or a pair, is
        /// still a part of the values; each slice at half the rows and columns of a single window, so that the
        /// four together are as many values as one.</summary>
        void FixTime(ref float[] X, ref int d, int n, int rows, int side, int planes, float[] windows)
        {
            int W = windows.Length;
            bool one = W == 1;
            int cols = one ? 2 * side : side, pair = one || rows % 2 != 0 ? 1 : 2, rowsOut = rows / pair;
            int perIn = rows * side, perSlice = rowsOut * cols, perPlane = W * perSlice;
            float[] F = new float[n * perPlane * planes];
            for (int i = 0; i < n; i++)
            {
                float x0 = pictureAxes[4 * i], x1 = pictureAxes[4 * i + 1];
                float span = Mathf.Max(x1 - x0, 1e-6f), srcW = span / side;
                for (int k = 0; k < W; k++)
                {
                    float window = windows[k], colW = window / cols, start = 0.5f * (x0 + x1) - 0.5f * window;
                    for (int c = 0; c < cols; c++)
                    {
                        float ta = start + c * colW, tb = ta + colW;
                        if (tb <= x0 || ta >= x1) continue;
                        int s0 = Mathf.Clamp(Mathf.FloorToInt((ta - x0) / srcW), 0, side - 1), s1 = Mathf.Clamp(Mathf.FloorToInt((tb - x0) / srcW), 0, side - 1);
                        for (int s = s0; s <= s1; s++)
                        {
                            float w = (Mathf.Min(tb, x0 + (s + 1) * srcW) - Mathf.Max(ta, x0 + s * srcW)) / colW / pair;
                            if (w <= 0f) continue;
                            for (int p = 0; p < planes; p++)
                            {
                                int from = i * d + p * perIn + s, to = (i * planes + p) * perPlane + k * perSlice + c;
                                for (int r = 0; r < rows; r++) F[to + (r / pair) * cols] += w * X[from + r * side];
                            }
                        }
                    }
                }
            }
            X = F;
            d = perPlane * planes;
        }

        /// <summary>The time slices a mapping can be made with at once: 0.5, 1, 2 and 4 s.</summary>
        public static readonly float[] TimeSlices = { 0.5f, 1f, 2f, 4f };

        /// <summary>The time windows in a mapping's options: "t1" one window, "t0.5+1+2+4" four slices; none: empty.</summary>
        static float[] Windows(string options)
        {
            Match m = Regex.Match(options ?? "", @"(?:^|\s)t([0-9.+]+)");
            List<float> w = new List<float>();
            if (m.Success)
                foreach (string part in m.Groups[1].Value.Split('+'))
                {
                    float v;
                    if (float.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 0f) w.Add(v);
                }
            return w.ToArray();
        }

        /// <summary>The background computation's newest positions, shown as they come.</summary>
        void FollowCompute()
        {
            PicmapCompute j = job;
            bool finished = j.done;                         // read before the last look at its positions
            if (liveSilent)
            {
                if (!finished) { status = "making " + MakingStatus; return; }
                j.Take(ref jobSeen, liveTo);
                job = null;
                liveSilent = false;
                if (j.error != null) { error = "could not make the map: " + j.error; status = ""; queueRunning = false; queue.Clear(); return; }
                Made(j);
                status = "";
                NextInQueue();
                return;
            }
            if (ds != null && j.Take(ref jobSeen, liveTo))
            {
                if (!liveShown)
                {
                    liveShown = true;
                    List<PicMap> all = new List<PicMap>();
                    foreach (PicMap m in ds.maps) if (m.name != liveName) all.Add(m);
                    PicMap made = new PicMap();
                    made.name = liveName;
                    made.title = j.method == "pca" ? "PCA" : j.method == "tsne" ? "t-SNE" : "UMAP";
                    made.method = j.method;
                    made.dims = j.dims;
                    made.settings = (pictureAxes != null && atlasTex != null ? "fixed " + (ds.picture_axes.y != null && !string.IsNullOrEmpty(ds.picture_axes.y.title) ? ds.picture_axes.y.title : "range") + ", " : "") + (j.method == "pca" ? "from the pictures" : j.method == "tsne" ? "perplexity " + j.neighbours : j.neighbours + " neighbours, min. distance " + j.minDistance.ToString("0.##") + (liveMix.Length > 0 ? ", " + liveMix : ""));
                    made.group = "computed";
                    made.file = "";
                    made.quality = -1f;
                    all.Add(made);
                    ds.maps = all.ToArray();
                    if (j.variance != null) variances[liveName] = j.variance;
                    maps[liveName] = liveTo;
                    mapName = liveName;
                    livePca = false;
                    Glide(liveTo);
                    if (colorBy == ByHonesty) SetColorBy(ColourId(""));
                    onMapChanged.Invoke(mapName);
                }
                else if (mapName == liveName && !livePca)
                {
                    if (anim >= 1f) Array.Copy(liveTo, cur, cur.Length);
                    SetAxes(liveTo);
                    dirty = true;
                }
            }
            if (!finished) { status = "computing here: " + j.stage + "  " + Mathf.RoundToInt(100f * j.progress) + " %"; return; }
            job = null;
            if (j.error != null) { error = "could not compute the map: " + j.error; status = ""; }
            else status = (j.method == "pca" ? "PCA" : j.method == "tsne" ? "t-SNE" : "UMAP") + " " + j.dims + "-D computed here in " + j.seconds.ToString("0.0") + " s";
        }

        // -- the frame around the map ---------------------------------------------------
        void SetAxes(Vector3[] p)
        {
            axes.Set(p, Flat(), AxisNames());
            dirty = true;
        }

        /// <summary>The zoom that shows the whole frame with its texts: a box needs more room than a rectangle.</summary>
        float HomeZoom()
        {
            return Flat() ? 1.45f : 1.85f;
        }

        string[] AxisNames()
        {
            string[] names = { "x", "y", "z" };
            if (spaceShown)
            {
                string[] ch = ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
                for (int a = 0; a < 3; a++) names[a] = "concentration of " + ch[a];
                return names;
            }
            PicMap m = MapOf(mapName);
            float[] share = null;
            if (!livePca && m.method == "pca" && !variances.TryGetValue(m.name, out share)) share = ds.pc_variance;
            for (int a = 0; a < 3; a++)
            {
                if (livePca || m.method == "pca")
                {
                    int k = livePca ? pcAxis[a] : a;
                    if (k < 0) continue;
                    float[] v = livePca ? ds.pc_variance : share;
                    names[a] = "component " + (k + 1) + (v != null && k < v.Length ? "  (" + (100f * v[k]).ToString("0.0") + " %)" : "");
                }
                else if (m.method == "umap") names[a] = "UMAP " + (a + 1);
                else if (m.method == "tsne") names[a] = "t-SNE " + (a + 1);
            }
            return names;
        }

        /// <summary>Opens a dataset by its folder name; "" goes back to the list.</summary>
        public void OpenDataset(string folder)
        {
            dataset = folder ?? "";
            applyFields = true;
        }

        /// <summary>Reads the data folder again.</summary>
        public void Reload()
        {
            if (!isActiveAndEnabled) return;
            OnDisable();
            OnEnable();
        }

        // -----------------------------------------------------------------------
        readonly PicmapAxes axes = new PicmapAxes();
        readonly PicmapAxes spinAxis = new PicmapAxes();       // outreach: the axis the shape turns about
        readonly Dictionary<string, float[]> variances = new Dictionary<string, float[]>();
        PicmapCompute job;
        int jobSeen, hover = -1, sceneHover = -1, shownGroup = -1;
        [NonSerialized] Vector3[] liveTo;
        [NonSerialized] float[] pictureAxes;         // per item: left, right, bottom, top of its picture
        Vector2 axesLo, axesHi;                      // the range all the pictures lie in, along x and along y

        [Tooltip("An item's picture is drawn on the same upright axis for every item (the whole range the dataset's pictures cover), at its own place on it: two pictures can then be compared by where they lie. Off: each picture fills the frame, on its own range.")]
        public bool fixedPictureRange = true;

        [Tooltip("What names the clusters when they are tagged: a class value's name, or \"labels\". Empty: what colours the map.")]
        public string tagBy = "";

        [Tooltip("Size of a picture, in the map's units (the map is about 2 across).")]
        [Range(0.005f, 0.3f)]
        public float pictureSize = 0.05f;

        [Tooltip("Dots have a size on the map and grow as you zoom in (Point Size: their size at the first zoom). Off: always Point Size pixels.")]
        public bool pointsGrow = true;

        [Tooltip("The class names (or the clusters' tags) on the map.")]
        public bool showLabels = true;

        /// <summary>The configuration shown, by its title: a set of maps made together from the pictures (each plane
        /// alone, and the planes together in 2-D and 3-D) by the Picmap Writer. Empty: the dataset's own maps.</summary>
        public string mapSet = "";
        /// <summary>How the configuration's maps are placed: one map, the planes side by side, or the RGB box.</summary>
        public PlaneLayout layout = PlaneLayout.One;
        [Range(2, 3)] public int dimensions = 2;

        [Tooltip("RGB box: the map of the three planes together, in 3-D, inside the box. Off: only the three walls, joined to one another.")]
        public bool showInside = true;

        [Tooltip("RGB box: inside, each item at the sum of its places on the walls of the planes on (R on xy, G on yz, B on zx; per axis, the mean of the walls that have it) - joined to them by straight lines. Off: the 3-D map made from the planes on.")]
        public bool insideSum = true;

        [Tooltip("RGB cube: the 3-D map of another mapping inside (a classifier's, say), each item joined to its places on the walls. Empty: as Inside Sum says.")]
        public string insideMapping = "";

        [Tooltip("The map and its interface fill the Game view (and a build's screen). Off: the map is shown only where a Map Panel on a Canvas shows it.")]
        public bool gameView = true;

        /// <summary>Something else shows the map in the Game view (an outreach scene's Canvas): while one or more
        /// say so, the viewers stay out of it. Not saved: it lasts while they are there (take on enable, give back
        /// on disable).</summary>
        public static void TakeGameView(object by) { if (gameViewTakers.Add(by)) GameViewChanged(); }
        public static void GiveGameView(object by) { if (gameViewTakers.Remove(by)) GameViewChanged(); }
        public static bool GameViewTaken { get { return gameViewTakers.Count > 0; } }
        static readonly HashSet<object> gameViewTakers = new HashSet<object>();
        static void GameViewChanged() { foreach (PicmapViewer v in openViewers) if (v != null && v.cam != null) v.cam.enabled = !v.offstage && v.window == null && !v.stoodDown && v.InGameView; }
        bool InGameView { get { return gameView && gameViewTakers.Count == 0; } }

        [Tooltip("The map turns slowly on its own. Any use of the map (the mouse over it, a click, the wheel, a key) pauses it; it turns again after Pause Time.")]
        [FormerlySerializedAs("autoRotate")]
        public bool attractMode;

        [Tooltip("Attract Mode: seconds without using the map before it turns again.")]
        [FormerlySerializedAs("attractAfter")]
        [Range(0f, 60f)]
        public float pauseTime = 10f;

        [Tooltip("Attract Mode: how fast the map turns, in degrees per second.")]
        [Range(0.5f, 30f)]
        public float attractSpeed = 4f;

        float lastTouched = -1e9f;
        int focusDrawn = -1;
        bool turningWas;
        bool attractWas;

        /// <summary>The map is turning on its own now: Attract Mode is on, no item is held (a glitch clicked holds the
        /// map still, its frame shown) and the map has not been used for Pause Time.</summary>
        public bool Attracting { get { return attractMode && ds != null && !Presenting && focus < 0 && Time.realtimeSinceStartup - lastTouched >= pauseTime; } }

        /// <summary>Attract Mode on, turning at once.</summary>
        public void StartAttract()
        {
            attractMode = attractWas = true;
            lastTouched = -1e9f;
            dirty = true;
        }

        /// <summary>The map was used: Attract Mode pauses for Pause Time.</summary>
        public void Touch(bool wake)
        {
            lastTouched = Time.realtimeSinceStartup;
        }
        float dotHalf;

        [Tooltip("A double click on an item brings it to the middle of the view (the Map window, the Game view, a Scene view).")]
        public bool centreOnClick = true;
        Vector2 panGoal;
        bool panGliding;
        bool zoomGliding, turnGliding;        // the zoom, and the turn, easing to a goal (a fit, the first view)
        float zoomGoal, yawGoal, pitchGoal;

        string liveMix = "";
        string liveName = "", mapApplied = "";
        bool liveShown, hoverStale;
        Vector2 hoverMouse;
        bool presenting, faceFront;
        string morphFrom = "shape";
        int selStamp;
        bool applyFields, guiSeen, drawn;
        int busy, lastPicked = -1;
        float screenW, screenH, lastTick, clock, drawnHalf, drawnPx = 5f, facingHalf, shownMorph = -1f;
        Vector3 drawnRight = Vector3.right, drawnUp = Vector3.up;
        Camera facing;
        Vector3 facingEye;
        [NonSerialized] UnityEngine.Object window;
        Action<Rect, float> viewRenderer;
        Action<Vector2, Vector2, Color> lineDrawer;
        string rootRead = "";
        bool emptyShown;                 // startEmpty as the dataset's points were last hidden (or shown again) for it

        /// <summary>The data folder named is not on this machine (a copy of the project without its data, whose
        /// folders are not in the repository): the editor offers a .picmap or the project's own data.</summary>
        public bool DataMissing { get; private set; }

        /// <summary>The data folder as read, its whole path (StreamingAssets/Picmap when none is named); a web
        /// address for one on the web.</summary>
        public string DataFolder { get; private set; } = "";

        /// <summary>Shows the datasets of `root` ("" for the project's own, StreamingAssets/Picmap), its index read
        /// again, and opens `folder` of them ("" for their list); a start from zero ends.</summary>
        public void UseData(string root, string folder)
        {
            dataRoot = root ?? "";
            dataset = folder ?? "";
            rootRead = null;                     // read again, even the same folder: a dataset may have come into it
            startEmpty = false;
            applyFields = true;
            if (Changed != null) Changed();
        }

        /// <summary>Starts from zero: the open dataset's maps stay - a live source places its detections on them - but
        /// its own points are hidden and the live points taken away, so the map is made of the live detections that
        /// come next. A dataset opened meanwhile has its points hidden too.</summary>
        public void StartFromZero()
        {
            ClearLive();
            startEmpty = true;
            emptyShown = false;                  // the next tick hides the points (again, if started already), keeping what came meanwhile
            applyFields = true;
            if (Changed != null) Changed();
        }

        /// <summary>Back to the data: a start from zero ends and the dataset's own points are shown again (the live
        /// detections stay).</summary>
        public void ShowData()
        {
            startEmpty = false;
            applyFields = true;
            if (Changed != null) Changed();
        }

        // startEmpty turned on or off (by StartFromZero, ShowData, UseData, the Inspector, a script or an Undo): the
        // dataset's points hidden, or shown again. Only StartFromZero takes the live points away: the field alone,
        // an Undo or a Redo never does (nothing would bring them back). Run with the fields, between two passes of
        // the interface, as HideItems is.
        void FollowStartEmpty()
        {
            if (startEmpty == emptyShown) return;
            emptyShown = startEmpty;
            itemsHidden = startEmpty;
            dirty = true;
        }

        // Two viewers in the open scenes would draw over each other: each camera sees both maps, each draws its own
        // names. One shows - the one selected last, else the first enabled - and the others stand down.
        static readonly List<PicmapViewer> openViewers = new List<PicmapViewer>();
        static PicmapViewer showing;
        bool stoodDown;

        [SerializeField, HideInInspector] bool offstage;

        /// <summary>A viewer of no scene: an editor window's own (the Picmap window, when the open scene has none),
        /// on a hidden object far from everything. It is drawn only where it is asked to be (DrawWindow, DrawPanel):
        /// not in the Game view, not in a Scene view (no backdrop, no grid hidden, no mouse taken), and no viewer of
        /// a scene stands down for it. Set before it is enabled.</summary>
        public bool Offstage
        {
            get { return offstage; }
            set { offstage = value; if (cam != null) cam.enabled = !offstage && window == null && !stoodDown && InGameView; }
        }

        /// <summary>The viewer that shows its map when several are open; null when none is.</summary>
        public static PicmapViewer Showing
        {
            get
            {
#if UNITY_EDITOR
                GameObject sel = UnityEditor.Selection.activeGameObject;
                PicmapViewer chosen = sel != null ? sel.GetComponent<PicmapViewer>() : null;
                if (chosen != null && openViewers.Contains(chosen)) showing = chosen;
#endif
                if (showing != null && showing.isActiveAndEnabled) return showing;
                showing = null;
                foreach (PicmapViewer v in openViewers) if (v != null && v.isActiveAndEnabled) { showing = v; break; }
                return showing;
            }
        }

        // standing down hides the whole drawing and the camera; coming back draws again
        bool StandDown()
        {
            bool down = !offstage && Showing != this;
            if (drawRoot != null && drawRoot.activeSelf == down) drawRoot.SetActive(!down);
            if (down == stoodDown) return down;
            stoodDown = down;
            if (cam != null) cam.enabled = !offstage && window == null && !down && InGameView;
            dirty = true;
            return down;
        }

        [Tooltip("Frames a second at most in Play, when nothing else caps them (no VSync, no target frame rate set): the map does not need more, and an uncapped Game view keeps the machine's fans going. 0: no cap.")]
        public int frameRate = 60;

        void OnEnable()
        {
            if (Application.isPlaying && frameRate > 0 && Application.targetFrameRate <= 0 && QualitySettings.vSyncCount == 0)
                Application.targetFrameRate = frameRate;
            Close();                     // a script reload hands back half of the old state: start clean
            // the points hidden or shown again as Start Empty says (a saved scene, a script reload, an Undo or a Redo,
            // after which Unity enables the viewer again); a hiding it did not make (a list's filter) is left as it is
            if (startEmpty || emptyShown) { emptyShown = !startEmpty; FollowStartEmpty(); }
            if (!offstage && !openViewers.Contains(this)) openViewers.Add(this);       // (one offstage is no scene's: no other stands down for it)
            stoodDown = false;
            GameObject c = new GameObject("PicmapCamera");
            c.hideFlags = HideFlags.HideAndDontSave;
            c.transform.SetParent(transform, false);
            cam = c.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = background;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 200f;
            cam.depth = 100;
            cam.enabled = !offstage && window == null && InGameView;
            cam.transform.localPosition = new Vector3(0f, 0f, -50f);
            lastTick = Time.realtimeSinceStartup;
            busy = 0;
            RenderPipelineManager.beginCameraRendering += FaceSrp;
            Camera.onPreCull += Face;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorApplication.update += EditorTick;
            UnityEditor.SceneView.beforeSceneGui += SceneInput;
            UnityEditor.SceneView.duringSceneGui += OnScene;
#endif
            ReadIndex();
        }

        void OnDisable()
        {
            openViewers.Remove(this);
            if (showing == this) showing = null;
#if UNITY_EDITOR
            KeepView();
#endif
            RenderPipelineManager.beginCameraRendering -= FaceSrp;
            Camera.onPreCull -= Face;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
            UnityEditor.SceneView.beforeSceneGui -= SceneInput;
            UnityEditor.SceneView.duringSceneGui -= OnScene;
            RestoreSceneGrids();
#endif
            StopAllCoroutines();
            Close();
            deferred.Clear();
            index = null;
            if (cam != null) PicmapCloud.Kill(cam.gameObject);
            if (drawRoot != null) PicmapCloud.Kill(drawRoot);
            drawRoot = null;
            cam = null;
            PicmapCloud.Kill(white); PicmapCloud.Kill(dark); PicmapCloud.Kill(lineMat);
            PicmapCloud.Kill(flatUp); PicmapCloud.Kill(flatOver); PicmapCloud.Kill(flatDown); PicmapCloud.Kill(flatField); PicmapCloud.Kill(ownSkin);
            ownSkin = null;
            panel = null;
            guiSeen = false;
        }

        void OnValidate()
        {
            applyFields = true;
            if (cam != null) cam.enabled = !offstage && window == null && !stoodDown && InGameView;
        }

        void ReadIndex()
        {
            index = null;
            error = "";
            DataMissing = false;
            rootRead = dataRoot ?? "";
            string root = string.IsNullOrEmpty(dataRoot) ? Application.streamingAssetsPath + "/Picmap" : dataRoot;
            // a folder given without its whole path is the project's own (beside Assets): a scene then opens the
            // same on another machine
            if (!string.IsNullOrEmpty(dataRoot) && !dataRoot.Contains("://") && !System.IO.Path.IsPathRooted(dataRoot))
                root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath), dataRoot)).Replace('\\', '/');
            src = new PicmapSource(root);
            // the folder and the index.json the source reads on this machine (a file:// address too); null on the web
            string folder = src.LocalFolder(""), idx = src.LocalFolder("index.json");
            if (folder != null) folder = folder.TrimEnd('/');
            DataFolder = folder ?? root;
            if (!Application.isPlaying && !src.Local)
            {
                error = "A web address is read in play mode only: " + root;
                return;
            }
            // no folder named and none in the default place: a viewer with no reference map (a live source's points
            // alone), not an error; a folder named but missing still is one
            if (string.IsNullOrEmpty(dataRoot) && idx != null && !System.IO.File.Exists(idx)) return;
            // a folder named but not on this machine: said plainly, with the ways on (in the editor)
            if (idx != null && !System.IO.Directory.Exists(folder))
            {
                DataMissing = true;
                error = "The data folder \"" + dataRoot + "\" is not on this machine (" + folder + "). Data folders are not in the project's repository: open a .picmap of its maps (the project shares one in share/: drop it here, or Picmap > Open .picmap...), or use the project's own data.";
                return;
            }
            // a folder that is there but is no data folder: one dataset's own folder, say, named instead of the one above it
            if (idx != null && !System.IO.File.Exists(idx))
            {
                error = "There is no index.json in the data folder \"" + dataRoot + "\" (" + folder + ")" +
                        (System.IO.File.Exists(folder + "/dataset.json")
                            ? ": it is one dataset's own folder. Name the folder above it, " + System.IO.Path.GetDirectoryName(folder) + ", which lists its datasets."
                            : ". A data folder lists its datasets in index.json.");
                return;
            }
            status = "reading " + root;
            // an answer for a folder no longer named (a web address still being read when another was named) is dropped
            PicmapSource reading = src;
            Run(src.Json<PicIndex>("index.json", i => { if (src != reading) return; index = i; status = ""; applyFields = true; },
                e => { if (src != reading) return; error = "No data found. Put a picmap data folder in Assets/StreamingAssets/Picmap (" + e + ")"; status = ""; }));
        }

        /// <summary>Playing: a coroutine. In the editor: run to its end at once (local folders are read at once).</summary>
        void Run(IEnumerator routine)
        {
            if (Application.isPlaying) StartCoroutine(Busy(routine));
            else Drain(Busy(routine));
        }

        IEnumerator Busy(IEnumerator routine)
        {
            busy++;
            yield return routine;
            busy--;
        }

        static void Drain(IEnumerator e)
        {
            while (e.MoveNext())
            {
                IEnumerator inner = e.Current as IEnumerator;
                if (inner != null) Drain(inner);
            }
        }

        void Close()
        {
            CancelCompute();
            ForgetGained();
            pictureAxes = null;
            tags.Clear();
            tagsFor = "";
            Unlink();
            cloud.Clear();
            ForgetLive();
            ForgetFull();
            ForgetReference();
            axes.Clear();
            spinAxis.Clear();
            variances.Clear();
            hover = -1;
            sceneHover = -1;
            ds = null;
            opening = null;
            cur = null;
            explore = false;
            presenting = false;
            morphFrom = "shape";
            drawn = false;
            maps.Clear();
            honesty.Clear();
            contours.Clear();
            selList.Clear();
            focus = -1;
            wholeOf.Clear();
            summary = null;
            if (atlasTex != null) foreach (Texture2D t in atlasTex) PicmapCloud.Kill(t);
            atlasTex = null;
            atlasPix = null;
            PicmapCloud.Kill(meanTex);
            meanTex = null;
        }

        // -- the Inspector's fields <-> what is shown ------------------------------------
        void Apply()
        {
            applyFields = false;
            pauseTime = Mathf.Clamp(pauseTime, 0f, 60f);
            Touch(true);                                 // a setting changed: Attract Mode pauses
            if (attractMode && !attractWas) lastTouched = -1e9f;   // ... unless it is Attract Mode being ticked: it turns at once
            attractWas = attractMode;
            if ((dataRoot ?? "") != rootRead) { Close(); ReadIndex(); }
            FollowStartEmpty();
            if (index == null || index.datasets == null) return;
            string open = ds != null ? ds.folder : "";
            if ((dataset ?? "") != open)
            {
                if (string.IsNullOrEmpty(dataset)) { Close(); return; }
                if (ds != null) { map = ""; colourBy = ""; }      // they named the other dataset's map and value
                foreach (PicIndexEntry e in index.datasets)
                    if (e.folder == dataset) { Run(OpenAndExplore(e)); return; }
                Close();
                error = "No dataset called " + dataset + " in " + src.root;
                return;
            }
            if (ds == null) return;
            string m = string.IsNullOrEmpty(map) ? ds.default_map : map;
            if (m != mapApplied && HasMap(ds, m)) { mapApplied = m; ShowMap(m); }   // only when the field itself changed
            int by = ColourId(colourBy);
            if (by != colorBy) SetColorBy(by);
            else Recolor();                              // the filters may have been changed in the Inspector
            pictures = showPictures && cloud.HasPictures;
            pointPx = pointSize;
            names = showLabels;
            if (cam != null) cam.backgroundColor = background;
            dirty = true;
        }

        /// <summary>What the interface changed is written back, so the Inspector shows it and the scene keeps it.</summary>
        void Remember()
        {
            if (ds == null || busy > 0 || applyFields) return;
            string m = string.IsNullOrEmpty(map) ? ds.default_map : map;
            bool passing = livePca || MapOf(mapName).group == "computed";      // made here: gone at the next start, not kept
            bool same = dataset == ds.folder && (passing || m == mapName) && ColourId(colourBy) == colorBy &&
                        (!cloud.HasPictures || showPictures == pictures) && Mathf.Abs(pointSize - pointPx) < 0.01f && showLabels == names;
            if (same) return;
            dataset = ds.folder;
            if (!passing && m != mapName) { map = mapName; mapApplied = mapName; }
            if (ColourId(colourBy) != colorBy) colourBy = colorBy == ByLabel ? "labels" : colorBy == ByHonesty ? "honesty" : ds.fields[colorBy].name;
            if (cloud.HasPictures) showPictures = pictures;
            pointSize = pointPx;
            showLabels = names;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        int ColourId(string name)
        {
            if (name == "labels") return ByLabel;
            if (name == "honesty") return ByHonesty;
            for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == name) return f;
            for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == ds.default_color) return f;
            return ByLabel;
        }

        static bool HasMap(PicDataset d, string name)
        {
            foreach (PicMap m in d.maps) if (m.name == name) return true;
            return false;
        }

        IEnumerator OpenAndExplore(PicIndexEntry entry)
        {
            yield return Open(entry, map);
            if (ds == null || opening != entry) yield break;
            explore = true;
            playMorph = ds.mode == "outreach";
            outreachTurn = ds.mode == "outreach" || presenting;      // an outreach dataset turns from the start
            int by = ColourId(colourBy);
            if (by != colorBy) SetColorBy(by);
            else Recolor();                              // the filters may have been changed in the Inspector
            pictures = showPictures && cloud.HasPictures;
            pointPx = pointSize;
            dirty = true;
            ShowRequest();       // the mapping chosen last time (else the first of the list), if its maps are there
#if UNITY_EDITOR
            RestoreView();
#endif
        }

#if UNITY_EDITOR
        // A script reload (the editor recompiling, Play mode) rebuilds the viewer from nothing: the item held, the
        // selection and how the map is turned and placed are kept for it in the editor's session, and given back
        // once the dataset is open again.
        [Serializable]
        class KeptView
        {
            public string dataset;
            public int focus = -1, anchorKey;
            public int[] selected;
            public float yaw, pitch, zoom;
            public Vector2 pan;
            public Vector3 turnShift, pivotKeptAt, anchor;
            public bool pivotKept;
            public Quaternion anchorRot;
        }

        string KeptKey { get { return "Picmap.view." + GetInstanceID(); } }

        void KeepView()
        {
            if (ds == null || cur == null) return;
            UnityEditor.SessionState.SetString(KeptKey, JsonUtility.ToJson(new KeptView
            {
                dataset = ds.folder, focus = focus, selected = selList.ToArray(), yaw = yaw, pitch = pitch, zoom = zoom, pan = pan,
                turnShift = turnShift, pivotKept = pivotKept, pivotKeptAt = pivotKeptAt, anchor = anchor, anchorKey = anchorKey, anchorRot = anchorRot
            }));
        }

        void RestoreView()
        {
            string kept = UnityEditor.SessionState.GetString(KeptKey, "");
            if (kept.Length == 0) return;
            UnityEditor.SessionState.EraseString(KeptKey);
            KeptView k = JsonUtility.FromJson<KeptView>(kept);
            if (k == null || ds == null || cur == null || k.dataset != ds.folder) return;
            focus = k.focus < cur.Length ? k.focus : -1;
            selList.Clear();
            if (k.selected != null)
                foreach (int i in k.selected) if (i >= 0 && i < cur.Length && !sel[i]) { sel[i] = true; selList.Add(i); }
            yaw = k.yaw; pitch = k.pitch; zoom = k.zoom; pan = panGoal = k.pan;
            turnShift = k.turnShift; pivotKept = k.pivotKept; pivotKeptAt = k.pivotKeptAt; anchor = k.anchor; anchorKey = k.anchorKey; anchorRot = k.anchorRot;
            if (focus >= 0) tab = 1;
            FollowViewer();
            Recolor();
            dirty = true;
        }
#endif

        // -- opening a dataset ----------------------------------------------------
        IEnumerator Open(PicIndexEntry entry, string wanted)
        {
            Close();
            opening = entry;
            error = "";
            status = "opening " + entry.name;
            PicDataset d = null;
            string fail = null;
            yield return src.Json<PicDataset>(entry.folder + "/dataset.json", v => d = v, e => fail = e);
            if (d == null) { error = fail; status = ""; yield break; }
            int n = d.n;
            // the Writer's list and maps, if it wrote any
            PicMappings w = null;
            yield return src.Json<PicMappings>(entry.folder + "/mappings.json", v => w = v, e => { });
            if (w == null || w.n != n) w = new PicMappings { n = n };
            w.Tidy();
            if (w.maps.Length > 0)
            {
                List<PicMap> all = new List<PicMap>(d.maps);
                foreach (PicMap m in w.maps) if (m != null && !all.Exists(o => o.name == m.name)) all.Add(m);
                d.maps = all.ToArray();
            }
            cat = new int[d.fields.Length][];
            num = new float[d.fields.Length][];
            for (int f = 0; f < d.fields.Length; f++)
            {
                int k = f;
                bool isCat = d.fields[k].type == "category";
                yield return src.Bytes(entry.folder + "/" + d.fields[k].file,
                    b => { if (isCat) cat[k] = PicmapSource.Ints(b); else num[k] = PicmapSource.Floats(b); }, e => fail = e);
            }
            atlasTex = null;
            atlasPix = null;
            if (d.atlases != null && d.atlases.Length > 0 && PicturesThere(entry.folder, d))
            {
                Texture2D[] tex = new Texture2D[d.atlases.Length];
                for (int a = 0; a < d.atlases.Length; a++)
                {
                    int k = a;
                    status = "opening " + entry.name + ": pictures " + (k + 1) + " / " + d.atlases.Length;
                    yield return src.Picture(entry.folder + "/" + d.atlases[k].file, t => tex[k] = t, e => fail = e);
                }
                bool all = true;
                foreach (Texture2D t in tex) if (t == null) all = false;
                if (all) { atlasTex = tex; atlasPix = new Color32[tex.Length][]; }
            }
            pcs = null;
            nn = null;
            if (d.n_pcs > 0) yield return src.Bytes(entry.folder + "/pcs.bytes", b => pcs = PicmapSource.Floats(b), e => fail = e);
            pictureAxes = null;
            if (d.picture_axes != null && !string.IsNullOrEmpty(d.picture_axes.file))
                yield return src.Bytes(entry.folder + "/" + d.picture_axes.file, b => pictureAxes = PicmapSource.Floats(b), e => fail = e);
            if (pictureAxes != null && pictureAxes.Length < 4 * n) pictureAxes = null;
            if (pictureAxes != null)
            {
                axesLo = new Vector2(float.MaxValue, float.MaxValue); axesHi = new Vector2(float.MinValue, float.MinValue);
                for (int i = 0; i < n; i++)
                {
                    axesLo = Vector2.Min(axesLo, new Vector2(pictureAxes[4 * i], pictureAxes[4 * i + 2]));
                    axesHi = Vector2.Max(axesHi, new Vector2(pictureAxes[4 * i + 1], pictureAxes[4 * i + 3]));
                }
            }
            if (d.k_neighbors > 0) yield return src.Bytes(entry.folder + "/neighbors.bytes", b => nn = PicmapSource.Ints(b), e => fail = e);
            Vector3[] first = null;
            string firstMap = !string.IsNullOrEmpty(wanted) && HasMap(d, wanted) ? wanted : d.default_map;
            yield return LoadMap(entry.folder, d, firstMap, v => first = v, e => fail = e);
            if (first == null) { error = fail; status = ""; yield break; }
            if (opening != entry) yield break;                    // another dataset was asked for meanwhile
            ds = d;
            if (startEmpty) itemsHidden = true;                   // started from zero: its maps, not its points
            written = w;
            featureX = null;
            label = PicmapSource.LoadLabels(ds);
            LoadGroups();
            LoadCachedMaps();
            sel = new bool[n];
            selList.Clear();
            focus = -1;
            color = new Color32[n];
            scale = new float[n];
            cur = (Vector3[])first.Clone();
            from = (Vector3[])first.Clone();
            to = first;
            anim = 1f;
            mapName = firstMap;
            livePca = false;
            morph = 0f;
            morphTarget = "";
            EndTimeline(false);
            gain = Vector3.one;
            brightness = 1f;
            cloud.Build(DrawRoot, n, atlasTex != null ? ds.atlases : null, atlasTex);
            axes.Build(DrawRoot);
            spinAxis.Build(DrawRoot);
            mapApplied = firstMap;
            SetAxes(first);
            pictures = false;
            yaw = 0f; pitch = 0f; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0; zoom = HomeZoom();
            colorBy = ByLabel;
            for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == ds.default_color) colorBy = f;
            SetColorBy(colorBy);
            status = fail != null ? "some files are missing: " + fail : "";
            if (ds.mode == "outreach")
            {
                foreach (PicMap m in ds.maps) if (m.method == "umap" && morphTarget == "") morphTarget = m.name;
                if (morphTarget != "") yield return LoadMap(entry.folder, ds, morphTarget, v => { }, e => status = "some files are missing: " + e);
                shownMorph = -1f;
            }
            onDatasetOpened.Invoke(ds.folder);
            onMapChanged.Invoke(mapName);
            yield return OpenReference(ds);         // a collection to draw under it, if it names one
        }

        IEnumerator LoadMap(string folder, PicDataset d, string name, Action<Vector3[]> ok, Action<string> err)
        {
            Vector3[] hit;
            if (maps.TryGetValue(name, out hit)) { ok(hit); yield break; }
            PicMap m = null;
            foreach (PicMap c in d.maps) if (c.name == name) m = c;
            if (m == null) { err("no map called " + name); yield break; }
            Vector3[] p = null;
            if (m.file != null && m.file.StartsWith("cache:"))
            {
                try { p = PicmapSource.Points(File.ReadAllBytes(Path.Combine(CacheFolder(), m.file.Substring(6)))); }
                catch (Exception e) { err(name + ": " + e.Message); yield break; }
            }
            else yield return src.Bytes(folder + "/" + m.file, b => p = PicmapSource.Points(b), err);
            if (p == null) yield break;
            maps[name] = p;
            ok(p);
        }

        /// <summary>A map's place in a short menu: "what it is made from/how" - e.g. "Pictures, three planes/t-SNE 3-D",
        /// "Classifier features/UMAP 2-D, 50 neighbours". The long description stays in the map's settings.</summary>
        public string MapMenuName(PicMap m)
        {
            if (m.method == "shape") return "The shape itself, 3-D";
            string how = m.title + " " + m.dims + "-D";
            string set = m.settings ?? "";
            Match nb = Regex.Match(set, @"(\d+) neighbours");
            string[] ch = ds != null && ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
            if (m.group == "computed") return "Computed here/" + how + (set.Length > 0 ? ", " + Regex.Replace(set, @",? ?planes [^,]*", "") : "");
            if (m.group == "planes")
            {
                Match one = Regex.Match(m.name, @"^plane(\d)_");
                if (one.Success) { int c = one.Groups[1].Value[0] - '0'; return "Pictures, one plane/" + (c < ch.Length ? ch[c] : "plane " + c) + "/" + how; }
                Match two = Regex.Match(m.name, @"^planes(\d)(\d)_");
                if (two.Success) return "Pictures, two planes/" + ch[two.Groups[1].Value[0] - '0'] + " + " + ch[two.Groups[2].Value[0] - '0'] + "/" + how;
                return "Pictures, three planes/" + how;
            }
            int cut = set.IndexOf(',');
            string from = cut > 0 && cut <= 40 ? char.ToUpperInvariant(set[0]) + set.Substring(1, cut - 1) : "Stored";
            if (m.group == "settings" && nb.Success) how += ", " + nb.Groups[1].Value + " neighbours";
            return from + "/" + how;
        }

        PicMap MapOf(string name)
        {
            foreach (PicMap m in ds.maps) if (m.name == name) return m;
            return ds.maps[0];
        }

        bool Flat()
        {
            if (ds == null) return true;
            if (Presenting) return morph > 0.999f;
            if (livePca) return pcAxis[2] < 0;
            if (spaceShown) return false;
            return MapOf(mapName).dims == 2;
        }

        // -- changing the map -------------------------------------------------------
        /// <summary>Glides to another of the dataset's maps, by its name (e.g. tsne3).</summary>
        public void ShowMap(string name)
        {
            if (ds != null) Run(ShowMapRoutine(name));
        }

        IEnumerator ShowMapRoutine(string name)
        {
            Vector3[] p = null;
            yield return LoadMap(ds.folder, ds, name, v => p = v, e => error = e);
            if (p == null) yield break;
            bool wasLinked = PlanesLinked;
            PlaneLayout layoutWas = planes;
            if (wasLinked) Unlink();
            if (spaceShown) { spaceShown = false; planes = PlaneLayout.One; }
            mapName = name;
            livePca = false;
            EndTimeline(true);
            Glide(p);
            if (colorBy == ByHonesty) SetColorBy(ByHonesty);
            onMapChanged.Invoke(mapName);
            // another of the three planes: it takes the middle, the two others stand beside it
            if (wasLinked && layoutWas == PlaneLayout.Walls && ds.maps != null && Array.Exists(ds.maps, m => m.name == name && m.group == "planes") && !rgbBusy)
            {
                rgbBusy = true;
                try { LinkThree(PlaneLayout.Walls); } finally { rgbBusy = false; }
            }
            else if (wasLinked && layoutWas != PlaneLayout.Walls && PlaneMaps().Exists(m => m.name == name)) { anim = 1f; Array.Copy(p, cur, cur.Length); LinkThree(layoutWas); }   // laid out as it was (in a row, as walls, superimposed)
        }

        // the RGB box's inside changed (other planes on): it glides there, the walls and the view staying as they are
        IEnumerator ShowInside(string name)
        {
            Vector3[] p = null;
            yield return LoadMap(ds.folder, ds, name, v => p = v, e => error = e);
            if (p == null || !PlanesLinked) yield break;
            mapName = name;
            Glide(p);
            onMapChanged.Invoke(mapName);
            dirty = true;
        }

        // -- the planes side by side: the same items shown three times, joined -----------------------
        // The map shown stays in the middle and is the one the mouse acts on; the maps of the two other planes
        // stand to its left and right. The item under the mouse, the one held and the selection are joined across
        // the three by lines: where an item of this map is in the two others.
        readonly PicmapCloud[] sideClouds = { new PicmapCloud(), new PicmapCloud(), new PicmapCloud() };
        readonly Vector3[][] sidePos = new Vector3[3][];
        readonly string[] sideNames = new string[3];
        const float SideStep = 2.9f;                  // side by side: a clear gap between the panels, for the middle one's names
        GameObject linkObject;
        Mesh linkMesh;
        Material linkMaterial;
        float zoomBeforePlanes = 1.45f;

        /// <summary>The planes are shown as three maps (in a row, as walls, or superimposed), joined.</summary>
        public bool PlanesLinked { get; private set; }

        /// <summary>How the three colour planes of the pictures are laid out, none of which computes anything anew:
        /// One: the map chosen, as it is. Row / Walls / Superimposed: the three single-plane maps, side by side,
        /// as three walls of a box, or turned and scaled onto one another. Space: each item at its concentration
        /// in the three planes, a box whose axes are the planes themselves.</summary>
        public enum PlaneLayout { One, Row, Walls, Superimposed, Space }

        PlaneLayout planes = PlaneLayout.One;
        public PlaneLayout Planes { get { return planes; } }
        public bool PlanesSuperimposed { get { return planes == PlaneLayout.Superimposed; } }
        public bool PlanesSpace { get { return planes == PlaneLayout.Space; } }

        // Which planes are on: a plane that is off has its colour taken out of the pictures and its map not drawn;
        // with a configuration shown as one map, the planes on are the planes its map is made from.
        [SerializeField, HideInInspector] bool[] planeShown = { true, true, true };
        public bool PlaneShown(int plane) { return plane >= 0 && plane < 3 && planeShown != null && planeShown.Length == 3 && planeShown[plane]; }
        /// <summary>Turns a plane on or off (all three may be off: the mapping's points are then hidden).</summary>
        public void ShowPlane(int plane, bool on)
        {
            if (planeShown == null || planeShown.Length != 3) planeShown = new[] { true, true, true };
            if (plane < 0 || plane > 2 || planeShown[plane] == on) return;
            planeShown[plane] = on;
            ForgetGained();
            dirty = true;
            facing = null;        // the Scene views draw it again too
        }
        /// <summary>The planes on, as bits: 1, 2, 4 for the first, second, third; 7 all three.</summary>
        public int PlanesOn
        {
            get { int m = 0; for (int c = 0; c < 3; c++) if (PlaneShown(c)) m |= 1 << c; return m; }
            set { for (int c = 0; c < 3; c++) ShowPlane(c, true); for (int c = 0; c < 3; c++) ShowPlane(c, (value & (1 << c)) != 0); }
        }
        /// <summary>Every plane shown again.</summary>
        public void ShowAllPlanes() { for (int c = 0; c < 3; c++) ShowPlane(c, true); }

        // The three planes' own colours, wherever a plane is drawn as itself.
        public static readonly Color32[] PlaneTint = { new Color32(235, 70, 70, 255), new Color32(70, 210, 90, 255), new Color32(90, 130, 255, 255) };

        /// <summary>Superimposed: how far, on average, an item of plane q's map lands from where the map shown
        /// has it, once that map is turned and scaled onto the map shown - as a share of the map's half-width.
        /// 0 would be the same map; near 1 is no agreement at all. Below 0 for the map shown itself.</summary>
        public float PlaneFit(int plane) { return plane >= 0 && plane < 3 ? planeFit[plane] : -1f; }
        readonly float[] planeFit = { -1f, -1f, -1f };
        float[] noScale;
        readonly Color32[][] planeColours = new Color32[3][];
        bool spaceShown;

        /// <summary>Lays the planes out one way or another; see <see cref="PlaneLayout"/>.</summary>
        public void SetPlanes(PlaneLayout layout)
        {
            if (ds == null) return;
            if (layout == PlaneLayout.One)
            {
                bool wasSpace = spaceShown;
                Unlink();
                if (wasSpace) { spaceShown = false; planes = PlaneLayout.One; ShowMap(mapName); }
                return;
            }
            if (layout == PlaneLayout.Space) { ShowPlaneSpace(); return; }
            LinkThree(layout);
        }

        // Each item at (its concentration in plane 0, in plane 1, in plane 2), 0 to 1 along each axis of a box:
        // the planes themselves are the axes, so where an item lies says which planes draw it sharply. Worked
        // out from the pictures here (AddPlaneValues) if the dataset does not have the values yet.
        // Not the shares of the light: the three add up to 1, so every item would lie on one flat triangle
        // (measured on the glitches: 0.00 % of the spread off it) and a box would show nothing a flat picture
        // does not. The concentrations are three separate measurements.
        void ShowPlaneSpace()
        {
            if (atlasTex == null || ds.glyph) { status = "this dataset has no colour pictures: no planes to lay out"; return; }
            if (!HasPlaneValues) AddPlaneValues();
            if (!HasPlaneValues) return;
            int[] field = new int[3];
            for (int c = 0; c < 3; c++) field[c] = Array.FindIndex(ds.fields, f => f.name == "plane_concentration_" + c);
            if (field[0] < 0 || field[1] < 0 || field[2] < 0 || num[field[0]] == null || num[field[1]] == null || num[field[2]] == null) { status = "the planes' concentrations are missing"; return; }
            Unlink();
            Vector3[] p = new Vector3[ds.n];
            for (int i = 0; i < ds.n; i++) p[i] = new Vector3(2f * num[field[0]][i] - 1f, 2f * num[field[1]][i] - 1f, 2f * num[field[2]][i] - 1f);
            planes = PlaneLayout.Space;
            spaceShown = true;
            livePca = false;
            Glide(p);
            faceFront = false;
            yaw = -32f; pitch = 22f;
            zoom = HomeZoom();
            pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0;
            dirty = true;
        }

        // A 2-D map turned, scaled, moved - and mirrored if that fits better - onto another, so that each item lands
        // as near as a similarity can bring it to where the other map has it: the least-squares fit of the complex
        // numbers w·p + t to q (and of w·conj(p) + t). Nothing about the maps is computed anew: this is a few
        // multiplications per item. `fit` is the mean distance an item is still off, over the other map's half-width.
        static Vector3[] AlignedOnto(Vector3[] p, Vector3[] q, out float fit)
        {
            int n = Mathf.Min(p.Length, q.Length);
            Vector3[] made = new Vector3[p.Length];
            fit = -1f;
            if (n == 0) return made;
            double px = 0, py = 0, qx = 0, qy = 0;
            for (int i = 0; i < n; i++) { px += p[i].x; py += p[i].y; qx += q[i].x; qy += q[i].y; }
            px /= n; py /= n; qx /= n; qy /= n;
            // w = sum(conj(p) q) / sum(|p|^2), once as p is and once mirrored (p -> conj p)
            double pp = 0, ar = 0, ai = 0, br = 0, bi = 0;
            for (int i = 0; i < n; i++)
            {
                double a = p[i].x - px, b = p[i].y - py, c = q[i].x - qx, d = q[i].y - qy;
                pp += a * a + b * b;
                ar += a * c + b * d; ai += a * d - b * c;       // conj(a + ib) (c + id)
                br += a * c - b * d; bi += a * d + b * c;       // (a + ib) (c + id): the mirrored p is a - ib
            }
            if (pp <= 0) return made;
            double wr = ar / pp, wi = ai / pp, vr = br / pp, vi = bi / pp;
            double offPlain = 0, offMirror = 0, half = 0;
            for (int i = 0; i < n; i++)
            {
                double a = p[i].x - px, b = p[i].y - py, c = q[i].x - qx, d = q[i].y - qy;
                double x1 = wr * a - wi * b - c, y1 = wr * b + wi * a - d;
                double x2 = vr * a + vi * b - c, y2 = vi * a - vr * b - d;    // w · conj(p)
                offPlain += Math.Sqrt(x1 * x1 + y1 * y1);
                offMirror += Math.Sqrt(x2 * x2 + y2 * y2);
                half = Math.Max(half, Math.Max(Math.Abs(c), Math.Abs(d)));
            }
            bool mirror = offMirror < offPlain;
            for (int i = 0; i < n; i++)
            {
                double a = p[i].x - px, b = p[i].y - py;
                double x = mirror ? vr * a + vi * b : wr * a - wi * b, y = mirror ? vi * a - vr * b : wr * b + wi * a;
                made[i] = new Vector3((float)(x + qx), (float)(y + qy), 0f);
            }
            fit = half > 0 ? (float)((mirror ? offMirror : offPlain) / n / half) : -1f;
            return made;
        }

        // The items of a plane's map in that plane's own colour (the map says which plane it is; the class
        // colour would say the same for all three), hidden items staying hidden.
        Color32[] TintedBy(int plane)
        {
            Color32[] made = planeColours[plane];
            if (made == null || made.Length != ds.n) planeColours[plane] = made = new Color32[ds.n];
            Color32 t = PlaneTint[Mathf.Clamp(plane, 0, 2)];
            for (int i = 0; i < made.Length; i++) { Color32 c = t; c.a = color[i].a; made[i] = c; }
            return made;
        }

        float[] NoScale { get { if (noScale == null || noScale.Length != ds.n) noScale = new float[ds.n]; return noScale; } }

        /// <summary>What the map shown is drawn with: its class colours, or - superimposed - its plane's colour.</summary>
        Color32[] MainColours() { return PlanesSuperimposed ? TintedBy(panelPlane[1]) : color; }
        bool InsideHidden { get { return itemsHidden || (PlanesLinked && PlanesAsWalls && !showInside); } }

        /// <summary>The dataset's own points not drawn (nor named, nor picked): the map is kept as fitted - items
        /// added while running are still placed on it and drawn - but it starts empty.</summary>
        [NonSerialized] public bool itemsHidden;

        /// <summary>The dataset's own points drawn or not (<see cref="itemsHidden"/>), the map drawn again.</summary>
        public void HideItems(bool hidden) { Touch(true); Later(() => { itemsHidden = hidden; dirty = true; }); }
        // no plane on, for a mapping made from the planes: its points hidden (the RGB cube keeps its walls)
        bool NoPlaneOn { get { return HasPlanes && PlanesOn == 0 && MappingIsPlanes(CurrentMapping); } }

        float[] MainScale() { return InsideHidden || NoPlaneOn || (PlanesLinked && !PlanesAsWalls && !planeShown[Mathf.Clamp(panelPlane[1], 0, 2)]) ? NoScale : scale; }

        /// <summary>True when the dataset also has the three planes together in 3-D (the RGB box needs it).</summary>
        public bool HasPlanesSum { get { return ds != null && PlanesSum() != null; } }

        /// <summary>True when the dataset has one flat map per plane of its pictures (group "planes").</summary>
        public bool HasPlaneMaps { get { return ds != null && PlaneMaps().Count == 3; } }

        List<PicMap> PlaneMaps()
        {
            // one flat map per plane, all made the same way: the way of the map shown if it is one of them, else UMAP
            List<PicMap> found = new List<PicMap>();
            if (ds == null) return found;
            string way = "umap";
            // the configuration of the map shown (else the first there is): its three single-plane maps
            string key = null;
            foreach (PicMap m in ds.maps) if (m.name == mapName) key = SetOf(m);
            if (key == null) foreach (PicMap m in ds.maps) if (OnePlane(m)) { key = SetOf(m); break; }
            for (int q = 0; q < 3; q++)
                foreach (PicMap m in ds.maps) if (OnePlane(m) && SetOf(m) == key && m.name.StartsWith("plane" + q + "_")) { found.Add(m); break; }
            return found;
        }

        /// <summary>The map of the three planes together, in 3-D, made the same way as the single-plane maps.</summary>
        PicMap PlanesSum()
        {
            List<PicMap> one = PlaneMaps();
            if (one.Count == 0) return null;
            string key = SetOf(one[0]);
            foreach (PicMap m in ds.maps) if (m.group == "planes" && m.dims == 3 && m.name.StartsWith("planes_") && SetOf(m) == key) return m;
            return null;
        }

        // -- configurations: sets of maps made together from the pictures, each under a title --------------------
        /// <summary>How a "planes" map was made. Maps written by tools/picmap_add_plane_maps.py before options were
        /// recorded were made with its defaults.</summary>
        static string OptionsOf(PicMap m)
        {
            if (!string.IsNullOrEmpty(m.options)) return m.options;
            return m.method == "umap" ? "n15 d0.1" : m.method == "tsne" ? "p30" : "";
        }

        static string Describe(string method, string options)
        {
            string t = method == "umap" ? "UMAP" : method == "tsne" ? "t-SNE" : "PCA";
            System.Text.RegularExpressions.Match n = System.Text.RegularExpressions.Regex.Match(options ?? "", @"n(\d+) d([0-9.]+)");
            System.Text.RegularExpressions.Match pp = System.Text.RegularExpressions.Regex.Match(options ?? "", @"p(\d+)");
            float rep = OptionValue(options, 'r', 1f);
            float[] windows = Windows(options);
            string slices = string.Join(", ", Array.ConvertAll(windows, w => w.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
            string more = (method == "umap" && rep != 1f ? ", repulsion " + rep.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "") +
                          (windows.Length == 1 ? ", time fixed to " + slices + " s" : windows.Length > 1 ? ", time slices " + slices + " s" : "");
            if (method == "umap" && n.Success) return t + ", " + n.Groups[1].Value + " neighbours, min. distance " + n.Groups[2].Value + more;
            if (method == "tsne" && pp.Success) return t + ", perplexity " + pp.Groups[1].Value + more;
            return t + more;
        }

        /// <summary>How a mapping is made, in a few letters: "n15 d0.1" (UMAP), "p30" (t-SNE), "" (PCA); then " r1.5"
        /// when UMAP's repulsion is not 1, " t0.5" when every picture is laid on a fixed time window of that many
        /// seconds, " t0.5+1+2+4" on the four time slices (timeWindow below 0) - left out at their defaults, so
        /// mappings made before keep their names.</summary>
        public static string Options(string method, int neighbours, float minDistance, int perplexity, float repulsion = 1f, float timeWindow = 0f)
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            string o = method == "umap" ? "n" + neighbours + " d" + minDistance.ToString("0.##", inv) : method == "tsne" ? "p" + perplexity : "";
            if (method == "umap" && Mathf.Abs(repulsion - 1f) > 1e-4f) o += " r" + repulsion.ToString("0.##", inv);
            if (timeWindow > 0f) o += " t" + timeWindow.ToString("0.##", inv);
            else if (timeWindow < 0f) o += " t" + string.Join("+", Array.ConvertAll(TimeSlices, w => w.ToString("0.##", inv)));
            return o.Trim();
        }

        // one option's value: "r1.5" -> 1.5; `none` when it is not there
        static float OptionValue(string options, char key, float none)
        {
            Match m = Regex.Match(options ?? "", @"(?:^|\s)" + key + @"([0-9.]+)");
            float v;
            return m.Success && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : none;
        }

        /// <summary>The configuration a map belongs to: its title, or for maps made without one, how they were made.</summary>
        public static string SetOf(PicMap m)
        {
            if (m.group != "planes") return null;
            return !string.IsNullOrEmpty(m.set) ? m.set : Describe(m.method, OptionsOf(m));
        }

        // -- mappings: the viewer's list, kept by the Picmap Writer ------------------------------------------------
        PicMappings written;

        static string DimsOut(string name) { return Regex.Replace(name ?? "", @"(?<=[a-z])[23](?=$|_)", ""); }

        /// <summary>The mapping a map belongs to: a set of maps made together from the pictures (each plane, each
        /// pair, all three, in 2-D and 3-D), or one of the dataset's own maps with its 2-D and 3-D. Null: none.</summary>
        public static string MappingOf(PicMap m)
        {
            if (m == null || m.group == "computed") return null;
            if (m.group == "planes") return SetOf(m);
            if (!string.IsNullOrEmpty(m.set)) return m.set;
            return "own:" + DimsOut(m.name);
        }

        /// <summary>True for a mapping made from the pictures' planes (it has layouts and plane switches).</summary>
        public bool MappingIsPlanes(string key)
        {
            if (ds != null) foreach (PicMap m in ds.maps) if (MappingOf(m) == key) return m.group == "planes";
            return false;
        }

        List<string> AllMappings()
        {
            List<string> all = new List<string>();
            if (ds != null) foreach (PicMap m in ds.maps) { string k = MappingOf(m); if (k != null && !all.Contains(k)) all.Add(k); }
            return all;
        }

        bool Hidden(string key) { return written != null && Array.IndexOf(written.hidden, key) >= 0; }

        /// <summary>The mappings the viewer offers, in the Writer's order.</summary>
        public List<string> Mappings()
        {
            List<string> all = AllMappings(), list = new List<string>();
            if (written != null) foreach (string k in written.order) if (all.Contains(k) && !list.Contains(k) && !Hidden(k)) list.Add(k);
            foreach (string k in all) if (!list.Contains(k) && !Hidden(k)) list.Add(k);
            return list;
        }

        /// <summary>The mappings removed from the list whose maps are still there (the dataset's own).</summary>
        public List<string> HiddenMappings()
        {
            List<string> h = new List<string>();
            foreach (string k in AllMappings()) if (Hidden(k)) h.Add(k);
            return h;
        }

        /// <summary>The mapping shown: the one chosen, else the first of the list.</summary>
        public string CurrentMapping
        {
            get { List<string> l = Mappings(); return l.Contains(mapSet) ? mapSet : l.Count > 0 ? l[0] : ""; }
        }

        /// <summary>A mapping's name in the list: the Writer's, else one made from its maps.</summary>
        public string MappingTitle(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (written != null)
            {
                int at = Array.IndexOf(written.titleKeys, key);
                if (at >= 0 && at < written.titles.Length && !string.IsNullOrEmpty(written.titles[at])) return written.titles[at];
            }
            if (!key.StartsWith("own:"))
            {
                // made from the pictures: said so when the pictures are three planes (it has its R, G, B maps)
                bool named = false;
                foreach (PicMap m in ds.maps) if (MappingOf(m) == key && !string.IsNullOrEmpty(m.set)) { named = true; break; }
                return HasPlanes && !named ? "R, G, B pictures · " + key : key;
            }
            string title = null, common = null;
            foreach (PicMap m in ds.maps)
            {
                if (MappingOf(m) != key) continue;
                if (title == null) title = Regex.Replace(m.title ?? m.name, @"\s*[23](-D)?$", "");
                string set = Regex.Replace(m.settings ?? "", @",?\s*[23]-D\b", "").Trim();
                common = common == null ? set : CommonStart(common, set);
            }
            common = (common ?? "").Trim().TrimEnd(',', ';').Trim();
            return string.IsNullOrEmpty(common) ? title : title + " · " + common;
        }

        // what two settings say alike, back to the last whole part
        static string CommonStart(string a, string b)
        {
            if (a == b) return a;
            int k = 0;
            while (k < a.Length && k < b.Length && a[k] == b[k]) k++;
            int cut = a.Substring(0, k).LastIndexOf(',');
            return cut > 0 ? a.Substring(0, cut) : "";       // no whole part alike ("first two" / "first three components"): nothing
        }

        /// <summary>Where a mapping comes from, for its group in the lists: the pictures themselves, or what the
        /// dataset's own maps say they were made from (the part of their settings before the first comma -
        /// "classifier features", "label-free features"...).</summary>
        public string MappingGroup(string key)
        {
            string g = MappingGroupMade(key);
            if (written != null)
            {
                int at = Array.IndexOf(written.groupFrom, g);
                if (at >= 0 && at < written.groupTo.Length && !string.IsNullOrEmpty(written.groupTo[at])) return written.groupTo[at];
            }
            return g;
        }

        /// <summary>A group's name as shown, from the name its maps give it.</summary>
        public string MappingGroupOf(string made)
        {
            if (written != null)
            {
                int at = Array.IndexOf(written.groupFrom, made);
                if (at >= 0 && at < written.groupTo.Length && !string.IsNullOrEmpty(written.groupTo[at])) return written.groupTo[at];
            }
            return made;
        }

        /// <summary>The groups the list has, by the names their maps give them (before any renaming).</summary>
        public List<string> MappingGroupsMade()
        {
            List<string> l = new List<string>();
            foreach (string k in Mappings()) { string g = MappingGroupMade(k); if (!l.Contains(g)) l.Add(g); }
            return l;
        }

        /// <summary>Renames a group of the list (the Writer's): empty gives it back its own name.</summary>
        public void RenameGroup(string made, string shown)
        {
            if (written == null || string.IsNullOrEmpty(made)) return;
            List<string> from = new List<string>(written.groupFrom), to = new List<string>(written.groupTo);
            while (to.Count < from.Count) to.Add("");
            int at = from.IndexOf(made);
            shown = (shown ?? "").Trim();
            if (at < 0) { from.Add(made); to.Add(shown); } else to[at] = shown;
            written.groupFrom = from.ToArray();
            written.groupTo = to.ToArray();
            SaveMappings();
        }

        string MappingGroupMade(string key)
        {
            if (MappingIsPlanes(key)) return HasPlanes ? "Pictures R, G, B (no labels)" : "Pictures (no labels)";
            foreach (PicMap m in ds.maps)
            {
                if (MappingOf(m) != key) continue;
                string set = (m.settings ?? "").Trim();
                int cut = set.IndexOf(',');
                string g = (cut > 0 ? set.Substring(0, cut) : set).Trim();
                // a group says where its maps come from ("classifier features"); a first part that is only a
                // setting ("15 neighbours", "perplexity 30") would make a group per setting, each hard to find
                if (g.Length == 0 || g.Length > 40 || !Regex.IsMatch(g, @"feature|picture|label|embedding|latent|\bfrom\b", RegexOptions.IgnoreCase)) return "The dataset's maps";
                return char.ToUpperInvariant(g[0]) + g.Substring(1);
            }
            return "The dataset's maps";
        }

        /// <summary>A mapping's name inside its group (its group not repeated).</summary>
        public string MappingShortTitle(string key)
        {
            string title = MappingTitle(key);
            if (MappingIsPlanes(key)) return title.StartsWith("R, G, B pictures · ") ? title.Substring(19) : title;
            string g = MappingGroupMade(key).ToLowerInvariant();
            string shortTitle = title.Replace(" · " + g + ", ", ", ").Replace(" · " + g, "");
            return shortTitle.Length > 0 ? shortTitle : title;
        }

        /// <summary>A mapping in a menu: "group/name" (a menu shows the group as a submenu).</summary>
        public string MappingMenuName(string key)
        {
            return MappingGroup(key).Replace("/", "\u2215") + "/" + MappingShortTitle(key).Replace("/", "\u2215");
        }

        /// <summary>The dimensions a mapping has maps in.</summary>
        public List<int> MappingDims(string key)
        {
            List<int> d = new List<int>();
            if (ds != null) foreach (PicMap m in ds.maps) if (MappingOf(m) == key && !d.Contains(m.dims)) d.Add(m.dims);
            d.Sort();
            return d;
        }

        /// <summary>What a mapping is, in a few words: "pictures · 12 of 14 maps", "the dataset's · 2-D, 3-D".</summary>
        public string MappingInfo(string key)
        {
            if (MappingIsPlanes(key))
            {
                int made = 0;
                foreach (Wanted w in SetMaps(key, "", "")) if (FindMade(key, w.mask, w.dims) != null) made++;
                PicMap any = null;
                foreach (PicMap m in ds.maps) if (MappingOf(m) == key) { any = m; break; }
                return Describe(any.method, OptionsOf(any)) + " · " + made + " of " + SetMaps(key, "", "").Count + " maps";
            }
            List<string> dims = new List<string>();
            foreach (int d in MappingDims(key)) dims.Add(d + "-D");
            bool here = false;
            foreach (PicMap m in ds.maps) if (MappingOf(m) == key && WrittenHere(m)) { here = true; break; }
            return (here ? "made here · " : "the dataset's own · ") + string.Join(", ", dims.ToArray());
        }

        /// <summary>True when a mapping made from the planes has all its maps.</summary>
        public bool MappingComplete(string key)
        {
            if (!MappingIsPlanes(key)) return true;
            foreach (Wanted w in SetMaps(key, "", "")) if (FindMade(key, w.mask, w.dims) == null) return false;
            return true;
        }

        bool WrittenHere(PicMap m)
        {
            if (written != null) foreach (PicMap w in written.maps) if (w != null && w.name == m.name) return true;
            return false;
        }

        /// <summary>Renames a mapping in the list (its maps keep their names).</summary>
        public void RenameMapping(string key, string title)
        {
            if (written == null || string.IsNullOrEmpty(key)) return;
            title = (title ?? "").Trim();
            List<string> keys = new List<string>(written.titleKeys), titles = new List<string>(written.titles);
            while (titles.Count < keys.Count) titles.Add("");
            int at = keys.IndexOf(key);
            if (at < 0) { keys.Add(key); titles.Add(title); } else titles[at] = title;
            written.titleKeys = keys.ToArray();
            written.titles = titles.ToArray();
            SaveMappings();
        }

        /// <summary>Puts the list in this order.</summary>
        public void SetMappingOrder(IList<string> keys)
        {
            if (written == null) return;
            written.order = new List<string>(keys).ToArray();
            SaveMappings();
        }

        // a mapping being made: first in the list, and shown as soon as its first map is made, so it is found
        void Newest(string key)
        {
            mapSet = key;
            if (written == null || Array.IndexOf(written.order, key) >= 0 || AllMappings().Contains(key)) return;
            List<string> order = new List<string>(written.order);
            order.Insert(0, key);
            written.order = order.ToArray();
            SaveMappings();
        }

        /// <summary>Shows this mapping of the list (the Writer's Show). False when the view needs maps it has not.</summary>
        public bool ShowMapping(string key)
        {
            mapSet = key;
            livePca = false;
            if (ShowRequest()) return true;
            status = "\"" + MappingTitle(key) + "\" lacks maps for this view: Make the rest";
            return false;
        }

        /// <summary>Takes a mapping off the list: the maps the Writer made are deleted; the dataset's own are only
        /// hidden (Show Again brings them back).</summary>
        public void RemoveMapping(string key)
        {
            if (ds == null || written == null) return;
            string folder = src.LocalFolder(ds.folder);
            List<PicMap> keep = new List<PicMap>(), keepWritten = new List<PicMap>();
            bool others = false;
            foreach (PicMap m in ds.maps)
            {
                if (MappingOf(m) != key) { keep.Add(m); continue; }
                if (!WrittenHere(m)) { keep.Add(m); others = true; continue; }
                try { if (folder != null) File.Delete(Path.Combine(folder, m.file)); } catch (Exception) { }
                maps.Remove(m.name);
            }
            foreach (PicMap m in written.maps) if (m != null && MappingOf(m) != key) keepWritten.Add(m);
            ds.maps = keep.ToArray();
            written.maps = keepWritten.ToArray();
            if (others)
            {
                List<string> h = new List<string>(written.hidden);
                if (!h.Contains(key)) h.Add(key);
                written.hidden = h.ToArray();
            }
            SaveMappings();
            if (mapSet == key) mapSet = "";
            ShowRequest();
        }

        /// <summary>Puts a hidden mapping back on the list.</summary>
        public void ShowMappingAgain(string key)
        {
            if (written == null) return;
            List<string> h = new List<string>(written.hidden);
            h.Remove(key);
            written.hidden = h.ToArray();
            SaveMappings();
        }

        void SaveMappings()
        {
            string folder = ds != null ? src.LocalFolder(ds.folder) : null;
            if (folder == null) { error = "Mappings are written into a dataset folder on this machine."; return; }
            try { File.WriteAllText(Path.Combine(folder, "mappings.json"), JsonUtility.ToJson(written, true)); }
            catch (Exception e) { error = "could not write mappings.json: " + e.Message; }
        }

        /// <summary>The names of the colour planes, as the dataset gives them.</summary>
        public string[] PlaneNames { get { return ds != null && ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" }; } }

        // A configuration's map is named after the planes it is made from: "plane1_..." one plane, "planes02_..."
        // two, "planes_..." all three.
        static string PlanesPrefix(int mask)
        {
            if (mask == 1 || mask == 2 || mask == 4) return "plane" + (mask == 1 ? 0 : mask == 2 ? 1 : 2) + "_";
            if (mask == 7 || mask == 0) return "planes_";
            string s = "planes";
            for (int c = 0; c < 3; c++) if ((mask & (1 << c)) != 0) s += c;
            return s + "_";
        }

        /// <summary>The planes a mask names, in words: "beta = 30", "beta = 3 + beta = 300", "the planes together".</summary>
        string PlanesWords(int mask)
        {
            if (mask == 7 || mask == 0) return "the planes together";
            List<string> on = new List<string>();
            for (int c = 0; c < 3; c++) if ((mask & (1 << c)) != 0) on.Add(PlaneNames[c]);
            return string.Join(" + ", on.ToArray());
        }

        PicMap FindMade(string key, int mask, int dims)
        {
            if (ds == null) return null;
            bool planes = MappingIsPlanes(key);
            string prefix = PlanesPrefix(mask);
            foreach (PicMap m in ds.maps)
                if (MappingOf(m) == key && m.dims == dims && (!planes || m.name.StartsWith(prefix))) return m;
            return null;
        }

        struct Wanted { public string set, method, options, features, file; public int mask, dims; }

        // the features a mapping is being made from (MakeFromFeatures), standardised: one row per item; read again
        // when the file changes (a model trained further)
        float[] featureX;
        int featureD;
        string featureFile;
        DateTime featureTime;

        string LoadFeatures(string file)
        {
            DateTime t = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
            if (featureX != null && featureFile == file && featureTime == t) return null;
            float[] X; int d;
            string problem = ReadFeatures(file, ds.n, PicmapSource.ReadIds(src.LocalFolder(ds.folder)), out X, out d);
            if (problem != null) return problem;
            StandardiseColumns(X, d);
            featureX = X; featureD = d; featureFile = file; featureTime = t;
            return null;
        }

        /// <summary>The dataset's feature spaces - a model's latent space, a classifier's last layer... -, its own
        /// (dataset.json) and those added with the Writer (mappings.json), each a file in its folder.</summary>
        public List<PicFeatureSpace> FeatureSpaces
        {
            get
            {
                List<PicFeatureSpace> l = new List<PicFeatureSpace>();
                if (ds != null && ds.features != null) foreach (PicFeatureSpace s in ds.features) if (s != null && !string.IsNullOrEmpty(s.file)) l.Add(s);
                if (written != null) foreach (PicFeatureSpace s in written.features) if (s != null && !string.IsNullOrEmpty(s.file) && !l.Exists(o => o.name == s.name)) l.Add(s);
                return l;
            }
        }

        /// <summary>A feature space's file on this machine; null for a dataset on the web.</summary>
        public string FeatureSpaceFile(PicFeatureSpace s)
        {
            string folder = ds != null && s != null ? src.LocalFolder(ds.folder) : null;
            return folder != null ? Path.Combine(folder, s.file) : null;
        }

        /// <summary>Keeps a features file in the dataset - features/&lt;name&gt;.bytes, float32 as read, listed in
        /// mappings.json - so mappings can be made from it without looking for it again. A space of that name is
        /// replaced (a model trained further). Returns what went wrong, or null.</summary>
        public string AddFeatureSpace(string file, string name, string title, string about, out PicFeatureSpace added)
        {
            added = null;
            if (ds == null) return "Open a dataset first.";
            string folder = src.LocalFolder(ds.folder);
            if (folder == null || written == null) return "Feature spaces are kept in a dataset folder on this machine.";
            float[] X; int d;
            string problem = ReadFeatures(file, ds.n, PicmapSource.ReadIds(folder), out X, out d);
            if (problem != null) return problem;
            string slug = Regex.Replace((string.IsNullOrEmpty(name) ? title : name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
            if (slug.Length == 0) slug = "features";
            PicFeatureSpace s = new PicFeatureSpace { name = slug, title = string.IsNullOrEmpty(title) ? slug : title.Trim(), about = about ?? "", dims = d, file = "features/" + slug + ".bytes" };
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "features"));
                byte[] bytes = new byte[X.Length * 4];
                Buffer.BlockCopy(X, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(Path.Combine(folder, s.file), bytes);
            }
            catch (Exception e) { return "Could not keep the features: " + e.Message; }
            List<PicFeatureSpace> mine = new List<PicFeatureSpace>();
            foreach (PicFeatureSpace o in written.features) if (o != null && o.name != s.name) mine.Add(o);
            mine.Add(s);
            written.features = mine.ToArray();
            SaveMappings();
            featureX = null;
            added = s;
            return null;
        }

        /// <summary>Makes a mapping from features of your own - one row of numbers per item, in the dataset's order
        /// (a classifier's last layer, an embedding, measurements...): .npy (float32 or float64, n x d), .csv / .tsv / .txt
        /// (a header row and a first column of names are skipped), or .bytes (float32, n x d). Each column is
        /// standardised; the maps are made by this method, in 2-D and 3-D (dims 0) or one, with no labels; listed
        /// under `title`, grouped as "name features". Returns what went wrong, or null.</summary>
        public string MakeFromFeatures(string title, string file, string name, string method, int neighbours, float minDistance, int perplexity, int dims = 0, float repulsion = 1f)
        {
            if (ds == null) return "Open a dataset first.";
            if (src.LocalFolder(ds.folder) == null) return "Mappings are written into a dataset folder on this machine.";
            string problem = LoadFeatures(file);
            if (problem != null) return problem;
            string options = Options(method, neighbours, minDistance, perplexity, repulsion);
            ShowMappingAgain(title);
            CancelCompute();
            queue.Clear();
            foreach (int dm in new[] { 2, 3 })
                if ((dims == 0 || dims == dm) && FindMade(title, 7, dm) == null)
                    queue.Add(new Wanted { set = title, method = method, options = options, mask = 7, dims = dm, features = string.IsNullOrEmpty(name) ? "your" : name, file = file });
            queueTotal = queue.Count;
            Newest(title);
            NextInQueue();
            return null;
        }

        /// <summary>Reads a features file: n rows of d numbers, in the dataset's order. Null, or what is wrong with it.</summary>
        public static string ReadFeatures(string file, int n, out float[] X, out int d)
        {
            return ReadFeatures(file, n, null, out X, out d);
        }

        /// <summary>Reads a features file: n rows of d numbers. A text file whose rows start with a name (the
        /// picture's path or file name, with or without its extension) is matched to the items by `ids` (ids.json),
        /// in any order; otherwise rows are taken in the dataset's order. Null, or what is wrong with it.</summary>
        public static string ReadFeatures(string file, int n, string[] ids, out float[] X, out int d)
        {
            X = null; d = 0;
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return "No features file at " + file;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            try
            {
                if (ext == ".npy")
                {
                    byte[] b = File.ReadAllBytes(file);
                    if (b.Length < 10 || b[0] != 0x93 || b[1] != (byte)'N') return "Not a .npy file.";
                    int major = b[6];
                    int hlen = major == 1 ? BitConverter.ToUInt16(b, 8) : BitConverter.ToInt32(b, 8);
                    int start = (major == 1 ? 10 : 12) + hlen;
                    string header = System.Text.Encoding.ASCII.GetString(b, major == 1 ? 10 : 12, hlen);
                    Match descr = Regex.Match(header, @"'descr':\s*'([<>|]?)([fi])(\d)'"), shape = Regex.Match(header, @"'shape':\s*\((\d+),\s*(\d*)");
                    if (!descr.Success || !shape.Success) return "A .npy file of one number type, n x d, is needed.";
                    if (header.Contains("'fortran_order': True")) return "A .npy file in C order is needed (numpy's default).";
                    int rows = int.Parse(shape.Groups[1].Value); d = shape.Groups[2].Value.Length > 0 ? int.Parse(shape.Groups[2].Value) : 1;
                    if (rows != n) return "The file has " + rows + " rows; the dataset has " + n + " items.";
                    int size = int.Parse(descr.Groups[3].Value); bool isFloat = descr.Groups[2].Value == "f";
                    X = new float[n * d];
                    for (int k = 0; k < X.Length; k++)
                    {
                        int at = start + k * size;
                        X[k] = isFloat ? (size == 8 ? (float)BitConverter.ToDouble(b, at) : BitConverter.ToSingle(b, at))
                                       : (size == 8 ? BitConverter.ToInt64(b, at) : BitConverter.ToInt32(b, at));
                    }
                    return null;
                }
                if (ext == ".bytes" || ext == ".bin")
                {
                    byte[] b = File.ReadAllBytes(file);
                    if (b.Length % (4 * n) != 0) return "A float32 file of n x d numbers is needed (" + b.Length + " bytes for " + n + " items).";
                    d = b.Length / (4 * n);
                    X = new float[n * d];
                    Buffer.BlockCopy(b, 0, X, 0, b.Length);
                    return null;
                }
                // text: numbers by comma, tab or semicolon (spaces too when there is none); a header row skipped; a
                // first column of names matched to the items' names
                List<float[]> rowsRead = new List<float[]>();
                List<string> names = new List<string>();
                foreach (string line in File.ReadLines(file))
                {
                    if (line.Trim().Length == 0) continue;
                    char[] seps = line.IndexOfAny(new[] { ',', '\t', ';' }) >= 0 ? new[] { ',', '\t', ';' } : new[] { ' ' };
                    string[] cells = line.Split(seps, StringSplitOptions.RemoveEmptyEntries);
                    List<float> row = new List<float>();
                    string name = null;
                    for (int c = 0; c < cells.Length; c++)
                    {
                        float f;
                        string cell = cells[c].Trim().Trim('"');
                        if (float.TryParse(cell, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) row.Add(f);
                        else if (c == 0 && cells.Length > 1) name = cell;
                        else { row = null; break; }    // a header row
                    }
                    if (row != null && row.Count > 0) { rowsRead.Add(row.ToArray()); names.Add(name); }
                }
                if (rowsRead.Count == 0) return "The file has no rows of numbers.";
                d = rowsRead[0].Length;
                int[] rowOf = RowsByName(names, ids, n);
                if (rowOf == null)
                {
                    if (rowsRead.Count != n) return "The file has " + rowsRead.Count + " rows of numbers; the dataset has " + n + " items" +
                                                   (names[0] != null && ids == null ? " (its rows have names, but the dataset has no ids.json to match them to)." : ".");
                    rowOf = new int[n];
                    for (int i = 0; i < n; i++) rowOf[i] = i;
                }
                X = new float[n * d];
                for (int i = 0; i < n; i++)
                {
                    if (rowOf[i] < 0) return "No row for item " + (i + 1) + (ids != null && i < ids.Length ? " (" + ids[i] + ")" : "") + ".";
                    float[] row = rowsRead[rowOf[i]];
                    if (row.Length != d) return "Row " + (rowOf[i] + 1) + " has " + row.Length + " numbers, the first " + d + ".";
                    Array.Copy(row, 0, X, i * d, d);
                }
                return null;
            }
            catch (Exception e) { return "Could not read the features: " + e.Message; }
        }

        /// <summary>Each item's row, by its name: its id ("digits/3/img_7.png"), its file name, or that without its
        /// extension - a short form only when one item has it. Null when the rows have no names, or none match.</summary>
        public static int[] RowsByName(List<string> names, string[] ids, int n)
        {
            if (ids == null || ids.Length != n || names.Count == 0 || names.Exists(s => s == null)) return null;
            Dictionary<string, int> item = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> twice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < n; i++)
            {
                string id = ids[i] ?? "";
                string file = Path.GetFileName(id.Replace('\\', '/'));
                foreach (string key in new[] { id, file, Path.GetFileNameWithoutExtension(file) })
                {
                    if (key.Length == 0) continue;
                    int at;
                    if (item.TryGetValue(key, out at)) { if (at != i) twice.Add(key); }
                    else item[key] = i;
                }
            }
            foreach (string key in twice) if (!Array.Exists(ids, s => string.Equals(s, key, StringComparison.OrdinalIgnoreCase))) item.Remove(key);
            int[] rowOf = new int[n];
            for (int i = 0; i < n; i++) rowOf[i] = -1;
            int matched = 0;
            for (int r = 0; r < names.Count; r++)
            {
                int i;
                string key = names[r].Replace('\\', '/');
                if (item.TryGetValue(key, out i) || item.TryGetValue(Path.GetFileName(key), out i))
                    if (rowOf[i] < 0) { rowOf[i] = r; matched++; }
            }
            return matched > 0 ? rowOf : null;
        }

        /// <summary>True when the dataset's pictures are three planes (three measurements laid over one another, named
        /// in dataset.json's channels): mappings are then made per plane and per pair as well.</summary>
        public bool HasPlanes { get { return ds != null && atlasTex != null && !ds.glyph && ds.channels != null && ds.channels.Length == 3; } }

        /// <summary>The ways a mapping can be shown: a mapping made from the pictures' planes, as one map, side by
        /// side, the RGB box (each plane on a wall, the 3-D map inside) or the RGB space; one of the dataset's own,
        /// as one map or the RGB space (which places items by their pictures, whatever the mapping).</summary>
        public List<PlaneLayout> LayoutsFor(string key)
        {
            List<PlaneLayout> l = new List<PlaneLayout> { PlaneLayout.One };
            if (!HasPlanes) return l;
            if (MappingIsPlanes(key)) { l.Add(PlaneLayout.Row); l.Add(PlaneLayout.Walls); l.Add(PlaneLayout.Superimposed); }
            return l;
        }

        /// <summary>Every layout this dataset has (the RGB ones need pictures with planes).</summary>
        public List<PlaneLayout> AllLayouts
        {
            get
            {
                List<PlaneLayout> l = new List<PlaneLayout> { PlaneLayout.One };
                if (HasPlanes) { l.Add(PlaneLayout.Row); l.Add(PlaneLayout.Walls); l.Add(PlaneLayout.Superimposed); }
                return l;
            }
        }

        /// <summary>A mapping made from the pictures, by the same method as this one if there is one (a layout of R, G and
        /// B needs one): the dataset's own UMAP leads to the pictures' UMAP. Null: none made.</summary>
        public string PictureMappingLike(string key)
        {
            if (ds == null) return null;
            if (MappingIsPlanes(key)) return key;
            string method = null;
            foreach (PicMap m in ds.maps) if (MappingOf(m) == key) { method = m.method; break; }
            string any = null;
            foreach (string k in Mappings())
            {
                if (!MappingIsPlanes(k)) continue;
                foreach (PicMap m in ds.maps) if (MappingOf(m) == k) { if (m.method == method) return k; break; }
                if (any == null) any = k;
            }
            return any;
        }

        /// <summary>Shows the current mapping in this layout; if the mapping cannot be (an RGB layout for a mapping not
        /// made from the pictures), the pictures' mapping of the same method is shown in it. False: none to show.</summary>
        public bool ChooseLayout(PlaneLayout l)
        {
            if (ds == null) return false;
            string key = CurrentMapping;
            if (!LayoutsFor(key).Contains(l))
            {
                string other = PictureMappingLike(key);
                if (other == null) { status = "no mapping made from the pictures: make one with the Picmap Writer"; return false; }
                mapSet = other;
            }
            layout = l;
            return true;
        }

        public static string LayoutName(PlaneLayout l)
        {
            return l == PlaneLayout.Row ? "R | G | B side by side" : l == PlaneLayout.Walls ? "RGB cube: R, G, B walls + sum inside" :
                   l == PlaneLayout.Superimposed ? "R + G + B overlaid" : l == PlaneLayout.Space ? "Planes' sharpness" : "Map";
        }

        PlaneLayout EffectiveLayout(string key) { return LayoutsFor(key).Contains(layout) ? layout : PlaneLayout.One; }

        /// <summary>How many maps a mapping of this dataset is: 14 with planes (7 x 2-D and 3-D), else 2; half for one dimension.</summary>
        public int MapsPerMapping(int dims) { return (HasPlanes ? 7 : 1) * (dims == 0 ? 2 : 1); }

        // the maps a mapping is made of: in 2-D and 3-D, and with planes every combination of them (each alone, each
        // pair, all three) - so that switching planes or dimensions in the viewer only changes what is shown
        List<Wanted> SetMaps(string set, string method, string options)
        {
            List<Wanted> w = new List<Wanted>();
            int[] order = HasPlanes ? new[] { 7, 1, 2, 4, 3, 5, 6 } : new[] { 7 };     // the planes together first: what is shown first
            foreach (int dims in new[] { 2, 3 })
                foreach (int mask in order) w.Add(new Wanted { set = set, method = method, options = options, mask = mask, dims = dims });
            return w;
        }

        List<Wanted> NeededForView()
        {
            List<Wanted> w = new List<Wanted>();
            string key = CurrentMapping;
            PlaneLayout lay = EffectiveLayout(key);
            if (!MappingIsPlanes(key))
            {
                // one of the dataset's own: in the dimensions chosen if it has them, else in those it has
                List<int> has = MappingDims(key);
                w.Add(new Wanted { set = key, mask = 7, dims = has.Contains(dimensions) || has.Count == 0 ? dimensions : has[0] });
                return w;
            }
            // one map: the map of the planes on (all three: the planes together); pictures without planes: one map
            if (!HasPlanes) w.Add(new Wanted { set = key, mask = 7, dims = dimensions });
            else if (lay == PlaneLayout.One || lay == PlaneLayout.Space) w.Add(new Wanted { set = key, mask = PlanesOn, dims = dimensions });
            else
            {
                for (int q = 0; q < 3; q++) w.Add(new Wanted { set = key, mask = 1 << q, dims = 2 });
                if (lay == PlaneLayout.Walls) w.Add(new Wanted { set = key, mask = PlanesOn, dims = 3 });     // inside: the planes on, together
            }
            return w;
        }

        /// <summary>The maps the chosen view needs that its configuration does not have, in words; empty when none.</summary>
        public List<string> MissingMaps()
        {
            List<string> missing = new List<string>();
            if (ds == null || !MappingIsPlanes(CurrentMapping)) return missing;
            foreach (Wanted w in NeededForView())
                if (FindMade(w.set, w.mask, w.dims) == null) missing.Add(PlanesWords(w.mask) + ", " + w.dims + "-D");
            return missing;
        }

        /// <summary>Shows the chosen configuration placed the chosen way. False, and nothing changed, if a map it needs
        /// is missing: MakeMissing makes it (with the configuration's own method and options), then shows it.</summary>
        public bool ShowRequest()
        {
            if (ds == null || CurrentMapping == "") return true;
            if (MissingMaps().Count > 0) return false;
            List<Wanted> w = NeededForView();
            PicMap first = FindMade(w[0].set, w[0].mask, w[0].dims);
            if (first == null) return true;
            PlaneLayout want = EffectiveLayout(w[0].set);
            livePca = false;
            if (want == PlaneLayout.Walls && PlanesLinked && PlanesAsWalls && sideNames[0] != null && MappingOf(MapOf(sideNames[0])) == w[0].set)
            {
                PicMap inside = FindMade(w[0].set, PlanesOn, 3);
                if (inside != null) mapName = inside.name;
                ApplyInside();
                return true;
            }
            if (Planes != PlaneLayout.One || PlanesLinked) SetPlanes(PlaneLayout.One);
            if (first.name != mapName) ShowMap(first.name);
            if (want != PlaneLayout.One) SetPlanes(want);
            return true;
        }

        // the maps still to make, one after the other in the background
        readonly List<Wanted> queue = new List<Wanted>();
        int queueTotal;
        Wanted queued;
        bool queueRunning;

        /// <summary>Makes every mapping the dataset can have, with the usual settings, in one go: its pictures by UMAP
        /// (15 neighbours, 0.1), t-SNE (perplexity 30) and PCA - each plane combination, 2-D and 3-D - and, given a
        /// features file, the same three of those features. What is made already is skipped. Returns how many maps
        /// are to be made, or -1 with the reason in Error.</summary>
        public int MakeEverything(string featuresFile, string featuresName)
        {
            if (ds == null) return -1;
            if (src.LocalFolder(ds.folder) == null) { error = "Mappings are written into a dataset folder on this machine."; return -1; }
            CancelCompute();
            queue.Clear();
            string[] methods = { "umap", "tsne", "pca" };
            string[] options = { "n15 d0.1", "p30", "" };
            if (HasPictures)
                for (int m = 0; m < 3; m++)
                {
                    string title = Describe(methods[m], options[m]);
                    ShowMappingAgain(title);
                    foreach (Wanted w in SetMaps(title, methods[m], options[m])) if (FindMade(title, w.mask, w.dims) == null) queue.Add(w);
                }
            // the dataset's feature spaces, and the features file given if it is not one of them
            List<KeyValuePair<string, string>> spaces = new List<KeyValuePair<string, string>>();
            foreach (PicFeatureSpace s in FeatureSpaces) { string f = FeatureSpaceFile(s); if (f != null) spaces.Add(new KeyValuePair<string, string>(f, s.Shown)); }
            if (!string.IsNullOrEmpty(featuresFile) && !spaces.Exists(s => s.Key == featuresFile))
                spaces.Add(new KeyValuePair<string, string>(featuresFile, string.IsNullOrEmpty(featuresName) ? "your" : featuresName));
            foreach (KeyValuePair<string, string> s in spaces)
            {
                string problem = LoadFeatures(s.Key);
                if (problem != null) { error = s.Value + ": " + problem; queue.Clear(); return -1; }
                for (int m = 0; m < 3; m++)
                {
                    string title = s.Value + " · " + Describe(methods[m], options[m]);
                    ShowMappingAgain(title);
                    foreach (int dm in new[] { 2, 3 })
                        if (FindMade(title, 7, dm) == null) queue.Add(new Wanted { set = title, method = methods[m], options = options[m], mask = 7, dims = dm, features = s.Value, file = s.Key });
                }
            }
            queueTotal = queue.Count;
            if (queueTotal > 0) NextInQueue();
            return queueTotal;
        }

        static void StandardiseColumns(float[] X, int d)
        {
            int n = X.Length / Math.Max(1, d);
            for (int c = 0; c < d; c++)
            {
                double sum = 0, sq = 0;
                for (int i = 0; i < n; i++) { double x = X[i * d + c]; sum += x; sq += x * x; }
                double mean = sum / n, sd = Math.Sqrt(Math.Max(1e-12, sq / n - mean * mean));
                for (int i = 0; i < n; i++) X[i * d + c] = (float)((X[i * d + c] - mean) / sd);
            }
        }

        /// <summary>Makes a new mapping: its maps from the pictures, by this method and these options, in 2-D and 3-D
        /// (dims 0) or one of them, kept under this title in the dataset folder.</summary>
        public void MakeSet(string title, string method, int neighbours, float minDistance, int perplexity, int dims = 0, float repulsion = 1f, float timeWindow = 0f)
        {
            if (ds == null || string.IsNullOrEmpty(title)) return;
            if (src.LocalFolder(ds.folder) == null) { error = "Mappings are written into a dataset folder on this machine."; return; }
            ShowMappingAgain(title);
            string options = Options(method, neighbours, minDistance, perplexity, repulsion, HasTimeAxis ? timeWindow : 0f);
            CancelCompute();
            queue.Clear();
            foreach (Wanted w in SetMaps(title, method, options))
                if ((dims == 0 || w.dims == dims) && FindMade(title, w.mask, w.dims) == null) queue.Add(w);
            queueTotal = queue.Count;
            Newest(title);
            NextInQueue();
        }

        /// <summary>Makes the maps the chosen view needs and its configuration lacks, then shows it.</summary>
        public void MakeMissing()
        {
            MakeMissing(CurrentMapping, false);
        }

        /// <summary>Makes the maps a mapping lacks: those the view needs, or all of them.</summary>
        public void MakeMissing(string key, bool all)
        {
            if (ds == null || !MappingIsPlanes(key)) return;
            PicMap any = null;
            foreach (PicMap m in ds.maps) if (MappingOf(m) == key) { any = m; break; }
            if (any == null) return;
            CancelCompute();
            queue.Clear();
            foreach (Wanted w in all ? SetMaps(key, any.method, OptionsOf(any)) : NeededForView())
                if (FindMade(w.set, w.mask, w.dims) == null) queue.Add(new Wanted { set = key, method = any.method, options = OptionsOf(any), mask = w.mask, dims = w.dims });
            queueTotal = queue.Count;
            NextInQueue();
        }

        /// <summary>A map being made: "beta = 30, 2-D (2 of 5) ... 45 %"; empty when none.</summary>
        public string MakingStatus { get { return queueRunning && job != null ? queued.set + ": " + (queued.features != null ? queued.features + " features" : PlanesWords(queued.mask)) + ", " + queued.dims + "-D  (" + (queueTotal - queue.Count) + " of " + queueTotal + ")  " + job.stage + " " + Mathf.RoundToInt(100f * job.progress) + " %" : ""; } }

        void NextInQueue()
        {
            if (queue.Count == 0) { queueRunning = false; if (queued.set == CurrentMapping) ShowRequest(); return; }
            queued = queue[0];
            queue.RemoveAt(0);
            float[] X; int d;
            bool fromFeatures = queued.features != null;
            if (fromFeatures)
            {
                string problem = queued.file != null ? LoadFeatures(queued.file) : featureX == null ? "The features were not read." : null;
                if (problem != null) { queueRunning = false; queue.Clear(); error = problem; return; }
                X = featureX; d = featureD;
            }
            else if (!Features(out X, out d, Windows(queued.options))) { queueRunning = false; error = "This dataset has no pictures to make a map from."; return; }
            int parts = !fromFeatures && atlasTex != null && !ds.glyph ? 3 : 1;
            float[] weights = { 1f, 1f, 1f };
            bool some = queued.mask != 7 && queued.mask != 0;
            if (some && parts == 3) { weights = new float[3]; for (int q = 0; q < 3; q++) if ((queued.mask & (1 << q)) != 0) weights[q] = 1f; }
            if (queued.method == "pca" && some && parts == 3)
            {
                // PCA weighs nothing: the other planes' values are taken out
                int per = d / 3;
                for (int i = 0; i < ds.n; i++)
                    for (int q = 0; q < 3; q++) if ((queued.mask & (1 << q)) == 0) Array.Clear(X, i * d + q * per, per);
            }
            System.Text.RegularExpressions.Match n = System.Text.RegularExpressions.Regex.Match(queued.options ?? "", @"n(\d+) d([0-9.]+)");
            System.Text.RegularExpressions.Match pp = System.Text.RegularExpressions.Regex.Match(queued.options ?? "", @"p(\d+)");
            int k = queued.method == "tsne" ? (pp.Success ? int.Parse(pp.Groups[1].Value) : 30) : (n.Success ? int.Parse(n.Groups[1].Value) : 15);
            float md = n.Success ? float.Parse(n.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 0.1f;
            string slug = System.Text.RegularExpressions.Regex.Replace(queued.set.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
            liveName = (fromFeatures ? "feat_" : PlanesPrefix(queued.mask)) + queued.method + queued.dims + "_" + slug;
            liveTo = new Vector3[ds.n];
            liveShown = false;
            liveSilent = true;
            liveMix = "";
            jobSeen = 0;
            error = "";
            job = new PicmapCompute(X, ds.n, d, queued.method, queued.dims, k, md);
            job.repulsion = OptionValue(queued.options, 'r', 1f);
            if (parts == 3 && queued.method != "pca") { job.partWeights = weights; job.partNames = PlaneNames; }
            queueRunning = true;
            job.Start();
        }

        bool liveSilent;

        // a map of a configuration is made: listed with the others, kept on this machine, and the next one started
        void Made(PicmapCompute j)
        {
            PicMap made = new PicMap
            {
                name = liveName, method = j.method, dims = j.dims, group = queued.features != null ? "" : "planes", options = queued.options, set = queued.set, quality = -1f,
                title = j.method == "pca" ? "PCA" : j.method == "tsne" ? "t-SNE" : "UMAP",
                settings = queued.features != null ? queued.features + " features, made here, no labels; " + Describe(queued.method, queued.options) :
                           (!HasPlanes ? "the whole pictures" : queued.mask == 1 || queued.mask == 2 || queued.mask == 4 ? PlanesWords(queued.mask) + " alone" : PlanesWords(queued.mask)) + ", from the pictures, no labels; " + Describe(queued.method, queued.options),
                file = "maps/" + liveName + ".bytes"
            };
            Vector3[] p = (Vector3[])liveTo.Clone();
            List<PicMap> all = new List<PicMap>();
            foreach (PicMap m in ds.maps) if (m.name != made.name) all.Add(m);
            all.Add(made);
            ds.maps = all.ToArray();
            maps[made.name] = p;
            try
            {
                string dir = Path.Combine(src.LocalFolder(ds.folder), "maps");
                Directory.CreateDirectory(dir);
                float[] flat = new float[p.Length * 3];
                for (int i = 0; i < p.Length; i++) { flat[3 * i] = p[i].x; flat[3 * i + 1] = p[i].y; flat[3 * i + 2] = p[i].z; }
                byte[] bytes = new byte[flat.Length * 4];
                Buffer.BlockCopy(flat, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(Path.Combine(dir, made.name + ".bytes"), bytes);
                List<PicMap> mine = new List<PicMap>();
                foreach (PicMap m in written.maps) if (m != null && m.name != made.name) mine.Add(m);
                mine.Add(made);
                written.maps = mine.ToArray();
                SaveMappings();
            }
            catch (Exception e) { error = "could not keep the map: " + e.Message; }
            // the mapping asked for: shown with its first map, not only when all are made
            if (queued.set == mapSet && MappingOf(MapOf(mapName)) != mapSet) ShowRequest();
        }

        [Serializable] class CachedMaps { public int n; public PicMap[] maps; }

        // A dataset taken without its pictures (a .picmap of its maps and values alone): its points, coloured by
        // its values, and nothing said to be missing. Only a folder on this machine can be looked into first.
        bool PicturesThere(string folder, PicDataset d)
        {
            string local = src.LocalFolder(folder);
            return local == null || string.IsNullOrEmpty(d.atlases[0].file) || File.Exists(Path.Combine(local, d.atlases[0].file));
        }

        string CacheFolder() { return Path.Combine(Application.persistentDataPath, "picmap_maps", ds.folder); }

        // the configurations made here before, for this dataset
        void LoadCachedMaps()
        {
            try
            {
                string index = Path.Combine(CacheFolder(), "maps.json");
                if (!File.Exists(index)) return;
                CachedMaps c = JsonUtility.FromJson<CachedMaps>(File.ReadAllText(index));
                if (c == null || c.maps == null || c.n != ds.n) return;
                List<PicMap> all = new List<PicMap>(ds.maps);
                foreach (PicMap m in c.maps)
                    if (!all.Exists(o => o.name == m.name) && File.Exists(Path.Combine(CacheFolder(), m.file.Substring(6)))) all.Add(m);
                ds.maps = all.ToArray();
            }
            catch (Exception e) { Debug.LogWarning("Picmap: the maps made before could not be read (" + e.Message + ")"); }
        }

        static bool OnePlane(PicMap m)
        {
            return m.group == "planes" && m.dims == 2 && m.name.Length > 5 && m.name.StartsWith("plane") && char.IsDigit(m.name[5]);
        }

        /// <summary>Shows the three single-plane maps side by side, joined (or goes back to one map).</summary>
        public void LinkPlanes(bool on)
        {
            LinkPlanes(on, PlanesAsWalls);
        }

        /// <summary>The three maps stand as three walls of a box that meet in a corner - the map shown at the
        /// back (the xy plane), the two others as the left wall (yz) and the floor (zx) - instead of in a row.</summary>
        public bool PlanesAsWalls { get; private set; }

        const float Wall = 1.15f;                    // half a wall's side: the maps reach 1 from their middle
        readonly Vector3[] panelLabel = new Vector3[3];
        readonly int[] panelPlane = new int[3];

        /// <summary>walls: as three walls meeting in a corner (true), or side by side in a row (false).</summary>
        public void LinkPlanes(bool on, bool walls)
        {
            SetPlanes(!on ? PlaneLayout.One : walls ? PlaneLayout.Walls : PlaneLayout.Row);
        }

        void LinkThree(PlaneLayout layout)
        {
            bool walls = layout == PlaneLayout.Walls, over = layout == PlaneLayout.Superimposed;
            List<PicMap> planeMaps = PlaneMaps();
            if (planeMaps.Count != 3) { status = "this dataset has no map per plane (tools/picmap_add_plane_maps.py makes them)"; return; }
            if (spaceShown) { spaceShown = false; planes = PlaneLayout.One; }
            PlanesAsWalls = walls;
            if (walls) { RgbBox(planeMaps); return; }
            int middle = planeMaps.FindIndex(m => m.name == mapName);
            if (middle < 0) middle = 0;
            if (planeMaps[middle].name != mapName) { ShowMap(planeMaps[middle].name); if (planeMaps[middle].name != mapName) return; }
            // where the map shown puts its items: at the end of its glide, if it is still gliding there
            Vector3[] main = anim < 1f && to != null && to.Length == ds.n ? to : cur;
            planeFit[0] = planeFit[1] = planeFit[2] = -1f;
            int k = 0;
            for (int q = 0; q < 3; q++)
            {
                if (q == middle) continue;
                Vector3[] p = null;
                Run(LoadMap(ds.folder, ds, planeMaps[q].name, v => p = v, e => error = e));
                if (p == null) { Unlink(); return; }
                Vector3 off = new Vector3(k == 0 ? -SideStep : SideStep, 0f, 0f);
                sidePos[k] = new Vector3[p.Length];
                // the map shown is the back wall, at depth 0; the walls come forward from it (towards the viewer: z below 0)
                if (over) { float fit; sidePos[k] = AlignedOnto(p, main, out fit); planeFit[q] = fit; }
                else if (!walls) for (int i = 0; i < p.Length; i++) sidePos[k][i] = p[i] + off;
                else if (k == 0) for (int i = 0; i < p.Length; i++) sidePos[k][i] = new Vector3(-Wall, p[i].y, -Wall - p[i].x);      // left wall: the yz plane
                else for (int i = 0; i < p.Length; i++) sidePos[k][i] = new Vector3(p[i].x, -Wall, -Wall + p[i].y);                // floor: the zx plane
                panelPlane[k == 0 ? 0 : 2] = q;
                panelLabel[k == 0 ? 0 : 2] = over ? new Vector3(k == 0 ? -0.72f : 0.72f, 1.22f, 0f) : !walls ? off + new Vector3(0f, 1.22f, 0f) : k == 0 ? new Vector3(-Wall, Wall + 0.12f, -Wall) : new Vector3(0f, -Wall, -2f * Wall - 0.14f);
                sideNames[k] = planeMaps[q].name;
                sideClouds[k].Build(DrawRoot, ds.n, atlasTex != null ? ds.atlases : null, atlasTex);
                k++;
            }
            if (linkObject == null)
            {
                linkObject = new GameObject("PicmapLinks");
                linkObject.hideFlags = HideFlags.HideAndDontSave;
                linkObject.transform.SetParent(DrawRoot, false);
                linkMesh = new Mesh();
                linkMesh.hideFlags = HideFlags.HideAndDontSave;
                linkMesh.MarkDynamic();
                Shader sh = Resources.Load<Shader>("PicmapPoints");
                linkMaterial = new Material(sh != null ? sh : Shader.Find("Sprites/Default"));
                linkMaterial.hideFlags = HideFlags.HideAndDontSave;
                linkMaterial.renderQueue = 3100;
                linkObject.AddComponent<MeshFilter>().sharedMesh = linkMesh;
                MeshRenderer r = linkObject.AddComponent<MeshRenderer>();
                r.sharedMaterial = linkMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                PicmapCloud.NoOutline(r);
            }
            panelPlane[1] = middle;
            panelLabel[1] = new Vector3(0f, Wall + 0.12f, 0f);
            if (!PlanesLinked) zoomBeforePlanes = zoom;
            PlanesLinked = true;
            planes = layout;
            faceFront = !over ? false : faceFront;
            if (over) { yaw = 0f; pitch = 0f; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0; zoom = zoomBeforePlanes; }
            else if (walls)
            {
                // looked at from the open side of the corner; the view is centred on the middle of the box
                zoom = 2.5f; yaw = -32f; pitch = 22f;
                Vector3 mid = Seen(Rot() * new Vector3(0f, 0f, -Wall));
                pan = new Vector2(mid.x, mid.y);
            }
            else { zoom = 3.3f; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0; yaw = 0f; pitch = 0f; }
            dirty = true;
        }

        // The RGB box: each plane's flat map on its own wall - the first plane on the back wall (xy), the second
        // on the left wall (yz), the third on the floor (zx) - and inside the box the map of the three planes
        // together, in 3-D. An item of note is joined from its place inside to its place on each wall.
        bool rgbBusy;

        void RgbBox(List<PicMap> planeMaps)
        {
            PicMap sum = FindMade(CurrentMapping, PlanesOn, 3) ?? PlanesSum();     // inside: the 3-D map of the planes on
            if (sum == null) { status = "no 3-D map of the three planes together (tools/picmap_add_plane_maps.py makes it)"; PlanesAsWalls = false; return; }
            if (mapName != sum.name) { ShowMap(sum.name); if (mapName != sum.name) return; }
            for (int q = 0; q < 3; q++)
            {
                Vector3[] p = null;
                Run(LoadMap(ds.folder, ds, planeMaps[q].name, v => p = v, e => error = e));
                if (p == null) { Unlink(); return; }
                wallMaps[q] = p;
                sidePos[q] = new Vector3[p.Length];
                for (int i = 0; i < p.Length; i++) sidePos[q][i] = OnBox(q, p[i].x, p[i].y);
                sideNames[q] = planeMaps[q].name;
                sideClouds[q].Build(DrawRoot, ds.n, atlasTex != null ? ds.atlases : null, atlasTex);
                panelPlane[q] = q;
            }
            ApplyInside();
            panelLabel[0] = new Vector3(0f, Wall + 0.1f, Wall);
            panelLabel[1] = new Vector3(-Wall, Wall + 0.1f, 0f);
            panelLabel[2] = new Vector3(0f, -Wall - 0.12f, -Wall);
            LinkMesh();
            if (!PlanesLinked) zoomBeforePlanes = zoom;
            PlanesLinked = true;
            planes = PlaneLayout.Walls;
            faceFront = false;
            // looked into the corner the three walls make
            zoom = 2.3f; yaw = 35f; pitch = -22f; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0;
            dirty = true;
        }

        // plane 0: the back wall (xy), 1: the left wall (yz), 2: the floor (zx); the box is centred on the map's middle
        /// <summary>The 3-D map of another mapping, to put inside the cube; null when none is chosen (or it has none).</summary>
        public PicMap InsideOther()
        {
            if (ds == null || string.IsNullOrEmpty(insideMapping) || insideMapping == CurrentMapping) return null;
            foreach (PicMap m in ds.maps) if (MappingOf(m) == insideMapping && m.dims == 3) return m;
            return null;
        }

        /// <summary>The mappings with a 3-D map that can be put inside the cube (all but the one on its walls).</summary>
        public List<string> InsideCandidates()
        {
            List<string> l = new List<string>();
            foreach (string k in Mappings()) if (k != CurrentMapping && MappingDims(k).Contains(3)) l.Add(k);
            return l;
        }

        // what the cube holds inside: another mapping's 3-D map, the walls summed, or the 3-D map of the planes on
        void ApplyInside()
        {
            PicMap other = InsideOther();
            if (other != null) { Run(ShowInsideFrom(other.name)); return; }
            if (insideSum) { Glide(SumOfWalls()); dirty = true; return; }
            PicMap inside = FindMade(CurrentMapping, PlanesOn, 3);
            if (inside != null) Run(ShowInside(inside.name));
        }

        // another mapping's 3-D map inside the cube, brought to its size (-1..1): the walls stay this mapping's
        IEnumerator ShowInsideFrom(string name)
        {
            Vector3[] p = null;
            yield return LoadMap(ds.folder, ds, name, v => p = v, e => error = e);
            if (p == null || !PlanesLinked) yield break;
            Vector3 mean = Vector3.zero;
            foreach (Vector3 q in p) mean += q;
            mean /= Mathf.Max(1, p.Length);
            float big = 1e-9f;
            foreach (Vector3 q in p) big = Mathf.Max(big, Mathf.Abs(q.x - mean.x), Mathf.Abs(q.y - mean.y), Mathf.Abs(q.z - mean.z));
            Vector3[] fit = new Vector3[p.Length];
            for (int i = 0; i < p.Length; i++) fit[i] = (p[i] - mean) / big;
            Glide(fit);
            dirty = true;
        }

        // the flat maps on the box's walls, as loaded: R (xy), G (yz), B (zx)
        readonly Vector3[][] wallMaps = new Vector3[3][];

        /// <summary>Inside the RGB box, the sum of the walls: an item's x is its place across the R wall and the B
        /// floor, y up the R and G walls, z across the G wall and the B floor - per axis the mean of the walls of the
        /// planes on (one plane on: a flat copy of its wall through the middle).</summary>
        Vector3[] SumOfWalls()
        {
            Vector3[] r = wallMaps[0], g = wallMaps[1], b = wallMaps[2];
            Vector3[] s = new Vector3[ds.n];
            if (r == null || g == null || b == null) return (Vector3[])cur.Clone();
            bool R = PlaneShown(0), G = PlaneShown(1), B = PlaneShown(2);
            for (int i = 0; i < s.Length; i++)
            {
                float x = 0f, y = 0f, z = 0f;
                int nx = 0, ny = 0, nz = 0;
                if (R) { x += r[i].x; nx++; y += r[i].y; ny++; }
                if (G) { z += g[i].x; nz++; y += g[i].y; ny++; }
                if (B) { x += b[i].x; nx++; z += b[i].y; nz++; }
                s[i] = new Vector3(nx > 0 ? x / nx : 0f, ny > 0 ? y / ny : 0f, nz > 0 ? z / nz : 0f);
            }
            return s;
        }

        static Vector3 OnBox(int plane, float u, float v)
        {
            return plane == 0 ? new Vector3(u, v, Wall) : plane == 1 ? new Vector3(-Wall, v, u) : new Vector3(u, -Wall, v);
        }

        void LinkMesh()
        {
            if (linkObject != null) return;
            linkObject = new GameObject("PicmapLinks");
            linkObject.hideFlags = HideFlags.HideAndDontSave;
            linkObject.transform.SetParent(DrawRoot, false);
            linkMesh = new Mesh();
            linkMesh.hideFlags = HideFlags.HideAndDontSave;
            linkMesh.MarkDynamic();
            Shader sh = Resources.Load<Shader>("PicmapPoints");
            linkMaterial = new Material(sh != null ? sh : Shader.Find("Sprites/Default"));
            linkMaterial.hideFlags = HideFlags.HideAndDontSave;
            linkMaterial.renderQueue = 3100;
            linkObject.AddComponent<MeshFilter>().sharedMesh = linkMesh;
            MeshRenderer r = linkObject.AddComponent<MeshRenderer>();
            r.sharedMaterial = linkMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            PicmapCloud.NoOutline(r);
        }

        void DrawBox(Quaternion rot, Vector3 right, Vector3 up, float half, Vector3 eye, float perUnit)
        {
            for (int q = 0; q < 3; q++)
            {
                if (sidePos[q] == null) continue;
                sideClouds[q].Pictures(pictures);
                sideClouds[q].Style(glow, !ds.glyph);
                sideClouds[q].Opacity = opacity;
                sideClouds[q].Gain(Gains);
                sideClouds[q].Draw(sidePos[q], rot, right, up, half, color, scale, eye, perUnit);      // every wall, whatever the switches: they choose the inside
            }
            linkPts.Clear(); linkCols.Clear();
            int under = hover >= 0 ? hover : sceneHover;
            int stride = Mathf.Max(1, selList.Count / 60);
            for (int q = 0; q < selList.Count; q += stride) JoinBox(selList[q], rot, 46);
            if (focus >= 0 && focus < cur.Length) JoinBox(focus, rot, 255);
            if (under >= 0 && under < cur.Length && under != focus) JoinBox(under, rot, 200);
            for (int q = 0; q < 3; q++)
            {
                Color32 edge = PicmapCloud.Shown(PlaneTint[q]), grid = edge;
                edge.a = 200; grid.a = 36;
                for (int g = 0; g <= 4; g++)
                {
                    float t = -Wall + g * Wall / 2f;
                    Color32 col = g == 0 || g == 4 ? edge : grid;
                    BoxLine(OnBox(q, t, -Wall), OnBox(q, t, Wall), rot, col);
                    BoxLine(OnBox(q, -Wall, t), OnBox(q, Wall, t), rot, col);
                }
            }
            int[] index = new int[linkPts.Count];
            for (int i = 0; i < index.Length; i++) index[i] = i;
            linkMesh.Clear();
            linkMesh.SetVertices(linkPts);
            linkMesh.SetColors(linkCols);
            linkMesh.SetIndices(index, MeshTopology.Lines, 0);
            linkMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }

        void BoxLine(Vector3 a, Vector3 b, Quaternion rot, Color32 col)
        {
            linkPts.Add(rot * a); linkPts.Add(rot * b);
            linkCols.Add(col); linkCols.Add(col);
        }

        // from the item's place inside the box to its place on each wall shown, in that wall's colour
        void JoinBox(int i, Quaternion rot, byte alpha)
        {
            if (InsideHidden)
            {
                // nothing inside: the walls shown are joined to one another
                int last = -1;
                for (int q = 0; q < 3; q++)
                {
                    if (sidePos[q] == null) continue;
                    if (last >= 0)
                    {
                        Color32 c = PicmapCloud.Shown(new Color32(230, 232, 240, 255)); c.a = alpha;
                        linkPts.Add(rot * sidePos[last][i]); linkPts.Add(rot * sidePos[q][i]);
                        linkCols.Add(c); linkCols.Add(c);
                    }
                    last = q;
                }
                return;
            }
            Vector3 m = rot * cur[i];
            for (int q = 0; q < 3; q++)
            {
                if (sidePos[q] == null) continue;
                Color32 c = PicmapCloud.Shown(Color32.Lerp(PlaneTint[q], new Color32(255, 255, 255, 255), 0.35f));
                c.a = alpha;
                linkPts.Add(m); linkPts.Add(rot * sidePos[q][i]);
                linkCols.Add(c); linkCols.Add(c);
            }
        }

        /// <summary>An item on one of the RGB box's walls under the gui point, or -1.</summary>
        int PickWalls(Func<Vector3, Vector2> place, Vector2 at, float within, ref float best)
        {
            int found = -1;
            if (!PlanesLinked || PlanesSuperimposed) return -1;
            Quaternion r = Rot();
            for (int q = 0; q < 3; q++)
            {
                int plane = PlanesAsWalls ? q : q == 0 ? panelPlane[0] : panelPlane[2];
                if (sidePos[q] == null || plane < 0 || plane > 2 || !planeShown[plane]) continue;
                for (int i = 0; i < sidePos[q].Length; i++)
                {
                    if (scale[i] <= 0f) continue;
                    float d = (place(r * sidePos[q][i]) - at).sqrMagnitude;
                    if (d < best) { best = d; found = i; }
                }
            }
            return found;
        }

        void Unlink()
        {
            if (!PlanesLinked && linkObject == null) return;
            foreach (PicmapCloud c in sideClouds) c.Clear();
            sidePos[0] = sidePos[1] = sidePos[2] = null;
            PicmapCloud.Kill(linkMesh); PicmapCloud.Kill(linkMaterial); PicmapCloud.Kill(linkObject);
            linkMesh = null; linkMaterial = null; linkObject = null;
            if (PlanesLinked) { zoom = zoomBeforePlanes; pan = Vector2.zero; turnShift = Vector3.zero; pivotKept = false; anchorKey = 0; }
            PlanesLinked = false;
            if (planes != PlaneLayout.Space) planes = PlaneLayout.One;
            planeFit[0] = planeFit[1] = planeFit[2] = -1f;
            dirty = true;
        }

        readonly List<Vector3> linkPts = new List<Vector3>();
        readonly List<Color32> linkCols = new List<Color32>();

        /// <summary>The two other maps, and the lines joining the items of note across the three.</summary>
        void DrawSides(Quaternion rot, Vector3 right, Vector3 up, float half, Vector3 eye, float perUnit)
        {
            if (PlanesLinked && PlanesAsWalls && linkMesh != null) { DrawBox(rot, right, up, half, eye, perUnit); return; }
            if (!PlanesLinked || sidePos[0] == null || sidePos[1] == null) return;
            for (int k = 0; k < 2; k++)
            {
                int plane = Mathf.Clamp(panelPlane[k == 0 ? 0 : 2], 0, 2);
                sideClouds[k].Pictures(pictures);
                sideClouds[k].Style(glow, !ds.glyph);
                sideClouds[k].Opacity = opacity;
                sideClouds[k].Gain(Gains);
                sideClouds[k].Draw(sidePos[k], rot, right, up, half, PlanesSuperimposed ? TintedBy(plane) : color, planeShown[plane] ? scale : NoScale, eye, perUnit);
            }
            linkPts.Clear(); linkCols.Clear();
            int under = hover >= 0 ? hover : sceneHover;
            // the selection first, faint; then the item held and the one under the mouse, bright
            // a sample of the selection: enough lines to show where the group goes, few enough to see through
            int stride = Mathf.Max(1, selList.Count / 60);
            for (int q = 0; q < selList.Count; q += stride) Join(selList[q], rot, 46);
            if (focus >= 0 && focus < cur.Length) Join(focus, rot, 255);
            if (under >= 0 && under < cur.Length && under != focus) Join(under, rot, 200);
            if (!PlanesAsWalls && !PlanesSuperimposed)
            {
                // side by side: each map in its own frame and grid, in its plane's colour (left, middle, right)
                for (int w = 0; w < 3; w++)
                {
                    int plane = Mathf.Clamp(panelPlane[w], 0, 2);
                    if (!planeShown[plane]) continue;
                    float x0 = (w - 1) * SideStep;
                    Color32 edge = PicmapCloud.Shown(PlaneTint[plane]), grid = edge;
                    edge.a = 200; grid.a = 36;
                    for (int g = 0; g <= 4; g++)
                    {
                        float t = -Wall + g * Wall / 2f;
                        Color32 col = g == 0 || g == 4 ? edge : grid;
                        BoxLine(new Vector3(x0 + t, -Wall, 0f), new Vector3(x0 + t, Wall, 0f), rot, col);
                        BoxLine(new Vector3(x0 - Wall, t, 0f), new Vector3(x0 + Wall, t, 0f), rot, col);
                    }
                }
            }
            if (PlanesAsWalls)
            {
                // the three walls: each one's outline and a grid, in its plane's colour
                for (int w = 0; w < 3; w++)
                {
                    Color32 edge = PicmapCloud.Shown(PlaneTint[Mathf.Clamp(panelPlane[w], 0, 2)]), grid = edge;
                    edge.a = 200; grid.a = 36;
                    for (int g = 0; g <= 4; g++)
                    {
                        float t = -Wall + g * Wall / 2f;
                        Color32 col = g == 0 || g == 4 ? edge : grid;
                        // a wall's two directions: (u, v) -> a place in the box
                        WallLine(w, t, -Wall, t, Wall, rot, col);
                        WallLine(w, -Wall, t, Wall, t, rot, col);
                    }
                }
            }
            int[] index = new int[linkPts.Count];
            for (int i = 0; i < index.Length; i++) index[i] = i;
            linkMesh.Clear();
            linkMesh.SetVertices(linkPts);
            linkMesh.SetColors(linkCols);
            linkMesh.SetIndices(index, MeshTopology.Lines, 0);
            linkMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }

        // wall 0: the left wall (yz), 1: the back wall (xy, the map shown), 2: the floor (zx)
        static Vector3 OnWall(int wall, float u, float v)
        {
            return wall == 1 ? new Vector3(u, v, 0f) : wall == 0 ? new Vector3(-Wall, v, -Wall - u) : new Vector3(u, -Wall, -Wall + v);
        }

        void WallLine(int wall, float u0, float v0, float u1, float v1, Quaternion rot, Color32 col)
        {
            linkPts.Add(rot * OnWall(wall, u0, v0)); linkPts.Add(rot * OnWall(wall, u1, v1));
            linkCols.Add(col); linkCols.Add(col);
        }

        void Join(int i, Quaternion rot, byte alpha)
        {
            Color32 c = PicmapCloud.Shown(Color32.Lerp(color[i], new Color32(255, 255, 255, 255), 0.5f));
            c.a = alpha;
            Vector3 a = rot * sidePos[0][i], m = rot * cur[i], b = rot * sidePos[1][i];
            if (!planeShown[Mathf.Clamp(panelPlane[1], 0, 2)]) return;
            if (planeShown[Mathf.Clamp(panelPlane[0], 0, 2)]) { linkPts.Add(a); linkPts.Add(m); linkCols.Add(c); linkCols.Add(c); }
            if (planeShown[Mathf.Clamp(panelPlane[2], 0, 2)]) { linkPts.Add(m); linkPts.Add(b); linkCols.Add(c); linkCols.Add(c); }
        }

        void Glide(Vector3[] target)
        {
            from = (Vector3[])cur.Clone();
            to = target;
            anim = 0f;
            faceFront = Flat();
            if (Mathf.Approximately(zoom, 1.45f) || Mathf.Approximately(zoom, 1.85f)) zoom = HomeZoom();   // not zoomed by hand: keep the frame in view
            SetAxes(target);
        }

        /// <summary>True when a mapping is the dataset's own principal components (its axes can be chosen).</summary>
        public bool MappingIsPca(string key)
        {
            if (ds != null) foreach (PicMap m in ds.maps) if (MappingOf(m) == key) return m.method == "pca" && m.group != "planes";
            return false;
        }

        /// <summary>The principal components on the axes now chosen; at the first two (three in 3-D) - what the
        /// stored map is - the stored map again.</summary>
        void PcaAxesChanged()
        {
            int dims = livePca ? (pcAxis[2] >= 0 ? 3 : 2) : MapOf(mapName).dims;
            bool usual = pcAxis[0] == 0 && pcAxis[1] == 1 && (pcAxis[2] == -1 || pcAxis[2] == 2);
            if (usual) { dimensions = pcAxis[2] == 2 ? 3 : 2; livePca = false; ShowRequest(); return; }
            ShowPca();
        }

        void ShowPca()
        {
            if (pcs == null) return;
            int n = ds.n, k = ds.n_pcs;
            Vector3[] p = new Vector3[n];
            for (int i = 0; i < n; i++)
                p[i] = new Vector3(pcs[i * k + pcAxis[0]], pcs[i * k + pcAxis[1]], pcAxis[2] >= 0 ? pcs[i * k + pcAxis[2]] : 0f);
            livePca = true;
            Glide(p);
            if (colorBy == ByHonesty) SetColorBy(ByLabel);
        }

        void SetMorphTarget(string name)
        {
            Run(LoadMap(ds.folder, ds, name, v => { morphTarget = name; dirty = true; }, e => error = e));
        }

        // -- colour ---------------------------------------------------------------------
        // Ten hues chosen for a dark background, in a fixed order: a class keeps its colour whatever else is shown.
        // Ten classes on a scatter cannot all be told apart by colour alone (least of all with a colour-vision
        // deficiency), so a class is always also named: on the map, in the legend, on the card under the mouse.
        static readonly Color32[] Hues =
        {
            new Color32(0x39, 0x87, 0xe5, 255), new Color32(0xd9, 0x59, 0x26, 255), new Color32(0x19, 0x9e, 0x70, 255),
            new Color32(0xc9, 0x85, 0x00, 255), new Color32(0xd5, 0x51, 0x81, 255), new Color32(0x3f, 0xa3, 0x3f, 255),
            new Color32(0x90, 0x85, 0xe9, 255), new Color32(0xe6, 0x67, 0x67, 255), new Color32(0x35, 0xb0, 0xc9, 255),
            new Color32(0xb0, 0x7a, 0x4a, 255)
        };

        /// <summary>Class i's colour: the ten hues, then the same ten lighter, then darker.</summary>
        public static Color32 Palette(int i)
        {
            Color c = Hues[i % Hues.Length];
            int tier = (i / Hues.Length) % 3;
            if (tier == 1) c = Color.Lerp(c, Color.white, 0.42f);
            else if (tier == 2) c = Color.Lerp(c, Color.black, 0.34f);
            return c;
        }

        static readonly Color[] Ramp =
        {
            new Color(0.27f, 0.00f, 0.33f), new Color(0.23f, 0.32f, 0.55f), new Color(0.13f, 0.57f, 0.55f),
            new Color(0.37f, 0.79f, 0.38f), new Color(0.99f, 0.91f, 0.14f)
        };

        public static Color32 Gradient(float t)
        {
            t = Mathf.Clamp01(t) * (Ramp.Length - 1);
            int k = Mathf.Min((int)t, Ramp.Length - 2);
            return Color.Lerp(Ramp[k], Ramp[k + 1], t - k);
        }

        string[] ColorNames()
        {
            if (colorBy == ByLabel) return ds.choices;
            if (colorBy >= 0 && ds.fields[colorBy].type == "category") return ds.fields[colorBy].categories;
            return new string[0];
        }

        int[] ColorCodes()
        {
            if (colorBy == ByLabel) return label;
            if (colorBy >= 0 && ds.fields[colorBy].type == "category") return cat[colorBy];
            return null;
        }

        void SetColorBy(int by)
        {
            colorBy = by;
            if (by == ByHonesty)
            {
                PicMap m = MapOf(mapName);
                if (livePca || m.quality < 0f) colorBy = ByLabel;
                else if (!honesty.ContainsKey(mapName))
                {
                    string name = mapName;
                    Run(src.Bytes(ds.folder + "/" + m.file.Replace(".bytes", ".quality.bytes"),
                        b => { honesty[name] = PicmapSource.Floats(b); Recolor(); }, e => error = e));
                }
            }
            hidden = new bool[ColorNames().Length + 1];           // the last one: items with no value
            Recolor();
        }

        void Recolor()
        {
            if (ds == null) return;
            int n = ds.n;
            int[] codes = ColorCodes();
            string[] names = ColorNames();
            FitHidden(names.Length);                         // a class may have been added while running
            counts = new int[names.Length + 1];
            float[] values = null;
            float lo = 0f, hi = 1f;
            bool log = false;
            if (colorBy >= 0 && ds.fields[colorBy].type == "number")
            {
                values = num[colorBy];
                log = ds.fields[colorBy].log && ds.fields[colorBy].min > 0f;
                lo = log ? Mathf.Log(ds.fields[colorBy].min) : ds.fields[colorBy].min;
                hi = log ? Mathf.Log(ds.fields[colorBy].max) : ds.fields[colorBy].max;
            }
            else if (colorBy == ByHonesty) honesty.TryGetValue(mapName, out values);
            bool any = selList.Count > 0;
            Color32 grey = new Color32(120, 125, 135, 255);
            Refilter();
            for (int i = 0; i < n; i++)
            {
                Color32 c = grey;
                bool hide = !kept[i];
                if (codes != null)
                {
                    int k = codes[i] >= 0 && codes[i] < names.Length ? codes[i] : names.Length;
                    if (kept[i]) counts[k]++;           // the legend counts what the filters let through
                    hide |= hidden[k];
                    if (k < names.Length) c = ClassColour(k);
                }
                else if (values != null)
                {
                    float v = values[i];
                    c = Gradient(hi > lo ? ((log ? Mathf.Log(Mathf.Max(v, 1e-30f)) : v) - lo) / (hi - lo) : 0.5f);
                }
                float s = 1f;
                if (any)
                {
                    if (sel[i]) s = 1.5f;
                    else c = new Color32((byte)(c.r / 4), (byte)(c.g / 4), (byte)(c.b / 4), 150);
                }
                if (i == focus) { s = 2.4f; c = new Color32(255, 255, 255, 255); }
                color[i] = c;
                scale[i] = hide ? 0f : s;
            }
            CountLive(names);
            dirty = true;
        }

        // -- selection ---------------------------------------------------------------------
        void Rebuild()
        {
            selList.Clear();
            for (int i = 0; i < sel.Length; i++) if (sel[i]) selList.Add(i);
            PicmapCloud.Kill(meanTex);
            meanTex = null;
            selStamp++;
            Recolor();
            onSelectionChanged.Invoke(selList.Count);
        }

        /// <summary>mode 0: these become the selection; 1: added to it; 2: taken out of it.</summary>
        void Select(List<int> items, int mode)
        {
            shownGroup = -1;
            if (mode == 0) for (int i = 0; i < sel.Length; i++) sel[i] = false;
            foreach (int i in items) sel[i] = mode != 2;
            Rebuild();
        }

        /// <summary>What the selection is made of, for one field of the dataset.</summary>
        public class FieldSummary
        {
            public string title;
            public bool classes;
            // a class field: its commonest classes in the selection, how many, their share of it, how many times
            // commoner they are there than in the whole dataset, and their colour on the map (grey if another field colours it)
            public readonly List<string> names = new List<string>();
            public readonly List<int> counts = new List<int>();
            public readonly List<float> shares = new List<float>(), lifts = new List<float>();
            public readonly List<Color> colours = new List<Color>();
            public int none, more;
            // a number field: the selection's median and middle 80 %, and the whole dataset's
            public float median, low, high, allMedian, allLow, allHigh;
        }

        List<FieldSummary> summary;
        int summaryKey;
        readonly Dictionary<int, float[]> wholeOf = new Dictionary<int, float[]>();

        /// <summary>The selection, field by field: for a class field its `top` commonest classes; for a number field
        /// its median and middle 80 % beside the whole dataset's. Worked out again only when the selection changes.</summary>
        public List<FieldSummary> SelectionSummary(int top)
        {
            if (ds == null || selList.Count == 0 || cat == null) return new List<FieldSummary>();
            int key = selList.Count * 7919 + top + colorBy * 31;
            foreach (int i in selList) key = key * 31 + i;
            if (summary != null && key == summaryKey) return summary;
            summaryKey = key;
            summary = new List<FieldSummary>();
            for (int f = 0; f < ds.fields.Length; f++)
            {
                PicField field = ds.fields[f];
                FieldSummary fs = new FieldSummary { title = field.Shown, classes = field.type == "category" };
                if (fs.classes)
                {
                    if (cat[f] == null || field.categories == null) continue;
                    int k = field.categories.Length;
                    int[] inSel = new int[k];
                    foreach (int i in selList) { int c = cat[f][i]; if (c >= 0 && c < k) inSel[c]++; else fs.none++; }
                    float[] whole;
                    if (!wholeOf.TryGetValue(f, out whole))
                    {
                        whole = new float[k];
                        for (int i = 0; i < ds.n; i++) { int c = cat[f][i]; if (c >= 0 && c < k) whole[c]++; }
                        for (int c = 0; c < k; c++) whole[c] /= Mathf.Max(1, ds.n);
                        wholeOf[f] = whole;
                    }
                    List<int> order = new List<int>();
                    for (int c = 0; c < k; c++) if (inSel[c] > 0) order.Add(c);
                    order.Sort((a, b) => inSel[b].CompareTo(inSel[a]));
                    for (int o = 0; o < Mathf.Min(top, order.Count); o++)
                    {
                        int c = order[o];
                        float share = inSel[c] / (float)selList.Count;
                        fs.names.Add(field.categories[c]);
                        fs.counts.Add(inSel[c]);
                        fs.shares.Add(share);
                        fs.lifts.Add(whole[c] > 0f ? share / whole[c] : 0f);
                        fs.colours.Add(f == colorBy ? (Color)ClassColour(c) : new Color(0.55f, 0.58f, 0.63f));
                    }
                    fs.more = Mathf.Max(0, order.Count - top);
                }
                else
                {
                    if (num[f] == null) continue;
                    List<float> v = new List<float>();
                    foreach (int i in selList) v.Add(num[f][i]);
                    v.Sort();
                    fs.median = v[v.Count / 2]; fs.low = v[(int)(0.1f * (v.Count - 1))]; fs.high = v[(int)(0.9f * (v.Count - 1))];
                    float[] whole;
                    if (!wholeOf.TryGetValue(f, out whole))
                    {
                        float[] all = (float[])num[f].Clone();
                        Array.Sort(all);
                        whole = new[] { all[all.Length / 2], all[(int)(0.1f * (all.Length - 1))], all[(int)(0.9f * (all.Length - 1))] };
                        wholeOf[f] = whole;
                    }
                    fs.allMedian = whole[0]; fs.allLow = whole[1]; fs.allHigh = whole[2];
                }
                summary.Add(fs);
            }
            return summary;
        }

        public void ClearSelection()
        {
            if (ds == null) return;
            Select(new List<int>(), 0);
            lastOutline = null;
        }

        void Grow()
        {
            if (nn == null) return;
            int k = ds.k_neighbors;
            List<int> add = new List<int>();
            foreach (int i in selList)
                for (int j = 0; j < k; j++) add.Add(nn[i * k + j]);
            Select(add, 1);
        }

        void SelectNeighbours(int i)
        {
            if (nn == null) return;
            int k = ds.k_neighbors;
            List<int> add = new List<int> { i };
            for (int j = 0; j < k; j++) add.Add(nn[i * k + j]);
            Select(add, selMode == 2 ? 2 : 1);
        }

        void SelectCategory(int k)
        {
            int[] codes = ColorCodes();
            int nNames = ColorNames().Length;
            if (codes == null) return;
            List<int> items = new List<int>();
            for (int i = 0; i < codes.Length; i++)
                if ((codes[i] >= 0 && codes[i] < nNames ? codes[i] : nNames) == k) items.Add(i);
            Select(items, selMode);
        }

        // a label for the selection, else for the item shown in the Item panel (held, or under the mouse)
        void SetLabel(int choice, int shown)
        {
            if (selList.Count == 0 && focus < 0 && shown >= 0 && shown < label.Length)
            {
                label[shown] = choice;
                try { PicmapSource.SaveLabels(ds, label); status = "labels saved"; }
                catch (Exception e) { error = "could not save the labels: " + e.Message; }
                Recolor();
                return;
            }
            SetLabel(choice);
        }

        void SetLabel(int choice)
        {
            foreach (int i in selList) label[i] = choice;
            if (selList.Count == 0 && focus >= 0) label[focus] = choice;
            try { PicmapSource.SaveLabels(ds, label); status = "labels saved"; }
            catch (Exception e) { error = "could not save the labels: " + e.Message; }
            Recolor();
        }

        void CopyFieldToLabel(int field)
        {
            string[] names = ds.fields[field].categories;
            foreach (int i in selList)
            {
                int c = Array.IndexOf(ds.choices, names[cat[field][i]]);
                if (c >= 0) label[i] = c;
            }
            try { PicmapSource.SaveLabels(ds, label); status = "labels saved"; }
            catch (Exception e) { error = "could not save the labels: " + e.Message; }
            Recolor();
        }

        // -- geometry: map space <-> interface ------------------------------------------------
        /// <summary>What the map turns about, in its own space: the item held, else the middle of the items selected.
        /// False: neither (it turns about where the last one was, or about its own middle).</summary>
        bool PivotNow(out Vector3 p, out int key)
        {
            p = Vector3.zero;
            key = 0;
            if (cur == null) return false;
            if (focus >= 0 && focus < cur.Length) { p = cur[focus]; key = focus + 1; return true; }
            if (selList.Count == 0) return false;
            int k = -1 - (selList.Count * 7919 + selList[0] * 31 + selList[selList.Count - 1]);
            if (k != selMidKey || selMidTick != tickCount)
            {
                // the middle of the selection, once per tick (the items move while a map changes)
                Vector3 sum = Vector3.zero;
                int n = 0;
                foreach (int i in selList) if (i >= 0 && i < cur.Length) { sum += cur[i]; n++; }
                if (n == 0) return false;
                selMid = sum / n;
                selMidKey = k;
                selMidTick = tickCount;
            }
            p = selMid;
            key = k;
            return true;
        }
        Vector3 selMid;
        int selMidKey, selMidTick = -1, tickCount;

        /// <summary>The point the map turns about, in the scene.</summary>
        Vector3 PivotWorld()
        {
            Quaternion r = Rot();
            Vector3 p;
            int key;
            if (PivotNow(out p, out key)) return MapToWorld(r * p);
            return MapToWorld(r * (pivotKept ? pivotKeptAt : Vector3.zero));
        }

        Quaternion Rot()
        {
            // as a camera orbiting the map shows it: the map turns round its own
            // vertical, then tilts about the screen's horizontal, so a drag up or down always tilts it toward the eye
            Quaternion r = OrbitView.ModelRotation(-yaw, -pitch);
            // The map turns about the item held (else the middle of the items selected): when one is chosen, the
            // place it is drawn at is kept (anchor), and the turned map is always placed so that it is drawn there -
            // in the scene and in every view, whatever their cameras do. Once let go, the map turns on about where it
            // was, until the view is reset. Worked out whole each time, nothing summed: it cannot drift.
            Vector3 p;
            int key;
            if (PivotNow(out p, out key))
            {
                if (key != anchorKey || !pivotKept) { anchor = anchorRot * p + turnShift; anchorKey = key; }
                pivotKept = true;
                pivotKeptAt = p;
            }
            else p = pivotKeptAt;
            if (pivotKept)
            {
                Vector3 shift = anchor - r * p;
                if (shift != turnShift) { turnShift = shift; FollowViewer(); }
            }
            anchorRot = r;
            return r;
        }
        bool pivotKept;
        Vector3 pivotKeptAt, anchor;
        int anchorKey;
        Quaternion anchorRot = Quaternion.identity;

        // Where the turned map is moved to, in its own units, so that it turns about the item held; zero until then.
        Vector3 turnShift;

        /// <summary>A point of the turned map (rot * position), in the scene.</summary>
        Vector3 MapToWorld(Vector3 turned) { return transform.TransformPoint(turned + turnShift); }
        Quaternion pivotRot = Quaternion.identity;
        int pivotItem = -1;

        // The viewer's camera looks along the scene's axes, not the viewer's own: the viewer turned in the scene (its
        // Transform) is seen turned in its window and the Game view, as a turn of the map there is seen in the scene;
        // moved or scaled in the scene, it is seen moved or larger (the camera keeps its place and its size in the
        // scene). The view's slide (pan) and zoom are in the camera's axes, in the viewer's units (its scale, Y):
        // the camera is `unit` times further, its picture `unit` times taller.
        Quaternion seenTurn = Quaternion.identity;
        Matrix4x4 seenTo = Matrix4x4.identity, seenFrom = Matrix4x4.identity;      // the viewer's space to the scene's, and back
        float seenUnit = 1f;
        [NonSerialized] Vector3 seenPlace, seenScale;
        [NonSerialized] Quaternion seenAt;
        [NonSerialized] bool placeSeen;

        /// <summary>A point of the viewer's own space (a turned map's, with its shift), in the camera's axes.</summary>
        Vector3 Seen(Vector3 local) { return seenTo.MultiplyVector(local) / seenUnit; }

        /// <summary>A point in the camera's axes, in the viewer's own space.</summary>
        Vector3 FromSeen(Vector3 seen) { return seenFrom.MultiplyVector(seen * seenUnit); }

        // the camera's right and up, in the viewer's own space (what the squares face for it)
        Vector3 CamRight { get { return FromSeen(Vector3.right); } }
        Vector3 CamUp { get { return FromSeen(Vector3.up); } }

        // the viewer moved, scaled or turned in the scene (by hand, an Undo): the camera keeps its place and size in
        // the scene, the view sliding and zooming the other way, so the map is seen moved, larger or smaller, turned
        // (a reset view comes back onto it, framed)
        void FollowPlace()
        {
            Vector3 now = transform.position, size = transform.lossyScale;
            Quaternion turn = transform.rotation;
            if (placeSeen)
            {
                float unit = Mathf.Max(Mathf.Abs(size.y), 1e-6f);
                if (size != seenScale)
                {
                    float by = Mathf.Max(Mathf.Abs(seenScale.y), 1e-6f) / unit;
                    zoom *= by; zoomGoal *= by;
                    pan *= by; panGoal *= by;
                    dirty = true;
                }
                if (now != seenPlace)
                {
                    Vector3 by = now - seenPlace;
                    Vector2 slide = new Vector2(by.x, by.y) / unit;
                    pan -= slide;
                    panGoal -= slide;
                    dirty = true;
                }
                if (turn != seenAt) dirty = true;
            }
            seenPlace = now;
            seenScale = size;
            seenAt = turn;
            placeSeen = true;
        }

        Vector2 ToGui(Vector3 rotated)
        {
            float w = zoom * view.width / Mathf.Max(view.height, 1f);
            Vector3 c = Seen(rotated + turnShift);
            return new Vector2(view.x + ((c.x - pan.x) / w * 0.5f + 0.5f) * view.width,
                               view.y + (0.5f - (c.y - pan.y) / zoom * 0.5f) * view.height);
        }

        /// <summary>A point of the view, in the camera's axes (as the view's slide is).</summary>
        Vector2 ToSeen(Vector2 gui)
        {
            float w = zoom * view.width / Mathf.Max(view.height, 1f);
            return new Vector2(((gui.x - view.x) / view.width - 0.5f) * 2f * w + pan.x,
                               (0.5f - (gui.y - view.y) / view.height) * 2f * zoom + pan.y);
        }

        /// <summary>A point of the view, on the map's own plane (a flat map's, unturned).</summary>
        Vector2 ToMap(Vector2 gui)
        {
            Vector2 c = ToSeen(gui);
            Vector3 o = FromSeen(new Vector3(c.x, c.y, 0f)) - turnShift, d = FromSeen(Vector3.forward);
            Vector3 p = o + d * (Mathf.Abs(d.z) > 1e-4f ? -o.z / d.z : 0f);
            return new Vector2(p.x, p.y);
        }

        int Pick(Vector2 gui, float within)
        {
            Quaternion r = Rot();
            int best = -1;
            float d2 = within * within;
            for (int i = 0; i < cur.Length && !InsideHidden; i++)
            {
                if (scale[i] <= 0f) continue;
                float d = (ToGui(r * cur[i]) - gui).sqrMagnitude;
                if (d < d2) { d2 = d; best = i; }
            }
            int onWall = PickWalls(ToGui, gui, within, ref d2);
            return onWall >= 0 ? onWall : best;
        }

        static bool Inside(List<Vector2> poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y) &&
                    p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x) inside = !inside;
            return inside;
        }

        void LassoDone(int mode)
        {
            if (lasso.Count < 3) return;
            Quaternion r = Rot();
            List<int> items = new List<int>();
            for (int i = 0; i < cur.Length; i++)
                if (scale[i] > 0f && Inside(lasso, ToGui(r * cur[i]))) items.Add(i);
            Select(items, mode);
            lastOutline = null;
            if (Flat() && Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)) < 0.5f && Mathf.Abs(pitch) < 0.5f)     // an outline is kept in the map's own plane
            {
                lastOutline = new Vector2[lasso.Count];
                for (int i = 0; i < lasso.Count; i++) lastOutline[i] = ToMap(lasso[i]);
            }
        }

        /// <summary>The outline of the selection on a flat map: its convex hull.</summary>
        Vector2[] Hull()
        {
            List<Vector2> p = new List<Vector2>();
            foreach (int i in selList) p.Add(new Vector2(cur[i].x, cur[i].y));
            if (p.Count < 3) return null;
            p.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            List<Vector2> h = new List<Vector2>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = h.Count;
                for (int k = 0; k < p.Count; k++)
                {
                    Vector2 q = pass == 0 ? p[k] : p[p.Count - 1 - k];
                    while (h.Count >= start + 2)
                    {
                        Vector2 a = h[h.Count - 2], b = h[h.Count - 1];
                        if ((b.x - a.x) * (q.y - a.y) - (b.y - a.y) * (q.x - a.x) > 0f) break;
                        h.RemoveAt(h.Count - 1);
                    }
                    h.Add(q);
                }
                h.RemoveAt(h.Count - 1);
            }
            return h.Count >= 3 ? h.ToArray() : null;
        }

        void SaveContour(bool fromHull)
        {
            if (selList.Count == 0) return;
            Vector2[] outline = fromHull ? (Flat() ? Hull() : null) : lastOutline;
            SavedContour c = new SavedContour();
            int number = contours.Count + 1;
            bool taken = true;
            while (taken)
            {
                taken = false;
                foreach (SavedContour other in contours) if (other.name == "collection " + number) taken = true;
                if (taken) number++;
            }
            c.name = "collection " + number;
            c.map = livePca ? "pca " + (pcAxis[0] + 1) + "-" + (pcAxis[1] + 1) : mapName;
            c.items = selList.ToArray();
            int m = outline != null ? outline.Length : 0;
            c.x = new float[m];
            c.y = new float[m];
            for (int i = 0; i < m; i++) { c.x[i] = outline[i].x; c.y[i] = outline[i].y; }
            contours.Add(c);
            SaveGroups();
            status = c.name + ": " + c.items.Length + " items";
        }

        void WriteExport()
        {
            Export x = new Export();
            x.dataset = ds.folder;
            List<SavedLabel> l = new List<SavedLabel>();
            for (int i = 0; i < label.Length; i++)
                if (label[i] >= 0) l.Add(new SavedLabel { item = i, label = ds.choices[label[i]] });
            x.labels = l.ToArray();
            x.contours = contours.ToArray();
            string path = Path.Combine(Application.persistentDataPath, "picmap_export_" + ds.folder + ".json");
            try { File.WriteAllText(path, JsonUtility.ToJson(x, true)); status = "written: " + path; }
            catch (Exception e) { error = "could not write " + path + ": " + e.Message; }
        }

        // -- pictures ---------------------------------------------------------------------------
        bool Tile(int i, out Texture2D tex, out Rect uv, out int atlas, out int inside)
        {
            tex = null; uv = new Rect(); atlas = -1; inside = 0;
            if (atlasTex == null) return false;
            for (int k = 0; k < ds.atlases.Length; k++)
            {
                PicAtlas a = ds.atlases[k];
                if (i >= a.first && i < a.first + a.count)
                {
                    atlas = k; inside = i - a.first; tex = atlasTex[k];
                    uv = PicmapCloud.TileUV(a, tex, inside);
                    return true;
                }
            }
            return false;
        }

        /// <summary>The average picture of the selection: what its items have in common.</summary>
        void MakeMean()
        {
            if (atlasTex == null || selList.Count == 0) return;
            int t = ds.atlases[0].tile;
            float[] acc = new float[t * t * 4];
            int step = Mathf.Max(1, selList.Count / 800), used = 0;
            for (int s = 0; s < selList.Count; s += step)
            {
                Texture2D tex; Rect uv; int a, inside;
                if (!Tile(selList[s], out tex, out uv, out a, out inside)) continue;
                if (atlasPix[a] == null)
                {
                    try { atlasPix[a] = tex.GetPixels32(0); }
                    catch (Exception) { return; }
                }
                int x0 = (inside % ds.atlases[a].columns) * t, y0 = tex.height - (inside / ds.atlases[a].columns + 1) * t;
                for (int y = 0; y < t; y++)
                    for (int x = 0; x < t; x++)
                    {
                        Color32 p = atlasPix[a][(y0 + y) * tex.width + x0 + x];
                        int o = (y * t + x) * 4;
                        if (ds.glyph) { acc[o] += p.a; acc[o + 1] += p.a; acc[o + 2] += p.a; }
                        else { acc[o] += p.r; acc[o + 1] += p.g; acc[o + 2] += p.b; }
                    }
                used++;
            }
            if (used == 0) return;
            Color32[] px = new Color32[t * t];
            for (int k = 0; k < px.Length; k++)
                px[k] = new Color32((byte)(acc[4 * k] / used), (byte)(acc[4 * k + 1] / used), (byte)(acc[4 * k + 2] / used), 255);
            meanTex = new Texture2D(t, t, TextureFormat.RGBA32, false);
            meanTex.hideFlags = HideFlags.HideAndDontSave;
            meanTex.filterMode = FilterMode.Point;
            meanTex.SetPixels32(px);
            meanTex.Apply();
        }

        /// <summary>True once AddPlaneValues has been run on the open dataset.</summary>
        public bool HasPlaneValues { get { return ds != null && Array.Exists(ds.fields, f => f.name == "leading_plane"); } }

        /// <summary>How concentrated a plane's light is, and how much of the picture's light it holds, for a tile
        /// of pixels (stride: the row length the tile sits in).
        ///
        /// Concentration: the plane's level above its own background (its median over the tile), and then the
        /// brightness the plane's light sits at on average - sum of v squared over sum of v, between 0 and 1.
        /// A plane whose light is gathered in a few bright pixels scores high; one that is spread wide and faint
        /// scores low, however much light that adds up to. The plane with the highest concentration is the one
        /// that draws the item most sharply: the leading plane. Total light is not it - it rewards whatever
        /// spreads the most.</summary>
        public static void PlaneMeasures(Color32[] pix, int x0, int y0, int tile, int stride, float[] concentration, float[] light)
        {
            int[][] hist = { new int[256], new int[256], new int[256] };
            for (int y = 0; y < tile; y++)
            {
                int row = (y0 + y) * stride + x0;
                for (int x = 0; x < tile; x++) { Color32 c = pix[row + x]; hist[0][c.r]++; hist[1][c.g]++; hist[2][c.b]++; }
            }
            int half = tile * tile / 2;
            double all = 0;
            for (int c = 0; c < 3; c++)
            {
                int median = 0, seen = 0;
                while (median < 255 && seen + hist[c][median] <= half) seen += hist[c][median++];
                double sum = 0, squares = 0, total = 0;
                for (int level = 0; level < 256; level++)
                {
                    total += (double)level * hist[c][level];
                    if (level <= median) continue;
                    double v = level - median;
                    sum += v * hist[c][level];
                    squares += v * v * hist[c][level];
                }
                concentration[c] = sum > 0 ? (float)(squares / sum / 255.0) : 0f;
                light[c] = (float)total;
                all += total;
            }
            for (int c = 0; c < 3; c++) light[c] = all > 0 ? (float)(light[c] / all) : 0f;
        }

        public static int Leading(float[] concentration)
        {
            return concentration[0] >= concentration[1] && concentration[0] >= concentration[2] ? 0 : concentration[1] >= concentration[2] ? 1 : 2;
        }

        /// <summary>For a dataset of colour pictures whose three colours are three things: adds, as values of the
        /// items, which plane leads in each picture (the most concentrated: see PlaneMeasures), each plane's
        /// concentration, and each plane's share of the picture's light. The map can then be coloured by them.
        /// Worked out here from the pictures; gone when the dataset is closed.</summary>
        public void AddPlaneValues()
        {
            if (ds == null || atlasTex == null || ds.glyph || HasPlaneValues) return;
            int n = ds.n;
            int[] leading = new int[n];
            float[][] conc = { new float[n], new float[n], new float[n] }, share = { new float[n], new float[n], new float[n] };
            float[] c3 = new float[3], l3 = new float[3];
            for (int a = 0; a < ds.atlases.Length; a++)
            {
                Color32[] pix;
                try { pix = atlasPix[a] ?? atlasTex[a].GetPixels32(0); }
                catch (Exception e) { error = "these pictures cannot be read: " + e.Message; return; }
                PicAtlas at = ds.atlases[a];
                int W = atlasTex[a].width, H = atlasTex[a].height, t = at.tile;
                for (int inside = 0; inside < at.count; inside++)
                {
                    int i = at.first + inside;
                    if (i >= n) break;
                    PlaneMeasures(pix, (inside % at.columns) * t, H - (inside / at.columns + 1) * t, t, W, c3, l3);
                    for (int c = 0; c < 3; c++) { conc[c][i] = c3[c]; share[c][i] = l3[c]; }
                    leading[i] = Leading(c3);
                }
            }
            string[] ch = ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
            List<PicField> fields = new List<PicField>(ds.fields);
            List<int[]> cats = new List<int[]>(cat);
            List<float[]> nums = new List<float[]>(num);
            fields.Add(new PicField
            {
                name = "leading_plane", title = "leading plane", type = "category", categories = ch, file = "",
                about = "The plane that draws the item most sharply: the one whose light, above its own background, is the most concentrated in bright pixels. Not the one with the most light in total, which is whichever spreads the widest. Worked out here from the pictures.",
                colours = new[] { new Color32(235, 70, 70, 255), new Color32(70, 210, 90, 255), new Color32(90, 130, 255, 255) }
            });
            cats.Add(leading); nums.Add(null);
            for (int c = 0; c < 3; c++)
            {
                fields.Add(new PicField
                {
                    name = "plane_concentration_" + c, title = "concentration of " + ch[c], type = "number", categories = new string[0], min = 0f, max = 1f, file = "",
                    about = "How gathered this plane's light is: the brightness its light sits at on average, above the plane's background (0 to 1). High: a sharp, bright shape. Low: spread and faint."
                });
                cats.Add(null); nums.Add(conc[c]);
            }
            for (int c = 0; c < 3; c++)
            {
                fields.Add(new PicField
                {
                    name = "plane_light_" + c, title = "light in " + ch[c], type = "number", categories = new string[0], min = 0f, max = 1f, file = "",
                    about = "How much of the picture's light is in this plane, background included: 0.33 each when the three are equal. A wide, faint plane scores high here: it is not which plane leads."
                });
                cats.Add(null); nums.Add(share[c]);
            }
            ds.fields = fields.ToArray();
            cat = cats.ToArray();
            num = nums.ToArray();
            status = "added: the leading plane, each plane's concentration and its light";
            for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == "leading_plane") SetColorBy(f);
        }

        /// <summary>The colour of class k of what colours the map: its own if it has one, else the palette's.</summary>
        Color32 ClassColour(int k)
        {
            PicField f = ds != null && colorBy >= 0 && colorBy < ds.fields.Length ? ds.fields[colorBy] : null;
            return f != null && f.colours != null && k >= 0 && k < f.colours.Length ? f.colours[k] : Palette(k);
        }

        Vector3 Gains
        {
            get
            {
                if (ds != null && ds.glyph) return Vector3.one;
                Vector3 g = gain * brightness;
                for (int c = 0; c < 3; c++) if (!planeShown[c]) g[c] = 0f;   // a plane not shown: its colour out of the pictures
                return g;
            }
        }

        // The pictures drawn in the panels (the item, its neighbours, the selection) with the gains: a small
        // texture per item shown, made from its tile and kept while the gains stay the same.
        readonly Dictionary<int, Texture2D> gained = new Dictionary<int, Texture2D>();
        readonly Queue<int> gainedOrder = new Queue<int>();

        void ForgetGained()
        {
            foreach (Texture2D t in gained.Values) PicmapCloud.Kill(t);
            gained.Clear();
            gainedOrder.Clear();
        }

        void SetGains(Vector3 perColour, float all)
        {
            gain = perColour;
            brightness = all;
            ForgetGained();
            dirty = true;
        }

        Texture2D GainedTile(int i, Texture2D tex, Rect uv, int tile)
        {
            Texture2D made;
            if (gained.TryGetValue(i, out made) && made != null) return made;
            Color[] px;
            try { px = tex.GetPixels(Mathf.RoundToInt(uv.x * tex.width), Mathf.RoundToInt(uv.y * tex.height), tile, tile, 0); }
            catch (Exception) { return null; }
            Vector3 g = Gains;
            for (int k = 0; k < px.Length; k++) px[k] = new Color(Mathf.Min(1f, px[k].r * g.x), Mathf.Min(1f, px[k].g * g.y), Mathf.Min(1f, px[k].b * g.z), px[k].a);
            made = new Texture2D(tile, tile, TextureFormat.RGBA32, false);
            made.hideFlags = HideFlags.HideAndDontSave;
            made.wrapMode = TextureWrapMode.Clamp;
            made.SetPixels(px);
            made.Apply();
            gained[i] = made;
            gainedOrder.Enqueue(i);
            while (gainedOrder.Count > 400)
            {
                int old = gainedOrder.Dequeue();
                Texture2D gone;
                if (old != i && gained.TryGetValue(old, out gone)) { PicmapCloud.Kill(gone); gained.Remove(old); }
            }
            return made;
        }

        // -- every frame, playing or not ---------------------------------------------------------
        void Update()
        {
            if (!Application.isPlaying) return;
            Tick();
#if UNITY_EDITOR
            FollowHeld();
#endif
        }

#if UNITY_EDITOR
        void EditorTick()
        {
            if (this == null) return;
            NoteAppAway();
            if (Application.isPlaying || !isActiveAndEnabled) return;
            int did = Tick();
            FollowHeld();
            if (did == 0 && Time.realtimeSinceStartup < NamesSlideUntil) did = 1;     // names still sliding to their place
            if (did > 0 && Changed != null) Changed();
            // the hand's moment is over: the Scene views are drawn once more, for the arrow to come back
            if (sceneHandUntil > 0 && UnityEditor.EditorApplication.timeSinceStartup > sceneHandUntil) { sceneHandUntil = 0; UnityEditor.SceneView.RepaintAll(); }
            UnityEditor.EditorWindow over = UnityEditor.EditorWindow.mouseOverWindow;
            if (did == 0 && ds != null && window == null && over != null && over.GetType().Name == "GameView") over.Repaint();   // the item under the mouse
            if (did == 2) UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            else if (did == 1)
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
        }

        // Attract Mode starting with an item held: the Scene views glide it to their middle. (The map turns about
        // it by itself: see Rot.)
        void FollowHeld()
        {
            float clock = Time.realtimeSinceStartup, dt = Mathf.Clamp(clock - followClock, 0f, 0.2f);
            followClock = clock;
            Vector3 p;
            int key;
            bool turning = Attracting;
            if (ds == null || !PivotNow(out p, out key)) { centring.Clear(); followTurning = turning; return; }
            Vector3 at = PivotWorld();
            // Attract Mode starting with an item held: each view glides it to its middle (in the view's plane), so
            // the map is seen turning about it
            if (turning && !followTurning)
                foreach (UnityEditor.SceneView s in UnityEditor.SceneView.sceneViews)
                {
                    if (s == null || s.camera == null) continue;
                    Vector3 move = at - s.pivot, forward = s.camera.transform.forward;
                    centring[s] = move - forward * Vector3.Dot(move, forward);
                }
            followTurning = turning;
            foreach (UnityEditor.SceneView s in UnityEditor.SceneView.sceneViews)
            {
                Vector3 left;
                if (s == null || !centring.TryGetValue(s, out left)) continue;
                Vector3 step = left * (1f - Mathf.Exp(-dt * 5f));
                left -= step;
                if (left.sqrMagnitude < 1e-8f) centring.Remove(s); else centring[s] = left;
                s.LookAtDirect(s.pivot + step, s.rotation);
                s.Repaint();
            }
        }
        readonly Dictionary<UnityEditor.SceneView, Vector3> centring = new Dictionary<UnityEditor.SceneView, Vector3>();
        float followClock;
        bool followTurning;

        // When Unity last came to the front: the click that brings it there lands in a view too, and is not a
        // click on the map (it would let go of the item held, or of the object).
        static double appFocusedAt = -10.0;
        [UnityEditor.InitializeOnLoadMethod]
        static void WatchAppFocus()
        {
            UnityEditor.EditorApplication.focusChanged += on => { if (on) appFocusedAt = UnityEditor.EditorApplication.timeSinceStartup; };
        }
        // (Unity reports coming to the front only after it has handled that click: the editor's tick notes when it
        // was last in the background instead - it ticks there too.)
        static double appAwayAt = -10.0;
        static void NoteAppAway()
        {
            if (!UnityEditorInternal.InternalEditorUtility.isApplicationActive) appAwayAt = UnityEditor.EditorApplication.timeSinceStartup;
        }
        internal static bool FocusingClick
        {
            get
            {
                double now = UnityEditor.EditorApplication.timeSinceStartup;
                return now - appAwayAt < 0.6 || now - appFocusedAt < 1.0;
            }
        }

        // -- a Scene view: the axes' texts, and the item under the mouse ---------------------------
        Vector2 sceneFrom, sceneTo;
        bool sceneDragging, sceneArmed;

        Quaternion sceneRot;
        Vector3 scenePivot, sceneRight, sceneUp;
        float scenePerPixel;
        bool sceneLockWas, sceneLocked;
        int sceneClicks;
        bool sceneOverMap;
        double sceneHandUntil;
        int sceneMoves;
        string sceneSaid = "nothing yet";

        [Tooltip("Shows, at the bottom of a Scene view, what the viewer sees of the mouse there: for finding out why a click or the hand does not do what it should.")]
        public bool debugInput;
        double sceneLetGoAt = -10;

        /// <summary>A double click moves the centre of a Scene view (what it turns about) to what was clicked - the
        /// item, or the place under the mouse - sideways and up or down only, as the camera sees it: the
        /// centre keeps its depth, so the view slides across without coming nearer or going further.</summary>
        /// <summary>The mouse is over the map as a Scene view shows it: inside the outline of its frame (with the
        /// room its texts take), or on an item.</summary>
        bool OverFrame(UnityEditor.SceneView sv, Vector2 mouse, Quaternion rot)
        {
            if (PickScene(mouse) >= 0) return true;
            Vector3 lo = axes.Lo, hi = axes.Hi;
            if (lo == hi)
            {
                // no frame worked out: the items' own box
                lo = hi = cur[0];
                for (int i = 1; i < cur.Length; i += Mathf.Max(1, cur.Length / 2000)) { lo = Vector3.Min(lo, cur[i]); hi = Vector3.Max(hi, cur[i]); }
            }
            Vector3 m = Vector3.one * axes.Margin;
            lo -= m; hi += m;
            // the outline of the box as seen: the hull of its eight corners
            List<Vector2> pts = new List<Vector2>();
            for (int k = 0; k < 8; k++)
            {
                Vector3 w = MapToWorld(rot * new Vector3((k & 1) == 0 ? lo.x : hi.x, (k & 2) == 0 ? lo.y : hi.y, (k & 4) == 0 ? lo.z : hi.z));
                if (sv.camera.WorldToViewportPoint(w).z <= 0f) return false;        // partly behind the camera: left to Unity
                pts.Add(UnityEditor.HandleUtility.WorldToGUIPoint(w));
            }
            pts.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            List<Vector2> hull = new List<Vector2>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int k = 0; k < pts.Count; k++)
                {
                    Vector2 q = pass == 0 ? pts[k] : pts[pts.Count - 1 - k];
                    while (hull.Count >= start + 2)
                    {
                        Vector2 a = hull[hull.Count - 2], b = hull[hull.Count - 1];
                        if ((b.x - a.x) * (q.y - a.y) - (b.y - a.y) * (q.x - a.x) > 0f) break;
                        hull.RemoveAt(hull.Count - 1);
                    }
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull.Count >= 3 && Inside(hull, mouse);
        }

        void CentreScene(UnityEditor.SceneView sv, Vector2 mouse, int item, Quaternion rot)
        {
            sceneSaid = "double click: centring on " + (item >= 0 ? "item " + item : "the place clicked");
            Vector3 forward = sv.camera.transform.forward, target;
            if (item >= 0) target = MapToWorld(rot * cur[item]);
            else
            {
                Ray ray = UnityEditor.HandleUtility.GUIPointToWorldRay(mouse);
                target = ray.origin + ray.direction * (Vector3.Dot(sv.pivot - ray.origin, forward) / Mathf.Max(1e-6f, Vector3.Dot(ray.direction, forward)));
            }
            Vector3 move = target - sv.pivot;
            move -= forward * Vector3.Dot(move, forward);            // not in depth
            sv.LookAt(sv.pivot + move, sv.rotation, sv.size, sv.orthographic, false);
        }
        int sceneDrag;                   // 0: turn the view (or a click), 1: move the view, 2: a rectangle of items, 3: a lasso
        readonly List<Vector2> sceneLasso = new List<Vector2>();

        // a drag on the map selects (rather than turns the view) when the Selection panel's tool is the lasso or
        // the rectangle, or with Shift
        bool SceneSelects(Event e) { return e.button == 0 && !Presenting && (tool == 1 || tool == 2 || e.shift); }

        /// <summary>The mouse in a Scene view, taken before Unity's own tools see it. Once the map is selected the
        /// view is an orbiting one, as a 3-D event display's: a drag turns it about its centre, Option (Alt) +
        /// drag moves it - the reverse of the Scene view's habit - Shift + drag selects, a click picks.</summary>
        void SceneInput(UnityEditor.SceneView sv)
        {
            if (this == null || offstage || stoodDown || ds == null || cur == null || !drawn || sv == null || sv.camera == null) return;
            Event e = Event.current;
            sv.wantsMouseMove = true;
            // using the map pauses Attract Mode: the mouse moving over it (so that what it aims at holds still), a
            // click, a drag, the wheel, a key; the mouse elsewhere in the view does not
            if (e.type == EventType.MouseDrag || e.type == EventType.MouseDown || e.type == EventType.ScrollWheel || e.type == EventType.KeyDown) Touch(true);
            else if (e.type == EventType.MouseMove && attractMode && OverFrame(sv, e.mousePosition, Rot())) Touch(true);
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Quaternion rot = Rot();
            bool outreach = Presenting;
            // A first click on the map selects the viewer's object, as for any object of the scene: the Inspector
            // and the Picmap window then show its tools, and the view turns about the map from then on.
            bool chosen = UnityEditor.Selection.activeGameObject == gameObject;
            if (!chosen && e.type == EventType.MouseDown && e.button == 0 && e.clickCount >= 2 && centreOnClick &&
                UnityEditor.EditorApplication.timeSinceStartup - sceneLetGoAt < 0.6)
            {
                // the second click of a double click on nothing, whose first let go of the object: the object is
                // taken back and the view is centred there
                UnityEditor.Selection.activeGameObject = gameObject;
                CentreScene(sv, e.mousePosition, -1, rot);
                e.Use();
            }
            else if (!chosen && !(e.type == EventType.MouseDown && SceneSelects(e) && OverFrame(sv, e.mousePosition, rot)))
            {
                sceneHover = -1;
                sceneArmed = false;
                // not selected yet: a click on the map selects it, so the map itself is what can be clicked
                if (e.type == EventType.MouseMove)
                {
                    sceneOverMap = OverFrame(sv, e.mousePosition, rot);
                    sceneMoves++;
                    sv.Repaint();
                }
                // anywhere on the map selects it: an item, the ground between the items, the frame, its texts
                if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && OverFrame(sv, e.mousePosition, rot))
                {
                    UnityEditor.Selection.activeGameObject = gameObject;
                    sceneSaid = "click on the map: the object is selected";
                    if (SelectedInScene != null) SelectedInScene(this);
                    e.Use();
                }
            }
            else if (e.type == EventType.MouseMove)
            {
                int h = PickScene(e.mousePosition);
                sv.Repaint();                                // every move: the hand is then that of where the mouse is now
                sceneMoves++;
                if (h != sceneHover && Changed != null) { sceneHover = h; Changed(); }
                sceneHover = h;
            }
            else if (e.type == EventType.ScrollWheel && !sv.in2DMode)
            {
                // The wheel zooms about what is under the mouse, not about the middle of the view: the point of
                // the scene under the mouse (at the depth of the view's centre) stays under it.
                Ray ray = UnityEditor.HandleUtility.GUIPointToWorldRay(e.mousePosition);
                Vector3 forward = sv.camera.transform.forward;
                float along = Vector3.Dot(sv.pivot - ray.origin, forward) / Mathf.Max(1e-6f, Vector3.Dot(ray.direction, forward));
                Vector3 under = ray.origin + ray.direction * along;
                // an item under the mouse: the zoom is about that item itself, at its own depth
                int hit = PickScene(e.mousePosition);
                if (hit >= 0) under = MapToWorld(Rot() * cur[hit]);
                float f = Mathf.Exp(Mathf.Clamp(e.delta.y, -20f, 20f) * 0.04f);
                float size = Mathf.Clamp(sv.size * f, 0.01f, 1000f);
                f = size / sv.size;
                sv.pivot = under + (sv.pivot - under) * f;
                sv.size = size;
                e.Use();
                sv.Repaint();
            }
            else if (e.type == EventType.MouseDown && (e.button == 0 || e.button == 1))
            {
                // Shift + drag on the map before it is selected: selected, and the rectangle starts at once
                if (!chosen) { UnityEditor.Selection.activeGameObject = gameObject; if (SelectedInScene != null) SelectedInScene(this); }
                // a lock this left on (a drag whose release never came) is taken off before anything else
                if (sceneLocked) { sv.isRotationLocked = sceneLockWas; sceneLocked = false; }
                // remembered here, not only in the editor's "hot control": another panel of the view may reset that
                GUIUtility.hotControl = id;
                sceneArmed = true;
                // the right button always turns the view; the left turns it, or with Option moves it, or with Shift selects
                // the right button always turns the view; the left selects with the Selection panel's tool (lasso,
                // rectangle) or with Shift (the tool, else a rectangle), else turns it, or with Option moves it
                sceneDrag = e.button == 1 ? 0 : SceneSelects(e) ? (tool == 1 ? 3 : 2) : e.alt || sv.in2DMode ? 1 : 0;
                sceneFrom = sceneTo = e.mousePosition;
                sceneLasso.Clear();
                if (sceneDrag == 3) sceneLasso.Add(e.mousePosition);
                sceneDragging = false;
                sceneClicks = e.clickCount;
                sceneSaid = "button down: " + (e.clickCount >= 2 ? "second click of a double click" : "click " + e.clickCount) + (e.shift ? " + Shift" : "") + (e.alt ? " + Option" : "");
                sceneRot = sv.rotation; scenePivot = sv.pivot;
                sceneRight = sv.camera.transform.right; sceneUp = sv.camera.transform.up;
                scenePerPixel = UnityEditor.HandleUtility.GetHandleSize(sv.pivot) / 80f;
                // Unity's own habit is Option + drag = turn: while this drag lasts the view may not be turned by it
                if (sceneDrag == 1) { sceneLockWas = sv.isRotationLocked; sv.isRotationLocked = true; sceneLocked = true; }
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && sceneArmed)
            {
                sceneTo = e.mousePosition;
                if ((sceneTo - sceneFrom).sqrMagnitude > 36f) sceneDragging = true;
                if (sceneDrag == 3 && (sceneLasso[sceneLasso.Count - 1] - e.mousePosition).sqrMagnitude > 9f) sceneLasso.Add(e.mousePosition);
                // from where the drag started, not step by step: one movement of the mouse gives one result,
                // however many events it is sent as
                Vector2 by = sceneTo - sceneFrom;
                if (sceneDragging && sceneDrag == 0)
                {
                    // About the item held, else the map itself, wherever the view has been moved to since: the
                    // whole view goes round that point, by this event's own movement, set through LookAtDirect
                    // (the call a view's own orbit uses; setting its rotation alone left it where it was).
                    Vector3 centre = PivotWorld();
                    Quaternion was = sv.rotation;
                    Quaternion turn = Quaternion.AngleAxis(e.delta.x * 0.25f, Vector3.up) * Quaternion.AngleAxis(e.delta.y * 0.25f, was * Vector3.right);
                    sv.LookAtDirect(centre + turn * (sv.pivot - centre), turn * was);
                }
                else if (sceneDragging && sceneDrag == 1)
                    sv.LookAtDirect(scenePivot - (sceneRight * by.x - sceneUp * by.y) * scenePerPixel, sv.rotation);
                e.Use();
                sv.Repaint();
            }
            else if ((e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) && sceneArmed)
            {
                sceneArmed = false;
                if (GUIUtility.hotControl == id) GUIUtility.hotControl = 0;
                if (sceneLocked) { sv.isRotationLocked = sceneLockWas; sceneLocked = false; }
                int mode = e.control || e.command ? 2 : e.shift ? 1 : 0;
                int boxMode = e.control || e.command ? 2 : selMode;      // the rectangle: as the Selection panel says (new selection by default)
                if (sceneDragging && sceneDrag == 2)
                {
                    Rect box = Rect.MinMaxRect(Mathf.Min(sceneFrom.x, sceneTo.x), Mathf.Min(sceneFrom.y, sceneTo.y),
                                               Mathf.Max(sceneFrom.x, sceneTo.x), Mathf.Max(sceneFrom.y, sceneTo.y));
                    List<int> items = new List<int>();
                    Matrix4x4 m = transform.localToWorldMatrix * Matrix4x4.Translate(turnShift) * Matrix4x4.Rotate(rot);
                    for (int i = 0; i < cur.Length; i++)
                    {
                        if (scale[i] <= 0f) continue;
                        Vector3 w = m.MultiplyPoint3x4(cur[i]);
                        if (sv.camera.WorldToViewportPoint(w).z <= 0f) continue;
                        if (box.Contains(UnityEditor.HandleUtility.WorldToGUIPoint(w))) items.Add(i);
                    }
                    Later(() => Select(items, boxMode));
                }
                else if (sceneDragging && sceneDrag == 3 && sceneLasso.Count >= 3)
                {
                    // the items whose place on the screen falls inside the lasso
                    List<Vector2> loop = new List<Vector2>(sceneLasso);
                    List<int> items = new List<int>();
                    Matrix4x4 m = transform.localToWorldMatrix * Matrix4x4.Translate(turnShift) * Matrix4x4.Rotate(rot);
                    for (int i = 0; i < cur.Length; i++)
                    {
                        if (scale[i] <= 0f) continue;
                        Vector3 w = m.MultiplyPoint3x4(cur[i]);
                        if (sv.camera.WorldToViewportPoint(w).z <= 0f) continue;
                        if (Inside(loop, UnityEditor.HandleUtility.WorldToGUIPoint(w))) items.Add(i);
                    }
                    Later(() => Select(items, boxMode));
                    sceneLasso.Clear();
                }
                else if (!sceneDragging)
                {
                    int hit = PickScene(e.mousePosition);
                    // an item added while running, first (it sits beside the known items most like it)
                    string liveHit = PickLive(q => UnityEditor.HandleUtility.WorldToGUIPoint(MapToWorld(q)), e.mousePosition, 12f, out float liveD);
                    if (liveHit != null)
                    {
                        Later(() => PickedLive(liveHit));
                        sceneDragging = false;
                        e.Use();
                        return;
                    }
                    // an item of the reference collection drawn under the map, when no item of the map is under the mouse
                    if (hit < 0)
                    {
                        Ray refRay = UnityEditor.HandleUtility.GUIPointToWorldRay(e.mousePosition);
                        int refHit = PickReference(refRay, transform.localToWorldMatrix * Matrix4x4.Translate(turnShift) * Matrix4x4.Rotate(rot), out float refOff, out Vector3 refAt);
                        float refReach = refHit >= 0 ? UnityEditor.HandleUtility.GetHandleSize(refAt) * 0.17f : 0f;
                        if (refHit >= 0 && refOff <= refReach * refReach)
                        {
                            Later(() => HoldReference(refHit));
                            sceneDragging = false;
                            e.Use();
                            sv.Repaint();
                            return;
                        }
                    }
                    if (hit >= 0)
                    {
                        // the view glides to the item clicked, which becomes what it turns about
                        if (centreOnClick && sceneClicks >= 2) CentreScene(sv, e.mousePosition, hit, rot);
                        Later(() =>
                        {
                            refFocus = -1; refColouredFor = int.MinValue;
                            focus = hit;
                            LiveHeld = null;                 // one thing held on the map at a time
                            tab = 1;
                            if (mode != 0) Select(new List<int> { hit }, mode);
                            else Recolor();
                        });
                    }
                    else if (e.button == 0)
                    {
                        // a click on nothing lets go of the item held; with none held, of the object itself,
                        // as a click on nothing does for any object of the scene
                        if (centreOnClick && sceneClicks >= 2) CentreScene(sv, e.mousePosition, -1, rot);     // a double click on nothing: the view is centred there
                        else if (FocusingClick) sceneSaid = "the click that brought Unity to the front: nothing let go";
                        else if (focus >= 0 || refFocus >= 0) { sceneSaid = "click on nothing: the item held is let go"; Later(() => { focus = -1; HoldReference(-1); }); }
                        else if (OverFrame(sv, e.mousePosition, rot)) sceneSaid = "click on the map's ground: nothing to do";     // only a click outside the map lets go of the object
                        else { sceneSaid = "click on nothing: the object is deselected"; UnityEditor.Selection.activeGameObject = null; sceneLetGoAt = UnityEditor.EditorApplication.timeSinceStartup; }
                    }
                }
                sceneDragging = false;
                e.Use();
                sv.Repaint();
            }
        }

        // -- a Scene view: the axes' texts, the rectangle being drawn, the marks on the items
        // The Scene views whose own grid this viewer switched off, to switch it back on later.
        readonly List<UnityEditor.SceneView> gridsHidden = new List<UnityEditor.SceneView>();

        // and those whose sky it switched off (the background is then the viewer's own colour)
        readonly List<UnityEditor.SceneView> skiesHidden = new List<UnityEditor.SceneView>();

        void SceneGrid(UnityEditor.SceneView sv)
        {
            if (hideSceneGrid && ds != null)
            {
                if (sv.showGrid) { sv.showGrid = false; if (!gridsHidden.Contains(sv)) gridsHidden.Add(sv); }
            }
            else if (gridsHidden.Count > 0) { foreach (UnityEditor.SceneView v in gridsHidden) if (v != null) v.showGrid = true; gridsHidden.Clear(); }
            if (backdrop && ds != null)
            {
                if (sv.sceneViewState.showSkybox) { sv.sceneViewState.showSkybox = false; if (!skiesHidden.Contains(sv)) skiesHidden.Add(sv); sv.Repaint(); }
            }
            else if (skiesHidden.Count > 0) { foreach (UnityEditor.SceneView v in skiesHidden) if (v != null) { v.sceneViewState.showSkybox = true; v.Repaint(); } skiesHidden.Clear(); }
        }

        void RestoreSceneGrids()
        {
            foreach (UnityEditor.SceneView sv in gridsHidden) if (sv != null) sv.showGrid = true;
            gridsHidden.Clear();
            foreach (UnityEditor.SceneView sv in skiesHidden) if (sv != null) { sv.sceneViewState.showSkybox = true; sv.Repaint(); }
            skiesHidden.Clear();
        }

        void OnScene(UnityEditor.SceneView sv)
        {
            if (this == null || offstage || sv == null || stoodDown) return;
            SceneGrid(sv);
            if (ds == null || cur == null || !drawn || sv.camera == null) return;
            Event e = Event.current;
            Quaternion rot = Rot();
            bool outreach = Presenting;
            bool chosen = UnityEditor.Selection.activeGameObject == gameObject;
            if (e.type != EventType.Repaint && e.type != EventType.Layout && e.type != EventType.MouseDown && e.type != EventType.MouseUp) return;
            Textures();
            TipStyles();
            UnityEditor.Handles.BeginGUI();
            // The hand stays a moment after the mouse leaves an item: between two items a slow mouse would
            // otherwise make it blink (hand, arrow, hand).
            bool overClickable = chosen ? sceneHover >= 0 && !sceneDragging && !outreach : sceneOverMap;
            double nowAt = UnityEditor.EditorApplication.timeSinceStartup;
            if (overClickable) sceneHandUntil = nowAt + 0.35;
            if (nowAt < sceneHandUntil && !sceneDragging) HandCursor(e.mousePosition);
            if (debugInput && e.type == EventType.Repaint)
            {
                string line = "Picmap input   object selected: " + (chosen ? "yes" : "no") + "   tool: " + UnityEditor.Tools.current + "   under the mouse: " + (chosen ? (sceneHover >= 0 ? "item " + sceneHover : "nothing") : (sceneOverMap ? "the map" : "nothing")) +
                              "   held: " + (focus >= 0 ? focus.ToString() : "none") + "   mouse moves seen: " + sceneMoves + "   last: " + sceneSaid;
                GUI.color = Color.black; GUI.DrawTexture(new Rect(0f, sv.position.height - 68f, sv.position.width, 18f), white);
                GUI.color = Color.white; GUI.Label(new Rect(6f, sv.position.height - 67f, sv.position.width - 12f, 16f), line, tipText);
            }
            if (e.type == EventType.Repaint && axes.Shown)
                foreach (PicmapAxes.Text t in axes.Texts)
                {
                    Vector3 w = MapToWorld(rot * t.at);
                    if (sv.camera.WorldToViewportPoint(w).z <= 0f) continue;
                    Vector2 g = UnityEditor.HandleUtility.WorldToGUIPoint(w);
                    AxisText(g, UnityEditor.HandleUtility.WorldToGUIPoint(MapToWorld(rot * (t.at + t.along * 0.2f))), t);
                }
            if (e.type == EventType.Repaint && !outreach)
            {
                Camera sc = sv.camera;
                MapNames(q => { Vector3 w = MapToWorld(rot * q); return sc.WorldToViewportPoint(w).z > 0f ? UnityEditor.HandleUtility.WorldToGUIPoint(w) : new Vector2(-9999f, -9999f); },
                         new Rect(0f, 0f, sv.position.width, sv.position.height));
            }
            if (e.type == EventType.Repaint)
            {
                if (sceneDragging && sceneDrag == 3 && sceneLasso.Count > 1)
                {
                    // the lasso as it is drawn, closed back to where it started
                    Color cyan = new Color(0.3f, 0.9f, 1f, 1f);
                    for (int i = 0; i < sceneLasso.Count; i++)
                    {
                        Vector2 a = sceneLasso[i], b = sceneLasso[(i + 1) % sceneLasso.Count];
                        GuiLine(a, b, i == sceneLasso.Count - 1 ? new Color(0.3f, 0.9f, 1f, 0.45f) : cyan);
                        GuiLine(a + Vector2.one * 0.5f, b + Vector2.one * 0.5f, i == sceneLasso.Count - 1 ? new Color(0.3f, 0.9f, 1f, 0.45f) : cyan);
                    }
                }
                else if (sceneDragging && sceneDrag == 2)
                {
                    Rect box = Rect.MinMaxRect(Mathf.Min(sceneFrom.x, sceneTo.x), Mathf.Min(sceneFrom.y, sceneTo.y),
                                               Mathf.Max(sceneFrom.x, sceneTo.x), Mathf.Max(sceneFrom.y, sceneTo.y));
                    GUI.color = new Color(0.3f, 0.9f, 1f, 0.12f);
                    GUI.DrawTexture(box, white);
                    GUI.color = new Color(0.3f, 0.9f, 1f, 1f);
                    GUI.DrawTexture(new Rect(box.x, box.y, box.width, 1f), white);
                    GUI.DrawTexture(new Rect(box.x, box.yMax, box.width, 1f), white);
                    GUI.DrawTexture(new Rect(box.x, box.y, 1f, box.height), white);
                    GUI.DrawTexture(new Rect(box.xMax, box.y, 1f, box.height), white);
                    GUI.color = Color.white;
                }
                else if (sceneHover >= 0 && sceneHover < cur.Length && sceneHover != focus)
                {
                    Marker(UnityEditor.HandleUtility.WorldToGUIPoint(MapToWorld(rot * cur[sceneHover])));
                    if (CardOverMap) Tip(e.mousePosition, sceneHover, sv.position.width, sv.position.height);
                }
                if (focus >= 0 && focus < cur.Length) Marker(UnityEditor.HandleUtility.WorldToGUIPoint(MapToWorld(rot * cur[focus])));
            }
            UnityEditor.Handles.EndGUI();
        }

        int PickScene(Vector2 mouse)
        {
            Ray ray = UnityEditor.HandleUtility.GUIPointToWorldRay(mouse);
            Matrix4x4 m = transform.localToWorldMatrix * Matrix4x4.Translate(turnShift) * Matrix4x4.Rotate(Rot());
            int best = -1;
            float bestD = float.MaxValue;
            Vector3 bestW = Vector3.zero;
            for (int i = 0; i < cur.Length && !InsideHidden; i++)
            {
                if (scale[i] <= 0f) continue;
                Vector3 w = m.MultiplyPoint3x4(cur[i]);
                Vector3 v = w - ray.origin;
                float along = Vector3.Dot(v, ray.direction);
                if (along <= 0f) continue;
                float d = v.sqrMagnitude - along * along;
                if (d < bestD) { bestD = d; best = i; bestW = w; }
            }
            if (PlanesLinked && !PlanesSuperimposed)
            {
                // the walls, or the maps beside the middle one: what is under the mouse as the view shows it, within about fourteen pixels
                float most = 14f * 14f;
                int onWall = PickWalls(q => UnityEditor.HandleUtility.WorldToGUIPoint(MapToWorld(q)), mouse, 14f, ref most);
                if (onWall >= 0)
                {
                    if (best < 0) return onWall;
                    Vector2 g = UnityEditor.HandleUtility.WorldToGUIPoint(bestW);
                    if ((g - mouse).sqrMagnitude > most) return onWall;
                }
            }
            if (best < 0) return -1;
            float reach = UnityEditor.HandleUtility.GetHandleSize(bestW) * 0.17f;      // about fourteen pixels
            return bestD <= reach * reach ? best : -1;
        }
#endif

        /// <summary>0: nothing moved; 1: the map was drawn again; 2: something was done (the interface must follow).</summary>
        // What draws the map hangs from an object of its own, not from the viewer: an object selected in the editor
        // has itself and everything under it outlined, and 25,000 outlined points read as one blue glow. This
        // object follows the viewer's place, turn and size instead.
        GameObject drawRoot;

        Transform DrawRoot
        {
            get
            {
                if (drawRoot == null)
                {
                    drawRoot = new GameObject("Picmap drawing");
                    drawRoot.hideFlags = HideFlags.HideAndDontSave;
                    FollowViewer();
                }
                return drawRoot.transform;
            }
        }

        void FollowViewer()
        {
            seenTurn = transform.rotation;
            seenTo = transform.localToWorldMatrix;
            seenFrom = transform.worldToLocalMatrix;
            seenUnit = Mathf.Max(Mathf.Abs(transform.lossyScale.y), 1e-6f);
            if (drawRoot == null) return;
            Transform d = drawRoot.transform;
            Vector3 at = transform.TransformPoint(turnShift);
            if (d.position != at) d.position = at;
            if (d.rotation != transform.rotation) d.rotation = transform.rotation;
            if (d.localScale != transform.lossyScale) d.localScale = transform.lossyScale;
            if (drawRoot.layer != gameObject.layer) drawRoot.layer = gameObject.layer;
        }

        // The turning's time not yet stepped, and how often it is stepped in the editor (see Tick).
        float turnHeld;
        const float EditorTurnRate = 30f;

        // The viewer's camera on a part of the screen, set only when it moved (see Tick).
        void CamRect(Rect r) { if (cam.rect != r) cam.rect = r; }

        int Tick()
        {
            tickCount++;
            FollowViewer();
            FollowPlace();
            if (StandDown()) return 0;
            FollowFull();
            FollowReferenceMap();
            float now = Time.realtimeSinceStartup;
            float dt = Mathf.Clamp(now - lastTick, 0f, 0.1f);
            lastTick = now;
            if (focus < 0) clock += dt;                  // the outreach morph holds while an item is held
            int did = 0;
            if (applyFields) { Apply(); did = 2; }
            // nothing done for a while: the viewer goes idle
            if (deferred.Count > 0)
            {
                Action[] run = deferred.ToArray();
                deferred.Clear();
                foreach (Action a in run) a();
                did = 2;
            }
            if (job != null) { FollowCompute(); did = 2; }
            if (ds == null || cur == null || cam == null) return did;
            if (attractMode && (hover >= 0 || sceneHover >= 0)) lastTouched = now;     // the mouse resting on an item: being looked at
            if (focus != focusDrawn) { focusDrawn = focus; dirty = true; }               // the frame shows with an item held in outreach
            bool turning = Attracting;
            Vector3 pv;
            int pk;
            if (turning && !turningWas && PivotNow(out pv, out pk)) { Vector3 q = Seen(Rot() * pv + turnShift); panGoal = new Vector2(q.x, q.y); panGliding = true; }
            turningWas = turning;
            if (focus != lastPicked) { lastPicked = focus; onItemPicked.Invoke(focus); }
            Remember();
            bool outreach = Presenting;
            if (outreach)
            {
                if (playMorph) { morph = Mathf.PingPong(clock * 0.12f, 1.2f) - 0.1f; }
                Vector3[] a, b;
                if ((morph != shownMorph || dirty) && maps.TryGetValue(morphFrom, out a) && maps.TryGetValue(morphTarget, out b))
                {
                    shownMorph = morph;
                    float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(morph));
                    for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(a[i], b[i], t);
                    dirty = true;
                }
            }
            else if (TickTimeline(dt)) { }
            else if (anim < 1f)
            {
                anim = Mathf.Min(1f, anim + dt / 0.9f);
                float t = Mathf.SmoothStep(0f, 1f, anim);
                for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(from[i], to[i], t);
                dirty = true;
            }
            float flat = outreach ? Mathf.Clamp01(morph) : (Flat() ? 1f : 0f);
            // The camera orbits whatever the map: a flat one can be tilted like a sheet. It is brought to face the
            // viewer once, when the map becomes flat, and left alone as soon as it is turned by hand.
            if (outreach ? flat >= 1f : faceFront)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)) > 0.05f || Mathf.Abs(pitch) > 0.05f)
                {
                    yaw = Mathf.LerpAngle(yaw, 0f, dt * 4f);
                    pitch = Mathf.Lerp(pitch, 0f, dt * 4f);
                    dirty = true;
                }
                else faceFront = false;
            }
            else if (outreach ? outreachTurn && flat < 1f && focus < 0 && now - lastTouched >= pauseTime : Attracting)
            {
                // Attract Mode turns a flat map as well, like a sheet; the outreach show turns only the 3-D shape.
                // An item held stops both: the map holds still while it is looked at
                // In the editor a step at most 30 times a second: a few degrees a second needs no more, and
                // every step draws the map and every view again (it went as fast as the GPU allowed).
                turnHeld += dt;
#if UNITY_EDITOR
                // and none while the editor is behind other windows: nobody sees it turn, and each step drew the
                // map and the Scene view again at every tick (28 ms a tick, measured 2026-11-05)
                if (!Application.isPlaying && !UnityEditorInternal.InternalEditorUtility.isApplicationActive) turnHeld = 0f;
#endif
                if (turnHeld > 0f && (Application.isPlaying || turnHeld >= 1f / EditorTurnRate))
                {
                    yaw += outreach ? rotateSpeed * (1f - flat) * turnHeld : attractSpeed * turnHeld;
                    turnHeld = 0f;
                    dirty = true;
                }
            }
            // the axis the map turns about, as a reference: while the outreach shape turns, and while Attract Mode
            // turns the map; an item held hides it, and the map's own axes show instead
            bool spin = focus < 0 && (outreach ? flat < 1f : Attracting);
            if (spin != spinAxis.Shown) dirty = true;
            // The camera's settings only when they changed: assigned at every editor tick, even to the same
            // values, they marked the scene changed, and every view was drawn again at every tick.
            if (cam.backgroundColor != background) cam.backgroundColor = background;
            if (zoomGliding)
            {
                zoom = Mathf.Lerp(zoom, zoomGoal, 1f - Mathf.Exp(-dt * 7f));
                if (Mathf.Abs(zoom - zoomGoal) < 1e-4f * Mathf.Max(1f, zoomGoal)) { zoom = zoomGoal; zoomGliding = false; }
                dirty = true;
            }
            if (turnGliding)
            {
                float k = 1f - Mathf.Exp(-dt * 7f);
                yaw = Mathf.LerpAngle(yaw, yawGoal, k); pitch = Mathf.Lerp(pitch, pitchGoal, k);
                if (Mathf.Abs(Mathf.DeltaAngle(yaw, yawGoal)) < 0.05f && Mathf.Abs(pitch - pitchGoal) < 0.05f) { yaw = yawGoal; pitch = pitchGoal; turnGliding = false; }
                dirty = true;
            }
            float camSize = zoom * seenUnit;                 // (the viewer scaled in the scene: as many times taller)
            if (cam.orthographicSize != camSize) cam.orthographicSize = camSize;
            if (cam.farClipPlane != 200f * seenUnit) { cam.farClipPlane = 200f * seenUnit; cam.nearClipPlane = 0.01f * seenUnit; }
            if (panGliding)
            {
                pan = Vector2.Lerp(pan, panGoal, 1f - Mathf.Exp(-dt * 9f));
                if ((pan - panGoal).sqrMagnitude < 1e-8f) { pan = panGoal; panGliding = false; }
                dirty = true;
            }
            // the camera along the scene's axes, wherever the viewer is turned: the view slides in them
            Quaternion back = Quaternion.Inverse(seenTurn);
            Vector3 camAt = FromSeen(new Vector3(pan.x, pan.y, -50f));
            if (cam.transform.localPosition != camAt) cam.transform.localPosition = camAt;
            if (cam.transform.localRotation != back) cam.transform.localRotation = back;
            float viewH;
            if (window != null)
            {
                // a window renders the camera into a texture the size of the map's area
                CamRect(new Rect(0f, 0f, 1f, 1f));
                viewH = guiSeen ? view.height : 900f;
            }
            else if (guiSeen && screenW > 0f && screenH > 0f)
            {
                float s = Scale();
                CamRect(new Rect(view.x * s / screenW, 1f - (view.y + view.height) * s / screenH, view.width * s / screenW, view.height * s / screenH));
                viewH = view.height;
            }
            else
            {
                // no interface has been drawn yet (no Game view): the whole picture is the map, sized as a 900 px high one
                CamRect(new Rect(0f, 0f, 1f, 1f));
                viewH = 900f;
            }
            RecountLive();                               // items added since the last frame: the legend's counts, once
            if (LiveFading()) dirty = true;              // a new item added while running still fading in
            if (dirty || !drawn)
            {
                float px = pictures ? Mathf.Max(pointPx * 3f, 10f) : pointPx;
                cloud.Pictures(pictures);
                cloud.Style(glow, !ds.glyph);
                cloud.Opacity = opacity;
                cloud.Gain(Gains);
                cloud.Backdrop(false);
                drawnPx = px;
                drawnHalf = 0.5f * px * 2f * zoom / Mathf.Max(viewH, 1f);
                // pictures have a size on the map: nearer, they are larger (never under a few pixels)
                if (pictures) drawnHalf = Mathf.Max(0.5f * pictureSize, 0.5f * 6f * 2f * zoom / Mathf.Max(viewH, 1f));
                else if (pointsGrow)
                {
                    // a dot has a size on the map, the one Point Size gives at the first zoom: nearer, it is larger;
                    // further, it keeps at least a pixel and a half so the map does not vanish
                    dotHalf = 0.5f * px * 2f * 1.45f / Mathf.Max(viewH, 1f);
                    drawnHalf = Mathf.Max(dotHalf, 0.5f * 1.5f * 2f * zoom / Mathf.Max(viewH, 1f));
                }
                drawnRight = CamRight;
                drawnUp = CamUp;
                facing = cam;
                facingHalf = drawnHalf;
                cloud.Draw(cur, Rot(), drawnRight, drawnUp, drawnHalf, MainColours(), MainScale());
                DrawSides(Rot(), drawnRight, drawnUp, drawnHalf, Vector3.zero, 0f);
                DrawReference(Rot(), drawnRight, drawnUp, drawnHalf, Vector3.zero, 0f);
                DrawLive(Rot(), drawnRight, drawnUp, drawnHalf, Vector3.zero, 0f);
                axes.Shown = showAxes && (!outreach || focus >= 0) && !(PlanesLinked && !PlanesSuperimposed);
                axes.Draw(Rot());
                spinAxis.Shown = spin;
                if (spin) spinAxis.Spin(Rot() * (pivotKept ? pivotKeptAt : Vector3.zero), 1.25f, new Color32(205, 214, 228, 210));
                dirty = false;
                drawn = true;
                hoverStale = true;
                if (did == 0) did = 1;
            }
            return did;
        }

        // -- the squares face whichever camera is about to draw them: the viewer's own, or a Scene view's
        void FaceSrp(ScriptableRenderContext context, Camera c)
        {
            Face(c);
        }

        void Face(Camera c)
        {
            // a Scene view: its background (sky, or the editor's grey) replaced by the viewer's own, before it is drawn
            if (offstage && c != cam) return;                   // (offstage: its own camera only, never a Scene view's)
            if (backdrop && ds != null && c != null && c.cameraType == CameraType.SceneView)
            {
                c.clearFlags = CameraClearFlags.SolidColor;
                c.backgroundColor = background;
            }
            if (!drawn || stoodDown || ds == null || cur == null || cam == null || c == null) return;
            if (c != cam && c.cameraType != CameraType.SceneView) return;
            Vector3 right = CamRight, up = CamUp, eye = Vector3.zero;
            float half = drawnHalf, perUnit = 0f;
            if (c != cam)
            {
                right = transform.InverseTransformDirection(c.transform.right);
                up = transform.InverseTransformDirection(c.transform.up);
                // as many pixels across as in the viewer's own view, however close this camera is
                float unit = Mathf.Max(transform.lossyScale.y, 1e-6f);
                if (pictures) half = 0.5f * pictureSize;         // on the map: this camera sees them larger as it comes nearer
                else if (pointsGrow && dotHalf > 0f) half = dotHalf;
                else if (c.orthographic) half = 0.5f * drawnPx * 2f * c.orthographicSize / Mathf.Max(1, c.pixelHeight) / unit;
                else
                {
                    eye = transform.InverseTransformPoint(c.transform.position) - turnShift;
                    perUnit = 0.5f * drawnPx * 2f * Mathf.Tan(0.5f * c.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, c.pixelHeight);
                    half = perUnit * Vector3.Distance(c.transform.position, transform.position) / unit;
                }
            }
            bool same = c == facing && (right - drawnRight).sqrMagnitude < 1e-10f && (up - drawnUp).sqrMagnitude < 1e-10f &&
                        Mathf.Approximately(half, facingHalf) && (perUnit <= 0f || (eye - facingEye).sqrMagnitude < 1e-8f);
            if (same) return;
            facing = c;
            facingHalf = half;
            facingEye = eye;
            drawnRight = right;
            drawnUp = up;
            cloud.Draw(cur, Rot(), right, up, half, MainColours(), MainScale(), eye, perUnit);      // as the viewer's own view: hidden inside, no plane on...
            DrawSides(Rot(), right, up, half, eye, perUnit);
            if (refCloud.Root != null) DrawReference(Rot(), right, up, half, eye, perUnit);
            if (liveCloud.Root != null && liveItems.Count <= liveBuilt) DrawLive(Rot(), right, up, half, eye, perUnit);     // built by the tick, not while a camera draws
        }

        float Scale()
        {
            float h = guiSeen && screenH > 0f ? screenH : 900f;
            return uiScale > 0f ? uiScale : Mathf.Clamp(h / 950f, 1f, 3f);
        }
    }
}
