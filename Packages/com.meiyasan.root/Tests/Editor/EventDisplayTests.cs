using System.Collections.Generic;
using NUnit.Framework;
using RootView.Physics;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>
    /// From a shot to a line on screen: the gun makes an event to the contract, the style table
    /// decides how each particle looks, and the layer draws what the event and the style say.
    /// </summary>
    public sealed class EventDisplayTests
    {
        private static Shot Pion(double charge, double phiDegrees) => new Shot
        {
            Pdg = charge > 0 ? 211 : -211, Charge = charge, Mass = 0.13957,
            Momentum = Shot.Direction(1.0, System.Math.PI / 2, phiDegrees * System.Math.PI / 180),
        };

        private static StepperOptions Short
        {
            get
            {
                StepperOptions options = StepperOptions.Default;
                options.MaxPathCm = 300;
                return options;
            }
        }

        [Test]
        public void TheGunMakesAnEventToTheContract()
        {
            var gun = new ParticleGun();
            Event heard = null;
            gun.EventReady += e => heard = e;
            var shots = new List<Shot> { Pion(+1, 0), Pion(-1, 90), new Shot { Pdg = 22, Momentum = new Vec3(0, 0, 2) } };
            Event made = gun.Fire(shots, new UniformField(new Vec3(0, 0, 1.7)), Short);

            Assert.That(heard, Is.SameAs(made), "firing hands the event to whoever listens");
            Assert.That(made.Particles.Count, Is.EqualTo(3));
            Assert.That(made.Count(ItemKind.Particle, Stage.Generator), Is.EqualTo(3), "a gun's particles are the generator stage");
            Assert.That(made.TrackPoints.Count, Is.GreaterThan(300));

            // Each particle's points are together, in order along it, and say whose they are.
            int owners = 0, previous = -1;
            double lastPath = -1;
            for (int i = 0; i < made.TrackPoints.Count; i++)
            {
                ItemRef owner = made.TrackPoints.Owner[i];
                Assert.That(owner.Kind, Is.EqualTo(ItemKind.Particle));
                if (owner.Index != previous)
                {
                    Assert.That(owner.Index, Is.EqualTo(previous + 1), "one particle after another, never interleaved");
                    previous = owner.Index;
                    owners++;
                    lastPath = -1;
                }
                Assert.That(made.TrackPoints.PathLength[i], Is.GreaterThan(lastPath));
                lastPath = made.TrackPoints.PathLength[i];
            }
            Assert.That(owners, Is.EqualTo(3));
            Assert.That(made.Particles.HasEndpoint[0] && made.Particles.HasEndpoint[2]);
            Assert.That(made.Particles.Endpoint[2].Z, Is.EqualTo(300).Within(1e-6), "the photon went straight for the whole path");
            Assert.That(made.TimeMax, Is.GreaterThan(made.TimeMin));
        }

        [Test]
        public void TheFirstRuleThatMatchesDecidesTheLook()
        {
            ParticleStyleTable byCharge = ParticleStyleTable.ByCharge();
            Assert.That(byCharge.Resolve(211, +1, Stage.Generator).Name, Is.EqualTo("positive"));
            Assert.That(byCharge.Resolve(11, -1, Stage.Simulation).Name, Is.EqualTo("negative"));
            Assert.That(byCharge.Resolve(22, 0, Stage.Generator).Name, Is.EqualTo("neutral"));

            ParticleStyleTable byParticle = ParticleStyleTable.ByParticle();
            Assert.That(byParticle.Resolve(-211, -1, Stage.Generator).Name, Is.EqualTo("pi-"));
            Assert.That(byParticle.Resolve(3122, 0, Stage.Generator), Is.SameAs(byParticle.Default), "what no rule names gets the default");

            // Order is the rule: a rule put first wins over one that would also match.
            byCharge.Rules.Insert(0, new StyleRule { Name = "reconstructed", OneStage = true, Stage = Stage.Reconstruction });
            Assert.That(byCharge.Resolve(211, +1, Stage.Reconstruction).Name, Is.EqualTo("reconstructed"));
            Assert.That(byCharge.Resolve(211, +1, Stage.Generator).Name, Is.EqualTo("positive"));
        }

        [Test]
        public void LineStylesAreReadFromRootsStrings()
        {
            // Not a ROOT style: a slot of our own, so that what the editor loaded is left alone.
            float[] before = new List<float>(RootLineStyles.Pattern(10)).ToArray();
            try
            {
                RootLineStyles.Set(10, "20 12 4 12");
                Assert.That(RootLineStyles.Pattern(10), Is.EqualTo(new[] { 20f, 12f, 4f, 12f }));
                Assert.That(RootLineStyles.Period(10), Is.EqualTo(48f));
                RootLineStyles.Set(10, "");
                Assert.That(RootLineStyles.Pattern(10), Is.Empty, "an empty string is a solid line");
                Assert.That(RootLineStyles.Period(10), Is.EqualTo(0f));
            }
            finally
            {
                RootLineStyles.Set(10, string.Join(" ", before));
            }
        }

        [Test]
        public void TheLayerDrawsWhatTheEventAndTheStyleSay()
        {
            var kept = new KeptSession();
            var host = new UnityEngine.GameObject("RootView test tracks") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var layer = host.AddComponent<TrackLayer>();
                var gun = new ParticleGun();
                var shots = new List<Shot> { Pion(+1, 0), Pion(-1, 0), new Shot { Pdg = 22, Momentum = new Vec3(1, 1, 0) } };
                EventQueue.Push(gun.Build(shots, new UniformField(new Vec3(0, 0, 1.7)), Short));
                Assert.That(layer.Tracks, Is.EqualTo(3), "a line for each particle");
                Assert.That(layer.Points, Is.EqualTo(EventQueue.Current.TrackPoints.Count));
                Assert.That(layer.WorldBounds.size.magnitude, Is.GreaterThan(1f), "metres of track");

                // A rule that hides is a filter.
                ParticleStyleTable style = ParticleStyleTable.ByCharge();
                style.Rules[2].Visible = false; // neutral
                ParticleStyleTable.Current = style;
                Assert.That(layer.Tracks, Is.EqualTo(2));
                Assert.That(layer.Hidden, Is.EqualTo(1));

                // Coloured by a quantity: each track in the palette's colour for its value, between
                // the event's smallest and largest; the rules still decide what is shown.
                style.Rules[2].Visible = true;
                style.ColourBy = "py";
                ParticleStyleTable.Current = style;
                Assert.That(layer.Tracks, Is.EqualTo(3));
                UnityEngine.Mesh drawn = host.transform.Find("Tracks (generated)").GetComponent<UnityEngine.MeshFilter>().sharedMesh;
                UnityEngine.Color[] colours = drawn.colors;
                // The pions go along x (py = 0), the photon has py = 1: the two ends of the scale.
                UnityEngine.Color low = RootPalette.Sample(0f), high = RootPalette.Sample(1f);
                Assert.That(((UnityEngine.Vector4)colours[0] - (UnityEngine.Vector4)low).magnitude, Is.LessThan(0.02f), "the first pion: the scale's low end");
                Assert.That(((UnityEngine.Vector4)colours[colours.Length - 1] - (UnityEngine.Vector4)high).magnitude, Is.LessThan(0.02f), "the photon: its top");
                style.ColourBy = string.Empty;
                ParticleStyleTable.Current = style;

                // A tail is a fraction of the event's length, and whole tracks have none.
                layer.Tail = 0.25f;
                Assert.That(layer.Tail, Is.EqualTo(0.25f));

                EventQueue.Clear();
                Assert.That(layer.Tracks, Is.EqualTo(0), "no event, nothing drawn");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                kept.Dispose();
            }
        }
    }
}
