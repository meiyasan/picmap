using System;
using NUnit.Framework;
using RootView.Physics;

namespace RootView.Tests
{
    /// <summary>The beams' crossing is the user's: which plane, and whether one beam or both are tilted.</summary>
    public sealed class BeamTests
    {
        private static double AngleBetween(Vec3 a, Vec3 b) => Math.Acos(Math.Max(-1, Math.Min(1, Vec3.Dot(a, b) / (a.Magnitude * b.Magnitude))));

        [Test]
        public void OneBeamTiltedInTheHorizontalPlaneIsTheDefault()
        {
            var beams = new BeamSetup { CrossingMrad = -25 };
            Vec3 toMinusZ = beams.Direction(false), toPlusZ = beams.Direction(true);
            Assert.AreEqual(0, toMinusZ.X, 1e-12);
            Assert.AreEqual(-1, toMinusZ.Z, 1e-12);
            Assert.AreEqual(Math.Sin(-0.025), toPlusZ.X, 1e-12);
            Assert.AreEqual(0, toPlusZ.Y, 1e-12);
            // The crossing angle is between the two beams' lines: 25 mrad.
            Assert.AreEqual(0.025, AngleBetween(toPlusZ, toMinusZ * -1), 1e-12);
        }

        [Test]
        public void BothBeamsTiltedInTheVerticalPlaneCrossAtTheWholeAngle()
        {
            var beams = new BeamSetup { CrossingMrad = 0.59, CrossingVertical = true, CrossingShared = true };
            Vec3 toMinusZ = beams.Direction(false), toPlusZ = beams.Direction(true);
            Assert.AreEqual(0, toMinusZ.X, 1e-12);
            Assert.AreEqual(0, toPlusZ.X, 1e-12);
            // Each by half, the same way across, opposite ways along the axis.
            Assert.AreEqual(Math.Sin(0.295e-3), toMinusZ.Y, 1e-12);
            Assert.AreEqual(Math.Sin(0.295e-3), toPlusZ.Y, 1e-12);
            Assert.AreEqual(-toMinusZ.Z, toPlusZ.Z, 1e-12);
            Assert.AreEqual(0.59e-3, AngleBetween(toPlusZ, toMinusZ * -1), 1e-12);
            Assert.AreEqual(1, toPlusZ.Magnitude, 1e-12);
            Assert.AreEqual(1, toMinusZ.Magnitude, 1e-12);
        }

        [Test]
        public void TheBeamsOfAnEventFollowTheSetup()
        {
            var gun = new ParticleGun { Beams = new BeamSetup { On = true, CrossingMrad = 10, CrossingVertical = true, CrossingShared = true } };
            Event e = gun.Build(new[] { new Shot { Pdg = 211, Charge = 1, Mass = 0.1396, Momentum = new Vec3(1, 0, 0) } }, new UniformField(new Vec3(0, 0, 0)), StepperOptions.Default);
            int found = 0;
            for (int i = 0; i < e.Particles.Count; i++)
            {
                if (e.CollectionName(ItemKind.Particle, i) != ParticleGun.BeamCollection) continue;
                found++;
                Vec3 p = e.Particles.Momentum[i];
                Assert.AreEqual(0, p.X, 1e-9, "a vertical crossing has no x");
                Assert.Greater(p.Y, 0, "both beams tilted the same way across");
            }
            Assert.AreEqual(2, found);
        }

