using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace Picmap
{
    /// <summary>
    /// An item's full-resolution pictures, when the dataset says where they are (dataset.json: full_image_url,
    /// full_image_views): fetched in the background - in the editor too, without Play - and kept for a while.
    /// The atlas tiles stay what the map is drawn with; these are for looking at one item closely.
    /// </summary>
    public partial class PicmapViewer
    {
        const int FullKept = 48;                       // pictures kept (a 512 x 512 one is 1 MB)

        readonly Dictionary<string, Texture2D> fullPictures = new Dictionary<string, Texture2D>();
        readonly LinkedList<string> fullUsed = new LinkedList<string>();            // least recently shown first
        readonly Dictionary<string, UnityWebRequest> fullLoading = new Dictionary<string, UnityWebRequest>();
        readonly Dictionary<string, string> fullFailed = new Dictionary<string, string>();
        [NonSerialized] string[] itemIds;
        bool idsAsked;
        /// <summary>A source of full pictures set by another script: given an item's name and a view, it gives the
        /// picture's bytes (null: none) on any thread, and returns false when it cannot ask now.</summary>
        [NonSerialized] public Func<string, string, Action<byte[]>, bool> fullPictureFetch;
        /// <summary>The views that source has, when the dataset lists none.</summary>
        [NonSerialized] public string[] fullViewsFromSource;
        readonly System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<string, byte[]>> fullArrived = new System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<string, byte[]>>();
        readonly HashSet<string> fullAsked = new HashSet<string>();

        /// <summary>True when the dataset has full-resolution pictures somewhere.</summary>
        public bool HasFullPictures { get { return ds != null && ((!string.IsNullOrEmpty(ds.full_image_url) && FullPicturesThere()) || fullPictureFetch != null); } }

        // A dataset taken without its full pictures (a .picmap written without them) still names them in its own
        // folder (full_image_url "full/{id}/{view}.png"): when that folder is not there, it has none to show.
        bool fullThere;
        string fullThereFor;
        bool FullPicturesThere()
        {
            if (fullThereFor == ds.folder) return fullThere;
            fullThereFor = ds.folder;
            fullThere = true;
            string url = ds.full_image_url, folder = src != null ? src.LocalFolder(ds.folder) : null;
            int slash = url.IndexOf('/');
            if (folder != null && !url.Contains("://") && slash > 0 && url.IndexOf('{') > slash)
                fullThere = System.IO.Directory.Exists(System.IO.Path.Combine(folder, url.Substring(0, slash)));
            return fullThere;
        }

        // The dataset names full pictures in a folder of its own that is not here, and they come from the source
        // instead: the views are then the source's (the dataset's names, titles and colour mix are not its).
        bool FullFromSourceInstead { get { return ds != null && fullPictureFetch != null && !string.IsNullOrEmpty(ds.full_image_url) && !FullPicturesThere(); } }

        /// <summary>The views of an item's full pictures (one, unnamed, when the dataset lists none).</summary>
        public string[] FullViews
        {
            get
            {
                bool own = ds != null && ds.full_image_views != null && ds.full_image_views.Length > 0 && !FullFromSourceInstead;
                return own ? ds.full_image_views : fullViewsFromSource != null && fullViewsFromSource.Length > 0 ? fullViewsFromSource : new[] { "" };
            }
        }

        /// <summary>How view k is called on screen.</summary>
        public string FullViewTitle(int k)
        {
            string[] v = FullViews;
            if (!FullFromSourceInstead && ds.full_image_titles != null && k < ds.full_image_titles.Length && !string.IsNullOrEmpty(ds.full_image_titles[k])) return ds.full_image_titles[k];
            return k >= 0 && k < v.Length ? v[k] : "";
        }

        /// <summary>Item i's name (ids.json), or its number while the names are not read (or there are none).</summary>
        public string ItemId(int i)
        {
            if (!idsAsked && ds != null)
            {
                idsAsked = true;
                string folder = src.LocalFolder(ds.folder);
                if (folder != null) itemIds = PicmapSource.ReadIds(folder);
                else Run(src.Bytes(ds.folder + "/ids.json", b => { itemIds = PicmapSource.ParseIds(System.Text.Encoding.UTF8.GetString(b)); if (Changed != null) Changed(); }, e => { }));
            }
            return itemIds != null && i >= 0 && i < itemIds.Length ? itemIds[i] : i.ToString();
        }

        [NonSerialized] Dictionary<string, int> idIndex;

        /// <summary>The item named `id` in ids.json (its number), or -1.</summary>
        public int ItemIndex(string id)
        {
            if (ds == null || id == null) return -1;
            ItemId(0);                                           // the names, read once
            if (itemIds == null) return int.TryParse(id, out int k) && k >= 0 && k < ds.n ? k : -1;
            if (idIndex == null || idIndex.Count != itemIds.Length)
            {
                idIndex = new Dictionary<string, int>(itemIds.Length);
                for (int i = 0; i < itemIds.Length; i++) idIndex[itemIds[i]] = i;
            }
            return idIndex.TryGetValue(id, out int at) ? at : -1;
        }

        /// <summary>Item i's value of a field, as text (a class's name for a category); "" when there is none.</summary>
        public string ValueOf(string field, int i)
        {
            int f = FieldIndex(field);
            return f < 0 || ds == null || i < 0 || i >= ds.n ? "" : ValueOf(f, i);
        }

        /// <summary>Item i's own picture (its atlas tile) drawn in r, for another script's interface.</summary>
        public void DrawItemPicture(Rect r, int i)
        {
            if (ds == null || i < 0 || i >= ds.n || Event.current.type != EventType.Repaint) return;
            Textures();
            DrawItem(r, i);
        }

        /// <summary>Item i held (as a click on it would), for another script's interface; -1 lets go.</summary>
        public void HoldItem(int i)
        {
            if (ds == null || i >= ds.n) return;
            focus = i;
            if (i >= 0) LiveHeld = null;
            Recolor();
            if (Changed != null) Changed();
        }

        /// <summary>New positions for one of the dataset's maps (it was fitted again elsewhere): kept for this session,
        /// and glided to when it is the map shown. False when the count does not match the dataset's.</summary>
        public bool SetMapPositions(string name, Vector3[] p)
        {
            if (ds == null || p == null || p.Length != ds.n || !HasMap(ds, name)) return false;
            maps[name] = p;
            if (mapName == name && cur != null) Glide(p);
            dirty = true;
            return true;
        }

        /// <summary>One of the dataset's maps back at its places as its file has them, those SetMapPositions gave it
        /// this session let go (the source that fitted it again began again from the first fit): read again, and
        /// glided to when it is the map shown. False when the dataset has no such map.</summary>
        public bool ResetMapPositions(string name)
        {
            if (ds == null || !HasMap(ds, name)) return false;
            maps.Remove(name);
            dirty = true;
            if (mapName == name && cur != null)
                Run(LoadMap(ds.folder, ds, name, p => { if (mapName == name && cur != null && p.Length == cur.Length) Glide(p); }, e => error = e));
            return true;
        }

        /// <summary>Where item i's picture in `view` is: the dataset's template filled in.</summary>
        public string FullPictureUrl(int i, string view)
        {
            if (!HasFullPictures) return null;
            // the source's, by the item's name: when the dataset names none, or names a folder of its own that is not
            // here (it was taken without its full pictures)
            if (string.IsNullOrEmpty(ds.full_image_url) || FullFromSourceInstead) return "source:" + ItemId(i) + "/" + view;
            string t = ds.full_image_url;
            if (t.Contains("{id}")) t = t.Replace("{id}", Uri.EscapeDataString(ItemId(i)));
            t = t.Replace("{index}", i.ToString()).Replace("{view}", Uri.EscapeDataString(view ?? ""));
            if (t.Contains("://")) return t;
            if (t.StartsWith("/")) return "file://" + t;
            return src.Url(ds.folder + "/" + t);
        }

        /// <summary>Item i's picture in `view`: the texture once it is here, else null - asked for the first
        /// time, it is fetched in the background. `state` says why there is none yet ("loading", or what failed).</summary>
        public Texture2D FullPicture(int i, string view, out string state)
        {
            state = "";
            string url = FullPictureUrl(i, view);
            if (url == null) { state = "this dataset has no full pictures"; return null; }
            Texture2D tex;
            if (fullPictures.TryGetValue(url, out tex) && tex != null)
            {
                fullUsed.Remove(url);
                fullUsed.AddLast(url);
                return tex;
            }
            if (fullFailed.TryGetValue(url, out state)) return null;
            state = "loading";
            if (url.StartsWith("source:"))
            {
                if (fullAsked.Add(url) && fullPictureFetch != null && !fullPictureFetch(ItemId(i), view, b => fullArrived.Enqueue(new KeyValuePair<string, byte[]>(url, b))))
                { fullAsked.Remove(url); fullFailed[url] = state = "the source cannot be asked now"; }
            }
            else if (!fullLoading.ContainsKey(url))
            {
                UnityWebRequest req = UnityWebRequest.Get(url);
                req.SendWebRequest();
                fullLoading[url] = req;
            }
            return null;
        }

        /// <summary>Asks again for the pictures that could not be had (the server was not there yet).</summary>
        public void RetryFullPictures()
        {
            fullFailed.Clear();
            fullAsked.Clear();
            if (Changed != null) Changed();
        }

        // the pictures that came in since the last tick (called every tick, playing or not)
        void FollowFull()
        {
            bool came = false;
            while (fullArrived.TryDequeue(out KeyValuePair<string, byte[]> a))
            {
                fullAsked.Remove(a.Key);
                came = true;
                if (a.Value == null) { fullFailed[a.Key] = "the source has none"; continue; }
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                if (!PicmapImage.Load(t, a.Value, !HasMix)) { PicmapCloud.Kill(t); fullFailed[a.Key] = "not a picture"; continue; }
                fullPictures[a.Key] = t;
                fullUsed.AddLast(a.Key);
            }
            if (came && Changed != null) Changed();
            if (fullLoading.Count == 0) return;
            List<string> done = null;
            foreach (KeyValuePair<string, UnityWebRequest> p in fullLoading)
            {
                if (!p.Value.isDone) continue;
                if (done == null) done = new List<string>();
                done.Add(p.Key);
            }
            if (done == null) return;
            foreach (string url in done)
            {
                UnityWebRequest req = fullLoading[url];
                fullLoading.Remove(url);
                if (req.result != UnityWebRequest.Result.Success) fullFailed[url] = req.error ?? "failed";
                else
                {
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    if (!PicmapImage.Load(tex, req.downloadHandler.data, !HasMix)) { PicmapCloud.Kill(tex); fullFailed[url] = "not a picture"; }      // kept readable when a mixed view adds them
                    else
                    {
                        tex.wrapMode = TextureWrapMode.Clamp;
                        fullPictures[url] = tex;
                        fullUsed.AddLast(url);
                        while (fullUsed.Count > FullKept)
                        {
                            string old = fullUsed.First.Value;
                            fullUsed.RemoveFirst();
                            Texture2D o;
                            if (fullPictures.TryGetValue(old, out o)) PicmapCloud.Kill(o);
                            fullPictures.Remove(old);
                        }
                    }
                }
                req.Dispose();
            }
            if (Changed != null) Changed();
        }

        // -- a view made by adding grey views in colours (dataset.json: full_image_mix), of the planes ticked --------
        [NonSerialized] bool[] mixOn;
        [NonSerialized] Texture2D mixTex;
        [NonSerialized] string mixKey = "";

        bool HasMix { get { return ds != null && ds.full_image_mix != null && ds.full_image_mix.Usable && !FullFromSourceInstead; } }

        void MixMask()
        {
            int n = ds.full_image_mix.planes.Length;
            if (mixOn != null && mixOn.Length == n) return;
            mixOn = new bool[n];
            for (int k = 0; k < n; k++) mixOn[k] = true;
        }

        [NonSerialized] float mixHue;                // the planes' colours turned round the colour wheel by this (0..1)
        // how the picture is coloured: 0 each plane its own hue (the rainbow), 1 the planes combined on two colours
        // (black, the hue's colour, its opposite on the wheel), 2 the planes combined from black to white
        [NonSerialized] int mixScale;
        bool mixCommon { get { return mixScale != 0; } }
        static readonly string[] MixScales = { "rainbow", "bicolour", "white" };
        [NonSerialized] int fullState;               // which of the dataset's states is shown (full_image_states)

        bool HasStates { get { return ds != null && ds.full_image_states != null && ds.full_image_states.Length > 1; } }
        string StateSuffix { get { return HasStates && fullState >= 0 && fullState < ds.full_image_states.Length ? ds.full_image_states[fullState].suffix ?? "" : ""; } }
        [NonSerialized] string mixInstead = "";      // a view shown in the mixed picture's place (a reference picture); "": the mix
        [NonSerialized] int mixHow;                  // how they are combined then: 0 the brightest, 1 their sum, 2 their mean
        static readonly string[] MixWays = { "brightest", "sum", "mean" };

        Color OneColour { get { return mixScale == 2 ? Color.white : Color.HSVToRGB(Mathf.Repeat(mixHue, 1f), 0.9f, 1f); } }
        Color OtherColour { get { return Color.HSVToRGB(Mathf.Repeat(mixHue + 0.5f, 1f), 0.75f, 1f); } }

        /// <summary>The full views that are neither a plane of the mix nor the mix itself: pictures of their own (a
        /// reference made another way), each of which can be shown in the mix's place.</summary>
        List<string> OtherFullViews()
        {
            var others = new List<string>();
            if (!HasMix) return others;
            foreach (string v in FullViews)
            {
                if (string.IsNullOrEmpty(v) || v == ds.full_image_mix.view) continue;
                if (Array.Exists(ds.full_image_mix.planes, q => q.view == v)) continue;
                // a view in another state ("qtransform_cleaned") is that view, not a picture of its own
                if (ds.full_image_states != null && Array.Exists(ds.full_image_states, st => !string.IsNullOrEmpty(st.suffix) && v.EndsWith(st.suffix))) continue;
                others.Add(v);
            }
            return others;
        }

        Color MixColour(int k)
        {
            if (mixCommon) return OneColour;
            string c = ds.full_image_mix.planes[k].color;
            Color col = !string.IsNullOrEmpty(c) && ColorUtility.TryParseHtmlString(c, out Color parsed) ? parsed : Color.white;
            if (mixHue <= 0.001f) return col;
            Color.RGBToHSV(col, out float h, out float sat, out float val);
            return Color.HSVToRGB(Mathf.Repeat(h + mixHue, 1f), sat, val);
        }

        /// <summary>Item i's mixed view: the ticked planes' grey pictures added, each in its colour, clipped at
        /// white. Null while a plane is still coming (`state` says so).</summary>
        Texture2D MixedPicture(int i, out string state)
        {
            MixMask();
            PicMixPlane[] planes = ds.full_image_mix.planes;
            string key = ItemId(i) + ":";
            for (int k = 0; k < planes.Length; k++) key += mixOn[k] ? "1" : "0";
            key += "s" + mixScale + "c" + mixHow + "h" + Mathf.RoundToInt(mixHue * 360f) + StateSuffix;
            state = "";
            if (key == mixKey && mixTex != null) return mixTex;
            Texture2D[] got = new Texture2D[planes.Length];
            int w = 0, h = 0;
            for (int k = 0; k < planes.Length; k++)
            {
                if (!mixOn[k]) continue;
                got[k] = FullPicture(i, planes[k].view + StateSuffix, out string st);
                if (got[k] == null) { state = st; return null; }
                if (w == 0) { w = got[k].width; h = got[k].height; }
                else if (got[k].width != w || got[k].height != h) { state = "the planes differ in size"; return null; }
            }
            if (w == 0) { state = "no plane ticked"; return null; }
            float[] acc = new float[3 * w * h];
            for (int k = 0; k < planes.Length; k++)
            {
                if (got[k] == null) continue;
                Color32[] px;
                if (!got[k].isReadable) { state = "the planes cannot be read back"; return null; }
                px = got[k].GetPixels32();
                Color c = MixColour(k);
                for (int p = 0; p < px.Length; p++)
                {
                    float g = px[p].r / 255f;
                    if (mixCommon) { if (mixHow == 0) { if (g > acc[3 * p]) acc[3 * p] = g; } else acc[3 * p] += g; }
                    else { acc[3 * p] += g * c.r; acc[3 * p + 1] += g * c.g; acc[3 * p + 2] += g * c.b; }
                }
            }
            if (mixCommon)
            {
                // one scale for all: black, through the colour chosen, to white
                Color tint = OneColour, far = mixScale == 1 ? OtherColour : Color.white;
                int ticked = 0;
                foreach (bool b in mixOn) if (b) ticked++;
                for (int p = 0; p < w * h; p++)
                {
                    float g = Mathf.Min(1f, mixHow == 2 ? acc[3 * p] / Mathf.Max(1, ticked) : acc[3 * p]);
                    Color c2 = mixScale == 2 ? new Color(g, g, g)
                              : g < 0.55f ? Color.Lerp(Color.black, tint, g / 0.55f) : Color.Lerp(tint, far, (g - 0.55f) / 0.45f);
                    acc[3 * p] = c2.r; acc[3 * p + 1] = c2.g; acc[3 * p + 2] = c2.b;
                }
            }
            Color32[] outPx = new Color32[w * h];
            for (int p = 0; p < outPx.Length; p++)
                outPx[p] = new Color32((byte)(255f * Mathf.Min(1f, acc[3 * p])), (byte)(255f * Mathf.Min(1f, acc[3 * p + 1])), (byte)(255f * Mathf.Min(1f, acc[3 * p + 2])), 255);
            if (mixTex == null || mixTex.width != w || mixTex.height != h)
            {
                PicmapCloud.Kill(mixTex);
                mixTex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            }
            mixTex.SetPixels32(outPx);
            mixTex.Apply(false);
            mixKey = key;
            return mixTex;
        }

        // -- the item's contour on its full pictures: the significant pixels joined inside its box, outlined ---------
        // The dataset gives the box (the extremes of the detector's outline), not the outline: the contour is made
        // here from the grey planes ticked (their brightest at each pixel), at the significance `ContourS`.
        [NonSerialized] Texture2D contourTex;
        [NonSerialized] string contourKey = "";
        /// <summary>The significance the contour is drawn at (the pictures' grey is log S, black at 3, white at 300).</summary>
        public const float ContourS = 9.2f;

        Texture2D Contour(int i)
        {
            if (!HasMix || !HasFullAxes || ds.full_image_box == null || !ds.full_image_box.Usable || num == null) return null;
            MixMask();
            PicMixPlane[] planes = ds.full_image_mix.planes;
            string key = ItemId(i) + ":";
            for (int k = 0; k < planes.Length; k++) key += mixOn[k] ? "1" : "0";
            if (key == contourKey) return contourTex;
            // the box, in the axes' units
            float[] v = new float[4];
            string[] names = { ds.full_image_box.x[0], ds.full_image_box.x[1], ds.full_image_box.y[0], ds.full_image_box.y[1] };
            for (int k = 0; k < 4; k++)
            {
                int f = FieldIndex(names[k]);
                if (f < 0 || num[f] == null || i >= num[f].Length || float.IsNaN(num[f][i])) return null;
                v[k] = num[f][i];
            }
            Color32[] grey = null;
            int w = 0, h = 0;
            for (int k = 0; k < planes.Length; k++)
            {
                if (!mixOn[k]) continue;
                Texture2D t = FullPicture(i, planes[k].view, out string st);
                if (t == null) return null;                                    // still coming: asked again at the next drawing
                if (!t.isReadable) return null;
                Color32[] px = t.GetPixels32();
                if (grey == null) { w = t.width; h = t.height; grey = px; continue; }
                if (t.width != w || t.height != h) return null;
                for (int p = 0; p < px.Length; p++) if (px[p].r > grey[p].r) grey[p] = new Color32(px[p].r, px[p].r, px[p].r, 255);
            }
            if (grey == null) return null;
            PicAxis ax = ds.full_image_axes.x, ay = ds.full_image_axes.y;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(AxisFraction(ax, Mathf.Min(v[0], v[1])) * w) - 1, 0, w - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(AxisFraction(ax, Mathf.Max(v[0], v[1])) * w) + 1, 0, w - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(AxisFraction(ay, Mathf.Min(v[2], v[3])) * h) - 1, 0, h - 1);      // texture rows: bottom up
            int y1 = Mathf.Clamp(Mathf.CeilToInt(AxisFraction(ay, Mathf.Max(v[2], v[3])) * h) + 1, 0, h - 1);
            // the grey of S: 255 ln(S/3) / ln(100)
            byte level = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * Mathf.Log(ContourS / 3f) / Mathf.Log(100f)), 1, 254);
            bool[] inside = new bool[w * h];
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    inside[y * w + x] = grey[y * w + x].r >= level;
            // the largest joined part only: specks of noise in the box are left out
            int[] part = new int[w * h];
            int best = 0, bestSize = 0, label = 0;
            var stack = new Stack<int>();
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int p0 = y * w + x;
                    if (!inside[p0] || part[p0] != 0) continue;
                    label++;
                    int size = 0;
                    stack.Push(p0); part[p0] = label;
                    while (stack.Count > 0)
                    {
                        int p = stack.Pop(); size++;
                        int px = p % w, py = p / w;
                        if (px > x0 && inside[p - 1] && part[p - 1] == 0) { part[p - 1] = label; stack.Push(p - 1); }
                        if (px < x1 && inside[p + 1] && part[p + 1] == 0) { part[p + 1] = label; stack.Push(p + 1); }
                        if (py > y0 && inside[p - w] && part[p - w] == 0) { part[p - w] = label; stack.Push(p - w); }
                        if (py < y1 && inside[p + w] && part[p + w] == 0) { part[p + w] = label; stack.Push(p + w); }
                    }
                    if (size > bestSize) { bestSize = size; best = label; }
                }
            Color32[] outPx = new Color32[w * h];
            Color32 ink = new Color32(255, 222, 90, 255);
            if (best > 0)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int p = y * w + x;
                        if (part[p] != best) continue;
                        // an edge: a neighbour outside the part (two pixels wide, so it stays seen when the picture is drawn smaller)
                        bool edge = false;
                        for (int dy = -1; dy <= 1 && !edge; dy++)
                            for (int dx = -1; dx <= 1 && !edge; dx++)
                            {
                                int qx = x + dx, qy = y + dy;
                                if (qx < 0 || qy < 0 || qx >= w || qy >= h || part[qy * w + qx] != best) edge = true;
                            }
                        if (!edge) continue;
                        outPx[p] = ink;
                        if (x + 1 < w) outPx[p + 1] = ink;
                        if (y + 1 < h) outPx[p + w] = ink;
                    }
            if (contourTex == null || contourTex.width != w || contourTex.height != h)
            {
                PicmapCloud.Kill(contourTex);
                contourTex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            }
            contourTex.SetPixels32(outPx);
            contourTex.Apply(false);
            contourKey = key;
            return best > 0 ? contourTex : null;
        }

        // where v lies along an axis of the full pictures (0 to 1)
        static float AxisFraction(PicAxis a, float v)
        {
            if (a.log && a.lo > 0f && a.hi > a.lo) return v > 0f ? Mathf.Log(v / a.lo) / Mathf.Log(a.hi / a.lo) : 0f;
            return (v - a.lo) / Mathf.Max(a.hi - a.lo, 1e-9f);
        }

        void ForgetFull()
        {
            fullThereFor = null;
            PicmapCloud.Kill(contourTex);
            contourTex = null;
            contourKey = "";
            PicmapCloud.Kill(mixTex);
            mixTex = null;
            mixKey = "";
            mixOn = null;
            mixInstead = "";
            foreach (UnityWebRequest r in fullLoading.Values) { r.Abort(); r.Dispose(); }
            fullLoading.Clear();
            foreach (Texture2D t in fullPictures.Values) PicmapCloud.Kill(t);
            fullPictures.Clear();
            fullUsed.Clear();
            fullFailed.Clear();
            fullAsked.Clear();
            while (fullArrived.TryDequeue(out _)) { }
            itemIds = null;
            idIndex = null;
            idsAsked = false;
        }
    }
}
