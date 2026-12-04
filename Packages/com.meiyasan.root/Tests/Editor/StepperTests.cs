using System;
using System.Collections.Generic;
using NUnit.Framework;
using RootView.Physics;

namespace RootView.Tests
{
    /// <summary>
    /// The stepper against what is known exactly: a charged particle in a uniform field moves on a
    /// helix, whose radius, sense and pitch can be written down.
    /// </summary>
    public sealed class StepperTests
    {
        private static List<TrackPoint> Follow(Vec3 start, Vec3 momentum, double charge, double mass, IField field, StepperOptions options, out StepperEnd end)
        {
            var points = new List<TrackPoint>();
            end = LorentzStepper.Propagate(start, momentum, charge, mass, 0, field, options, points, new ItemRef(ItemKind.Particle, 0));
            return points;
        }

        [Test]
        public void OneGevAcrossTheMarcoFieldCurvesAtOnePointNineSixTwoMetres()
        {
            // The number in the plan: R = p / (0.2998 B) = 1 / (0.299792458 x 1.7) m.
            Assert.That(LorentzStepper.Radius(1.0, 1.7), Is.EqualTo(196.2142).Within(1e-3)); // 1.962 m

            var field = new UniformField(new Vec3(0, 0, 1.7));
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 2 * Math.PI * LorentzStepper.Radius(1.0, 1.7) * 3; // three turns
            List<TrackPoint> points = Follow(Vec3.Zero, new Vec3(1, 0, 0), +1, 0.13957, field, options, out StepperEnd end);
            Assert.That(end, Is.EqualTo(StepperEnd.PathLength));
            Assert.That(points.Count, Is.GreaterThan(500));

            // A positive charge moving along +x in a field along +z turns toward -y: the circle's
            // centre is at (0, -R).
            double radius = LorentzStepper.Radius(1.0, 1.7);
            var centre = new Vec3(0, -radius, 0);
            double worstRadius = 0, worstHelix = 0;
            foreach (TrackPoint point in points)
            {
                worstRadius = Math.Max(worstRadius, Math.Abs((point.Position - centre).Magnitude - radius));
                Vec3 exact = LorentzStepper.HelixAt(Vec3.Zero, new Vec3(1, 0, 0), +1, new Vec3(0, 0, 1.7), point.PathLength);
                worstHelix = Math.Max(worstHelix, (point.Position - exact).Magnitude);
            }
            TestContext.WriteLine($"three turns, {points.Count} points: off the circle by at most {worstRadius * 1e4:F4} um, off the exact helix by at most {worstHelix * 1e4:F4} um");
            Assert.That(worstRadius, Is.LessThan(1e-4), "within a micrometre of the circle of radius 196.21 cm");
            Assert.That(worstHelix, Is.LessThan(1e-3), "within ten micrometres of the exact position after three turns (37 m of path)");
        }

        [Test]
        public void APositiveChargeTurnsTheWayTheForceSays()
        {
            var field = new UniformField(new Vec3(0, 0, 1.7));
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 50;
            List<TrackPoint> plus = Follow(Vec3.Zero, new Vec3(1, 0, 0), +1, 0.938, field, options, out _);
            List<TrackPoint> minus = Follow(Vec3.Zero, new Vec3(1, 0, 0), -1, 0.000511, field, options, out _);
            // F = q v x B: x cross z = -y.
            Assert.That(plus[plus.Count - 1].Position.Y, Is.LessThan(-1), "positive: toward -y");
            Assert.That(minus[minus.Count - 1].Position.Y, Is.GreaterThan(1), "negative: toward +y");
            Assert.That(plus[plus.Count - 1].Position.Y, Is.EqualTo(-minus[minus.Count - 1].Position.Y).Within(1e-9), "and by the same amount: mass does not bend a track");
        }

