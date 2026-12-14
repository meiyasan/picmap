using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Items added while the viewer runs - a live source's detections, say - on top of the dataset's own.
    /// The dataset and its fitted maps are left as they are: an added item is placed by whoever sends it, in the
    /// frame of one of the dataset's maps, and shows when that map is shown. It is coloured like the others,
    /// filtered like them and counted in the legend with them; a new one stands out and fades into an ordinary
    /// point, so the map is seen filling up.
    /// </summary>
    public partial class PicmapViewer
    {
        /// <summary>One item added while running.</summary>
        public class LiveItem
        {
            public string id;
            public string map;                    // the dataset map whose frame `at` is in
            public Vector3 at;
            public readonly Dictionary<string, string> classes = new Dictionary<string, string>();    // category values, by field name
            public readonly Dictionary<string, float> numbers = new Dictionary<string, float>();      // number values, by field name
            public bool novel;                    // stays marked, however old
            public int[] near;                    // the dataset's items most like it (by number): its place on any other map
            public string[] nearIds;              // the same by id, as the source sent them: numbered once the dataset is open
            public string nearIn;                 // the dataset `near` was numbered in
            public float[] pcs;                   // its own principal components, in the dataset's basis: its exact place on a PCA map
            public float born;
        }

        [Tooltip("Seconds an item added while running stands out before it looks like the others.")]
        public float liveFade = 4f;

        readonly List<LiveItem> liveItems = new List<LiveItem>();
        readonly Dictionary<string, int> liveIndex = new Dictionary<string, int>();
        readonly PicmapCloud liveCloud = new PicmapCloud();
        Vector3[] livePos = new Vector3[0];
        Color32[] liveColour = new Color32[0];
        float[] liveScale = new float[0];
        bool[] liveKept = new bool[0];
        int liveBuilt;

        /// <summary>The items added while running, oldest first.</summary>
        public IReadOnlyList<LiveItem> Live { get { return liveItems; } }

        /// <summary>How many items added while running pass the filters.</summary>
        public int LiveKeptCount { get; private set; }

        /// <summary>Adds an item (or moves one of the same id): its place in the frame of the dataset's map `map`, its
        /// values by field name (a class's name for a category, a number for a number). Returns it, to add more values.</summary>
        public LiveItem AddLive(string id, string map, Vector3 at, IDictionary<string, string> classes = null,
                                IDictionary<string, float> numbers = null, bool novel = false)
        {
            LiveItem item;
            int k;
            if (id != null && liveIndex.TryGetValue(id, out k)) item = liveItems[k];
            else
            {
                item = new LiveItem { id = id, born = Time.realtimeSinceStartup };
                if (id != null) liveIndex[id] = liveItems.Count;
                liveItems.Add(item);
            }
            item.map = map;
            item.at = at;
            item.novel = novel;
            if (classes != null) foreach (KeyValuePair<string, string> p in classes) item.classes[p.Key] = p.Value;
            if (numbers != null) foreach (KeyValuePair<string, float> p in numbers) item.numbers[p.Key] = p.Value;
            LiveChanged();
            return item;
        }

        /// <summary>Whether an item was added under `id` (and not taken away since).</summary>
        public bool HasLive(string id) { return id != null && liveIndex.ContainsKey(id); }

        /// <summary>A new place for an item added earlier (the source's map was fitted again).</summary>
        public void MoveLive(string id, string map, Vector3 at)
        {
            int k;
            if (id == null || !liveIndex.TryGetValue(id, out k)) return;
            liveItems[k].map = map;
            liveItems[k].at = at;
            dirty = true;
        }

        /// <summary>An item added while running was clicked on a map (its id; null: let go).</summary>
        public static event Action<PicmapViewer, string> LivePicked;

        /// <summary>The item added while running that is held (by id): drawn large and white, framed. Null: none.</summary>
        public string LiveHeld { get; private set; }
        /// <summary>The circle round the held item left out (a screen showing a chosen part of the items, where the
        /// one held is only the newest, not what is looked at).</summary>
        [NonSerialized] public bool liveMarkerHidden;
        string liveHover;

        /// <summary>One item added while running held (null: none), as selected elsewhere; not told back.</summary>
        public void HoldLive(string id)
        {
            if (LiveHeld == id) return;
            LiveHeld = id;
            dirty = true;
            if (Changed != null) Changed();
        }

        // what a click on a map does with an item added while running: held, and whoever listens told
        void PickedLive(string id)
        {
            LiveHeld = id;
            if (id != null && focus >= 0) { focus = -1; Recolor(); }       // one thing held on the map at a time
            dirty = true;
            if (LivePicked != null) LivePicked(this, id);
            if (Changed != null) Changed();
        }

        /// <summary>The item added while running nearest the point `at` of a view, within `within` pixels, shown
        /// on this map and passing the filters; `place` gives where a point of the turned map is in that view.</summary>
        string PickLive(Func<Vector3, Vector2> place, Vector2 at, float within, out float d2)
        {
            d2 = within * within;
            string best = null;
            Quaternion r = Rot();
            for (int i = 0; i < liveItems.Count; i++)
            {
                LiveItem item = liveItems[i];
                if (!LiveOnMap(item) || (i < liveKept.Length && !liveKept[i])) continue;
                float d = (place(r * LiveAt(item)) - at).sqrMagnitude;
                if (d < d2) { d2 = d; best = item.id; }
            }
            return best;
        }

        // the item held framed, and a small tag on the one under the mouse (in the map's own views)
        void LiveOverlay(Func<Vector3, Vector2> place, Vector2 mouse, bool mouseOverMap)
        {
            if (liveItems.Count == 0) return;
            Quaternion r = Rot();
            int k;
            if (!liveMarkerHidden && LiveHeld != null && liveIndex.TryGetValue(LiveHeld, out k) && LiveOnMap(liveItems[k])) Marker(place(r * LiveAt(liveItems[k])));
            liveHover = mouseOverMap && hover < 0 ? PickLive(place, mouse, 9f, out float _) : null;
            if (liveHover == null || !liveIndex.TryGetValue(liveHover, out k)) return;
            LiveItem item = liveItems[k];
            string what = item.id;
            string by = colorBy >= 0 ? ds.fields[colorBy].name : null;
            if (by != null && item.classes.TryGetValue(by, out string c)) what += "   " + c.Replace('_', ' ');
            foreach (KeyValuePair<string, float> p in item.numbers) { what += "   " + p.Key + " " + p.Value.ToString("0.00"); break; }
            Vector2 size = tipTitle.CalcSize(new GUIContent(what));
            Rect bg = new Rect(mouse.x + 14f, mouse.y + 12f, size.x + 12f, 20f);
            GUI.color = new Color(0f, 0f, 0f, 0.8f);
            GUI.DrawTexture(bg, white);
            GUI.color = Color.white;
            GUI.Label(new Rect(bg.x + 6f, bg.y + 1f, size.x + 4f, 18f), what, tipTitle);
            HandCursor(mouse);
        }

        /// <summary>True when the item added under `id` passes the filters (or is not known).</summary>
        public bool LivePasses(string id)
        {
            int k;
            if (id == null || !liveIndex.TryGetValue(id, out k)) return true;
            return k >= liveKept.Length || liveKept[k];
        }

        /// <summary>One item added while running taken away (it is out of the time kept).</summary>
        public void RemoveLive(string id)
        {
            int k;
            if (id == null || !liveIndex.TryGetValue(id, out k)) return;
            liveItems.RemoveAt(k);
            liveIndex.Clear();
            for (int i = 0; i < liveItems.Count; i++) if (liveItems[i].id != null) liveIndex[liveItems[i].id] = i;
            LiveChanged();
        }

        /// <summary>Every item added while running taken away.</summary>
        public void ClearLive()
        {
            liveItems.Clear();
            liveIndex.Clear();
            LiveChanged();
        }

        /// <summary>The values or the filters changed: the legend counts again.</summary>
        // the legend's counts are made again once per frame, not once per item: a burst of items (hundreds read back
        // on connecting) would recount the whole dataset each time
        bool liveRecount;

        void LiveChanged()
        {
            liveRecount = true;
            dirty = true;
            if (Changed != null) Changed();
        }

        void RecountLive()
        {
            if (!liveRecount) return;
            liveRecount = false;
            if (ds != null && cur != null) Recolor();
        }

        // which added items pass the filters, and the legend's counts with them (called by Recolor)
        void CountLive(string[] names)
        {
            int n = liveItems.Count;
            if (liveKept.Length < n) liveKept = new bool[Mathf.NextPowerOfTwo(n)];
            int passing = 0;
            string by = colorBy >= 0 && ds.fields[colorBy].type == "category" ? ds.fields[colorBy].name : null;
            for (int i = 0; i < n; i++)
            {
                liveKept[i] = LivePasses(liveItems[i]);
                if (!liveKept[i]) continue;
                passing++;
                string c;
                if (by != null && liveItems[i].classes.TryGetValue(by, out c))
                {
                    int k = Array.IndexOf(names, c);
                    counts[k >= 0 ? k : names.Length]++;
                }
            }
            LiveKeptCount = passing;
        }

        /// <summary>Whoever adds items while running may keep some off the map by their id (a detector left out,
        /// say); false: not shown. Call <see cref="RefilterLive"/> when its answer changes.</summary>
        public Predicate<string> liveItemShown;

        /// <summary>The items added while running sorted again through the filters and <see cref="liveItemShown"/>.</summary>
        public void RefilterLive()
        {
            liveRecount = true;
            dirty = true;
            if (Changed != null) Changed();
        }

        /// <summary>Whoever adds items while running may give each a colour of its own, in place of the colouring
        /// field's (null: that one), for what the dataset has no field for (whether each landed among glitches of
        /// its own class, say). Asked for every item at every redraw: a lookup, nothing more. A new item still fades
        /// into it, a class hidden in the legend still hides it, the item held or under the mouse is still white; a
        /// novel item is not tinted while it has a colour of its own. Call <see cref="RedrawLive"/> when it is set
        /// or its answers change.</summary>
        public Func<LiveItem, Color32?> liveTint;

        /// <summary>The items added while running drawn again (their colours changed: see <see cref="liveTint"/>).</summary>
        public void RedrawLive()
        {
            dirty = true;
            if (Changed != null) Changed();
        }

        // the dataset's filters, on an added item's values: a number missing fails, a class missing passes
        /// <summary>A field whose filter the items added while running are not held to: whoever gives
        /// <see cref="liveItemShown"/> decides for them (their names for a class may not be the dataset's).</summary>
        public string liveFilterExempt;

        bool LivePasses(LiveItem item)
        {
            if (liveItemShown != null && item.id != null && !liveItemShown(item.id)) return false;
            foreach (PicFilter f in filters)
            {
                int k = f != null ? FieldIndex(f.field) : -1;
                if (k < 0) continue;
                if (liveFilterExempt != null && f.field == liveFilterExempt) continue;       // (liveItemShown says it for them)
                if (ds.fields[k].type == "number")
                {
                    float v;
                    if (!item.numbers.TryGetValue(f.field, out v) || !(v >= f.min && v <= f.max)) return false;
                }
                else
                {
                    string c;
                    if (f.off != null && item.classes.TryGetValue(f.field, out c) && Array.IndexOf(f.off, c) >= 0) return false;
                }
            }
            return true;
        }

        // an item is shown on its own map, laid out alone (not on the walls of the RGB cube, not in a show)
        bool LiveOnMap(LiveItem item)
        {
            return (item.map == mapName || Near(item).Length > 0 || PcaAt(item, out _)) && !PlanesLinked && !Presenting && !NoPlaneOn;
        }

        /// <summary>The dataset's items most like an item added while running (their ids in ids.json): on a map other
        /// than the one it was placed on, it stands in the middle of them.</summary>
        public void LiveNear(string id, IList<string> itemIds)
        {
            if (id == null || itemIds == null || !liveIndex.TryGetValue(id, out int k)) return;
            LiveItem item = liveItems[k];
            item.nearIds = new string[itemIds.Count];
            itemIds.CopyTo(item.nearIds, 0);
            item.near = null;
            dirty = true;
        }

        // an item's neighbours numbered in the dataset open now: the ids come with the item, often before the dataset
        // is open (the detections read back when a source connects), so they are numbered when first asked for
        // once it is, and again in another dataset
        static readonly int[] NoneNear = new int[0];
        int[] Near(LiveItem item)
        {
            if (item.nearIds == null || item.nearIds.Length == 0 || ds == null) return item.near ?? NoneNear;
            if (item.near == null || item.nearIn != ds.folder)
            {
                var found = new List<int>(item.nearIds.Length);
                foreach (string each in item.nearIds) { int i = ItemIndex(each); if (i >= 0) found.Add(i); }
                item.near = found.ToArray();
                item.nearIn = ds.folder;
            }
            return item.near;
        }

        /// <summary>An item added while running given its own principal components (the dataset's basis, as pcs.bytes):
        /// on a PCA map it stands at them exactly, not at the middle of the items most like it.</summary>
        public void LivePcs(string id, float[] itemPcs)
        {
            if (id == null || itemPcs == null || !liveIndex.TryGetValue(id, out int k)) return;
            liveItems[k].pcs = itemPcs;
            dirty = true;
        }

        /// <summary>Whether the map shown is the dataset's principal components (a stored PCA map, or chosen axes).</summary>
        public bool ShowingPca { get { return livePca || (ds != null && MapOf(mapName).method == "pca" && MapOf(mapName).group != "planes"); } }

        /// <summary>For a PCA map shown: the components on its axes and the share of the variance they hold, as
        /// "components 1, 2, 3 · 24 % of the variance" (the rest of the variance is not seen on it); "" otherwise.</summary>
        public string PcaSummary
        {
            get
            {
                if (ds == null || !ShowingPca) return "";
                PicMap m = MapOf(mapName);
                int dims = livePca ? (pcAxis[2] >= 0 ? 3 : 2) : m.dims;
                float[] share = ds.pc_variance;
                if (!livePca && variances.TryGetValue(m.name, out float[] own)) share = own;
                var axes = new List<string>();
                float held = 0f;
                bool known = share != null;
                for (int a = 0; a < dims; a++)
                {
                    int k = livePca ? pcAxis[a] : a;
                    if (k < 0) continue;
                    axes.Add((k + 1).ToString());
                    if (share != null && k < share.Length) held += share[k]; else known = false;
                }
                return "components " + string.Join(", ", axes) + (known ? " · " + (100f * held).ToString("0") + " % of the variance" : "");
            }
        }

        // an item's place on a PCA map from its own components (false: it has none, or not that many)
        bool PcaAt(LiveItem item, out Vector3 at)
        {
            at = item.at;
            if (item.pcs == null || item.map == mapName || !ShowingPca) return false;
            int dims = livePca ? (pcAxis[2] >= 0 ? 3 : 2) : MapOf(mapName).dims;
            int a0 = livePca ? pcAxis[0] : 0, a1 = livePca ? pcAxis[1] : 1, a2 = livePca ? pcAxis[2] : (dims == 3 ? 2 : -1);
            if (Mathf.Max(a0, Mathf.Max(a1, a2)) >= item.pcs.Length) return false;
            at = new Vector3(item.pcs[a0], item.pcs[a1], a2 >= 0 ? item.pcs[a2] : 0f);
            return true;
        }

        // where an item added while running is on the map shown: its own place on the map it was placed on; on a PCA
        // map its own components when it has them; else the middle of the dataset's items most like it
        Vector3 LiveAt(LiveItem item)
        {
            if (PcaAt(item, out Vector3 exact)) return exact;
            int[] near = item.map == mapName || cur == null ? NoneNear : Near(item);
            if (near.Length == 0) return item.at;
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (int i in near) if (i >= 0 && i < cur.Length) { sum += cur[i]; n++; }
            return n > 0 ? sum / n : item.at;
        }

        /// <summary>The dataset's `k` items nearest an item added while running, on the map shown, nearest first, into
        /// `into` (cleared first). The map is taken where it is going - its places as its file or SetMapPositions gives
        /// them, not where its points stand in the middle of a glide - and the item placed on it as it is drawn there:
        /// its own place on the map it was placed on; on a PCA map its own components when it has them; else the
        /// middle of the dataset's items most like it. False when the item is not known, is not on the map shown, or
        /// the map's places are not read yet.</summary>
        /// <summary>The places <see cref="LiveNearest"/> finds an item's neighbours on: the map shown's, or on principal
        /// components on chosen axes (which have no stored map) the glide's own target. A new array whenever they change
        /// (another map, other axes), so that a reference kept says whether they did.</summary>
        public Vector3[] LivePlaces => livePca && to != null ? to : MapPositions(mapName);

        public bool LiveNearest(string id, int k, List<int> into)
        {
            into.Clear();
            if (ds == null || id == null || k <= 0 || !liveIndex.TryGetValue(id, out int at)) return false;
            LiveItem item = liveItems[at];
            if (!LiveOnMap(item)) return false;
            Vector3[] p = LivePlaces;
            if (p == null || p.Length != ds.n) return false;
            Vector3 where;
            if (PcaAt(item, out Vector3 exact)) where = exact;
            else if (item.map == mapName) where = item.at;
            else
            {
                Vector3 sum = Vector3.zero; int n = 0;
                foreach (int i in Near(item)) if (i >= 0 && i < p.Length) { sum += p[i]; n++; }
                if (n == 0) return false;
                where = sum / n;
            }
            Nearest(p, where, k, into);
            return into.Count > 0;
        }

        /// <summary>The `k` points of `positions` nearest `at`, nearest first, into `into` (cleared first; fewer when
        /// there are fewer points). Every point is looked at: a few tens of thousands take well under a millisecond.</summary>
        public static void Nearest(Vector3[] positions, Vector3 at, int k, List<int> into)
        {
            into.Clear();
            if (positions == null || k <= 0) return;
            int[] best = new int[k];
            float[] bestD = new float[k];
            for (int j = 0; j < k; j++) { best[j] = -1; bestD[j] = float.MaxValue; }
            for (int i = 0; i < positions.Length; i++)
            {
                float dx = positions[i].x - at.x, dy = positions[i].y - at.y, dz = positions[i].z - at.z;
                float d = dx * dx + dy * dy + dz * dz;
                if (!(d < bestD[k - 1])) continue;                 // (not among the k best; a point with no place neither)
                int j = k - 1;
                while (j > 0 && bestD[j - 1] > d) { bestD[j] = bestD[j - 1]; best[j] = best[j - 1]; j--; }
                bestD[j] = d; best[j] = i;
            }
            for (int j = 0; j < k; j++) if (best[j] >= 0) into.Add(best[j]);
        }

        [Tooltip("Seconds a ring bounces round an item just added, where it lands on the map (0: none).")]
        [Range(0f, 4f)] public float liveArrival = 1.6f;

        /// <summary>True while an item just added still has its ring: whoever shows the map draws it again each frame.</summary>
        public bool LiveArriving
        {
            get
            {
                if (liveArrival <= 0f) return false;
                float now = Time.realtimeSinceStartup;
                for (int i = liveItems.Count - 1; i >= 0; i--)
                {
                    if (now - liveItems[i].born >= liveArrival) break;      // oldest first: the rest are older still
                    if (LiveOnMap(liveItems[i])) return true;
                }
                return false;
            }
        }

        /// <summary>The rings of the items just added, drawn over the map: each lands where its item is, large at
        /// first, bouncing down to the point's size as a dropped ball settles, and fading as it does. `place`
        /// gives a point of the turned map its place in the drawing.</summary>
        public void ArrivalsInto(PicmapDraw d, Func<Vector3, Vector2> place, Rect area)
        {
            if (liveArrival <= 0f || liveItems.Count == 0 || ds == null) return;
            float now = Time.realtimeSinceStartup;
            Quaternion rot = Rot();
            bool any = false;
            for (int i = liveItems.Count - 1; i >= 0; i--)
            {
                LiveItem item = liveItems[i];
                float u = (now - item.born) / liveArrival;
                if (u >= 1f) break;
                if (u < 0f || !LiveOnMap(item)) continue;
                Vector2 at = place(rot * LiveAt(item));
                if (!area.Contains(at)) continue;
                if (!any) { d.BeginLines(area); any = true; }
                // a ball dropped: each bounce lower than the last
                float bounce = Mathf.Abs(Mathf.Cos(u * Mathf.PI * 3.5f)) * (1f - u) * (1f - u);
                float radius = 7f + 46f * bounce;
                Color c = item.novel ? new Color(1f, 0.55f, 0.4f) : Color.white;
                c.a = Mathf.Clamp01(1.4f * (1f - u));
                const int Sides = 28;
                Vector2 from = at - new Vector2(area.x, area.y) + new Vector2(radius, 0f);
                for (int k = 1; k <= Sides; k++)
                {
                    float a = k * 2f * Mathf.PI / Sides;
                    Vector2 to = at - new Vector2(area.x, area.y) + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                    d.Line(from.x, from.y, to.x, to.y, c);
                    from = to;
                }
            }
            if (any) d.EndLines();
        }

        /// <summary>True while a new item still stands out: the map is drawn again each frame till then.</summary>
        bool LiveFading()
        {
            float now = Time.realtimeSinceStartup;
            for (int i = liveItems.Count - 1; i >= 0; i--)
            {
                if (now - liveItems[i].born < liveFade) { if (LiveOnMap(liveItems[i])) return true; }
                else break;          // oldest first: the rest are older still
            }
            return false;
        }

        void DrawLive(Quaternion rot, Vector3 right, Vector3 up, float half, Vector3 eye, float perUnit)
        {
            int n = liveItems.Count;
            if (n == 0 && liveBuilt == 0) return;
            if (n > liveBuilt || liveCloud.Root == null)
            {
                liveBuilt = Mathf.Max(64, Mathf.NextPowerOfTwo(n));
                liveCloud.Build(DrawRoot, liveBuilt, null, null);
                livePos = new Vector3[liveBuilt];
                liveColour = new Color32[liveBuilt];
                liveScale = new float[liveBuilt];
            }
            if (liveKept.Length < n) CountLive(ColorNames());
            string[] names = ColorNames();
            PicField by = colorBy >= 0 ? ds.fields[colorBy] : null;
            float now = Time.realtimeSinceStartup;
            Color32 grey = new Color32(120, 125, 135, 255), white = new Color32(255, 255, 255, 255), novelTint = new Color32(255, 80, 200, 255);
            for (int i = 0; i < liveBuilt; i++)
            {
                if (i >= n) { liveScale[i] = 0f; continue; }
                LiveItem item = liveItems[i];
                livePos[i] = LiveAt(item);
                if (!liveKept[i] || !LiveOnMap(item)) { liveScale[i] = 0f; continue; }
                Color32 c = grey;
                bool hide = false;
                if (by != null && by.type == "category")
                {
                    string v;
                    int k = item.classes.TryGetValue(by.name, out v) ? Array.IndexOf(names, v) : -1;
                    if (k >= 0) { c = ClassColour(k); hide = k < hidden.Length && hidden[k]; }
                    else hide = names.Length < hidden.Length && hidden[names.Length];
                }
                else if (by != null && by.type == "number")
                {
                    float v;
                    if (item.numbers.TryGetValue(by.name, out v))
                    {
                        bool log = by.log && by.min > 0f;
                        float lo = log ? Mathf.Log(by.min) : by.min, hi = log ? Mathf.Log(by.max) : by.max;
                        c = Gradient(hi > lo ? ((log ? Mathf.Log(Mathf.Max(v, 1e-30f)) : v) - lo) / (hi - lo) : 0.5f);
                    }
                }
                // a colour of its own, when whoever added it gives one
                Color32? own = liveTint != null ? liveTint(item) : null;
                if (own.HasValue) c = own.Value;
                // new: larger and white, fading into its own colour and size; a novel one stays marked
                float t = Mathf.Clamp01((now - item.born) / Mathf.Max(0.1f, liveFade));
                // (alone on the map - the dataset's points not drawn - they are larger, to be seen and told apart)
                float s = Mathf.Lerp(3f, itemsHidden ? 2.4f : 1.25f, t);
                Color32 col = Color32.Lerp(white, c, t);
                if (item.novel) { s = Mathf.Max(s, 2f); if (!own.HasValue) col = Color32.Lerp(col, novelTint, 0.6f); }
                if (item.id != null && (item.id == LiveHeld || item.id == liveHover)) { s = 3.6f; col = white; }      // held, or under the mouse
                liveColour[i] = col;
                liveScale[i] = hide ? 0f : s;
            }
            liveCloud.Style(glow, !ds.glyph);
            liveCloud.Opacity = opacity;
            liveCloud.Draw(livePos, rot, right, up, half, liveColour, liveScale, eye, perUnit);
            DrawLiveLinks(rot);
        }

        /// <summary>The colour a class of a category value has on the map (its own colour, else the palette's);
        /// grey when the dataset has no such value or class.</summary>
        public Color32 CategoryColour(string field, string category)
        {
            int f = FieldIndex(field);
            if (f < 0 || ds.fields[f].categories == null) return new Color32(150, 155, 165, 255);
            int k = Array.IndexOf(ds.fields[f].categories, category);
            if (k < 0) return new Color32(150, 155, 165, 255);
            Color32[] own = ds.fields[f].colours;
            return own != null && k < own.Length ? own[k] : Palette(k);
        }

        void ForgetLive()
        {
            liveItems.Clear();
            liveIndex.Clear();
            liveCloud.Clear();
            liveBuilt = 0;
            LiveKeptCount = 0;
            liveLinks.Clear();
            liveLinkSet.Clear();
            PicmapCloud.Kill(liveLinkObject); PicmapCloud.Kill(liveLinkMesh); PicmapCloud.Kill(liveLinkMaterial);
            liveLinkObject = null; liveLinkMesh = null; liveLinkMaterial = null;
        }

        // -- links between added items (a live source's coincidences: one glitch seen by two detectors) ----------
        readonly List<KeyValuePair<string, string>> liveLinks = new List<KeyValuePair<string, string>>();
        readonly HashSet<string> liveLinkSet = new HashSet<string>();
        GameObject liveLinkObject;
        Mesh liveLinkMesh;
        Material liveLinkMaterial;
        readonly List<Vector3> linkAt = new List<Vector3>();
        readonly List<Color32> linkColour = new List<Color32>();

        /// <summary>Two added items joined by a line, drawn while both are shown and pass the filters.</summary>
        public void LinkLive(string a, string b)
        {
            if (a == null || b == null || a == b) return;
            string key = string.CompareOrdinal(a, b) < 0 ? a + "\n" + b : b + "\n" + a;
            if (!liveLinkSet.Add(key)) return;
            liveLinks.Add(new KeyValuePair<string, string>(a, b));
            dirty = true;
        }

        /// <summary>The line between two added items taken away (a coincidence that lost one of them).</summary>
        public void UnlinkLive(string a, string b)
        {
            if (a == null || b == null || a == b) return;
            string key = string.CompareOrdinal(a, b) < 0 ? a + "\n" + b : b + "\n" + a;
            if (!liveLinkSet.Remove(key)) return;
            liveLinks.RemoveAll(l => (l.Key == a && l.Value == b) || (l.Key == b && l.Value == a));
            dirty = true;
        }

        /// <summary>How many links between added items there are.</summary>
        public int LiveLinkCount { get { return liveLinks.Count; } }
        /// <summary>How many of them were drawn the last time (both ends shown and passing the filters).</summary>
        public int LiveLinksDrawn { get; private set; }

        void DrawLiveLinks(Quaternion rot)
        {
            linkAt.Clear(); linkColour.Clear();
            foreach (var l in liveLinks)
            {
                if (!liveIndex.TryGetValue(l.Key, out int a) || !liveIndex.TryGetValue(l.Value, out int b)) continue;      // one end let go
                if (a >= liveScale.Length || b >= liveScale.Length || liveScale[a] <= 0f || liveScale[b] <= 0f) continue;   // not shown here
                bool held = liveItems[a].id == LiveHeld || liveItems[b].id == LiveHeld;
                Color32 c = PicmapCloud.Shown(held ? new Color32(255, 255, 255, 255) : new Color32(235, 238, 245, 150));
                linkAt.Add(rot * LiveAt(liveItems[a])); linkAt.Add(rot * LiveAt(liveItems[b]));
                linkColour.Add(c); linkColour.Add(c);
            }
            LiveLinksDrawn = linkAt.Count / 2;
            if (linkAt.Count == 0 && liveLinkMesh == null) return;
            if (liveLinkObject == null)
            {
                liveLinkObject = new GameObject("Picmap live links") { hideFlags = HideFlags.HideAndDontSave };
                liveLinkObject.transform.SetParent(DrawRoot, false);
                liveLinkObject.layer = DrawRoot.gameObject.layer;
                liveLinkMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                liveLinkMesh.MarkDynamic();
                Shader sh = Resources.Load<Shader>("PicmapPoints");
                liveLinkMaterial = new Material(sh != null ? sh : Shader.Find("Sprites/Default")) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3100 };
                liveLinkObject.AddComponent<MeshFilter>().sharedMesh = liveLinkMesh;
                MeshRenderer r = liveLinkObject.AddComponent<MeshRenderer>();
                r.sharedMaterial = liveLinkMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                PicmapCloud.NoOutline(r);
            }
            int[] index = new int[linkAt.Count];
            for (int i = 0; i < index.Length; i++) index[i] = i;
            liveLinkMesh.Clear();
            liveLinkMesh.SetVertices(linkAt);
            liveLinkMesh.SetColors(linkColour);
            liveLinkMesh.SetIndices(index, MeshTopology.Lines, 0);
            liveLinkMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }
    }
}
