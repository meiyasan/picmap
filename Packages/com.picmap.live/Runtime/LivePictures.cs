using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace Picmap.Live
{
    /// <summary>The server's pictures (a trigger's views, its strip, its overlay), fetched in the background -
    /// in the editor too - and kept in memory for a while; never written anywhere.</summary>
    public class LivePictures
    {
        const int Kept = 64;
        readonly Dictionary<string, Texture2D> got = new Dictionary<string, Texture2D>();
        readonly LinkedList<string> used = new LinkedList<string>();
        readonly Dictionary<string, UnityWebRequest> loading = new Dictionary<string, UnityWebRequest>();
        readonly Dictionary<string, string> failed = new Dictionary<string, string>();
        readonly HashSet<string> asked = new HashSet<string>();
        readonly ConcurrentQueue<KeyValuePair<string, byte[]>> arrived = new ConcurrentQueue<KeyValuePair<string, byte[]>>();
        /// <summary>How a picture is fetched by its key (a Redis GET): bytes, or null when there is none. Unset: the key is a URL.</summary>
        public Func<string, Action<byte[]>, bool> fetch;

        /// <summary>The picture at url once it is here, else null (asked for the first time, it is fetched);
        /// `state` says "loading" or what went wrong.</summary>
        public Texture2D Get(string url, out string state)
        {
            state = "";
            if (string.IsNullOrEmpty(url)) { state = "none"; return null; }
            if (got.TryGetValue(url, out Texture2D t) && t != null) { used.Remove(url); used.AddLast(url); return t; }
            if (failed.TryGetValue(url, out state)) return null;
            state = "loading";
            if (fetch != null)
            {
                if (asked.Add(url)) fetch(url, b => arrived.Enqueue(new KeyValuePair<string, byte[]>(url, b)));
            }
            else if (!loading.ContainsKey(url))
            {
                UnityWebRequest r = UnityWebRequest.Get(url);
                r.SendWebRequest();
                loading[url] = r;
            }
            return null;
        }

        // a picture's bytes into a texture, kept; or why there is none
        void Took(string url, byte[] data, string problem)
        {
            if (data == null) { failed[url] = problem ?? "failed"; return; }
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            if (!t.LoadImage(data, false)) { UnityEngine.Object.DestroyImmediate(t); failed[url] = "not a picture"; return; }
            got[url] = t;
            used.AddLast(url);
            while (used.Count > Kept)
            {
                string old = used.First.Value;
                used.RemoveFirst();
                if (got.TryGetValue(old, out Texture2D o) && o != null) UnityEngine.Object.DestroyImmediate(o);
                got.Remove(old);
            }
        }

        /// <summary>The pictures that came in; true when there were any (the panels redraw).</summary>
        public bool Poll()
        {
            bool any = false;
            while (arrived.TryDequeue(out KeyValuePair<string, byte[]> a)) { asked.Remove(a.Key); Took(a.Key, a.Value, "not there"); any = true; }
            if (loading.Count == 0) return any;
            List<string> done = null;
            foreach (var p in loading) if (p.Value.isDone) (done ??= new List<string>()).Add(p.Key);
            if (done == null) return any;
            foreach (string url in done)
            {
                UnityWebRequest r = loading[url];
                loading.Remove(url);
                Took(url, r.result == UnityWebRequest.Result.Success ? r.downloadHandler.data : null, r.error);
                r.Dispose();
            }
            return true;
        }

        /// <summary>A heat map as an overlay: see-through where it is cold. Made once per picture.</summary>
        public Texture2D Heat(string url, out string state)
        {
            Texture2D src = Get(url, out state);
            if (src == null) return null;
            string key = url + "#heat";
            if (got.TryGetValue(key, out Texture2D h) && h != null) return h;
            Color32[] p = src.GetPixels32();
            for (int i = 0; i < p.Length; i++) p[i].a = (byte)Mathf.Clamp(Mathf.Max(p[i].r, p[i].g) * 1.4f - 40f, 0f, 255f);    // the heat is in red, then yellow
            h = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            h.SetPixels32(p);
            h.Apply(false, true);
            got[key] = h;
            used.AddLast(key);
            return h;
        }

        public void Retry() { failed.Clear(); asked.Clear(); }

        public void Clear()
        {
            foreach (var r in loading.Values) { r.Abort(); r.Dispose(); }
            loading.Clear();
            foreach (var t in got.Values) if (t != null) UnityEngine.Object.DestroyImmediate(t);
            got.Clear();
            asked.Clear();
            while (arrived.TryDequeue(out _)) { }
            used.Clear();
            failed.Clear();
        }
    }
}
