using System;

namespace RootView.Physics
{
    /// <summary>
    /// Two events as one: everything of the first, then everything of the second, with what refers
    /// to an item by its place — a parent, a track's owner, a hit's particle, a link's ends — still
    /// referring to the same item. It is how the theory (the generator's particles and their ideal
    /// paths) and what a simulation made of the same particles are shown, filtered and plotted
    /// together, each under its own stage.
    /// </summary>
    public static class EventMerge
    {
        public static Event Combine(Event first, Event second, EventHeader header)
        {
            var builder = new EventBuilder { Header = header };
            Append(builder, first, 0, 0, 0, 0, 0);
            Append(builder, second, first.Particles.Count, first.TrackPoints.Count, first.Hits.Count, first.Clusters.Count, first.Tracks.Count);
            return builder.Build();
        }

        /// <summary>
        /// The items of one stage of an event, and nothing else: what refers to an item still refers
        /// to it, and a reference to an item left out refers to none. Simulating an event again starts
        /// from its generator stage, so a simulation replaces the last one instead of piling onto it.
        /// </summary>
        public static Event StageOnly(Event e, Stage keep) => Stages(e, s => s == keep);

        /// <summary>
        /// The items of the stages <paramref name="kept"/> says, and nothing else, references kept as
        /// <see cref="StageOnly"/> keeps them (a file's generation and reconstruction without its
        /// simulation, which is made again).
        /// </summary>
        public static Event Stages(Event e, Func<Stage, bool> kept)
        {
            int[] Map(int count, Func<int, bool> kept)
            {
                var map = new int[count];
                int next = 0;
                for (int i = 0; i < count; i++) map[i] = kept(i) ? next++ : -1;
                return map;
            }
            int[] particleMap = Map(e.Particles.Count, i => kept(e.Particles.Stage[i]));
            int[] pointMap = Map(e.TrackPoints.Count, i => kept(e.TrackPoints.Stage[i]));
            int[] hitMap = Map(e.Hits.Count, i => kept(e.Hits.Stage[i]));
            int[] clusterMap = Map(e.Clusters.Count, i => kept(e.Clusters.Stage[i]));
            int[] trackMap = Map(e.Tracks.Count, i => kept(e.Tracks.Stage[i]));
            int Index(int[] map, int i) => i >= 0 && i < map.Length ? map[i] : -1;
            ItemRef Ref(ItemRef r)
            {
                if (!r.IsValid) return r;
                int at;
                switch (r.Kind)
                {
                    case ItemKind.Particle: at = Index(particleMap, r.Index); break;
                    case ItemKind.TrackPoint: at = Index(pointMap, r.Index); break;
                    case ItemKind.Hit: at = Index(hitMap, r.Index); break;
                    case ItemKind.Cluster: at = Index(clusterMap, r.Index); break;
                    case ItemKind.Track: at = Index(trackMap, r.Index); break;
                    default: return r;
                }
                return at >= 0 ? new ItemRef(r.Kind, at) : ItemRef.None;
            }

            var builder = new EventBuilder { Header = e.Header };
            ParticleTable p = e.Particles;
            for (int i = 0; i < p.Count; i++)
                if (particleMap[i] >= 0)
                    builder.Add(new Particle
                    {
                        Stage = p.Stage[i], Collection = e.CollectionName(ItemKind.Particle, i), Id = p.Id[i], Pdg = p.Pdg[i], Charge = p.Charge[i], Mass = p.Mass[i],
                        Status = p.Status[i], Vertex = p.Vertex[i], Momentum = p.Momentum[i], Time = p.Time[i], Endpoint = p.Endpoint[i], HasEndpoint = p.HasEndpoint[i],
                        Parent = Index(particleMap, p.Parent[i]),
                    });
            TrackPointTable tp = e.TrackPoints;
            for (int i = 0; i < tp.Count; i++)
                if (pointMap[i] >= 0)
                    builder.Add(new TrackPoint
                    {
                        Stage = tp.Stage[i], Collection = e.CollectionName(ItemKind.TrackPoint, i), Id = tp.Id[i], Position = tp.Position[i], Momentum = tp.Momentum[i],
                        HasMomentum = tp.HasMomentum[i], Time = tp.Time[i], PathLength = tp.PathLength[i], Owner = Ref(tp.Owner[i]),
                    });
            HitTable h = e.Hits;
            for (int i = 0; i < h.Count; i++)
                if (hitMap[i] >= 0)
                    builder.Add(new Hit
                    {
                        Stage = h.Stage[i], Collection = e.CollectionName(ItemKind.Hit, i), Id = h.Id[i], Position = h.Position[i], Energy = h.Energy[i], Time = h.Time[i],
                        CellId = h.CellId[i], Particle = Index(particleMap, h.Particle[i]),
                    });
            ClusterTable c = e.Clusters;
            for (int i = 0; i < c.Count; i++)
                if (clusterMap[i] >= 0)
                    builder.Add(new Cluster
                    {
                        Stage = c.Stage[i], Collection = e.CollectionName(ItemKind.Cluster, i), Id = c.Id[i], Position = c.Position[i], Energy = c.Energy[i], Time = c.Time[i], Size = c.Size[i],
                    });
            TrackTable t = e.Tracks;
            for (int i = 0; i < t.Count; i++)
                if (trackMap[i] >= 0)
                {
                    // A track's points are a run of the points: kept whole when its first point is kept.
                    int first = Index(pointMap, t.FirstPoint[i]);
                    builder.Add(new Track
                    {
                        Stage = t.Stage[i], Collection = e.CollectionName(ItemKind.Track, i), Id = t.Id[i], QOverP = t.QOverP[i], Theta = t.Theta[i], Phi = t.Phi[i],
                        D0 = t.D0[i], Z0 = t.Z0[i], Chi2 = t.Chi2[i], Ndf = t.Ndf[i], FirstPoint = first, PointCount = first >= 0 ? t.PointCount[i] : 0,
                    });
                }
            LinkTable l = e.Links;
            for (int i = 0; i < l.Count; i++)
            {
                if (!kept(l.Stage[i])) continue;
                ItemRef from = Ref(l.From[i]), to = Ref(l.To[i]);
                if (!from.IsValid || !to.IsValid) continue;
                builder.Add(new Link { Stage = l.Stage[i], Collection = e.CollectionName(ItemKind.Link, i), Id = l.Id[i], From = from, To = to, Weight = l.Weight[i] });
            }
            return builder.Build();
        }

