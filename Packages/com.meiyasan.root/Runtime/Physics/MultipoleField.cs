using System;

namespace RootView.Physics
{
    /// <summary>
    /// A magnet's field as DD4hep's MultipoleMagnet defines it — a dipole, quadrupole, sextupole and
    /// octupole term (and their skews) plus a field along the magnet's axis, inside a region (a tube or
    /// a box) placed and turned in the detector — evaluated exactly as DD4hep's
    /// MultipoleField::fieldComponents does: the point taken into the magnet's frame, the components
    /// worked out there, the vector turned back. The numbers come from the experiment's own description
    /// (dd4hep_fields.C), so a beamline's magnets are those its simulation used. Lengths cm, tesla.
    /// </summary>
    public sealed class MultipoleField : IField
    {
        public string Name { get; }
        /// <summary>Normal and skew terms, T/m^n for the n-th (0: dipole T, 1: quadrupole T/m, …).</summary>
        public double[] Coefficients { get; }
        public double[] Skews { get; }
        /// <summary>The field along the magnet's own axis, tesla.</summary>
        public double AlongAxis { get; }
        /// <summary>The region, in the magnet's frame (cm): a tube (rmin, rmax, half length) or a box (half sides).</summary>
        public bool Tube { get; }
        public double RMin { get; }
        public double RMax { get; }
        public double HalfX { get; }
        public double HalfY { get; }
        public double HalfZ { get; }

        // Placement, as DD4hep's Transform3D: magnet frame to detector frame (3×3 rotation, translation in cm).
        private readonly double[] r = new double[9];
        private readonly Vec3 t;

        /// <summary>
        /// <paramref name="transform"/>: DD4hep's 3×4 placement, row by row (xx xy xz dx  yx yy yz dy  zx zy zz dz),
        /// translation in cm — the magnet's frame to the detector's.
        /// </summary>
        public MultipoleField(string name, double[] coefficients, double[] skews, double alongAxis, double[] transform,
            bool tube, double rmin, double rmax, double halfX, double halfY, double halfZ)
        {
            Name = name ?? string.Empty;
            Coefficients = coefficients ?? new double[0];
            Skews = skews ?? new double[0];
            AlongAxis = alongAxis;
            if (transform == null || transform.Length < 12) transform = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };
            r[0] = transform[0]; r[1] = transform[1]; r[2] = transform[2];
            r[3] = transform[4]; r[4] = transform[5]; r[5] = transform[6];
            r[6] = transform[8]; r[7] = transform[9]; r[8] = transform[10];
            t = new Vec3(transform[3], transform[7], transform[11]);
            Tube = tube;
            RMin = rmin;
            RMax = rmax;
            HalfX = tube ? rmax : halfX;
            HalfY = tube ? rmax : halfY;
            HalfZ = halfZ;
        }

        /// <summary>Where the magnet's centre is, in the detector (cm).</summary>
        public Vec3 Centre => t;

        /// <summary>The magnet's axis in the detector (a unit vector).</summary>
        public Vec3 Axis => new Vec3(r[2], r[5], r[8]);

        /// <summary>A point of the detector in the magnet's frame (the inverse placement: Rᵀ(p − t)).</summary>
        public Vec3 ToLocal(Vec3 p)
        {
            Vec3 d = p - t;
            return new Vec3(r[0] * d.X + r[3] * d.Y + r[6] * d.Z, r[1] * d.X + r[4] * d.Y + r[7] * d.Z, r[2] * d.X + r[5] * d.Y + r[8] * d.Z);
        }

        /// <summary>A point of the magnet's frame in the detector.</summary>
        public Vec3 ToDetector(Vec3 local) =>
            new Vec3(r[0] * local.X + r[1] * local.Y + r[2] * local.Z, r[3] * local.X + r[4] * local.Y + r[5] * local.Z, r[6] * local.X + r[7] * local.Y + r[8] * local.Z) + t;

        public bool Inside(Vec3 local)
        {
            if (Math.Abs(local.Z) > HalfZ) return false;
            if (Tube)
            {
                double rr = local.X * local.X + local.Y * local.Y;
                return rr <= RMax * RMax && rr >= RMin * RMin;
            }
            return Math.Abs(local.X) <= HalfX && Math.Abs(local.Y) <= HalfY;
        }

