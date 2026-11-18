using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Computes a map here, from the items' own values (their pixels): PCA, or UMAP in 2-D or 3-D.
    /// It works on a background thread and hands out the positions as they move, so the map
    /// is seen forming. No Unity object is touched from that thread.
    ///
    /// t-SNE as in van der Maaten and Hinton (2008), with the Barnes-Hut approximation of van der
    /// Maaten (2014): exact nearest neighbours (three times the perplexity), a tree of the map rebuilt at
    /// each step for the push between far items. Written here from the papers.
    ///
    /// UMAP as in McInnes, Healy, Melville (2018): the values are first reduced to their 32
    /// main components, each item's exact nearest neighbours are found there, their distances
    /// become a weighted graph, and the layout is optimised from the PCA positions.
    /// </summary>
    public class PicmapCompute
    {
        public readonly string method;       // "pca" | "umap" | "tsne" (then `neighbours` is the perplexity)
        public readonly int dims, neighbours;
        public readonly float minDistance;
        public volatile string stage = "starting";
        public volatile float progress;
        public volatile bool done, cancel;
        public volatile string error;
        public float seconds;
        public float[] variance;             // share of the variance on each axis (PCA)

        const int Reduced = 32;
        readonly float[] X;
        readonly int n, d;
        readonly object gate = new object();
        Vector3[] latest;
        int version;

        /// <summary>The values come in parts of equal width laid side by side (a picture's three colour planes): each
        /// part has its own weight in the map. No parts given: the values are one thing.</summary>
        public float[] partWeights;
        public string[] partNames;

        /// <summary>UMAP: how hard random other items push each item away (umap-learn's repulsion_strength, its
        /// gamma): 1 as umap-learn; more spreads the clusters apart, less lets them pack.</summary>
        public float repulsion = 1f;

        public PicmapCompute(float[] features, int n, int d, string method, int dims, int neighbours, float minDistance)
        {
            X = features; this.n = n; this.d = d;
            this.method = method;
            this.dims = Mathf.Clamp(dims, 2, 3);
            this.neighbours = Mathf.Clamp(neighbours, 2, Mathf.Min(200, n - 1));
            this.minDistance = Mathf.Clamp(minDistance, 0f, 0.99f);
        }

        public void Start()
        {
            Task.Run(() =>
            {
                Stopwatch watch = Stopwatch.StartNew();
                try { Work(); }
                catch (OperationCanceledException) { }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
                seconds = (float)watch.Elapsed.TotalSeconds;
                done = true;
            });
        }

        /// <summary>Copies the newest positions into `into` if there are any since `seen`.</summary>
        public bool Take(ref int seen, Vector3[] into)
        {
            lock (gate)
            {
                if (latest == null || version == seen) return false;
                Array.Copy(latest, into, Math.Min(latest.Length, into.Length));
                seen = version;
                return true;
            }
        }

        void Check()
        {
            if (cancel) throw new OperationCanceledException();
        }

        /// <summary>Centred, and scaled as the stored maps are: the furthest item at 1.</summary>
        void Publish(float[] Y, int cols, int stride)
        {
            double[] mean = new double[3];
            for (int i = 0; i < n; i++)
                for (int c = 0; c < cols; c++) mean[c] += Y[i * stride + c];
            for (int c = 0; c < cols; c++) mean[c] /= n;
            double far = 1e-12;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < cols; c++) far = Math.Max(far, Math.Abs(Y[i * stride + c] - mean[c]));
            Vector3[] p = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                float x = (float)((Y[i * stride] - mean[0]) / far), y = (float)((Y[i * stride + 1] - mean[1]) / far);
                float z = cols > 2 ? (float)((Y[i * stride + 2] - mean[2]) / far) : 0f;
                p[i] = new Vector3(x, y, z);
            }
            lock (gate) { latest = p; version++; }
        }

        void Work()
        {
            if (method == "pca")
            {
                int kp = Math.Min(dims, d);
                float[] all = Components(0, d, kp);          // n x kp, over every value
                Check();
                Publish(all, Math.Min(dims, kp), kp);
                progress = 1f;
                return;
            }
            if (method == "tsne") { Tsne(); return; }
            // UMAP. Each part of the values (each colour plane) is treated as a view of its own: its main
            // components, its exact nearest neighbours, its weighted graph. The graphs are then mixed by the
            // parts' weights into one, which is laid out. One part (or no parts): plain UMAP.
            int parts = partWeights != null && partWeights.Length > 1 && d % partWeights.Length == 0 ? partWeights.Length : 1;
            int width = d / parts;
            double total = 0;
            for (int q = 0; q < parts; q++) total += parts == 1 ? 1 : Math.Max(0f, partWeights[q]);
            if (total <= 0) throw new InvalidOperationException("every part has weight 0");
            Dictionary<long, float> mixed = new Dictionary<long, float>(n * neighbours * 2);
            float[] start = null;
            int startK = 0;
            double startWeight = -1;
            for (int q = 0; q < parts; q++)
            {
                double share = (parts == 1 ? 1 : Math.Max(0f, partWeights[q])) / total;
                if (share <= 0) continue;
                part = parts == 1 ? "" : (partNames != null && q < partNames.Length ? partNames[q] : "part " + (q + 1)) + ": ";
                int k = Math.Min(Reduced, width);
                float[] P = Components(q * width, width, k);
                Check();
                if (share > startWeight) { start = P; startK = k; startWeight = share; Publish(P, Math.Min(dims, k), k); }
                int[] nnIdx; float[] nnDist;
                Neighbours(P, k, out nnIdx, out nnDist);
                Check();
                stage = part + "building the graph";
                foreach (KeyValuePair<long, float> e in Directed(nnIdx, nnDist))
                {
                    float had;
                    mixed.TryGetValue(e.Key, out had);
                    mixed[e.Key] = had + (float)(share * e.Value);
                }
                Check();
            }
            part = "";
            int[] head, tail; float[] weight;
            Join(mixed, out head, out tail, out weight);
            Layout(start, startK, head, tail, weight);
        }

        string part = "";

        // -- t-SNE ------------------------------------------------------------------------------------------
        sealed class TsneLocal
        {
            public readonly int[] stack = new int[1024];
            public readonly double[] f = new double[3];
            public double q;
        }

        /// <summary>The map as a tree of square (cubic) cells, each knowing how many items it holds and where their
        /// middle is: a far cell then pushes an item as one body (Barnes and Hut).</summary>
        sealed class Cells
        {
            readonly int D, C;
            float[] centre, half, com;
            int[] count, child, point;                   // point: the one item of a leaf; -2: several at one place
            bool[] inner;
            int nodes, cap;

            public Cells(int D, int n)
            {
                this.D = D; C = 1 << D; cap = 4 * n + 64;
                centre = new float[cap * D]; half = new float[cap]; com = new float[cap * D];
                count = new int[cap]; child = new int[cap * C]; point = new int[cap]; inner = new bool[cap];
            }

            int New(float h)
            {
                if (nodes == cap)
                {
                    cap *= 2;
                    Array.Resize(ref centre, cap * D); Array.Resize(ref half, cap); Array.Resize(ref com, cap * D);
                    Array.Resize(ref count, cap); Array.Resize(ref child, cap * C); Array.Resize(ref point, cap); Array.Resize(ref inner, cap);
                }
                int k = nodes++;
                half[k] = h; count[k] = 0; point[k] = -1; inner[k] = false;
                for (int c = 0; c < D; c++) com[k * D + c] = 0f;
                for (int c = 0; c < C; c++) child[k * C + c] = -1;
                return k;
            }

            int Child(int node, int i, float[] Y)
            {
                int which = 0;
                for (int c = 0; c < D; c++) if (Y[i * D + c] > centre[node * D + c]) which |= 1 << c;
                int k = child[node * C + which];
                if (k >= 0) return k;
                float h = half[node] / 2f;
                k = New(h);
                for (int c = 0; c < D; c++) centre[k * D + c] = centre[node * D + c] + ((which >> c & 1) == 1 ? h : -h);
                child[node * C + which] = k;
                return k;
            }

            public void Build(float[] Y, int n)
            {
                nodes = 0;
                float big = 0f;
                float[] lo = new float[D], hi = new float[D];
                for (int c = 0; c < D; c++) { lo[c] = float.MaxValue; hi[c] = float.MinValue; }
                for (int i = 0; i < n; i++)
                    for (int c = 0; c < D; c++) { float v = Y[i * D + c]; if (v < lo[c]) lo[c] = v; if (v > hi[c]) hi[c] = v; }
                for (int c = 0; c < D; c++) big = Math.Max(big, hi[c] - lo[c]);
                int root = New(big / 2f * 1.0001f + 1e-12f);
                for (int c = 0; c < D; c++) centre[root * D + c] = (lo[c] + hi[c]) / 2f;
                float smallest = half[root] * 1e-6f;
                for (int i = 0; i < n; i++)
                {
                    int node = root;
                    while (true)
                    {
                        count[node]++;
                        for (int c = 0; c < D; c++) com[node * D + c] += Y[i * D + c];
                        if (count[node] == 1) { point[node] = i; break; }             // was empty: now a leaf with this item
                        if (!inner[node])
                        {
                            if (half[node] <= smallest) { point[node] = -2; break; }  // too small to cut: items at one place
                            int old = point[node];
                            inner[node] = true; point[node] = -1;
                            int oc = Child(node, old, Y);
                            count[oc] = 1; point[oc] = old;
                            for (int c = 0; c < D; c++) com[oc * D + c] = Y[old * D + c];
                        }
                        node = Child(node, i, Y);
                    }
                }
                for (int k = 0; k < nodes; k++)
                    if (count[k] > 1) for (int c = 0; c < D; c++) com[k * D + c] /= count[k];
            }

            /// <summary>The push on item i from all the others: f gets the sum of N q^2 (y_i - y_cell), sumQ the sum of N q.</summary>
            public void Push(float[] Y, int i, TsneLocal loc, float theta2)
            {
                int[] stack = loc.stack;
                int sp = 0;
                stack[sp++] = 0;
                double d0 = 0, d1 = 0, d2c = 0;
                while (sp > 0)
                {
                    int node = stack[--sp];
                    int cnt = count[node];
                    if (cnt == 0) continue;
                    bool leaf = !inner[node];
                    if (leaf && point[node] == i) continue;
                    d0 = Y[i * D] - com[node * D]; d1 = Y[i * D + 1] - com[node * D + 1];
                    double dd = d0 * d0 + d1 * d1;
                    if (D == 3) { d2c = Y[i * D + 2] - com[node * D + 2]; dd += d2c * d2c; }
                    float w = 2f * half[node];
                    if (leaf || w * w < theta2 * dd)
                    {
                        double q = 1.0 / (1.0 + dd), m = cnt * q;
                        loc.q += m;
                        m *= q;
                        loc.f[0] += m * d0; loc.f[1] += m * d1;
                        if (D == 3) loc.f[2] += m * d2c;
                    }
                    else
                    {
                        int at = node * C;
                        for (int c = 0; c < C; c++) { int k = child[at + c]; if (k >= 0 && sp < stack.Length) stack[sp++] = k; }
                    }
                }
            }
        }

        void Tsne()
        {
            int parts = partWeights != null && partWeights.Length > 1 && d % partWeights.Length == 0 ? partWeights.Length : 1;
            int width = d / parts;
            double total = 0;
            for (int q = 0; q < parts; q++) total += parts == 1 ? 1 : Math.Max(0f, partWeights[q]);
            if (total <= 0) throw new InvalidOperationException("every part has weight 0");
            float perplexity = Math.Min(neighbours, (n - 1) / 3f);
            int kn = Math.Min(n - 1, Math.Max(3, (int)(3 * perplexity)));
            double logU = Math.Log(perplexity);

            // 1. per part: main components, exact neighbours, and how likely each neighbour is for its item
            //    (a bell curve whose width gives the item the perplexity asked for); the parts mixed by their weights
            List<int[]> partIdx = new List<int[]>();
            List<float[]> partP = new List<float[]>();
            float[] start = null;
            int startK = 0;
            double startWeight = -1;
            for (int q = 0; q < parts; q++)
            {
                double share = (parts == 1 ? 1 : Math.Max(0f, partWeights[q])) / total;
                if (share <= 0) continue;
                part = parts == 1 ? "" : (partNames != null && q < partNames.Length ? partNames[q] : "part " + (q + 1)) + ": ";
                int k = Math.Min(Reduced, width);
                float[] P = Components(q * width, width, k);
                Check();
                if (share > startWeight) { start = P; startK = k; startWeight = share; Publish(P, Math.Min(dims, k), k); }
                int[] idx; float[] dist;
                Neighbours(P, k, kn, out idx, out dist);
                Check();
                stage = part + "likelihoods";
                float[] cond = dist;                         // written over the distances, row by row
                Parallel.For(0, n, i =>
                {
                    int o = i * kn;
                    double[] d2 = new double[kn];
                    double least = double.MaxValue;
                    for (int j = 0; j < kn; j++) { d2[j] = (double)dist[o + j] * dist[o + j]; if (d2[j] < least) least = d2[j]; }
                    double beta = 1, lo = 0, hi = double.MaxValue, sum = 1;
                    for (int it = 0; it < 100; it++)
                    {
                        sum = 0;
                        double sumDP = 0;
                        for (int j = 0; j < kn; j++) { double g = d2[j] - least, pj = Math.Exp(-beta * g); sum += pj; sumDP += g * pj; }
                        double diff = Math.Log(sum) + beta * sumDP / sum - logU;
                        if (Math.Abs(diff) < 1e-5) break;
                        if (diff > 0) { lo = beta; beta = hi == double.MaxValue ? beta * 2 : (beta + hi) / 2; }
                        else { hi = beta; beta = (beta + lo) / 2; }
                    }
                    for (int j = 0; j < kn; j++) cond[o + j] = (float)(share * Math.Exp(-beta * (d2[j] - least)) / sum);
                });
                partIdx.Add(idx); partP.Add(cond);
                Check();
            }
            part = "";

            // 2. one table for all: p(i, j) = (p(j given i) + p(i given j)) / 2n, kept row by row
            stage = "joining";
            int used = partIdx.Count, per = used * kn;
            int[] aCol = new int[n * per];
            float[] aVal = new float[n * per];
            int[] aCount = new int[n];
            Parallel.For(0, n, i =>
            {
                int[] cols = new int[per];
                float[] vals = new float[per];
                for (int u = 0; u < used; u++) { Array.Copy(partIdx[u], i * kn, cols, u * kn, kn); Array.Copy(partP[u], i * kn, vals, u * kn, kn); }
                Array.Sort(cols, vals);
                int m = 0, o = i * per;
                for (int j = 0; j < per; j++)
                {
                    if (m > 0 && aCol[o + m - 1] == cols[j]) aVal[o + m - 1] += vals[j];
                    else { aCol[o + m] = cols[j]; aVal[o + m] = vals[j]; m++; }
                }
                aCount[i] = m;
            });
            partIdx.Clear(); partP.Clear();
            Check();
            int[] ptr = new int[n + 1];
            for (int i = 0; i < n; i++)
            {
                ptr[i + 1] += aCount[i];
                for (int j = 0; j < aCount[i]; j++) ptr[aCol[i * per + j] + 1]++;
            }
            for (int i = 0; i < n; i++) ptr[i + 1] += ptr[i];
            int[] col = new int[ptr[n]];
            float[] val = new float[ptr[n]];
            int[] fill = new int[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < aCount[i]; j++)
                {
                    int to = aCol[i * per + j];
                    float v = aVal[i * per + j];
                    col[ptr[i] + fill[i]] = to; val[ptr[i] + fill[i]++] = v;
                    col[ptr[to] + fill[to]] = i; val[ptr[to] + fill[to]++] = v;
                }
            aCol = null; aVal = null;
            int[] rowEnd = new int[n];
            float scaleP = 1f / (2f * n);
            Parallel.For(0, n, i =>
            {
                int a = ptr[i], len = ptr[i + 1] - a;
                Array.Sort(col, val, a, len);
                int m = a;
                for (int j = a; j < a + len; j++)
                {
                    if (m > a && col[m - 1] == col[j]) val[m - 1] += val[j] * scaleP;
                    else { col[m] = col[j]; val[m] = val[j] * scaleP; m++; }
                }
                rowEnd[i] = m;
            });
            Check();

            // 3. the layout: neighbours pull, every other item pushes (far ones as cells), by gradient steps
            stage = "t-SNE: laying out";
            progress = 0f;
            int D = dims;
            float[] Y = new float[n * D];
            double spread = 0;
            for (int i = 0; i < n; i++) spread += (double)start[i * startK] * start[i * startK];
            float toSmall = (float)(1e-4 / Math.Max(1e-12, Math.Sqrt(spread / n)));       // starts from the main components, tiny
            for (int i = 0; i < n; i++)
                for (int c = 0; c < D; c++) Y[i * D + c] = c < startK ? start[i * startK + c] * toSmall : 0f;
            double[] pull = new double[n * D], push = new double[n * D], step = new double[n * D];
            float[] gain = new float[n * D];
            for (int g = 0; g < gain.Length; g++) gain[g] = 1f;
            const int Early = 250, Steps = 750;
            const float Theta2 = 0.25f;                      // a cell counts as one body when it looks under 0.5 wide
            double rate = Math.Max(n / 12.0 / 4.0, 50.0);
            Cells cells = new Cells(D, n);
            object sumGate = new object();
            Stopwatch shown = Stopwatch.StartNew();
            for (int it = 0; it < Steps; it++)
            {
                Check();
                double exaggerate = it < Early ? 12.0 : 1.0, momentum = it < Early ? 0.5 : 0.8;
                cells.Build(Y, n);
                double sumQ = 0;
                Parallel.For(0, n, () => new TsneLocal(), (i, state, loc) =>
                {
                    double a0 = 0, a1 = 0, a2 = 0;
                    int o = i * D;
                    for (int e = ptr[i]; e < rowEnd[i]; e++)
                    {
                        int j = col[e] * D;
                        double t0 = Y[o] - Y[j], t1 = Y[o + 1] - Y[j + 1], t2 = D == 3 ? Y[o + 2] - Y[j + 2] : 0.0;
                        double w = val[e] / (1.0 + t0 * t0 + t1 * t1 + t2 * t2);
                        a0 += w * t0; a1 += w * t1; a2 += w * t2;
                    }
                    pull[o] = a0; pull[o + 1] = a1;
                    if (D == 3) pull[o + 2] = a2;
                    loc.f[0] = loc.f[1] = loc.f[2] = 0;
                    double before = loc.q;
                    cells.Push(Y, i, loc, Theta2);
                    push[o] = loc.f[0]; push[o + 1] = loc.f[1];
                    if (D == 3) push[o + 2] = loc.f[2];
                    return loc;
                }, loc => { lock (sumGate) sumQ += loc.q; });
                if (sumQ <= 0) sumQ = 1e-12;
                double[] mean = new double[D];
                for (int g = 0; g < n * D; g++)
                {
                    double grad = 4.0 * (exaggerate * pull[g] - push[g] / sumQ);
                    gain[g] = (grad > 0) != (step[g] > 0) ? gain[g] + 0.2f : Math.Max(0.01f, gain[g] * 0.8f);
                    step[g] = momentum * step[g] - rate * gain[g] * grad;
                    Y[g] += (float)step[g];
                    mean[g % D] += Y[g];
                }
                for (int c = 0; c < D; c++) mean[c] /= n;
                for (int g = 0; g < n * D; g++) Y[g] -= (float)mean[g % D];
                progress = (float)(it + 1) / Steps;
                if (shown.ElapsedMilliseconds > 150 || it == Steps - 1) { Publish(Y, D, D); shown.Restart(); }
            }
        }

        // -- PCA: covariance, then its leading eigenvectors by subspace iteration ---------------------
        float[] Components(int off, int wd, int k)
        {
            stage = part + "main components";
            double[] mean = new double[wd];
            for (int i = 0; i < n; i++)
            {
                int o = i * d + off;
                for (int a = 0; a < wd; a++) mean[a] += X[o + a];
            }
            for (int a = 0; a < wd; a++) mean[a] /= n;

            double[] C = new double[wd * wd];
            int rows = 0;
            Parallel.For(0, n, () => new double[wd * wd], (i, state, loc) =>
            {
                if (cancel) { state.Stop(); return loc; }
                int o = i * d + off;
                for (int a = 0; a < wd; a++)
                {
                    float xa = X[o + a];
                    if (xa == 0f) continue;                // pictures are mostly background
                    int r = a * wd;
                    for (int b = a; b < wd; b++) loc[r + b] += xa * X[o + b];
                }
                int seen = Interlocked.Increment(ref rows);
                if ((seen & 255) == 0) progress = 0.5f * seen / n;
                return loc;
            }, loc => { lock (C) { for (int q = 0; q < C.Length; q++) C[q] += loc[q]; } });
            Check();
            double trace = 0;
            for (int a = 0; a < wd; a++)
            {
                for (int b = a; b < wd; b++)
                {
                    double v = (C[a * wd + b] - n * mean[a] * mean[b]) / Math.Max(1, n - 1);
                    C[a * wd + b] = v; C[b * wd + a] = v;
                }
                trace += C[a * wd + a];
            }

            System.Random rnd = new System.Random(42);
            double[] Q = new double[wd * k], Z = new double[wd * k];
            for (int q = 0; q < Q.Length; q++) Q[q] = rnd.NextDouble() - 0.5;
            Orthonormalise(Q, k);
            int rounds = wd <= k ? 1 : 30;
            for (int it = 0; it < rounds; it++)
            {
                Check();
                Parallel.For(0, wd, a =>
                {
                    for (int c = 0; c < k; c++)
                    {
                        double s = 0;
                        for (int b = 0; b < wd; b++) s += C[a * wd + b] * Q[b * k + c];
                        Z[a * k + c] = s;
                    }
                });
                double[] t = Q; Q = Z; Z = t;
                Orthonormalise(Q, k);
                progress = 0.5f + 0.4f * (it + 1) / rounds;
            }
            // within the subspace: the true axes, the widest first
            double[] CQ = new double[wd * k];
            Parallel.For(0, wd, a =>
            {
                for (int c = 0; c < k; c++)
                {
                    double s = 0;
                    for (int b = 0; b < wd; b++) s += C[a * wd + b] * Q[b * k + c];
                    CQ[a * k + c] = s;
                }
            });
            double[] B = new double[k * k];
            for (int c = 0; c < k; c++)
                for (int e = 0; e < k; e++)
                {
                    double s = 0;
                    for (int a = 0; a < wd; a++) s += Q[a * k + c] * CQ[a * k + e];
                    B[c * k + e] = s;
                }
            double[] vec, val;
            Jacobi(B, k, out vec, out val);
            int[] order = new int[k];
            for (int c = 0; c < k; c++) order[c] = c;
            Array.Sort(order, (p, q) => val[q].CompareTo(val[p]));
            double[] V = new double[wd * k];
            variance = new float[k];
            for (int c = 0; c < k; c++)
            {
                int from = order[c];
                variance[c] = trace > 0 ? (float)(val[from] / trace) : 0f;
                for (int a = 0; a < wd; a++)
                {
                    double s = 0;
                    for (int e = 0; e < k; e++) s += Q[a * k + e] * vec[e * k + from];
                    V[a * k + c] = s;
                }
            }
            double[] shift = new double[k];
            for (int c = 0; c < k; c++)
                for (int a = 0; a < wd; a++) shift[c] += mean[a] * V[a * k + c];

            float[] P = new float[n * k];
            Parallel.For(0, n, i =>
            {
                int o = i * d + off;
                double[] acc = new double[k];
                for (int a = 0; a < wd; a++)
                {
                    float xa = X[o + a];
                    if (xa == 0f) continue;
                    int r = a * k;
                    for (int c = 0; c < k; c++) acc[c] += xa * V[r + c];
                }
                for (int c = 0; c < k; c++) P[i * k + c] = (float)(acc[c] - shift[c]);
            });
            progress = 1f;
            return P;
        }

        static void Orthonormalise(double[] Q, int k)
        {
            int d = Q.Length / k;
            for (int c = 0; c < k; c++)
            {
                for (int e = 0; e < c; e++)
                {
                    double dot = 0;
                    for (int a = 0; a < d; a++) dot += Q[a * k + c] * Q[a * k + e];
                    for (int a = 0; a < d; a++) Q[a * k + c] -= dot * Q[a * k + e];
                }
                double len = 0;
                for (int a = 0; a < d; a++) len += Q[a * k + c] * Q[a * k + c];
                len = Math.Sqrt(len);
                if (len < 1e-12) { for (int a = 0; a < d; a++) Q[a * k + c] = a == c % d ? 1 : 0; continue; }
                for (int a = 0; a < d; a++) Q[a * k + c] /= len;
            }
        }

        /// <summary>Eigenvectors (columns of vec) and eigenvalues of a small symmetric matrix.</summary>
        static void Jacobi(double[] A, int k, out double[] vec, out double[] val)
        {
            vec = new double[k * k];
            for (int c = 0; c < k; c++) vec[c * k + c] = 1;
            for (int sweep = 0; sweep < 60; sweep++)
            {
                double off = 0;
                for (int p = 0; p < k; p++) for (int q = p + 1; q < k; q++) off += A[p * k + q] * A[p * k + q];
                if (off < 1e-22) break;
                for (int p = 0; p < k; p++)
                    for (int q = p + 1; q < k; q++)
                    {
                        double apq = A[p * k + q];
                        if (Math.Abs(apq) < 1e-300) continue;
                        double theta = (A[q * k + q] - A[p * k + p]) / (2 * apq);
                        double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        if (theta == 0) t = 1;
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int r = 0; r < k; r++)
                        {
                            double arp = A[r * k + p], arq = A[r * k + q];
                            A[r * k + p] = c * arp - s * arq; A[r * k + q] = s * arp + c * arq;
                        }
                        for (int r = 0; r < k; r++)
                        {
                            double apr = A[p * k + r], aqr = A[q * k + r];
                            A[p * k + r] = c * apr - s * aqr; A[q * k + r] = s * apr + c * aqr;
                        }
                        for (int r = 0; r < k; r++)
                        {
                            double vrp = vec[r * k + p], vrq = vec[r * k + q];
                            vec[r * k + p] = c * vrp - s * vrq; vec[r * k + q] = s * vrp + c * vrq;
                        }
                    }
            }
            val = new double[k];
            for (int c = 0; c < k; c++) val[c] = A[c * k + c];
        }

        // -- nearest neighbours: every pair, on all cores ------------------------------------------------
        void Neighbours(float[] P, int k, out int[] idx, out float[] dist)
        {
            Neighbours(P, k, neighbours, out idx, out dist);
        }

        void Neighbours(float[] P, int k, int kn, out int[] idx, out float[] dist)
        {
            stage = part + "nearest neighbours";
            progress = 0f;
            int[] outIdx = new int[n * kn];
            float[] outDist = new float[n * kn];
            int rows = 0;
            Parallel.For(0, n, () => new KeyValuePair<int[], float[]>(new int[kn], new float[kn]), (i, state, loc) =>
            {
                if (cancel) { state.Stop(); return loc; }
                int[] bi = loc.Key; float[] bd = loc.Value;
                int have = 0;
                float worst = float.MaxValue;
                int oi = i * k;
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    int oj = j * k;
                    float s = 0f;
                    for (int c = 0; c < k; c++)
                    {
                        float t = P[oi + c] - P[oj + c];
                        s += t * t;
                        if (s >= worst) break;
                    }
                    if (s >= worst) continue;
                    int at = have < kn ? have++ : kn - 1;
                    while (at > 0 && bd[at - 1] > s) { bd[at] = bd[at - 1]; bi[at] = bi[at - 1]; at--; }
                    bd[at] = s; bi[at] = j;
                    if (have == kn) worst = bd[kn - 1];
                }
                for (int q = 0; q < kn; q++) { outIdx[i * kn + q] = bi[q]; outDist[i * kn + q] = (float)Math.Sqrt(bd[q]); }
                int seen = Interlocked.Increment(ref rows);
                if ((seen & 127) == 0) progress = (float)seen / n;
                return loc;
            }, loc => { });
            idx = outIdx; dist = outDist;
        }

        // -- distances -> weights: each item's own scale, then both directions joined ---------------------
        Dictionary<long, float> Directed(int[] idx, float[] dist)
        {
            int kn = neighbours;
            double target = Math.Log(kn, 2);
            Dictionary<long, float> w = new Dictionary<long, float>(n * kn);
            for (int i = 0; i < n; i++)
            {
                int o = i * kn;
                double rho = 0;
                for (int q = 0; q < kn; q++) if (dist[o + q] > 0) { rho = dist[o + q]; break; }
                double lo = 0, hi = double.MaxValue, sigma = 1;
                for (int it = 0; it < 64; it++)
                {
                    double sum = 0;
                    for (int q = 0; q < kn; q++)
                    {
                        double g = dist[o + q] - rho;
                        sum += g > 0 ? Math.Exp(-g / sigma) : 1;
                    }
                    if (Math.Abs(sum - target) < 1e-5) break;
                    if (sum > target) { hi = sigma; sigma = (lo + hi) / 2; }
                    else { lo = sigma; sigma = hi == double.MaxValue ? sigma * 2 : (lo + hi) / 2; }
                }
                for (int q = 0; q < kn; q++)
                {
                    double g = dist[o + q] - rho;
                    w[((long)i << 32) | (uint)idx[o + q]] = (float)(g > 0 ? Math.Exp(-g / sigma) : 1);
                }
            }
            return w;
        }

        // both directions of each pair joined into one weight: a + b - a b
        void Join(Dictionary<long, float> w, out int[] head, out int[] tail, out float[] weight)
        {
            int kn = neighbours;
            List<int> h = new List<int>(n * kn), t = new List<int>(n * kn);
            List<float> ws = new List<float>(n * kn);
            foreach (KeyValuePair<long, float> e in w)
            {
                int i = (int)(e.Key >> 32), j = (int)(e.Key & 0xffffffff);
                float back;
                bool both = w.TryGetValue(((long)j << 32) | (uint)i, out back);
                if (both && j < i) continue;                 // counted from the other side
                float a = e.Value, b = both ? back : 0f;
                h.Add(i); t.Add(j); ws.Add(a + b - a * b);
            }
            head = h.ToArray(); tail = t.ToArray(); weight = ws.ToArray();
        }

        /// <summary>The curve 1 / (1 + a x^2b) closest to "1 up to the minimum distance, then fading".</summary>
        static void Curve(float minDistance, out double a, out double b)
        {
            const int N = 300;
            double[] x = new double[N], y = new double[N];
            for (int i = 0; i < N; i++)
            {
                x[i] = 3.0 * (i + 1) / N;
                y[i] = x[i] <= minDistance ? 1 : Math.Exp(-(x[i] - minDistance));
            }
            double ba = 1.5, bb = 0.9, spanA = 6, spanB = 1.2, best = double.MaxValue;
            for (int pass = 0; pass < 5; pass++)
            {
                double ca = ba, cb = bb;
                for (int ia = 0; ia <= 24; ia++)
                    for (int ib = 0; ib <= 24; ib++)
                    {
                        double ta = Math.Max(0.01, ca + spanA * (ia / 24.0 - 0.5)), tb = Math.Max(0.05, cb + spanB * (ib / 24.0 - 0.5));
                        double err = 0;
                        for (int i = 0; i < N; i++)
                        {
                            double v = 1 / (1 + ta * Math.Pow(x[i], 2 * tb)) - y[i];
                            err += v * v;
                        }
                        if (err < best) { best = err; ba = ta; bb = tb; }
                    }
                spanA /= 5; spanB /= 5;
            }
            a = ba; b = bb;
        }

        // -- the layout: neighbours pull, random others push ----------------------------------------------
        void Layout(float[] P, int k, int[] head, int[] tail, float[] weight)
        {
            stage = "laying out";
            progress = 0f;
            int D = dims, E = head.Length;
            int epochs = n <= 10000 ? 500 : 200;
            double a, b;
            Curve(minDistance, out a, out b);
            double gamma = Math.Max(0.0, repulsion);

            float[] Y = new float[n * D];
            float far = 1e-9f;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < D; c++) far = Math.Max(far, Math.Abs(c < k ? P[i * k + c] : 0f));
            uint seed = 2463534242u;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < D; c++)
                {
                    seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
                    Y[i * D + c] = (c < k ? P[i * k + c] / far * 10f : 0f) + ((seed & 0xffff) / 65535f - 0.5f) * 0.002f;
                }

            float top = 0f;
            for (int e = 0; e < E; e++) top = Math.Max(top, weight[e]);
            float[] every = new float[E], next = new float[E], everyNeg = new float[E], nextNeg = new float[E];
            const int Negatives = 5;
            for (int e = 0; e < E; e++)
            {
                every[e] = weight[e] >= top / epochs ? top / weight[e] : -1f;
                next[e] = every[e];
                everyNeg[e] = every[e] / Negatives;
                nextNeg[e] = everyNeg[e];
            }
            Stopwatch shown = Stopwatch.StartNew();
            for (int ep = 1; ep <= epochs; ep++)
            {
                Check();
                float alpha = 1f - (float)(ep - 1) / epochs;
                for (int e = 0; e < E; e++)
                {
                    if (every[e] <= 0f || next[e] > ep) continue;
                    int i = head[e] * D, j = tail[e] * D;
                    double d2 = 0;
                    for (int c = 0; c < D; c++) { double t = Y[i + c] - Y[j + c]; d2 += t * t; }
                    if (d2 > 0)
                    {
                        double g = -2 * a * b * Math.Pow(d2, b - 1) / (a * Math.Pow(d2, b) + 1);
                        for (int c = 0; c < D; c++)
                        {
                            double step = g * (Y[i + c] - Y[j + c]);
                            step = step > 4 ? 4 : step < -4 ? -4 : step;
                            Y[i + c] += (float)(step * alpha);
                            Y[j + c] -= (float)(step * alpha);
                        }
                    }
                    next[e] += every[e];
                    int pushes = (int)((ep - nextNeg[e]) / everyNeg[e]);
                    for (int p = 0; p < pushes; p++)
                    {
                        seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
                        int o = (int)(seed % (uint)n) * D;
                        if (o == i) continue;
                        d2 = 0;
                        for (int c = 0; c < D; c++) { double t = Y[i + c] - Y[o + c]; d2 += t * t; }
                        double g = d2 > 0 ? 2 * gamma * b / ((0.001 + d2) * (a * Math.Pow(d2, b) + 1)) : 0;
                        if (gamma <= 0) continue;
                        for (int c = 0; c < D; c++)
                        {
                            double step = g > 0 ? g * (Y[i + c] - Y[o + c]) : 4;
                            step = step > 4 ? 4 : step < -4 ? -4 : step;
                            Y[i + c] += (float)(step * alpha);
                        }
                    }
                    nextNeg[e] += pushes * everyNeg[e];
                }
                progress = (float)ep / epochs;
                if (shown.ElapsedMilliseconds > 120 || ep == epochs) { Publish(Y, D, D); shown.Restart(); }
            }
        }
    }
}
