using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// Paths for particles that come without any: what an event read from a file (EDM4hep and models built on it)
    /// holds is each particle's vertex, momentum and end point, not its steps. A charged particle is
    /// followed through the field from its vertex (<see cref="LorentzStepper"/>) until it comes
    /// nearest its recorded end point, and what is left to the end is shared out along the path so
    /// that it arrives there without a corner; a neutral one goes straight to its end point. So the path ends where the simulation says, and bends as the field says — the
    /// "pinned by its end" path of the plan; true scattering and energy loss need the file's own
    /// steps, which these files do not keep. The generator's documentation and decayed particles
    /// (not final state) are not drawn. Particles that have points already keep them.
    ///
    /// A reconstructed track that comes as one point and its momentum (edm4eic::Track: the fit at the
    /// vertex) is followed through the field from there, and drawn as far as the last of the event's
    /// reconstructed hits that lies on its way (within <see cref="OnTheWayCm"/>): a track is drawn as
    /// far as the measurements it explains, whatever the detector.
    /// </summary>
    public static class Paths
    {
        /// <summary>How finely a path is followed: coarser than the gun's (a file's event can hold thousands of particles).</summary>
        public static StepperOptions Options => new StepperOptions { StepCm = 5.0, MaxTurnPerStep = 0.05, MaxPathCm = 20000, MaxSteps = 20000 };

        /// <summary>How near a reconstructed hit must lie to a followed track to count as one of its own, cm.</summary>
        public const double OnTheWayCm = 1.0;

        /// <summary>How far a track with no hit on its way is drawn, cm.</summary>
        public const double WithoutHitsCm = 100.0;

        /// <summary>The event with a path for each particle and each reconstructed track drawn; how many were traced, out.</summary>
        public static Event Fill(Event e, IField field, out int traced) => Fill(e, field, out traced, out _);

        /// <summary>As <see cref="Fill(Event, IField, out int)"/>; how many tracks ended on a hit of their own, out.</summary>
        public static Event Fill(Event e, IField field, out int traced, out int tracksOnHits)
        {
            traced = 0;
            tracksOnHits = 0;
            if (e == null) return e;
            if (field == null) field = NoField.Instance;
            e = FillTracks(e, field, out int tracks, out tracksOnHits);
            traced += tracks;
            e = FillParticles(e, field, out int particles);
            traced += particles;
            return e;
        }

        // A path for each particle that has none: those with points of their own (a simulation's steps)
        // keep them — an event that is the generator's particles from a file and a Geant4 run of a few of
        // them has both kinds.
        private static Event FillParticles(Event e, IField field, out int traced)
        {
            traced = 0;
            var hasPath = new bool[e.Particles.Count];
            for (int k = 0; k < e.TrackPoints.Count; k++)
            {
                ItemRef owner = e.TrackPoints.Owner[k];
                if (owner.Kind == ItemKind.Particle && owner.Index >= 0 && owner.Index < hasPath.Length) hasPath[owner.Index] = true;
            }
            ParticleTable p = e.Particles;
            var paths = new EventBuilder { Header = e.Header };
            var run = new List<TrackPoint>();
            StepperOptions options = Options;
            for (int i = 0; i < p.Count; i++)
            {
                bool final = p.Stage[i] == Stage.Simulation || p.Status[i] == ParticleStatus.Primary;
                if (!final || p.Stage[i] == Stage.Reconstruction || hasPath[i]) continue;
                run.Clear();
                var owner = new ItemRef(ItemKind.Particle, i);
                string collection = e.CollectionName(ItemKind.Particle, i);
                Vec3 start = p.Vertex[i], momentum = p.Momentum[i];
                double mass = p.Mass[i], time = p.Time[i];
                bool ends = p.HasEndpoint[i];
                Vec3 end = p.Endpoint[i];
                double straight = ends ? (end - start).Magnitude : 0;
                if (p.Charge[i] != 0 && momentum.Magnitude > 0)
                {
                    StepperOptions these = options;
                    // Far enough to reach the end along a curve, not so far as to spiral on past it.
                    if (ends) these.MaxPathCm = Math.Min(options.MaxPathCm, Math.Max(10.0, 3.0 * straight + 10.0));
                    LorentzStepper.Propagate(start, momentum, p.Charge[i], mass, time, field, these, run, owner, p.Stage[i], collection);
                    if (ends && run.Count > 1)
                    {
                        // Cut where it comes nearest the recorded end. The path followed keeps |p| and
                        // knows nothing of energy loss or scattering, so it rarely passes through the
                        // end itself: what is left between them is shared out along the path, in
                        // proportion to the distance travelled, so that the path bends as the field
                        // bends it and still arrives at the end — no corner (a straight last piece made
                        // one wherever the two had drifted apart).
                        int nearest = 0;
                        double best = double.MaxValue;
                        for (int k = 0; k < run.Count; k++)
                        {
                            double d = (run[k].Position - end).Magnitude;
                            if (d < best) { best = d; nearest = k; }
                        }
                        run.RemoveRange(nearest + 1, run.Count - nearest - 1);
                        if (run.Count < 2)
                        {
                            run.Clear();
                            Straight(run, start, end, momentum, mass, time, straight, owner, p.Stage[i], collection);
                        }
                        else
                        {
                            Vec3 miss = end - run[run.Count - 1].Position;
                            double total = run[run.Count - 1].PathLength;
                            for (int k = 1; k < run.Count; k++)
                            {
                                TrackPoint point = run[k];
                                double share = total > 0 ? point.PathLength / total : 1.0;
                                point.Position = point.Position + miss * share;
                                run[k] = point;
                            }
                        }
                    }
                }
                else if (ends && straight > 0)
                    Straight(run, start, end, momentum, mass, time, straight, owner, p.Stage[i], collection);
                if (run.Count < 2) continue;
                for (int k = 0; k < run.Count; k++)
                {
                    TrackPoint point = run[k];
                    point.Id = ((long)i << 32) | (uint)k;
                    paths.Add(point);
                }
                traced++;
            }
            traced += FillBeams(e, hasPath, paths);
            if (traced == 0) return e;
            // The paths first, then the event: its particles keep their places, so the owners hold.
            return EventMerge.Combine(paths.Build(), e, e.Header);
        }

        /// <summary>How far before the collision a file's incoming beams are first drawn, cm: the user's (the gun's "Seen from").</summary>
        public static double BeamLeadCm = 450;

        /// <summary>How near a particle must end to where the event's particles begin to be one of its beams, cm.</summary>
        public const double BeamEndsAtVertexCm = 0.1;

        /// <summary>
        /// True for a particle drawn as an incoming beam: one of the generator's that is not final
        /// state and yet has a path. Nothing else among the generator's non-final particles is given
        /// one (the gun's beams and a file's are both this).
        /// </summary>
        public static bool IsBeam(Event e, int particle) =>
            e != null && particle >= 0 && particle < e.Particles.Count && e.Particles.Stage[particle] == Stage.Generator && e.Particles.Status[particle] != ParticleStatus.Primary;

        // The incoming beams a file holds: generator particles that are not final state, come from
        // nothing (no parent), and end where final-state particles begin — the collision. Each is
        // drawn as the gun's beams are: a straight line along its own momentum, arriving at the
        // collision as the event's particles leave it. Found from what the particles say, not from
        // any generator's status codes or any experiment's beam energies.
        private static int FillBeams(Event e, bool[] hasPath, EventBuilder paths)
        {
            ParticleTable p = e.Particles;
            // Where and when final-state particles begin: a few places (one per collision of a frame).
            var vertices = new List<(Vec3 At, double Time)>();
            for (int i = 0; i < p.Count; i++)
            {
                if (p.Stage[i] != Stage.Generator || p.Status[i] != ParticleStatus.Primary) continue;
                bool known = false;
                foreach ((Vec3 At, double Time) v in vertices)
                    if ((v.At - p.Vertex[i]).Magnitude <= BeamEndsAtVertexCm) { known = true; break; }
                if (!known) vertices.Add((p.Vertex[i], p.Time[i]));
                if (vertices.Count >= 64) break; // a frame of very many collisions: beams for the first of them
            }
            if (vertices.Count == 0) return 0;
            int beams = 0;
            for (int i = 0; i < p.Count; i++)
            {
                if (p.Stage[i] != Stage.Generator || p.Status[i] == ParticleStatus.Primary || p.Parent[i] >= 0 || !p.HasEndpoint[i] || hasPath[i]) continue;
                double momentum = p.Momentum[i].Magnitude;
                if (!(momentum > 0)) continue;
                int at = -1;
                for (int v = 0; v < vertices.Count && at < 0; v++)
                    if ((vertices[v].At - p.Endpoint[i]).Magnitude <= BeamEndsAtVertexCm) at = v;
                if (at < 0) continue;
                Vec3 direction = p.Momentum[i] * (1.0 / momentum);
                double speed = Speed(momentum, p.Mass[i]), lead = Math.Max(1.0, BeamLeadCm);
                Vec3 from = p.Endpoint[i] - direction * lead;
                double began = vertices[at].Time - lead / speed;
                var owner = new ItemRef(ItemKind.Particle, i);
                string collection = e.CollectionName(ItemKind.Particle, i);
                // A point every so often, so that the line is revealed smoothly as the clock moves along it.
                const int pieces = 24;
                for (int k = 0; k <= pieces; k++)
                {
                    double along = lead * k / pieces;
                    paths.Add(new TrackPoint
                    {
                        Stage = Stage.Generator, Collection = collection, Id = ((long)i << 32) | (uint)k, Position = from + direction * along,
                        Momentum = p.Momentum[i], HasMomentum = true, Time = began + along / speed, PathLength = along, Owner = owner,
                    });
                }
                beams++;
            }
            return beams;
        }

        private static Event FillTracks(Event e, IField field, out int traced, out int onHits)
        {
            traced = 0;
            onHits = 0;
            TrackTable t = e.Tracks;
            TrackPointTable tp = e.TrackPoints;
            var followed = new bool[t.Count];
            bool any = false;
            for (int i = 0; i < t.Count; i++)
            {
                int first = t.FirstPoint[i];
                followed[i] = t.PointCount[i] == 1 && first >= 0 && first < tp.Count && tp.HasMomentum[first] && t.QOverP[i] != 0 && tp.Momentum[first].Magnitude > 0;
                any |= followed[i];
            }
            if (!any) return e;

            // The reconstructed hits, in cells as wide as the distance asked, for finding those on a path.
            HitTable h = e.Hits;
            var cells = new Dictionary<(int, int, int), List<Vec3>>();
            Vec3 low = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue), high = new Vec3(double.MinValue, double.MinValue, double.MinValue);
            (int, int, int) Cell(Vec3 v) => ((int)Math.Floor(v.X / OnTheWayCm), (int)Math.Floor(v.Y / OnTheWayCm), (int)Math.Floor(v.Z / OnTheWayCm));
            for (int i = 0; i < h.Count; i++)
            {
                if (h.Stage[i] != Stage.Reconstruction) continue;
                Vec3 at = h.Position[i];
                if (!cells.TryGetValue(Cell(at), out List<Vec3> list)) cells[Cell(at)] = list = new List<Vec3>();
                list.Add(at);
                low = new Vec3(Math.Min(low.X, at.X), Math.Min(low.Y, at.Y), Math.Min(low.Z, at.Z));
                high = new Vec3(Math.Max(high.X, at.X), Math.Max(high.Y, at.Y), Math.Max(high.Z, at.Z));
            }
            bool OnAHit(Vec3 at)
            {
                (int x, int y, int z) c = Cell(at);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                    if (cells.TryGetValue((c.x + dx, c.y + dy, c.z + dz), out List<Vec3> list))
                        foreach (Vec3 hit in list)
                            if ((hit - at).Magnitude <= OnTheWayCm) return true;
                return false;
            }

            var paths = new List<TrackPoint>[t.Count];
            var run = new List<TrackPoint>();
            for (int i = 0; i < t.Count; i++)
            {
                if (!followed[i]) continue;
                int first = t.FirstPoint[i];
                var owner = new ItemRef(ItemKind.Track, i);
                string collection = e.CollectionName(ItemKind.Track, i);
                StepperOptions options = new StepperOptions { StepCm = 1.0, MaxTurnPerStep = 0.02, MaxPathCm = 2000, MaxSteps = 20000 };
                if (cells.Count > 0)
                    options = options.Within(low - new Vec3(10, 10, 10), high + new Vec3(10, 10, 10));
                else
                    options.MaxPathCm = WithoutHitsCm;
                run.Clear();
                // The mass is not the fit's to give: a pion's (it sets only the time along the path).
                LorentzStepper.Propagate(tp.Position[first], tp.Momentum[first], Math.Sign(t.QOverP[i]), 0.13957, tp.Time[first], field, options, run, owner, Stage.Reconstruction, collection);
                int last = -1;
                for (int k = run.Count - 1; k >= 0 && last < 0; k--)
                    if (OnAHit(run[k].Position)) last = k;
                if (last > 0) onHits++;
                else
                {
                    // No hit on its way: a short piece, enough to show where it points.
                    last = run.Count - 1;
                    while (last > 1 && run[last].PathLength > WithoutHitsCm) last--;
                }
                if (last < 1) continue;
                run.RemoveRange(last + 1, run.Count - last - 1);
                var points = new List<TrackPoint>(run.Count);
                for (int k = 0; k < run.Count; k++)
                {
                    TrackPoint point = run[k];
                    point.Id = ((long)i << 32) | (uint)k;
                    points.Add(point);
                }
                paths[i] = points;
                traced++;
            }
            if (traced == 0) return e;

            // The event again, each followed track's one point replaced by its path.
            var b = new EventBuilder { Header = e.Header };
            ParticleTable p = e.Particles;
            for (int i = 0; i < p.Count; i++)
                b.Add(new Particle
                {
                    Stage = p.Stage[i], Collection = e.CollectionName(ItemKind.Particle, i), Id = p.Id[i], Pdg = p.Pdg[i], Charge = p.Charge[i], Mass = p.Mass[i],
                    Status = p.Status[i], Vertex = p.Vertex[i], Momentum = p.Momentum[i], Time = p.Time[i], Endpoint = p.Endpoint[i], HasEndpoint = p.HasEndpoint[i], Parent = p.Parent[i],
                });
            var pointMap = new int[tp.Count];
            int next = 0;
            for (int k = 0; k < tp.Count; k++)
            {
                ItemRef owner = tp.Owner[k];
                if (owner.Kind == ItemKind.Track && owner.Index >= 0 && owner.Index < t.Count && paths[owner.Index] != null) { pointMap[k] = -1; continue; }
                pointMap[k] = next++;
                b.Add(new TrackPoint
                {
                    Stage = tp.Stage[k], Collection = e.CollectionName(ItemKind.TrackPoint, k), Id = tp.Id[k], Position = tp.Position[k], Momentum = tp.Momentum[k],
                    HasMomentum = tp.HasMomentum[k], Time = tp.Time[k], PathLength = tp.PathLength[k], Owner = owner,
                });
            }
            var firstOf = new int[t.Count];
            for (int i = 0; i < t.Count; i++)
            {
                if (paths[i] == null) continue;
                firstOf[i] = next;
                foreach (TrackPoint point in paths[i]) { b.Add(point); next++; }
            }
            int MapPoint(int k) => k >= 0 && k < pointMap.Length ? pointMap[k] : -1;
            for (int i = 0; i < h.Count; i++)
                b.Add(new Hit
                {
                    Stage = h.Stage[i], Collection = e.CollectionName(ItemKind.Hit, i), Id = h.Id[i], Position = h.Position[i], Energy = h.Energy[i], Time = h.Time[i],
                    CellId = h.CellId[i], Particle = h.Particle[i],
                });
            ClusterTable c = e.Clusters;
            for (int i = 0; i < c.Count; i++)
                b.Add(new Cluster { Stage = c.Stage[i], Collection = e.CollectionName(ItemKind.Cluster, i), Id = c.Id[i], Position = c.Position[i], Energy = c.Energy[i], Time = c.Time[i], Size = c.Size[i] });
            for (int i = 0; i < t.Count; i++)
            {
                bool path = paths[i] != null;
                int firstPoint = path ? firstOf[i] : MapPoint(t.FirstPoint[i]);
                b.Add(new Track
                {
                    Stage = t.Stage[i], Collection = e.CollectionName(ItemKind.Track, i), Id = t.Id[i], QOverP = t.QOverP[i], Theta = t.Theta[i], Phi = t.Phi[i],
                    D0 = t.D0[i], Z0 = t.Z0[i], Chi2 = t.Chi2[i], Ndf = t.Ndf[i], FirstPoint = firstPoint,
                    PointCount = path ? paths[i].Count : firstPoint >= 0 ? t.PointCount[i] : 0,
                });
            }
            LinkTable l = e.Links;
            ItemRef Remap(ItemRef r) => r.IsValid && r.Kind == ItemKind.TrackPoint ? (MapPoint(r.Index) >= 0 ? new ItemRef(r.Kind, MapPoint(r.Index)) : ItemRef.None) : r;
            for (int i = 0; i < l.Count; i++)
            {
                ItemRef from = Remap(l.From[i]), to = Remap(l.To[i]);
                if (!from.IsValid || !to.IsValid) continue;
                b.Add(new Link { Stage = l.Stage[i], Collection = e.CollectionName(ItemKind.Link, i), Id = l.Id[i], From = from, To = to, Weight = l.Weight[i] });
            }
            return b.Build();
        }

        private static void Straight(List<TrackPoint> run, Vec3 start, Vec3 end, Vec3 momentum, double mass, double time, double length, ItemRef owner, Stage stage, string collection)
        {
            double speed = Speed(momentum.Magnitude, mass);
            run.Add(new TrackPoint { Stage = stage, Collection = collection, Position = start, Momentum = momentum, HasMomentum = true, Time = time, PathLength = 0, Owner = owner });
            run.Add(new TrackPoint { Stage = stage, Collection = collection, Position = end, Momentum = momentum, HasMomentum = true, Time = time + length / speed, PathLength = length, Owner = owner });
        }

        private static double Speed(double momentum, double mass)
        {
            double energy = Math.Sqrt(momentum * momentum + mass * mass);
            return energy > 0 && momentum > 0 ? momentum / energy * LorentzStepper.LightSpeed : LorentzStepper.LightSpeed;
        }
    }
}
