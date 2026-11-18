using System;
using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    public enum ViewAxis
    {
        /// <summary>The detector's longest extent: the beam line, for a collider detector.</summary>
        Auto = 0,
        X = 1,
        Y = 2,
        Z = 3,
    }

    /// <summary>
    /// What the section cuts along, chosen by axes of the detector's frame. One axis: a wedge about
    /// that axis (an opening angle, turned by a rotation). Two axes: the plane they span, moved
    /// along the third by an offset. None: a wedge about the view's own axis.
    /// </summary>
    [Flags]
    public enum SectionAxes
    {
        Auto = 0,
        X = 1,
        Y = 2,
        Z = 4,
        XY = X | Y,
        YZ = Y | Z,
        ZX = Z | X,
    }

    /// <summary>
    /// The ways of opening a detector to look inside.
    ///
    /// <b>Sectional view</b> removes a wedge about an axis: an opening angle from 0 to 360 degrees
    /// and a rotation. By default the wedge follows the camera — each camera sees the cut turned
    /// toward itself, and the rotation is measured from there; with following off the wedge stays
    /// where it is in the detector and the rotation is measured from the detector's own axes.
    ///
    /// <b>Camera cut</b> removes everything nearer the eye than a plane across the view, a chosen
    /// distance in front of the camera: moving into the detector slices it open where one looks.
    ///
    /// <b>Cut objects</b> (<see cref="DetectorCut"/>, on any object in the scene) remove what is
    /// inside a sphere centred on that object, and move with it.
    ///
    /// Whichever way a solid is cut, it shows its cross-section, in its own colour.
    ///
    /// <b>Exploded view</b> moves the subsystems apart along the same axis, by one amount. Where
    /// each goes is worked out from what the detector is: parts lying to one side of the centre
    /// (endcaps, forward detectors) move outward in order; parts that surround the centre and nest
    /// inside each other (barrel layers) telescope, each inner layer further, so every layer shows.
    ///
    /// The axis is found, not asked for: the detector's longest extent.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(DetectorRenderer))]
    public sealed class DetectorView : MonoBehaviour
    {
        private static readonly int WorldToDetectorId = Shader.PropertyToID("_RVWorldToDetector");
        private static readonly int SectionId = Shader.PropertyToID("_RVSection");
        private static readonly int SectionOriginId = Shader.PropertyToID("_RVSectionOrigin");
        private static readonly int CameraCutId = Shader.PropertyToID("_RVCameraCut");
        private static readonly int SpheresId = Shader.PropertyToID("_RVSpheres");
        private static readonly Vector4[] NoSpheres = new Vector4[DetectorCut.Limit];
        private static readonly int CutShapesId = Shader.PropertyToID("_RVCutShapes"), CutToLocalId = Shader.PropertyToID("_RVCutToLocal");
        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly int InsideCountId = Shader.PropertyToID("_RVInsideCount");
        private static readonly int NearestBackId = Shader.PropertyToID("_RVNearestBack");
        private static readonly int InsideSizeId = Shader.PropertyToID("_RVInsideSize");
        private static readonly int InsideViewProjectionId = Shader.PropertyToID("_RVInsideViewProjection");
        private static readonly int CameraPositionId = Shader.PropertyToID("_RVCameraPosition");
        private static readonly int CameraForwardId = Shader.PropertyToID("_RVCameraForward");
        private const string SectionKeyword = "RV_SECTION";
        private const string InsidePass = "RVInside";

        [SerializeField] private ViewAxis axis = ViewAxis.Auto;

        [Tooltip("The axis the exploded view moves the parts along. Auto: the detector's longest extent, the beam line.")]
        [SerializeField] private ViewAxis explodeAxis = ViewAxis.Auto;

        [Tooltip("Remove a wedge about the axis.")]
        [SerializeField] private bool sectional;

        [Tooltip("Angle of the wedge removed, in degrees. 180 cuts the detector in half through its axis.")]
        [SerializeField, Range(0f, 360f)] private float openingDegrees = 90f;

        [Tooltip("The wedge turns to face each camera. Off: it stays where it is in the detector.")]
        [SerializeField] private bool followCamera = true;

        [Tooltip("Not following the camera: where the wedge's fixed edge is, in degrees about the axis, from the detector's own axes.")]
        [SerializeField, Range(-180f, 180f)] private float rotationDegrees;

        [Tooltip("Following the camera: how far the wedge's middle is turned from the camera's side, in degrees. 0 opens it straight toward the viewer.")]
        [SerializeField, Range(-180f, 180f)] private float followOffsetDegrees;

        [Tooltip("Not following the camera: which way the wedge opens from its fixed edge, +1 or -1 (the ± of the opening).")]
        [SerializeField] private int openingSide = 1;

        [Tooltip("What the section cuts along. One axis: a wedge about it. Two axes: the plane they span. None: a wedge about the view's axis.")]
        [SerializeField] private SectionAxes sectionAxes = SectionAxes.Auto;

        [Tooltip("Where the section's plane is along its normal, in metres in the detector's frame.")]
        [SerializeField] private float planeOffset;

        [Tooltip("Remove the other side of the section's plane.")]
        [SerializeField] private bool planeFlip;

        [Tooltip("Draw the outline of what the cuts removed, dashed: where the detector was.")]
        [SerializeField] private bool outlineRemoved;

        [Tooltip("With the outline: also the outline of each subsystem inside what was removed, darker, not only the outside of the whole.")]
        [SerializeField] private bool outlineInner = true;

        [Tooltip("How strongly the outline of what was removed is drawn.")]
        [SerializeField, Range(0f, 1f)] private float outlineOpacity = 0.8f;

        [Tooltip("The colour of the outline of what was removed.")]
        [SerializeField] private Color outlineColour = Color.white;

        [Tooltip("Length of one dash and its gap together, in pixels.")]
        [SerializeField, Range(3f, 60f)] private float outlineDash = 9f;

        [Tooltip("Remove everything nearer the eye than a plane across the view.")]
        [SerializeField] private bool cameraCut;

        [Tooltip("How far in front of the camera that plane is, in metres. For an orthographic camera, which has no eye: how deep into the detector, from its nearest point along the view.")]
        [SerializeField, Min(0f)] private float cameraCutDistance = 1f;

        [Tooltip("Move the subsystems apart along the axis.")]
        [SerializeField] private bool exploded;

        [Tooltip("How far apart: 0 is the assembled detector.")]
        [SerializeField, Range(0f, MaxSeparation)] private float separation = 0.6f;

        [Tooltip("How long the parts take to come apart, or back together, in seconds. 0: at once.")]
        [SerializeField, Range(0f, MaxExplosionSeconds)] private float explosionSeconds = DefaultExplosionSeconds;

        /// <summary>The widest the exploded view goes: a hundred times the spacing it has at 1.</summary>
        public const float MaxSeparation = 100f;

        private DetectorRenderer detector;
        private CommandBuffer insideImages;
        private bool insideImagesHeld;
        private bool drawingBothFaces;
        private Vec3 lastCameraDetector = new Vec3(0, 0, 1);
        private bool sawCamera;

        public ViewAxis Axis { get => axis; set { axis = value; Apply(); } }

        /// <summary>
        /// The axis the exploded view moves the parts along. Its own, and not the axis a section is
        /// cut about: a detector cut about x is still taken apart along its beam. Auto is the
        /// detector's longest extent — the beam line.
        /// </summary>
        public ViewAxis ExplodeAxis { get => explodeAxis; set { explodeAxis = value; Apply(); } }

        /// <summary>
        /// The exploded view switched on or off by hand. Switched on with no separation set it would
        /// show nothing, and look broken: it is then given some.
        /// </summary>
        public void SwitchExploded(bool on)
        {
            if (on && separation <= 0f) separation = 0.6f;
            Exploded = on;
        }

        /// <summary>The axis the parts move apart along: 0 x, 1 y, 2 z.</summary>
        public int ExplodeAxisResolved => explodeAxis != ViewAxis.Auto ? (int)explodeAxis - 1 : LongestAxis;
        public bool Sectional { get => sectional; set { sectional = value; Apply(); } }
        /// <summary>The shader keyword that turns the section on.</summary>
        public const string Keyword = SectionKeyword;
        public float OpeningDegrees { get => openingDegrees; set { openingDegrees = Mathf.Clamp(value, 0f, 360f); Apply(); } }
        /// <summary>
        /// On: the wedge faces whoever looks, its middle at the camera's azimuth plus the rotation,
        /// opening evenly to both sides. Off: one edge is fixed in the detector at the rotation (the
        /// reference) and the wedge opens from it by the opening, toward <see cref="OpeningSide"/>.
        /// Each has its own origin (<see cref="RotationDegrees"/>): the offset from the viewer's side
        /// while following, the fixed edge's azimuth while not. Switching Follow on sets the offset to
        /// 0, the wedge opening toward the viewer; the fixed edge is kept for when it is switched off.
        /// </summary>
        public bool FollowCamera
        {
            get => followCamera;
            set
            {
                if (value == followCamera) return;
                // One origin per mode. The fixed edge is the user's own number and switching never
                // touches it (recomputing it on the switch overwrote an origin typed by hand). Sharing
                // one number made a fixed edge at 86 degrees turn a following wedge 86 degrees away.
                followCamera = value;
                // Following starts facing the viewer: the opening set toward whoever looks, as wide as it is.
                if (followCamera) followOffsetDegrees = 0f;
                Apply();
            }
        }

        /// <summary>The origin of the mode in use: <see cref="FollowOffsetDegrees"/> while following, <see cref="ReferenceDegrees"/> while not.</summary>
        public float RotationDegrees
        {
            get => followCamera ? followOffsetDegrees : rotationDegrees;
            set { if (followCamera) FollowOffsetDegrees = value; else ReferenceDegrees = value; }
        }

        /// <summary>Not following: the fixed edge's azimuth about the axis, degrees.</summary>
        public float ReferenceDegrees { get => rotationDegrees; set { rotationDegrees = Mathf.Repeat(value + 180f, 360f) - 180f; Apply(); } }

        /// <summary>Following: the wedge's middle turned this far from the viewer's side, degrees.</summary>
        public float FollowOffsetDegrees { get => followOffsetDegrees; set { followOffsetDegrees = Mathf.Repeat(value + 180f, 360f) - 180f; Apply(); } }

        /// <summary>Not following: which way round the wedge opens from its fixed edge (+1 the way azimuth grows, -1 the other).</summary>
        public int OpeningSide { get => openingSide < 0 ? -1 : 1; set { openingSide = value < 0 ? -1 : 1; Apply(); } }

        /// <summary>The azimuth of a fixed wedge's moving edge, radians: where the opening ends.</summary>
        public double FarEdgeAzimuth => rotationDegrees * Math.PI / 180 + OpeningSide * openingDegrees * Math.PI / 180;
        public bool CameraCut { get => cameraCut; set { cameraCut = value; Apply(); } }
        public float CameraCutDistance { get => cameraCutDistance; set { cameraCutDistance = Mathf.Max(0f, value); Apply(); } }

        /// <summary>
        /// What the section cuts along. All three axes at once name nothing that can be cut along,
        /// and are taken as none.
        /// </summary>
        public SectionAxes SectionAxes
        {
            get => sectionAxes;
            set
            {
                sectionAxes = value & (SectionAxes.X | SectionAxes.Y | SectionAxes.Z);
                if (sectionAxes == (SectionAxes.X | SectionAxes.Y | SectionAxes.Z)) sectionAxes = SectionAxes.Auto;
                Apply();
            }
        }

        /// <summary>The choice of axes after one of them is clicked: never more than two, a third taking the place of the earlier of the others.</summary>
        public static SectionAxes ToggledAxes(SectionAxes now, SectionAxes clicked)
        {
            SectionAxes next = now ^ clicked;
            if (next == (SectionAxes.X | SectionAxes.Y | SectionAxes.Z))
            {
                // Two were on and the third was clicked: it replaces the first of them.
                SectionAxes first = (now & SectionAxes.X) != 0 ? SectionAxes.X : SectionAxes.Y;
                next &= ~first;
            }
            return next;
        }

        /// <summary>True if the section is a plane (two axes chosen), false if it is a wedge.</summary>
        public bool SectionIsPlane => sectionAxes == SectionAxes.XY || sectionAxes == SectionAxes.YZ || sectionAxes == SectionAxes.ZX;

        /// <summary>
        /// The axis of the section, 0 to 2: the one a wedge is cut about, or the one a plane stands
        /// across (its normal — the axis that was not chosen).
        /// </summary>
        public int SectionAxis
        {
            get
            {
                switch (sectionAxes)
                {
                    case SectionAxes.X: case SectionAxes.YZ: return 0;
                    case SectionAxes.Y: case SectionAxes.ZX: return 1;
                    case SectionAxes.Z: case SectionAxes.XY: return 2;
                    default: return ResolvedAxis;
                }
            }
        }

        /// <summary>Whether what the cuts removed is shown by its outline, in dashed lines.</summary>
        public bool OutlineRemoved { get => outlineRemoved; set { outlineRemoved = value; Apply(); } }
        /// <summary>With the outline: each removed subsystem's own outline too, darker, not only the outside of the whole.</summary>
        public bool OutlineInner { get => outlineInner; set { outlineInner = value; Apply(); } }
        public float OutlineOpacity { get => outlineOpacity; set { outlineOpacity = Mathf.Clamp01(value); } }
        public Color OutlineColour { get => outlineColour; set { outlineColour = new Color(value.r, value.g, value.b, 1f); } }
        /// <summary>Length of one dash and its gap together, in pixels.</summary>
        public float OutlineDash { get => outlineDash; set { outlineDash = Mathf.Clamp(value, 3f, 60f); } }

        /// <summary>Where the section's plane is along its normal: metres, in the detector's frame.</summary>
        public float PlaneOffset { get => planeOffset; set { planeOffset = value; Apply(); } }
        public bool PlaneFlip { get => planeFlip; set { planeFlip = value; Apply(); } }

        /// <summary>The detector's extent along the section's axis, metres in the detector's frame: where a plane can usefully be.</summary>
        public void PlaneRange(out float low, out float high)
        {
            low = -1f;
            high = 1f;
            if (detector == null || detector.LastReport == null || detector.LastReport.SolidsDrawn == 0) return;
            int a = SectionAxis;
            low = (float)(Component(detector.LastReport.DetectorMin, a) * DetectorFrame.MetresPerCentimetre);
            high = (float)(Component(detector.LastReport.DetectorMax, a) * DetectorFrame.MetresPerCentimetre);
        }

        /// <summary>True while a wedge is actually being removed: the section is on, is a wedge, and has some opening.</summary>
        public bool WedgeIsCut => sectional && !SectionIsPlane && openingDegrees > 0.01f;
        /// <summary>True while the section is a plane and is on.</summary>
        public bool PlaneIsCut => sectional && SectionIsPlane;
        /// <summary>True while the section removes anything, as a wedge or as a plane.</summary>
        public bool SectionIsCut => WedgeIsCut || PlaneIsCut;
        /// <summary>True while anything is being cut away, by this view or by a cut object.</summary>
        public bool AnyCut => SectionIsCut || cameraCut || DetectorCut.All.Count > 0;
        public bool Exploded
        {
            get => exploded;
            set
            {
                if (value != exploded && AnimateExplosion && explosionSeconds > 0f && isActiveAndEnabled) BeginExplosion(value ? separation : 0f);
                exploded = value;
                Apply();
            }
        }

        public float Separation
        {
            get => separation;
            set
            {
                separation = Mathf.Clamp(value, 0f, MaxSeparation);
                if (!animating) shownSeparation = exploded ? separation : 0f;
                Apply();
            }
        }

        // ---- the exploded view, coming apart and going back together ----------------------------

        /// <summary>Switching the exploded view on or off moves the parts there over <see cref="ExplosionSeconds"/> instead of at once.</summary>
        [NonSerialized] public bool AnimateExplosion = true;
        // 0.6 s was taken for a jump: the eye had no time to see which part went where.
        public const float DefaultExplosionSeconds = 3f, MaxExplosionSeconds = 20f;

        /// <summary>How long the parts take to come apart or back together, in seconds; 0 moves them at once.</summary>
        public float ExplosionSeconds
        {
            get => explosionSeconds;
            set => explosionSeconds = Mathf.Clamp(value, 0f, MaxExplosionSeconds);
        }

        // How far apart the parts are drawn now: the separation, or on the way to or from it.
        [NonSerialized] private float shownSeparation = -1f;
        [NonSerialized] private bool animating;
        private float animationFrom, animationTo;
        private double animationStart;

        /// <summary>True while the parts are on their way apart or back together.</summary>
        public bool ExplosionMoving => animating;

        private float ShownSeparation
        {
            get
            {
                if (shownSeparation < 0f) shownSeparation = exploded ? separation : 0f;
                return shownSeparation;
            }
        }

        private void BeginExplosion(float to)
        {
            animationFrom = ShownSeparation;
            animationTo = to;
            animationStart = Time.realtimeSinceStartupAsDouble;
            if (animating) return;
            animating = true;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorApplication.update += StepExplosion;
#endif
        }

        private void Update()
        {
            if (animating && Application.isPlaying) StepExplosion();
        }

        /// <summary>One frame of the parts' journey; also what a test or a recording calls to move it on.</summary>
        public void StepExplosion()
        {
            if (!animating || this == null) return;
            float t = explosionSeconds > 0f ? Mathf.Clamp01((float)((Time.realtimeSinceStartupAsDouble - animationStart) / explosionSeconds)) : 1f;
            float eased = t * t * (3f - 2f * t);
            shownSeparation = Mathf.Lerp(animationFrom, animationTo, eased);
            if (t >= 1f) StopExplosion();
            if (detector != null) ApplyExplosion();
#if UNITY_EDITOR
            UnityEditor.SceneView.RepaintAll();
#endif
        }

        private void StopExplosion()
        {
            shownSeparation = animationTo;
            animating = false;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= StepExplosion;
#endif
        }

        /// <summary>The axis in use: 0 for x, 1 for y, 2 for z.</summary>
        public int ResolvedAxis { get; private set; } = 2;

        /// <summary>Which way nested layers telescope along the axis: +1 or -1. Chosen toward the camera.</summary>
        public int ExplodeSide { get; private set; } = 1;

        private void OnEnable()
        {
            detector = GetComponent<DetectorRenderer>();
            detector.Rebuilt += OnRebuilt;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            DetectorCut.Changed += Apply;
            Apply();
        }

        private void OnDisable()
        {
            if (animating) StopExplosion();
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            DetectorCut.Changed -= Apply;
            insideImages?.Release();
            insideImages = null;
            if (detector != null)
            {
                detector.Rebuilt -= OnRebuilt;
                for (int i = 0; i < detector.Subsystems.Count; i++) detector.SetSubsystemOffset(i, Vec3.Zero);
                SetCulling(false);
            }
            Shader.DisableKeyword(SectionKeyword);
            Shader.SetGlobalVector(SectionId, Vector4.zero);
            Shader.SetGlobalVector(CameraCutId, Vector4.zero);
            Shader.SetGlobalVectorArray(SpheresId, NoSpheres);
        }

        private void OnValidate()
        {
            if (isActiveAndEnabled && detector != null) Apply();
        }

        private void OnRebuilt(DetectorRenderer _) => Apply();

        /// <summary>Brings what is drawn in line with the settings. Cheap: nothing is rebuilt.</summary>
        public void Apply()
        {
            if (detector == null) return;
            ResolvedAxis = ResolveAxis();
            if (AnyCut) Shader.EnableKeyword(SectionKeyword);
            else Shader.DisableKeyword(SectionKeyword);
            SetCulling(AnyCut);
            if (!SectionIsCut) Shader.SetGlobalVector(SectionId, Vector4.zero);
            if (!cameraCut) Shader.SetGlobalVector(CameraCutId, Vector4.zero);
            ApplyExplosion();
            placementVersion++;
            // The outline is a second drawing of every mesh; asked for only while it is wanted.
            if (outlineRemoved && ghostMaterial == null)
            {
                Shader outline = Resources.Load<Shader>("RootView/GhostOutline");
                if (outline != null) ghostMaterial = new Material(outline) { name = "Outline of what is cut away", hideFlags = HideFlags.DontSave };
            }
            detector.SetOverlay(outlineRemoved ? ghostMaterial : null);
        }

        private Material ghostMaterial, partsMaterial;
        private bool ghostHeld;
        private static readonly int[] PartsImageIds = { Shader.PropertyToID("_RVParts0"), Shader.PropertyToID("_RVParts1"), Shader.PropertyToID("_RVParts2"), Shader.PropertyToID("_RVParts3") };
        private bool partsHeld;
        private static readonly int GhostImageId = Shader.PropertyToID("_RVGhostImage"), GhostId = Shader.PropertyToID("_RVGhost"), GhostColourId = Shader.PropertyToID("_RVGhostColour");
        private const string GhostPass = "RVGhost";

        // A cut solid is seen from inside, so its back faces must be drawn; otherwise they are culled.
        private void SetCulling(bool drawBackFaces)
        {
            drawingBothFaces = drawBackFaces;
            foreach (Material material in detector.Materials)
                if (material != null && material.HasProperty(CullId))
                    material.SetFloat(CullId, drawBackFaces ? (float)CullMode.Off : (float)CullMode.Back);
        }

        private int ResolveAxis()
        {
            return axis != ViewAxis.Auto ? (int)axis - 1 : LongestAxis;
        }

        /// <summary>The axis of the detector's longest extent — the beam line, for a collider detector: 0 x, 1 y, 2 z.</summary>
        public int LongestAxis
        {
            get
            {
                DetectorRenderer.Report report = detector != null ? detector.LastReport : null;
                if (report == null || report.SolidsDrawn == 0) return 2;
                Vec3 size = report.DetectorMax - report.DetectorMin;
                // The beam line is conventionally z; another axis has to be clearly longer to displace it.
                if (size.X > 1.2 * size.Z && size.X >= size.Y) return 0;
                if (size.Y > 1.2 * size.Z && size.Y > size.X) return 1;
                return 2;
            }
        }

        // ---- sectional ---------------------------------------------------------------------------

        /// <summary>World position to the detector's frame (cm).</summary>
        public Matrix4x4 WorldToDetector =>
            Matrix4x4.Scale(new Vector3(-1f, 1f, 1f) / (float)DetectorFrame.MetresPerCentimetre) * transform.worldToLocalMatrix;

        private static double Component(Vec3 v, int index) => index == 0 ? v.X : index == 1 ? v.Y : v.Z;

        // The two coordinates that turn about the axis, ordered so that u x v points along it:
        // the same convention as RVAround in Cutaway.hlsl.
        /// <summary>
        /// The point of the detector (its frame, cm) the section's wedge is cut about: its axis passes
        /// through here. The detector's origin unless something sets it — the editor does, to the
        /// part that is picked out, so that a detector far down the beamline and off its axis is
        /// opened through its own middle. Not kept: it follows what is picked.
        /// </summary>
        public Vec3 SectionOrigin
        {
            get => sectionOrigin;
            set
            {
                if (sectionOrigin.X == value.X && sectionOrigin.Y == value.Y && sectionOrigin.Z == value.Z) return;
                sectionOrigin = value;
                placementVersion++;
            }
        }
        private Vec3 sectionOrigin;

        /// <summary>The same point in the scene.</summary>
        public Vector3 SectionOriginWorld => transform.TransformPoint(DetectorFrame.Point(sectionOrigin));

        private void Around(Vec3 p, out double u, out double v)
        {
            p = p - sectionOrigin; // about the axis through that point
            int a = SectionAxis;
            if (a == 0) { u = p.Y; v = p.Z; }
            else if (a == 1) { u = p.Z; v = p.X; }
            else { u = p.X; v = p.Y; }
        }

        /// <summary>The view's axis — the one the exploded view moves parts along — as a direction in world space.</summary>
        public Vector3 AxisWorld => AxisDirection(ResolvedAxis);

        /// <summary>The section's axis (see <see cref="SectionAxis"/>) as a direction in world space, toward its positive side.</summary>
        public Vector3 SectionAxisWorld => AxisDirection(SectionAxis);

        private Vector3 AxisDirection(int a) =>
            transform.TransformDirection(DetectorFrame.Direction(a == 0 ? 1 : 0, a == 1 ? 1 : 0, a == 2 ? 1 : 0)).normalized;

        /// <summary>A point of the detector's frame (cm) in world space.</summary>
        public Vector3 DetectorToWorld(Vec3 point) => transform.TransformPoint(DetectorFrame.Point(point));

        /// <summary>
        /// Which side of the section's plane is removed for a viewer at a point of the detector's
        /// frame: +1 what lies beyond the plane along its axis, -1 what lies before it. Following,
        /// it is the side the viewer is on; not following, the far side along the axis; and the
        /// other one if flipped.
        /// </summary>
        public double PlaneSideToward(Vec3 viewer)
        {
            double side = 1;
            if (followCamera) side = Component(viewer, SectionAxis) - planeOffset / DetectorFrame.MetresPerCentimetre >= 0 ? 1 : -1;
            return planeFlip ? -side : side;
        }

        /// <summary>The direction, in world space and at right angles to the axis, that lies at an azimuth about it (radians, detector frame).</summary>
        public Vector3 DirectionAtAzimuth(double azimuth)
        {
            double u = Math.Cos(azimuth), v = Math.Sin(azimuth);
            // The reverse of Around: u and v are the two coordinates that turn about the axis.
            int a = SectionAxis;
            Vec3 d = a == 0 ? new Vec3(0, u, v) : a == 1 ? new Vec3(v, 0, u) : new Vec3(u, v, 0);
            return transform.TransformDirection(DetectorFrame.Direction(d.X, d.Y, d.Z)).normalized;
        }

        /// <summary>The azimuth about the axis of a point in world space (radians, detector frame).</summary>
        public double AzimuthOfWorld(Vector3 world)
        {
            Vector3 p = WorldToDetector.MultiplyPoint3x4(world);
            Around(new Vec3(p.x, p.y, p.z), out double u, out double v);
            return Math.Atan2(v, u);
        }

        /// <summary>
        /// The azimuth the wedge's rotation is measured from, for a camera: the camera's own while
        /// the wedge follows it, the detector's first transverse axis while it does not.
        /// </summary>
        public double RotationOrigin(Camera camera) => OpeningAzimuth(camera) - RotationDegrees * Math.PI / 180;

        /// <summary>Where a camera is, in the detector's frame; for an orthographic camera, a point far back along its view.</summary>
        public Vec3 CameraInDetector(Camera camera)
        {
            Matrix4x4 toDetector = WorldToDetector;
            if (camera.orthographic)
            {
                Vector3 back = toDetector.MultiplyVector(-camera.transform.forward);
                return new Vec3(back.x, back.y, back.z) * 1e6;
            }
            Vector3 p = toDetector.MultiplyPoint3x4(camera.transform.position);
            return new Vec3(p.x, p.y, p.z);
        }

        /// <summary>Azimuth about the axis of the middle of the wedge, for this camera, radians.</summary>
        public double OpeningAzimuth(Camera camera) => OpeningAzimuthToward(CameraInDetector(camera));

        /// <summary>The same for a viewer at a point in the detector's frame.</summary>
        public double OpeningAzimuthToward(Vec3 viewer)
        {
            double rotation = RotationDegrees * Math.PI / 180;
            // Fixed: the rotation is an edge, and the middle half the opening on from it.
            if (!followCamera) return rotation + OpeningSide * 0.5 * openingDegrees * Math.PI / 180;
            return FollowOrigin(viewer) + rotation;
        }

        // The azimuth of a viewer about the axis: where a following wedge's middle is before its rotation.
        private double FollowOrigin(Vec3 viewer)
        {
            Around(viewer, out double u, out double v);
            double along = Component(viewer, SectionAxis);
            // Looking straight down the axis there is no "toward the viewer" about it: keep a fixed
            // side. Judged against the distance along the axis, so that rounding in a direction
            // that is meant to be exactly axial cannot pick a side at random.
            return u * u + v * v <= 1e-8 * along * along ? 0.5 * Math.PI : Math.Atan2(v, u);
        }

        /// <summary>What is cut away for one viewpoint, as the shaders are told it.</summary>
        public struct Cuts
        {
            /// <summary>
            /// (1 if a wedge is cut, axis, azimuth of its middle, half its opening), angles in radians,
            /// detector frame; or (2 if a plane across an axis cuts, that axis, where it is along it
            /// in cm, +1 to remove what lies beyond it and -1 what lies before).
            /// </summary>
            public Vector4 Section;
            /// <summary>The point of the detector (its frame, cm) a wedge's axis passes through.</summary>
            public Vector4 SectionOrigin;
            /// <summary>(1 if the camera's cut is on, its distance in front of the eye in world units, 0, 0).</summary>
            public Vector4 CameraCut;
            /// <summary>The cut objects that act: centre in world space, radius in world units (0: none).</summary>
            public Vector4 Sphere0, Sphere1;
            /// <summary>Their shapes (0 a sphere, 1 a box, 2 a cylinder) and, for a box or a cylinder, world to its own frame.</summary>
            public float Shape0, Shape1;
            public Matrix4x4 ToLocal0, ToLocal1;
            public bool Any => Section.x > 0.5f || CameraCut.x > 0.5f || Sphere0.w > 0f || Sphere1.w > 0f;
            public Vector4[] Spheres => new[] { Sphere0, Sphere1 };
            public Vector4[] Shapes => new[] { new Vector4(Shape0, 0f, 0f, 0f), new Vector4(Shape1, 0f, 0f, 0f) };
            public Matrix4x4[] ToLocals => new[] { ToLocal0, ToLocal1 };

            /// <summary>Takes the cut objects that act.</summary>
            public void TakeObjects()
            {
                IReadOnlyList<DetectorCut> objects = DetectorCut.All;
                if (objects.Count > 0 && objects[0] != null) { Sphere0 = objects[0].Sphere; Shape0 = objects[0].ShapeCode; ToLocal0 = objects[0].ToLocal; }
                if (objects.Count > 1 && objects[1] != null) { Sphere1 = objects[1].Sphere; Shape1 = objects[1].ShapeCode; ToLocal1 = objects[1].ToLocal; }
            }
        }

        /// <summary>
        /// The cuts for a viewer at a point in the detector's frame. The camera's cut is given
        /// here, as a distance in front of the eye in world units (null for none): it belongs to
        /// a camera, and the caller knows which.
        /// </summary>
        public Cuts CutsToward(Vec3 viewer, float? cameraCutAt)
        {
            var cuts = new Cuts();
            if (WedgeIsCut)
            {
                // Kept as an angle near zero so that single precision loses nothing of it.
                double azimuth = OpeningAzimuthToward(viewer);
                azimuth -= 2 * Math.PI * Math.Floor((azimuth + Math.PI) / (2 * Math.PI));
                cuts.Section = new Vector4(1f, SectionAxis, (float)azimuth, 0.5f * openingDegrees * Mathf.Deg2Rad);
                cuts.SectionOrigin = new Vector4((float)sectionOrigin.X, (float)sectionOrigin.Y, (float)sectionOrigin.Z, 0f);
            }
            else if (PlaneIsCut)
                cuts.Section = new Vector4(2f, SectionAxis, (float)(planeOffset / DetectorFrame.MetresPerCentimetre), (float)PlaneSideToward(viewer));
            if (cameraCutAt.HasValue) cuts.CameraCut = new Vector4(1f, cameraCutAt.Value, 0f, 0f);
            cuts.TakeObjects();
            return cuts;
        }

        /// <summary>
        /// A camera's own cut, in place of the view's section, camera cut included: a plane across
        /// one of the detector's axes (0 x, 1 y, 2 z) at an offset in metres, removing the half on
        /// the camera's side. Given by the editor for its extra Scene views (End, Side, Top, Far
        /// forward), so that each opens the detector its own way while the main view keeps the
        /// settings. Null for a camera: the view's own cuts.
        /// </summary>
        public static System.Func<Camera, (int Axis, float Offset)?> OwnCutFor;

        /// <summary>The cuts as a camera sees them.</summary>
        public Cuts CutsFor(Camera camera)
        {
            // Looking through one of the detector's cameras (its preview, or a Scene view aligned to it): its cut.
            DetectorCamera through = DetectorCamera.ThroughWhich(camera);
            if (through != null && through.Cut) return PlaneCutToward(CameraInDetector(camera), through.Axis, through.CutAt);
            (int Axis, float Offset)? own = OwnCutFor?.Invoke(camera);
            if (own.HasValue) return PlaneCutToward(CameraInDetector(camera), own.Value.Axis, own.Value.Offset);
            return CutsToward(CameraInDetector(camera), cameraCut ? CameraCutAt(camera) : (float?)null);
        }

        /// <summary>A plane across a detector axis at an offset (metres), removing the viewer's side of it; the cut objects as ever.</summary>
        public Cuts PlaneCutToward(Vec3 viewer, int axis, float offsetMetres)
        {
            var cuts = new Cuts();
            double at = offsetMetres / DetectorFrame.MetresPerCentimetre;
            cuts.Section = new Vector4(2f, axis, (float)at, Component(viewer, axis) - at >= 0 ? 1f : -1f);
            cuts.TakeObjects();
            return cuts;
        }

        /// <summary>
        /// Where the camera's cut is measured from, and how deep the detector is beyond that, along
        /// a camera's view; world units.
        ///
        /// A camera with perspective has an eye, and the cut is so far in front of it: move in and
        /// the detector opens. An orthographic camera has none — it sees the same from anywhere
        /// along its view, and the Scene view parks it wherever suits the editor (measured: 16 m in
        /// front of a detector, with a plane that could be put at most 10 m away — a slider that cut
        /// nothing over its whole length). For such a camera the cut is measured from the nearest
        /// point of the detector as it is shown: nothing at 0, everything at <paramref name="depth"/>.
        /// </summary>
        public void CameraCutRange(Camera camera, out float from, out float depth)
        {
            Vector3 position = camera.transform.position, forward = camera.transform.forward;
            if (detector == null || detector.LastReport == null || detector.LastReport.SolidsDrawn == 0)
            {
                from = 0f;
                depth = 1f;
                return;
            }
            // Asked for every point a pick or a name tries: worked out once per view, not each time.
            if (!rangeKnown || rangeFor != position || rangeAlong != forward || rangeVersion != placementVersion || rangePlaced != transform.localToWorldMatrix)
            {
                float nearest = float.MaxValue, farthest = float.MinValue;
                void Include(Bounds bounds)
                {
                    for (int corner = 0; corner < 8; corner++)
                    {
                        var p = new Vector3((corner & 1) == 0 ? bounds.min.x : bounds.max.x, (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                                            (corner & 4) == 0 ? bounds.min.z : bounds.max.z);
                        float along = Vector3.Dot(p - position, forward);
                        nearest = Mathf.Min(nearest, along);
                        farthest = Mathf.Max(farthest, along);
                    }
                }
                // Part by part where they are now, so that an exploded detector is measured as exploded.
                if (detector.Subsystems.Count > 0)
                    for (int i = 0; i < detector.Subsystems.Count; i++) Include(detector.WorldBoundsOf(i));
                else Include(detector.LastReport.WorldBounds);
                rangeNearest = nearest;
                rangeFarthest = farthest;
                rangeFor = position;
                rangeAlong = forward;
                rangeVersion = placementVersion;
                rangePlaced = transform.localToWorldMatrix;
                rangeKnown = true;
            }
            from = camera.orthographic ? rangeNearest : 0f;
            depth = Mathf.Max(0.01f, rangeFarthest - from);
        }

        private bool rangeKnown;
        private Vector3 rangeFor, rangeAlong;
        private float rangeNearest, rangeFarthest;
        private int rangeVersion = -1, placementVersion;
        private Matrix4x4 rangePlaced;

        // Nothing nearer than the camera's near plane is drawn at all, so a perspective camera's cut
        // cannot be nearer. An orthographic camera's is a depth into the detector; see above.
        private float CameraCutAt(Camera camera)
        {
            if (!camera.orthographic) return Mathf.Max(cameraCutDistance, camera.nearClipPlane * 1.001f);
            CameraCutRange(camera, out float from, out _);
            return from + cameraCutDistance;
        }

        /// <summary>True if a point (detector frame, cm) has been cut away for this camera.</summary>
        public bool IsCutAway(Vec3 point, Camera camera)
        {
            if (cameraCut)
            {
                Vector3 world = transform.TransformPoint(DetectorFrame.Point(point));
                if (Vector3.Dot(world - camera.transform.position, camera.transform.forward) < CameraCutAt(camera)) return true;
            }
            if (DetectorCut.All.Count > 0)
            {
                Vector3 world = transform.TransformPoint(DetectorFrame.Point(point));
                for (int i = 0; i < DetectorCut.All.Count && i < DetectorCut.Limit; i++)
                {
                    if (DetectorCut.All[i] != null && DetectorCut.All[i].Contains(world)) return true;
                }
            }
            if (PlaneIsCut)
            {
                // The same single-precision numbers the shaders are given.
                Vector4 plane = CutsFor(camera).Section;
                return (Component(point, (int)plane.y) - plane.z) * plane.w > 0;
            }
            if (!WedgeIsCut) return false;
            Around(point, out double u, out double v);
            double d = Math.Atan2(v, u) - OpeningAzimuth(camera);
            d -= 2 * Math.PI * Math.Floor((d + Math.PI) / (2 * Math.PI));
            return Math.Abs(d) < 0.5 * openingDegrees * Math.PI / 180;
        }

        /// <summary>A viewpoint, as much of one as the cuts' shaders need.</summary>
        public struct Eye
        {
            /// <summary>World to view and view to clip, as a camera states them (not yet adjusted for the graphics API).</summary>
            public Matrix4x4 View, Projection;
            public Vector3 Position, Forward;
            public bool Orthographic;
            /// <summary>Size of the picture in pixels.</summary>
            public int Width, Height;

            /// <summary>How far behind the camera the eye was put (an orthographic camera's; see <see cref="Of"/>). Distances along the view measured from the camera grow by this.</summary>
            public float Back;

            /// <summary>
            /// The eye of a camera. A camera with perspective: where it is. An orthographic camera has
            /// no eye — it sees the same from anywhere along its view — and the Scene view keeps it
            /// only twice the view's size behind what it looks at: zoomed in, it stands inside the
            /// detector, and everything it sees between its near plane (which is behind it) and itself
            /// is at a negative distance, which the cut faces, the glass and the outline all took for
            /// "not there" — the picture changed with the zoom (measured: 36 % of the pixels between a
            /// camera at the pivot and one 100 m back, the same framing). Its eye is therefore on its
            /// near plane: everything drawn is in front of it, wherever the camera stands.
            /// </summary>
            public static Eye Of(Camera camera)
            {
                Vector3 position = camera.transform.position, forward = camera.transform.forward;
                float back = camera.orthographic ? Mathf.Max(0f, -camera.nearClipPlane) : 0f;
                return new Eye
                {
                    View = camera.worldToCameraMatrix, Projection = camera.projectionMatrix,
                    Position = position - forward * back, Forward = forward, Back = back,
                    Orthographic = camera.orthographic,
                    Width = Mathf.Max(1, camera.pixelWidth), Height = Mathf.Max(1, camera.pixelHeight),
                };
            }
        }

        /// <summary>
        /// Keeps an orthographic Scene view from slicing the detector with its near plane.
        ///
        /// In orthographic ("Iso") mode Unity keeps the Scene view's camera only twice the view's
        /// size behind the point it looks at. Zoom in on the middle of a detector and everything
        /// nearer than that is in front of the near plane: clipped, and shown hollow — a cut nobody
        /// asked for, which reads exactly like the camera's cut being on. An orthographic camera can
        /// see what is behind its own position if its near plane is put there, so it is: far enough
        /// back, and far enough forward, to hold the whole detector. Only the cuts that are switched
        /// on cut anything.
        /// </summary>
        public static float IncludeWholeDetector(Camera camera, DetectorRenderer shown)
        {
            if (camera == null || !camera.orthographic || shown == null || shown.LastReport == null || shown.LastReport.SolidsDrawn == 0) return 0f;
            Bounds bounds = shown.LastReport.WorldBounds;
            // An exploded view moves parts beyond the assembled detector: allow for it generously.
            float reach = bounds.extents.magnitude * 2.5f + 1f;
            float along = Vector3.Dot(bounds.center - camera.transform.position, camera.transform.forward);
            float near = along - reach, far = along + reach;
            if (near < camera.nearClipPlane) camera.nearClipPlane = near;
            if (far > camera.farClipPlane) camera.farClipPlane = far;
            return reach;
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (detector == null) return;
            // Before anything reads this camera's matrices.
            if (camera.cameraType == CameraType.SceneView) IncludeWholeDetector(camera, detector);
            lastCameraDetector = CameraInDetector(camera);
            sawCamera = true;
            Shader.SetGlobalMatrix(WorldToDetectorId, WorldToDetector);
            // Thumbnails and probes are not somebody looking at the detector: nothing is cut for them.
            bool looking = camera.cameraType == CameraType.SceneView || camera.cameraType == CameraType.Game || camera.GetComponent<DetectorCamera>() != null;
            Cuts cuts = looking ? CutsFor(camera) : new Cuts();
            // Stated afresh for every camera rather than left as it was last set: shader keywords
            // and globals are shared by everything, and another view being switched off must not
            // be able to leave this one's cuts undrawn.
            if (cuts.Any) Shader.EnableKeyword(SectionKeyword);
            else Shader.DisableKeyword(SectionKeyword);
            Shader.SetGlobalVector(SectionId, cuts.Section);
            Shader.SetGlobalVector(SectionOriginId, cuts.SectionOrigin);
            Shader.SetGlobalVector(CameraCutId, cuts.CameraCut);
            Shader.SetGlobalVectorArray(SpheresId, cuts.Spheres);
            Shader.SetGlobalVectorArray(CutShapesId, cuts.Shapes);
            Shader.SetGlobalMatrixArray(CutToLocalId, cuts.ToLocals);
            // A cut object can appear or go without this view being told; the far sides of solids
            // are drawn exactly while something is cut.
            // Decided for each camera: another view may cut where this one does not.
            if (drawingBothFaces != cuts.Any) SetCulling(cuts.Any);
            bool outline = cuts.Any && outlineRemoved && ghostMaterial != null;
            Shader.SetGlobalVector(GhostId, new Vector4(outline ? 1f : 0f, outlineDash, outlineOpacity, outlineInner ? 1f : 0f));
            bool glass = detector.Glass; // for every camera that draws it: its glass reads this image
            if (!cuts.Any && !glass) return;
            if (insideImages == null) insideImages = new CommandBuffer { name = "RootView cut faces" };
            insideImages.Clear();
            Eye eye = Eye.Of(camera);
            if (eye.Back > 0f && cuts.CameraCut.x > 0.5f)
            {
                // the camera's cut is so far from the camera: from the eye, that much further
                cuts.CameraCut.y += eye.Back;
                Shader.SetGlobalVector(CameraCutId, cuts.CameraCut);
            }
            if (cuts.Any) DrawInsideImages(insideImages, eye, cuts);
            else DescribeEye(insideImages, eye, cuts);
            if (outline) DrawGhostImage(insideImages, eye);
            if (glass) DrawGlassNearest(insideImages, eye);
            context.ExecuteCommandBuffer(insideImages);
            insideImagesHeld = true;
            insideDrawn = cuts.Any;
            ghostHeld = outline;
            glassHeld = glass;
        }

        // Summed and compared as numbers, so single-precision floats; four channels, one for each
        // cut a ray can come out of.
        private const RenderTextureFormat InsideFormat = RenderTextureFormat.ARGBFloat;

        /// <summary>True if this GPU can make the images that filled cut faces need.</summary>
        public static bool CanFillCutFaces => SystemInfo.SupportsBlendingOnRenderTextureFormat(InsideFormat) && SystemInfo.supportedRenderTargetCount >= 2;

        /// <summary>
        /// Adds to a command buffer the drawing of the two images cut faces are decided from, for
        /// an eye, and everything else the cuts' shaders need to know about that eye; see
        /// Cutaway.hlsl. One extra draw of the detector per camera, only while something is cut.
        /// Whoever calls this releases the images with <see cref="ReleaseInsideImages"/>.
        /// </summary>
        public void DrawInsideImages(CommandBuffer cmd, in Eye eye, Cuts cuts)
        {
            DescribeEye(cmd, eye, cuts);
            bool can = CanFillCutFaces;
            RenderTextureFormat format = can ? InsideFormat : RenderTextureFormat.RFloat;
            int width = can ? eye.Width : 1, height = can ? eye.Height : 1;
            DrawInsideImagesFor(cmd, can, format, width, height);
        }

        // Everything the passes drawn before a camera need to know about its eye. When this runs for
        // a camera, the pipeline has not set that camera up yet and its matrices are whatever the
        // last one left, so it is all handed over here.
        private void DescribeEye(CommandBuffer cmd, in Eye eye, Cuts cuts)
        {
            Matrix4x4 viewProjection = GL.GetGPUProjectionMatrix(eye.Projection, true) * eye.View;
            cmd.SetInvertCulling(false);
            cmd.SetGlobalMatrix(InsideViewProjectionId, viewProjection);
            cmd.SetGlobalMatrix(WorldToDetectorId, WorldToDetector);
            cmd.SetGlobalVector(SectionId, cuts.Section);
            cmd.SetGlobalVector(SectionOriginId, cuts.SectionOrigin);
            cmd.SetGlobalVector(CameraCutId, cuts.CameraCut);
            cmd.SetGlobalVectorArray(SpheresId, cuts.Spheres);
            cmd.SetGlobalVectorArray(CutShapesId, cuts.Shapes);
            cmd.SetGlobalMatrixArray(CutToLocalId, cuts.ToLocals);
            cmd.SetGlobalVector(CameraPositionId, eye.Position);
            cmd.SetGlobalVector(CameraForwardId, new Vector4(eye.Forward.x, eye.Forward.y, eye.Forward.z, eye.Orthographic ? 1f : 0f));
            cmd.SetGlobalVector(InsideSizeId, new Vector4(eye.Width, eye.Height, 0f, 0f));
        }

        private void DrawInsideImagesFor(CommandBuffer cmd, bool can, RenderTextureFormat format, int width, int height)
        {
            cmd.GetTemporaryRT(InsideCountId, width, height, 16, FilterMode.Point, format, RenderTextureReadWrite.Linear);
            cmd.GetTemporaryRT(NearestBackId, width, height, 0, FilterMode.Point, format, RenderTextureReadWrite.Linear);
            // "Not inside anything", and "no surface beyond".
            cmd.SetRenderTarget(InsideCountId);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetRenderTarget(NearestBackId);
            cmd.ClearRenderTarget(false, true, new Color(1e30f, 1e30f, 1e30f, 1e30f));
            if (can)
            {
                cmd.SetRenderTarget(new RenderTargetIdentifier[] { InsideCountId, NearestBackId }, InsideCountId);
                for (int i = 0; i < detector.Meshes.Count; i++)
                {
                    Mesh mesh = detector.Meshes[i];
                    Material material = detector.MeshMaterials[i];
                    if (mesh == null || material == null || detector.MeshTransforms[i] == null) continue;
                    if (!detector.MeshTransforms[i].gameObject.activeInHierarchy) continue; // a hidden subsystem has no inside to show
                    int pass = material.FindPass(InsidePass);
                    if (pass < 0) continue; // the fallback shader has no such pass; its solids stay hollow
                    cmd.DrawMesh(mesh, detector.MeshTransforms[i].localToWorldMatrix, material, 0, pass);
                }
            }
            cmd.SetGlobalTexture(InsideCountId, InsideCountId);
            cmd.SetGlobalTexture(NearestBackId, NearestBackId);
        }

        // The nearest surface of what was removed, at each pixel: what the dashed outline is drawn
        // from. One more drawing of the detector, only while the outline is asked for. It uses the
        // eye DrawInsideImages has just described to the shaders.
        private void DrawGhostImage(CommandBuffer cmd, in Eye eye)
        {
            cmd.GetTemporaryRT(GhostImageId, eye.Width, eye.Height, 24, FilterMode.Point, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); // distance, colour, and what is linear across the screen on a flat face
            cmd.SetRenderTarget(GhostImageId);
            cmd.ClearRenderTarget(true, true, new Color(1e30f, 0f, 0f, 0f));
            for (int i = 0; i < detector.Meshes.Count; i++)
            {
                Mesh mesh = detector.Meshes[i];
                Material material = detector.MeshMaterials[i];
                if (mesh == null || material == null || detector.MeshTransforms[i] == null) continue;
                if (!detector.MeshTransforms[i].gameObject.activeInHierarchy) continue;
                int pass = material.FindPass(GhostPass);
                if (pass < 0) continue;
                cmd.DrawMesh(mesh, detector.MeshTransforms[i].localToWorldMatrix, material, 0, pass);
            }
            cmd.SetGlobalTexture(GhostImageId, GhostImageId);
            cmd.SetGlobalColor(GhostColourId, new Color(outlineColour.r, outlineColour.g, outlineColour.b, 1f));
            partsHeld = outlineInner && DrawPartsImages(cmd, eye);
        }

        // Where each removed subsystem lies on screen, by channel (GhostParts.shader): what each
        // subsystem's own outline inside the removed part is found from.
        private bool DrawPartsImages(CommandBuffer cmd, in Eye eye)
        {
            if (partsMaterial == null)
            {
                Shader shader = Resources.Load<Shader>("RootView/GhostParts");
                if (shader == null) return false;
                partsMaterial = new Material(shader) { name = "Where each removed subsystem is", hideFlags = HideFlags.DontSave };
            }
            detector.LabelParts();
            var targets = new RenderTargetIdentifier[PartsImageIds.Length];
            for (int k = 0; k < PartsImageIds.Length; k++)
            {
                cmd.GetTemporaryRT(PartsImageIds[k], eye.Width, eye.Height, k == 0 ? 16 : 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                targets[k] = PartsImageIds[k];
            }
            cmd.SetRenderTarget(targets, PartsImageIds[0]);
            cmd.ClearRenderTarget(false, true, Color.clear);
            for (int i = 0; i < detector.Meshes.Count; i++)
            {
                Mesh mesh = detector.Meshes[i];
                if (mesh == null || detector.MeshTransforms[i] == null || !detector.MeshTransforms[i].gameObject.activeInHierarchy) continue;
                cmd.DrawMesh(mesh, detector.MeshTransforms[i].localToWorldMatrix, partsMaterial, 0, 0);
            }
            for (int k = 0; k < PartsImageIds.Length; k++) cmd.SetGlobalTexture(PartsImageIds[k], PartsImageIds[k]);
            return true;
        }

        /// <summary>Adds the release of the images <see cref="DrawInsideImages"/> made.</summary>
        public static void ReleaseInsideImages(CommandBuffer cmd)
        {
            cmd.ReleaseTemporaryRT(InsideCountId);
            cmd.ReleaseTemporaryRT(NearestBackId);
        }

        // The glass's nearest surface at each pixel (Detector.shader's RVGlassNearest pass): what lets
        // the glass draw its nearest surface only without writing depth, so that the Scene view's
        // grid, drawn after it, shows through as it shows through glass. (The glass used to lay its
        // depth down first, and the grid stopped at the detector's edge.)
        private static readonly int GlassNearestId = Shader.PropertyToID("_RVGlassNearest");
        private bool glassHeld, insideDrawn;

        private void DrawGlassNearest(CommandBuffer cmd, in Eye eye)
        {
            RenderTextureFormat format = SystemInfo.SupportsBlendingOnRenderTextureFormat(RenderTextureFormat.RFloat) ? RenderTextureFormat.RFloat : InsideFormat;
            cmd.GetTemporaryRT(GlassNearestId, eye.Width, eye.Height, 0, FilterMode.Point, format, RenderTextureReadWrite.Linear);
            cmd.SetRenderTarget(GlassNearestId);
            cmd.ClearRenderTarget(false, true, new Color(1e30f, 1e30f, 1e30f, 1e30f));
            for (int i = 0; i < detector.Meshes.Count; i++)
            {
                Mesh mesh = detector.Meshes[i];
                Material material = detector.MeshMaterials[i];
                if (mesh == null || material == null || detector.MeshTransforms[i] == null) continue;
                if (!detector.MeshTransforms[i].gameObject.activeInHierarchy) continue;
                int pass = material.FindPass("RVGlassNearest");
                if (pass < 0) continue;
                cmd.DrawMesh(mesh, detector.MeshTransforms[i].localToWorldMatrix, material, 0, pass);
            }
            cmd.SetGlobalTexture(GlassNearestId, GlassNearestId);
        }

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!insideImagesHeld || insideImages == null) return;
            insideImages.Clear();
            if (insideDrawn) ReleaseInsideImages(insideImages);
            if (glassHeld) insideImages.ReleaseTemporaryRT(GlassNearestId);
            glassHeld = false;
            insideDrawn = false;
            if (ghostHeld) insideImages.ReleaseTemporaryRT(GhostImageId);
            if (partsHeld) foreach (int image in PartsImageIds) insideImages.ReleaseTemporaryRT(image);
            partsHeld = false;
            context.ExecuteCommandBuffer(insideImages);
            insideImagesHeld = false;
            ghostHeld = false;
        }

        // ---- exploded ----------------------------------------------------------------------------

        private void ApplyExplosion()
        {
            IReadOnlyList<DetectorRenderer.Subsystem> parts = detector.Subsystems;
            if (!animating) shownSeparation = exploded ? separation : 0f;
            float amount = ShownSeparation;
            if (amount <= 0f)
            {
                for (int i = 0; i < parts.Count; i++) detector.SetSubsystemOffset(i, Vec3.Zero);
                return;
            }
            int a = ExplodeAxisResolved;
            // Nested layers come out toward the viewer's end of the axis.
            if (sawCamera) ExplodeSide = Component(lastCameraDetector, a) < 0 ? -1 : 1;

            // Along the axis a part either surrounds the centre (a barrel layer: it will telescope)
            // or lies to one side of it (an endcap, a forward detector: it will move outward).
            var central = new List<int>();
            double reference = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Solids == 0) continue;
                double lo = Component(parts[i].Min, a), hi = Component(parts[i].Max, a);
                if (lo < 0 && hi > 0)
                {
                    central.Add(i);
                    reference = Math.Max(reference, hi - lo);
                }
            }
            if (reference <= 0)
            {
                DetectorRenderer.Report report = detector.LastReport;
                reference = 0.25 * Component(report.DetectorMax - report.DetectorMin, a);
            }
            double spread = 0.8 * reference * amount; // how far the innermost layer travels

            // Outermost first: it stays, and each layer inside it comes out a step further.
            central.Sort((x, y) => OuterRadius(parts[y], a).CompareTo(OuterRadius(parts[x], a)));
            for (int rank = 0; rank < central.Count; rank++)
            {
                double travel = central.Count > 1 ? spread * rank / (central.Count - 1) : 0;
                detector.SetSubsystemOffset(central[rank], AlongAxis(ExplodeSide * travel, a));
            }

            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Solids == 0 || central.Contains(i)) continue;
                double centre = 0.5 * (Component(parts[i].Min, a) + Component(parts[i].Max, a));
                int side = centre < 0 ? -1 : 1;
                // In proportion to distance, so parts on one side keep their order and their gaps
                // only grow; on the telescoping side, far enough to clear the layers that came out.
                double travel = amount * (0.5 * Math.Abs(centre) + 0.15 * reference) + (side == ExplodeSide ? spread : 0);
                detector.SetSubsystemOffset(i, AlongAxis(side * travel, a));
            }
        }

        private static double OuterRadius(DetectorRenderer.Subsystem part, int axisIndex)
        {
            double r = 0;
            for (int i = 0; i < 3; i++)
            {
                if (i == axisIndex) continue;
                r = Math.Max(r, Math.Max(Math.Abs(Component(part.Min, i)), Math.Abs(Component(part.Max, i))));
            }
            return r;
        }

        private static Vec3 AlongAxis(double amount, int axisIndex) =>
            axisIndex == 0 ? new Vec3(amount, 0, 0) : axisIndex == 1 ? new Vec3(0, amount, 0) : new Vec3(0, 0, amount);
    }
}
