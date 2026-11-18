using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// Field lines of the magnetic field: curves everywhere along B, each followed both ways from a
    /// start point (fourth-order Runge–Kutta on B/|B|, a fixed step) until it leaves the box it is
    /// drawn in, the field fades below a floor, or it has run a set length; coloured by |B| through the
    /// palette on the field's scale. Where lines crowd the field is not stronger: field lines here
    /// show direction, the colour strength (start points are spread evenly, not by flux).
    /// It sits on the detector's object beside the <see cref="FieldVolume"/>, in the detector's frame.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class FieldLines : MonoBehaviour
    {
        private const string DrawnName = "Field lines (generated)";

        private GameObject drawn;
        private Mesh mesh;
        private Material material;

        /// <summary>How many lines, and how many points in all, were drawn last.</summary>
        public int Lines { get; private set; }
        public int Points { get; private set; }
        /// <summary>The largest |B| along any line, tesla.</summary>
        public double Strongest { get; private set; }

        private void OnDisable() => Discard();

        /// <summary>Draws lines of <paramref name="field"/> from <paramref name="seeds"/> (cm), within the box, coloured up to <paramref name="scaleTop"/> tesla.</summary>
        public void Show(IField field, IReadOnlyList<Vec3> seeds, Vec3 boxMin, Vec3 boxMax, float scaleTop)
        {
            Discard();
            if (field == null || seeds == null || seeds.Count == 0) return;
            Vec3 size = boxMax - boxMin;
            double diagonal = size.Magnitude;
            if (!(diagonal > 0)) return;
            double step = diagonal / 600.0, floor = 1e-4 * System.Math.Max(scaleTop, 1e-6);
            int maxSteps = 2400;
            var vertices = new List<Vector3>();
            var colours = new List<Color>();
            var indices = new List<int>();
            Strongest = 0;
            Lines = 0;
            foreach (Vec3 seed in seeds)
            {
                if (field.At(seed).Magnitude < floor) continue;
                bool any = false, closed = false;
                foreach (int direction in new[] { 1, -1 })
                {
                    if (closed) break; // a loop that came back to its start needs no second half
                    Vec3 p = seed;
                    int first = vertices.Count;
                    Add(p);
                    int last = vertices.Count - 1; // the line's latest point (arrows add points of their own)
                    for (int n = 0; n < maxSteps; n++)
                    {
                        Vec3 next = Advance(field, p, direction * step, floor, out bool stop);
                        // an arrow every so often, pointing along B (a line followed backward points the other way)
                        if (!stop && n % 60 == 30)
                        {
                            Vec3 along = (next - p) * (direction / System.Math.Max((next - p).Magnitude, 1e-12));
                            Vec3 across = Vec3.Cross(along, new Vec3(0, 1, 0));
                            if (across.Magnitude < 0.2) across = Vec3.Cross(along, new Vec3(1, 0, 0));
                            across = across * (1.0 / across.Magnitude);
                            double arrow = 0.012 * diagonal;
                            Vec3 tip = next;
                            foreach (int side in new[] { 1, -1 })
                            {
                                indices.Add(vertices.Count); Add(tip);
                                indices.Add(vertices.Count); Add(tip - along * arrow + across * (side * 0.5 * arrow));
                            }
                        }
                        if (stop || !Inside(next, boxMin, boxMax)) break;
                        indices.Add(last);
                        Add(next);
                        last = vertices.Count - 1;
                        indices.Add(last);
                        p = next;
                        // back where it started: B has no source, a line inside the box closes on itself
                        if (n > 20 && (next - seed).Magnitude < 1.5 * step)
                        {
                            indices.Add(last);
                            indices.Add(first);
                            closed = true;
                            break;
                        }
                    }
                    any |= vertices.Count - first > 1;
                }
                if (any) Lines++;
            }
            Points = vertices.Count;
            if (indices.Count == 0) return;

            void Add(Vec3 at)
            {
                double b = field.At(at).Magnitude;
                if (b > Strongest) Strongest = b;
                vertices.Add(DetectorFrame.Point(at));
                // white, brighter where the field is stronger: never mistaken for the isolines, which are the palette's colours
                float strength = Mathf.Clamp01((float)(b / System.Math.Max(scaleTop, 1e-6)));
                colours.Add(new Color(1f, 1f, 1f, 0.35f + 0.6f * strength));
            }

            mesh = new Mesh { name = DrawnName, hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetColors(colours);
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            Shader shader = Shader.Find("Sprites/Default");
            material = new Material(shader) { name = DrawnName, hideFlags = HideFlags.HideAndDontSave };
            drawn = new GameObject(DrawnName) { hideFlags = HideFlags.HideAndDontSave };
            drawn.transform.SetParent(transform, false);
            drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = drawn.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        // One fourth-order Runge–Kutta step along the field's direction; stops where the field fades.
        private static Vec3 Advance(IField field, Vec3 p, double h, double floor, out bool stop)
        {
            bool faded = false;
            Vec3 Dir(Vec3 at)
            {
                Vec3 b = field.At(at);
                double m = b.Magnitude;
                if (m < floor) { faded = true; return Vec3.Zero; }
                return b * (1.0 / m);
            }
            Vec3 k1 = Dir(p);
            Vec3 k2 = faded ? Vec3.Zero : Dir(p + k1 * (0.5 * h));
            Vec3 k3 = faded ? Vec3.Zero : Dir(p + k2 * (0.5 * h));
            Vec3 k4 = faded ? Vec3.Zero : Dir(p + k3 * h);
            stop = faded;
            return faded ? p : p + (k1 + k2 * 2 + k3 * 2 + k4) * (h / 6.0);
        }

        private static bool Inside(Vec3 p, Vec3 min, Vec3 max) =>
            p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y && p.Z >= min.Z && p.Z <= max.Z;

        public void Discard()
        {
            if (drawn != null) DestroyImmediate(drawn);
            if (mesh != null) DestroyImmediate(mesh);
            if (material != null) DestroyImmediate(material);
            drawn = null;
            mesh = null;
            material = null;
            Lines = Points = 0;
        }
    }
}
