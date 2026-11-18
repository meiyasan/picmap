using NUnit.Framework;
using RootView.Physics;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>What leaves the detector is drawn as far as its box, unless asked for.</summary>
    public sealed class EventDrawingTests
    {
        private static readonly Vec3 Min = new Vec3(-300, -300, -500), Max = new Vec3(300, 300, 400);

        [Test]
        public void APointIsWithinTheBoxAndItsMargin()
        {
            Assert.IsTrue(EventDrawing.Within(new Vec3(0, 0, 0), Min, Max));
            Assert.IsTrue(EventDrawing.Within(new Vec3(300 + EventDrawing.MarginCm - 0.01, 0, 0), Min, Max), "the margin counts as inside");
            Assert.IsFalse(EventDrawing.Within(new Vec3(300 + EventDrawing.MarginCm + 0.01, 0, 0), Min, Max));
            Assert.IsFalse(EventDrawing.Within(new Vec3(0, 0, -4400), Min, Max), "a muon 44 m down the hall");
        }

        [Test]
        public void ATrackLeavesTheBoxWhereItsLineCrossesTheNearestFace()
        {
            double edge = 300 + EventDrawing.MarginCm;
            // Straight out along x from the middle to 44 m: it leaves at the x face.
            var inside = new Vec3(100, 0, 0);
            var outside = new Vec3(4400, 0, 0);
            double f = EventDrawing.ExitFraction(inside, outside, Min, Max);
            Assert.AreEqual((edge - 100) / 4300.0, f, 1e-12);
            Vec3 exit = inside + (outside - inside) * f;
            Assert.AreEqual(edge, exit.X, 1e-9);

            // Slanting: whichever face is met first — here y, well before x.
            var slanting = new Vec3(1000, 2000, 0);
            f = EventDrawing.ExitFraction(new Vec3(0, 0, 0), slanting, Min, Max);
            exit = slanting * f;
            Assert.AreEqual(edge, exit.Y, 1e-9);
            Assert.Less(exit.X, edge);

            // Backwards along z: the low face.
            f = EventDrawing.ExitFraction(new Vec3(0, 0, 0), new Vec3(0, 0, -5000), Min, Max);
            Assert.AreEqual(-(500 + EventDrawing.MarginCm), -5000 * f, 1e-9);
        }
    }
}
