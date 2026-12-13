using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Another collection drawn under the one open, in the same map frame (dataset.json: "reference": its folder),
    /// e.g. a labelled catalogue under new detections: its items as faint dots, coloured like the map when they
    /// share what colours it, else by their own label. They are only shown, not picked or selected.
    /// </summary>
    public partial class PicmapViewer
    {
        [Tooltip("Draw the collection the dataset names as its reference under it, as faint dots.")]
        public bool showReference = true;

        readonly PicmapCloud refCloud = new PicmapCloud();
        [NonSerialized] PicDataset refDs;
        [NonSerialized] int[][] refCat;
        [NonSerialized] float[][] refNum;
        [NonSerialized] int refFocus = -1;                 // the reference item held by a click (-1: none)
        readonly Dictionary<int, Texture2D> refAtlas = new Dictionary<int, Texture2D>();
        readonly HashSet<int> refAtlasAsked = new HashSet<int>();

        /// <summary>The reference item held by a click on the map (-1: none).</summary>
        public int ReferenceHeld { get { return refDs != null ? refFocus : -1; } }
        [NonSerialized] Vector3[] refPos;
        [NonSerialized] string refMapAsked = "", refMapShown = "";
        [NonSerialized] Color32[] refColour;
        [NonSerialized] float[] refScale;
        [NonSerialized] int refColouredFor = int.MinValue;
        [NonSerialized] bool refLoading;

        /// <summary>The catalogue in a word ("Gravity Spy"): the dataset's reference_title, else the reference's own name.</summary>
        public string ReferenceTitle { get { return ds != null && !string.IsNullOrEmpty(ds.reference_title) ? ds.reference_title : refDs != null ? refDs.name : ""; } }

        /// <summary>The reference collection's name, when one is drawn (else "").</summary>
        public string ReferenceName { get { return refDs != null ? refDs.name : ""; } }
        /// <summary>How many of its items are on the map shown (0 when it has no map of that name).</summary>
        public int ReferenceShown { get { return refPos != null && refMapShown == mapName ? refPos.Length : 0; } }

        IEnumerator OpenReference(PicDataset d)
        {
            if (string.IsNullOrEmpty(d.reference)) yield break;
            PicDataset r = null;
            string fail = null;
            yield return src.Json<PicDataset>(d.reference + "/dataset.json", v => r = v, e => fail = e);
            if (r == null) { status = "the reference " + d.reference + " is missing: " + fail; yield break; }
            int[][] c = new int[r.fields.Length][];
            float[][] nums = new float[r.fields.Length][];
            for (int f = 0; f < r.fields.Length; f++)
            {
                int k = f;
                bool isCat = r.fields[k].type == "category";
                yield return src.Bytes(r.folder + "/" + r.fields[k].file, b => { if (isCat) c[k] = PicmapSource.Ints(b); else nums[k] = PicmapSource.Floats(b); }, e => { });
            }
            if (ds != d) yield break;                            // another dataset was opened meanwhile
            refDs = r;
            refCat = c;
            refNum = nums;
            refFocus = -1;
            refColouredFor = int.MinValue;
            dirty = true;
        }

        // the reference's positions on the map shown, asked for once per map
        void FollowReferenceMap()
        {
            if (refDs == null || refLoading || refMapAsked == mapName) return;
            refMapAsked = mapName;
            bool has = false;
            foreach (PicMap m in refDs.maps) if (m.name == mapName) has = true;
            if (!has) { refPos = null; refMapShown = ""; dirty = true; return; }
            refLoading = true;
            string name = mapName;
            PicMap map = Array.Find(refDs.maps, m => m.name == name);
            Run(ReferenceMapRoutine(map, name));
        }

        IEnumerator ReferenceMapRoutine(PicMap map, string name)
        {
            Vector3[] p = null;
            yield return src.Bytes(refDs.folder + "/" + map.file, b => p = PicmapSource.Points(b), e => { });
            refLoading = false;
            if (refDs == null || p == null || p.Length != refDs.n) yield break;
            refPos = p;
            refMapShown = name;
            if (refColour == null || refColour.Length != p.Length)
            {
                refCloud.Build(DrawRoot, p.Length, null, null);
                refColour = new Color32[p.Length];
                refScale = new float[p.Length];
            }
            refColouredFor = int.MinValue;
            dirty = true;
        }

        // the reference's field coloured like the map: the one of the same name as what colours the map, else its label
        void ColourReference()
        {
            int key = colorBy * 7919 + (hidden != null ? hidden.Length : 0) + refFocus * 104729;
            if (key == refColouredFor) return;
            refColouredFor = key;
            PicField by = colorBy >= 0 && colorBy < ds.fields.Length ? ds.fields[colorBy] : null;
            int rf = -1;
            if (by != null && by.type == "category")
            {
                for (int f = 0; f < refDs.fields.Length; f++) if (refDs.fields[f].name == by.name && refCat[f] != null) rf = f;
                if (rf < 0) for (int f = 0; f < refDs.fields.Length; f++) if (refDs.fields[f].label > 0 && refCat[f] != null) rf = f;
            }
            Color32 grey = new Color32(110, 115, 125, 255);
            string[] mine = by != null && by.type == "category" ? by.categories : null;
            int[] toMine = null;
            if (rf >= 0 && refDs.fields[rf].categories != null && mine != null)
            {
                toMine = new int[refDs.fields[rf].categories.Length];
                for (int c = 0; c < toMine.Length; c++) toMine[c] = Array.IndexOf(mine, refDs.fields[rf].categories[c]);
            }
            for (int i = 0; i < refColour.Length; i++)
            {
                int c = rf >= 0 && i < refCat[rf].Length ? refCat[rf][i] : -1;
                int m = toMine != null && c >= 0 && c < toMine.Length ? toMine[c] : -1;
                bool hide = m >= 0 && hidden != null && m < hidden.Length && hidden[m];
                refColour[i] = m >= 0 ? ClassColour(m) : grey;
                refScale[i] = hide ? 0f : 0.7f;
            }
            // the one held stands out
            if (refFocus >= 0 && refFocus < refColour.Length) { refColour[refFocus] = new Color32(255, 255, 255, 255); refScale[refFocus] = 3.2f; }
        }

        void DrawReference(Quaternion rot, Vector3 right, Vector3 up, float half, Vector3 eye, float perUnit)
        {
            bool on = showReference && refDs != null && refPos != null && refMapShown == mapName && refCloud.Root != null && !PlanesLinked;
            if (refCloud.Root != null) refCloud.Root.gameObject.SetActive(on);
            if (!on) return;
            ColourReference();
            refCloud.Style(false, false);
            refCloud.Opacity = (refFocus >= 0 ? 0.6f : 0.35f) * opacity;
            refCloud.Draw(refPos, rot, right, up, half, refColour, refScale, eye, perUnit);
        }

        void ForgetReference()
        {
            refCloud.Clear();
            foreach (Texture2D t in refAtlas.Values) PicmapCloud.Kill(t);
            refAtlas.Clear();
            refAtlasAsked.Clear();
            refNum = null;
            refFocus = -1;
            refDs = null;
            refCat = null;
            refPos = null;
            refColour = null;
            refScale = null;
            refMapAsked = refMapShown = "";
            refLoading = false;
        }

        /// <summary>The reference item nearest the ray, with how far off it (squared, in the world) and where;
        /// -1 when the reference is not on the map shown.</summary>
        int PickReference(Ray ray, Matrix4x4 m, out float off, out Vector3 at)
        {
            off = float.MaxValue; at = Vector3.zero;
            if (!showReference || refDs == null || refPos == null || refMapShown != mapName || refScale == null || PlanesLinked) return -1;
            int best = -1;
            for (int i = 0; i < refPos.Length; i++)
            {
                if (refScale[i] <= 0f) continue;
                Vector3 w = m.MultiplyPoint3x4(refPos[i]);
                Vector3 v = w - ray.origin;
                float along = Vector3.Dot(v, ray.direction);
                if (along <= 0f) continue;
                float d = v.sqrMagnitude - along * along;
                if (d < off) { off = d; best = i; at = w; }
            }
            return best;
        }

        void HoldReference(int i)
        {
            refFocus = i;
            if (i >= 0) { focus = -1; LiveHeld = null; }
            refColouredFor = int.MinValue;
            Recolor();
            dirty = true;
            if (Changed != null) Changed();
        }

        string RefValue(int f, int i)
        {
            PicField field = refDs.fields[f];
            if (field.type == "category")
            {
                int c = refCat[f] != null && i < refCat[f].Length ? refCat[f][i] : -1;
                return field.categories != null && c >= 0 && c < field.categories.Length ? field.categories[c] : "";
            }
            if (refNum == null || refNum[f] == null || i >= refNum[f].Length || float.IsNaN(refNum[f][i])) return "";
            return refNum[f][i].ToString("G6", System.Globalization.CultureInfo.InvariantCulture);
        }

        // what the reference item is called: its label field's value
        string RefLabel(int i, out string from)
        {
            from = refDs.name ?? "";
            for (int f = 0; f < refDs.fields.Length; f++)
                if (refDs.fields[f].label > 0 && refDs.fields[f].type == "category") { string v = RefValue(f, i); if (v.Length > 0) return v; }
            return "item " + i;
        }

        // the reference item's tile, its atlas fetched the first time one of its items is held
        bool RefTile(int i, out Texture2D tex, out Rect uv)
        {
            tex = null; uv = new Rect();
            if (refDs.atlases == null) return false;
            for (int k = 0; k < refDs.atlases.Length; k++)
            {
                PicAtlas a = refDs.atlases[k];
                if (i < a.first || i >= a.first + a.count) continue;
                if (refAtlas.TryGetValue(k, out tex) && tex != null) { uv = PicmapCloud.TileUV(a, tex, i - a.first); return true; }
                if (refAtlasAsked.Add(k))
                {
                    int kk = k;
                    Run(src.Picture(refDs.folder + "/" + a.file, t => { t.hideFlags = HideFlags.HideAndDontSave; refAtlas[kk] = t; if (Changed != null) Changed(); }, e => { }));
                }
                return false;
            }
            return false;
        }

        // the Item panel for a reference item: its picture (one view at a time when it is made of several), its values
        void ReferenceItem(int i)
        {
            float big = Mathf.Min(pw, itemMost);
            PicPictureLayout lay = refDs.picture_layout != null && refDs.picture_layout.Usable ? refDs.picture_layout : null;
            string span = "";
            if (lay != null) { if (layoutView < 0 || layoutView >= lay.views.Length) layoutView = Mathf.Min(2, lay.views.Length - 1); span = lay.views[layoutView].title ?? ""; }
            if (ItemSection("Picture", span))
            {
                const float Left = 46f, Under = 30f, Over = 16f;
                float side = big - Left, tall = Mathf.Round(side * 0.72f);
                Rect all = GUILayoutUtility.GetRect(big, tall + Under + Over, GUILayout.Width(big), GUILayout.Height(tall + Under + Over));
                Rect pic = new Rect(all.x + Left, all.y + Over, side, tall);
                bool has = RefTile(i, out Texture2D tex, out Rect uv);
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.DrawTexture(pic, dark);
                    if (has)
                    {
                        Rect part = uv;
                        if (lay != null)
                        {
                            int cols = lay.Columns, rows = lay.Rows, c = layoutView % cols, r = layoutView / cols;
                            part = new Rect(uv.x + c * uv.width / cols, uv.y + (rows - 1 - r) * uv.height / rows, uv.width / cols, uv.height / rows);
                        }
                        FilterMode was = tex.filterMode;
                        if (sharp) tex.filterMode = FilterMode.Point;
                        GUI.DrawTextureWithTexCoords(pic, tex, part);
                        tex.filterMode = was;
                    }
                    else GUI.Label(new Rect(pic.x + 4f, pic.y + 4f, pic.width - 8f, 16f), "loading...", note);
                }
                if (lay != null)
                {
                    PicAxis ax = lay.X(layoutView), ay = lay.Y(layoutView);
                    if (ax != null && ay != null) AxesAround(pic, ax, ax.lo, ax.hi, ay, ay.lo, ay.hi, true, true);
                    if (lay.views.Length > 1) { layoutFor = lay; try { LengthSlider(big, Left, side); } finally { layoutFor = null; } }
                }
            }
            List<int> rows2 = new List<int>();
            for (int f = 0; f < refDs.fields.Length; f++) if (!refDs.fields[f].detail && RefValue(f, i).Length > 0) rows2.Add(f);
            if (rows2.Count > 0 && ItemSection("Values", rows2.Count.ToString()))
            {
                float names = Mathf.Min(190f, pw * 0.45f);
                for (int r = 0; r < rows2.Count; r++) TableRow(r, refDs.fields[rows2[r]].Shown, RefValue(rows2[r], i), refDs.fields[rows2[r]].about, names, false);
            }
        }

        /// <summary>A press at `at` (0..1 across and up) on a picture of the map `width` x `height` pixels drawn by
        /// the viewer's camera, whole (a Map panel): the item under it is held - of the map first, else of the
        /// reference collection - and a press on nothing lets go. True when an item was held.</summary>
        public bool PressOnPicture(Vector2 at, float width, float height)
        {
            if (cam == null || ds == null || cur == null || width < 1f || height < 1f) return false;
            Rect was = cam.rect;
            RenderTexture target = cam.targetTexture;
            cam.rect = new Rect(0f, 0f, 1f, 1f);
            cam.targetTexture = null;
            cam.aspect = width / height;
            Matrix4x4 m = Matrix4x4.Translate(transform.position + turnShift) * Matrix4x4.Rotate(Rot());      // as the viewer's camera sees the map
            Vector2 press = new Vector2(at.x * width, at.y * height);
            const float Within = 12f;
            int best = -1, bestRef = -1;
            float bestD = Within * Within, bestRefD = Within * Within;
            float[] shown = MainScale();
            for (int i = 0; i < cur.Length; i++)
            {
                if (shown[i] <= 0f) continue;
                Vector3 v = cam.WorldToViewportPoint(m.MultiplyPoint3x4(cur[i]));
                if (v.z <= 0f) continue;
                float d = (new Vector2(v.x * width, v.y * height) - press).sqrMagnitude;
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0 && showReference && refDs != null && refPos != null && refMapShown == mapName && refScale != null)
                for (int i = 0; i < refPos.Length; i++)
                {
                    if (refScale[i] <= 0f) continue;
                    Vector3 v = cam.WorldToViewportPoint(m.MultiplyPoint3x4(refPos[i]));
                    if (v.z <= 0f) continue;
                    float d = (new Vector2(v.x * width, v.y * height) - press).sqrMagnitude;
                    if (d < bestRefD) { bestRefD = d; bestRef = i; }
                }
            cam.targetTexture = target;
            cam.rect = was;
            cam.ResetAspect();
            if (best >= 0) { refFocus = -1; refColouredFor = int.MinValue; HoldItem(best); return true; }
            if (bestRef >= 0) { HoldReference(bestRef); return true; }
            focus = -1;
            HoldReference(-1);
            return false;
        }

        [NonSerialized] PicPictureLayout layoutFor;        // the layout the lengths' slider is for, when not the dataset's own
    }
}
