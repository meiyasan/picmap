using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>How far, how finely and within what a particle is followed.</summary>
    public struct StepperOptions
    {
        /// <summary>The longest step, cm. Steps are shorter where the track curves tightly.</summary>
        public double StepCm;
        /// <summary>A step turns the track by no more than this, radians: what keeps a helix a helix.</summary>
        public double MaxTurnPerStep;
        /// <summary>Following stops after this much path, cm.</summary>
        public double MaxPathCm;
        /// <summary>...or this many steps, whichever comes first.</summary>
        public int MaxSteps;
        /// <summary>...or on leaving this box (cm), if <see cref="Bounded"/>.</summary>
        public Vec3 Min, Max;
        public bool Bounded;

        public static StepperOptions Default => new StepperOptions
        {
            StepCm = 2.0, MaxTurnPerStep = 0.02, MaxPathCm = 20000, MaxSteps = 200000,
        };

        public StepperOptions Within(Vec3 min, Vec3 max)
        {
            StepperOptions o = this;
            o.Min = min;
            o.Max = max;
            o.Bounded = true;
            return o;
        }
    }

    /// <summary>Why following a particle ended.</summary>
    public enum StepperEnd
    {
        PathLength,
        LeftBounds,
        StepLimit,
        AtRest,
    }

    /// <summary>
    /// Follows a charged particle through a magnetic field.
    ///
    /// Everything is in the detector's frame and its units: centimetres, GeV, tesla, nanoseconds,
    /// in double precision. The equation is dp/dt = q v x B, integrated in path length s:
    ///
    ///     dx/ds = p / |p|        dp/ds = k q (p / |p|) x B(x)
    ///
    /// with k = 0.299792458 GeV/c per tesla-metre, the number that makes a 1 GeV/c track in 1 T
    /// curve with a radius of 3.336 m. A magnetic field does no work, so |p| is constant; it is put
    /// back to its starting value after every step, which removes the integrator's only drift.
    ///
    /// The integrator is classical fourth-order Runge-Kutta with a step no longer than asked and no
    /// longer than turns the track by a small fixed angle, so a tight helix is followed as closely
    /// as a gentle one. It is the same code in the editor, in play mode and in a player, and has no
    /// engine reference.
    /// </summary>
    public static class LorentzStepper
    {
        /// <summary>GeV/c gained per unit charge, per tesla, per centimetre of path at right angles to the field.</summary>
        public const double GevPerTeslaCm = 0.00299792458;

        /// <summary>The speed of light, cm/ns.</summary>
        public const double LightSpeed = 29.9792458;

        /// <summary>Radius of curvature, cm, of a momentum (GeV/c) at right angles to a field (tesla), for a unit charge.</summary>
        public static double Radius(double transverseMomentum, double tesla, double charge = 1) =>
            transverseMomentum / (GevPerTeslaCm * Math.Abs(charge) * tesla);

        /// <summary>
        /// Follows a particle and appends where it went to <paramref name="points"/>, the starting
        /// point first. Returns why it stopped.
        /// </summary>
        public static StepperEnd Propagate(Vec3 start, Vec3 momentum, double charge, double mass, double startTime,
            IField field, in StepperOptions options, List<TrackPoint> points, ItemRef owner = default,
            Stage stage = Stage.Generator, string collection = null)
        {
            if (points == null) throw new ArgumentNullException(nameof(points));
            if (field == null) field = NoField.Instance;
            double p = momentum.Magnitude;
            Vec3 x = start, pv = momentum;
            double s = 0, t = startTime;
            points.Add(Point(x, pv, t, s, owner, stage, collection));
            if (!(p > 0)) return StepperEnd.AtRest;

            double energy = Math.Sqrt(p * p + mass * mass);
            double speed = p / energy * LightSpeed; // cm/ns
            double kq = GevPerTeslaCm * charge;
            double longest = options.StepCm > 0 ? options.StepCm : 2.0;
            double turn = options.MaxTurnPerStep > 0 ? options.MaxTurnPerStep : 0.02;
            int maxSteps = options.MaxSteps > 0 ? options.MaxSteps : 200000;
            double maxPath = options.MaxPathCm > 0 ? options.MaxPathCm : 20000;

            for (int step = 0; step < maxSteps; step++)
            {
                // No longer than turns the track by `turn`: h * |dp/ds| / p <= turn, with |dp/ds| <= |kq| B.
                double b = field.At(x).Magnitude;
                double h = longest;
                if (kq != 0 && b > 0) h = Math.Min(h, turn * p / (Math.Abs(kq) * b));
                if (s + h > maxPath) h = maxPath - s;
                if (!(h > 0)) return StepperEnd.PathLength;

                // Classical RK4 on (x, p).
                Vec3 d1 = pv / p, f1 = Vec3.Cross(d1, field.At(x)) * kq;
                Vec3 p2 = pv + f1 * (0.5 * h); Vec3 d2 = p2 / p2.Magnitude; Vec3 x2 = x + d1 * (0.5 * h); Vec3 f2 = Vec3.Cross(d2, field.At(x2)) * kq;
                Vec3 p3 = pv + f2 * (0.5 * h); Vec3 d3 = p3 / p3.Magnitude; Vec3 x3 = x + d2 * (0.5 * h); Vec3 f3 = Vec3.Cross(d3, field.At(x3)) * kq;
                Vec3 p4 = pv + f3 * h; Vec3 d4 = p4 / p4.Magnitude; Vec3 x4 = x + d3 * h; Vec3 f4 = Vec3.Cross(d4, field.At(x4)) * kq;

                x = x + (d1 + d2 * 2 + d3 * 2 + d4) * (h / 6);
                pv = pv + (f1 + f2 * 2 + f3 * 2 + f4) * (h / 6);
                pv = pv * (p / pv.Magnitude); // the field does no work
                s += h;
                t += h / speed;
                points.Add(Point(x, pv, t, s, owner, stage, collection));

                if (options.Bounded &&
                    (x.X < options.Min.X || x.Y < options.Min.Y || x.Z < options.Min.Z ||
                     x.X > options.Max.X || x.Y > options.Max.Y || x.Z > options.Max.Z))
                    return StepperEnd.LeftBounds;
                if (s >= maxPath) return StepperEnd.PathLength;
            }
            return StepperEnd.StepLimit;
        }

        private static TrackPoint Point(Vec3 x, Vec3 p, double t, double s, ItemRef owner, Stage stage, string collection) => new TrackPoint
        {
            Stage = stage, Collection = collection, Position = x, Momentum = p, HasMomentum = true,
            Time = t, PathLength = s, Owner = owner,
        };

        /// <summary>
        /// Where a particle in a uniform field is after a path length: the exact helix, for checking
        /// the integrator against. Field along any direction; the starting momentum need not be at
        /// right angles to it.
        /// </summary>
        public static Vec3 HelixAt(Vec3 start, Vec3 momentum, double charge, Vec3 fieldTesla, double pathCm)
        {
            double p = momentum.Magnitude, b = fieldTesla.Magnitude;
            Vec3 direction = momentum / p;
            if (!(b > 0) || charge == 0) return start + direction * pathCm;
            Vec3 along = fieldTesla / b;
            double parallel = Vec3.Dot(direction, along);
            Vec3 across = direction - along * parallel;
            double transverse = across.Magnitude;
            if (!(transverse > 0)) return start + direction * pathCm;
            Vec3 e1 = across / transverse;
            // d(direction)/ds = (k q B / p) direction x along: the transverse part turns from e1 toward e2.
            Vec3 e2 = Vec3.Cross(e1, along);
            double rate = GevPerTeslaCm * charge * b / p; // radians per cm of path
            double angle = rate * pathCm;
            return start + along * (parallel * pathCm)
                         + e1 * (transverse * Math.Sin(angle) / rate)
                         + e2 * (transverse * (1 - Math.Cos(angle)) / rate);
        }
    }
}
