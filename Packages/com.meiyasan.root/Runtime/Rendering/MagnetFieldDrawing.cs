using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// The field of each magnet of a detector description, coloured as the field is coloured: two
    /// planes through the magnet's axis (its own x and y) and its two ends, every vertex given |B|
    /// there through the palette, up to the top of the field's colour bar (<see cref="FieldVolume.ScaleTop"/>)
    /// so that the solenoid's map and the beamline's magnets read on one scale. A dipole is one even
    /// colour, a quadrupole rises from its axis to its aperture's edge. A magnet with no field at the
    /// beam setting is not drawn.
    ///
    /// It sits on the detector's object beside the <see cref="FieldVolume"/> and is shown when that is.
    /// The field volume draws one field over the whole detector; a magnet's aperture is centimetres
    /// across and tens of metres from the interaction point, too small for any grid over that box.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class MagnetFieldDrawing : MonoBehaviour
    {
        private const string DrawnName = "Magnet fields (generated)";
        private static readonly int OpacityId = Shader.PropertyToID("_RVMagnetOpacity"), IsoStepId = Shader.PropertyToID("_RVMagnetIsoStep");

        /// <summary>The magnets drawn.</summary>
        public IReadOnlyList<MultipoleField> Magnets { get; private set; } = new MultipoleField[0];
        /// <summary>The strength at the top of the colour scale they were coloured to, tesla.</summary>
        public float ScaleTop { get; private set; } = 1f;
        /// <summary>How many were drawn (those with a field).</summary>
        public int Drawn { get; private set; }

        private GameObject drawn;
        private Mesh mesh;
        private Material material;
        private float opacity = 0.6f;
        private float isoStep;

        /// <summary>
        /// Tesla between one line of equal |B| and the next on the magnets' planes; 0 for none. A
        /// dipole's field is even, and has none; a quadrupole's rises from its axis in rings.
        /// </summary>
        public float IsoStep
        {
            get => isoStep;
            set { isoStep = Mathf.Max(0f, value); if (material != null) material.SetFloat(IsoStepId, isoStep); }
        }

        /// <summary>How strongly the colours show (0–1). Fainter while the magnets are not in the field that tracks follow.</summary>
        public float Opacity
        {
            get => opacity;
            set { opacity = Mathf.Clamp01(value); if (material != null) material.SetFloat(OpacityId, opacity); }
        }

        private void OnDisable() => Discard();

        private void Update() => Refresh();

        /// <summary>Shows or hides the drawing as the field's volume is shown or hidden.</summary>
        public void Refresh()
        {
            // Shown when the field is: one switch for the solenoid's field and the magnets'.
            FieldVolume field = GetComponent<FieldVolume>();
            bool show = field != null && field.Visible && Drawn > 0;
            if (drawn != null && drawn.activeSelf != show) drawn.SetActive(show);
        }

        /// <summary>Colours the magnets' fields on a scale whose top is <paramref name="scaleTop"/> tesla.</summary>
        public void Show(IReadOnlyList<MultipoleField> magnets, float scaleTop)
        {
            Magnets = magnets ?? new MultipoleField[0];
            ScaleTop = Mathf.Max(1e-6f, scaleTop);
            Drawn = 0;
            var positions = new List<Vector3>();
            var colours = new List<Color>();
            var strengths = new List<Vector2>();
            var indices = new List<int>();
            foreach (MultipoleField m in Magnets)
            {
                if (m == null || m.MaxStrength <= 0) continue;
                Add(m, positions, colours, strengths, indices);
                Drawn++;
            }
            if (Drawn == 0) { Discard(); return; }
            Shader shader = Resources.Load<Shader>("RootView/MagnetField");
            if (shader == null) return;
            if (drawn == null)
            {
                for (int i = transform.childCount - 1; i >= 0; i--)
                    if (transform.GetChild(i).name == DrawnName) DestroyGenerated(transform.GetChild(i).gameObject);
                drawn = new GameObject(DrawnName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                drawn.transform.SetParent(transform, false);
                mesh = new Mesh { name = "Magnet fields", hideFlags = HideFlags.DontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                material = new Material(shader) { name = "Magnet fields", hideFlags = HideFlags.DontSave };
                drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
                var meshRenderer = drawn.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = material;
                meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            material.SetFloat(OpacityId, opacity);
            material.SetFloat(IsoStepId, isoStep);
            mesh.Clear();
            mesh.SetVertices(positions);
            mesh.SetColors(colours);
            mesh.SetUVs(0, strengths); // |B| at each vertex, tesla: the isolines are drawn from it
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            Refresh();
        }

        /// <summary>|B| at a point of a magnet's own frame (cm), tesla.</summary>
        public static double StrengthAt(MultipoleField m, Vec3 local) => m.At(m.ToDetector(local)).Magnitude;

        private Color ColourAt(MultipoleField m, Vec3 local)
        {
            Color c = RootPalette.Sample((float)(StrengthAt(m, local) / ScaleTop));
            c.a = 1f;
            return c;
        }

        // A grid of quads over a patch of the magnet's frame, given by a function of (u, v) in [0, 1]².
        private void Patch(MultipoleField m, int across, int along, System.Func<double, double, Vec3> at,
            List<Vector3> positions, List<Color> colours, List<Vector2> strengths, List<int> indices)
        {
            int first = positions.Count;
            for (int j = 0; j <= along; j++)
                for (int i = 0; i <= across; i++)
                {
                    Vec3 local = at(i / (double)across, j / (double)along);
                    positions.Add(DetectorFrame.Point(m.ToDetector(local)));
                    colours.Add(ColourAt(m, local));
                    strengths.Add(new Vector2((float)StrengthAt(m, local), 0f));
                }
            for (int j = 0; j < along; j++)
                for (int i = 0; i < across; i++)
                {
                    int a = first + j * (across + 1) + i, b = a + 1, c = a + across + 1, d = c + 1;
                    indices.Add(a); indices.Add(c); indices.Add(b);
                    indices.Add(b); indices.Add(c); indices.Add(d);
                }
        }

        private void Add(MultipoleField m, List<Vector3> positions, List<Color> colours, List<Vector2> strengths, List<int> indices)
        {
            // Just inside the region, whose edge is outside it for the field's own test.
            const double inside = 0.999;
            double hz = m.HalfZ * inside;
            double rx = (m.Tube ? m.RMax : m.HalfX) * inside, ry = (m.Tube ? m.RMax : m.HalfY) * inside;
            double r0 = m.Tube ? m.RMin : 0;
            const int across = 24, along = 4, rings = 12, sectors = 48;
            // The planes through the axis: the magnet's x–z and y–z.
            Patch(m, across, along, (u, v) => new Vec3((2 * u - 1) * rx, 0, (2 * v - 1) * hz), positions, colours, strengths, indices);
            Patch(m, across, along, (u, v) => new Vec3(0, (2 * u - 1) * ry, (2 * v - 1) * hz), positions, colours, strengths, indices);
            // Its two ends: a disk (or a ring) for a tube, a rectangle for a box.
            foreach (double z in new[] { -hz, hz })
            {
                if (m.Tube)
                    Patch(m, sectors, rings, (u, v) =>
                    {
                        double a = 2 * System.Math.PI * u, r = r0 + (rx - r0) * v;
                        return new Vec3(r * System.Math.Cos(a), r * System.Math.Sin(a), z);
                    }, positions, colours, strengths, indices);
                else
                    Patch(m, across, across, (u, v) => new Vec3((2 * u - 1) * rx, (2 * v - 1) * ry, z), positions, colours, strengths, indices);
            }
        }

        private void Discard()
        {
            if (drawn != null) DestroyGenerated(drawn);
            if (mesh != null) DestroyGenerated(mesh);
            if (material != null) DestroyGenerated(material);
            drawn = null;
            mesh = null;
            material = null;
        }

        private static void DestroyGenerated(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
