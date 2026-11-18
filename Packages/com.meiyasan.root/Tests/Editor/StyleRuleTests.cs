using NUnit.Framework;
using RootView.Physics;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>
    /// The particle style's rules: the first that matches draws a particle, by its code, charge and
    /// stage, and — with the particle itself at hand — by where it comes from and how fast it goes; a
    /// table copies and travels as JSON (and in an asset) unchanged.
    /// </summary>
    public sealed class StyleRuleTests
    {
        // Three particles: a 5 GeV primary π+, a 0.3 GeV secondary e− made by it, a 20 GeV primary photon.
        private static Physics.Event ThreeParticles()
        {
            var b = new EventBuilder();
            b.Add(new Particle { Stage = Stage.Generator, Pdg = 211, Charge = 1, Momentum = new Vec3(0, 0, 5), Parent = -1 });
            b.Add(new Particle { Stage = Stage.Simulation, Pdg = 11, Charge = -1, Momentum = new Vec3(0.3, 0, 0), Parent = 0 });
            b.Add(new Particle { Stage = Stage.Generator, Pdg = 22, Charge = 0, Momentum = new Vec3(0, 20, 0), Parent = -1 });
            return b.Build();
        }

        [Test]
        public void TheFirstRuleThatMatchesAParticleDrawsIt()
        {
            Physics.Event e = ThreeParticles();
            var table = new ParticleStyleTable();
            var secondaries = new StyleRule { Name = "secondaries", Origin = ParticleOrigin.Secondary, Colour = Color.red };
            var fast = new StyleRule { Name = "fast", MinP = 10, Colour = Color.green };
            var charged = new StyleRule { Name = "charged pions", Pdg = 211, Colour = Color.blue };
            table.Rules.Add(secondaries);
            table.Rules.Add(fast);
            table.Rules.Add(charged);
            Assert.AreSame(charged, table.Resolve(e, 0), "the primary π+ (5 GeV): not a secondary, not fast, a pion");
            Assert.AreSame(secondaries, table.Resolve(e, 1), "the electron made by the pion");
            Assert.AreSame(fast, table.Resolve(e, 2), "the 20 GeV photon");
            table.Rules.Reverse();
            Assert.AreSame(charged, table.Resolve(e, 0), "order matters only where two match");
            var slowPion = new StyleRule { Name = "slow", MaxP = 1, Colour = Color.yellow };
            table.Rules.Insert(0, slowPion);
            Assert.AreSame(slowPion, table.Resolve(e, 1), "0.3 GeV is below 1");
            Assert.AreNotSame(slowPion, table.Resolve(e, 0), "5 GeV is not");
        }

        [Test]
        public void WithoutTheParticleARuleThatAsksForItDoesNotMatch()
        {
            var table = new ParticleStyleTable();
            table.Rules.Add(new StyleRule { Name = "primaries", Origin = ParticleOrigin.Primary, Colour = Color.red });
            table.Rules.Add(new StyleRule { Name = "positive", Charge = ChargeSign.Positive, Colour = Color.blue });
            // a reconstructed track has a charge but no particle: the origin rule cannot say, and is passed over
            Assert.AreEqual("positive", table.Resolve(0, 1, Stage.Reconstruction).Name);
            Assert.AreSame(table.Default, table.Resolve(0, -1, Stage.Reconstruction));
        }

        [Test]
        public void ATableCopiesAndTravelsAsJsonUnchanged()
        {
            ParticleStyleTable table = ParticleStyleTable.ByParticle();
            table.Rules[0].Origin = ParticleOrigin.Primary;
            table.Rules[0].MinP = 0.5;
            table.Rules[0].MaxP = 7;
            table.StepMarkers = true;
            ParticleStyleTable copy = table.Copy();
            Assert.AreNotSame(table.Rules[0], copy.Rules[0], "a copy, not the same rules");
            Assert.AreEqual(JsonUtility.ToJson(table), JsonUtility.ToJson(copy));
            copy.Rules[0].Colour = Color.black;
            Assert.AreNotEqual(Color.black, table.Rules[0].Colour, "changing the copy leaves the table");
            ParticleStyleTable read = JsonUtility.FromJson<ParticleStyleTable>(JsonUtility.ToJson(table, true));
            Assert.AreEqual(table.Rules.Count, read.Rules.Count);
            Assert.AreEqual(ParticleOrigin.Primary, read.Rules[0].Origin);
            Assert.AreEqual(7, read.Rules[0].MaxP);
            var asset = ScriptableObject.CreateInstance<ParticleStyleAsset>();
            try
            {
                asset.Table = table.Copy();
                Assert.AreEqual(JsonUtility.ToJson(table), JsonUtility.ToJson(asset.Table.Copy()), "into an asset and back");
            }
            finally { Object.DestroyImmediate(asset); }
        }
    }
}