        [Test]
        public void AFilesBeamsAreTheParentlessParticlesThatEndWhereTheEventBegins()
        {
            // What a file holds: two beams from nowhere ending at the collision (z = 3.9 cm, t = 700 ns),
            // a stray beam electron ending elsewhere (as synchrotron-radiation sources do), a decayed
            // particle with a parent, and two final-state particles leaving the collision.
            var vertex = new Vec3(0.1, 0, 3.9);
            var b = new EventBuilder();
            int proton = b.Add(new Particle { Stage = Stage.Generator, Status = ParticleStatus.Unknown, Pdg = 2212, Charge = 1, Mass = 0.938, Momentum = new Vec3(-2.5, 0, 99.97), Endpoint = vertex, HasEndpoint = true, Parent = -1 });
            int electron = b.Add(new Particle { Stage = Stage.Generator, Status = ParticleStatus.Unknown, Pdg = 11, Charge = -1, Mass = 0.000511, Momentum = new Vec3(0, 0, -10), Endpoint = vertex, HasEndpoint = true, Parent = -1 });
            int stray = b.Add(new Particle { Stage = Stage.Generator, Status = ParticleStatus.Unknown, Pdg = 11, Charge = -1, Mass = 0.000511, Momentum = new Vec3(0, 0, -10), Endpoint = new Vec3(0, 0, 575), HasEndpoint = true, Parent = -1 });
            int decayed = b.Add(new Particle { Stage = Stage.Generator, Status = ParticleStatus.Unknown, Pdg = 113, Mass = 0.775, Momentum = new Vec3(1, 0, 1), Vertex = vertex, Endpoint = vertex, HasEndpoint = true, Parent = proton });
            int pion = b.Add(new Particle { Stage = Stage.Generator, Status = ParticleStatus.Primary, Pdg = 211, Charge = 1, Mass = 0.1396, Momentum = new Vec3(1, 0, 1), Vertex = vertex, Time = 700, Endpoint = vertex + new Vec3(50, 0, 50), HasEndpoint = true, Parent = decayed });
            double lead = Paths.BeamLeadCm;
            Event filled;
            try
            {
                Paths.BeamLeadCm = 300;
                filled = Paths.Fill(b.Build(), new UniformField(new Vec3(0, 0, 0)), out int traced);
                Assert.AreEqual(3, traced, "the pion and the two beams");
            }
            finally
            {
                Paths.BeamLeadCm = lead;
            }
            var first = new System.Collections.Generic.Dictionary<int, TrackPoint>();
            var last = new System.Collections.Generic.Dictionary<int, TrackPoint>();
            TrackPointTable t = filled.TrackPoints;
            for (int k = 0; k < t.Count; k++)
            {
                int owner = t.Owner[k].Index;
                var point = new TrackPoint { Position = t.Position[k], Time = t.Time[k] };
                if (!first.ContainsKey(owner)) first[owner] = point;
                last[owner] = point;
            }
            Assert.IsTrue(first.ContainsKey(proton) && first.ContainsKey(electron), "both beams are drawn");
            Assert.IsFalse(first.ContainsKey(stray), "a parentless particle ending elsewhere is not a beam of this collision");
            Assert.IsFalse(first.ContainsKey(decayed), "nor is anything with a parent");
            Assert.IsTrue(Paths.IsBeam(filled, proton) && !Paths.IsBeam(filled, pion));
            // Each arrives at the collision as the event's particles leave it, having come 3 m along its own momentum.
            Assert.AreEqual(0, (last[proton].Position - vertex).Magnitude, 1e-9);
            Assert.AreEqual(700, last[proton].Time, 1e-9);
            Assert.AreEqual(300, (first[proton].Position - vertex).Magnitude, 1e-9);
            Assert.Less(first[proton].Position.Z, vertex.Z, "the proton comes from −z");
            Assert.Greater(first[electron].Position.Z, vertex.Z, "the electron from +z");
            Assert.AreEqual(700 - 300 / LorentzStepper.LightSpeed, first[electron].Time, 1e-4, "at the speed of light, near enough");

            // The beams are the generator's: shown with it, not with the simulation alone.
            var filter = new EventFilter();
            Assert.IsTrue(filter.Passes(filled, new ItemRef(ItemKind.Particle, proton), Stage.Generator), "every stage shown: the beams with the generator");
            filter.PrimariesOnly = true;
            Assert.IsTrue(filter.Passes(filled, new ItemRef(ItemKind.Particle, proton), Stage.Generator), "a beam is not final state, and is not asked to be");
            filter.PrimariesOnly = false;
            filter.ShowOnly(Stage.Simulation);
            Assert.IsFalse(filter.Passes(filled, new ItemRef(ItemKind.Particle, proton), Stage.Generator), "the simulation alone: no beams, they are the generator's");
            filter.ShowOnly(Stage.Generator);
            Assert.IsTrue(filter.Passes(filled, new ItemRef(ItemKind.Particle, proton), Stage.Generator));
        }
    }
}
