using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// The viewer: add it to an empty GameObject (GameObject > Picmap Viewer) and press Play.
    /// This file holds the data and the logic; PicmapViewer.Gui.cs draws the interface.
    /// </summary>
    public partial class PicmapViewer : MonoBehaviour
    {
        [Tooltip("Folder (or web address) holding index.json. Empty: StreamingAssets/Picmap.")]
        public string dataRoot = "";
        [Tooltip("Interface scale. 0: chosen from the screen height.")]
        public float uiScale = 0f;
        public Color background = new Color(0.035f, 0.04f, 0.06f);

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
        PicIndex index;
        PicIndexEntry opening;
        PicDataset ds;
        string status = "", error = "";
        readonly Dictionary<string, Vector3[]> maps = new Dictionary<string, Vector3[]>();
        readonly Dictionary<string, float[]> honesty = new Dictionary<string, float[]>();
        int[][] cat;
        float[][] num;
        int[] label;
        float[] pcs;
        int[] nn;
        Texture2D[] atlasTex;
        Color32[][] atlasPix;            // the pictures as loaded, before any contrast change
        Vector3 gain = Vector3.one, gainShown = Vector3.one;

        // -- what is shown ------------------------------------------------------
        Camera cam;
        readonly PicmapCloud cloud = new PicmapCloud();
        Vector3[] cur, from, to;
        float anim = 1f;
        string mapName = "";
        bool livePca;
        readonly int[] pcAxis = { 0, 1, -1 };
        float yaw, pitch, zoom = 1.25f, rotateSpeed = 14f, pointPx = 5f, morph;
        Vector2 pan;
        bool autoRotate, pictures, names = true, dirty = true, explore, playMorph;
        string morphTarget = "";
        Rect view = new Rect(0, 0, 100, 100);

        // -- colour -------------------------------------------------------------
        const int ByLabel = -1, ByHonesty = -2;
        int colorBy = ByLabel;
        bool[] hidden = new bool[0];
        int[] counts = new int[0];
        Color32[] color;
        float[] scale;

        // -- selection, contours ------------------------------------------------
        bool[] sel;
        readonly List<int> selList = new List<int>();
        int focus = -1, tool, selMode;
        readonly List<Vector2> lasso = new List<Vector2>();
        Vector2[] lastOutline;
        readonly List<SavedContour> contours = new List<SavedContour>();
        Texture2D meanTex;
        readonly List<Action> deferred = new List<Action>();

        // -----------------------------------------------------------------------
        void Start()
        {
            GameObject c = new GameObject("PicmapCamera");
            c.transform.SetParent(transform, false);
            cam = c.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = background;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 200f;
            cam.depth = 100;
            string root = string.IsNullOrEmpty(dataRoot) ? Application.streamingAssetsPath + "/Picmap" : dataRoot;
            src = new PicmapSource(root);
            status = "reading " + root;
            StartCoroutine(src.Json<PicIndex>("index.json", i => { index = i; status = ""; },
                e => { error = "No data found. Put a picmap data folder in Assets/StreamingAssets/Picmap (" + e + ")"; status = ""; }));
        }

        void OnDestroy()
        {
            cloud.Clear();
        }

        // -- opening a dataset ----------------------------------------------------
        IEnumerator Open(PicIndexEntry entry)
        {
            opening = entry;
            ds = null;
            error = "";
            status = "opening " + entry.name;
            cloud.Clear();
            maps.Clear();
            honesty.Clear();
            contours.Clear();
            cur = null;
            explore = false;
            PicDataset d = null;
            string fail = null;
            yield return src.Json<PicDataset>(entry.folder + "/dataset.json", v => d = v, e => fail = e);
            if (d == null) { error = fail; status = ""; yield break; }
            int n = d.n;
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
            if (d.atlases != null && d.atlases.Length > 0)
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
            if (d.k_neighbors > 0) yield return src.Bytes(entry.folder + "/neighbors.bytes", b => nn = PicmapSource.Ints(b), e => fail = e);
            Vector3[] first = null;
            yield return LoadMap(entry.folder, d, d.default_map, v => first = v, e => fail = e);
            if (first == null) { error = fail; status = ""; yield break; }
            if (opening != entry) yield break;                    // another dataset was asked for meanwhile
            ds = d;
            label = PicmapSource.LoadLabels(ds);
            sel = new bool[n];
            selList.Clear();
            focus = -1;
            color = new Color32[n];
            scale = new float[n];
            cur = (Vector3[])first.Clone();
            from = (Vector3[])first.Clone();
            to = first;
            anim = 1f;
            mapName = ds.default_map;
            livePca = false;
            morph = 0f;
            morphTarget = "";
            gain = Vector3.one;
            gainShown = Vector3.one;
            cloud.Build(transform, n, atlasTex != null ? ds.atlases : null, atlasTex);
            pictures = false;
            yaw = 0f; pitch = 0f; pan = Vector2.zero; zoom = 1.25f;
            autoRotate = MapOf(mapName).dims == 3;
            colorBy = ByLabel;
            for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == ds.default_color) colorBy = f;
            SetColorBy(colorBy);
            status = fail != null ? "some files are missing: " + fail : "";
            if (ds.mode == "outreach")
                foreach (PicMap m in ds.maps) if (m.method == "umap" && morphTarget == "") morphTarget = m.name;
        }

        IEnumerator LoadMap(string folder, PicDataset d, string name, Action<Vector3[]> ok, Action<string> err)
        {
            Vector3[] hit;
            if (maps.TryGetValue(name, out hit)) { ok(hit); yield break; }
            PicMap m = null;
            foreach (PicMap c in d.maps) if (c.name == name) m = c;
            if (m == null) { err("no map called " + name); yield break; }
            Vector3[] p = null;
            yield return src.Bytes(folder + "/" + m.file, b => p = PicmapSource.Points(b), err);
            if (p == null) yield break;
            maps[name] = p;
            ok(p);
        }

        PicMap MapOf(string name)
        {
            foreach (PicMap m in ds.maps) if (m.name == name) return m;
            return ds.maps[0];
        }

        bool Flat()
        {
            if (ds == null) return true;
            if (ds.mode == "outreach" && explore) return morph > 0.999f;
            if (livePca) return pcAxis[2] < 0;
            return MapOf(mapName).dims == 2;
        }

        // -- changing the map -------------------------------------------------------
        void ShowMap(string name)
        {
            StartCoroutine(ShowMapRoutine(name));
        }

        IEnumerator ShowMapRoutine(string name)
        {
            Vector3[] p = null;
            yield return LoadMap(ds.folder, ds, name, v => p = v, e => error = e);
            if (p == null) yield break;
            mapName = name;
            livePca = false;
            Glide(p);
            if (colorBy == ByHonesty) SetColorBy(ByHonesty);
        }

        void Glide(Vector3[] target)
        {
            from = (Vector3[])cur.Clone();
            to = target;
            anim = 0f;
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
            StartCoroutine(LoadMap(ds.folder, ds, name, v => { morphTarget = name; dirty = true; }, e => error = e));
        }

        // -- colour ---------------------------------------------------------------------
        public static Color32 Palette(int i)
        {
            Color c = Color.HSVToRGB((i * 0.61803398875f + 0.03f) % 1f, i % 3 == 1 ? 0.55f : 0.78f, i % 2 == 0 ? 1f : 0.86f);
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
                    StartCoroutine(src.Bytes(ds.folder + "/" + m.file.Replace(".bytes", ".quality.bytes"),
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
            for (int i = 0; i < n; i++)
            {
                Color32 c = grey;
                bool hide = false;
                if (codes != null)
                {
                    int k = codes[i] >= 0 && codes[i] < names.Length ? codes[i] : names.Length;
                    counts[k]++;
                    hide = hidden[k];
                    if (k < names.Length) c = Palette(k);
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
            dirty = true;
        }

        // -- selection ---------------------------------------------------------------------
        void Rebuild()
        {
            selList.Clear();
            for (int i = 0; i < sel.Length; i++) if (sel[i]) selList.Add(i);
            if (meanTex != null) { Destroy(meanTex); meanTex = null; }
            Recolor();
        }

        /// <summary>mode 0: these become the selection; 1: added to it; 2: taken out of it.</summary>
        void Select(List<int> items, int mode)
        {
            if (mode == 0) for (int i = 0; i < sel.Length; i++) sel[i] = false;
            foreach (int i in items) sel[i] = mode != 2;
            Rebuild();
        }

        void ClearSelection()
        {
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
        Quaternion Rot()
        {
            return Quaternion.Euler(pitch, yaw, 0f);
        }

        Vector2 ToGui(Vector3 rotated)
        {
            float w = zoom * view.width / Mathf.Max(view.height, 1f);
            return new Vector2(view.x + ((rotated.x - pan.x) / w * 0.5f + 0.5f) * view.width,
                               view.y + (0.5f - (rotated.y - pan.y) / zoom * 0.5f) * view.height);
        }

        Vector2 ToMap(Vector2 gui)
        {
            float w = zoom * view.width / Mathf.Max(view.height, 1f);
            return new Vector2(((gui.x - view.x) / view.width - 0.5f) * 2f * w + pan.x,
                               (0.5f - (gui.y - view.y) / view.height) * 2f * zoom + pan.y);
        }

        int Pick(Vector2 gui, float within)
        {
            Quaternion r = Rot();
            int best = -1;
            float d2 = within * within;
            for (int i = 0; i < cur.Length; i++)
            {
                if (scale[i] <= 0f) continue;
                float d = (ToGui(r * cur[i]) - gui).sqrMagnitude;
                if (d < d2) { d2 = d; best = i; }
            }
            return best;
        }

        static bool Inside(List<Vector2> poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y) &&
                    p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x) inside = !inside;
            return inside;
        }

        void LassoDone()
        {
            if (lasso.Count < 3) return;
            Quaternion r = Rot();
            List<int> items = new List<int>();
            for (int i = 0; i < cur.Length; i++)
                if (scale[i] > 0f && Inside(lasso, ToGui(r * cur[i]))) items.Add(i);
            Select(items, selMode);
            lastOutline = null;
            if (Flat())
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
            c.name = "contour " + (contours.Count + 1);
            c.map = livePca ? "pca " + (pcAxis[0] + 1) + "-" + (pcAxis[1] + 1) : mapName;
            c.items = selList.ToArray();
            int m = outline != null ? outline.Length : 0;
            c.x = new float[m];
            c.y = new float[m];
            for (int i = 0; i < m; i++) { c.x[i] = outline[i].x; c.y[i] = outline[i].y; }
            contours.Add(c);
            status = c.name + ": " + c.items.Length + " items" + (m == 0 ? " (no outline: not a flat map)" : "");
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
            meanTex.filterMode = FilterMode.Point;
            meanTex.SetPixels32(px);
            meanTex.Apply();
        }

        /// <summary>Contrast per colour channel: each channel of every picture multiplied by its gain.
        /// Done on the pixels themselves, so it shows on the map and in the item views alike.</summary>
        void ApplyGains()
        {
            if (atlasTex == null || ds.glyph) return;
            byte[] r = new byte[256], g = new byte[256], b = new byte[256];
            for (int v = 0; v < 256; v++)
            {
                r[v] = (byte)Mathf.Min(255f, v * gain.x);
                g[v] = (byte)Mathf.Min(255f, v * gain.y);
                b[v] = (byte)Mathf.Min(255f, v * gain.z);
            }
            for (int k = 0; k < atlasTex.Length; k++)
            {
                if (atlasPix[k] == null)
                {
                    try { atlasPix[k] = atlasTex[k].GetPixels32(0); }
                    catch (Exception e) { error = "these pictures cannot be re-coloured: " + e.Message; return; }
                }
                Color32[] src2 = atlasPix[k];
                Color32[] px = new Color32[src2.Length];
                for (int i = 0; i < px.Length; i++) px[i] = new Color32(r[src2[i].r], g[src2[i].g], b[src2[i].b], src2[i].a);
                atlasTex[k].SetPixels32(px);
                atlasTex[k].Apply(true);
            }
            gainShown = gain;
        }

        // -- every frame ----------------------------------------------------------------------------
        void Update()
        {
            if (deferred.Count > 0)
            {
                Action[] run = deferred.ToArray();
                deferred.Clear();
                foreach (Action a in run) a();
            }
            if (ds == null || cur == null) return;
            bool outreach = ds.mode == "outreach" && explore;
            if (outreach)
            {
                if (playMorph) { morph = Mathf.PingPong(Time.time * 0.12f, 1.2f) - 0.1f; }
                Vector3[] a, b;
                if (maps.TryGetValue("shape", out a) && maps.TryGetValue(morphTarget, out b))
                {
                    float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(morph));
                    for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(a[i], b[i], t);
                    dirty = true;
                }
            }
            else if (anim < 1f)
            {
                anim = Mathf.Min(1f, anim + Time.deltaTime / 0.9f);
                float t = Mathf.SmoothStep(0f, 1f, anim);
                for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(from[i], to[i], t);
                dirty = true;
            }
            float flat = outreach ? Mathf.Clamp01(morph) : (Flat() ? 1f : 0f);
            if (flat >= 1f)
            {
                // a flat map faces the viewer: turn back to the front
                if (Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)) > 0.05f || Mathf.Abs(pitch) > 0.05f)
                {
                    yaw = Mathf.LerpAngle(yaw, 0f, Time.deltaTime * 4f);
                    pitch = Mathf.Lerp(pitch, 0f, Time.deltaTime * 4f);
                    dirty = true;
                }
            }
            else if (autoRotate)
            {
                yaw += rotateSpeed * (1f - flat) * Time.deltaTime;
                dirty = true;
            }
            cam.backgroundColor = background;
            cam.orthographicSize = zoom;
            cam.transform.position = new Vector3(pan.x, pan.y, -50f);
            float sw = Screen.width, sh = Screen.height, s = Scale();
            cam.rect = new Rect(view.x * s / sw, 1f - (view.y + view.height) * s / sh, view.width * s / sw, view.height * s / sh);
            if (dirty)
            {
                float px = pictures ? Mathf.Max(pointPx * 3f, 10f) : pointPx;
                cloud.Pictures(pictures);
                cloud.Draw(cur, Rot(), 0.5f * px * 2f * zoom / Mathf.Max(view.height, 1f), color, scale);
                dirty = false;
            }
        }

        float Scale()
        {
            return uiScale > 0f ? uiScale : Mathf.Clamp(Screen.height / 950f, 1f, 3f);
        }
    }
}
