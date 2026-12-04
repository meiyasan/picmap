using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RootView.Bridge;
using RootView.EditorTools;
using RootView.Physics;
using Event = RootView.Physics.Event;

namespace RootView.Tests
{
    /// <summary>
    /// Events from podio files (EDM4hep and models built on it), read by the ROOT bridge with ROOT alone, and the
    /// paths drawn for particles that come without steps.
    /// </summary>
    public sealed class PodioTests
    {
        [Test]
        public void APathEndsWhereTheParticleEndsAndANeutralOneIsStraight()
        {
            var field = new UniformField(new Vec3(0, 0, 1.7));
            // Where a 1 GeV/c pion really goes in that field, 60 cm along its path: its end.
            var truth = new List<TrackPoint>();
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 60;
            LorentzStepper.Propagate(new Vec3(0, 0, 0), new Vec3(1, 0, 0.3), 1, 0.13957, 0, field, options, truth);
            Vec3 end = truth[truth.Count - 1].Position;

            var b = new EventBuilder();
            b.Add(new Particle { Stage = Stage.Simulation, Pdg = 211, Charge = 1, Mass = 0.13957, Status = ParticleStatus.Secondary, Momentum = new Vec3(1, 0, 0.3), Endpoint = end, HasEndpoint = true, Parent = -1 });
            b.Add(new Particle { Stage = Stage.Simulation, Pdg = 22, Charge = 0, Status = ParticleStatus.Secondary, Vertex = new Vec3(1, 2, 3), Momentum = new Vec3(0, 0, 2), Endpoint = new Vec3(1, 2, 103), HasEndpoint = true, Parent = -1 });
            b.Add(new Particle { Stage = Stage.Generator, Pdg = 23, Status = ParticleStatus.Intermediate, Momentum = new Vec3(0, 0, 50), Parent = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Energy = 0.1, Particle = 0, Position = end });
            Event e = b.Build();

            Event filled = Paths.Fill(e, field, out int traced);
            Assert.That(traced, Is.EqualTo(2), "the pion and the photon; not the generator's Z, which is not final state");
            Assert.That(filled.Particles.Count, Is.EqualTo(3), "every particle kept");
            Assert.That(filled.Hits.Particle[0], Is.EqualTo(0), "and every hit's particle");
            var pion = new List<Vec3>();
            var photon = new List<Vec3>();
            for (int k = 0; k < filled.TrackPoints.Count; k++)
            {
                ItemRef owner = filled.TrackPoints.Owner[k];
                if (owner.Index == 0) pion.Add(filled.TrackPoints.Position[k]);
                if (owner.Index == 1) photon.Add(filled.TrackPoints.Position[k]);
            }
            Assert.That((pion[pion.Count - 1] - end).Magnitude, Is.LessThan(1e-9), "the charged path ends at the particle's end");
            Assert.That(pion.Count, Is.GreaterThan(5), "and bends on the way");
            Assert.That(photon.Count, Is.EqualTo(2), "the neutral one is a straight line");
            Assert.That((photon[1] - new Vec3(1, 2, 103)).Magnitude, Is.LessThan(1e-12));

            // A recorded end the field alone would not reach (energy lost, scattered): 10 cm off. The
            // path still ends there, without a corner (a straight last piece made one).
            var off = new EventBuilder();
            Vec3 missed = end + new Vec3(0, 10, 0);
            off.Add(new Particle { Stage = Stage.Simulation, Pdg = 211, Charge = 1, Mass = 0.13957, Status = ParticleStatus.Secondary, Momentum = new Vec3(1, 0, 0.3), Endpoint = missed, HasEndpoint = true, Parent = -1 });
            Event bent = Paths.Fill(off.Build(), field, out _);
            var path = new List<Vec3>();
            for (int k = 0; k < bent.TrackPoints.Count; k++) path.Add(bent.TrackPoints.Position[k]);
            Assert.That((path[path.Count - 1] - missed).Magnitude, Is.LessThan(1e-9), "it ends where the particle ended");
            double sharpest = 0;
            for (int k = 1; k + 1 < path.Count; k++)
            {
                Vec3 a = path[k] - path[k - 1], c = path[k + 1] - path[k];
                double cos = (a.X * c.X + a.Y * c.Y + a.Z * c.Z) / (a.Magnitude * c.Magnitude);
                sharpest = System.Math.Max(sharpest, System.Math.Acos(System.Math.Min(1, System.Math.Max(-1, cos))) * 180 / System.Math.PI);
            }
            Assert.That(sharpest, Is.LessThan(15), $"no corner on the way (sharpest turn {sharpest:F1} degrees)");
        }

