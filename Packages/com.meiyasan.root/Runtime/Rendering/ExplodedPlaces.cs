using System.Collections.Generic;
using RootView.Physics;

namespace RootView.Rendering
{
    /// <summary>
    /// Where an event's hits and track points are drawn when the detector is taken apart — exploded,
    /// or a part moved or turned by hand: with the part they lie in, so that a hit stays on the disk
    /// it was measured on. Which part a point is in comes from the geometry's own volume tree, as for
    /// the collections (<see cref="CollectionPlaces.SubsystemAt"/>), once per event. A track point in
    /// no part (the gaps between them, the beam pipe's inside) is moved as its track's neighbours in
    /// parts are, in proportion to the path between them, so a track stretches across a gap instead
    /// of breaking. With nothing taken apart, nothing is computed and every point is where the event
    /// puts it.
    /// </summary>
    public static class ExplodedPlaces
    {
        private static Event placedFor;
        private static DetectorRenderer placedIn;
        private static int[] hitPart = new int[0], pointPart = new int[0];

        // What part each hit and point of an event lies in, kept with the event (and gone with it), so
        // that showing an event again — or one placed ahead of time — costs nothing.
        private sealed class Placed
        {
            public DetectorRenderer In;
            public int[] Hits, Points;
            public int HitsDone, PointsDone;
            public bool Done => HitsDone == Hits.Length && PointsDone == Points.Length;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Event, Placed> placed = new System.Runtime.CompilerServices.ConditionalWeakTable<Event, Placed>();

        private static Placed For(Event e, DetectorRenderer detector)
        {
            if (placed.TryGetValue(e, out Placed p) && ReferenceEquals(p.In, detector)) return p;
            if (p != null) placed.Remove(e);
            p = new Placed { In = detector, Hits = new int[e.Hits.Count], Points = new int[e.TrackPoints.Count] };
            placed.Add(e, p);
            return p;
        }

        // Places what is left of an event's hits and points, stopping once the time is up; true when all are.
        private static bool Continue(Event e, DetectorRenderer detector, Placed p, System.Diagnostics.Stopwatch clock, double budgetMs)
        {
            HitTable hits = e.Hits;
            while (p.HitsDone < p.Hits.Length)
            {
                p.Hits[p.HitsDone] = CollectionPlaces.SubsystemAt(detector, hits.Position[p.HitsDone]);
                p.HitsDone++;
                if ((p.HitsDone & 63) == 0 && clock.Elapsed.TotalMilliseconds > budgetMs) return false;
            }
            TrackPointTable points = e.TrackPoints;
            while (p.PointsDone < p.Points.Length)
            {
                p.Points[p.PointsDone] = CollectionPlaces.SubsystemAt(detector, points.Position[p.PointsDone]);
                p.PointsDone++;
                if ((p.PointsDone & 63) == 0 && clock.Elapsed.TotalMilliseconds > budgetMs) return false;
            }
            return true;
        }

        /// <summary>True if an event's points are already placed in this detector's parts (showing it will not wait for that).</summary>
        public static bool IsPlaced(Event e, DetectorRenderer detector) =>
            e != null && detector != null && placed.TryGetValue(e, out Placed p) && ReferenceEquals(p.In, detector) && p.Done;

        /// <summary>
        /// Places an event's hits and points in the parts ahead of its being shown, for at most
        /// <paramref name="budgetMs"/> milliseconds; call again to go on. True once it is all done.
        /// </summary>
        public static bool PlaceAhead(Event e, DetectorRenderer detector, double budgetMs)
        {
            if (e == null || detector == null || detector.Bundle == null) return true;
            Placed p = For(e, detector);
            return p.Done || Continue(e, detector, p, System.Diagnostics.Stopwatch.StartNew(), budgetMs);
        }

        /// <summary>
        /// A number that changes whenever any part is moved, turned or taken apart differently: what a
        /// layer compares to know that its points must be placed again. 0 when nothing is displaced.
        /// </summary>
        public static long Version(DetectorRenderer detector)
        {
            if (detector == null) return 0;
            long hash = 0;
            bool any = false;
            IReadOnlyList<DetectorRenderer.Subsystem> parts = detector.Subsystems;
            for (int s = 0; s < parts.Count; s++)
            {
                Vec3 o = parts[s].Offset;
                bool turned = !parts[s].Turned.Equals(Rotation3.Identity);
                if (o.X == 0 && o.Y == 0 && o.Z == 0 && !turned) continue;
                any = true;
                unchecked
                {
                    hash = hash * 31 + s;
                    hash = hash * 31 + o.X.GetHashCode();
                    hash = hash * 31 + o.Y.GetHashCode();
                    hash = hash * 31 + o.Z.GetHashCode();
                    if (turned) hash = hash * 31 + parts[s].Turned.GetHashCode();
                }
            }
            return any ? (hash == 0 ? 1 : hash) : 0;
        }

