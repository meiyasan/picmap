using System;
using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// Energy, drawn as public event displays draw it: what the calorimeters measured as towers
    /// standing out of them, and the jets as cones from the vertex. Part of the outreach look
    /// (<see cref="OutreachDisplay"/>); a sink of the queue like the track and hit layers, and timed
    /// like them — a tower appears when its first deposit is made, a cone grows out at the speed of
    /// light.
    ///
    /// Towers: the hits of the calorimeters (collections whose name contains one of
    /// <see cref="Calorimeters"/>) summed in cells of pseudorapidity and azimuth, each cell a box at
    /// its energy-weighted place, pointing away from the vertex, as long as its energy says. Jets:
    /// <see cref="ConeJets"/> on the final state of the stage shown — a picture, not an analysis.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class OutreachLayer : MonoBehaviour, IEventSink
    {
        private const string DrawnName = "Outreach (generated)";
        private static readonly int ClockId = Shader.PropertyToID("_RVClock");

        public Color TowerColour = new Color(0.25f, 0.66f, 1f, 0.9f);
        public Color JetColour = new Color(1f, 0.55f, 0.1f, 0.55f);
        /// <summary>Metres of tower per GeV in it.</summary>
        public float TowerMetresPerGeV = 1.5f;

        /// <summary>
        /// Whether a point (detector frame, cm) lies in a calorimeter, as the detector's description
        /// classifies its parts; null when nothing classifies them. Set by the editor. With it, a tower
        /// ends where it leaves the calorimeter it starts in, so that none stands where there is no
        /// calorimeter (a 3 GeV tower at 1.5 m/GeV otherwise runs 4.5 m along the beamline).
        /// </summary>
        public static System.Func<Vec3, int> CalorimeterAt;

        /// <summary>Towers kept inside their calorimeter (when <see cref="CalorimeterAt"/> can say where that is).</summary>
        public bool TowersInside = true;
        /// <summary>A cell with less than this, GeV, is not drawn.</summary>
        public float TowerMinimumGeV = 0.02f;
        /// <summary>Cells in pseudorapidity and azimuth.</summary>
        public float CellEta = 0.1f;
        public int CellsPhi = 64;
        /// <summary>
        /// Which collections are a calorimeter's is read off the detector where it can be: a collection
        /// whose hits lie in a part the detector's description calls a calorimeter (<see cref="CalorimeterAt"/>).
        /// Without a description, or for a collection whose hits lie in no part, a collection is a
        /// calorimeter's if its name contains one of these (case ignored) — the user's own list.
        /// </summary>
        public string[] Calorimeters = { "cal", "zdc" };

        /// <summary>How each collection of the event shown was decided, for a panel: "place", "name" or "no".</summary>
        public IReadOnlyList<string> CalorimeterDecisions => calorimeterDecisions;
        private string[] calorimeterDecisions = new string[0];

        public bool ShowTowers = true, ShowJets = true;
        public float JetRadius = 0.7f, JetMinimumGeV = 2f;
        /// <summary>The narrowest cone drawn (radians, about 1°): a jet of one particle would be a line.</summary>
        public const float NarrowestJet = 0.02f;
        public bool JetsWithLeptons;
        /// <summary>The fewest particles a jet is drawn for.</summary>
        public int JetLeastParticles = 2;
        /// <summary>GeV; above 0 a jet's size is ρ / pT (between 0.1 and <see cref="JetRadius"/>), else <see cref="JetRadius"/> for all.</summary>
        public float JetRho;
        /// <summary>Metres of cone per GeV of jet, and the shortest and longest cone.</summary>
        public float JetMetresPerGeV = 0.35f, JetShortest = 0.8f, JetLongest = 6f;

        /// <summary>What was drawn for the event shown.</summary>
        public int Towers { get; private set; }
        public int Jets { get; private set; }

        // Whether the detector was taken apart when the towers and cones were built; when that changes they are built again.
        private bool builtExploded;

        private void Update()
        {
            DetectorView view = GetComponent<DetectorView>();
            if ((view != null && view.Exploded) != builtExploded) Rebuild();
        }
        public double TowerGeV { get; private set; }

        private Physics.Event current = Physics.Event.Empty;
        private double clock;
        private GameObject drawn;
        private Mesh mesh;
        private Material material;

        private void OnEnable() => EventQueue.Register(this);

        private void OnDisable()
        {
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
            if (material != null) material.SetFloat(ClockId, (float)clock);
        }

        public void OnStyleChanged() => Rebuild();

        public void Clear()
        {
            current = Physics.Event.Empty;
            Rebuild();
        }

        private void Discard()
        {
            if (mesh != null) DestroyGenerated(mesh);
            if (material != null) DestroyGenerated(material);
            if (drawn != null) DestroyGenerated(drawn);
            mesh = null;
            material = null;
            drawn = null;
            for (int i = transform.childCount - 1; i >= 0; i--)
                if (transform.GetChild(i).name == DrawnName) DestroyGenerated(transform.GetChild(i).gameObject);
        }

        private static void DestroyGenerated(UnityEngine.Object target)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(target);
            else DestroyImmediate(target);
        }

        private readonly List<Vector3> positions = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color> colours = new List<Color>();
        private readonly List<Vector2> when = new List<Vector2>();
        private readonly List<int> indices = new List<int>();

        /// <summary>Builds the towers and cones of the event shown.</summary>
        public void Rebuild()
        {
            Towers = Jets = 0;
            TowerGeV = 0;
            TowerRecords.Clear();
            ConeRecords.Clear();
            positions.Clear();
            normals.Clear();
            colours.Clear();
            when.Clear();
            indices.Clear();
            // Towers and cones point from the vertex through the detector as it is assembled: taken
            // apart, they would point at nothing. They stand down until it is put back together.
            DetectorView view = GetComponent<DetectorView>();
            builtExploded = view != null && view.Exploded;
            if (!builtExploded)
            {
                if (ShowTowers) BuildTowers();
                if (ShowJets) BuildJets();
            }
            // when towers and cones appear paces the skipping of quiet time, as the hits and tracks do
            var appear = new List<double>(TowerRecords.Count + ConeRecords.Count);
            foreach (TowerRecord tower in TowerRecords) appear.Add(tower.Time);
            foreach (ConeRecord cone in ConeRecords) appear.Add(cone.Jet.Time);
            EventPlayer.Drawn(this, current, appear);
            if (positions.Count == 0)
            {
                if (drawn != null) drawn.SetActive(false);
                return;
            }
            Shader shader = Resources.Load<Shader>("RootView/Outreach");
            if (shader == null) return;
            if (drawn == null)
            {
                drawn = new GameObject(DrawnName) { hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy };
                drawn.transform.SetParent(transform, false);
                mesh = new Mesh { name = "Outreach", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
                material = new Material(shader) { name = "Outreach", hideFlags = HideFlags.DontSave };
                drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
                var meshRenderer = drawn.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = material;
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }
            drawn.SetActive(true);
            mesh.Clear();
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetColors(colours);
            mesh.SetUVs(1, when);
            mesh.SetTriangles(indices, 0, true);
            material.SetFloat(ClockId, (float)clock);
        }

        private bool NamedCalorimeter(string collection)
        {
            if (string.IsNullOrEmpty(collection)) return false;
            foreach (string part in Calorimeters)
                if (!string.IsNullOrEmpty(part) && collection.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Which of the event's collections are a calorimeter's: by where their hits lie when the
        // description can say (up to 64 hits of each, evenly spaced: a calorimeter's if at least half
        // of those in any part are in a calorimeter), by name otherwise.
        // The decision kept with the event (with what it was decided by: the detector's lookups and the
        // names), so that showing an event again, or one prepared ahead of time, costs nothing.
        private sealed class CalorimeterChoice
        {
            public bool[] Result;
            public string[] Decisions;
            public object By;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Physics.Event, CalorimeterChoice> calorimeterChoices = new System.Runtime.CompilerServices.ConditionalWeakTable<Physics.Event, CalorimeterChoice>();

        // What a kept decision depends on: the lookups and the names.
        private object ChoiceKey() => (CalorimeterAt, PartAt, string.Join(",", Calorimeters ?? new string[0]));

        /// <summary>True if which of an event's collections are a calorimeter's is already known (showing its towers will not wait for that).</summary>
        public bool IsPrepared(Physics.Event e) => e != null && calorimeterChoices.TryGetValue(e, out CalorimeterChoice c) && Equals(c.By, ChoiceKey());

        /// <summary>Works out ahead of time which of an event's collections are a calorimeter's.</summary>
        public void Prepare(Physics.Event e)
        {
            if (e != null) CalorimeterCollections(e);
        }

        private bool[] CalorimeterCollections(Physics.Event e)
        {
            object key = ChoiceKey();
            if (calorimeterChoices.TryGetValue(e, out CalorimeterChoice kept))
            {
                if (Equals(kept.By, key))
                {
                    calorimeterDecisions = kept.Decisions;
                    return kept.Result;
                }
                calorimeterChoices.Remove(e);
            }
            bool[] made = DecideCalorimeters(e);
            calorimeterChoices.Add(e, new CalorimeterChoice { Result = made, Decisions = calorimeterDecisions, By = key });
            return made;
        }

        private bool[] DecideCalorimeters(Physics.Event e)
        {
            int n = e.Collections.Count;
            var result = new bool[n];
            calorimeterDecisions = new string[n];
            HitTable hits = e.Hits;
            var byCollection = new List<int>[n];
            for (int i = 0; i < hits.Count; i++)
            {
                int c = hits.Collection[i];
                if (c < 0 || c >= n) continue;
                (byCollection[c] ?? (byCollection[c] = new List<int>())).Add(i);
            }
            for (int c = 0; c < n; c++)
            {
                List<int> of = byCollection[c];
                bool decided = false;
                if (CalorimeterAt != null && of != null && of.Count > 0)
                {
                    const int sample = 64;
                    int step = Math.Max(1, of.Count / sample), inPart = 0, inCalorimeter = 0;
                    for (int k = 0; k < of.Count; k += step)
                    {
                        Vec3 at = hits.Position[of[k]];
                        if (CalorimeterAt(at) >= 0) { inCalorimeter++; inPart++; }
                        else if (PartAt == null || PartAt(at) >= 0) inPart++;
                    }
                    if (inPart > 0)
                    {
                        result[c] = 2 * inCalorimeter >= inPart;
                        calorimeterDecisions[c] = result[c] ? "place" : "no";
                        decided = true;
                    }
                }
                if (!decided)
                {
                    result[c] = NamedCalorimeter(e.Collections[c]);
                    calorimeterDecisions[c] = result[c] ? "name" : "no";
                }
            }
            return result;
        }

        /// <summary>Which part of the detector a point is in (or −1), when a detector can say; the editor sets it beside <see cref="CalorimeterAt"/>.</summary>
        public static Func<Vec3, int> PartAt;

        private struct Cell
        {
            public double Energy, Time;
            public Vec3 Weighted;
            public int Collection;
            public long Eta, Phi;
            public List<int> Hits;
        }

        /// <summary>A tower as drawn, and what went into it: its cell, its collection, its hits.</summary>
        public sealed class TowerRecord
        {
            /// <summary>Where it starts and the way it points, in the layer's own space; its width and length (m).</summary>
            public Vector3 Start, Axis;
            public float Width, Length;
            public double Energy, Time;
            /// <summary>The cell: η from <see cref="EtaLow"/> to <see cref="EtaHigh"/>, φ (degrees) from <see cref="PhiLow"/> to <see cref="PhiHigh"/>.</summary>
            public double EtaLow, EtaHigh, PhiLow, PhiHigh;
            public int Collection;
            public List<int> Hits;
        }

        /// <summary>A cone as drawn, and the jet it stands for.</summary>
        public sealed class ConeRecord
        {
            public Vector3 Apex, Axis;
            public float Length, HalfAngle;
            public Jet Jet;
        }

        /// <summary>The towers and cones of the event shown, as drawn (for picking and saying what is in them).</summary>
        public readonly List<TowerRecord> TowerRecords = new List<TowerRecord>();
        public readonly List<ConeRecord> ConeRecords = new List<ConeRecord>();
        /// <summary>The event the towers and cones were made from.</summary>
        public Physics.Event Shown => current;

        private void BuildTowers()
        {
            HitTable hits = current.Hits;
            if (hits.Count == 0) return;
            Vec3 vertex = InteractionPoint.TryFind(current, out Vec3 found) ? found : default;
            bool[] isCalorimeter = CalorimeterCollections(current);
            // The hits the filter lets through: the stage shown, the collections on. A reconstructed
            // view's towers are the reconstructed hits', not the simulation's.
            EventFilter filter = EventFilter.Current;
            var cells = new Dictionary<long, Cell>();
            for (int i = 0; i < hits.Count; i++)
            {
                int collection = hits.Collection[i];
                if (collection < 0 || collection >= isCalorimeter.Length || !isCalorimeter[collection]) continue;
                if (!filter.PassesHit(current, i)) continue;
                double energy = hits.Energy[i];
                if (!(energy > 0)) continue;
                Vec3 from = hits.Position[i] - vertex;
                long eta = (long)Math.Floor(from.Eta / CellEta);
                long phi = (long)Math.Floor((Math.Atan2(from.Y, from.X) + Math.PI) / (2 * Math.PI) * CellsPhi);
                long key = ((collection * 100003L) + eta) * 1009L + phi;
                cells.TryGetValue(key, out Cell cell);
                if (cell.Hits == null) { cell.Hits = new List<int>(); cell.Collection = collection; cell.Eta = eta; cell.Phi = phi; }
                cell.Hits.Add(i);
                if (cell.Energy == 0) cell.Time = hits.Time[i];
                cell.Energy += energy;
                cell.Time = Math.Min(cell.Time, hits.Time[i]);
                cell.Weighted += hits.Position[i] * energy;
                cells[key] = cell;
            }
            float cellAngle = (float)(2 * Math.PI / Math.Max(8, CellsPhi));
            foreach (Cell cell in cells.Values)
            {
                if (cell.Energy < TowerMinimumGeV) continue;
                Vec3 at = cell.Weighted * (1.0 / cell.Energy);
                Vector3 start = DetectorFrame.Point(at);
                Vector3 outward = (start - DetectorFrame.Point(vertex)).normalized;
                if (outward.sqrMagnitude < 0.5f) outward = Vector3.up;
                float distance = (start - DetectorFrame.Point(vertex)).magnitude;
                float width = Mathf.Clamp(0.8f * cellAngle * distance, 0.02f, 0.4f);
                float length = Mathf.Clamp((float)cell.Energy * TowerMetresPerGeV, 0.03f, 5f);
                if (TowersInside && CalorimeterAt != null)
                {
                    // Up to where it leaves the calorimeter it starts in (2 cm steps along it).
                    int calorimeter = CalorimeterAt(at);
                    if (calorimeter >= 0)
                    {
                        Vec3 along = at - vertex;
                        along = along * (1.0 / Math.Max(1e-9, along.Magnitude));
                        double inside = 0;
                        for (double t = 2; t <= length * 100; t += 2)
                        {
                            if (CalorimeterAt(at + along * t) != calorimeter) break;
                            inside = t;
                        }
                        length = Mathf.Max(0.03f, (float)(inside / 100));
                    }
                }
                Box(start, outward, width, length, TowerColour, (float)cell.Time);
                double phiStep = 360.0 / CellsPhi;
                TowerRecords.Add(new TowerRecord
                {
                    Start = start, Axis = outward, Width = width, Length = length, Energy = cell.Energy, Time = cell.Time,
                    EtaLow = cell.Eta * CellEta, EtaHigh = (cell.Eta + 1) * CellEta, PhiLow = cell.Phi * phiStep - 180, PhiHigh = (cell.Phi + 1) * phiStep - 180,
                    Collection = cell.Collection, Hits = cell.Hits,
                });
                Towers++;
                TowerGeV += cell.Energy;
            }
        }

        private void Box(Vector3 start, Vector3 axis, float width, float length, Color colour, float appears)
        {
            Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized * (0.5f * width);
            Vector3 up = Vector3.Cross(side, axis).normalized * (0.5f * width);
            Vector3 end = start + axis * length;
            Vector3[] corner =
            {
                start - side - up, start + side - up, start + side + up, start - side + up,
                end - side - up, end + side - up, end + side + up, end - side + up,
            };
            // Each face its own four corners, so that it is shaded flat.
            int[,] faces = { { 0, 3, 2, 1 }, { 4, 5, 6, 7 }, { 0, 1, 5, 4 }, { 1, 2, 6, 5 }, { 2, 3, 7, 6 }, { 3, 0, 4, 7 } };
            for (int f = 0; f < 6; f++)
            {
                Vector3 a = corner[faces[f, 0]], b = corner[faces[f, 1]], c = corner[faces[f, 2]];
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                Vector3 centre = (corner[faces[f, 0]] + corner[faces[f, 2]]) * 0.5f;
                if (Vector3.Dot(normal, centre - (start + end) * 0.5f) < 0) normal = -normal;
                int first = positions.Count;
                for (int k = 0; k < 4; k++)
                {
                    positions.Add(corner[faces[f, k]]);
                    normals.Add(normal);
                    colours.Add(colour);
                    when.Add(new Vector2(appears, 0f));
                }
                // Wound to face out, whichever way the corners were listed.
                bool outward = Vector3.Dot(Vector3.Cross(b - a, c - a), normal) > 0;
                if (outward) { indices.Add(first); indices.Add(first + 1); indices.Add(first + 2); indices.Add(first); indices.Add(first + 2); indices.Add(first + 3); }
                else { indices.Add(first); indices.Add(first + 2); indices.Add(first + 1); indices.Add(first); indices.Add(first + 3); indices.Add(first + 2); }
            }
        }

        /// <summary>The jets of the event shown, as the cones are drawn from.</summary>
        public List<Jet> FindJets() => ConeJets.Find(current, JetRadius, JetMinimumGeV, JetsWithLeptons, EventFilter.Current, JetLeastParticles, JetRho);

        private void BuildJets()
        {
            const int around = 32;
            foreach (Jet jet in FindJets())
            {
                Vector3 apex = DetectorFrame.Point(jet.Vertex);
                Vector3 axis = DetectorFrame.Direction(jet.Momentum.X, jet.Momentum.Y, jet.Momentum.Z).normalized;
                if (axis.sqrMagnitude < 0.5f) continue;
                float length = Mathf.Clamp((float)jet.Energy * JetMetresPerGeV, JetShortest, JetLongest);
                // as wide as the jet's own particles are spread (90 % of its energy inside), not one width
                // for every jet: ΔR is not an angle, and the same ΔR is a few degrees wide forward
                float halfAngle = Mathf.Clamp((float)jet.Opening, NarrowestJet, 0.7f);
                float radius = length * Mathf.Tan(halfAngle);
                ConeRecords.Add(new ConeRecord { Apex = apex, Axis = axis, Length = length, HalfAngle = halfAngle, Jet = jet });
                Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                Vector3 v = Vector3.Cross(axis, u);
                Vector3 end = apex + axis * length;
                float slant = Mathf.Sqrt(length * length + radius * radius);
                float t0 = (float)jet.Time;
                // The side: a ring of quads from the apex out, so that it grows from the apex as the clock runs.
                const int rings = 8;
                int first = positions.Count;
                for (int r = 0; r <= rings; r++)
                {
                    float f = (float)r / rings;
                    for (int k = 0; k <= around; k++)
                    {
                        float angle = 2f * Mathf.PI * k / around;
                        Vector3 radial = Mathf.Cos(angle) * u + Mathf.Sin(angle) * v;
                        positions.Add(apex + axis * (length * f) + radial * (radius * f));
                        normals.Add((radial * length - axis * radius).normalized);
                        colours.Add(JetColour);
                        when.Add(new Vector2(t0, slant * f));
                    }
                }
                for (int r = 0; r < rings; r++)
                    for (int k = 0; k < around; k++)
                    {
                        int a = first + r * (around + 1) + k, b = a + 1, c = a + around + 1, d = c + 1;
                        // Unity's front face: Cross(second - first, third - first) points out.
                        indices.Add(a); indices.Add(b); indices.Add(c);
                        indices.Add(b); indices.Add(d); indices.Add(c);
                    }
                // The far end, a disc, reached last.
                int centre = positions.Count;
                positions.Add(end);
                normals.Add(axis);
                colours.Add(JetColour);
                when.Add(new Vector2(t0, length));
                for (int k = 0; k <= around; k++)
                {
                    float angle = 2f * Mathf.PI * k / around;
                    positions.Add(end + (Mathf.Cos(angle) * u + Mathf.Sin(angle) * v) * radius);
                    normals.Add(axis);
                    colours.Add(JetColour);
                    when.Add(new Vector2(t0, slant));
                }
                for (int k = 0; k < around; k++)
                {
                    indices.Add(centre); indices.Add(centre + 1 + k); indices.Add(centre + 2 + k);
                }
                Jets++;
            }
        }
    }
}
