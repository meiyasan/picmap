using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// Draws the trajectories of the current event: one line per particle, through the points the
    /// event gives for it, styled by the current <see cref="ParticleStyleTable"/> and growing with
    /// the clock.
    ///
    /// It is a sink of the <see cref="EventQueue"/> and knows nothing of where an event came from —
    /// a gun, a file, a running job. It sits on the detector's object, so that points given in the
    /// detector's frame land where the detector is.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class TrackLayer : MonoBehaviour, IEventSink
    {
        private const string DrawnName = "Tracks (generated)";
        private const string MarkersName = "Step markers (generated)";
        private static readonly int TimeId = Shader.PropertyToID("_RVTrackTime");
        private static readonly int HiddenOpacityId = Shader.PropertyToID("_RVHiddenOpacity");
        private static readonly int PixelId = Shader.PropertyToID("_RVTrackPixel");
        private static readonly int TailId = Shader.PropertyToID("_RVTrackTail");
        private static readonly int GlowId = Shader.PropertyToID("_RVTrackGlow");
        private static readonly List<TrackLayer> active = new List<TrackLayer>();

        public static IReadOnlyList<TrackLayer> All => active;

        /// <summary>
        /// A look that stands in for the user's style table while it is set — the outreach display's
        /// — without touching that table (which is what is kept between sessions). Null: the user's.
        /// Call <see cref="ParticleStyleTable.NotifyChanged"/> after setting it.
        /// </summary>
        public static ParticleStyleTable StyleOverride;
        /// <summary>Lines glow in their own colour instead of having a dark rim; and show as strongly behind the detector as in front.</summary>
        public static bool Glow;
        /// <summary>The colour the incoming beams are drawn in while <see cref="StyleOverride"/> is set; clear: as their rule says.</summary>
        public static Color BeamColour = Color.clear;

        /// <summary>
        /// The magnetic field trajectories are curved through between points stored far apart
        /// (<see cref="SegmentCurve"/>); null: straight lines between the points. Set by the editor
        /// (the field it uses); call <see cref="FieldChanged"/> after.
        /// </summary>
        public static System.Func<IField> FieldSource;
        private static int fieldVersion;

        /// <summary>The field changed: every layer's curves are traced anew.</summary>
        public static void FieldChanged()
        {
            fieldVersion++;
            foreach (TrackLayer layer in active) if (layer != null) layer.Rebuild();
        }

        /// <summary>How many segments of the event shown were drawn along their traced curve, and how many points that added (for checking).</summary>
        public int CurvedSegments { get; private set; }
        public int CurvePoints { get; private set; }

        // The curves of the event shown, traced once for it and the field (styles, filters and the clock
        // rebuild the lines often): for a point, the points after it along the curve to the next one.
        private Physics.Event curvesOf;
        private int curvesForField = -1;
        private readonly Dictionary<int, (Physics.Vec3[] Points, double[] Fractions)> curves = new Dictionary<int, (Physics.Vec3[], double[])>();

        [Tooltip("How strongly a track shows where the detector is in front of it. 0: not at all.")]
        [SerializeField, Range(0f, 1f)] private float hiddenOpacity = 0.6f;

        [Tooltip("Draw every track whole, whatever the clock says.")]
        [SerializeField] private bool wholeTracks;

        [Tooltip("Only the last part of each track is drawn, fading toward its tail: this fraction of the event's length in time. 0: the whole track stays.")]
        [SerializeField, Range(0f, 1f)] private float tail;

        /// <summary>The length of the fading tail as a fraction of the event's span in time; 0 leaves whole tracks.</summary>
        public float Tail { get => tail; set { tail = Mathf.Clamp01(value); ApplyClock(); } }

        public float HiddenOpacity { get => hiddenOpacity; set { hiddenOpacity = Mathf.Clamp01(value); ApplyClock(); } }
        public bool WholeTracks { get => wholeTracks; set { wholeTracks = value; ApplyClock(); } }

        /// <summary>What was drawn of the current event.</summary>
        public int Tracks { get; private set; }
        public int Points { get; private set; }
        public int Hidden { get; private set; }
        /// <summary>How many tracks were cut at the detector's box, or left out for beginning outside it (EventDrawing).</summary>
        public int Outside { get; private set; }
        private bool builtWithBox;
        /// <summary>How many trajectories the current <see cref="EventFilter"/> left out.</summary>
        public int Filtered { get; private set; }
        /// <summary>The box round everything drawn, in world space; empty if nothing is.</summary>
        public Bounds WorldBounds { get; private set; }

        private Physics.Event current = Physics.Event.Empty;
        private double clock;
        private GameObject drawn;
        private Mesh mesh;
        private Material material;
        // The step markers: dots at the tracks' points, drawn as hit marks are (Hit.shader), without the flare.
        private GameObject markersDrawn;
        private Mesh markerMesh;
        private Material markerMaterial;
        private static readonly int MarkerTimeId = Shader.PropertyToID("_RVHitTime"), MarkerFlareId = Shader.PropertyToID("_RVHitFlare");

        /// <summary>How many step markers are drawn for the current event.</summary>
        public int StepMarkers { get; private set; }

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            EventQueue.Register(this); // which hands over the current event and clock at once
            DetectorRenderer.AnyRebuilt += OnDetectorRebuilt;
        }

        // The detector's geometry has (again) been read and drawn — after a script reload it is read
        // after this layer was built, when nothing could yet be placed in it or ended at its box:
        // what is drawn is built again with it. (In the editor no frame comes round to notice.)
        private void OnDetectorRebuilt(DetectorRenderer rebuilt)
        {
            if (this != null && rebuilt == GetComponent<DetectorRenderer>()) Rebuild();
        }

        private void OnDisable()
        {
            active.Remove(this);
            EventPlayer.Forget(this);
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            DetectorRenderer.AnyRebuilt -= OnDetectorRebuilt;
            EventQueue.Unregister(this);
            Discard();
        }

        public void OnEvent(Physics.Event next)
        {
            current = next ?? Physics.Event.Empty;
            Rebuild();
        }

        public void OnClock(double timeNs)
        {
            clock = timeNs;
            ApplyClock();
        }

        public void OnStyleChanged() => Rebuild();

        // How the detector's parts were placed when the lines were built: taken apart further (or put
        // back, or a part moved), the tracks follow the parts they run through.
        private long placedFor;

        private void Update()
        {
            if (current.TrackPoints.Count < 2) return;
            DetectorRenderer detector = GetComponent<DetectorRenderer>();
            // Built before the detector was drawn (straight after a script reload): there was no box to
            // end the tracks at. Built again once there is.
            bool boxNow = detector != null && detector.LastReport != null && detector.LastReport.SolidsDrawn > 0;
            if (boxNow != builtWithBox)
            {
                Rebuild();
                return;
            }
            if (ExplodedPlaces.Version(detector) != placedFor) Rebuild();
        }

        private void ApplyClock()
        {
            if (material == null) return;
            material.SetFloat(TimeId, wholeTracks ? 1e30f : (float)clock);
            material.SetFloat(HiddenOpacityId, Glow ? 1f : hiddenOpacity);
            material.SetFloat(GlowId, Glow ? 1f : 0f);
            material.SetFloat(TailId, wholeTracks ? 0f : tail * (float)(current.TimeMax - current.TimeMin));
            if (markerMaterial != null)
            {
                markerMaterial.SetFloat(MarkerTimeId, wholeTracks ? 1e30f : (float)clock);
                markerMaterial.SetFloat(MarkerFlareId, 1e-6f);
                markerMaterial.SetFloat(HiddenOpacityId, Glow ? 1f : hiddenOpacity);
            }
        }

        // How big a pixel is at the tracks, for the camera about to draw: what turns a dash's length
        // along a track into a length on screen.
        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (mesh == null || Tracks == 0) return;
            float pixel;
            if (camera.orthographic) pixel = 2f * camera.orthographicSize / Mathf.Max(1, camera.pixelHeight);
            else
            {
                float distance = Mathf.Max(0.05f, Vector3.Dot(WorldBounds.center - camera.transform.position, camera.transform.forward));
                pixel = 2f * distance * Mathf.Tan(0.5f * camera.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);
            }
            Shader.SetGlobalFloat(PixelId, pixel);
        }

        private void Discard()
        {
            if (mesh != null) DestroyGenerated(mesh);
            if (material != null) DestroyGenerated(material);
            mesh = null;
            material = null;
            if (drawn != null) DestroyGenerated(drawn);
            drawn = null;
            if (markerMesh != null) DestroyGenerated(markerMesh);
            if (markerMaterial != null) DestroyGenerated(markerMaterial);
            if (markersDrawn != null) DestroyGenerated(markersDrawn);
            markerMesh = null;
            markerMaterial = null;
            markersDrawn = null;
            // A script reload forgets `drawn` but leaves the object: remove any left behind.
            for (int i = transform.childCount - 1; i >= 0; i--)
                if (transform.GetChild(i).name == DrawnName || transform.GetChild(i).name == MarkersName) DestroyGenerated(transform.GetChild(i).gameObject);
            Tracks = Points = Hidden = Filtered = 0;
            WorldBounds = new Bounds();
        }

        private static void DestroyGenerated(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        /// <summary>Builds the lines for the current event with the current style.</summary>
        // The times of the points drawn: what paces the skipping of quiet time (EventPlayer.Drawn).
        private readonly List<double> drawnTimes = new List<double>();

        public void Rebuild()
        {
            Tracks = Points = Hidden = Filtered = StepMarkers = Outside = 0;
            CurvedSegments = CurvePoints = 0;
            drawnTimes.Clear();
            TrackPointTable table = current.TrackPoints;
            if (table.Count < 2 || !EventDrawing.ShowTracks)
            {
                if (drawn != null) drawn.SetActive(false);
                if (markersDrawn != null) markersDrawn.SetActive(false);
                WorldBounds = new Bounds();
                EventPlayer.Drawn(this, current, drawnTimes); // none
                return;
            }
            Shader shader = Resources.Load<Shader>("RootView/Track");
            if (shader == null) return;
            if (drawn == null)
            {
                drawn = new GameObject(DrawnName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                drawn.transform.SetParent(transform, false);
                mesh = new Mesh { name = "Tracks", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
                material = new Material(shader) { name = "Tracks", hideFlags = HideFlags.DontSave };
                drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
                var meshRenderer = drawn.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = material;
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            drawn.SetActive(true);

            var positions = new List<Vector3>();
            var tangents = new List<Vector3>();
            var side = new List<Vector2>();
            var when = new List<Vector2>();
            var style = new List<Vector2>();
            var colours = new List<Color>();
            var indices = new List<int>();
            ParticleStyleTable look = StyleOverride ?? ParticleStyleTable.Current;
            EventFilter filter = EventFilter.Current;
            bool filtering = !filter.IsOpen;
            ParticleTable particles = current.Particles;
            int picked = EventSelection.Particle < particles.Count ? EventSelection.Particle : -1;
            // The reconstructed tracks that stand for the particle picked out, as the file's links say.
            HashSet<int> pickedTracks = picked >= 0 ? TruthLinks.IndicesOf(current, new ItemRef(ItemKind.Particle, picked), ItemKind.Track) : null;
            TrackTable tracks = current.Tracks;
            look.ColourRange(current, out Quantity colourBy, out double colourLow, out double colourHigh);
            var run = new List<int>();
            var placed = new List<Physics.Vec3>();
            DetectorRenderer detector = GetComponent<DetectorRenderer>();
            placedFor = ExplodedPlaces.Version(detector);
            var markerPositions = new List<Vector3>();
            var markerCorners = new List<Vector2>();
            var markerWhen = new List<Vector2>();
            var markerColours = new List<Color>();
            var markerIndices = new List<int>();
            bool markers = look.StepMarkers;
            // What leaves the detector is drawn as far as its box (EventDrawing).
            builtWithBox = detector != null && detector.LastReport != null && detector.LastReport.SolidsDrawn > 0;
            bool clip = !EventDrawing.OutsideDetector && builtWithBox;
            Physics.Vec3 boxMin = clip ? detector.LastReport.DetectorMin : default, boxMax = clip ? detector.LastReport.DetectorMax : default;

            // Points come grouped by owner, in order along each trajectory: that is the contract.
            int start = 0;
            while (start < table.Count)
            {
                ItemRef owner = table.Owner[start];
                int end = start + 1;
                while (end < table.Count && table.Owner[end].Equals(owner)) end++;
                int count = end - start;
                if (count >= 2)
                {
                    int pdg = 0;
                    double charge = 0;
                    if (owner.Kind == ItemKind.Particle && owner.Index >= 0 && owner.Index < particles.Count)
                    {
                        pdg = particles.Pdg[owner.Index];
                        charge = particles.Charge[owner.Index];
                    }
                    else if (owner.Kind == ItemKind.Track && owner.Index >= 0 && owner.Index < tracks.Count)
                        charge = System.Math.Sign(tracks.QOverP[owner.Index]);
                    StyleRule rule = owner.Kind == ItemKind.Particle && owner.Index >= 0 && owner.Index < particles.Count
                        ? look.Resolve(current, owner.Index)
                        : look.Resolve(pdg, charge, table.Stage[start]);
                    if (filtering && !filter.Passes(current, owner, table.Stage[start])) Filtered++;
                    else if (!rule.Visible) Hidden++;
                    else
                    {
                        float width = rule.Width * look.WidthScale;
                        float lineStyle = rule.LineStyle;
                        Color colour = owner.Kind == ItemKind.Particle ? look.ColourOf(current, owner.Index, rule, colourBy, colourLow, colourHigh) : rule.Colour;
                        // The incoming beams are what an event begins with: drawn heavy, so that they are
                        // seen along a beam pipe that lies exactly where they do.
                        if (owner.Kind == ItemKind.Particle && Paths.IsBeam(current, owner.Index))
                        {
                            width = Mathf.Max(width * 2.5f, 5f);
                            lineStyle = 1f; // solid, whatever the generator's own paths are drawn with
                            if (StyleOverride != null && BeamColour.a > 0) colour = BeamColour;
                        }
                        // A particle picked out is drawn heavier, and the rest fainter.
                        // A particle picked out is drawn heavier, and the rest fainter; so is the track
                        // reconstructed from it.
                        if (picked >= 0)
                        {
                            bool it = owner.Kind == ItemKind.Particle ? owner.Index == picked : owner.Kind == ItemKind.Track && pickedTracks.Contains(owner.Index);
                            if (it) width = Mathf.Max(width * 2.2f, width + 2f);
                            else colour.a *= 0.3f;
                        }
                        run.Clear();
                        for (int i = start; i < end; i++) run.Add(i);
                        // With the parts it runs through, if the detector is taken apart (ExplodedPlaces).
                        ExplodedPlaces.Track(current, detector, start, count, placed);
                        // As far as the detector's box, unless what lies outside is asked for: where it
                        // leaves, a last point on the box itself (found where the track is, not where a
                        // taken-apart detector's parts have been moved to).
                        bool left = false;
                        double leftTime = 0, leftAlong = 0;
                        if (clip)
                        {
                            int inside = 0;
                            while (inside < count && EventDrawing.Within(table.Position[start + inside], boxMin, boxMax)) inside++;
                            if (inside < count)
                            {
                                Outside++;
                                placed.RemoveRange(inside, count - inside);
                                if (inside > 0 && placedFor == 0)
                                {
                                    Physics.Vec3 a = table.Position[start + inside - 1], b = table.Position[start + inside];
                                    double f = EventDrawing.ExitFraction(a, b, boxMin, boxMax);
                                    placed.Add(a + (b - a) * f);
                                    leftTime = table.Time[start + inside - 1] + (table.Time[start + inside] - table.Time[start + inside - 1]) * f;
                                    leftAlong = table.PathLength[start + inside - 1] + (table.PathLength[start + inside] - table.PathLength[start + inside - 1]) * f;
                                    left = true;
                                }
                                count = placed.Count;
                            }
                        }
                        if (count < 2)
                        {
                            start = end;
                            continue;
                        }
                        int ownPoints = left ? count - 1 : count;
                        float TimeAt(int k) => (float)(k < ownPoints ? table.Time[run[k]] : leftTime);
                        double AlongAt(int k) => k < ownPoints ? table.PathLength[run[k]] : leftAlong;
                        // The line's points: the stored ones, and between two stored far apart the curve
                        // the particle followed through the field (SegmentCurve) — only where both points
                        // are where they were recorded (on a taken-apart detector, or through a moved part,
                        // they are moved off where the track ran), and not to the box's edge.
                        IField field = FieldSource != null ? FieldSource() : null;
                        if (field != null) CurvesFor(field);
                        line.Clear();
                        lineTimes.Clear();
                        lineAlong.Clear();
                        for (int k = 0; k < count; k++)
                        {
                            line.Add(placed[k]);
                            lineTimes.Add(TimeAt(k));
                            lineAlong.Add(AlongAt(k));
                            if (field == null || k + 1 >= ownPoints) continue;
                            if (!placed[k].Equals(table.Position[run[k]]) || !placed[k + 1].Equals(table.Position[run[k + 1]])) continue;
                            if (!CurveAfter(table, run[k], charge, field, out (Physics.Vec3[] Points, double[] Fractions) curve)) continue;
                            double t0 = TimeAt(k), t1 = TimeAt(k + 1), s0 = AlongAt(k), s1 = AlongAt(k + 1);
                            for (int c = 0; c < curve.Points.Length; c++)
                            {
                                double f = curve.Fractions[c];
                                line.Add(curve.Points[c]);
                                lineTimes.Add((float)(t0 + (t1 - t0) * f));
                                lineAlong.Add(s0 + (s1 - s0) * f);
                            }
                            CurvedSegments++;
                            CurvePoints += curve.Points.Length;
                        }
                        int drawnCount = line.Count;
                        int first = positions.Count;
                        for (int k = 0; k < drawnCount; k++)
                        {
                            Vector3 p = DetectorFrame.Point(line[k]);
                            Vector3 before = DetectorFrame.Point(line[Mathf.Max(k - 1, 0)]);
                            Vector3 after = DetectorFrame.Point(line[Mathf.Min(k + 1, drawnCount - 1)]);
                            Vector3 tangent = (after - before).normalized;
                            float along = (float)(lineAlong[k] * DetectorFrame.MetresPerCentimetre);
                            for (int edge = -1; edge <= 1; edge += 2)
                            {
                                positions.Add(p);
                                tangents.Add(tangent);
                                side.Add(new Vector2(edge, along));
                                when.Add(new Vector2(lineTimes[k], width));
                                style.Add(new Vector2(lineStyle, 0f));
                                colours.Add(colour);
                            }
                            if (k == 0) continue;
                            int a = first + 2 * (k - 1);
                            indices.Add(a); indices.Add(a + 1); indices.Add(a + 2);
                            indices.Add(a + 1); indices.Add(a + 3); indices.Add(a + 2);
                        }
                        Tracks++;
                        Points += count;
                        for (int k = 0; k < count; k++) drawnTimes.Add(TimeAt(k));
                        if (markers)
                            for (int k = 0; k < count; k++)
                            {
                                Vector3 at = DetectorFrame.Point(placed[k]);
                                int firstMarker = markerPositions.Count;
                                for (int corner = 0; corner < 4; corner++)
                                {
                                    markerPositions.Add(at);
                                    markerCorners.Add(new Vector2((corner & 1) == 0 ? -1f : 1f, corner < 2 ? -1f : 1f));
                                    markerWhen.Add(new Vector2(TimeAt(k), look.StepMarkerSize));
                                    markerColours.Add(look.StepMarkerColour);
                                }
                                markerIndices.Add(firstMarker); markerIndices.Add(firstMarker + 1); markerIndices.Add(firstMarker + 2);
                                markerIndices.Add(firstMarker + 1); markerIndices.Add(firstMarker + 3); markerIndices.Add(firstMarker + 2);
                                StepMarkers++;
                            }
                    }
                }
                start = end;
            }
            EventPlayer.Drawn(this, current, drawnTimes); // what is drawn paces the skipping of quiet time

            mesh.Clear();
            mesh.SetVertices(positions);
            mesh.SetNormals(tangents);
            mesh.SetUVs(0, side);
            mesh.SetUVs(1, when);
            mesh.SetUVs(2, style);
            mesh.SetColors(colours);
            mesh.SetTriangles(indices, 0, true);
            // The ribbon has no width until the shader gives it one: a box with some room, so that a
            // line along the edge of the view is not culled.
            Bounds local = mesh.bounds;
            local.Expand(0.5f);
            mesh.bounds = local;
            WorldBounds = positions.Count > 0
                ? new Bounds(transform.TransformPoint(local.center), Vector3.Scale(local.size, transform.lossyScale))
                : new Bounds();
            BuildMarkers(markerPositions, markerCorners, markerWhen, markerColours, markerIndices);
            ApplyClock();
        }

        // A track's line as drawn, rebuilt for each track: the stored points and the curves between.
        private readonly List<Physics.Vec3> line = new List<Physics.Vec3>();
        private readonly List<float> lineTimes = new List<float>();
        private readonly List<double> lineAlong = new List<double>();
        private readonly List<Physics.Vec3> curvePoints = new List<Physics.Vec3>();
        private readonly List<double> curveFractions = new List<double>();

        // The curves traced for the event shown and this field; traced afresh for another of either.
        private void CurvesFor(IField field)
        {
            if (ReferenceEquals(curvesOf, current) && curvesForField == fieldVersion) return;
            curves.Clear();
            curvesOf = current;
            curvesForField = fieldVersion;
        }

        // The curve from a stored point to the next one of the same trajectory, traced once and kept;
        // false where the line between them is straight enough (or the momenta are not known).
        private bool CurveAfter(TrackPointTable table, int i, double charge, IField field, out (Physics.Vec3[] Points, double[] Fractions) curve)
        {
            if (curves.TryGetValue(i, out curve)) return curve.Points != null;
            curve = (null, null);
            if (i + 1 < table.Count && table.HasMomentum[i] && table.HasMomentum[i + 1] &&
                SegmentCurve.Between(table.Position[i], table.Momentum[i], table.Position[i + 1], table.Momentum[i + 1], charge,
                    table.PathLength[i + 1] - table.PathLength[i], field, curvePoints, curveFractions))
                curve = (curvePoints.ToArray(), curveFractions.ToArray());
            curves[i] = curve;
            return curve.Points != null;
        }

        private void BuildMarkers(List<Vector3> positions, List<Vector2> corners, List<Vector2> when, List<Color> colours, List<int> indices)
        {
            if (positions.Count == 0)
            {
                if (markersDrawn != null) markersDrawn.SetActive(false);
                return;
            }
            Shader shader = Resources.Load<Shader>("RootView/Hit");
            if (shader == null) return;
            if (markersDrawn == null)
            {
                markersDrawn = new GameObject(MarkersName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                markersDrawn.transform.SetParent(transform, false);
                markerMesh = new Mesh { name = "Step markers", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
                markerMaterial = new Material(shader) { name = "Step markers", hideFlags = HideFlags.DontSave };
                markersDrawn.AddComponent<MeshFilter>().sharedMesh = markerMesh;
                var meshRenderer = markersDrawn.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = markerMaterial;
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            markersDrawn.SetActive(true);
            markerMesh.Clear();
            markerMesh.SetVertices(positions);
            markerMesh.SetUVs(0, corners);
            markerMesh.SetUVs(1, when);
            markerMesh.SetColors(colours);
            markerMesh.SetTriangles(indices, 0, true);
            Bounds local = markerMesh.bounds;
            local.Expand(0.5f);
            markerMesh.bounds = local;
        }
    }
}