        // A reconstruction's output kept on this machine for checking (not shipped): its first event as ROOT
        // reads it directly — 54,079 particles; particle 1 a proton with vertex x -0.231462 mm,
        // endpoint z 6982.89 mm, momentum x -2.37924 GeV; the first SiBarrelHits hit at
        // x 268.574 mm, 1.54359e-5 GeV, 791.511 ns.
        private static string Sample
        {
            get
            {
                string podio = Path.Combine(Toolchain.VarDirectory, "data", "podio");
                string[] found = Directory.Exists(podio) ? Directory.GetFiles(podio, "plain.*.root") : new string[0];
                return found.Length > 0 ? found[0] : Path.Combine(podio, "plain.sample.root");
            }
        }

        [Test]
        public void AReconstructionFileIsReadAsRootReadsIt()
        {
            Assume.That(File.Exists(Sample), "the sample reconstruction file is not on this machine");
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge to ROOT is not built");
            string output = Path.Combine(Path.GetTempPath(), "rootview-podio-test.rve");
            try
            {
                BridgeResult held = Toolchain.RunBridge("podio", Sample);
                Assert.That(held.Ok, held.Error);
                Assert.That(held.Json.Value<long>("entries"), Is.EqualTo(20));
                BridgeResult read = Toolchain.RunBridge("podio", Sample, "--first", "0", "--count", "1", "--out", output);
                Assert.That(read.Ok, read.Error);
                Event e = EventIO.Load(output)[0];
                Assert.That(e.Particles.Count, Is.EqualTo(54079));
                Assert.That(e.Particles.Pdg[1], Is.EqualTo(2212));
                Assert.That(e.Particles.Vertex[1].X, Is.EqualTo(-0.0231462).Within(1e-6), "mm become cm");
                Assert.That(e.Particles.Endpoint[1].Z, Is.EqualTo(698.289).Within(1e-3));
                Assert.That(e.Particles.Momentum[1].X, Is.EqualTo(-2.37924).Within(1e-5));
                int si = -1;
                for (int i = 0; i < e.Hits.Count && si < 0; i++) if (e.CollectionName(ItemKind.Hit, i) == "SiBarrelHits") si = i;
                Assert.That(si, Is.GreaterThanOrEqualTo(0), "the silicon barrel's hits are there");
                Assert.That(e.Hits.Position[si].X, Is.EqualTo(26.8574).Within(1e-4));
                Assert.That(e.Hits.Energy[si], Is.EqualTo(1.54359e-5).Within(1e-9));
                Assert.That(e.Hits.Time[si], Is.EqualTo(791.511).Within(1e-3));
                Assert.That(e.Hits.Stage[si], Is.EqualTo(Stage.Simulation));
                Assert.That(e.Hits.Particle[si], Is.GreaterThanOrEqualTo(0), "linked to its particle");
                Assert.That(e.Count(ItemKind.Hit, Stage.Reconstruction), Is.GreaterThan(0), "the reconstructed hits too");
            }
            finally
            {
                if (File.Exists(output)) File.Delete(output);
            }
        }

        // ---- EDM4hep classes as podio lays them out, written by Data~/podio_sample.C with the ROOT in
        // use: once as a TTree, once as an RNTuple. The bridge has no dictionary for any of them.