        private double C(int n) => n < Coefficients.Length ? Coefficients[n] : 0;
        private double S(int n) => n < Skews.Length ? Skews[n] : 0;

        public Vec3 At(Vec3 position)
        {
            Vec3 local = ToLocal(position);
            if (!Inside(local)) return Vec3.Zero;
            // DD4hep's coefficients are per metre: the coordinates in metres.
            double x = local.X * 0.01, y = local.Y * 0.01, xy = x * y, x2 = x * x, y2 = y * y;
            double bx = 0, by = 0;
            int terms = Coefficients.Length;
            if (terms >= 4)
            {
                by += (1.0 / 6.0) * (C(3) * (x2 * x - 3.0 * x * y2) + S(3) * (y2 * y - 3.0 * x2 * y));
                bx += (1.0 / 6.0) * (C(3) * (3.0 * x2 * y - y2 * y) + S(3) * (x2 * x - 3.0 * x * y2));
            }
            if (terms >= 3)
            {
                by += 0.5 * (C(2) * (x2 - y2) - S(2) * 2.0 * xy);
                bx += 0.5 * (C(2) * 2.0 * xy + S(2) * (x2 - y2));
            }
            if (terms >= 2)
            {
                bx += C(1) * y + S(1) * x;
                by += C(1) * x - S(1) * y;
            }
            if (terms >= 1)
            {
                bx += S(0);
                by += C(0);
            }
            double bz = AlongAxis;
            return new Vec3(r[0] * bx + r[1] * by + r[2] * bz, r[3] * bx + r[4] * by + r[5] * bz, r[6] * bx + r[7] * by + r[8] * bz);
        }

        /// <summary>The largest field inside the region: at its edge, each term at full radius.</summary>
        public double MaxStrength
        {
            get
            {
                double edge = Math.Sqrt(HalfX * HalfX + HalfY * HalfY) * 0.01, most = Math.Abs(AlongAxis);
                for (int n = 0; n < Math.Max(Coefficients.Length, Skews.Length); n++)
                    most += Math.Sqrt(C(n) * C(n) + S(n) * S(n)) * Math.Pow(edge, n) / Factorial(n);
                return most;
            }
        }

        private static double Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);

        /// <summary>What kind of magnet it is, by its strongest term: "dipole 1.18 T", "quadrupole −44.1 T/m", "off".</summary>
        public string Kind
        {
            get
            {
                string[] names = { "dipole", "quadrupole", "sextupole", "octupole" };
                string[] units = { "T", "T/m", "T/m²", "T/m³" };
                var said = new System.Collections.Generic.List<string>();
                for (int n = 0; n < Math.Min(4, Coefficients.Length); n++)
                    if (C(n) != 0 || S(n) != 0) said.Add($"{names[n]} {(C(n) != 0 ? C(n) : S(n)):0.###} {units[n]}" + (S(n) != 0 && C(n) != 0 ? " (skewed)" : ""));
                if (AlongAxis != 0) said.Add($"axial {AlongAxis:0.###} T");
                return said.Count > 0 ? string.Join(" + ", said) : "off (no field at this setting)";
            }
        }

        public string Description => $"{Name}: {Kind}";

        /// <summary>The same in a few words, three figures each: "dipole 1.18 T", "quad −44.1 T/m · axial 0.5 T", "off".</summary>
        public string Brief
        {
            get
            {
                string[] names = { "dipole", "quad", "sextupole", "octupole" };
                string[] units = { "T", "T/m", "T/m²", "T/m³" };
                var said = new System.Collections.Generic.List<string>();
                for (int n = 0; n < Math.Min(4, Coefficients.Length); n++)
                    if (C(n) != 0 || S(n) != 0) said.Add($"{names[n]} {(C(n) != 0 ? C(n) : S(n)):G3} {units[n]}");
                if (AlongAxis != 0) said.Add($"axial {AlongAxis:G3} T");
                return said.Count > 0 ? string.Join(" · ", said) : "off";
            }
        }
    }
}