        private static void Place(Event e, DetectorRenderer detector)
        {
            if (ReferenceEquals(e, placedFor) && ReferenceEquals(detector, placedIn)) return;
            Placed p = For(e, detector);
            if (!p.Done) Continue(e, detector, p, System.Diagnostics.Stopwatch.StartNew(), double.MaxValue);
            placedFor = e;
            placedIn = detector;
            hitPart = p.Hits;
            pointPart = p.Points;
        }

        /// <summary>The part of the detector a hit lies in (as <see cref="DetectorRenderer.Subsystems"/> numbers them), −1 if none; found once per event.</summary>
        public static int PartOfHit(Event e, DetectorRenderer detector, int index)
        {
            if (e == null || detector == null || detector.Bundle == null || index < 0 || index >= e.Hits.Count) return -1;
            Place(e, detector);
            return hitPart[index];
        }

        // Whether the exploded view moves any part (what moves a track; see Track).
        private static bool AnyExploded(DetectorRenderer detector)
        {
            foreach (DetectorRenderer.Subsystem part in detector.Subsystems)
            {
                Vec3 o = part.Exploded;
                if (o.X != 0 || o.Y != 0 || o.Z != 0) return true;
            }
            return false;
        }

        private static Vec3 Moved(DetectorRenderer detector, int part, Vec3 at) =>
            part >= 0 && part < detector.Subsystems.Count ? detector.Subsystems[part].ToDrawn(at) : at;

        /// <summary>Where a hit is drawn (detector frame, cm).</summary>
        public static Vec3 Hit(Event e, DetectorRenderer detector, int index)
        {
            Vec3 at = e.Hits.Position[index];
            if (detector == null || Version(detector) == 0) return at;
            Place(e, detector);
            return Moved(detector, hitPart[index], at);
        }

        /// <summary>
        /// Where the points of one trajectory are drawn (detector frame, cm), for points
        /// <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> − 1 of the
        /// event's track points, which belong to one owner and run along it.
        ///
        /// Only the exploded view moves a track — a way of looking, under which the track stretches
        /// with the parts it crosses. A part moved or turned by hand is a change to the geometry, not a
        /// view: the track stays where it was recorded. (Carried with a part moved 58 cm up, the
        /// stretch of every track inside it jumped up, ran along and dropped back: a zigzag no particle
        /// took — and an event simulated with the part already moved was moved twice.)
        /// </summary>
        public static void Track(Event e, DetectorRenderer detector, int first, int count, List<Vec3> into)
        {
            into.Clear();
            TrackPointTable table = e.TrackPoints;
            if (detector == null || !AnyExploded(detector))
            {
                for (int k = 0; k < count; k++) into.Add(table.Position[first + k]);
                return;
            }
            Place(e, detector);
            // The displacement of each point in a part; then those in none, from their neighbours.
            var shift = new Vec3[count];
            var known = new bool[count];
            for (int k = 0; k < count; k++)
            {
                int part = pointPart[first + k];
                if (part < 0) continue;
                shift[k] = part < detector.Subsystems.Count ? detector.Subsystems[part].Exploded : new Vec3(0, 0, 0);
                known[k] = true;
            }
            int previous = -1;
            for (int k = 0; k <= count; k++)
            {
                if (k < count && !known[k]) continue;
                // Points previous+1 .. k-1 lie between two known ones (or before the first, after the last).
                for (int j = previous + 1; j < k; j++)
                {
                    if (previous < 0 && k == count) shift[j] = new Vec3(0, 0, 0); // a track in no part at all
                    else if (previous < 0) shift[j] = shift[k];
                    else if (k == count) shift[j] = shift[previous];
                    else
                    {
                        double a = table.PathLength[first + previous], b = table.PathLength[first + k], s = table.PathLength[first + j];
                        double f = b > a ? (s - a) / (b - a) : 0.5;
                        shift[j] = shift[previous] + (shift[k] - shift[previous]) * f;
                    }
                }
                previous = k;
            }
            for (int k = 0; k < count; k++) into.Add(table.Position[first + k] + shift[k]);
        }
    }
}
