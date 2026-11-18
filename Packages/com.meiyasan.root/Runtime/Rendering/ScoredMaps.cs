using RootView.Physics;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>How a scored map is painted on the detector.</summary>
    [System.Serializable]
    public sealed class ScoredLook
    {
        /// <summary>A logarithmic colour bar (dose and fluence span decades); off: linear.</summary>
        public bool Log = true;
        /// <summary>The colour bar's ends, in shown units (value × the field's scale). Below the lower end the solid's own colour shows.</summary>
        public double Low = 1e-6, High = 1;
        /// <summary>How much of a surface's colour the map replaces (1: all of it).</summary>
        public float Opacity = 0.9f;
        /// <summary>Contour lines: so many levels per decade on a logarithmic bar, across the bar on a linear one; 0 none.</summary>
        public int Contours;
    }

    /// <summary>
    /// Paints a scored map on the detector: every fragment of every solid — outer surfaces and cut faces
    /// alike, a cut face being a cross-section of material, where dose is read — looks its own place up
    /// in the map, in the detector's frame, and takes the colour of its value through ROOT's palette.
    /// Nearest cell, no interpolation: what is seen is what was scored. Where the map has no value, or
    /// one below the colour bar, the solid keeps its own colour.
    /// </summary>
    public static class ScoredMaps
    {
        private static readonly int On = Shader.PropertyToID("_RVScored");
        private static readonly int Grid = Shader.PropertyToID("_RVScoredGrid");
        private static readonly int Min = Shader.PropertyToID("_RVScoredMin");
        private static readonly int Max = Shader.PropertyToID("_RVScoredMax");
        private static readonly int Size = Shader.PropertyToID("_RVScoredSize");
        private static readonly int ValuesId = Shader.PropertyToID("_RVScoredValues");

        private static Texture3D values;

        /// <summary>The map painted now, or null.</summary>
        public static ScoredField Shown { get; private set; }
        public static ScoredLook Look { get; private set; } = new ScoredLook();
        /// <summary>Cells the texture has along each axis, and whether the map was laid on a uniform grid to make it (non-uniform edges).</summary>
        public static Vector3Int TextureCells { get; private set; }
        public static bool Resampled { get; private set; }

        /// <summary>Paints <paramref name="field"/> on the detector (null: none).</summary>
        public static void Show(ScoredField field, ScoredLook look)
        {
            Look = look ?? new ScoredLook();
            if (!ReferenceEquals(field, Shown))
            {
                Shown = field;
                Upload(field);
            }
            Apply();
        }

        public static void Hide() => Show(null, Look);

        /// <summary>The look changed (range, scale, opacity): only the shader's numbers are set again.</summary>
        public static void Apply()
        {
            ScoredField f = Shown;
            if (f == null || values == null)
            {
                Shader.SetGlobalVector(On, Vector4.zero);
                return;
            }
            double low = Look.Log ? System.Math.Max(Look.Low, 1e-300) : Look.Low;
            double high = System.Math.Max(Look.High, low * (Look.Log ? 1.0001 : 1) + (Look.Log ? 0 : 1e-30));
            // The stored values are multiplied by the scale for showing: the bar's ends are divided by it instead.
            double scale = f.Scale != 0 ? f.Scale : 1;
            Shader.SetGlobalVector(On, new Vector4(1f, Look.Log ? 1f : 0f, (float)(low / scale), (float)(high / scale)));
            Shader.SetGlobalVector(Grid, new Vector4(f.Grid == ScoredGrid.Cylindrical ? 1f : 0f, Mathf.Clamp01(Look.Opacity), Mathf.Max(0, Look.Contours), 0f));
            Shader.SetGlobalVector(Min, new Vector4((float)(f.Edges0[0] + (f.Grid == ScoredGrid.Cartesian ? f.Origin.X : 0)), (float)(f.Edges1[0] + (f.Grid == ScoredGrid.Cartesian ? f.Origin.Y : 0)), (float)(f.Edges2[0] + f.Origin.Z), 0f));
            Shader.SetGlobalVector(Max, new Vector4((float)(f.Edges0[f.N0] + (f.Grid == ScoredGrid.Cartesian ? f.Origin.X : 0)), (float)(f.Edges1[f.N1] + (f.Grid == ScoredGrid.Cartesian ? f.Origin.Y : 0)), (float)(f.Edges2[f.N2] + f.Origin.Z), 0f));
            // a cylindrical grid's axis: through (Origin.x, Origin.y), along z
            Shader.SetGlobalVector(Size, new Vector4(TextureCells.x, TextureCells.y, TextureCells.z, f.Grid == ScoredGrid.Cylindrical ? 1f : 0f));
            Shader.SetGlobalVector(Shader.PropertyToID("_RVScoredAxis"), new Vector4((float)f.Origin.X, (float)f.Origin.Y, 0f, 0f));
            Shader.SetGlobalTexture(ValuesId, values);
            RootPalette.Publish();
        }

        private static bool UniformEdges(double[] edges)
        {
            double step = (edges[edges.Length - 1] - edges[0]) / (edges.Length - 1);
            for (int i = 1; i < edges.Length; i++) if (System.Math.Abs(edges[i] - edges[0] - i * step) > 1e-6 * System.Math.Abs(step)) return false;
            return true;
        }

        // The values as a 3D texture of single floats, one texel a cell. Edges that are not uniform are
        // laid on a uniform grid fine enough for the narrowest bin (nearest cell, at most 512 along an axis).
        private static void Upload(ScoredField f)
        {
            if (values != null) Object.DestroyImmediate(values);
            values = null;
            Resampled = false;
            if (f == null) return;
            int[] n = { f.N0, f.N1, f.N2 };
            double[][] edges = { f.Edges0, f.Edges1, f.Edges2 };
            for (int a = 0; a < 3; a++)
            {
                if (UniformEdges(edges[a])) continue;
                double narrowest = double.MaxValue;
                for (int i = 1; i < edges[a].Length; i++) narrowest = System.Math.Min(narrowest, edges[a][i] - edges[a][i - 1]);
                n[a] = Mathf.Clamp((int)System.Math.Ceiling((edges[a][edges[a].Length - 1] - edges[a][0]) / narrowest), 1, 512);
                Resampled = true;
            }
            TextureCells = new Vector3Int(n[0], n[1], n[2]);
            var data = new float[n[0] * n[1] * n[2]];
            int[][] cellOf = new int[3][];
            for (int a = 0; a < 3; a++)
            {
                cellOf[a] = new int[n[a]];
                for (int t = 0; t < n[a]; t++)
                {
                    double at = edges[a][0] + (t + 0.5) * (edges[a][edges[a].Length - 1] - edges[a][0]) / n[a];
                    int cell = 0;
                    while (cell + 1 < edges[a].Length - 1 && at >= edges[a][cell + 1]) cell++;
                    cellOf[a][t] = cell;
                }
            }
            for (int k = 0; k < n[2]; k++)
                for (int j = 0; j < n[1]; j++)
                    for (int i = 0; i < n[0]; i++)
                    {
                        float v = f.Values[f.Index(cellOf[0][i], cellOf[1][j], cellOf[2][k])];
                        data[i + n[0] * (j + n[1] * k)] = float.IsNaN(v) || float.IsInfinity(v) ? 0f : v;
                    }
            values = new Texture3D(n[0], n[1], n[2], TextureFormat.RFloat, false)
            {
                name = "RootView scored map", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            values.SetPixelData(data, 0);
            values.Apply(false, false);
        }
    }
}
