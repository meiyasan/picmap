using System;
using System.Collections.Generic;
using System.IO;
using RootView.Geometry;
using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// Draws a geometry bundle.
    ///
    /// The bundle is a DAG; what is drawn is a cut through it. Which volumes appear follows ROOT's
    /// own default rule so a picture here can be compared with one from ROOT: descend to the
    /// visibility level; draw a volume if it is visible and either has no daughters or sits at the
    /// last level (a container whose daughters are shown is not itself drawn); never draw the world.
    ///
    /// There is no GameObject per node. A detector has from thousands to millions of placed
    /// volumes; here they are baked into meshes per subsystem (a daughter of the world) and per
    /// colour, split only when a mesh grows large. Grouping by subsystem is what makes an exploded
    /// view a matter of moving a few dozen objects. The generated objects are flagged DontSave: they
    /// are a view of the bundle, rebuilt from it, and must never be written into a scene file.
    ///
    /// Each drawn solid is also remembered with its bounding box, so a ray can be tested against
    /// what is on screen (<see cref="Pick"/>) without colliders: zooming to the pointer and
    /// selecting a volume both come from that.
    /// </summary>
    /// <summary>Where a solid's colour comes from.</summary>
    public enum ColourSource
    {
        /// <summary>The file's own colours when it has any, otherwise one colour per subsystem.</summary>
        Auto = 0,

        /// <summary>
        /// What ROOT resolved for each volume. For a ROOT file written by DD4hep these are the
        /// detector's designed colours. GDML has no way to store a colour, so for GDML these are
        /// ROOT's guess from the material and are mostly grey.
        /// </summary>
        File = 1,

        /// <summary>One colour per subsystem: per daughter of the world, grouped by name ("MuonEndCap_1..5" is one).</summary>
        Subsystem = 2,

        /// <summary>One colour per material.</summary>
        Material = 3,
    }

    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetectorRenderer : MonoBehaviour
    {
        private static readonly List<DetectorRenderer> active = new List<DetectorRenderer>();

        /// <summary>Every enabled renderer. Scene searches miss DontSave objects; this does not.</summary>
        public static IReadOnlyList<DetectorRenderer> All => active;

        [Tooltip("The geometry bundle written by root-bridge convert. Absolute, or relative to the project folder.")]
        [SerializeField] private string bundlePath = string.Empty;

        // (Kept under its first name in the scenes saved before: "Vis Level" in the Inspector said nothing.)
        [Tooltip("How deep into the detector's parts the drawing goes: 1 draws the large assemblies as single shapes, each level more opens them into the parts they are made of. Higher is finer and heavier. (ROOT's visibility level, SetVisLevel.)")]
        [UnityEngine.Serialization.FormerlySerializedAs("visLevel")]
        [SerializeField, Min(0)] private int detailDepth = 3;

        [Tooltip("Stop adding solids once this many triangles are drawn. A safety net for huge geometries; the report says when it was hit.")]
        [SerializeField, Min(1000)] private int triangleBudget = 6_000_000;

        [Tooltip("Where colours come from. Auto uses the file's colours when it carries any (ROOT files from DD4hep do; GDML cannot).")]
        [SerializeField] private ColourSource colourSource = ColourSource.Auto;

        // (m_Opacity: "Opacity" in the Inspector, and not the number saved under "opacity" while 0 meant as it is made.)
        [Tooltip("How much of the detector shows against what is behind it. 0: none of it, only what happens in it. 0.5: as it is made (solid, or the glass of the outreach look). 1: nothing shows through it or through its tracks, hits, towers and jets, the picture otherwise the same; for a picture saved without its background, which then looks the same on any background put behind it.")]
        [SerializeField, Range(0f, 1f)] private float m_Opacity = 0.5f;

        [Tooltip("How light the detector is: 1 as its colours and its lighting make it, more for a lighter detector (as on a pale background, or the outreach look's dark glass made paler), less for a darker one.")]
        [SerializeField, Range(0f, 4f)] private float m_Luminosity = 1f;

        [Tooltip("How much colour the detector has: 1 as it is, 0 grey, more for stronger colours.")]
        [SerializeField, Range(0f, 2f)] private float m_Saturation = 1f;

        // RootView's own colours for when the file has none: twelve hues that stay apart from each
        // other under shading and for common colour-vision deficiencies. sRGB, 0xRRGGBB.
        private static readonly uint[] Palette =
        {
            0x4E79A7, 0xF28E2B, 0x59A14F, 0xE15759, 0x76B7B2, 0xEDC948,
            0xB07AA1, 0xFF9DA7, 0x9C755F, 0x86BCB6, 0x2F4B7C, 0x8CA252,
        };

        private const int ChunkVertexLimit = 1_000_000;
        private const string GeneratedName = "Detector (generated)";

        /// <summary>One daughter of the world, as drawn: the unit an exploded view moves.</summary>
        public sealed class Subsystem
        {
            public string Name;
            public int Volume;
            /// <summary>Bounds of what is drawn of it, in the detector's frame (cm), where the file puts it.</summary>
            public Vec3 Min, Max;
            /// <summary>
            /// Its average location: the centre of its solids, each counted by the size of its box, in
            /// the detector's frame (cm) where the file puts it. Unlike the middle of <see cref="Min"/>
            /// and <see cref="Max"/> it is not dragged to one side by a single far-flung piece.
            /// </summary>
            public Vec3 Centre;
            /// <summary>Where it is drawn, relative to where the file puts it, in the detector's frame (cm): the exploded view's displacement and the user's own.</summary>
            public Vec3 Offset => Exploded + Moved;
            /// <summary>Displacement applied by the exploded view (cm): a way of looking, undone when the view is.</summary>
            public Vec3 Exploded { get; internal set; }
            /// <summary>Displacement the user gave it (cm): a change to the geometry, kept and exported.</summary>
            public Vec3 Moved { get; internal set; }
            /// <summary>How the user turned it, about the detector's origin, before it is moved: a change to the geometry, kept and exported.</summary>
            public Rotation3 Turned { get; internal set; } = Rotation3.Identity;
            /// <summary>Where a point of the part, given where the file puts it (detector frame, cm), is drawn now: turned, then displaced.</summary>
            public Vec3 ToDrawn(Vec3 point) => Turned.Apply(point) + Offset;
            /// <summary>The inverse of <see cref="ToDrawn"/>: a point where it is drawn, back to where the file puts it.</summary>
            public Vec3 FromDrawn(Vec3 point) => Turned.Undo(point - Offset);
            public long Solids, Triangles;
            /// <summary>True while it is not drawn (see <see cref="SetSubsystemVisible"/>): neither seen, picked nor named.</summary>
            public bool Hidden { get; internal set; }
            internal GameObject Object;
            internal int FirstSolid, SolidCount;
        }

        /// <summary>One drawn solid: enough to test a ray against it and to say what it is.</summary>
        private struct DrawnSolid
        {
            public Placement Placement;
            public int Shape, Volume, Subsystem;
            public uint Rgba;
            public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ; // detector frame, cm
        }

        /// <summary>What a ray met.</summary>
        public struct Hit
        {
            /// <summary>Along the ray, in units of its direction's length.</summary>
            public double Distance;
            /// <summary>Where, in the detector's frame (cm), exploded position included.</summary>
            public Vec3 Point;
            public int Volume, Subsystem;
            /// <summary>Which drawn solid was met: an index for <see cref="SolidAt"/> and <see cref="HighlightSolid"/>.</summary>
            public int Solid;
        }

        private DetectorBundle bundle;
        private GameObject generated;
        private readonly List<Mesh> meshes = new List<Mesh>();
        private readonly List<Transform> meshTransforms = new List<Transform>();
        private readonly List<Material> meshMaterials = new List<Material>();
        private readonly List<Material> materials = new List<Material>();
        private readonly List<Subsystem> subsystems = new List<Subsystem>();
        private DrawnSolid[] drawn = System.Array.Empty<DrawnSolid>();

        public string BundlePath
        {
            get => bundlePath;
            set { bundlePath = value ?? string.Empty; }
        }

        public int VisLevel
        {
            get => detailDepth;
            set { detailDepth = Mathf.Max(0, value); }
        }

        public ColourSource ColourSource
        {
            get => colourSource;
            set { colourSource = value; }
        }

        /// <summary>
        /// How much of the detector shows against what is behind it: 0 none of it, 0.5 as it is made (solid, or
        /// the outreach look's glass), 1 nothing shows through it nor through what is drawn with it.
        /// </summary>
        public float Opacity
        {
            get => m_Opacity;
            set { m_Opacity = Mathf.Clamp01(value); ApplyOpacity(); }
        }

        /// <summary>How light the detector is: 1 as its colours and its lighting make it, more lighter, less darker.</summary>
        public float Luminosity
        {
            get => m_Luminosity;
            set { m_Luminosity = Mathf.Clamp(value, 0f, 4f); SetOpacityGlobals(); }
        }

        /// <summary>How much colour the detector has: 1 as it is, 0 grey, more for stronger colours.</summary>
        public float Saturation
        {
            get => m_Saturation;
            set { m_Saturation = Mathf.Clamp(value, 0f, 2f); SetOpacityGlobals(); }
        }

        private static readonly int GlassSolidId = Shader.PropertyToID("_RVGlassSolid"), GlassClearId = Shader.PropertyToID("_RVGlassClear"), GradeId = Shader.PropertyToID("_RVGlassGrade");
        // Every material of the detector's parts, with the opacity the file gives it (of 255; 255 for a solid part).
        private readonly Dictionary<Material, byte> fileAlphas = new Dictionary<Material, byte>();

        /// <summary>How far toward solid an opacity is: 0 up to the half, 1 at full.</summary>
        public static float SolidAt(float opacity) => Mathf.Clamp01(2f * Mathf.Clamp01(opacity) - 1f);

        /// <summary>How far toward gone an opacity is: 1 at none, 0 from the half up.</summary>
        public static float ClearAt(float opacity) => 1f - Mathf.Clamp01(2f * Mathf.Clamp01(opacity));

        /// <summary>The opacity (of 255) of a part at the detector's opacity: none at 0, the file's at the half, solid at 1.</summary>
        public static byte AlphaAt(byte fileAlpha, float opacity)
        {
            float shown = fileAlpha * (1f - ClearAt(opacity));
            return (byte)Mathf.RoundToInt(shown + (255f - shown) * SolidAt(opacity));
        }

        // The shaders' numbers: its lightness and colour, and for the glass, the tracks, hits, towers and jets, and the grid behind the detector.
        private void SetOpacityGlobals()
        {
            Shader.SetGlobalFloat(GlassSolidId, SolidAt(m_Opacity));
            Shader.SetGlobalFloat(GlassClearId, ClearAt(m_Opacity));
            // (Each from 1, so that a shader no detector has spoken to leaves the colours as they are.)
            Shader.SetGlobalVector(GradeId, new Vector4(m_Luminosity - 1f, m_Saturation - 1f, 0f, 0f));
        }

        /// <summary>Brings what is drawn in line with <see cref="Opacity"/>: the parts' materials, and the glass.</summary>
        public void ApplyOpacity()
        {
            SetOpacityGlobals();
            foreach (KeyValuePair<Material, byte> one in fileAlphas)
            {
                Material material = one.Key;
                if (material == null) continue;
                bool own = !material.HasProperty("_Surface");
                Color colour = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : material.color;
                byte alpha = AlphaAt(one.Value, m_Opacity);
                colour.a = alpha / 255f;
                if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour); else material.color = colour;
                Surface(material, own, alpha);
            }
            if (glass) ApplyGlass(); // one that became solid is glass as the solid ones are
        }

        // A material's way of being drawn for its opacity (of 255): blended after all that is solid, or solid itself.
        private static void Surface(Material material, bool own, byte alpha)
        {
            bool through = alpha < 255;
            material.SetFloat("_SrcBlend", (float)(through ? BlendMode.SrcAlpha : BlendMode.One));
            material.SetFloat("_DstBlend", (float)(through ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            material.SetFloat("_ZWrite", through ? 0f : 1f);
            if (!own && material.HasProperty("_Surface"))
            {
                material.SetFloat("_Surface", through ? 1f : 0f);
                material.SetFloat("_Blend", 0f);
                if (through) material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); else material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            material.SetOverrideTag("RenderType", through ? "Transparent" : "");
            material.renderQueue = through ? (int)RenderQueue.Transparent : -1;
        }

#if UNITY_EDITOR
        // The Inspector's slider, shown at once: at the editor's next turn, as materials are not to be touched while it validates.
        private bool opacityAsked;

        private void OnValidate()
        {
            if (opacityAsked) return;
            opacityAsked = true;
            UnityEditor.EditorApplication.update += OpacityOnce;
        }

        private void OpacityOnce()
        {
            UnityEditor.EditorApplication.update -= OpacityOnce;
            opacityAsked = false;
            if (this != null && isActiveAndEnabled) { ApplyOpacity(); UnityEditor.SceneView.RepaintAll(); }
        }
#endif

        public DetectorBundle Bundle => bundle;

        /// <summary>The meshes currently drawn. Each is in the space of the matching entry of <see cref="MeshTransforms"/>.</summary>
        public IReadOnlyList<Mesh> Meshes => meshes;
        public IReadOnlyList<Transform> MeshTransforms => meshTransforms;
        /// <summary>The material each mesh is drawn with.</summary>
        public IReadOnlyList<Material> MeshMaterials => meshMaterials;

        /// <summary>The daughters of the world that have something drawn, in the order they were met.</summary>
        public IReadOnlyList<Subsystem> Subsystems => subsystems;

        /// <summary>Raised after every rebuild, so views that depend on what is drawn can follow.</summary>
        public event System.Action<DetectorRenderer> Rebuilt;

        /// <summary>The materials in use, for views that set properties on all of them.</summary>
        public IReadOnlyList<Material> Materials => materials;

        /// <summary>What the last rebuild produced.</summary>
        public Report LastReport { get; private set; } = new Report();

        public sealed class Report
        {
            public bool Loaded;
            public string Error;
            public int VisLevel;
            public long NodesVisited;
            public long SolidsDrawn;
            public long Triangles;
            public long Vertices;
            public int Meshes;
            public int Colours;
            /// <summary>The colour source actually used (Auto resolved).</summary>
            public ColourSource ColourSource;
            public bool BudgetReached;
            /// <summary>Bounds of everything drawn, in Unity's frame (metres).</summary>
            public Bounds WorldBounds;
            /// <summary>The same in the detector's frame (cm): minimum and maximum corners.</summary>
            public Vec3 DetectorMin, DetectorMax;
            public double Seconds;
        }

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            Rebuild();
        }

        private void OnDisable()
        {
            active.Remove(this);
            Discard();
        }

        public string ResolvedBundlePath
        {
            get
            {
                if (string.IsNullOrEmpty(bundlePath)) return null;
                if (Path.IsPathRooted(bundlePath)) return bundlePath;
                // Application.dataPath is <project>/Assets in the editor.
                return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? string.Empty, bundlePath));
            }
        }

        /// <summary>Loads the bundle again and rebuilds what is drawn. Safe to call at any time.</summary>
        public Report Rebuild()
        {
            Discard();
            Highlighted = -1;
            HighlightedSolid = -1;
            var report = new Report { VisLevel = detailDepth };
            LastReport = report;
            string path = ResolvedBundlePath;
            if (path == null) return report;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                bundle = DetectorBundle.Load(path);
            }
            catch (BundleException failure)
            {
                bundle = null;
                report.Error = failure.Message;
                Debug.LogWarning($"RootView: {failure.Message}", this);
                return report;
            }
            report.Loaded = true;
            Build(report);
            report.Seconds = watch.Elapsed.TotalSeconds;
            ApplyHidden();
            // The meshes are new: whatever was drawn over the old ones is put over these by whoever asked.
            overlayMaterial = null;
            partsLabelled = false;
            SetOpacityGlobals();
            if (glass) ApplyGlass(); // the new meshes, as glass too
            Rebuilt?.Invoke(this);
            AnyRebuilt?.Invoke(this);
            return report;
        }

        private void Discard()
        {
            foreach (Mesh mesh in meshes) DestroyGenerated(mesh);
            foreach (Material material in materials) DestroyGenerated(material);
            meshes.Clear();
            meshTransforms.Clear();
            meshMaterials.Clear();
            materials.Clear();
            fileAlphas.Clear();
            subsystems.Clear();
            drawn = System.Array.Empty<DrawnSolid>();
            // The picked solid's own drawing hangs under a subsystem and goes with it; its mesh does not.
            if (pickedMesh != null) DestroyGenerated(pickedMesh);
            pickedMesh = null;
            pickedObject = null;
            pickedMaterial = null;
            throughMaterial = null;
            if (generated != null) DestroyGenerated(generated);
            generated = null;
            // A domain reload forgets `generated` but leaves the object: remove any left behind.
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                if (child.name == GeneratedName) DestroyGenerated(child.gameObject);
            }
        }

        private static void DestroyGenerated(UnityEngine.Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        // ---- building --------------------------------------------------------------------------

        private sealed class Batch
        {
            public readonly List<Vector3> Positions = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<int> Indices = new List<int>();
        }

        private void Build(Report report)
        {
            generated = new GameObject(GeneratedName) { hideFlags = HideFlags.DontSave };
            generated.transform.SetParent(transform, false);

            var batches = new Dictionary<(int subsystem, uint rgba), Batch>();
            var materialOf = new Dictionary<uint, Material>();
            var solids = new List<DrawnSolid>();

            // GDML cannot carry colours; a ROOT file can. Auto follows that.
            ColourSource source = colourSource;
            if (source == ColourSource.Auto)
                source = bundle.Meta.Value<string>("sourceFormat") == "gdml" ? ColourSource.Subsystem : ColourSource.File;
            report.ColourSource = source;
            var paletteIndexOf = new Dictionary<string, int>();

            // Depth-first over the cut. Explicit stack: depth is small, but a geometry is data and
            // data should not be able to overflow the call stack. `subsystem` is the index, in
            // `subsystems`, of the daughter of the world everything below belongs to.
            var stack = new Stack<(int volume, Placement placement, int depth, int subsystem)>();
            stack.Push((bundle.TopVolume, Placement.Identity, 0, -1));
            while (stack.Count > 0)
            {
                (int volumeIndex, Placement placement, int depth, int subsystem) = stack.Pop();
                report.NodesVisited++;
                BundleVolume volume = bundle.Volumes[volumeIndex];
                bool visible = (volume.Flags & VolumeFlags.Visible) != 0;
                bool showDaughters = (volume.Flags & VolumeFlags.VisibleDaughters) != 0 && depth < detailDepth && volume.NodeCount > 0;

                // ROOT's default: a container is replaced by its daughters, except at the last
                // level, where it stands for them. The world is only drawn if it is all there is.
                // A volume the file makes wholly transparent (100 % in ROOT) is not drawn, so not picked
                // either: drawn, the glass showed it while the solid look did not, and it could be
                // clicked where nothing was seen (a detector's vacuum, and its beam pipe walls).
                bool draw = volume.Shape >= 0 && visible && !showDaughters && (depth > 0 || volume.NodeCount == 0) && (volume.Rgba >> 24) != 0;
                if (draw && !report.BudgetReached)
                {
                    BundleShape shape = bundle.Shapes[volume.Shape];
                    if (report.Triangles + shape.IndexCount / 3 > triangleBudget)
                    {
                        report.BudgetReached = true;
                    }
                    else
                    {
                        if (subsystem < 0) subsystem = AddSubsystem(bundle.Name(volume.Name), volumeIndex); // the world itself
                        Subsystem owner = subsystems[subsystem];
                        uint rgba = ColourOf(volume, owner.Volume, source, paletteIndexOf);
                        if (!batches.TryGetValue((subsystem, rgba), out Batch batch))
                        {
                            batch = new Batch();
                            batches[(subsystem, rgba)] = batch;
                        }
                        if (batch.Positions.Count + shape.VertexCount > ChunkVertexLimit)
                            Flush(batch, MaterialFor(rgba, materialOf), owner, report);
                        var solid = new DrawnSolid { Placement = placement, Shape = volume.Shape, Volume = volumeIndex, Subsystem = subsystem, Rgba = rgba };
                        Append(batch, shape, placement, ref solid);
                        solids.Add(solid);
                        owner.Solids++;
                        owner.Triangles += shape.IndexCount / 3;
                        report.SolidsDrawn++;
                        report.Triangles += shape.IndexCount / 3;
                        report.Vertices += shape.VertexCount;
                    }
                }

                if (showDaughters)
                    for (uint k = 0; k < volume.NodeCount; k++)
                    {
                        BundleNode node = bundle.Nodes[volume.FirstNode + k];
                        // Each daughter of the world is a subsystem of its own, even when two of
                        // them place the same volume: an exploded view moves them separately.
                        int inSubsystem = depth == 0 ? AddSubsystem(bundle.Name(node.Name), (int)node.Volume) : subsystem;
                        stack.Push(((int)node.Volume, placement.Then(Placement.From(node)), depth + 1, inSubsystem));
                    }
            }

            foreach (KeyValuePair<(int subsystem, uint rgba), Batch> entry in batches)
                Flush(entry.Value, MaterialFor(entry.Key.rgba, materialOf), subsystems[entry.Key.subsystem], report);

            // Solids grouped by subsystem, so a ray that misses a subsystem's box skips all of it.
            solids.Sort((a, b) => a.Subsystem.CompareTo(b.Subsystem));
            drawn = solids.ToArray();
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (Subsystem each in subsystems)
            {
                each.Min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
                each.Max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
                each.FirstSolid = -1;
            }
            var weight = new double[subsystems.Count];
            var weighted = new Vec3[subsystems.Count];
            for (int i = 0; i < drawn.Length; i++)
            {
                DrawnSolid d = drawn[i];
                Subsystem owner = subsystems[d.Subsystem];
                if (owner.FirstSolid < 0) owner.FirstSolid = i;
                owner.SolidCount++;
                // By the size of its box, never quite nothing: a flat foil still has a place.
                double size = System.Math.Max(1e-9, (double)(d.MaxX - d.MinX + 1e-3) * (d.MaxY - d.MinY + 1e-3) * (d.MaxZ - d.MinZ + 1e-3));
                weight[d.Subsystem] += size;
                weighted[d.Subsystem] = weighted[d.Subsystem] + new Vec3(0.5 * (d.MinX + d.MaxX), 0.5 * (d.MinY + d.MaxY), 0.5 * (d.MinZ + d.MaxZ)) * size;
                owner.Min = new Vec3(System.Math.Min(owner.Min.X, d.MinX), System.Math.Min(owner.Min.Y, d.MinY), System.Math.Min(owner.Min.Z, d.MinZ));
                owner.Max = new Vec3(System.Math.Max(owner.Max.X, d.MaxX), System.Math.Max(owner.Max.Y, d.MaxY), System.Math.Max(owner.Max.Z, d.MaxZ));
                minX = System.Math.Min(minX, d.MinX); minY = System.Math.Min(minY, d.MinY); minZ = System.Math.Min(minZ, d.MinZ);
                maxX = System.Math.Max(maxX, d.MaxX); maxY = System.Math.Max(maxY, d.MaxY); maxZ = System.Math.Max(maxZ, d.MaxZ);
            }
            // Subsystems with nothing drawn at this visibility level are of no use to anyone.
            for (int i = subsystems.Count - 1; i >= 0; i--)
            {
                if (subsystems[i].SolidCount == 0) subsystems[i].Min = subsystems[i].Max = Vec3.Zero;
                subsystems[i].Centre = weight[i] > 0 ? weighted[i] / weight[i] : Vec3.Zero;
            }

            report.Colours = materialOf.Count;
            if (drawn.Length > 0)
            {
                report.DetectorMin = new Vec3(minX, minY, minZ);
                report.DetectorMax = new Vec3(maxX, maxY, maxZ);
                // The mirror swaps which corner is the minimum in x.
                Vector3 a = DetectorFrame.Point(minX, minY, minZ), b = DetectorFrame.Point(maxX, maxY, maxZ);
                var bounds = new Bounds((a + b) * 0.5f, Vector3.zero);
                bounds.Encapsulate(a);
                bounds.Encapsulate(b);
                report.WorldBounds = new Bounds(transform.TransformPoint(bounds.center), bounds.size);
            }
            if (report.BudgetReached)
                Debug.LogWarning($"RootView: the triangle budget ({triangleBudget:N0}) was reached at detail depth {detailDepth}; " +
                                 "some solids are not drawn. Lower the level or raise the budget.", this);
        }

        private int AddSubsystem(string name, int volume)
        {
            var host = new GameObject(name) { hideFlags = HideFlags.DontSave };
            host.transform.SetParent(generated.transform, false);
            var subsystem = new Subsystem { Name = name, Volume = volume, Object = host };
            if (movedByName.TryGetValue(name, out Vec3 moved)) subsystem.Moved = moved;
            if (turnedByName.TryGetValue(name, out Rotation3 turnedBefore)) subsystem.Turned = turnedBefore;
            subsystems.Add(subsystem);
            // What makes the part something of the scene: selected in the Hierarchy or by a click,
            // shown in the Inspector, moved with the move tool.
            DetectorPart part = host.AddComponent<DetectorPart>();
            part.Detector = this;
            part.Index = subsystems.Count - 1;
            Place(subsystem);
            return subsystems.Count - 1;
        }

        /// <summary>
        /// Moves a subsystem from where the file puts it, by a vector in the detector's frame (cm).
        /// This is how an exploded view is made; nothing is rebuilt.
        /// </summary>
        // Which subsystems are hidden, by name: a rebuild (another level of detail) makes them anew,
        // and what was hidden stays hidden.
        private readonly HashSet<string> hiddenNames = new HashSet<string>();

        /// <summary>Changes whenever a subsystem is shown or hidden.</summary>
        public int VisibilityVersion { get; private set; }

        /// <summary>
        /// Shows or hides one subsystem. A hidden one is not drawn, does not hide what is behind
        /// it, shows no cut face, and is passed through by picking and by the names.
        /// </summary>
        public void SetSubsystemVisible(int index, bool visible)
        {
            if (index < 0 || index >= subsystems.Count) return;
            Subsystem subsystem = subsystems[index];
            if (subsystem.Hidden == !visible) return;
            subsystem.Hidden = !visible;
            if (visible) hiddenNames.Remove(subsystem.Name);
            else hiddenNames.Add(subsystem.Name);
            if (subsystem.Object != null) subsystem.Object.SetActive(visible);
            if (!visible && Highlighted == index) Highlight(-1);
            VisibilityVersion++;
        }

        /// <summary>Shows every subsystem again.</summary>
        public void ShowAllSubsystems()
        {
            for (int i = 0; i < subsystems.Count; i++) SetSubsystemVisible(i, true);
        }

        private void ApplyHidden()
        {
            foreach (Subsystem subsystem in subsystems)
            {
                subsystem.Hidden = hiddenNames.Contains(subsystem.Name);
                if (subsystem.Object != null) subsystem.Object.SetActive(!subsystem.Hidden);
            }
            VisibilityVersion++;
        }

        public void SetSubsystemOffset(int index, Vec3 offsetCm)
        {
            Subsystem subsystem = subsystems[index];
            subsystem.Exploded = offsetCm;
            Place(subsystem);
        }

        // Where a part's object goes: the exploded view's displacement and the user's own, together.
        private static void Place(Subsystem subsystem)
        {
            if (subsystem.Object == null) return;
            Vec3 offset = subsystem.Offset;
            Transform t = subsystem.Object.transform;
            t.localPosition = DetectorFrame.Direction(offset.X, offset.Y, offset.Z) * (float)DetectorFrame.MetresPerCentimetre;
            t.localRotation = DetectorFrame.Rotation(subsystem.Turned);
            t.hasChanged = false;
        }

        // What the user moved and turned, by name: a rebuild makes the parts anew, and what was moved stays moved.
        private readonly Dictionary<string, Vec3> movedByName = new Dictionary<string, Vec3>();
        private readonly Dictionary<string, Rotation3> turnedByName = new Dictionary<string, Rotation3>();

        /// <summary>
        /// Turns a subsystem about the detector's origin (before any move), in the detector's frame —
        /// a change to the geometry, like <see cref="SetSubsystemMoved"/>: kept, exported, simulated.
        /// </summary>
        public void SetSubsystemTurned(int index, Rotation3 turned, bool tell = true)
        {
            if (index < 0 || index >= subsystems.Count) return;
            Subsystem subsystem = subsystems[index];
            subsystem.Turned = turned.IsIdentity ? Rotation3.Identity : turned;
            if (turned.IsIdentity) turnedByName.Remove(subsystem.Name);
            else turnedByName[subsystem.Name] = turned;
            Place(subsystem);
            if (tell) PartMoved?.Invoke(this, index);
        }

        /// <summary>Raised when a part was moved by the user (by its object's transform, or through <see cref="SetSubsystemMoved"/>).</summary>
        public static event System.Action<DetectorRenderer, int> PartMoved;

        /// <summary>Raised after any detector was rebuilt: for whoever has to do something to every new mesh.</summary>
        public static event System.Action<DetectorRenderer> AnyRebuilt;

        /// <summary>The object of the scene that stands for a subsystem; null if it is not drawn.</summary>
        public GameObject ObjectOf(int index) => index >= 0 && index < subsystems.Count ? subsystems[index].Object : null;

        /// <summary>
        /// Moves a subsystem from where the file puts it, by a vector in the detector's frame (cm) —
        /// as a change to the geometry, not as a way of looking at it: it stays through an exploded
        /// view and a rebuild, and is what a moved part is exported with.
        /// </summary>
        public void SetSubsystemMoved(int index, Vec3 movedCm, bool tell = true)
        {
            if (index < 0 || index >= subsystems.Count) return;
            Subsystem subsystem = subsystems[index];
            subsystem.Moved = movedCm;
            if (movedCm.SqrMagnitude > 0) movedByName[subsystem.Name] = movedCm;
            else movedByName.Remove(subsystem.Name);
            Place(subsystem);
            if (tell) PartMoved?.Invoke(this, index);
        }

        /// <summary>Called by a part whose object was moved in the scene: the move becomes the part's own.</summary>
        internal void PartTransformChanged(int index)
        {
            if (index < 0 || index >= subsystems.Count) return;
            Subsystem subsystem = subsystems[index];
            if (subsystem.Object == null) return;
            Transform t = subsystem.Object.transform;
            // A part is moved and turned; it is not stretched (ROOT would be asked for another solid).
            if (t.localScale != Vector3.one) t.localScale = Vector3.one;
            Vec3 offset = subsystem.Offset;
            Vector3 expected = DetectorFrame.Direction(offset.X, offset.Y, offset.Z) * (float)DetectorFrame.MetresPerCentimetre;
            Vector3 local = t.localPosition;
            Quaternion rotation = t.localRotation;
            t.hasChanged = false;
            bool turned = Quaternion.Angle(rotation, DetectorFrame.Rotation(subsystem.Turned)) > 1e-3f;
            bool moved = (local - expected).sqrMagnitude >= 1e-10f;
            if (!turned && !moved) return;
            if (turned) SetSubsystemTurned(index, DetectorFrame.ToDetector(rotation), !moved);
            // The object's frame is the detector's mirrored in x, in metres.
            Vec3 total = new Vec3(-local.x, local.y, local.z) / DetectorFrame.MetresPerCentimetre;
            if (moved) SetSubsystemMoved(index, total - subsystem.Exploded);
        }

        // ---- picking out a part ------------------------------------------------------------------

        private static readonly int HighlightId = Shader.PropertyToID("_RVHighlight");
        private MaterialPropertyBlock highlightBlock;

        /// <summary>The subsystem drawn picked out, or -1.</summary>
        public int Highlighted { get; private set; } = -1;

        /// <summary>One drawn solid: what it is and where.</summary>
        public struct Solid
        {
            /// <summary>Indices into the bundle's volumes and shapes, and into <see cref="Subsystems"/>.</summary>
            public int Volume, Shape, Subsystem;
            /// <summary>Its box in the detector's frame (cm), where the file puts it; the subsystem's offset is not included.</summary>
            public Vec3 Min, Max;
            /// <summary>The colour it is drawn in, 0xAABBGGRR.</summary>
            public uint Rgba;
            public int Triangles;
        }

        /// <summary>How many solids are drawn; they are numbered from 0.</summary>
        public int SolidCount => drawn != null ? drawn.Length : 0;

        public Solid SolidAt(int index)
        {
            DrawnSolid d = drawn[index];
            return new Solid
            {
                Volume = d.Volume, Shape = d.Shape, Subsystem = d.Subsystem, Rgba = d.Rgba,
                Min = new Vec3(d.MinX, d.MinY, d.MinZ), Max = new Vec3(d.MaxX, d.MaxY, d.MaxZ),
                Triangles = (int)(bundle.Shapes[d.Shape].IndexCount / 3),
            };
        }

        /// <summary>Where a solid is now, exploded or not, as a box in world space.</summary>
        public Bounds WorldBoundsOfSolid(int index)
        {
            Solid solid = SolidAt(index);
            var bounds = new Bounds();
            for (int corner = 0; corner < 8; corner++)
            {
                var p = subsystems[solid.Subsystem].ToDrawn(new Vec3((corner & 1) == 0 ? solid.Min.X : solid.Max.X, (corner & 2) == 0 ? solid.Min.Y : solid.Max.Y,
                                 (corner & 4) == 0 ? solid.Min.Z : solid.Max.Z));
                Vector3 world = transform.TransformPoint(DetectorFrame.Point(p));
                if (corner == 0) bounds = new Bounds(world, Vector3.zero);
                else bounds.Encapsulate(world);
            }
            return bounds;
        }

        private const string PickedName = "Picked solid";
        private GameObject pickedObject;
        private Mesh pickedMesh;
        private Material pickedMaterial;

        /// <summary>The single solid drawn picked out, or -1.</summary>
        public int HighlightedSolid { get; private set; } = -1;

        /// <summary>
        /// Picks out one solid (-1: none), letting any subsystem go. The solids of a subsystem are
        /// drawn merged, so one of them cannot be tinted where it is: it is drawn once more, alone,
        /// from the very same vertices and after the rest — at equal depth the later drawing wins,
        /// with no offset to tune and no fighting.
        /// </summary>
        public void HighlightSolid(int index)
        {
            if (index >= SolidCount) index = -1;
            if (index >= 0) Highlight(-1);
            HighlightedSolid = index;
            if (index < 0)
            {
                if (pickedObject != null) pickedObject.SetActive(false);
                return;
            }
            DrawnSolid solid = drawn[index];
            Subsystem owner = subsystems[solid.Subsystem];
            if (pickedMaterial == null)
            {
                Shader shader = Resources.Load<Shader>("RootView/Detector");
                if (shader == null) return; // the fallback shader cannot pick anything out
                pickedMaterial = new Material(shader) { name = "Detector picked solid", hideFlags = HideFlags.DontSave };
                pickedMaterial.SetFloat(HighlightId, 1f);
                pickedMaterial.renderQueue = (int)RenderQueue.Geometry + 1;
                // Among the detector's materials, so that it draws both faces while something is cut, as they do.
                materials.Add(pickedMaterial);
                if (materials.Count > 1 && materials[0] != null && materials[0].HasProperty("_Cull"))
                    pickedMaterial.SetFloat("_Cull", materials[0].GetFloat("_Cull"));
            }
            pickedMaterial.SetColor("_BaseColor", new Color32((byte)(solid.Rgba & 0xff), (byte)((solid.Rgba >> 8) & 0xff), (byte)((solid.Rgba >> 16) & 0xff), 255));
            if (pickedObject == null)
            {
                pickedObject = new GameObject(PickedName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                pickedMesh = new Mesh { name = PickedName, hideFlags = HideFlags.DontSave };
                pickedObject.AddComponent<MeshFilter>().sharedMesh = pickedMesh;
                var meshRenderer = pickedObject.AddComponent<MeshRenderer>();
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            {
                Material through = ThroughMaterial();
                pickedObject.GetComponent<MeshRenderer>().sharedMaterials = through != null ? new[] { pickedMaterial, through } : new[] { pickedMaterial };
            }
            // Under the same parent as the solid's own drawing, so it moves with an exploded view.
            pickedObject.transform.SetParent(owner.Object.transform, false);
            var batch = new Batch();
            DrawnSolid scratch = solid;
            Append(batch, bundle.Shapes[solid.Shape], solid.Placement, ref scratch);
            pickedMesh.Clear();
            pickedMesh.indexFormat = batch.Positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            pickedMesh.SetVertices(batch.Positions);
            pickedMesh.SetNormals(batch.Normals);
            pickedMesh.SetTriangles(batch.Indices, 0, true);
            pickedObject.SetActive(true);
        }

        /// <summary>Picks out one subsystem (-1: none), letting any single solid go. Nothing is rebuilt: its renderers get a property each.</summary>
        public void Highlight(int index)
        {
            if (index >= subsystems.Count) index = -1;
            if (index >= 0 && HighlightedSolid >= 0) HighlightSolid(-1);
            if (Highlighted >= 0 && Highlighted < subsystems.Count) SetHighlight(subsystems[Highlighted], false);
            Highlighted = index;
            if (index >= 0) SetHighlight(subsystems[index], true);
        }

        private void SetHighlight(Subsystem subsystem, bool on)
        {
            if (subsystem.Object == null) return;
            if (highlightBlock == null) highlightBlock = new MaterialPropertyBlock();
            highlightBlock.Clear();
            highlightBlock.SetFloat(HighlightId, 1f);
            Material through = on ? ThroughMaterial() : null;
            for (int i = 0; i < meshTransforms.Count; i++)
            {
                Transform part = meshTransforms[i];
                if (part == null || part.parent != subsystem.Object.transform) continue;
                var meshRenderer = part.GetComponent<MeshRenderer>();
                if (meshRenderer == null) continue;
                meshRenderer.SetPropertyBlock(on ? highlightBlock : null);
                // Drawn a second time where it is hidden, so that a part behind another still shows; see PickedThrough.shader.
                AssignMaterials(meshRenderer, i, through);
            }
        }

        private Material overlayMaterial;
        private bool glass;

        /// <summary>
        /// The detector drawn as glass (the outreach look): every solid see-through, its outline
        /// brighter than its face. Only the nearest surface of each pixel is drawn, so nested parts
        /// do not pile up into a white blur — chosen against an image of the nearest surfaces that
        /// DetectorView draws before each camera, not by writing depth, so that what is drawn after
        /// the glass (the Scene view's grid) still shows through. How it looks is the shader's
        /// globals (_RVGlass).
        /// </summary>
        public bool Glass
        {
            get => glass;
            set
            {
                if (glass == value) return;
                glass = value;
                ApplyGlass();
            }
        }

        // Opaque materials blend while the detector is glass; the see-through ones blend anyway.
        // Glass alone would add up every nested shell of a collider detector into something
        // opaque, so each pixel draws only the nearest surface (see Glass). The glass writes no
        // depth and takes no part in the depth passes, so nothing drawn after it is hidden by it.
        private void ApplyGlass()
        {
            AssignAll();
            Shader own = Resources.Load<Shader>("RootView/Detector");
            foreach (Material material in materials)
            {
                if (material == null || material.shader != own || !material.HasProperty("_BaseColor")) continue;
                material.SetShaderPassEnabled("DepthOnly", !glass);
                material.SetShaderPassEnabled("DepthNormals", !glass);
                if (material.GetColor("_BaseColor").a < 1f) continue;
                material.SetFloat("_SrcBlend", (float)(glass ? BlendMode.SrcAlpha : BlendMode.One));
                material.SetFloat("_DstBlend", (float)(glass ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                material.SetFloat("_ZWrite", glass ? 0f : 1f);
            }
        }

        /// <summary>
        /// Draws every mesh once more with another material, after its own (null: no more). What a
        /// view uses to draw something over the whole detector — the outline of what was cut away.
        /// </summary>
        public void SetOverlay(Material material)
        {
            if (overlayMaterial == material) return;
            overlayMaterial = material;
            AssignAll();
        }

        /// <summary>How many subsystems' outlines can be told apart at one pixel: 4 images of 4 channels.</summary>
        public const int PartChannels = 16;

        private bool partsLabelled;

        /// <summary>
        /// Writes into every mesh, as its third texture coordinate, the subsystem it belongs to (its
        /// index plus one) and a channel (0 to <see cref="PartChannels"/> - 1) — what the outline of
        /// each subsystem inside what is cut away is found from. Subsystems whose boxes overlap,
        /// which can overlap on screen, get different channels while there are enough; past that,
        /// the one it shares least with. Done once per build, when first asked for.
        /// </summary>
        public void LabelParts()
        {
            if (partsLabelled) return;
            int count = subsystems.Count;
            var channel = new int[count];
            var order = new List<int>();
            for (int i = 0; i < count; i++) order.Add(i);
            double Size(int i) { Vec3 d = subsystems[i].Max - subsystems[i].Min; return System.Math.Max(0, d.X) * System.Math.Max(0, d.Y) * System.Math.Max(0, d.Z); }
            order.Sort((a, b) => Size(b).CompareTo(Size(a)));
            double Overlap(int a, int b)
            {
                Subsystem p = subsystems[a], q = subsystems[b];
                double x = System.Math.Min(p.Max.X, q.Max.X) - System.Math.Max(p.Min.X, q.Min.X) + 1;
                double y = System.Math.Min(p.Max.Y, q.Max.Y) - System.Math.Max(p.Min.Y, q.Min.Y) + 1;
                double z = System.Math.Min(p.Max.Z, q.Max.Z) - System.Math.Max(p.Min.Z, q.Min.Z) + 1;
                return x > 0 && y > 0 && z > 0 ? x * y * z : 0;
            }
            var done = new List<int>();
            foreach (int s in order)
            {
                var shared = new double[PartChannels];
                var used = new bool[PartChannels];
                foreach (int t in done)
                {
                    double o = Overlap(s, t);
                    if (o <= 0) continue;
                    used[channel[t]] = true;
                    shared[channel[t]] += o;
                }
                int pick = -1;
                for (int c = 0; c < PartChannels && pick < 0; c++) if (!used[c]) pick = c;
                if (pick < 0)
                {
                    pick = 0;
                    for (int c = 1; c < PartChannels; c++) if (shared[c] < shared[pick]) pick = c;
                }
                channel[s] = pick;
                done.Add(s);
            }
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < count; i++) if (subsystems[i].Object != null) index[subsystems[i].Object.transform] = i;
            var labels = new List<Vector2>();
            for (int i = 0; i < meshes.Count && i < meshTransforms.Count; i++)
            {
                if (meshes[i] == null || meshTransforms[i] == null || !index.TryGetValue(meshTransforms[i].parent, out int k)) continue;
                labels.Clear();
                var label = new Vector2(k + 1, channel[k]);
                for (int v = 0; v < meshes[i].vertexCount; v++) labels.Add(label);
                meshes[i].SetUVs(2, labels);
            }
            partsLabelled = true;
        }

        private void AssignAll()
        {
            for (int i = 0; i < meshTransforms.Count; i++)
            {
                Transform part = meshTransforms[i];
                if (part == null) continue;
                var meshRenderer = part.GetComponent<MeshRenderer>();
                if (meshRenderer == null) continue;
                bool picked = Highlighted >= 0 && Highlighted < subsystems.Count && subsystems[Highlighted].Object != null && part.parent == subsystems[Highlighted].Object.transform;
                AssignMaterials(meshRenderer, i, picked ? ThroughMaterial() : null);
            }
        }

        // A mesh's own material, then the one that shows a picked part through what hides it, then the overlay.
        private void AssignMaterials(MeshRenderer meshRenderer, int index, Material through)
        {
            var all = new List<Material>(4);
            all.Add(meshMaterials[index]);
            if (through != null) all.Add(through);
            if (overlayMaterial != null) all.Add(overlayMaterial);
            meshRenderer.sharedMaterials = all.ToArray();
        }

        private Material throughMaterial;

        // What draws a picked part over whatever is in front of it. Null if the package's shader is missing.
        private Material ThroughMaterial()
        {
            if (throughMaterial != null) return throughMaterial;
            Shader shader = Resources.Load<Shader>("RootView/PickedThrough");
            if (shader == null) return null;
            throughMaterial = new Material(shader) { name = "Detector picked, seen through", hideFlags = HideFlags.DontSave };
            materials.Add(throughMaterial); // discarded with the rest
            return throughMaterial;
        }

        /// <summary>Which subsystem an object of the generated hierarchy stands for, or -1: the objects named after the subsystems, as the Hierarchy shows them.</summary>
        public int SubsystemOf(GameObject candidate)
        {
            if (candidate == null) return -1;
            for (int i = 0; i < subsystems.Count; i++)
                if (subsystems[i].Object == candidate) return i;
            return -1;
        }

        /// <summary>True for anything this renderer generated: the objects it draws with.</summary>
        public bool IsGenerated(GameObject candidate) =>
            candidate != null && generated != null && candidate.transform.IsChildOf(generated.transform);

        /// <summary>Where a subsystem is now, exploded or not, as a box in world space.</summary>
        public Bounds WorldBoundsOf(int index)
        {
            Subsystem part = subsystems[index];
            var bounds = new Bounds();
            for (int corner = 0; corner < 8; corner++)
            {
                var p = part.ToDrawn(new Vec3((corner & 1) == 0 ? part.Min.X : part.Max.X, (corner & 2) == 0 ? part.Min.Y : part.Max.Y,
                                 (corner & 4) == 0 ? part.Min.Z : part.Max.Z));
                Vector3 world = transform.TransformPoint(DetectorFrame.Point(p));
                if (corner == 0) bounds = new Bounds(world, Vector3.zero);
                else bounds.Encapsulate(world);
            }
            return bounds;
        }

        // ---- picking ---------------------------------------------------------------------------

        /// <summary>
        /// The nearest drawn surface along a ray given in the detector's frame (cm), or false.
        /// <paramref name="hidden"/>, if given, says which points are cut away by a sectional view
        /// and must be passed through. Exploded positions are honoured.
        ///
        /// No colliders are involved: the ray is tested against each subsystem's box, then each of
        /// its solids' boxes, then the triangles of the few solids left, in the solid's own frame.
        /// </summary>
        public bool Pick(Vec3 origin, Vec3 direction, out Hit hit, System.Func<Vec3, bool> hidden = null, int onlySubsystem = -1)
        {
            hit = new Hit { Distance = double.MaxValue, Volume = -1, Subsystem = -1, Solid = -1 };
            if (bundle == null) return false;
            for (int s = 0; s < subsystems.Count; s++)
            {
                if (onlySubsystem >= 0 && s != onlySubsystem) continue;
                Subsystem subsystem = subsystems[s];
                if (subsystem.SolidCount == 0 || subsystem.Hidden) continue;
                // Moving and turning the subsystem is the same as moving and turning the ray back.
                Vec3 o = subsystem.FromDrawn(origin);
                Vec3 d = subsystem.Turned.Undo(direction);
                if (!RayMeetsBox(o, d, subsystem.Min.X, subsystem.Min.Y, subsystem.Min.Z, subsystem.Max.X, subsystem.Max.Y, subsystem.Max.Z, hit.Distance)) continue;
                for (int i = subsystem.FirstSolid; i < subsystem.FirstSolid + subsystem.SolidCount; i++)
                {
                    DrawnSolid solid = drawn[i];
                    if (!RayMeetsBox(o, d, solid.MinX, solid.MinY, solid.MinZ, solid.MaxX, solid.MaxY, solid.MaxZ, hit.Distance)) continue;
                    PickSolid(solid, i, s, o, d, subsystem, hidden, ref hit);
                }
            }
            return hit.Volume >= 0;
        }

        private void PickSolid(in DrawnSolid solid, int solidIndex, int subsystemIndex, Vec3 o, Vec3 d, Subsystem part, System.Func<Vec3, bool> hidden, ref Hit hit)
        {
            BundleShape shape = bundle.Shapes[solid.Shape];
            Placement p = solid.Placement;
            for (uint t = 0; t < shape.IndexCount; t += 3)
            {
                BundleVertex va = bundle.Vertices[shape.VertexStart + bundle.Indices[shape.IndexStart + t]];
                BundleVertex vb = bundle.Vertices[shape.VertexStart + bundle.Indices[shape.IndexStart + t + 1]];
                BundleVertex vc = bundle.Vertices[shape.VertexStart + bundle.Indices[shape.IndexStart + t + 2]];
                Vec3 a = p.Point(va.Px, va.Py, va.Pz), e1 = p.Point(vb.Px, vb.Py, vb.Pz) - a, e2 = p.Point(vc.Px, vc.Py, vc.Pz) - a;
                // Moller-Trumbore, either facing.
                Vec3 h = Vec3.Cross(d, e2);
                double det = Vec3.Dot(e1, h);
                if (System.Math.Abs(det) < 1e-18) continue;
                Vec3 sv = o - a;
                double u = Vec3.Dot(sv, h) / det;
                if (u < 0 || u > 1) continue;
                Vec3 q = Vec3.Cross(sv, e1);
                double v = Vec3.Dot(d, q) / det;
                if (v < 0 || u + v > 1) continue;
                double distance = Vec3.Dot(e2, q) / det;
                if (distance <= 0 || distance >= hit.Distance) continue;
                Vec3 point = part.ToDrawn(o + d * distance);
                if (hidden != null && hidden(point)) continue;
                hit = new Hit { Distance = distance, Point = point, Volume = solid.Volume, Subsystem = subsystemIndex, Solid = solidIndex };
            }
        }

        private static bool RayMeetsBox(Vec3 o, Vec3 d, double minX, double minY, double minZ, double maxX, double maxY, double maxZ, double nearerThan)
        {
            double near = 0, far = nearerThan;
            if (!Slab(o.X, d.X, minX, maxX, ref near, ref far)) return false;
            if (!Slab(o.Y, d.Y, minY, maxY, ref near, ref far)) return false;
            return Slab(o.Z, d.Z, minZ, maxZ, ref near, ref far);
        }

        private static bool Slab(double o, double d, double min, double max, ref double near, ref double far)
        {
            if (System.Math.Abs(d) < 1e-300) return o >= min && o <= max;
            double a = (min - o) / d, b = (max - o) / d;
            if (a > b) { double swap = a; a = b; b = swap; }
            if (a > near) near = a;
            if (b < far) far = b;
            return near <= far;
        }

        private uint ColourOf(in BundleVolume volume, int subsystemVolume, ColourSource source, Dictionary<string, int> paletteIndexOf)
        {
            if (source == ColourSource.File) return volume.Rgba;
            string key = source == ColourSource.Material
                ? (volume.Material >= 0 ? bundle.Name(bundle.Materials[volume.Material].Name) : string.Empty)
                : Stem(bundle.Name(bundle.Volumes[subsystemVolume].Name));
            // Colours are handed out in the order groups are first met, so the same file always
            // gets the same colours and the first twelve groups never share one.
            if (!paletteIndexOf.TryGetValue(key, out int index))
            {
                index = paletteIndexOf.Count;
                paletteIndexOf[key] = index;
            }
            uint rgb = Palette[index % Palette.Length];
            // Past twelve groups the hues repeat, darker each time round.
            float shade = 1f / (1f + 0.35f * (index / Palette.Length));
            uint r = (uint)(((rgb >> 16) & 0xff) * shade), g = (uint)(((rgb >> 8) & 0xff) * shade), b = (uint)((rgb & 0xff) * shade);
            return r | (g << 8) | (b << 16) | (volume.Rgba & 0xff000000u); // the file's transparency is kept
        }

        /// <summary>A name without its trailing copy numbers: "MuonEndCap_3" and "MuonEndCap_4" are one group.</summary>
        private static string Stem(string name)
        {
            int end = name.Length;
            while (end > 0 && (char.IsDigit(name[end - 1]) || name[end - 1] == '_')) end--;
            return end > 0 ? name.Substring(0, end) : name;
        }

        private void Append(Batch batch, in BundleShape shape, in Placement placement, ref DrawnSolid solid)
        {
            int first = batch.Positions.Count;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (uint i = 0; i < shape.VertexCount; i++)
            {
                BundleVertex v = bundle.Vertices[shape.VertexStart + i];
                Vec3 p = placement.Point(v.Px, v.Py, v.Pz);
                Vec3 n = placement.Normal(v.Nx, v.Ny, v.Nz);
                batch.Positions.Add(DetectorFrame.Point(p));
                batch.Normals.Add(DetectorFrame.Direction(n.X, n.Y, n.Z).normalized);
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }
            solid.MinX = (float)minX; solid.MinY = (float)minY; solid.MinZ = (float)minZ;
            solid.MaxX = (float)maxX; solid.MaxY = (float)maxY; solid.MaxZ = (float)maxZ;
            bool reverse = DetectorFrame.ReverseWinding(placement.Mirrors);
            for (uint t = 0; t < shape.IndexCount; t += 3)
            {
                int a = first + (int)bundle.Indices[shape.IndexStart + t];
                int b = first + (int)bundle.Indices[shape.IndexStart + t + 1];
                int c = first + (int)bundle.Indices[shape.IndexStart + t + 2];
                batch.Indices.Add(a);
                batch.Indices.Add(reverse ? c : b);
                batch.Indices.Add(reverse ? b : c);
            }
        }

        private void Flush(Batch batch, Material material, Subsystem owner, Report report)
        {
            if (batch.Positions.Count == 0) return;
            var mesh = new Mesh
            {
                name = "Detector solids",
                hideFlags = HideFlags.DontSave,
                // 16-bit indices address 65 535 vertices; one calorimeter exceeds that.
                indexFormat = batch.Positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.SetVertices(batch.Positions);
            mesh.SetNormals(batch.Normals);
            mesh.SetTriangles(batch.Indices, 0, true);
            meshes.Add(mesh);

            // Not in the Hierarchy: there are hundreds of these, they mean nothing singly (each is a
            // batch of many solids), and an object hidden there is also passed over by Unity's own
            // picking — so a click or a drag-rectangle in the Scene view cannot select one. Parts
            // are picked out by RootView instead (DetectorLabels in the editor).
            var part = new GameObject($"Solids {meshes.Count}") { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
            part.transform.SetParent(owner.Object.transform, false);
            meshTransforms.Add(part.transform);
            meshMaterials.Add(material);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = part.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            report.Meshes++;

            batch.Positions.Clear();
            batch.Normals.Clear();
            batch.Indices.Clear();
        }

        private Material MaterialFor(uint rgba, Dictionary<uint, Material> cache)
        {
            if (cache.TryGetValue(rgba, out Material existing)) return existing;
            var colour = new Color32((byte)(rgba & 0xff), (byte)((rgba >> 8) & 0xff), (byte)((rgba >> 16) & 0xff), (byte)(rgba >> 24));
            // RootView's own shader: viewer lighting and the sectional view. The pipeline's stock
            // shader is a fallback that at least draws if the package's shader is missing.
            // Loaded as a resource, not looked up by name: Shader.Find only sees shaders that happen
            // to be loaded already, and once returned nothing here on the first rebuild after import.
            Shader shader = Resources.Load<Shader>("RootView/Detector");
            bool own = shader != null;
            if (!own) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            var material = new Material(shader) { name = $"Detector #{rgba:X8}", hideFlags = HideFlags.DontSave };
            // By name where the shader has it: Material.color only reaches a property the shader
            // marks as its main colour, and a shader that does not takes the assignment in silence.
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
            else material.color = colour;
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.2f);
            // See-through as the file makes it, more or less so by the detector's Opacity: where it is,
            // alpha blended, no depth write, drawn after everything opaque.
            fileAlphas[material] = colour.a;
            colour.a = AlphaAt(colour.a, m_Opacity);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour); else material.color = colour;
            if (colour.a < 255) Surface(material, own, colour.a);
            materials.Add(material);
            cache[rgba] = material;
            if (glass && colour.a == 255)
            {
                material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            }
            return material;
        }
    }
}
