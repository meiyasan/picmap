using System;

namespace RootView.Physics
{
    /// <summary>
    /// A magnetic field, asked for at a point of the detector's frame (cm) and answered in tesla.
    ///
    /// A geometry file carries no field, so the field is an input of its own; this is the contract
    /// everything that needs one draws from — the stepper that bends tracks, the volume that shows
    /// the field, the plots. A map read from a file implements it as a uniform field does.
    /// </summary>
    public interface IField
    {
        /// <summary>The field at a point (cm), in tesla.</summary>
        Vec3 At(Vec3 position);

        /// <summary>The largest field strength anywhere, tesla: what a step length is chosen against.</summary>
        double MaxStrength { get; }

        /// <summary>A line saying what the field is, for panels and logs.</summary>
        string Description { get; }
    }

    /// <summary>No field at all: tracks are straight.</summary>
    public sealed class NoField : IField
    {
        public static readonly NoField Instance = new NoField();
        public Vec3 At(Vec3 position) => Vec3.Zero;
        public double MaxStrength => 0;
        public string Description => "no field";
    }

    /// <summary>
    /// The same field everywhere inside a cylinder about the z axis, and none outside it: a solenoid
    /// as a first sketch draws it. An infinite radius and length make it uniform everywhere.
    /// </summary>
    public sealed class UniformField : IField
    {
        public Vec3 Value { get; }
        /// <summary>Radius and half length of the region the field fills, cm. Infinite: everywhere.</summary>
        public double Radius { get; }
        public double HalfLength { get; }

        public UniformField(Vec3 tesla, double radiusCm = double.PositiveInfinity, double halfLengthCm = double.PositiveInfinity)
        {
            Value = tesla;
            Radius = radiusCm;
            HalfLength = halfLengthCm;
        }

        public Vec3 At(Vec3 position) =>
            Math.Abs(position.Z) <= HalfLength && position.Perp <= Radius ? Value : Vec3.Zero;

        public double MaxStrength => Value.Magnitude;

        public string Description =>
            double.IsInfinity(Radius) && double.IsInfinity(HalfLength)
                ? $"uniform {Value.Magnitude:G4} T"
                : $"uniform {Value.Magnitude:G4} T within r < {Radius:G4} cm, |z| < {HalfLength:G4} cm";
    }
}
