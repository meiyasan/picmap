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
        public bool HasFullPictures { get { return ds != null && (!string.IsNullOrEmpty(ds.full_image_url) || fullPictureFetch != null); } }

        /// <summary>The views of an item's full pictures (one, unnamed, when the dataset lists none).</summary>
        public string[] FullViews
        {
            get { return ds != null && ds.full_image_views != null && ds.full_image_views.Length > 0 ? ds.full_image_views : fullViewsFromSource != null && fullViewsFromSource.Length > 0 ? fullViewsFromSource : new[] { "" }; }
        }

        /// <summary>How view k is called on screen.</summary>
        public string FullViewTitle(int k)
        {
            string[] v = FullViews;
            if (ds.full_image_titles != null && k < ds.full_image_titles.Length && !string.IsNullOrEmpty(ds.full_image_titles[k])) return ds.full_image_titles[k];
            return k < v.Length ? v[k] : "";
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

        /// <summary>Where item i's picture in `view` is: the dataset's template filled in.</summary>
        public string FullPictureUrl(int i, string view)
        {
            if (!HasFullPictures) return null;
            if (string.IsNullOrEmpty(ds.full_image_url)) return "source:" + ItemId(i) + "/" + view;      // the source's, by the item's name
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
                if (!PicmapImage.Load(t, a.Value, true)) { PicmapCloud.Kill(t); fullFailed[a.Key] = "not a picture"; continue; }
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
                    if (!PicmapImage.Load(tex, req.downloadHandler.data, true)) { PicmapCloud.Kill(tex); fullFailed[url] = "not a picture"; }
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

        void ForgetFull()
        {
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
