using System.Collections.Generic;
using RootView.Physics;
using RootView.Plots;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// A histogram drawn as a thing in the scene, with ROOT's options for such drawings: a TH2 as
    /// LEGO (bars) or SURF (a sheet), one colour or the palette by content (LEGO2, SURF2); a TH3 as
    /// BOX (a box per bin, its size by content) or BOX2 (coloured by content too). Either in the
    /// detector's own frame — the axes are x, y, z in cm where the detector is, so a histogram of hit
    /// positions lights up where the hits are, and the detector's cuts open it — or standing beside
    /// the detector in a box of its own, with axes, ticks and titles. Rebuilt whenever the histogram's
    /// contents change (its <see cref="IHistogram.Version"/>), so it fills as the event plays.
    /// </summary>
    [ExecuteAlways]
    public sealed class PlotObject : MonoBehaviour
    {
        /// <summary>The id of the plot drawn here (the plots' definitions carry one).</summary>
        public string PlotId;
        /// <summary>How big a free-standing plot is, metres along each axis.</summary>
        public float Size = 2f;

        private IHistogram source;
        private HistogramDef definition;
        private long built = -1;
        private string builtOption;
        private bool builtInDetector;
        private Mesh mesh, axesMesh;
        private Material material, axesMaterial;
        private MeshFilter filter;
        private MeshRenderer renderer;
        private GameObject axes;
        private readonly List<TextMesh> labels = new List<TextMesh>();

        /// <summary>How many bins are drawn, and the triangles it took: for checking a drawing against its histogram.</summary>
        public int BinsDrawn { get; private set; }
        public int Triangles { get; private set; }

        /// <summary>Hands the object its histogram (and the definition that says how to draw it).</summary>
        public void Show(IHistogram histogram, HistogramDef what)
        {
            if (ReferenceEquals(source, histogram) && ReferenceEquals(definition, what)) return;
            source = histogram;
            definition = what;
            built = -1;
        }

        /// <summary>Builds the drawing now if the histogram, its option or its frame changed (what <see cref="Update"/> does each frame).</summary>
        public void Refresh()
        {
            if (filter == null) OnEnable();
            Update();
        }

        public IHistogram Source => source;
        public HistogramDef Definition => definition;

        private void OnEnable()
        {
            // Not "??": a missing component is a Unity null, which C#'s ?? takes for an object.
            if (filter == null) filter = gameObject.GetComponent<MeshFilter>();
            if (filter == null) filter = gameObject.AddComponent<MeshFilter>();
            if (renderer == null) renderer = gameObject.GetComponent<MeshRenderer>();
            if (renderer == null) renderer = gameObject.AddComponent<MeshRenderer>();
            filter.hideFlags = renderer.hideFlags = HideFlags.DontSave;
            if (mesh == null) filter.sharedMesh = mesh = new Mesh { name = "Plot", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
            if (material == null)
            {
                Shader shader = Shader.Find("RootView/PlotBox");
                material = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit")) { name = "Plot", hideFlags = HideFlags.DontSave };
                renderer.sharedMaterial = material;
            }
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            built = -1;
        }

        private void OnDisable()
        {
            if (axes != null) DestroyImmediate(axes);
            axes = null;
            labels.Clear();
            if (mesh != null) DestroyImmediate(mesh);
            if (axesMesh != null) DestroyImmediate(axesMesh);
            if (material != null) DestroyImmediate(material);
            if (axesMaterial != null) DestroyImmediate(axesMaterial);
            mesh = axesMesh = null;
            material = axesMaterial = null;
        }

        private void Update()
        {
            if (source == null || definition == null || mesh == null) return;
            string option = definition.Option;
            if (source.Version == built && option == builtOption && definition.InDetectorFrame == builtInDetector) return;
            built = source.Version;
            builtOption = option;
            builtInDetector = definition.InDetectorFrame;
            Rebuild(option);
        }

        // ---- where a bin goes --------------------------------------------------------------------

        // A point of the histogram's axes (x, y, and height or z) as a local position of this object.
        private Vector3 Place(double x, double y, double h)
        {
            if (definition.InDetectorFrame)
            {
                // The axes are the detector's: cm, right-handed, through the frame's mirror.
                return DetectorFrame.Point(x, y, source.Dimensions == 3 ? h : h);
            }
            Binning bx = source.X, by = source.Y;
            float u = (float)((x - bx.Low) / (bx.High - bx.Low)) * Size;
            float v = (float)((y - by.Low) / (by.High - by.Low)) * Size;
            if (source.Dimensions == 3)
            {
                Binning bz = source.Z;
                float w = (float)((h - bz.Low) / (bz.High - bz.Low)) * Size;
                return new Vector3(u, w, v); // y up: the histogram's z stands up, its y goes into the depth
            }
            double top = source.Maximum > 0 ? source.Maximum : 1;
            return new Vector3(u, (float)(h / top) * Size * 0.5f, v);
        }

        // ---- building ---------------------------------------------------------------------------

        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color32> colours = new List<Color32>();
        private readonly List<int> indices = new List<int>();

        private void Rebuild(string option)
        {
            vertices.Clear();
            normals.Clear();
            colours.Clear();
            indices.Clear();
            BinsDrawn = 0;
            string o = option.ToUpperInvariant();
            bool byContent = o.EndsWith("2");
            double top = source.Maximum;
            if (!(top > 0)) top = 1;
            Color one = new Color(0.1f, 0.2f, 0.75f, 1f); // ROOT's default fill, near enough: a blue

            if (source.Dimensions == 3)
            {
                Binning bx = source.X, by = source.Y, bz = source.Z;
                for (int x = 0; x < bx.Bins; x++)
                    for (int y = 0; y < by.Bins; y++)
                        for (int z = 0; z < bz.Bins; z++)
                        {
                            double c = source.Content(x, y, z);
                            if (!(c > 0)) continue;
                            // BOX: the box's side by content, as ROOT's; SCAT: a dot-sized box.
                            double f = o.StartsWith("SCAT") ? 0.15 : System.Math.Max(0.05, c / top);
                            double hx = 0.5 * bx.Width * f, hy = 0.5 * by.Width * f, hz = 0.5 * bz.Width * f;
                            double cx = bx.Centre(x), cy = by.Centre(y), cz = bz.Centre(z);
                            Color colour = byContent ? RootPalette.Sample((float)(c / top)) : one;
                            Box(Place(cx - hx, cy - hy, cz - hz), Place(cx + hx, cy + hy, cz + hz), colour);
                            BinsDrawn++;
                        }
            }
            else if (source.Dimensions == 2)
            {
                Binning bx = source.X, by = source.Y;
                if (o.StartsWith("SURF"))
                {
                    // A sheet through the bin centres, coloured by height for SURF2.
                    int first = vertices.Count;
                    for (int y = 0; y < by.Bins; y++)
                        for (int x = 0; x < bx.Bins; x++)
                        {
                            double c = source.Content(x, y);
                            vertices.Add(Place(bx.Centre(x), by.Centre(y), c));
                            normals.Add(Vector3.up);
                            colours.Add(byContent ? RootPalette.Sample((float)(c / top)) : one);
                            if (c > 0) BinsDrawn++;
                        }
                    for (int y = 0; y + 1 < by.Bins; y++)
                        for (int x = 0; x + 1 < bx.Bins; x++)
                        {
                            int a = first + x + bx.Bins * y, b = a + 1, c2 = a + bx.Bins, d = c2 + 1;
                            indices.Add(a); indices.Add(c2); indices.Add(b);
                            indices.Add(b); indices.Add(c2); indices.Add(d);
                            // Both sides, so that the sheet is seen from below as well.
                            indices.Add(a); indices.Add(b); indices.Add(c2);
                            indices.Add(b); indices.Add(d); indices.Add(c2);
                        }
                }
                else
                {
                    // LEGO: a bar per bin, from the floor to its content; a hair narrower than the bin so that bars are told apart.
                    for (int x = 0; x < bx.Bins; x++)
                        for (int y = 0; y < by.Bins; y++)
                        {
                            double c = source.Content(x, y);
                            if (!(c > 0)) continue;
                            double gap = 0.04;
                            Color colour = byContent ? RootPalette.Sample((float)(c / top)) : one;
                            Box(Place(bx.Edge(x) + gap * bx.Width, by.Edge(y) + gap * by.Width, 0), Place(bx.Edge(x + 1) - gap * bx.Width, by.Edge(y + 1) - gap * by.Width, c), colour);
                            BinsDrawn++;
                        }
                }
            }
            else
            {
                // One dimension as bars along x, for completeness.
                Binning bx = source.X;
                for (int x = 0; x < bx.Bins; x++)
                {
                    double c = source.Content(x);
                    if (!(c > 0)) continue;
                    Box(Place(bx.Edge(x) + 0.04 * bx.Width, 0, 0), Place(bx.Edge(x + 1) - 0.04 * bx.Width, 0, c) + new Vector3(0, 0, 0.1f * Size), one);
                    BinsDrawn++;
                }
            }

            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetColors(colours);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0);
            if (o.StartsWith("SURF")) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Triangles = indices.Count / 3;
            material.SetFloat("_RVPlotCut", definition.InDetectorFrame ? 1f : 0f);
            Axes();
        }

        // A box between two corners (any order), six flat faces, one colour.
        private void Box(Vector3 a, Vector3 b, Color colour)
        {
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            Color32 c = colour;
            void Face(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 n)
            {
                int first = vertices.Count;
                vertices.Add(p0); vertices.Add(p1); vertices.Add(p2); vertices.Add(p3);
                for (int k = 0; k < 4; k++) { normals.Add(n); colours.Add(c); }
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
                indices.Add(first); indices.Add(first + 2); indices.Add(first + 3);
            }
            Vector3 v000 = new Vector3(lo.x, lo.y, lo.z), v100 = new Vector3(hi.x, lo.y, lo.z), v010 = new Vector3(lo.x, hi.y, lo.z), v110 = new Vector3(hi.x, hi.y, lo.z);
            Vector3 v001 = new Vector3(lo.x, lo.y, hi.z), v101 = new Vector3(hi.x, lo.y, hi.z), v011 = new Vector3(lo.x, hi.y, hi.z), v111 = new Vector3(hi.x, hi.y, hi.z);
            Face(v000, v010, v110, v100, Vector3.back);    // z = lo
            Face(v101, v111, v011, v001, Vector3.forward); // z = hi
            Face(v001, v011, v010, v000, Vector3.left);    // x = lo
            Face(v100, v110, v111, v101, Vector3.right);   // x = hi
            Face(v010, v011, v111, v110, Vector3.up);      // y = hi
            Face(v001, v000, v100, v101, Vector3.down);    // y = lo
        }

        // ---- axes ------------------------------------------------------------------------------

        // Three axes from the plot's origin corner, ticks at round numbers, and the titles and ends
        // written out. In the detector's frame the detector is the axes: none are drawn.
        private void Axes()
        {
            if (axes != null) DestroyImmediate(axes);
            axes = null;
            labels.Clear();
            axes = new GameObject("Axes") { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
            axes.transform.SetParent(transform, false);
            if (definition.InDetectorFrame)
            {
                // The detector is the axes; but what these boxes are is said, above them, so that a
                // histogram is never taken for part of the event.
                if (BinsDrawn > 0)
                {
                    Bounds b = mesh.bounds;
                    float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                    Label(new Vector3(b.center.x, b.max.y + 0.08f * size, b.center.z), "plot: " + RootText.Plain(source.Title) + "  (" + definition.Option + ")", Mathf.Max(0.6f, size / Size));
                }
                return;
            }
            var lines = new List<Vector3>();
            var ink = new Color(0.85f, 0.85f, 0.9f, 1f);
            void Axis(Binning b, string title, System.Func<double, Vector3> at, Vector3 tick)
            {
                lines.Add(at(b.Low)); lines.Add(at(b.High));
                double step = AxisTicks.Step(b.Low, b.High, 5);
                for (double t = AxisTicks.First(b.Low, step); t <= b.High * (1 + 1e-9) + (b.High < 0 ? -1e-9 : 1e-9); t += step)
                {
                    lines.Add(at(t)); lines.Add(at(t) + tick);
                }
                Label(at(b.Low) + tick * 2.5f, AxisTicks.Label(b.Low, step));
                Label(at(b.High) + tick * 2.5f, AxisTicks.Label(b.High, step));
                Label(at(0.5 * (b.Low + b.High)) + tick * 5f, RootText.Plain(title));
            }
            float tickLength = 0.03f * Size;
            Binning bx = source.X, by = source.Y;
            Axis(bx, source.XLabel, v => Place(v, by.Low, source.Dimensions == 3 ? source.Z.Low : 0), new Vector3(0, -tickLength, -tickLength));
            if (source.Dimensions >= 2)
                Axis(by, source.YLabel, v => Place(bx.Low, v, source.Dimensions == 3 ? source.Z.Low : 0), new Vector3(-tickLength, -tickLength, 0));
            if (source.Dimensions == 3)
                Axis(source.Z, source.ZLabel, v => Place(bx.Low, by.Low, v), new Vector3(-tickLength, 0, -tickLength));
            else
            {
                // The height: the content, from 0 to the top.
                double top = source.Maximum > 0 ? source.Maximum : 1;
                var heights = new Binning(1, 0, top);
                Axis(heights, source.Dimensions == 2 ? "entries" : source.YLabel, v => Place(bx.Low, by.Low, v), new Vector3(-tickLength, 0, -tickLength));
            }
            if (axesMesh == null) axesMesh = new Mesh { name = "Plot axes", hideFlags = HideFlags.DontSave };
            axesMesh.Clear();
            axesMesh.SetVertices(lines);
            var lineColours = new Color32[lines.Count];
            for (int i = 0; i < lineColours.Length; i++) lineColours[i] = ink;
            axesMesh.SetColors(lineColours);
            var lineIndices = new int[lines.Count];
            for (int i = 0; i < lineIndices.Length; i++) lineIndices[i] = i;
            axesMesh.SetIndices(lineIndices, MeshTopology.Lines, 0);
            axesMesh.RecalculateBounds();
            if (axesMaterial == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                axesMaterial = new Material(shader) { name = "Plot axes", hideFlags = HideFlags.DontSave };
                axesMaterial.SetColor("_BaseColor", ink);
            }
            var axesFilter = axes.AddComponent<MeshFilter>();
            axesFilter.sharedMesh = axesMesh;
            var axesRenderer = axes.AddComponent<MeshRenderer>();
            axesRenderer.sharedMaterial = axesMaterial;
            axesRenderer.shadowCastingMode = ShadowCastingMode.Off;
            Label(Place(0.5 * (bx.Low + bx.High), source.Dimensions >= 2 ? 0.5 * (by.Low + by.High) : by.Low, source.Dimensions == 3 ? source.Z.High : (source.Maximum > 0 ? source.Maximum : 1)) + Vector3.up * (0.12f * Size),
                RootText.Plain(source.Title), 1.6f);
        }

        private void Label(Vector3 at, string text, float scale = 1f)
        {
            var go = new GameObject("Label") { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
            go.transform.SetParent(axes.transform, false);
            go.transform.localPosition = at;
            var label = go.AddComponent<TextMesh>();
            label.text = text;
            label.fontSize = 48;
            label.characterSize = 0.0025f * Size * scale;
            label.anchor = TextAnchor.MiddleCenter;
            label.color = new Color(0.9f, 0.9f, 0.95f, 1f);
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (label.font != null) go.GetComponent<MeshRenderer>().sharedMaterial = label.font.material;
            labels.Add(label);
        }

        private void LateUpdate()
        {
            // The labels face whoever looks.
            Camera cam = Camera.current != null ? Camera.current : Camera.main;
            if (cam == null) return;
            foreach (TextMesh label in labels)
                if (label != null) label.transform.rotation = Quaternion.LookRotation(label.transform.position - cam.transform.position, Vector3.up);
        }
    }

    /// <summary>
    /// Keeps one <see cref="PlotObject"/> in the scene for every plot drawn with an option that is a
    /// thing in the scene (<see cref="DrawOptions.IsSpatial"/>): under the detector when the plot is
    /// in the detector's frame, else standing in a row beside it. Called whenever the plots change.
    /// </summary>
    public static class PlotObjects
    {
        private const string HolderName = "Plots (generated)";
        private static readonly Dictionary<string, PlotObject> shown = new Dictionary<string, PlotObject>();

        public static IReadOnlyDictionary<string, PlotObject> Shown => shown;

        public static void Sync(IReadOnlyList<LiveHistogram> plots)
        {
            var wanted = new HashSet<string>();
            DetectorRenderer detector = null;
            foreach (DetectorRenderer one in DetectorRenderer.All) detector = one;
            int beside = 0;
            foreach (LiveHistogram plot in plots)
            {
                HistogramDef d = plot.Definition;
                if (plot.Problem != null || !d.ShowInScene || !DrawOptions.IsSpatial(d.Option, d.Dimensions)) continue;
                wanted.Add(d.Id);
                if (!shown.TryGetValue(d.Id, out PlotObject obj) || obj == null)
                {
                    var go = new GameObject("Plot " + d.Name) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                    obj = go.AddComponent<PlotObject>();
                    obj.PlotId = d.Id;
                    shown[d.Id] = obj;
                }
                obj.Show(plot.Histogram, d);
                Transform parent = detector != null ? detector.transform : null;
                if (obj.transform.parent != parent) obj.transform.SetParent(parent, false);
                if (d.InDetectorFrame)
                {
                    obj.transform.localPosition = Vector3.zero;
                    obj.transform.localRotation = Quaternion.identity;
                }
                else
                {
                    // In a row beside the detector, along the view's x, each a little apart.
                    float x = detector != null ? detector.LastReport.WorldBounds.extents.x + 2f : 2f;
                    obj.transform.localPosition = new Vector3(x + beside * (obj.Size + 1f), 0f, -obj.Size * 0.5f);
                    obj.transform.localRotation = Quaternion.identity;
                    beside++;
                }
            }
            var gone = new List<string>();
            foreach (KeyValuePair<string, PlotObject> pair in shown)
                if (!wanted.Contains(pair.Key) || pair.Value == null) gone.Add(pair.Key);
            foreach (string id in gone)
            {
                if (shown[id] != null) Object.DestroyImmediate(shown[id].gameObject);
                shown.Remove(id);
            }
        }
    }
}
