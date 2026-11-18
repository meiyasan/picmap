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
        public string type;          // "category" | "number"
        public bool log;
        public string[] categories;
        public float min;
        public float max;
        public string file;
    }

    [Serializable]
    public class PicMap
    {
        public string name;
        public string title;
        public string method;        // "umap" | "tsne" | "pca" | "shape"
        public int dims;
        public string settings;
        public string group;         // "" = a main map, "settings" = a variation of one
        public string file;
        public float quality;        // mean share of true neighbours kept; < 0: not measured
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
        public string default_map;
        public string default_color;
        public int n_pcs;
        public float[] pc_variance;
        public int k_neighbors;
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
            using (UnityWebRequest req = UnityWebRequest.Get(Url(relative)))
            {
                yield return req.SendWebRequest();
                if (Failed(req)) { if (err != null) err(relative + ": " + req.error); }
                else ok(req.downloadHandler.data);
            }
        }

        public IEnumerator Json<T>(string relative, Action<T> ok, Action<string> err)
        {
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
