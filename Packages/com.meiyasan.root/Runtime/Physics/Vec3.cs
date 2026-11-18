using System;

namespace RootView.Physics
{
    /// <summary>
    /// A vector in the detector frame: right-handed, double precision.
    ///
    /// Deliberately not <c>UnityEngine.Vector3</c> and not <c>Unity.Mathematics.double3</c>. This
    /// assembly references no engine code at all, so a physics value can never be confused with a
    /// display value: Unity's frame is left-handed and in metres, the detector's is right-handed
    /// and in centimetres, and the only place the two meet is the display mapping. Tracks are
    /// stepped and quantities computed here, in doubles, and converted once on the way to a mesh.
    /// </summary>
    public readonly struct Vec3 : IEquatable<Vec3>
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;

        public Vec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static readonly Vec3 Zero = new Vec3(0, 0, 0);

        public double SqrMagnitude => X * X + Y * Y + Z * Z;
        public double Magnitude => Math.Sqrt(SqrMagnitude);

        /// <summary>Length of the component transverse to the beam (z) axis.</summary>
        public double Perp => Math.Sqrt(X * X + Y * Y);

        /// <summary>Azimuth about the beam axis, in (-pi, pi].</summary>
        public double Phi => Math.Atan2(Y, X);

        /// <summary>Polar angle from the +z axis, in [0, pi].</summary>
        public double Theta => Math.Atan2(Perp, Z);

        /// <summary>
        /// Pseudorapidity, -ln tan(theta / 2). Infinite along the beam axis, with the sign of z,
        /// and zero for the zero vector — the same conventions as ROOT's TVector3.
        /// </summary>
        public double Eta
        {
            get
            {
                double perp = Perp;
                if (perp > 0) return Asinh(Z / perp);
                if (Z == 0) return 0;
                return Z > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            }
        }

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, double s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator *(double s, Vec3 a) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator /(Vec3 a, double s) => new Vec3(a.X / s, a.Y / s, a.Z / s);

        public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        /// <summary>Right-handed cross product: x cross y = z.</summary>
        public static Vec3 Cross(Vec3 a, Vec3 b) =>
            new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Vec3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X:G6}, {Y:G6}, {Z:G6})";

        // Math.Asinh exists in .NET Standard 2.1 but loses precision for small arguments on some
        // runtimes; this form is exact in the limit and symmetric in sign.
        private static double Asinh(double x)
        {
            double a = Math.Abs(x);
            double value = Math.Log(a + Math.Sqrt(a * a + 1));
            return x < 0 ? -value : value;
        }
    }
}