        private static ItemRef Moved(ItemRef reference, int particles, int points, int hits, int clusters, int tracks)
        {
            if (!reference.IsValid) return reference;
            switch (reference.Kind)
            {
                case ItemKind.Particle: return new ItemRef(reference.Kind, reference.Index + particles);
                case ItemKind.TrackPoint: return new ItemRef(reference.Kind, reference.Index + points);
                case ItemKind.Hit: return new ItemRef(reference.Kind, reference.Index + hits);
                case ItemKind.Cluster: return new ItemRef(reference.Kind, reference.Index + clusters);
                case ItemKind.Track: return new ItemRef(reference.Kind, reference.Index + tracks);
                default: return reference;
            }
        }

        private static void Append(EventBuilder builder, Event e, int particles, int points, int hits, int clusters, int tracks)
        {
            ParticleTable p = e.Particles;
            for (int i = 0; i < p.Count; i++)
                builder.Add(new Particle
                {
                    Stage = p.Stage[i], Collection = e.CollectionName(ItemKind.Particle, i), Id = p.Id[i], Pdg = p.Pdg[i], Charge = p.Charge[i], Mass = p.Mass[i],
                    Status = p.Status[i], Vertex = p.Vertex[i], Momentum = p.Momentum[i], Time = p.Time[i], Endpoint = p.Endpoint[i], HasEndpoint = p.HasEndpoint[i],
                    Parent = p.Parent[i] >= 0 ? p.Parent[i] + particles : -1,
                });
            TrackPointTable tp = e.TrackPoints;
            for (int i = 0; i < tp.Count; i++)
                builder.Add(new TrackPoint
                {
                    Stage = tp.Stage[i], Collection = e.CollectionName(ItemKind.TrackPoint, i), Id = tp.Id[i], Position = tp.Position[i], Momentum = tp.Momentum[i],
                    HasMomentum = tp.HasMomentum[i], Time = tp.Time[i], PathLength = tp.PathLength[i], Owner = Moved(tp.Owner[i], particles, points, hits, clusters, tracks),
                });
            HitTable h = e.Hits;
            for (int i = 0; i < h.Count; i++)
                builder.Add(new Hit
                {
                    Stage = h.Stage[i], Collection = e.CollectionName(ItemKind.Hit, i), Id = h.Id[i], Position = h.Position[i], Energy = h.Energy[i], Time = h.Time[i],
                    CellId = h.CellId[i], Particle = h.Particle[i] >= 0 ? h.Particle[i] + particles : -1,
                });
            ClusterTable c = e.Clusters;
            for (int i = 0; i < c.Count; i++)
                builder.Add(new Cluster
                {
                    Stage = c.Stage[i], Collection = e.CollectionName(ItemKind.Cluster, i), Id = c.Id[i], Position = c.Position[i], Energy = c.Energy[i], Time = c.Time[i], Size = c.Size[i],
                });
            TrackTable t = e.Tracks;
            for (int i = 0; i < t.Count; i++)
                builder.Add(new Track
                {
                    Stage = t.Stage[i], Collection = e.CollectionName(ItemKind.Track, i), Id = t.Id[i], QOverP = t.QOverP[i], Theta = t.Theta[i], Phi = t.Phi[i],
                    D0 = t.D0[i], Z0 = t.Z0[i], Chi2 = t.Chi2[i], Ndf = t.Ndf[i], FirstPoint = t.FirstPoint[i] >= 0 ? t.FirstPoint[i] + points : -1, PointCount = t.PointCount[i],
                });
            LinkTable l = e.Links;
            for (int i = 0; i < l.Count; i++)
                builder.Add(new Link
                {
                    Stage = l.Stage[i], Collection = e.CollectionName(ItemKind.Link, i), Id = l.Id[i],
                    From = Moved(l.From[i], particles, points, hits, clusters, tracks), To = Moved(l.To[i], particles, points, hits, clusters, tracks), Weight = l.Weight[i],
                });
        }
    }
}