        private static string SampleDirectory => Path.Combine(Toolchain.VarDirectory, "cache", "podio-sample");
        private static string TreeSample => Path.Combine(SampleDirectory, "podio_sample.ttree.root");
        private static string NTupleSample => Path.Combine(SampleDirectory, "podio_sample.rntuple.root");

        // The helix the sample's track lies on (podio_sample.C): mm, GeV, tesla.
        private const double Bz = 2.0, Pt = 1.0, Phi0 = 0.3, TanL = 0.5, D0 = 0.2, Z0 = 1.0;
        private static readonly double Omega = 0.299792458e-3 * Bz / Pt;

        private static Vec3 HelixCm(double s)
        {
            double x0 = -D0 * System.Math.Sin(Phi0), y0 = D0 * System.Math.Cos(Phi0), phi = Phi0 - Omega * s;
            return new Vec3(x0 + (System.Math.Sin(Phi0) - System.Math.Sin(phi)) / Omega, y0 + (System.Math.Cos(phi) - System.Math.Cos(Phi0)) / Omega, Z0 + s * TanL) * 0.1;
        }

        private static string MakeSamples()
        {
            string macro = Path.Combine(Toolchain.PackageDirectory ?? string.Empty, "Tests", "Editor", "Data~", "podio_sample.C");
            if (!File.Exists(macro)) return "the sample's macro is not in the package";
            if (File.Exists(TreeSample) && File.Exists(NTupleSample) && File.GetLastWriteTimeUtc(TreeSample) >= File.GetLastWriteTimeUtc(macro)) return null;
            Tool root = Toolchain.Get("root");
            if (root == null || !root.Found) return "ROOT is not found";
            string bin = Path.GetDirectoryName(root.Path), work = Path.Combine(SampleDirectory, "build");
            Directory.CreateDirectory(work);
            File.Copy(macro, Path.Combine(work, "podio_sample.C"), true);
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(bin, "root"), WorkingDirectory = work, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            foreach (string a in new[] { "-l", "-b", "-q", $"podio_sample.C+(\"{SampleDirectory}\")" }) start.ArgumentList.Add(a);
            start.Environment["PATH"] = bin + ":" + (System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
            using (var process = System.Diagnostics.Process.Start(start))
            {
                System.Threading.Tasks.Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(180_000)) { process.Kill(); return "ROOT did not write the sample within 3 minutes"; }
                if (!File.Exists(TreeSample) || !File.Exists(NTupleSample)) return "ROOT did not write the sample: " + errors.Result + output.Result;
            }
            return null;
        }

        private static List<Event> ReadAll(string file, out Newtonsoft.Json.Linq.JObject reply, params string[] more)
        {
            string output = Path.Combine(Path.GetTempPath(), "rootview-podio-sample-" + System.Guid.NewGuid().ToString("N") + ".rve");
            try
            {
                var arguments = new List<string> { "podio", file, "--count", "0", "--out", output };
                arguments.AddRange(more);
                BridgeResult read = Toolchain.RunBridge(arguments.ToArray());
                Assert.That(read.Ok, read.Error + "\n" + read.Stderr);
                reply = read.Json;
                return EventIO.Load(output);
            }
            finally
            {
                if (File.Exists(output)) File.Delete(output);
            }
        }

