using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Picmap
{
    /// <summary>
    /// The frame around a map: a rectangle with a grid for a flat map, a box for a 3-D one,
    /// tick marks at round values, and where their numbers and the axes' names go. The lines
    /// are a mesh turned with the cloud; the texts are drawn by the viewer (Game view) and by
    /// the Scene view, at the places listed in `Texts`.
    /// </summary>
    public class PicmapAxes
    {
        public struct Text
        {
            public Vector3 at;       // in the map's own space
            public string text;
            public bool title;
            public Vector3 along;    // a title runs along its axis: this way, in the map's own space
        }

        public readonly List<Text> Texts = new List<Text>();

        /// <summary>The frame's box, in the map's own space, and how far outside it its texts reach.</summary>
        public Vector3 Lo, Hi;
        public float Margin;
        readonly List<Vector3> pts = new List<Vector3>();
        readonly List<Color32> cols = new List<Color32>();
        GameObject go;
        Mesh mesh;
        Material mat;
        MeshRenderer renderer;
        Vector3[] turned = new Vector3[0];

        static readonly Color32 Frame = new Color32(150, 158, 172, 255), Grid = new Color32(150, 158, 172, 46);

        public void Build(Transform parent)
        {
            Clear();
            go = new GameObject("PicmapAxes");
            go.hideFlags = HideFlags.HideAndDontSave;
            go.transform.SetParent(parent, false);
            mesh = new Mesh();
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.MarkDynamic();
            Shader s = Resources.Load<Shader>("PicmapPoints");
            if (s == null || !s.isSupported) s = Shader.Find("Sprites/Default");
            if (s == null) s = Shader.Find("UI/Default");
            mat = new Material(s);
            mat.hideFlags = HideFlags.HideAndDontSave;
            mat.renderQueue = 2999;                          // under the items
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            PicmapCloud.NoOutline(renderer);
        }

        public bool Shown
        {
            get { return renderer != null && renderer.enabled; }
            set { if (renderer != null) renderer.enabled = value; }
        }

        void Line(Vector3 a, Vector3 b, Color32 c)
        {
            c = PicmapCloud.Shown(c);
            pts.Add(a); pts.Add(b); cols.Add(c); cols.Add(c);
        }

        /// <summary>A round step giving about `about` ticks over `span`.</summary>
        static float Step(float span, int about)
        {
            float raw = Mathf.Max(span, 1e-6f) / about;
            float pow = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(raw)));
            float f = raw / pow;
            return (f < 1.5f ? 1f : f < 3.5f ? 2f : f < 7.5f ? 5f : 10f) * pow;
        }

        static string Number(float v, float step)
        {
            if (Mathf.Abs(v) < step * 0.001f) return "0";
            return v.ToString(step >= 1f ? "0" : step >= 0.1f ? "0.0" : step >= 0.01f ? "0.00" : "0.000");
        }

        /// <summary>p: where the items are going; names: one per axis.</summary>
        public void Set(Vector3[] p, bool flat, string[] names)
        {
            if (mesh == null || p == null || p.Length == 0) return;
            pts.Clear(); cols.Clear(); Texts.Clear();
            Vector3 lo = p[0], hi = p[0];
            for (int i = 1; i < p.Length; i++) { lo = Vector3.Min(lo, p[i]); hi = Vector3.Max(hi, p[i]); }
            if (flat) { lo.z = 0f; hi.z = 0f; }
            Vector3 size = hi - lo;
            float big = Mathf.Max(size.x, Mathf.Max(size.y, size.z), 1e-4f);
            float pad = 0.03f * big, tick = 0.02f * big, gap = 0.06f * big;
            lo -= new Vector3(pad, pad, flat ? 0f : pad);
            hi += new Vector3(pad, pad, flat ? 0f : pad);
            Lo = lo; Hi = hi; Margin = 2.6f * gap;
            float step = Step(big, flat ? 6 : 4);
            if (flat)
            {
                Line(new Vector3(lo.x, lo.y), new Vector3(hi.x, lo.y), Frame);
                Line(new Vector3(hi.x, lo.y), new Vector3(hi.x, hi.y), Frame);
                Line(new Vector3(hi.x, hi.y), new Vector3(lo.x, hi.y), Frame);
                Line(new Vector3(lo.x, hi.y), new Vector3(lo.x, lo.y), Frame);
                for (float x = Mathf.Ceil(lo.x / step) * step; x <= hi.x; x += step)
                {
                    Line(new Vector3(x, lo.y), new Vector3(x, hi.y), Grid);
                    Line(new Vector3(x, lo.y), new Vector3(x, lo.y - tick), Frame);
                    Texts.Add(new Text { at = new Vector3(x, lo.y - gap), text = Number(x, step) });
                }
                for (float y = Mathf.Ceil(lo.y / step) * step; y <= hi.y; y += step)
                {
                    Line(new Vector3(lo.x, y), new Vector3(hi.x, y), Grid);
                    Line(new Vector3(lo.x, y), new Vector3(lo.x - tick, y), Frame);
                    Texts.Add(new Text { at = new Vector3(lo.x - gap, y), text = Number(y, step) });
                }
                Texts.Add(new Text { at = new Vector3((lo.x + hi.x) / 2f, lo.y - 2.2f * gap), text = names[0], title = true, along = Vector3.right });
                Texts.Add(new Text { at = new Vector3(lo.x - 2.4f * gap, (lo.y + hi.y) / 2f), text = names[1], title = true, along = Vector3.up });
            }
            else
            {
                for (int a = 0; a < 3; a++)
                {
                    int b = (a + 1) % 3, c = (a + 2) % 3;
                    for (int k = 0; k < 4; k++)                       // the four edges along axis a
                    {
                        Vector3 from = lo, to = lo;
                        to[a] = hi[a];
                        from[b] = to[b] = (k & 1) == 0 ? lo[b] : hi[b];
                        from[c] = to[c] = (k & 2) == 0 ? lo[c] : hi[c];
                        Line(from, to, k == 0 ? Frame : Grid);
                    }
                    Vector3 away = Vector3.zero;                      // out of the box, from the edge that carries the ticks
                    away[b] = -1f; away[c] = -1f;
                    away.Normalize();
                    for (float v = Mathf.Ceil(lo[a] / step) * step; v <= hi[a]; v += step)
                    {
                        Vector3 at = lo;
                        at[a] = v;
                        Line(at, at + away * tick, Frame);
                        Texts.Add(new Text { at = at + away * gap, text = Number(v, step) });
                    }
                    Vector3 mid = lo;
                    mid[a] = (lo[a] + hi[a]) / 2f;
                    Vector3 axis = Vector3.zero;
                    axis[a] = 1f;
                    Texts.Add(new Text { at = mid + away * 2.4f * gap, text = names[a], title = true, along = axis });
                }
            }
            if (turned.Length != pts.Count) turned = new Vector3[pts.Count];
            int[] index = new int[pts.Count];
            for (int i = 0; i < index.Length; i++) index[i] = i;
            mesh.Clear();
            mesh.vertices = pts.ToArray();
            mesh.colors32 = cols.ToArray();
            mesh.SetIndices(index, MeshTopology.Lines, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }

        /// <summary>The axis the map turns about, as a reference: a dashed upright line through `at` (in the map's turned
        /// space), `half` up and down, and at its top a ring with an arrowhead, the way the map turns (a turn of the
        /// map's yaw: seen from above, clockwise).</summary>
        public void Spin(Vector3 at, float half, Color32 colour)
        {
            if (mesh == null) return;
            pts.Clear(); cols.Clear(); Texts.Clear();
            Vector3 c = new Vector3(at.x, 0f, at.z);
            float dash = half * 0.05f, gap = half * 0.035f;
            for (float y = -half; y < half; y += dash + gap)
                Line(c + Vector3.up * y, c + Vector3.up * Mathf.Min(half, y + dash), colour);
            // the ring near the top, three quarters round, and its arrowhead
            float r = half * 0.12f, top = half * 0.9f;
            Vector3 Ring(float a) { return c + new Vector3(Mathf.Cos(a) * r, top, Mathf.Sin(a) * r); }
            const int Steps = 28;
            float from = 0f, to = -1.6f * Mathf.PI;                      // a turn of +yaw takes +x towards -z: the angle falls
            for (int k = 0; k < Steps; k++) Line(Ring(from + (to - from) * k / Steps), Ring(from + (to - from) * (k + 1) / Steps), colour);
            Vector3 end = Ring(to), along = new Vector3(Mathf.Sin(to), 0f, -Mathf.Cos(to));      // the way the angle falls
            Vector3 outward = new Vector3(Mathf.Cos(to), 0f, Mathf.Sin(to));
            Line(end, end - along * r * 0.6f + outward * r * 0.35f, colour);
            Line(end, end - along * r * 0.6f - outward * r * 0.35f, colour);
            if (turned.Length != pts.Count) turned = new Vector3[pts.Count];
            int[] index = new int[pts.Count];
            for (int i = 0; i < index.Length; i++) index[i] = i;
            mesh.Clear();
            mesh.vertices = pts.ToArray();
            mesh.colors32 = cols.ToArray();
            mesh.SetIndices(index, MeshTopology.Lines, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }

        public void Draw(Quaternion rot)
        {
            if (mesh == null || pts.Count == 0) return;
            for (int i = 0; i < turned.Length; i++) turned[i] = rot * pts[i];
            mesh.vertices = turned;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }

        public void Clear()
        {
            PicmapCloud.Kill(mesh);
            PicmapCloud.Kill(mat);
            PicmapCloud.Kill(go);
            mesh = null; mat = null; go = null; renderer = null;
            pts.Clear(); cols.Clear(); Texts.Clear();
        }
    }
}
