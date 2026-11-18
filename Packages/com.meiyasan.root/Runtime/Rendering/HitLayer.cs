using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>What decides a hit's colour.</summary>
    public enum HitColour
    {
        /// <summary>The colour its particle is drawn in, by the current style.</summary>
        Particle = 0,
        /// <summary>One colour for each collection (each layer, each detector), from the palette.</summary>
        Collection = 1,
        /// <summary>Its energy deposit through the palette, from none to the event's largest.</summary>
        Energy = 2,
    }

    /// <summary>
    /// Draws the hits of the current event: a mark at each, appearing as the clock reaches its time.
    ///
    /// A sink of the <see cref="EventQueue"/>, on the detector's object like the track layer, and
    /// asking the same <see cref="EventFilter"/>: a hit whose particle is filtered out is not drawn.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class HitLayer : MonoBehaviour, IEventSink
    {
        private const string DrawnName = "Hits (generated)";

        /// <summary>One colour for every hit while set (the outreach display's); clear: as <see cref="ColourBy"/> says.</summary>
        public static Color ColourOverride = Color.clear;

        /// <summary>The colour of hits whose collection lies in no part of the detector shown (its alpha scales theirs).</summary>
        public static Color NoPartGrey = new Color(0.55f, 0.55f, 0.55f, 0.8f);
        /// <summary>How many hits lie in no part of the detector: left out, or drawn grey if what is outside is asked for (EventDrawing).</summary>
        public int InNoPart { get; private set; }
        /// <summary>How many hits lie in a part of the detector that holds no sensitive detector: passive material (drawn or not, as <see cref="EventDrawing.PassiveMaterial"/> says).</summary>
        public int InPassive { get; private set; }
        // Whether the detector's geometry was there to place the hits in when they were last built.
        private bool placedWithDetector;
        /// <summary>Collections whose name contains any of these are not drawn as hits (the outreach display draws calorimeters as towers). Empty: all are.</summary>
        public static string[] SkipCollections = new string[0];
        private static readonly int TimeId = Shader.PropertyToID("_RVHitTime"), FlareId = Shader.PropertyToID("_RVHitFlare");
        private static readonly int HiddenOpacityId = Shader.PropertyToID("_RVHiddenOpacity");
        private static readonly List<HitLayer> active = new List<HitLayer>();

        public static IReadOnlyList<HitLayer> All => active;

        [Tooltip("Diameter of a hit's mark, in pixels.")]
        [SerializeField, Range(2f, 24f)] private float size = 7f;
        [SerializeField] private HitColour colourBy = HitColour.Particle;
        [Tooltip("How strongly a hit shows where the detector is in front of it. 0: not at all.")]
        [SerializeField, Range(0f, 1f)] private float hiddenOpacity = 0.5f;
        [Tooltip("Show every hit, whatever the clock says.")]
        [SerializeField] private bool allHits;

        public float Size { get => size; set { size = Mathf.Clamp(value, 2f, 24f); Rebuild(); } }
        public HitColour ColourBy { get => colourBy; set { colourBy = value; Rebuild(); } }
        public float HiddenOpacity { get => hiddenOpacity; set { hiddenOpacity = Mathf.Clamp01(value); ApplyClock(); } }
        public bool AllHits { get => allHits; set { allHits = value; ApplyClock(); } }

        /// <summary>What was drawn of the current event, and what the filter left out.</summary>
        public int Hits { get; private set; }
        public int Filtered { get; private set; }
        /// <summary>How many of the drawn hits the clock has reached.</summary>
        public int Reached { get; private set; }

        private Physics.Event current = Physics.Event.Empty;
        private double clock;
        private GameObject drawn;
        private Mesh mesh;
        private Material material;
        private readonly List<double> times = new List<double>();

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            EventQueue.Register(this);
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
            DetectorRenderer.AnyRebuilt -= OnDetectorRebuilt;
            EventQueue.Unregister(this);
            EventPlayer.Forget(this);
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

        // How the detector's parts were placed when the hits were: taken apart further (or put back,
        // or a part moved), the hits follow their parts.
        private long placedFor;

        private void Update()
        {
            DetectorRenderer detector = GetComponent<DetectorRenderer>();
            // Built before the detector's geometry was read (straight after a script reload): no hit
            // could be placed, so none was left out — outside hits came back until something else
            // rebuilt the layer. Built again as soon as the geometry is there.
            if (current.Hits.Count > 0 && (detector != null && detector.Bundle != null) != placedWithDetector)
            {
                Rebuild();
                return;
            }
            if (Hits == 0 && Filtered == 0) return;
            if (ExplodedPlaces.Version(detector) != placedFor) Rebuild();
        }

        private void ApplyClock()
        {
            // Counted from the sorted times: the same number however the clock got here.
            int reached = 0;
            if (allHits) reached = times.Count;
            else
            {
                int low = 0, high = times.Count;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (times[middle] <= clock) low = middle + 1;
                    else high = middle;
                }
                reached = low;
            }
            Reached = reached;
            if (material == null) return;
            material.SetFloat(TimeId, allHits ? 1e30f : (float)clock);
            material.SetFloat(HiddenOpacityId, hiddenOpacity);
            // The flare lasts a fiftieth of the event: seen at any playing speed.
            material.SetFloat(FlareId, allHits ? 1e-6f : Mathf.Max(1e-6f, (float)(current.TimeMax - current.TimeMin) / 50f));
        }

        private void Discard()
        {
            if (mesh != null) DestroyGenerated(mesh);
            if (material != null) DestroyGenerated(material);
            mesh = null;
            material = null;
            if (drawn != null) DestroyGenerated(drawn);
            drawn = null;
            for (int i = transform.childCount - 1; i >= 0; i--)
                if (transform.GetChild(i).name == DrawnName) DestroyGenerated(transform.GetChild(i).gameObject);
            Hits = Filtered = Reached = 0;
            times.Clear();
        }

        private static void DestroyGenerated(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        /// <summary>The colour of one collection among several: spread along the palette.</summary>
        public static Color CollectionColour(int index, int count) =>
            RootPalette.Sample(count <= 1 ? 0.6f : 0.12f + 0.8f * index / (count - 1f));

        /// <summary>Builds the marks for the current event with the current style and filter.</summary>
        public void Rebuild()
        {
            Hits = Filtered = 0;
            times.Clear();
            HitTable table = current.Hits;
            if (table.Count == 0 || !EventDrawing.ShowHits)
            {
                if (drawn != null) drawn.SetActive(false);
                Reached = 0;
                EventPlayer.Drawn(this, current, times); // none
                return;
            }
            Shader shader = Resources.Load<Shader>("RootView/Hit");
            if (shader == null) return;
            if (drawn == null)
            {
                drawn = new GameObject(DrawnName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                drawn.transform.SetParent(transform, false);
                mesh = new Mesh { name = "Hits", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
                material = new Material(shader) { name = "Hits", hideFlags = HideFlags.DontSave };
                drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
                var meshRenderer = drawn.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = material;
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            drawn.SetActive(true);

            var positions = new List<Vector3>();
            var corners = new List<Vector2>();
            var when = new List<Vector2>();
            var colours = new List<Color>();
            var indices = new List<int>();
            ParticleStyleTable look = TrackLayer.StyleOverride ?? ParticleStyleTable.Current;
            EventFilter filter = EventFilter.Current;
            var skipped = new bool[current.Collections.Count];
            for (int c = 0; c < skipped.Length; c++)
                foreach (string part in SkipCollections)
                    if (!string.IsNullOrEmpty(part) && current.Collections[c] != null && current.Collections[c].IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0) skipped[c] = true;
            bool filtering = !filter.IsOpen;
            DetectorRenderer detector = GetComponent<DetectorRenderer>();
            placedFor = ExplodedPlaces.Version(detector);
            // A hit lying in no part of the detector (a simulation's deposit in the air of the world,
            // or a hit of a geometry other than the one shown) is drawn grey: real, but no detector's.
            // Decided for each hit, from the part it lies in (found once per event, ExplodedPlaces).
            bool placing = detector != null && detector.Bundle != null;
            InNoPart = InPassive = 0;
            placedWithDetector = placing;
            ParticleTable particles = current.Particles;
            int picked = EventSelection.Particle < particles.Count ? EventSelection.Particle : -1;
            // whether each part measures, asked once per part rather than once per hit (each asking
            // classified the detector afresh: 640 ms for 11,555 hits)
            int partCount = placing ? detector.Subsystems.Count : 0;
            var measures = new bool[partCount];
            for (int part = 0; part < partCount; part++) measures[part] = EventDrawing.PartMeasures == null || EventDrawing.PartMeasures(part);
            bool displaced = placedFor != 0;
            look.ColourRange(current, out Quantity byQuantity, out double colourLow, out double colourHigh);
            double most = 0;
            if (colourBy == HitColour.Energy)
                for (int i = 0; i < table.Count; i++) most = System.Math.Max(most, table.Energy[i]);

            for (int i = 0; i < table.Count; i++)
            {
                int particle = table.Particle[i];
                bool owned = particle >= 0 && particle < particles.Count;
                int collection = table.Collection[i];
                if (collection >= 0 && collection < skipped.Length && skipped[collection]) continue;
                if (filtering && !filter.PassesHit(current, i))
                {
                    Filtered++;
                    continue;
                }
                Color colour;
                switch (colourBy)
                {
                    case HitColour.Collection:
                        colour = CollectionColour(table.Collection[i], current.Collections.Count);
                        break;
                    case HitColour.Energy:
                        colour = RootPalette.Sample(most > 0 ? (float)(table.Energy[i] / most) : 0f);
                        break;
                    default:
                        colour = owned ? look.ColourOf(current, particle, look.Resolve(current, particle), byQuantity, colourLow, colourHigh) : look.Default.Colour;
                        break;
                }
                if (ColourOverride.a > 0) colour = ColourOverride;
                int inPart = placing ? ExplodedPlaces.PartOfHit(current, detector, i) : -1;
                bool inNoPart = placing && inPart < 0;
                if (placing && inPart >= 0 && inPart < partCount && !measures[inPart])
                {
                    InPassive++;
                    if (!EventDrawing.PassiveMaterial) continue; // counted, not drawn
                }
                if (inNoPart && !EventDrawing.OutsideDetector)
                {
                    InNoPart++; // counted, not drawn
                    continue;
                }
                if (inNoPart)
                {
                    colour = new Color(NoPartGrey.r, NoPartGrey.g, NoPartGrey.b, colour.a * NoPartGrey.a);
                    InNoPart++;
                }
                float mark = size;
                if (picked >= 0)
                {
                    if (particle == picked) mark = size * 1.7f;
                    else colour.a *= 0.3f;
                }
                // With the part it lies in, if the detector is taken apart (ExplodedPlaces).
                Vector3 p = DetectorFrame.Point(displaced ? ExplodedPlaces.Hit(current, detector, i) : table.Position[i]);
                int first = positions.Count;
                for (int corner = 0; corner < 4; corner++)
                {
                    positions.Add(p);
                    corners.Add(new Vector2((corner & 1) == 0 ? -1f : 1f, corner < 2 ? -1f : 1f));
                    when.Add(new Vector2((float)table.Time[i], mark));
                    colours.Add(colour);
                }
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
                indices.Add(first + 1); indices.Add(first + 3); indices.Add(first + 2);
                times.Add(table.Time[i]);
                Hits++;
            }
            times.Sort();
            EventPlayer.Drawn(this, current, times); // what is drawn paces the skipping of quiet time

            mesh.Clear();
            mesh.SetVertices(positions);
            mesh.SetUVs(0, corners);
            mesh.SetUVs(1, when);
            mesh.SetColors(colours);
            mesh.SetTriangles(indices, 0, true);
            // A mark has no size until the shader gives it one: room for one at the edge of the view.
            Bounds local = mesh.bounds;
            local.Expand(0.5f);
            mesh.bounds = local;
            ApplyClock();
        }
    }
}