        [Test]
        public void AnEdm4hepTrackIsItsHelixAndItsLinkPointsToItsParticle()
        {
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge to ROOT is not built");
            string why = MakeSamples();
            Assume.That(why, Is.Null, why);
            List<Event> events = ReadAll(TreeSample, out _, "--bz", "2");
            Assert.That(events.Count, Is.EqualTo(2));
            Event e = events[0];
            Assert.That(e.Particles.Count, Is.EqualTo(2));
            Assert.That(e.Particles.Parent[1], Is.EqualTo(0), "the photon's parent, through MCParticles' own relation");
            Assert.That(e.Hits.Count, Is.EqualTo(2));
            Assert.That(e.Hits.Particle[0], Is.EqualTo(0), "a hit's particle, by the collection id podio hashes from the name");
            Assert.That(e.Hits.Particle[1], Is.EqualTo(0));

            Assert.That(e.Tracks.Count, Is.EqualTo(1));
            double p = Pt * System.Math.Sqrt(1 + TanL * TanL);
            Assert.That(e.Tracks.QOverP[0], Is.EqualTo(1 / p).Within(1e-5), "momentum from the curvature and Bz; positive, as the field is along +z and it turns clockwise");
            Assert.That(e.Tracks.D0[0], Is.EqualTo(D0 * 0.1).Within(1e-7));
            Assert.That(e.Tracks.Z0[0], Is.EqualTo(Z0 * 0.1).Within(1e-7));
            int first = e.Tracks.FirstPoint[0], count = e.Tracks.PointCount[0];
            Assert.That(count, Is.GreaterThan(20), "drawn along its helix, not as three states joined");
            // Every point on the helix (the states are floats in the file: a few µm).
            double worst = 0;
            for (int k = first; k < first + count; k++)
            {
                Assert.That(e.TrackPoints.Owner[k], Is.EqualTo(new ItemRef(ItemKind.Track, 0)));
                Vec3 at = e.TrackPoints.Position[k];
                // The transverse arc that gives this point's z, then where the helix is there.
                double s = (at.Z * 10 - Z0) / TanL;
                worst = System.Math.Max(worst, (HelixCm(s) - at).Magnitude);
            }
            Assert.That(worst, Is.LessThan(1e-3), $"on the helix to {worst * 1e4:F1} µm");
            Assert.That((e.TrackPoints.Position[first] - HelixCm(0)).Magnitude, Is.LessThan(1e-4), "from the point of closest approach");
            Assert.That((e.TrackPoints.Position[first + count - 1] - HelixCm(800)).Magnitude, Is.LessThan(1e-3), "to the last state");

            Assert.That(e.Links.Count, Is.EqualTo(1));
            Assert.That(e.Links.From[0], Is.EqualTo(new ItemRef(ItemKind.Particle, 0)), "the truth side first");
            Assert.That(e.Links.To[0], Is.EqualTo(new ItemRef(ItemKind.Track, 0)));
            Assert.That(e.Links.Weight[0], Is.EqualTo(0.75).Within(1e-6));
            Assert.That(TruthLinks.IndicesOf(e, new ItemRef(ItemKind.Particle, 0), ItemKind.Track), Is.EquivalentTo(new[] { 0 }));

            // Without a field the curvature is still drawn; the momentum is not known.
            ReadAll(TreeSample, out Newtonsoft.Json.Linq.JObject reply);
            Assert.That(reply.Value<long>("tracksWithoutField"), Is.EqualTo(1));
        }

        [Test]
        public void AnRNTupleFileIsReadAsTheSameTTreeFile()
        {
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge to ROOT is not built");
            Assume.That(Toolchain.BridgeCapabilities?.Features.Contains("rntuple") ?? false, "this ROOT has no RNTuple");
            string why = MakeSamples();
            Assume.That(why, Is.Null, why);
            List<Event> tree = ReadAll(TreeSample, out Newtonsoft.Json.Linq.JObject treeReply, "--bz", "2");
            List<Event> ntuple = ReadAll(NTupleSample, out Newtonsoft.Json.Linq.JObject ntupleReply, "--bz", "2");
            Assert.That(treeReply.Value<string>("layout"), Is.EqualTo("TTree"));
            Assert.That(ntupleReply.Value<string>("layout"), Is.EqualTo("RNTuple"));
            Assert.That(ntuple.Count, Is.EqualTo(tree.Count));
            for (int n = 0; n < tree.Count; n++)
            {
                Event a = tree[n], b = ntuple[n];
                Assert.That(b.Header.Number, Is.EqualTo(a.Header.Number));
                Assert.That(b.Particles.Count, Is.EqualTo(a.Particles.Count));
                for (int i = 0; i < a.Particles.Count; i++)
                {
                    Assert.That(b.Particles.Pdg[i], Is.EqualTo(a.Particles.Pdg[i]));
                    Assert.That(b.Particles.Parent[i], Is.EqualTo(a.Particles.Parent[i]));
                    Assert.That((b.Particles.Momentum[i] - a.Particles.Momentum[i]).Magnitude, Is.EqualTo(0));
                }
                Assert.That(b.Hits.Count, Is.EqualTo(a.Hits.Count));
                for (int i = 0; i < a.Hits.Count; i++)
                {
                    Assert.That(b.Hits.Particle[i], Is.EqualTo(a.Hits.Particle[i]));
                    Assert.That(b.Hits.CellId[i], Is.EqualTo(a.Hits.CellId[i]));
                    Assert.That((b.Hits.Position[i] - a.Hits.Position[i]).Magnitude, Is.EqualTo(0));
                }
                Assert.That(b.TrackPoints.Count, Is.EqualTo(a.TrackPoints.Count));
                for (int i = 0; i < a.TrackPoints.Count; i++)
                    Assert.That((b.TrackPoints.Position[i] - a.TrackPoints.Position[i]).Magnitude, Is.EqualTo(0));
                Assert.That(b.Links.Count, Is.EqualTo(a.Links.Count));
            }
        }

