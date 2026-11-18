using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// The curve a charged particle followed between two points of its trajectory that were stored
    /// far apart. A simulation that keeps only where each step ended (Geant4's step points) stores a
    /// particle curling in a solenoid as a few points a curl apart; joined by straight lines they draw
    /// as chords with sharp corners, which is not the path. Each point also holds the momentum there,
    /// so the path between them is traced through the field (<see cref="LorentzStepper"/>) — forward
    /// from the first with its momentum, back from the second with its own — and the two are blended
    /// along the arc: the curve leaves and arrives in the particle's own directions and meets both
    /// points exactly, whatever was lost to the material between them.
    ///
    /// A reconstruction of the path, for drawing: only where the stored points are sparse (the
    /// momentum leaves the chord by more than <see cref="SparseDegrees"/>); a densely stored track is
    /// left as it was recorded.
    /// </summary>
    public static class SegmentCurve
    {
        /// <summary>How far the momentum at either end may leave the straight line between the points before the curve is traced, degrees.</summary>
        public const double SparseDegrees = 3.0;

        /// <summary>Points closer than this are joined straight, cm: nothing of a curve shows over less.</summary>
        public const double ShortestCm = 1.0;

        /// <summary>
        /// The points strictly between <paramref name="a"/> and <paramref name="b"/> along the curve (cm),
        /// with the fraction of the arc each lies at; nothing if the segment is straight enough, the
        /// particle neutral or the momenta unknown. <paramref name="arcCm"/> is the path length between
        /// the points as the simulation counted it (0 or less: estimated from the turn).
        /// </summary>
        public static bool Between(Vec3 a, Vec3 pa, Vec3 b, Vec3 pb, double charge, double arcCm, IField field,
            List<Vec3> points, List<double> fractions)
        {
            points.Clear();
            fractions.Clear();
            if (field == null || charge == 0) return false;
            double magA = pa.Magnitude, magB = pb.Magnitude;
            Vec3 chord = b - a;
            double length = chord.Magnitude;
            if (!(magA > 0) || !(magB > 0) || length < ShortestCm) return false;
            double offA = Angle(pa, chord), offB = Angle(pb, chord);
            if (Math.Max(offA, offB) <= SparseDegrees * Math.PI / 180) return false;

            // The arc's length: the simulation's own count where it has one, else from the turn between
            // the end directions as on a circle (chord = 2 R sin(turn / 2)).
            double turn = Angle(pa, pb);
            double arc = arcCm > length ? arcCm : (turn > 1e-6 ? length * (turn / 2) / Math.Sin(Math.Min(turn / 2, Math.PI / 2 - 1e-6)) : length);
            arc = Math.Min(arc, length * 50); // a path a curl or more long between two points: drawn as such, not without end

            var options = new StepperOptions { StepCm = Math.Max(arc / 96, 0.05), MaxTurnPerStep = 0.06, MaxPathCm = arc, MaxSteps = 4000 };
            var forward = new List<TrackPoint>();
            var backward = new List<TrackPoint>();
            LorentzStepper.Propagate(a, pa, charge, 0, 0, field, options, forward);
            LorentzStepper.Propagate(b, -pb, -charge, 0, 0, field, options, backward); // back along the path: momentum and charge reversed
            if (forward.Count < 2 || backward.Count < 2) return false;

            // As many points as the forward trace took steps (it steps finer where the curve turns
            // faster), at least a few, at most a hundred.
            int n = Math.Max(4, Math.Min(100, forward.Count));
            for (int i = 1; i < n; i++)
            {
                double f = i / (double)n;
                Vec3 there = At(forward, f * arc);
                Vec3 back = At(backward, (1 - f) * arc);
                double w = f * f * (3 - 2 * f); // eased: each end's own trace near that end
                points.Add(there * (1 - w) + back * w);
                fractions.Add(f);
            }
            return true;
        }

        private static double Angle(Vec3 u, Vec3 v)
        {
            double c = (u.X * v.X + u.Y * v.Y + u.Z * v.Z) / (u.Magnitude * v.Magnitude);
            return Math.Acos(Math.Max(-1, Math.Min(1, c)));
        }

        // The traced position a path length along (linear between the stepper's points; past its end, its end).
        private static Vec3 At(List<TrackPoint> trace, double s)
        {
            if (s <= 0) return trace[0].Position;
            for (int k = 1; k < trace.Count; k++)
            {
                if (trace[k].PathLength < s) continue;
                double s0 = trace[k - 1].PathLength, s1 = trace[k].PathLength;
                double t = s1 > s0 ? (s - s0) / (s1 - s0) : 1;
                return trace[k - 1].Position + (trace[k].Position - trace[k - 1].Position) * t;
            }
            return trace[trace.Count - 1].Position;
        }
    }
}
