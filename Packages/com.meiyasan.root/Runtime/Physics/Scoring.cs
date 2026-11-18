using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    public enum ScoringShape
    {
        /// <summary>A cylinder about the z axis: a barrel layer.</summary>
        Cylinder = 0,
        /// <summary>A flat ring across the z axis: an endcap disk.</summary>
        Disk = 1,
    }

    /// <summary>
    /// A surface that records where particles cross it: the simplest stand-in for a sensitive
    /// detector. A particle followed by the stepper leaves a hit on it at each crossing — position
    /// and time, and which particle — so that hits, and the plots made from hits, can be had from
    /// the particle gun alone, before any simulated file is read.
    ///
    /// It scores a crossing and nothing else: there is no material, so no energy is deposited and
    /// a hit's energy is zero. Hits from a simulation carry what Geant4 scored.
    ///
    /// Plain data, in the detector's frame, centimetres.
    /// </summary>
    [Serializable]
    public sealed class ScoringSurface
    {
        public string Name = "layer";
        public ScoringShape Shape = ScoringShape.Cylinder;
        public bool On = true;
        /// <summary>Cylinder: its radius. Disk: its outer radius.</summary>
        public double Radius = 50;
        /// <summary>Disk: its inner radius.</summary>
        public double InnerRadius;
        /// <summary>Cylinder: the middle of its length along z. Disk: where it stands along z.</summary>
        public double Z;
        /// <summary>Cylinder: half its length.</summary>
        public double HalfLength = 100;

        public static ScoringSurface Cylinder(string name, double radius, double halfLength, double z = 0) =>
            new ScoringSurface { Name = name, Shape = ScoringShape.Cylinder, Radius = radius, HalfLength = halfLength, Z = z };

        public static ScoringSurface Disk(string name, double z, double outerRadius, double innerRadius = 0) =>
            new ScoringSurface { Name = name, Shape = ScoringShape.Disk, Radius = outerRadius, InnerRadius = innerRadius, Z = z };

        /// <summary>
        /// Where the straight piece from <paramref name="a"/> to <paramref name="b"/> crosses the
        /// surface, as fractions of the way along it (at most two, for a cylinder cut twice).
        /// </summary>
        public int Crossings(Vec3 a, Vec3 b, Span<double> fractions)
        {
            int found = 0;
            if (!On) return 0;
            if (Shape == ScoringShape.Disk)
            {
                double da = a.Z - Z, db = b.Z - Z;
                if (da == db || (da < 0) == (db < 0)) return 0; // does not change side (touching counts once, on leaving)
                double f = da / (da - db);
                Vec3 p = a + (b - a) * f;
                double r = p.Perp;
                if (r <= Radius && r >= InnerRadius) fractions[found++] = f;
                return found;
            }
            // |a + f (b - a)|^2 = R^2 in the transverse plane.
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double qa = dx * dx + dy * dy;
            if (qa < 1e-24) return 0;
            double qb = 2 * (a.X * dx + a.Y * dy), qc = a.X * a.X + a.Y * a.Y - Radius * Radius;
            double inRoot = qb * qb - 4 * qa * qc;
            if (inRoot <= 0) return 0;
            double root = Math.Sqrt(inRoot);
            for (int k = 0; k < 2; k++)
            {
                double f = (-qb + (k == 0 ? -root : root)) / (2 * qa);
                // A crossing exactly at a point's end belongs to the piece that starts there.
                if (f < 0 || f >= 1) continue;
                double z = a.Z + (b.Z - a.Z) * f;
                if (Math.Abs(z - Z) <= HalfLength) fractions[found++] = f;
            }
            return found;
        }

        public override string ToString() => Shape == ScoringShape.Cylinder
            ? $"{Name}: cylinder r = {Radius:G4} cm, |z − {Z:G4}| < {HalfLength:G4} cm"
            : $"{Name}: disk at z = {Z:G4} cm, {InnerRadius:G4} < r < {Radius:G4} cm";

        /// <summary>A small tracker to try things on: four barrel layers and two disks each side.</summary>
        public static List<ScoringSurface> Example() => new List<ScoringSurface>
        {
            Cylinder("barrel 1", 10, 60), Cylinder("barrel 2", 25, 80), Cylinder("barrel 3", 45, 100), Cylinder("barrel 4", 70, 120),
            Disk("disk +1", 110, 60, 5), Disk("disk +2", 150, 70, 6), Disk("disk −1", -110, 60, 5), Disk("disk −2", -150, 70, 6),
        };
    }

    public static class Scoring
    {
        /// <summary>
        /// The hits a followed particle leaves on some surfaces: one for each crossing, in the order
        /// they happen. <paramref name="points"/> are the particle's own, in order along it.
        /// </summary>
        public static void Score(IReadOnlyList<TrackPoint> points, int particle, IReadOnlyList<ScoringSurface> surfaces, List<Hit> hits)
        {
            if (surfaces == null || surfaces.Count == 0) return;
            Span<double> fractions = stackalloc double[2];
            for (int i = 0; i + 1 < points.Count; i++)
            {
                TrackPoint a = points[i], b = points[i + 1];
                int first = hits.Count;
                for (int s = 0; s < surfaces.Count; s++)
                {
                    ScoringSurface surface = surfaces[s];
                    if (surface == null) continue;
                    int n = surface.Crossings(a.Position, b.Position, fractions);
                    for (int k = 0; k < n; k++)
                    {
                        double f = fractions[k];
                        hits.Add(new Hit
                        {
                            Stage = Stage.Simulation, Collection = surface.Name, Id = ((long)particle << 32) | (uint)hits.Count,
                            Position = a.Position + (b.Position - a.Position) * f, Time = a.Time + (b.Time - a.Time) * f,
                            Energy = 0, CellId = (ulong)s, Particle = particle,
                        });
                    }
                }
                // Several surfaces crossed within one piece: in the order they were met.
                if (hits.Count - first > 1) hits.Sort(first, hits.Count - first, ByTime);
            }
        }

        private static readonly IComparer<Hit> ByTime = Comparer<Hit>.Create((x, y) => x.Time.CompareTo(y.Time));
    }
}