        [Test]
        public void TheFieldDoesNoWorkAndTimeIsPathOverSpeed()
        {
            var field = new UniformField(new Vec3(0.3, -0.2, 1.7));
            var momentum = new Vec3(0.4, 0.25, 0.9);
            double mass = 0.938272;
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 3000;
            List<TrackPoint> points = Follow(new Vec3(3, -2, 10), momentum, +1, mass, field, options, out _);
            double p = momentum.Magnitude;
            double speed = p / Math.Sqrt(p * p + mass * mass) * LorentzStepper.LightSpeed;
            double worstMomentum = 0, worstTime = 0, worstHelix = 0;
            foreach (TrackPoint point in points)
            {
                worstMomentum = Math.Max(worstMomentum, Math.Abs(point.Momentum.Magnitude - p));
                worstTime = Math.Max(worstTime, Math.Abs(point.Time - point.PathLength / speed));
                Vec3 exact = LorentzStepper.HelixAt(new Vec3(3, -2, 10), momentum, +1, new Vec3(0.3, -0.2, 1.7), point.PathLength);
                worstHelix = Math.Max(worstHelix, (point.Position - exact).Magnitude);
            }
            Assert.That(worstMomentum, Is.LessThan(1e-12), "|p| is constant");
            Assert.That(worstTime, Is.LessThan(1e-9), "t = s / (beta c)");
            Assert.That(worstHelix, Is.LessThan(1e-3), "a tilted field and a momentum with a part along it: still the exact helix, to ten micrometres over 30 m");
        }

        [Test]
        public void NeutralParticlesAndFieldFreeRegionsAreStraight()
        {
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 400;
            var direction = new Vec3(0.6, 0, 0.8);
            List<TrackPoint> photon = Follow(Vec3.Zero, direction * 2.0, 0, 0, new UniformField(new Vec3(0, 0, 1.7)), options, out _);
            foreach (TrackPoint point in photon)
                Assert.That((point.Position - direction * point.PathLength).Magnitude, Is.LessThan(1e-9));
            Assert.That(photon[photon.Count - 1].Time, Is.EqualTo(400 / LorentzStepper.LightSpeed).Within(1e-9), "a photon covers 400 cm in 13.3 ns");

            // A solenoid of 100 cm radius: bent inside, straight after leaving.
            var solenoid = new UniformField(new Vec3(0, 0, 1.7), 100, 200);
            options.MaxPathCm = 600;
            List<TrackPoint> pion = Follow(Vec3.Zero, new Vec3(1.5, 0, 0.2), +1, 0.13957, solenoid, options, out _);
            TrackPoint last = pion[pion.Count - 1], before = pion[pion.Count - 20];
            Assert.That(last.Position.Perp, Is.GreaterThan(150), "it got out");
            Vec3 a = last.Momentum / last.Momentum.Magnitude, b = before.Momentum / before.Momentum.Magnitude;
            Assert.That((a - b).Magnitude, Is.LessThan(1e-12), "and its direction no longer changes");
            Assert.That(Math.Abs(a.Y), Is.GreaterThan(0.05), "having been turned on the way");
        }

        [Test]
        public void FollowingStopsAtTheBoundsAndAtTheStepLimit()
        {
            StepperOptions options = StepperOptions.Default.Within(new Vec3(-50, -50, -50), new Vec3(50, 50, 50));
            List<TrackPoint> points = Follow(Vec3.Zero, new Vec3(0, 0, 5), -1, 0.000511, NoField.Instance, options, out StepperEnd end);
            Assert.That(end, Is.EqualTo(StepperEnd.LeftBounds));
            Assert.That(points[points.Count - 1].Position.Z, Is.GreaterThan(50).And.LessThan(50 + options.StepCm + 1e-9));

            options = StepperOptions.Default;
            options.MaxSteps = 10;
            Follow(Vec3.Zero, new Vec3(0, 0, 5), -1, 0.000511, NoField.Instance, options, out end);
            Assert.That(end, Is.EqualTo(StepperEnd.StepLimit));

            Follow(Vec3.Zero, Vec3.Zero, +1, 0.938, NoField.Instance, StepperOptions.Default, out end);
            Assert.That(end, Is.EqualTo(StepperEnd.AtRest), "a particle with no momentum goes nowhere, and says so");
        }

        private static readonly object[] RootCases =
        {
            // name, momentum (GeV/c), charge, uniform field (tesla; null: the sample solenoid map)
            new object[] { "1 GeV/c across 1.7 T", new Vec3(1, 0, 0), 1, new Vec3(0, 0, 1.7) },
            new object[] { "a negative particle with momentum along the field too", new Vec3(0.4, -0.3, 0.5), -1, new Vec3(0, 0, 1.7) },
            new object[] { "a field that is not along z", new Vec3(0.2, 0.9, 0.3), 1, new Vec3(0.4, -0.2, -1.5) },
            new object[] { "a solenoid map: 1 GeV/c across the beam", new Vec3(1, 0, 0), 1, null },
            new object[] { "a solenoid map: 0.5 GeV/c forward, negative", new Vec3(0.2, 0.25, 0.38), -1, null },
            new object[] { "a solenoid map: 3 GeV/c backward", new Vec3(-1.2, 0.9, -2.6), 1, null },
        };

