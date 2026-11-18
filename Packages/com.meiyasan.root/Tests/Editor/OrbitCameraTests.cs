using System;
using System.Collections.Generic;
using NUnit.Framework;
using RootView.EditorTools;
using RootView.Physics;
using UnityEngine;
using Event = RootView.Physics.Event;

namespace RootView.Tests
{
    /// <summary>
    /// The orbit lock: what it goes round — an event's interaction point — and that going round it
    /// leaves that point where it is in the view.
    /// </summary>
    public sealed class OrbitCameraTests
    {
        private static Event At(Vec3 vertex, bool beams)
        {
            var gun = new ParticleGun();
            gun.Beams = new BeamSetup { On = beams };
            var shots = new List<Shot>
            {
                new Shot { Pdg = 211, Charge = +1, Mass = 0.13957, Momentum = Shot.Direction(1.0, Math.PI / 2, 0), Vertex = vertex, Time = 2 },
                new Shot { Pdg = 22, Momentum = Shot.Direction(0.5, 2.5, -2.0), Vertex = vertex, Time = 2 },
            };
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 100;
            return gun.Build(shots, new UniformField(new Vec3(0, 0, 1.7)), options);
        }

        [Test]
        public void TheInteractionPointIsWhereThePrimariesLeaveFrom()
        {
            var vertex = new Vec3(1.5, -2.5, 30);
            Assert.IsTrue(InteractionPoint.TryFind(At(vertex, false), out Vec3 found));
            Assert.AreEqual(0, (found - vertex).Magnitude, 0, "without beams");

            // The beams come in from metres away and earlier: they are not where the event happened.
            Event withBeams = At(vertex, true);
            bool anyBeam = false;
            for (int i = 0; i < withBeams.Particles.Count; i++) anyBeam |= withBeams.Particles.Status[i] != ParticleStatus.Primary;
            Assert.IsTrue(anyBeam, "the event has its beams");
            Assert.IsTrue(InteractionPoint.TryFind(withBeams, out found));
            Assert.AreEqual(0, (found - vertex).Magnitude, 0, "with beams");

            Assert.IsFalse(InteractionPoint.TryFind(Event.Empty, out _), "an event without particles has none");
        }

        // Where a point of the scene is in a view: across, up and away from the eye.
        private static Vector3 InView(Vector3 point, Vector3 pivot, Quaternion rotation, float distance)
        {
            Vector3 eye = pivot - rotation * Vector3.forward * distance;
            return Quaternion.Inverse(rotation) * (point - eye);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheCentreStaysWhereItIsInTheView(bool aboutAnAxis)
        {
            var centre = new Vector3(0.4f, -0.2f, 1.1f);
            // A view that looks somewhere else altogether: the orbit is about the centre all the same.
            Vector3 pivot = centre + new Vector3(2.0f, 0.7f, -1.3f);
            Quaternion rotation = Quaternion.Euler(20, -35, 0);
            const float distance = 12f;
            Vector3? about = aboutAnAxis ? (Vector3?)new Vector3(0, 0, 1) : null;
            Vector3 before = InView(centre, pivot, rotation, distance);

            float turned = 0;
            for (int drag = 0; drag < 40; drag++)
            {
                OrbitCamera.Orbit(pivot, rotation, new Vector2(7, drag % 3 - 1), centre, about, out Vector3 nextPivot, out Quaternion nextRotation);
                turned += Quaternion.Angle(rotation, nextRotation);
                Assert.AreEqual((pivot - centre).magnitude, (nextPivot - centre).magnitude, 1e-4f, "what is looked at keeps its distance from the centre");
                if (aboutAnAxis)
                    Assert.AreEqual(Vector3.Dot(pivot - centre, about.Value), Vector3.Dot(nextPivot - centre, about.Value), 1e-4f, "and its place along the axis");
                pivot = nextPivot;
                rotation = nextRotation;
            }
            Assert.Greater(turned, 30f, "the view did turn");
            Vector3 after = InView(centre, pivot, rotation, distance);
            Assert.AreEqual(0, (after - before).magnitude, 2e-3f, $"the centre moved in the view: {before} to {after}");
        }
    

        [Test]
        public void ZoomingAnOrthographicViewKeepsItsPivotAtTheDetector()
        {
            // Zoom out over the detector's near side, zoom back in beside it (about a point level with
            // the pivot), a hundred times: the cycle that put Marco's pivot 15 km off.
            Quaternion rotation = Quaternion.Euler(17.5f, 325.75f, 0f);
            Vector3 forward = rotation * Vector3.forward, detector = Vector3.zero;
            Vector3 pivot = new Vector3(0.6f, 0.2f, 0.8f), old = pivot;
            for (int i = 0; i < 100; i++)
            {
                Vector3 surface = detector - forward * 3f + rotation * new Vector3(1f, 0.5f, 0f);
                pivot = DetectorSceneInput.ZoomedPivot(pivot, rotation, true, surface, 1.5f, detector);
                old = surface + (old - surface) * 1.5f;
                // Beside the detector: a fixed place on screen, at the pivot's depth (what ZoomAlong takes there).
                Vector3 across = detector + rotation * new Vector3(6f, -3f, 0f);
                Vector3 beside = across + forward * Vector3.Dot(pivot - across, forward);
                Vector3 besideOld = across + forward * Vector3.Dot(old - across, forward);
                pivot = DetectorSceneInput.ZoomedPivot(pivot, rotation, true, beside, 1f / 1.5f, detector);
                old = besideOld + (old - besideOld) / 1.5f;
            }
            float depth = Vector3.Dot(pivot - detector, forward), oldDepth = Vector3.Dot(old - detector, forward);
            Debug.Log($"RootView zoom test: pivot depth from the detector after 100 cycles {depth:F4} m; scaled in depth as well, {oldDepth:G4} m");
            Assert.AreEqual(0f, depth, 1e-3f, "the pivot stays level with the detector");
            Assert.That(Mathf.Abs(oldDepth), Is.GreaterThan(1000f), "the old way runs away (what this guards against)");

            // Across the view it moves as before, so the point under the pointer stays under it.
            Vector3 point = detector + rotation * new Vector3(2f, 1f, 0f) - forward * 3f;
            Vector3 start = new Vector3(0.6f, 0.2f, 0.8f);
            Vector3 zoomed = DetectorSceneInput.ZoomedPivot(start, rotation, true, point, 0.5f, detector);
            Vector3 acrossBefore = Vector3.ProjectOnPlane(point - start, forward), acrossAfter = Vector3.ProjectOnPlane(point - zoomed, forward);
            Assert.AreEqual(0f, (acrossAfter - acrossBefore * 0.5f).magnitude, 1e-4f, "the point keeps its place on screen");
            // In perspective the pivot still moves toward the point in depth too: that is the dolly.
            Assert.AreEqual(point + (start - point) * 0.5f, DetectorSceneInput.ZoomedPivot(start, rotation, false, point, 0.5f, detector));
        }
    }
}
