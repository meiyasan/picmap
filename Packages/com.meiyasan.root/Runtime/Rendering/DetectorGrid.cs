using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// Grids of the detector's own, on fixed planes and any number at once: the floor (across Y, at
    /// a height of its own, 0 unless set), the plane across the beam (Z) and the upright plane
    /// along it (X), both through the detector's origin. Unity's grid shows one plane at a time,
    /// follows the view and fades out as the view turns edge-on to it; these stay where they are,
    /// so the floor is always the floor. Spaced as Unity's grid is: a line every cell (the Scene
    /// view's grid size), every tenth stronger (Grid.shader). Drawn through the glass, under the tracks.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetectorGrid : MonoBehaviour
    {
        [Tooltip("The floor: a grid across Y, at the height below.")]
        [SerializeField] private bool floor = true;
        [Tooltip("A grid across the beam (Z), through the detector's origin.")]
        [SerializeField] private bool across;
        [Tooltip("An upright grid along the beam (across X), through the detector's origin.")]
        [SerializeField] private bool along;
        [Tooltip("Each camera shows the one plane that faces it, and only that: looking along the beam the grid across it, from above (or more from above than anything) the floor, from the side the upright one. Off: the planes switched on below.")]
        [SerializeField] private bool facingView = true;
        [Tooltip("Where the floor grid is, in metres up the world's Y.")]
        [SerializeField] private float floorHeight;
        [Tooltip("How strongly the lines are drawn.")]
        [SerializeField, Range(0f, 1f)] private float opacity = 0.45f;
        [Tooltip("Half the width of each grid, metres.")]
        [SerializeField] private float extent = 200f;
        [Tooltip("The size of a cell, metres: a line every cell, every tenth stronger. The editor keeps it to the Scene view's grid size.")]
        [SerializeField] private float cell = 1f;

        private const string GeneratedName = "Grid (generated)";
        private GameObject generated;
        private Mesh quad;
        private Material[] materials;
        private static readonly int AxisId = Shader.PropertyToID("_RVGridAxis"), LookId = Shader.PropertyToID("_RVGridLook"), CentreId = Shader.PropertyToID("_RVGridCentre");

        public bool Floor { get => floor; set { floor = value; Apply(); } }
        public bool Across { get => across; set { across = value; Apply(); } }
        public bool Along { get => along; set { along = value; Apply(); } }
        /// <summary>Each camera shows the one plane that faces it most (see <see cref="FacingAxis"/>) and no other; off, the fixed planes.</summary>
        public bool FacingView { get => facingView; set { facingView = value; Apply(); } }
        public float FloorHeight { get => floorHeight; set { floorHeight = value; Apply(); } }
        public float Opacity { get => opacity; set { opacity = Mathf.Clamp01(value); Apply(); } }
        /// <summary>The size of a cell, metres (a line every cell, every tenth stronger).</summary>
        public float Cell { get => cell; set { float next = Mathf.Max(1e-3f, value); if (Mathf.Approximately(next, cell)) return; cell = next; Apply(); } }
        /// <summary>True if any of the grids is drawn.</summary>
        public bool Any => floor || across || along || facingView;

        /// <summary>A camera that is shown no grid at all: the one a picture of the detector alone is taken with.</summary>
        public static Camera NotFor;

        /// <summary>How far above or below level a view must look for its grid to be the floor, degrees.</summary>
        public const float FloorFirstDegrees = 15f;

        /// <summary>
        /// The plane a camera looking this way is shown: 0 x, 1 y, 2 z. The floor first — whenever the
        /// view looks down (or up) by more than <see cref="FloorFirstDegrees"/> — and only a view
        /// nearly level gets an upright plane, the one across the beam (Z) or along it (X) that it
        /// faces more.
        /// </summary>
        public static int FacingAxis(Vector3 forward)
        {
            forward = forward.normalized;
            if (Mathf.Abs(forward.y) >= Mathf.Sin(FloorFirstDegrees * Mathf.Deg2Rad)) return 1;
            return Mathf.Abs(forward.x) > Mathf.Abs(forward.z) ? 0 : 2;
        }

        /// <summary>
        /// The axis an orthographic view looks straight along (within a degree): 0 x, 1 y, 2 z; -1
        /// if it does not. Such a view sees the plane across that axis, as Unity's own grid does in
        /// its End, Side and Top views, whatever plane is chosen.
        /// </summary>
        public static int AlignedAxis(Vector3 forward, bool orthographic)
        {
            if (!orthographic) return -1;
            forward = forward.normalized;
            float edge = Mathf.Cos(1f * Mathf.Deg2Rad);
            return Mathf.Abs(forward.x) >= edge ? 0 : Mathf.Abs(forward.y) >= edge ? 1 : Mathf.Abs(forward.z) >= edge ? 2 : -1;
        }

        /// <summary>Whether a camera looking this way draws the grid across an axis: one grid at a time while facing the view.</summary>
        public bool Shows(int axis, Vector3 forward) => Shows(axis, forward, false);

        /// <summary>The same, knowing whether the camera has perspective: a view straight along an axis without it sees that axis' plane.</summary>
        public bool Shows(int axis, Vector3 forward, bool orthographic)
        {
            if (facingView) return FacingAxis(forward) == axis;
            int aligned = AlignedAxis(forward, orthographic);
            if (aligned >= 0) return aligned == axis;
            return axis == 0 ? along : axis == 1 ? floor : across;
        }

        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            Apply();
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            Discard();
        }

        // Which planes this camera sees: the ones switched on, and the one that faces it. Decided
        // for each camera just before it draws, so that every view has its own.
        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (generated == null || !generated.activeSelf) return;
            Vector3 forward = camera.transform.forward;
            for (int axis = 0; axis < 3 && axis < generated.transform.childCount; axis++)
            {
                var plane = generated.transform.GetChild(axis).GetComponent<MeshRenderer>();
                if (plane != null) plane.enabled = camera != NotFor && Shows(axis, forward, camera.orthographic);
            }
        }

        // A change in the Inspector (or a reload) arrives in OnValidate, where no object may be
        // made: it is applied at the next update instead.
        private bool pending;
        private void OnValidate() => pending = true;
        private void Update()
        {
            if (!pending) return;
            pending = false;
            Apply();
        }

        /// <summary>Brings the drawn grids in line with the settings.</summary>
        public void Apply()
        {
            if (!isActiveAndEnabled) return;
            if (!Any)
            {
                if (generated != null) generated.SetActive(false);
                return;
            }
            Shader shader = Resources.Load<Shader>("RootView/Grid");
            if (shader == null) return;
            if (generated == null)
            {
                Transform old = transform.Find(GeneratedName);
                if (old != null) DestroyNow(old.gameObject);
                generated = new GameObject(GeneratedName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                generated.transform.SetParent(transform, false);
                quad = new Mesh { name = "Grid", hideFlags = HideFlags.DontSave };
                quad.SetVertices(new[] { new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(1, 0, 1), new Vector3(-1, 0, 1) });
                quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                quad.bounds = new Bounds(Vector3.zero, new Vector3(2, 0.01f, 2));
                materials = new Material[3];
                for (int axis = 0; axis < 3; axis++)
                {
                    var plane = new GameObject("XYZ"[axis] + " grid") { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                    plane.transform.SetParent(generated.transform, false);
                    plane.AddComponent<MeshFilter>().sharedMesh = quad;
                    var meshRenderer = plane.AddComponent<MeshRenderer>();
                    meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                    meshRenderer.receiveShadows = false;
                    materials[axis] = new Material(shader) { name = "XYZ"[axis] + " grid", hideFlags = HideFlags.DontSave };
                    materials[axis].SetFloat(AxisId, axis);
                    meshRenderer.sharedMaterial = materials[axis];
                }
            }
            generated.SetActive(true);
            // World-aligned and unscaled, whatever the detector's own transform: a metre is a metre.
            generated.transform.SetPositionAndRotation(transform.position, Quaternion.identity);
            generated.transform.localScale = new Vector3(1f / Mathf.Max(1e-6f, transform.lossyScale.x), 1f / Mathf.Max(1e-6f, transform.lossyScale.y), 1f / Mathf.Max(1e-6f, transform.lossyScale.z));
            Vector3 origin = transform.position;
            // Each plane is there if any camera may draw it; which camera does is decided as it draws.
            bool[] shown = { true, true, true }; // all three ready while any grid is on; which one a camera draws is decided as it draws
            for (int axis = 0; axis < 3; axis++)
            {
                Transform plane = generated.transform.GetChild(axis);
                plane.gameObject.SetActive(shown[axis]);
                // The quad lies across Y; turned to lie across X or Z.
                Quaternion turn = axis == 0 ? Quaternion.Euler(0, 0, 90) : axis == 2 ? Quaternion.Euler(90, 0, 0) : Quaternion.identity;
                Vector3 at = axis == 1 ? new Vector3(origin.x, floorHeight, origin.z) : origin;
                plane.SetPositionAndRotation(at, turn);
                plane.localScale = new Vector3(extent, 1f, extent);
                materials[axis].SetVector(LookId, new Vector4(opacity, extent, cell, 0f));
                materials[axis].SetVector(CentreId, origin);
            }
        }

        private void Discard()
        {
            if (generated != null) DestroyNow(generated);
            if (quad != null) DestroyNow(quad);
            if (materials != null) foreach (Material material in materials) if (material != null) DestroyNow(material);
            generated = null;
            quad = null;
            materials = null;
        }

        private static void DestroyNow(Object thing)
        {
            if (Application.isPlaying) Destroy(thing);
            else DestroyImmediate(thing);
        }
    }
}
