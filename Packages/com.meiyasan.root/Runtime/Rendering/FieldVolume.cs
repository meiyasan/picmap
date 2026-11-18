using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>How a field is drawn.</summary>
    public enum FieldLook
    {
        /// <summary>Lines of equal strength on a slice through the axis.</summary>
        Isolines = 0,
        /// <summary>A faint volume, denser and brighter where the field is stronger.</summary>
        Haze = 1,
        Both = 2,
    }

    /// <summary>Which slice the isolines are drawn on.</summary>
    public enum FieldSlicePlane
    {
        /// <summary>Through the axis and turned to face whoever looks: on the faces of a section through the axis.</summary>
        FacingViewer = 0,
        /// <summary>The plane of x and z.</summary>
        Horizontal = 1,
        /// <summary>The plane of y and z.</summary>
        Vertical = 2,
        /// <summary>
        /// On the section's two cut faces: the half-planes through the axis at the wedge's edges, turning
        /// with the wedge (and with the camera, while it follows). With no wedge cut about the beam axis,
        /// the plane of x and z.
        /// </summary>
        CutFaces = 3,
    }

    /// <summary>
    /// Shows a magnetic field in the scene, as isolines — lines of equal strength on a slice
    /// through the field's axis, every so many tesla — or as a haze: a faint volume, coloured by the field's strength through
    /// the palette and denser where the field is stronger, drawn where the field is and hidden by
    /// whatever of the detector is in front of it. Cut the detector open and the field in its bore
    /// is seen.
    ///
    /// It sits on the detector's object, so that a field given in the detector's frame lands where
    /// the detector is. A map symmetric about the axis is handed to the shader exactly as it is, as
    /// an (r, z) picture; any other field is sampled on a box.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class FieldVolume : MonoBehaviour
    {
        private const string DrawnName = "Field (generated)", SliceName = "Field isolines (generated)";
        private static readonly int IsoId = Shader.PropertyToID("_RVFieldIso"), SliceId = Shader.PropertyToID("_RVFieldSlice"), DetectorToWorldId = Shader.PropertyToID("_RVFieldDetectorToWorld");
        private static readonly int MapId = Shader.PropertyToID("_RVFieldMap"), Map3DId = Shader.PropertyToID("_RVFieldMap3D");
        private static readonly int GridId = Shader.PropertyToID("_RVFieldGrid"), BoxMinId = Shader.PropertyToID("_RVFieldBoxMin"), BoxMaxId = Shader.PropertyToID("_RVFieldBoxMax");
        private static readonly int OriginId = Shader.PropertyToID("_RVFieldOrigin"), LookId = Shader.PropertyToID("_RVFieldLook"), WorldToDetectorId = Shader.PropertyToID("_RVFieldWorldToDetector");

        [Tooltip("How dense the field looks. 0: not drawn.")]
        [SerializeField, Range(0f, 1f)] private float opacity = 0.35f;

        [Tooltip("Field weaker than this fraction of the strongest is not drawn.")]
        [SerializeField, Range(0f, 0.5f)] private float floor = 0.03f;

        [Tooltip("The strength shown as the top of the colour scale, tesla. 0: the field's own largest.")]
        [SerializeField, Min(0f)] private float fullScale;

        [Tooltip("Off: the field is not drawn (it is still there to be read and to bend tracks).")]
        [SerializeField] private bool visible = true;
        [SerializeField] private FieldLook look = FieldLook.Isolines;
        [Tooltip("Tesla between one isoline and the next.")]
        [SerializeField, Min(0.001f)] private float isoStep = 0.25f;
        [Tooltip("Width of an isoline, in pixels.")]
        [SerializeField, Range(0.5f, 6f)] private float isoWidth = 1.5f;
        [Tooltip("How strongly the slice is washed with the field's colour between the lines.")]
        [SerializeField, Range(0f, 1f)] private float sliceWash;
        [Tooltip("How strongly the isolines show where the detector is in front of them.")]
        [SerializeField, Range(0f, 1f)] private float sliceHiddenOpacity = 0.2f;
        [SerializeField] private FieldSlicePlane slicePlane = FieldSlicePlane.FacingViewer;

        public bool Visible { get => visible; set { visible = value; Apply(); } }
        public FieldLook Look { get => look; set { look = value; Apply(); } }
        public float IsoStep { get => isoStep; set { isoStep = Mathf.Max(0.001f, value); Apply(); } }
        public float IsoWidth { get => isoWidth; set { isoWidth = Mathf.Clamp(value, 0.5f, 6f); Apply(); } }
        public float SliceWash { get => sliceWash; set { sliceWash = Mathf.Clamp01(value); Apply(); } }
        public float SliceHiddenOpacity { get => sliceHiddenOpacity; set { sliceHiddenOpacity = Mathf.Clamp01(value); Apply(); } }
        public FieldSlicePlane SlicePlane { get => slicePlane; set { slicePlane = value; Apply(); } }

        /// <summary>The strengths the isolines are drawn at, tesla: every <see cref="IsoStep"/> up to the top of the scale.</summary>
        public System.Collections.Generic.List<float> IsoLevels
        {
            get
            {
                var levels = new System.Collections.Generic.List<float>();
                for (int k = 1; k * isoStep <= ScaleTop * 1.0001f && levels.Count < 400; k++) levels.Add(k * isoStep);
                return levels;
            }
        }

        public float Opacity { get => opacity; set { opacity = Mathf.Clamp01(value); Apply(); } }
        public float Floor { get => floor; set { floor = Mathf.Clamp(value, 0f, 0.5f); Apply(); } }
        public float FullScale { get => fullScale; set { fullScale = Mathf.Max(0f, value); Apply(); } }

        /// <summary>The field shown; null if none.</summary>
        public IField Field { get; private set; }
        /// <summary>The top of the colour scale, tesla.</summary>
        public float ScaleTop => fullScale > 0f ? fullScale : (float)(Field != null ? Field.MaxStrength : 1.0);
        /// <summary>The box the field is drawn in, in the detector's frame, cm.</summary>
        public Vec3 BoxMin { get; private set; }
        public Vec3 BoxMax { get; private set; }
        /// <summary>How the field was handed to the shader, for a panel.</summary>
        public string Drawn { get; private set; } = "nothing";

        private GameObject drawn, slice;
        private Material material, sliceMaterial;
        private Mesh sliceMesh;
        private Texture texture;

        private void OnEnable() => RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            Discard();
        }

        private void Discard()
        {
            if (texture != null) DestroyGenerated(texture);
            if (material != null) DestroyGenerated(material);
            if (sliceMaterial != null) DestroyGenerated(sliceMaterial);
            if (sliceMesh != null) DestroyGenerated(sliceMesh);
            texture = null;
            material = sliceMaterial = null;
            sliceMesh = null;
            if (drawn != null) DestroyGenerated(drawn);
            if (slice != null) DestroyGenerated(slice);
            drawn = slice = null;
            for (int i = transform.childCount - 1; i >= 0; i--)
                if (transform.GetChild(i).name == DrawnName || transform.GetChild(i).name == SliceName) DestroyGenerated(transform.GetChild(i).gameObject);
            Drawn = "nothing";
        }

        private static void DestroyGenerated(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        /// <summary>World position to the detector's frame (cm): the matrix the shader is given.</summary>
        public Matrix4x4 WorldToDetector =>
            Matrix4x4.Scale(new Vector3(-1f, 1f, 1f) / (float)DetectorFrame.MetresPerCentimetre) * transform.worldToLocalMatrix;

        /// <summary>The field's strength at a point of the world, tesla, through the same mapping the shader uses.</summary>
        public double StrengthAtWorld(Vector3 world)
        {
            if (Field == null) return 0;
            Vector3 p = WorldToDetector.MultiplyPoint3x4(world);
            return Field.At(new Vec3(p.x, p.y, p.z)).Magnitude;
        }

        /// <summary>
        /// Shows a field. <paramref name="within"/> is where to look for it if it does not say
        /// itself where it is (a uniform field has no edge): the detector's box, cm.
        /// </summary>
        public void Show(IField field, Vec3 withinMin, Vec3 withinMax)
        {
            Discard();
            Field = field;
            if (field == null || field.MaxStrength <= 0) return;
            Shader shader = Resources.Load<Shader>("RootView/FieldVolume");
            if (shader == null) return;
            material = new Material(shader) { name = "Field", hideFlags = HideFlags.DontSave };
            Shader sliceShader = Resources.Load<Shader>("RootView/FieldSlice");
            if (sliceShader != null) sliceMaterial = new Material(sliceShader) { name = "Field isolines", hideFlags = HideFlags.DontSave };

            var grid = field as GridField;
            if (grid != null && grid.Kind == FieldGridKind.Cylindrical) ShowCylindrical(grid);
            else ShowSampled(field, grid, withinMin, withinMax);

            drawn = new GameObject(DrawnName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
            drawn.transform.SetParent(transform, false);
            // A unit cube stretched over the box: its far faces are what the shader starts from.
            Vec3 centre = (BoxMin + BoxMax) * 0.5, size = BoxMax - BoxMin;
            drawn.transform.localPosition = DetectorFrame.Point(centre);
            drawn.transform.localScale = new Vector3((float)size.X, (float)size.Y, (float)size.Z) * (float)DetectorFrame.MetresPerCentimetre;
            drawn.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var meshRenderer = drawn.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;

            if (sliceMaterial != null)
            {
                // The slice: four corners the shader places; its bounds are the field's box, wherever it is turned.
                slice = new GameObject(SliceName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                slice.transform.SetParent(transform, false);
                slice.transform.localPosition = drawn.transform.localPosition;
                slice.transform.localScale = drawn.transform.localScale;
                sliceMesh = new Mesh { name = "Field slice", hideFlags = HideFlags.DontSave };
                // Two quads the shader places: the whole slice is the first; on the cut faces each is one face.
                sliceMesh.SetVertices(new Vector3[8]);
                sliceMesh.SetUVs(0, new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(-1, 0), new Vector2(1, 0), new Vector2(-1, 1), new Vector2(1, 1) });
                sliceMesh.SetUVs(1, new[] { Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.right, Vector2.right, Vector2.right, Vector2.right });
                sliceMesh.SetTriangles(new[] { 0, 1, 2, 1, 3, 2, 4, 5, 6, 5, 7, 6 }, 0, false);
                sliceMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1.5f);
                slice.AddComponent<MeshFilter>().sharedMesh = sliceMesh;
                var sliceRenderer = slice.AddComponent<MeshRenderer>();
                sliceRenderer.sharedMaterial = sliceMaterial;
                sliceRenderer.shadowCastingMode = ShadowCastingMode.Off;
                sliceRenderer.receiveShadows = false;
                sliceRenderer.lightProbeUsage = LightProbeUsage.Off;
            }
            Apply();
        }

        // Both ways of drawing read the same pictures of the field.
        private void SetOnBoth(int id, Texture value)
        {
            material.SetTexture(id, value);
            if (sliceMaterial != null) sliceMaterial.SetTexture(id, value);
        }

        private void SetOnBoth(int id, Vector4 value)
        {
            material.SetVector(id, value);
            if (sliceMaterial != null) sliceMaterial.SetVector(id, value);
        }

        private void KeywordOnBoth(string keyword, bool on)
        {
            if (on)
            {
                material.EnableKeyword(keyword);
                if (sliceMaterial != null) sliceMaterial.EnableKeyword(keyword);
            }
            else
            {
                material.DisableKeyword(keyword);
                if (sliceMaterial != null) sliceMaterial.DisableKeyword(keyword);
            }
        }

        // The map as it is: one texel per grid point, strength in tesla.
        private void ShowCylindrical(GridField grid)
        {
            GridAxis r = grid.Axes[0], z = grid.Axes[1];
            float[] br = grid.Component(0), bz = grid.Component(1);
            var picture = new Texture2D(r.Count, z.Count, TextureFormat.RFloat, false, true)
            {
                name = "Field (r, z)", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            var values = new float[r.Count * z.Count];
            double threshold = floor * grid.MaxStrength / System.Math.Max(1e-12, System.Math.Abs(grid.Scale));
            int farthestR = 1, lowestZ = z.Count - 1, highestZ = 0;
            for (int i = 0; i < r.Count; i++)
                for (int k = 0; k < z.Count; k++)
                {
                    int from = i * z.Count + k;
                    float strength = Mathf.Sqrt(br[from] * br[from] + bz[from] * bz[from]);
                    values[k * r.Count + i] = strength; // rows are z, columns r
                    if (strength < threshold) continue;
                    if (i > farthestR) farthestR = i;
                    if (k < lowestZ) lowestZ = k;
                    if (k > highestZ) highestZ = k;
                }
            picture.SetPixelData(values, 0);
            picture.Apply(false, true);
            texture = picture;
            SetOnBoth(MapId, picture);
            KeywordOnBoth("RV_FIELD_3D", false);
            // Where the grid's first and last points are, so that a texel's centre is its point.
            SetOnBoth(GridId, new Vector4((float)r.Min, (float)r.Max, (float)z.Min, (float)z.Max));
            SetOnBoth(OriginId, new Vector4((float)grid.Origin.X, (float)grid.Origin.Y, (float)grid.Origin.Z, (float)System.Math.Abs(grid.Scale)));
            // The box holds everything strong enough to be drawn, and no more: fewer wasted steps.
            double reach = r.At(Mathf.Min(farthestR + 1, r.Count - 1));
            double low = z.At(Mathf.Max(lowestZ - 1, 0)), high = z.At(Mathf.Min(highestZ + 1, z.Count - 1));
            if (low >= high) { low = z.Min; high = z.Max; }
            BoxMin = grid.Origin + new Vec3(-reach, -reach, low);
            BoxMax = grid.Origin + new Vec3(reach, reach, high);
            Drawn = $"the map's own {r.Count} × {z.Count} points; drawn within r < {reach / 100:F2} m, z from {low / 100:F2} to {high / 100:F2} m";
        }

        // Any other field: its strength sampled on a box.
        private void ShowSampled(IField field, GridField grid, Vec3 withinMin, Vec3 withinMax)
        {
            Vec3 min = withinMin, max = withinMax;
            if (grid != null)
            {
                min = grid.Origin + new Vec3(grid.Axes[0].Min, grid.Axes[1].Min, grid.Axes[2].Min);
                max = grid.Origin + new Vec3(grid.Axes[0].Max, grid.Axes[1].Max, grid.Axes[2].Max);
            }
            else if (field is UniformField uniform && !double.IsInfinity(uniform.Radius) && !double.IsInfinity(uniform.HalfLength))
            {
                // A little beyond its edge, so that the edge is inside the picture.
                double r = uniform.Radius * 1.05, h = uniform.HalfLength * 1.05;
                min = new Vec3(-r, -r, -h);
                max = new Vec3(r, r, h);
            }
            const int nx = 64, ny = 64, nz = 128;
            var picture = new Texture3D(nx, ny, nz, TextureFormat.RFloat, false)
            {
                name = "Field (x, y, z)", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            var values = new float[nx * ny * nz];
            Vec3 size = max - min;
            for (int k = 0; k < nz; k++)
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        var p = new Vec3(min.X + size.X * i / (nx - 1), min.Y + size.Y * j / (ny - 1), min.Z + size.Z * k / (nz - 1));
                        values[(k * ny + j) * nx + i] = (float)field.At(p).Magnitude;
                    }
            picture.SetPixelData(values, 0);
            picture.Apply(false, true);
            texture = picture;
            SetOnBoth(Map3DId, picture);
            KeywordOnBoth("RV_FIELD_3D", true);
            SetOnBoth(OriginId, new Vector4(0f, 0f, 0f, 1f));
            BoxMin = min;
            BoxMax = max;
            Drawn = $"sampled at {nx} × {ny} × {nz} points of a box {size.X / 100:F1} × {size.Y / 100:F1} × {size.Z / 100:F1} m";
        }

        private void Apply()
        {
            if (material == null) return;
            SetOnBoth(BoxMinId, new Vector4((float)BoxMin.X, (float)BoxMin.Y, (float)BoxMin.Z, 0f));
            SetOnBoth(BoxMaxId, new Vector4((float)BoxMax.X, (float)BoxMax.Y, (float)BoxMax.Z, 0f));
            SetOnBoth(LookId, new Vector4(opacity, floor, ScaleTop, 0f));
            if (sliceMaterial != null)
            {
                sliceMaterial.SetVector(IsoId, new Vector4(isoStep, isoWidth, sliceWash, sliceHiddenOpacity));
                sliceMaterial.SetVector(SliceId, new Vector4((float)slicePlane, 0f, 0f, 0f));
            }
            if (drawn != null) drawn.SetActive(visible && look != FieldLook.Isolines && opacity > 0.001f);
            if (slice != null) slice.SetActive(visible && look != FieldLook.Haze);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (material == null) return;
            Matrix4x4 toDetector = WorldToDetector;
            material.SetMatrix(WorldToDetectorId, toDetector);
            if (sliceMaterial != null)
            {
                sliceMaterial.SetMatrix(WorldToDetectorId, toDetector);
                sliceMaterial.SetMatrix(DetectorToWorldId, toDetector.inverse);
            }
            RootPalette.Publish();
        }
    }
}
