using RootView.Geometry;
using RootView.Physics;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// The one place where the detector's frame becomes Unity's.
    ///
    /// The detector's frame is right-handed and in centimetres; Unity's is left-handed and in
    /// metres. One mirror takes one to the other: x is negated. With y up and z along the beam in
    /// both, a detector looks the same on screen as it does in ROOT's or Geant4's viewer.
    ///
    /// Positions and directions go through the SAME mirror. That includes field vectors when they
    /// are drawn as arrows: an arrow is a picture of a direction. (That B is an axial vector
    /// matters for dynamics, and dynamics never happens in this frame — tracks are stepped in the
    /// detector's frame and only their points are brought here.)
    ///
    /// A mirror turns every surface inside out, so triangle winding is reversed once on the way.
    /// Unity's front face is the one whose algebraic normal (b - a) x (c - a) faces the viewer;
    /// the bundle's triangles have that normal pointing outward before the mirror, and inward after
    /// it, so two indices are swapped — unless the placement itself already mirrors the solid, in
    /// which case the two reversals cancel.
    /// </summary>
    public static class DetectorFrame
    {
        public const double MetresPerCentimetre = 0.01;

        public static Vector3 Point(double x, double y, double z) =>
            new Vector3((float)(-x * MetresPerCentimetre), (float)(y * MetresPerCentimetre), (float)(z * MetresPerCentimetre));

        public static Vector3 Point(Vec3 p) => Point(p.X, p.Y, p.Z);

        /// <summary>A direction: mirrored like a position, not scaled.</summary>
        public static Vector3 Direction(double x, double y, double z) => new Vector3((float)-x, (float)y, (float)z);

        public static Vec3 ToDetector(Vector3 world) =>
            new Vec3(-world.x / MetresPerCentimetre, world.y / MetresPerCentimetre, world.z / MetresPerCentimetre);

        // The mirror's signs: a rotation in one frame is the other's with each entry (i, j) times m_i m_j.
        private static readonly float[] Mirror = { -1f, 1f, 1f };

        /// <summary>A rotation of the detector's frame as the scene's: the same turn, seen through the mirror.</summary>
        public static Quaternion Rotation(Rotation3 r)
        {
            double[] m = r.ToArray();
            Matrix4x4 u = Matrix4x4.identity;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    u[i, j] = (float)m[3 * i + j] * Mirror[i] * Mirror[j];
            return u.rotation;
        }

        /// <summary>A rotation of the scene as the detector's frame has it.</summary>
        public static Rotation3 ToDetector(Quaternion q)
        {
            Matrix4x4 u = Matrix4x4.Rotate(q);
            var m = new double[9];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    m[3 * i + j] = u[i, j] * Mirror[i] * Mirror[j];
            return Rotation3.FromArray(m);
        }

        /// <summary>
        /// Whether a triangle's last two indices must be swapped for Unity, given whether the
        /// accumulated placement mirrors the solid.
        /// </summary>
        public static bool ReverseWinding(bool placementMirrors) => !placementMirrors;
    }

    /// <summary>
    /// A solid's place in the world: the product of the placements above it, in the detector's
    /// frame and in doubles. Composed down the hierarchy; applied to vertices once.
    /// </summary>
    public readonly struct Placement
    {
        // Rows of a 3x4 matrix: p' = R p + T.
        public readonly double R00, R01, R02, Tx;
        public readonly double R10, R11, R12, Ty;
        public readonly double R20, R21, R22, Tz;

        public static readonly Placement Identity = new Placement(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0);

        public Placement(double r00, double r01, double r02, double tx, double r10, double r11, double r12, double ty,
            double r20, double r21, double r22, double tz)
        {
            R00 = r00; R01 = r01; R02 = r02; Tx = tx;
            R10 = r10; R11 = r11; R12 = r12; Ty = ty;
            R20 = r20; R21 = r21; R22 = r22; Tz = tz;
        }

        public static Placement From(in BundleNode n) =>
            new Placement(n.M00, n.M01, n.M02, n.Tx, n.M10, n.M11, n.M12, n.Ty, n.M20, n.M21, n.M22, n.Tz);

        /// <summary>This placement applied after <paramref name="inner"/>: a daughter's placement within its mother's.</summary>
        public Placement Then(in Placement inner) => new Placement(
            R00 * inner.R00 + R01 * inner.R10 + R02 * inner.R20,
            R00 * inner.R01 + R01 * inner.R11 + R02 * inner.R21,
            R00 * inner.R02 + R01 * inner.R12 + R02 * inner.R22,
            R00 * inner.Tx + R01 * inner.Ty + R02 * inner.Tz + Tx,
            R10 * inner.R00 + R11 * inner.R10 + R12 * inner.R20,
            R10 * inner.R01 + R11 * inner.R11 + R12 * inner.R21,
            R10 * inner.R02 + R11 * inner.R12 + R12 * inner.R22,
            R10 * inner.Tx + R11 * inner.Ty + R12 * inner.Tz + Ty,
            R20 * inner.R00 + R21 * inner.R10 + R22 * inner.R20,
            R20 * inner.R01 + R21 * inner.R11 + R22 * inner.R21,
            R20 * inner.R02 + R21 * inner.R12 + R22 * inner.R22,
            R20 * inner.Tx + R21 * inner.Ty + R22 * inner.Tz + Tz);

        public double Determinant =>
            R00 * (R11 * R22 - R12 * R21) - R01 * (R10 * R22 - R12 * R20) + R02 * (R10 * R21 - R11 * R20);

        /// <summary>True if the placement turns the solid inside out (an odd number of reflections).</summary>
        public bool Mirrors => Determinant < 0;

        public Vec3 Point(double x, double y, double z) => new Vec3(
            R00 * x + R01 * y + R02 * z + Tx,
            R10 * x + R11 * y + R12 * z + Ty,
            R20 * x + R21 * y + R22 * z + Tz);

        /// <summary>
        /// A surface normal, which transforms by the inverse transpose: under a non-uniform scale a
        /// normal does not follow the surface's tangents. Returned unnormalised and unoriented by
        /// the determinant's sign, i.e. still pointing out of the solid.
        /// </summary>
        public Vec3 Normal(double x, double y, double z)
        {
            // Cofactor matrix = det * inverse transpose. Dividing by det's sign keeps "outward".
            double c00 = R11 * R22 - R12 * R21, c01 = R12 * R20 - R10 * R22, c02 = R10 * R21 - R11 * R20;
            double c10 = R02 * R21 - R01 * R22, c11 = R00 * R22 - R02 * R20, c12 = R01 * R20 - R00 * R21;
            double c20 = R01 * R12 - R02 * R11, c21 = R02 * R10 - R00 * R12, c22 = R00 * R11 - R01 * R10;
            double sign = Determinant < 0 ? -1 : 1;
            return new Vec3(
                sign * (c00 * x + c01 * y + c02 * z),
                sign * (c10 * x + c11 * y + c12 * z),
                sign * (c20 * x + c21 * y + c22 * z));
        }
    }
}
