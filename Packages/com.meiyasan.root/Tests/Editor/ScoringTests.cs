using System;
using System.Collections.Generic;
using NUnit.Framework;
using RootView.Physics;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>
    /// Hits from the particle gun: surfaces that record where followed particles cross them, and
    /// the layer that draws the hits as the clock reaches them.
    /// </summary>
    public sealed class ScoringTests
    {
        private static StepperOptions Path(double cm)
        {
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = cm;
            return options;
        }

        [Test]
        public void AStraightParticleHitsEachSurfaceWhereAndWhenItCrossesIt()
        {
            var gun = new ParticleGun();
            gun.Surfaces.Add(ScoringSurface.Cylinder("inner", 10, 50));
            gun.Surfaces.Add(ScoringSurface.Cylinder("outer", 25, 50));
            gun.Surfaces.Add(ScoringSurface.Cylinder("short", 40, 5, 30)); // around z = 30: missed
            gun.Surfaces.Add(ScoringSurface.Disk("disk", 20, 30, 5));
            gun.Surfaces.Add(new ScoringSurface { Name = "off", Radius = 15, On = false });
            // A photon along x, and one going forward at 45 degrees in the x-z plane.
            Event made = gun.Build(new List<Shot>
            {
                new Shot { Pdg = 22, Momentum = new Vec3(2, 0, 0) },
                new Shot { Pdg = 22, Momentum = new Vec3(1, 0, 1), Time = 3 },
            }, NoField.Instance, Path(80));

            // First photon: the two long cylinders. Second: inner (x = 10, z = 10), the disk (z = 20, r = 20), outer (x = 25, z = 25).
            Assert.That(made.Hits.Count, Is.EqualTo(5));
            Assert.That(made.CollectionName(ItemKind.Hit, 0), Is.EqualTo("inner"));
            Assert.That(made.Hits.Position[0].X, Is.EqualTo(10).Within(1e-9));
            Assert.That(made.Hits.Time[0], Is.EqualTo(10 / LorentzStepper.LightSpeed).Within(1e-9), "at the speed of light");
            Assert.That(made.CollectionName(ItemKind.Hit, 1), Is.EqualTo("outer"));
            Assert.That(made.Hits.Time[1], Is.EqualTo(25 / LorentzStepper.LightSpeed).Within(1e-9));
            Assert.That(made.Hits.Particle[1], Is.EqualTo(0));

            Assert.That(made.CollectionName(ItemKind.Hit, 2), Is.EqualTo("inner"));
            Assert.That(made.CollectionName(ItemKind.Hit, 3), Is.EqualTo("disk"));
            Assert.That(made.CollectionName(ItemKind.Hit, 4), Is.EqualTo("outer"));
            Assert.That(made.Hits.Position[3].Z, Is.EqualTo(20).Within(1e-9));
            Assert.That(made.Hits.Position[3].Perp, Is.EqualTo(20).Within(1e-9));
            Assert.That(made.Hits.Time[3], Is.EqualTo(3 + 20 * Math.Sqrt(2) / LorentzStepper.LightSpeed).Within(1e-9), "its own start time and the path to there");
            Assert.That(made.Hits.Particle[3], Is.EqualTo(1));
            for (int i = 0; i < made.Hits.Count; i++)
            {
                Assert.That(made.Hits.Stage[i], Is.EqualTo(Stage.Simulation), "a hit is what a detector scored");
                Assert.That(made.Hits.Energy[i], Is.EqualTo(0), "nothing was deposited: there is no material");
            }
        }

        [Test]
        public void ATrackInAFieldHitsALayerWhereItsCircleMeetsIt()
        {
            // 1 GeV/c across 1.7 T: a circle of radius R through the origin. It reaches a distance r
            // from the axis after an arc of 2 R asin(r / 2R), and comes back to it on the way round.
            double radius = LorentzStepper.Radius(1.0, 1.7, 1);
            var gun = new ParticleGun();
            gun.Surfaces.Add(ScoringSurface.Cylinder("layer", 70, 200));
            gun.Surfaces.Add(ScoringSurface.Cylinder("beyond the circle", 2 * radius + 1, 200));
            const double mass = 0.13957;
            var shot = new Shot { Pdg = 211, Charge = 1, Mass = mass, Momentum = new Vec3(1, 0, 0) };
            Event made = gun.Build(new List<Shot> { shot }, new UniformField(new Vec3(0, 0, 1.7)), Path(2 * Math.PI * radius * 0.999));

            Assert.That(made.Hits.Count, Is.EqualTo(2), "out through the layer and back in; never as far as the circle's diameter");
            double arc = 2 * radius * Math.Asin(70 / (2 * radius));
            double speed = 1.0 / Math.Sqrt(1 + mass * mass) * LorentzStepper.LightSpeed;
            Assert.That(made.Hits.Position[0].Perp, Is.EqualTo(70).Within(1e-9));
            // A hit is put on the straight piece between two points of the track, 2 cm apart: within
            // that piece's sagitta (25 µm here) of the true crossing, which is 1e-4 ns of flight.
            Assert.That(made.Hits.Time[0], Is.EqualTo(arc / speed).Within(1e-4), "the arc to there, at the pion's speed");
            Assert.That(made.Hits.Time[1], Is.EqualTo((2 * Math.PI * radius - arc) / speed).Within(1e-4));
            // q > 0 in a field along +z turns toward -y.
            Assert.That(made.Hits.Position[0].Y, Is.LessThan(0));
            Assert.That(made.Hits.Position[0].Y, Is.EqualTo(-70 * 70 / (2 * radius)).Within(3e-3), "y = -r^2 / 2R on a circle through the origin");
        }

        [Test]
        public void TheHitLayerShowsHitsAsTheClockReachesThemAndAsksTheFilter()
        {
            var host = new UnityEngine.GameObject("RootView test hits") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var kept = new KeptSession();
            try
            {
                var gun = new ParticleGun { Surfaces = ScoringSurface.Example() };
                Event made = gun.Build(new List<Shot>
                {
                    new Shot { Pdg = 211, Charge = 1, Mass = 0.13957, Momentum = Shot.Direction(2, Math.PI / 2, 0) },
                    new Shot { Pdg = -211, Charge = -1, Mass = 0.13957, Momentum = Shot.Direction(2, Math.PI / 2, 2) },
                    new Shot { Pdg = 22, Momentum = Shot.Direction(1, 0.45, -1) },
                }, new UniformField(new Vec3(0, 0, 1.7)), Path(160));
                // Across the beam: the four barrel layers each. Forward at 0.45 rad: barrel 1, 2 and 3, then the first disk
                // (the fourth barrel layer and the second disk are passed beyond their ends).
                Assert.That(made.Hits.Count, Is.EqualTo(12));

                var layer = host.AddComponent<HitLayer>();
                EventQueue.Push(made);
                Assert.That(layer.Hits, Is.EqualTo(12));
                Assert.That(layer.Reached, Is.EqualTo(0), "the clock is at the event's beginning");
                EventQueue.SetClock(made.TimeMax);
                Assert.That(layer.Reached, Is.EqualTo(12));
                // Between the second and third barrel layers for the particles across the beam.
                EventQueue.SetClock(35 / LorentzStepper.LightSpeed);
                Assert.That(layer.Reached, Is.EqualTo(2 + 2 + 1), "35 cm of light's travel: barrel 1 and 2 for each pion, barrel 1 for the photon (23 cm of path; its next is at 57)");
                EventQueue.SetClock(made.TimeMin);
                Assert.That(layer.Reached, Is.EqualTo(0), "scrubbed back");
                layer.AllHits = true;
                Assert.That(layer.Reached, Is.EqualTo(12));

                // A particle picked out (in the event browser): nothing is added or left out by that.
                EventSelection.Particle = 1;
                Assert.That(layer.Hits, Is.EqualTo(12));
                EventSelection.Particle = -1;

                EventFilter.Current = new EventFilter { Neutral = false };
                Assert.That(layer.Hits, Is.EqualTo(8), "the photon's hits go with the photon");
                Assert.That(layer.Filtered, Is.EqualTo(4));
                EventFilter.Current = new EventFilter { Selection = "phi > 1" };
                Assert.That(layer.Hits, Is.EqualTo(4), "only the pion at azimuth 2");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                kept.Dispose();
            }
        }
    }
}
