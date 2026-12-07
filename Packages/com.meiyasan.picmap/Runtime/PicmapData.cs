using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace Picmap
{
    // The data folder's JSON (written by tools/picmap_export.py), as JsonUtility reads it.

    [Serializable]
    public class PicIndexEntry
    {
        public string folder;
        public string name;
        public string mode;          // "standard" | "outreach"
        public int n;
        public string about;
    }

    [Serializable]
    public class PicIndex
    {
        public PicIndexEntry[] datasets;
    }

    [Serializable]
    public class PicField
    {
        public string name;
        public string title;         // how it is called on screen, if not by its name ("automatic label" for auto_label)
        public string about;         // one line on what it is and where it comes from, shown where it is chosen
        public string type;          // "category" | "number"
        public bool log;
        public string[] categories;
        public float min;
        public float max;
        public string file;
        public bool detail;          // how a value was reached rather than what the item is: left out of the Item panel (still there to colour and filter by)
        public int label;            // a label the items were given by inference (a pipeline's, a classifier's), ranked: 1 first, 2 where 1 has none...; the Item panel's label where none was given by hand
        public string confidence;    // for a label: the number field saying how sure that label is
        [NonSerialized] public Color32[] colours;    // its classes' own colours, when they have a meaning (red, green, blue)

        /// <summary>The name to show: the title if it has one.</summary>
        public string Shown { get { return string.IsNullOrEmpty(title) ? name : title; } }
    }

    [Serializable]
    public class PicMap
    {
        public string name;
        public string title;
        public string method;        // "umap" | "tsne" | "pca" | "shape"
        public int dims;
        public string settings;
        public string group;         // "" = a main map, "settings" = a variation of one, "planes" = made from the pictures
        public string options;       // how a "planes" map was made, e.g. "n15 d0.1" (UMAP) or "p30" (t-SNE); empty: the defaults
        public string set;           // the title of the configuration it belongs to (its maps are made together)
        public string file;
        public float quality;        // mean share of true neighbours kept; < 0: not measured
    }

    /// <summary>A feature space of the items: a model's latent space, a classifier's last layer, measurements -
    /// `dims` numbers per item, float32, in the dataset's order. Mappings are made from it as from the pictures.</summary>
    [Serializable]
    public class PicFeatureSpace
    {
        public string name;          // its key and file name: "latent"
        public string title;         // how it is called: "my model's latent space"
        public string about;         // one line: what made it
        public int dims;
        public string file;          // "features/latent.bytes"

        public string Shown { get { return string.IsNullOrEmpty(title) ? name : title; } }
    }

    [Serializable]
    public class PicAtlas
    {
        public string file;
        public int tile;
        public int columns;
        public int rows;
        public int first;
        public int count;
    }

    /// <summary>One axis of the items' pictures: what it measures.</summary>
    [Serializable]
    public class PicAxis
    {
        public string title;         // "frequency"
        public string unit;          // "Hz"
        public bool log;             // the picture is drawn on a logarithmic scale along it
        public float lo, hi;         // where the picture's edges are along it, when every picture has the same (else 0, 0)

        public bool HasRange { get { return hi > lo; } }
    }

    /// <summary>A picture made of several views side by side (dataset.json: picture_layout): `grid` columns and
    /// rows, filled row by row from the top left; each view has its own axes, else the layout's.</summary>
    [Serializable]
    public class PicPictureLayout
    {
        public int[] grid;           // columns, rows
        public PicAxis x, y;         // the axes of every view that names none of its own
        public PicLayoutView[] views;

        public int Columns { get { return grid != null && grid.Length >= 2 ? Mathf.Max(1, grid[0]) : 1; } }
        public int Rows { get { return grid != null && grid.Length >= 2 ? Mathf.Max(1, grid[1]) : 1; } }
        public bool Usable { get { return views != null && views.Length > 0 && views.Length <= Columns * Rows; } }
        public PicAxis X(int k) { return k < views.Length && views[k].x != null && views[k].x.HasRange ? views[k].x : x; }
        public PicAxis Y(int k) { return k < views.Length && views[k].y != null && views[k].y.HasRange ? views[k].y : y; }
    }

    [Serializable]
    public class PicLayoutView
    {
        public string title;
        public PicAxis x, y;
    }

    /// <summary>The axes every full picture of the dataset is drawn on (dataset.json: full_image_axes).</summary>
    [Serializable]
    public class PicImageAxes
    {
        public PicAxis x, y;

        public bool Usable { get { return x != null && y != null && x.HasRange && y.HasRange; } }
    }

    /// <summary>Where an item's own extent is on its full pictures (dataset.json: full_image_box): the names of the
    /// number fields holding its two edges along x and along y, in the axes' units.</summary>
    [Serializable]
    public class PicImageBox
    {
        public string[] x, y;

        public bool Usable { get { return x != null && x.Length == 2 && y != null && y.Length == 2; } }
    }

    /// <summary>A full picture made by adding grey views in colours (dataset.json: full_image_mix): `view` is the
    /// view it stands for; each plane is a grey view and the colour it is added in ("#ff0000").</summary>
    [Serializable]
    public class PicImageMix
    {
        public string view;
        public PicMixPlane[] planes;

        public bool Usable { get { return !string.IsNullOrEmpty(view) && planes != null && planes.Length > 0; } }
    }

    [Serializable]
    public class PicImageState
    {
        public string title;
        public string suffix;
    }

    [Serializable]
    public class PicMixPlane
    {
        public string view;
        public string color;
    }

    /// <summary>The pictures' own axes: each picture covers its own stretch of them. The file holds, per item,
    /// float32 left, right, bottom, top.</summary>
    [Serializable]
    public class PicPictureAxes
    {
        public string file;
        public PicAxis x;
        public PicAxis y;
    }

    /// <summary>A timeline: steps the map goes through, played or dragged at the foot of the map. Each step has a map
    /// (one name repeated: the points stay in place), a colouring and a name. With an arrival field the items come
    /// onto the map in its order: those with no value are there from the start (none: the map starts empty), the
    /// others appear as the timeline reaches their arrival.</summary>
    [Serializable]
    public class PicTimeline
    {
        public string name;          // what the strip calls it ("learning rounds", "arrival")
        public string[] maps;        // each step's map (fewer than the steps: the last one stays)
        public string[] colors;      // each step's colouring field (optional)
        public string[] labels;      // each step's name (optional)
        public string arrival;       // a number field: when each item comes onto the map (optional)
        public float[] until;        // each step: the items whose arrival is at most this are on the map (optional:
                                     // step 0 before the first arrival, then evenly to the last)
    }

    [Serializable]
    public class PicDataset
    {
        public int format;
        public string folder;
        public string name;
        public string mode;
        public string about;
        public int n;
        public PicField[] fields;
        public string[] choices;     // label choices, then the extra decisions
        public int n_choices;
        public PicMap[] maps;
        public PicAtlas[] atlases;
        public bool glyph;           // tiles are white on transparent: tint them
        public string[] channels;    // what a picture's red, green and blue each are, if they are three things
                                     // laid over one another (three filters, three time scales): their names
        public PicPictureAxes picture_axes;   // what the pictures' edges are, per item (none: file empty)
        public PicFeatureSpace[] features;    // the items' feature spaces (a model's latent space...), optional
        public string default_map;
        public string default_color;
        public string[] timeline;            // maps of the same items in order (a learning loop's rounds...), optional
        public string[] timeline_colors;     // the colouring field of each step
        public string[] timeline_labels;     // each step's name
        public PicTimeline[] timelines;      // timelines, each chosen at the foot of the map (optional; the three above: one more)
        public int n_pcs;
        public float[] pc_variance;
        public int k_neighbors;
        // full-resolution pictures of an item, from a server or a folder (optional): a template with {id} (the item's
        // name in ids.json, URL-encoded), {index} and {view}; relative to this folder unless it is a web address
        // or begins with "/". e.g. "http://localhost:8765/item/{id}/view/{view}.png"
        public string full_image_url;
        public string[] full_image_views;     // the views, put in for {view} (none: one picture per item)
        public string[] full_image_titles;    // how each view is called on screen (none: as in the address)
        public string picture_title;          // one line said above an item's own picture (its tile): what it is (optional)
        public string full_image_title;       // one line said above its full pictures (optional)
        public PicImageAxes full_image_axes;  // the axes all full pictures are on (optional)
        public PicImageBox full_image_box;    // the fields giving an item's own extent on them (optional)
        public PicImageMix full_image_mix;    // a view made by adding grey views in colours (optional)
        // the same pictures in other states (after the glitch is removed, the removed pixels set to zero...): each a
        // suffix put after every view's name ("Q1" + "_cleaned"); the first is usually the pictures as they are, ""
        public PicImageState[] full_image_states;
        public PicPictureLayout picture_layout;   // the tiles are several views in a grid, each on its axes (optional)
        // another collection drawn under this one, in the same map frame (its folder): e.g. a labelled catalogue
        public string reference;
        public string reference_title;        // what that collection is called in a word ("Gravity Spy"): said once, as "catalogue"
    }

    /// <summary>mappings.json, beside dataset.json, written by the Picmap Writer (optional): the order and names
    /// of the viewer's Mapping list, the mappings hidden from it, and the maps the Writer made (their files in
    /// maps/, like the exporter's). Without it the list is every mapping of the dataset, in its order.</summary>
    [Serializable]
    public class PicMappings
    {
        public int n;
        public string[] order = new string[0];       // mapping keys, first to last
        public string[] titleKeys = new string[0];   // renamed mappings ...
        public string[] titles = new string[0];      // ... and their names
        public string[] hidden = new string[0];      // mappings removed from the list (their maps are the dataset's)
        public string[] groupFrom = new string[0];   // groups renamed: the name made from the maps' settings ...
        public string[] groupTo = new string[0];     // ... and the name shown
        public PicMap[] maps = new PicMap[0];        // maps made by the Writer
        public PicFeatureSpace[] features = new PicFeatureSpace[0];   // feature spaces the Writer added (files in features/)

        public void Tidy()
        {
            if (features == null) features = new PicFeatureSpace[0];
            if (order == null) order = new string[0];
            if (titleKeys == null) titleKeys = new string[0];
            if (titles == null) titles = new string[0];
            if (hidden == null) hidden = new string[0];
            if (groupFrom == null) groupFrom = new string[0];
            if (groupTo == null) groupTo = new string[0];
            if (maps == null) maps = new PicMap[0];
        }
    }

    [Serializable]
    public class PicLabels
    {
        public string dataset;
        public string[] choices;
        public int[] item;
        public int[] choice;
    }

    /// <summary>Reads a picmap data folder: a path on disk, StreamingAssets, or a web address.</summary>
    public class PicmapSource
    {
        public string root;

        public PicmapSource(string where)
        {
            root = where.Replace("\\", "/").TrimEnd('/');
            if (!root.Contains("://")) root = "file://" + (root.StartsWith("/") ? "" : "/") + root;
        }

        /// <summary>A folder on this machine: read at once, so it can be shown without pressing Play.</summary>
        public bool Local
        {
            get { return root.StartsWith("file://"); }
        }

        string LocalPath(string relative)
        {
            return root.Substring("file://".Length) + "/" + relative;
        }

        bool ReadLocal(string relative, out byte[] data, out string problem)
        {
            data = null; problem = null;
            try { data = File.ReadAllBytes(LocalPath(relative)); }
            catch (Exception e) { problem = relative + ": " + e.Message; }
            return data != null;
        }

        /// <summary>A folder of this machine's data, as a path; null for a web address.</summary>
        public string LocalFolder(string relative)
        {
            return Local ? LocalPath(relative) : null;
        }

        public string Url(string relative)
        {
            return root + "/" + relative;
        }

        static bool Failed(UnityWebRequest req)
        {
            return req.result != UnityWebRequest.Result.Success;
        }

        public IEnumerator Bytes(string relative, Action<byte[]> ok, Action<string> err)
        {
            if (Local)
            {
                byte[] data; string problem;
                if (ReadLocal(relative, out data, out problem)) ok(data);
                else if (err != null) err(problem);
                yield break;
            }
            using (UnityWebRequest req = UnityWebRequest.Get(Url(relative)))
            {
                yield return req.SendWebRequest();
                if (Failed(req)) { if (err != null) err(relative + ": " + req.error); }
                else ok(req.downloadHandler.data);
            }
        }

        public IEnumerator Json<T>(string relative, Action<T> ok, Action<string> err)
        {
            if (Local)
            {
                byte[] data; string problem;
                T read = default(T);
                if (ReadLocal(relative, out data, out problem))
                {
                    try { read = JsonUtility.FromJson<T>(System.Text.Encoding.UTF8.GetString(data)); }
                    catch (Exception e) { problem = relative + ": " + e.Message; }
                }
                if (problem != null) { if (err != null) err(problem); }
                else ok(read);
                yield break;
            }
            using (UnityWebRequest req = UnityWebRequest.Get(Url(relative)))
            {
                yield return req.SendWebRequest();
                if (Failed(req)) { if (err != null) err(relative + ": " + req.error); }
                else
                {
                    T value = default(T);
                    string problem = null;
                    try { value = JsonUtility.FromJson<T>(req.downloadHandler.text); }
                    catch (Exception e) { problem = relative + ": " + e.Message; }
                    if (problem != null) { if (err != null) err(problem); }
                    else ok(value);
                }
            }
        }

        /// <summary>A picture with mipmaps, readable (its pixels are averaged for "what the selection has in common").</summary>
        public IEnumerator Picture(string relative, Action<Texture2D> ok, Action<string> err)
        {
            byte[] data = null;
            string problem = null;
            yield return Bytes(relative, b => data = b, e => problem = e);
            if (data == null) { if (err != null) err(problem); yield break; }
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            tex.hideFlags = HideFlags.HideAndDontSave;
            if (!tex.LoadImage(data, false)) { if (err != null) err(relative + ": not a picture"); yield break; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            ok(tex);
        }

        public static float[] Floats(byte[] b)
        {
            float[] v = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
            return v;
        }

        public static int[] Ints(byte[] b)
        {
            int[] v = new int[b.Length / 4];
            Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
            return v;
        }

        public static Vector3[] Points(byte[] b)
        {
            float[] v = Floats(b);
            Vector3[] p = new Vector3[v.Length / 3];
            for (int i = 0; i < p.Length; i++) p[i] = new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2]);
            return p;
        }

        [Serializable] class IdList { public string[] ids; }

        /// <summary>The names ids.json holds (a JSON list of strings), or null.</summary>
        public static string[] ParseIds(string json)
        {
            try
            {
                IdList l = JsonUtility.FromJson<IdList>("{\"ids\":" + json + "}");
                return l != null ? l.ids : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The items' names (ids.json beside dataset.json: a list of strings, the pictures' paths), or null.</summary>
        public static string[] ReadIds(string localFolder)
        {
            string file = localFolder != null ? Path.Combine(localFolder, "ids.json") : null;
            if (file == null || !File.Exists(file)) return null;
            try
            {
                IdList l = JsonUtility.FromJson<IdList>("{\"ids\":" + File.ReadAllText(file) + "}");
                return l != null ? l.ids : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>A list of names as ids.json keeps them.</summary>
        public static string IdsJson(string[] ids)
        {
            System.Text.StringBuilder b = new System.Text.StringBuilder("[");
            for (int i = 0; i < ids.Length; i++)
            {
                if (i > 0) b.Append(", ");
                b.Append('"');
                foreach (char c in ids[i] ?? "")
                {
                    if (c == '"' || c == '\\') b.Append('\\').Append(c);
                    else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                    else b.Append(c);
                }
                b.Append('"');
            }
            return b.Append("]").ToString();
        }

        // -- labels: kept on this machine, one file per dataset ------------------

        public static string LabelPath(string folder)
        {
            return Path.Combine(Application.persistentDataPath, "picmap_labels_" + folder + ".json");
        }

        public static void SaveLabels(PicDataset ds, int[] label)
        {
            int n = 0;
            for (int i = 0; i < label.Length; i++) if (label[i] >= 0) n++;
            PicLabels l = new PicLabels();
            l.dataset = ds.folder;
            l.choices = ds.choices;
            l.item = new int[n];
            l.choice = new int[n];
            n = 0;
            for (int i = 0; i < label.Length; i++)
                if (label[i] >= 0) { l.item[n] = i; l.choice[n] = label[i]; n++; }
            string path = LabelPath(ds.folder);
            File.WriteAllText(path + ".tmp", JsonUtility.ToJson(l));
            if (File.Exists(path)) File.Delete(path);
            File.Move(path + ".tmp", path);
        }

        public static int[] LoadLabels(PicDataset ds)
        {
            int[] label = new int[ds.n];
            for (int i = 0; i < label.Length; i++) label[i] = -1;
            string path = LabelPath(ds.folder);
            if (!File.Exists(path)) return label;
            try
            {
                PicLabels l = JsonUtility.FromJson<PicLabels>(File.ReadAllText(path));
                for (int k = 0; k < l.item.Length; k++)
                {
                    // by name, so a changed list of choices does not shift old labels
                    int c = Array.IndexOf(ds.choices, l.choices[l.choice[k]]);
                    if (l.item[k] >= 0 && l.item[k] < ds.n && c >= 0) label[l.item[k]] = c;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("Picmap: could not read " + path + " (" + e.Message + ")");
            }
            return label;
        }
    }
}
