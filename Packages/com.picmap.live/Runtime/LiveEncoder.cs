using System;
using System.Collections.Generic;
using System.IO;
using Unity.InferenceEngine;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// A glitch placed here, from its strip, without the producer: the reference collection's encoder
    /// (`encoder.sentis`, made once from its `encoder.onnx`) gives the strip's 50 principal components; its
    /// 10 nearest reference glitches in them give its place (the mean of theirs on the map), its cluster (theirs
    /// when 6 of 10 agree) and its novelty (the 10th one's distance over `d10_median`), as `encoder.json` says.
    /// The producer places its own triggers otherwise (in 62-D); this is for strips without a place: an
    /// archive, a test set, pictures of one's own.
    /// </summary>
    public class LiveEncoder : IDisposable
    {
        public const int Size = 128, Views = 4, Components = 50;

        Model model;
        Worker worker;
        float[] refPcs;              // n x 50, the reference glitches' components, collection order
        int n, k = 10, agree = 6;
        float d10Median = 1f;

        public string Problem { get; private set; } = "";
        public bool Ready { get { return worker != null && refPcs != null; } }
        public int Count { get { return n; } }

        /// <summary>The encoder made for Unity, beside the collection's encoder.onnx.</summary>
        public static string ModelPath(string folder) { return Path.Combine(folder, "encoder.sentis"); }
        public static bool HasOnnx(string folder) { return File.Exists(Path.Combine(folder, "encoder.onnx")); }

        public LiveEncoder(string folder, BackendType backend = BackendType.CPU)
        {
            try
            {
                string recipe = Path.Combine(folder, "encoder.json");
                if (File.Exists(recipe))
                {
                    Dictionary<string, object> r = LiveJson.Parse(File.ReadAllText(recipe)) as Dictionary<string, object>;
                    Dictionary<string, object> place = r.Obj("placement");
                    k = (int)place.Num("k", 10);
                    d10Median = (float)place.Num("d10_median", 1);
                    agree = Mathf.CeilToInt(k * 0.6f);              // "theirs when >= 6 of k agree"
                }
                string pcsFile = Path.Combine(folder, "features_pcs50.bytes");
                if (!File.Exists(pcsFile)) { Problem = "no features_pcs50.bytes in " + folder; return; }
                byte[] b = File.ReadAllBytes(pcsFile);
                refPcs = new float[b.Length / 4];
                Buffer.BlockCopy(b, 0, refPcs, 0, refPcs.Length * 4);
                n = refPcs.Length / Components;
                string sentis = ModelPath(folder);
                if (!File.Exists(sentis)) { Problem = HasOnnx(folder) ? "the encoder is not made for Unity yet (Prepare the encoder)" : "this collection has no encoder"; return; }
                model = ModelLoader.Load(sentis);
                worker = new Worker(model, backend);
            }
            catch (Exception e) { Problem = e.Message; Dispose(); }
        }

        public void Dispose()
        {
            if (worker != null) { worker.Dispose(); worker = null; }
            model = null;
        }

        /// <summary>A strip PNG's bytes as a texture with its pixels as stored (no colour conversion, no mipmaps).</summary>
        public static Texture2D ReadStrip(byte[] png)
        {
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            if (!t.LoadImage(png, false)) { UnityEngine.Object.DestroyImmediate(t); return null; }
            return t;
        }

        /// <summary>A strip's 50 components: the four 128 x 128 views (0.5, 1, 2, 4 s, left to right), R, G, B each,
        /// pixel / 255, view-major, row 0 the top of the picture (the highest frequency). Null when it cannot.</summary>
        public float[] Encode(Texture2D strip)
        {
            if (!Ready) return null;
            if (strip == null || strip.width != Views * Size || strip.height != Size) { Problem = "a strip is " + Views * Size + " x " + Size + " pixels"; return null; }
            Color32[] px = strip.GetPixels32();                 // bottom row first: turned so row 0 is the top
            float[] x = new float[Views * 3 * Size * Size];
            for (int v = 0; v < Views; v++)
                for (int y = 0; y < Size; y++)
                {
                    int src = (Size - 1 - y) * Views * Size + v * Size;
                    for (int c = 0; c < Size; c++)
                    {
                        Color32 p = px[src + c];
                        int at = y * Size + c;
                        x[((v * 3 + 0) * Size) * Size + at] = p.r / 255f;
                        x[((v * 3 + 1) * Size) * Size + at] = p.g / 255f;
                        x[((v * 3 + 2) * Size) * Size + at] = p.b / 255f;
                    }
                }
            using (Tensor<float> input = new Tensor<float>(new TensorShape(1, Views * 3, Size, Size), x))
            {
                worker.Schedule(input);
                Tensor<float> output = worker.PeekOutput("pcs") as Tensor<float>;
                if (output == null) { Problem = "the encoder gives no `pcs`"; return null; }
                return output.DownloadToArray();
            }
        }

        /// <summary>Where a glitch goes, and what its neighbours say.</summary>
        public struct Placement
        {
            public Vector3 at;
            public int cluster;          // the neighbours' when enough agree, else -1
            public float novelty;        // the k-th neighbour's distance over the reference median: ~1 ordinary
            public int[] neighbours;     // collection indices, nearest first
            public float[] distances;
        }

        /// <summary>The k nearest reference glitches to `pcs` (leaving out the first `skip`: a reference glitch's
        /// own), and the place, cluster and novelty they give. `positions`: the map's reference positions now;
        /// `clusters`: each reference glitch's cluster id (-1 none).</summary>
        public Placement Place(float[] pcs, Vector3[] positions, int[] clusters, int skip = 0)
        {
            int want = k + skip;
            int[] best = new int[want];
            float[] bestD = new float[want];
            for (int j = 0; j < want; j++) { best[j] = -1; bestD[j] = float.MaxValue; }
            for (int i = 0; i < n; i++)
            {
                float d = 0f;
                int o = i * Components;
                for (int c = 0; c < Components; c++) { float t = refPcs[o + c] - pcs[c]; d += t * t; }
                if (d >= bestD[want - 1]) continue;
                int at = want - 1;
                while (at > 0 && bestD[at - 1] > d) { bestD[at] = bestD[at - 1]; best[at] = best[at - 1]; at--; }
                bestD[at] = d; best[at] = i;
            }
            Placement p = new Placement { neighbours = new int[k], distances = new float[k], cluster = -1 };
            Dictionary<int, int> votes = new Dictionary<int, int>();
            Vector3 sum = Vector3.zero;
            int placed = 0;
            for (int j = 0; j < k; j++)
            {
                int i = best[j + skip];
                p.neighbours[j] = i;
                p.distances[j] = Mathf.Sqrt(bestD[j + skip]);
                if (i < 0) continue;
                if (positions != null && i < positions.Length) { sum += positions[i]; placed++; }
                int c = clusters != null && i < clusters.Length ? clusters[i] : -1;
                if (c >= 0) votes[c] = votes.TryGetValue(c, out int v) ? v + 1 : 1;
            }
            p.at = placed > 0 ? sum / placed : Vector3.zero;
            foreach (var kv in votes) if (kv.Value >= agree) p.cluster = kv.Key;
            p.novelty = d10Median > 0f ? p.distances[k - 1] / d10Median : 0f;
            return p;
        }
    }
}