        [Test]
        public void ASelectionKeepsTheEventsRDataFrameKeeps()
        {
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge to ROOT is not built");
            Assume.That(Toolchain.BridgeCapabilities?.Features.Contains("dataframe") ?? false, "this ROOT has no RDataFrame");
            string why = MakeSamples();
            Assume.That(why, Is.Null, why);
            var files = new List<string> { TreeSample };
            if (Toolchain.BridgeCapabilities.Features.Contains("rntuple")) files.Add(NTupleSample);
            foreach (string file in files)
            {
                BridgeResult counted = Toolchain.RunBridge("podio", file, "--where", "MCParticles.PDG.size() == 3");
                Assert.That(counted.Ok, counted.Error);
                Assert.That(counted.Json.Value<long>("selected"), Is.EqualTo(1));
                Assert.That((long)counted.Json["selection"][0], Is.EqualTo(1), "the event with three particles");
                List<Event> read = ReadAll(file, out Newtonsoft.Json.Linq.JObject reply, "--where", "SiTracks.chi2.size() > 0 && Sum(MCParticles.charge) == 1");
                Assert.That(read.Count, Is.EqualTo(1));
                Assert.That(read[0].Header.Entry, Is.EqualTo(0), "the event with a track");
                Assert.That(read[0].Tracks.Count, Is.EqualTo(1));
            }
            BridgeResult wrong = Toolchain.RunBridge("podio", TreeSample, "--where", "NoSuchCollection.x > 0");
            Assert.That(wrong.Ok, Is.False, "a selection ROOT cannot apply is said so, not read as 'everything'");
        }

