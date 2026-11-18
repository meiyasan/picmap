using System;

namespace RootView.Physics
{
    /// <summary>
    /// A rotation in the detector's frame, as a 3 × 3 matrix in double precision: what a part is
    /// turned by. Rows are what each axis of the result is made of; identity by default only if made
    /// through <see cref="Identity"/> (a struct's zero value is not a rotation).
    /// </summary>
    [Serializable]
    public struct Rotation3 : IEquatable<Rotation3>
    {
        public Vec3 Row0, Row1, Row2;

        public Rotation3(Vec3 row0, Vec3 row1, Vec3 row2)
        {
            Row0 = row0;
            Row1 = row1;
            Row2 = row2;
        }

        public static readonly Rotation3 Identity = new Rotation3(new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1));

        /// <summary>True for the zero value as well as for the identity: neither turns anything.</summary>
        public bool IsIdentity => (Row0.SqrMagnitude == 0 && Row1.SqrMagnitude == 0 && Row2.SqrMagnitude == 0) || Equals(Identity, 1e-12);

        private Rotation3 Valid => Row0.SqrMagnitude == 0 && Row1.SqrMagnitude == 0 && Row2.SqrMagnitude == 0 ? Identity : this;

        public Vec3 Apply(Vec3 v)
        {
            Rotation3 r = Valid;
            return new Vec3(Vec3.Dot(r.Row0, v), Vec3.Dot(r.Row1, v), Vec3.Dot(r.Row2, v));
        }

        /// <summary>The inverse rotation applied: the transpose.</summary>
        public Vec3 Undo(Vec3 v)
        {
            Rotation3 r = Valid;
            return r.Row0 * v.X + r.Row1 * v.Y + r.Row2 * v.Z;
        }

        /// <summary>Row-major, nine numbers: as kept in the geometry's changes and handed to ROOT.</summary>
        public double[] ToArray()
        {
            Rotation3 r = Valid;
            return new[] { r.Row0.X, r.Row0.Y, r.Row0.Z, r.Row1.X, r.Row1.Y, r.Row1.Z, r.Row2.X, r.Row2.Y, r.Row2.Z };
        }

        public static Rotation3 FromArray(double[] m) =>
            m == null || m.Length != 9 ? Identity : new Rotation3(new Vec3(m[0], m[1], m[2]), new Vec3(m[3], m[4], m[5]), new Vec3(m[6], m[7], m[8]));

        /// <summary>About an axis (need not be unit), by an angle in degrees, right-handed.</summary>
        public static Rotation3 About(Vec3 axis, double degrees)
        {
            Vec3 a = axis * (1.0 / axis.Magnitude);
            double t = degrees * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t), k = 1 - c;
            return new Rotation3(
                new Vec3(c + a.X * a.X * k, a.X * a.Y * k - a.Z * s, a.X * a.Z * k + a.Y * s),
                new Vec3(a.Y * a.X * k + a.Z * s, c + a.Y * a.Y * k, a.Y * a.Z * k - a.X * s),
                new Vec3(a.Z * a.X * k - a.Y * s, a.Z * a.Y * k + a.X * s, c + a.Z * a.Z * k));
        }

        public bool Equals(Rotation3 other, double tolerance)
        {
            double[] a = ToArray(), b = other.ToArray();
            for (int i = 0; i < 9; i++)
                if (Math.Abs(a[i] - b[i]) > tolerance) return false;
            return true;
        }

        public bool Equals(Rotation3 other) => Equals(other, 0);
        public override bool Equals(object obj) => obj is Rotation3 other && Equals(other);
        public override int GetHashCode() => Row0.GetHashCode() ^ (Row1.GetHashCode() * 397) ^ (Row2.GetHashCode() * 7919);
    }
}