        /// <summary>
        /// The stepper against ROOT's own track propagator (REveTrackPropagator, the one ROOT's event
        /// display draws tracks with), run by the bridge on the same particle in the same field —
        /// uniform, and a detector's solenoid map, which ROOT reads from the same file with its own code.
        /// Every point ROOT went through must lie on the path found here.
        /// </summary>
        [TestCaseSource(nameof(RootCases))]
        public void TheStepperAgreesWithRootsOwnPropagator(string name, Vec3 momentum, int charge, Vec3? uniform)
        {
            RootView.EditorTools.Toolchain.Refresh();
            Assume.That(RootView.EditorTools.Toolchain.BridgeIsBuilt, "the bridge has not been built");
            Assume.That(RootView.EditorTools.Toolchain.BridgeCapabilities.Has("propagateEve"), "this ROOT has no ROOTEve library, or the bridge was built before it was used: rebuild it");
            var number = System.Globalization.CultureInfo.InvariantCulture;
            string V(Vec3 v) => string.Format(number, "{0:R},{1:R},{2:R}", v.X, v.Y, v.Z);

            IField field;
            var arguments = new List<string> { "propagate", "--p", V(momentum), "--charge", charge.ToString(number), "--max-r", "250", "--max-z", "350", "--max-step", "1", "--max-orbs", "1.5" };
            if (uniform.HasValue)
            {
                field = new UniformField(uniform.Value);
                arguments.Add("--field");
                arguments.Add(V(uniform.Value));
            }
            else
            {
                string fields = System.IO.Path.Combine(RootView.EditorTools.Toolchain.VarDirectory, "data", "fields");
                string[] found = System.IO.Directory.Exists(fields) ? System.IO.Directory.GetFiles(fields, "MARCO*BMap.txt") : new string[0];
                Assume.That(found.Length > 0, "the sample solenoid field map is not in var/data/fields on this machine");
                field = FieldMapReader.Read(found[0], out _, out _);
                arguments.Add("--map");
                arguments.Add(found[0]);
            }
            RootView.Bridge.BridgeResult result = RootView.EditorTools.Toolchain.RunBridge(arguments.ToArray());
            Assert.That(result.Ok, result.Error + "\n" + result.Stderr);
            var root = new List<Vec3>();
            foreach (Newtonsoft.Json.Linq.JToken point in (Newtonsoft.Json.Linq.JArray)result.Json["points"])
                root.Add(new Vec3((double)point[0], (double)point[1], (double)point[2]));
            Assert.That(root.Count, Is.GreaterThan(20), "ROOT followed the particle");

            // Followed here with short steps, so that the chords between points are the path to a fraction of a micron.
            StepperOptions options = StepperOptions.Default;
            options.StepCm = 0.2;
            options.MaxTurnPerStep = 0.002;
            options.MaxSteps = 2000000;
            double rootLength = 0;
            for (int i = 1; i < root.Count; i++) rootLength += (root[i] - root[i - 1]).Magnitude;
            options.MaxPathCm = rootLength + 5;
            var ours = new List<TrackPoint>();
            LorentzStepper.Propagate(Vec3.Zero, momentum, charge, 0.13957, 0, field, options, ours);

            // Each of ROOT's points against the nearest piece of this path. Both go forward, so the
            // search for the next point starts where the last one was found.
            double worst = 0, sum = 0;
            int at = 0;
            foreach (Vec3 point in root)
            {
                double best = double.MaxValue;
                int bestAt = at;
                for (int k = at; k + 1 < ours.Count && k < at + 4000; k++)
                {
                    Vec3 a = ours[k].Position, b = ours[k + 1].Position, ab = b - a;
                    double along = Math.Max(0, Math.Min(1, Vec3.Dot(point - a, ab) / ab.SqrMagnitude));
                    double distance = (point - (a + ab * along)).Magnitude;
                    if (distance < best)
                    {
                        best = distance;
                        bestAt = k;
                    }
                }
                at = bestAt;
                worst = Math.Max(worst, best);
                sum += best;
            }
            UnityEngine.Debug.Log($"RootView stepper test — {name}: {root.Count} points from ROOT over {rootLength / 100:F2} m of path; " +
                                  $"farthest from the path found here {worst * 1e4:F2} µm, mean {sum / root.Count * 1e4:F3} µm");
            Assert.That(worst, Is.LessThan(uniform.HasValue ? 5e-4 : 20e-4), "cm");
        }
    }
}