        [Test]
        public void AnExperimentsOwnTypeIsReadAsTheTypesFileSays()
        {
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge to ROOT is not built");
            string why = MakeSamples();
            Assume.That(why, Is.Null, why);
            // Nothing knows myexp::WireHitData: the file says so, and the hit is left alone.
            BridgeResult held = Toolchain.RunBridge("podio", TreeSample);
            Assert.That(held.Ok, held.Error);
            Assert.That(held.Json["unknownTypes"].Values<string>(), Is.EquivalentTo(new[] { "myexp::WireHitData" }));
            Assert.That(held.Json["typesFiles"].Values<string>().Count(), Is.EqualTo(1), "the table installed beside the bridge");
            Assert.That(ReadAll(TreeSample, out _)[0].Hits.Count, Is.EqualTo(2));

            // A types file says it has a simulated tracker hit's fields: read as one, its particle resolved.
            string types = Path.Combine(Path.GetTempPath(), "rootview-podio-types-test.json");
            try
            {
                File.WriteAllText(types, "{ \"types\": { \"myexp::WireHitData\": \"simTrackerHits\" } }");
                BridgeResult again = Toolchain.RunBridge("podio", TreeSample, "--types", types);
                Assert.That(again.Ok, again.Error);
                Assert.That(again.Json["unknownTypes"].Values<string>(), Is.Empty);
                Event e = ReadAll(TreeSample, out _, "--types", types)[0];
                Assert.That(e.Hits.Count, Is.EqualTo(3));
                int wire = -1;
                for (int i = 0; i < e.Hits.Count; i++) if (e.CollectionName(ItemKind.Hit, i) == "WireHits") wire = i;
                Assert.That(wire, Is.GreaterThanOrEqualTo(0));
                Assert.That(e.Hits.CellId[wire], Is.EqualTo(99UL));
                Assert.That(e.Hits.Energy[wire], Is.EqualTo(2e-4).Within(1e-10));
                Assert.That(e.Hits.Particle[wire], Is.EqualTo(1), "the photon, by the hashed collection id");
                Assert.That(e.Hits.Stage[wire], Is.EqualTo(Stage.Simulation));
                // A file that cannot be read is said so, and does not stop the reading.
                BridgeResult missing = Toolchain.RunBridge("podio", TreeSample, "--types", types + ".missing");
                Assert.That(missing.Ok);
                Assert.That(missing.Json["typesNotRead"].Values<string>().Count(), Is.EqualTo(1));
            }
            finally
            {
                if (File.Exists(types)) File.Delete(types);
            }
        }

        [Test]
        public void ATrackFromItsVertexIsFollowedToItsLastHit()
        {
            // A reconstructed track as such a model has it: one point and the fit's momentum; hits along the true path and one beyond its end.
            var tesla = new Vec3(0, 0, -1.7);
            var field = new UniformField(tesla);
            var momentum = new Vec3(0.8, 0.3, 0.4);
            Vec3 Truth(double s) => LorentzStepper.HelixAt(new Vec3(0, 0, 0), momentum, -1, tesla, s);
            var b = new EventBuilder();
            b.Add(new TrackPoint { Stage = Stage.Reconstruction, Position = new Vec3(0, 0, 0), Momentum = momentum, HasMomentum = true, Owner = new ItemRef(ItemKind.Track, 0) });
            b.Add(new Track { Stage = Stage.Reconstruction, QOverP = -1 / momentum.Magnitude, FirstPoint = 0, PointCount = 1 });
            Vec3 lastOnIt = default;
            foreach (double s in new[] { 10.0, 30.0, 60.0, 90.0 })
            {
                Vec3 at = Truth(s) + new Vec3(0.3, 0, 0); // a few mm off, as a measurement is
                b.Add(new Hit { Stage = Stage.Reconstruction, Position = at, Particle = -1 });
                lastOnIt = at;
            }
            b.Add(new Hit { Stage = Stage.Reconstruction, Position = new Vec3(300, 0, 0), Particle = -1 }); // a calorimeter hit elsewhere
            Event filled = Paths.Fill(b.Build(), field, out int traced, out int onHits);
            Assert.That(traced, Is.EqualTo(1));
            Assert.That(onHits, Is.EqualTo(1));
            Assert.That(filled.Tracks.PointCount[0], Is.GreaterThan(50));
            int first = filled.Tracks.FirstPoint[0], last = first + filled.Tracks.PointCount[0] - 1;
            Assert.That(filled.TrackPoints.Owner[first], Is.EqualTo(new ItemRef(ItemKind.Track, 0)));
            Assert.That((filled.TrackPoints.Position[last] - lastOnIt).Magnitude, Is.LessThan(Paths.OnTheWayCm + 0.01), "it ends at its last hit");
            Assert.That(filled.TrackPoints.PathLength[last], Is.EqualTo(90).Within(1.5), "not before, and not on toward the hit that is not its own");
            for (int k = first; k <= last; k++)
                Assert.That((filled.TrackPoints.Position[k] - Truth(filled.TrackPoints.PathLength[k])).Magnitude, Is.LessThan(0.01),
                    "along the path the field gives it");
        }
    }
}
