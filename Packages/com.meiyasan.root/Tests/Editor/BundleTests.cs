using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RootView.Bridge;
using RootView.EditorTools;
using RootView.Geometry;

namespace RootView.Tests
{
    /// <summary>
    /// The geometry bundle, written by the bridge and read back here: what ROOT counted must be
    /// what Unity reads, and the triangles must enclose the volumes they are supposed to.
    /// </summary>
    public sealed class BundleTests
    {
        // Two tubes side by side in a box, each holding three stacked discs, one of them mirrored.
        // Small enough to know every number by hand; shaped like a detector: shared volumes,
        // nesting, a reflection.
        private const string Gdml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<gdml>
 <define/>
 <materials>
  <element name=""Si"" formula=""Si"" Z=""14""><atom value=""28.086""/></element>
  <material name=""Silicon""><D value=""2.33""/><fraction n=""1"" ref=""Si""/></material>
 </materials>
 <solids>
  <box name=""worldBox"" x=""200"" y=""100"" z=""100"" lunit=""cm""/>
  <tube name=""barrel"" rmax=""10"" z=""40"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <tube name=""disc"" rmax=""8"" z=""2"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <trd name=""wedge"" x1=""2"" x2=""6"" y1=""4"" y2=""4"" z=""6"" lunit=""cm""/>
 </solids>
 <structure>
  <volume name=""Wedge""><materialref ref=""Silicon""/><solidref ref=""wedge""/></volume>
  <volume name=""Disc""><materialref ref=""Silicon""/><solidref ref=""disc""/></volume>
  <volume name=""Barrel""><materialref ref=""Silicon""/><solidref ref=""barrel""/>
   <physvol name=""d0""><volumeref ref=""Disc""/><position name=""d0p"" z=""-10"" unit=""cm""/></physvol>
   <physvol name=""d1""><volumeref ref=""Disc""/><position name=""d1p"" z=""0"" unit=""cm""/></physvol>
   <physvol name=""d2""><volumeref ref=""Disc""/><position name=""d2p"" z=""10"" unit=""cm""/></physvol>
  </volume>
  <volume name=""World""><materialref ref=""Silicon""/><solidref ref=""worldBox""/>
   <physvol name=""left""><volumeref ref=""Barrel""/><position name=""leftp"" x=""-50"" y=""5"" z=""7"" unit=""cm""/></physvol>
   <physvol name=""right""><volumeref ref=""Barrel""/><position name=""rightp"" x=""50"" unit=""cm""/><rotation name=""rightr"" y=""90"" unit=""deg""/></physvol>
   <physvol name=""mirrored""><volumeref ref=""Wedge""/><position name=""mirrorp"" y=""30"" unit=""cm""/><scale name=""mirrors"" x=""1"" y=""1"" z=""-1""/></physvol>
  </volume>
 </structure>
 <setup name=""Default"" version=""1.0""><world ref=""World""/></setup>
</gdml>";

        private string directory, gdmlFile, bundleFile;
        private BridgeResult conversion;
        private DetectorBundle bundle;

        [OneTimeSetUp]
        public void ConvertOnce()
        {
            Toolchain.Refresh();
            Tool root = Toolchain.Get("root");
            Assume.That(root != null && root.Found, "ROOT (root-config) is not installed on this machine");
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built: ROOT > Toolchain > Build Bridge");
            Assume.That(Toolchain.BridgeCapabilities.Supports("convert"), "the built bridge predates convert; rebuild it");
            Assume.That(Toolchain.BridgeCapabilities.Has("gdml"), "this ROOT cannot read GDML");

            directory = Path.Combine(Path.GetTempPath(), "rootview-bundle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            gdmlFile = Path.Combine(directory, "detector.gdml");
            bundleFile = Path.Combine(directory, "detector.rvb");
            File.WriteAllText(gdmlFile, Gdml);
            conversion = Toolchain.RunBridge("convert", gdmlFile, "--out", bundleFile, "--nseg", "32");
            Assert.That(conversion.Ok, conversion.Error + "\n" + conversion.Stderr);
            Assert.That(conversion.RootErrors, Is.EqualTo(0), "ROOT read the test geometry without complaint:\n" + string.Join("\n", conversion.RootMessages));
            bundle = DetectorBundle.Load(bundleFile);
        }

        [OneTimeTearDown]
        public void RemoveFiles()
        {
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private int Volume(string name) => Array.FindIndex(bundle.Volumes, v => bundle.Name(v.Name) == name);
        private int ShapeOf(string volume) => bundle.Volumes[Volume(volume)].Shape;

        [Test]
        public void TheBundleSaysWhereItCameFrom()
        {
            Assert.That(bundle.Schema, Is.EqualTo(DetectorBundle.SupportedSchema));
            Assert.That(bundle.RootVersion, Is.EqualTo(Toolchain.Get("root").Version));
            Assert.That(Path.GetFileName(bundle.Source), Is.EqualTo("detector.gdml"));
            Assert.That(bundle.SourceHash, Does.Match("^[0-9a-f]{16}$"));
            Assert.That(bundle.Segments, Is.EqualTo(32));
            Assert.That(bundle.Meta.Value<string>("lengthUnit"), Is.EqualTo("cm"));
            Assert.That(bundle.Meta.Value<string>("handedness"), Is.EqualTo("right"));
        }

        [Test]
        public void TheHierarchyIsStoredOnceHoweverOftenItIsPlaced()
        {
            Assert.That(bundle.Volumes.Length, Is.EqualTo(4), "World, Barrel, Disc, Wedge");
            Assert.That(bundle.Nodes.Length, Is.EqualTo(6), "three in the world, three in the one Barrel");
            Assert.That(bundle.Shapes.Length, Is.EqualTo(4));
            Assert.That(bundle.Name(bundle.Volumes[bundle.TopVolume].Name), Is.EqualTo("World"));
            Assert.That(bundle.Volumes[Volume("Barrel")].NodeCount, Is.EqualTo(3));
            Assert.That(bundle.Volumes[Volume("Disc")].NodeCount, Is.EqualTo(0));
        }

        [Test]
        public void TheExpandedCountMatchesRoots()
        {
            // World + 2 barrels + 2 x 3 discs + 1 wedge.
            Assert.That(bundle.PlacedNodeCount, Is.EqualTo(10));
            Assert.That(bundle.MaxDepth, Is.EqualTo(2));
            Assert.That(bundle.PlacedBelow(Volume("Barrel")), Is.EqualTo(3));

            BridgeResult inspected = Toolchain.RunBridge("inspect", gdmlFile, "--no-mesh");
            Assert.That(inspected.Ok, inspected.Error);
            Assert.That(bundle.PlacedNodeCount, Is.EqualTo(inspected.Json["counts"].Value<long>("rootCountNodes")),
                "the count made on the bundle's DAG equals TGeoManager::CountNodes");
            Assert.That(bundle.Volumes.Length, Is.EqualTo(inspected.Json["counts"].Value<int>("uniqueVolumes")));
        }

        [Test]
        public void PlacementsCarryTheirMatrices()
        {
            BundleVolume world = bundle.Volumes[bundle.TopVolume];
            BundleNode left = bundle.Nodes.Skip((int)world.FirstNode).Take((int)world.NodeCount).First(n => bundle.Name(n.Name) == "left");
            Assert.That(left.Transform(new Physics.Vec3(0, 0, 0)), Is.EqualTo(new Physics.Vec3(-50, 5, 7)));
            Assert.That(left.Transform(new Physics.Vec3(1, 2, 3)), Is.EqualTo(new Physics.Vec3(-49, 7, 10)));
            Assert.That(left.Flags & NodeFlags.Reflection, Is.EqualTo(NodeFlags.None));

            // A rotation by 90 degrees about y turns the barrel's axis from z into x (either way round).
            BundleNode right = bundle.Nodes.Skip((int)world.FirstNode).Take((int)world.NodeCount).First(n => bundle.Name(n.Name) == "right");
            Physics.Vec3 axis = right.Transform(new Physics.Vec3(0, 0, 1)) - right.Transform(new Physics.Vec3(0, 0, 0));
            Assert.That(Math.Abs(axis.X), Is.EqualTo(1).Within(1e-12));
            Assert.That(axis.Y, Is.EqualTo(0).Within(1e-12));
            Assert.That(axis.Z, Is.EqualTo(0).Within(1e-12));
            Assert.That(right.Transform(new Physics.Vec3(0, 0, 0)).X, Is.EqualTo(50).Within(1e-12));
        }

        [Test]
        public void WhatRootGetsWrongWhileReadingIsReportedNotHidden()
        {
            // ROOT's GDML reader only resolves a placement's position if the <position> element is
            // named. Unnamed, it prints an error, puts the volume at the origin, and returns a
            // geometry as if nothing had happened. Geant4 always writes names, so real files are
            // fine — but a geometry that is quietly wrong must never look like one that is right.
            string unnamed = Path.Combine(directory, "unnamed.gdml");
            File.WriteAllText(unnamed, Gdml.Replace(@"name=""leftp"" ", string.Empty));
            BridgeResult result = Toolchain.RunBridge("convert", unnamed, "--out", Path.Combine(directory, "unnamed.rvb"));
            Assert.That(result.Ok, "ROOT still returns a geometry");
            Assert.That(result.RootErrors, Is.GreaterThan(0), "and the bridge says ROOT reported errors on the way");
            Assert.That(result.RootMessages, Has.Some.Contains("Position"));
        }

        [Test]
        public void AMirroredPlacementIsMarked()
        {
            BundleVolume world = bundle.Volumes[bundle.TopVolume];
            BundleNode mirrored = bundle.Nodes.Skip((int)world.FirstNode).Take((int)world.NodeCount).First(n => bundle.Name(n.Name) == "mirrored");
            Assert.That(mirrored.Flags & NodeFlags.Reflection, Is.EqualTo(NodeFlags.Reflection));
            double determinant =
                mirrored.M00 * (mirrored.M11 * mirrored.M22 - mirrored.M12 * mirrored.M21) -
                mirrored.M01 * (mirrored.M10 * mirrored.M22 - mirrored.M12 * mirrored.M20) +
                mirrored.M02 * (mirrored.M10 * mirrored.M21 - mirrored.M11 * mirrored.M20);
            Assert.That(determinant, Is.EqualTo(-1).Within(1e-12));
        }

        [Test]
        public void EverySolidIsClosedAndWoundOutward()
        {
            for (int i = 0; i < bundle.Shapes.Length; i++)
            {
                string name = bundle.Name(bundle.Shapes[i].Name);
                Assert.That(bundle.Shapes[i].Flags & ShapeFlags.Closed, Is.EqualTo(ShapeFlags.Closed), name);
                Assert.That(bundle.SignedVolume(i), Is.GreaterThan(0), name + " is inside out");
            }
        }

        [Test]
        public void TheTrianglesEncloseTheRightVolumes()
        {
            // float32 vertices: relative accuracy about 1e-6.
            Assert.That(bundle.SignedVolume(ShapeOf("World")), Is.EqualTo(200.0 * 100 * 100).Within(2));
            // A trapezoid: mean width (2 + 6) / 2, depth 4, height 6.
            Assert.That(bundle.SignedVolume(ShapeOf("Wedge")), Is.EqualTo(4.0 * 4 * 6).Within(1e-3));
            // Tubes are n-gon prisms: exactly the n-gon's share of the circle.
            int n = bundle.Segments;
            double faceted = n / (2 * Math.PI) * Math.Sin(2 * Math.PI / n);
            Assert.That(bundle.SignedVolume(ShapeOf("Barrel")), Is.EqualTo(Math.PI * 100 * 40 * faceted).Within(0.02));
            Assert.That(bundle.SignedVolume(ShapeOf("Disc")), Is.EqualTo(Math.PI * 64 * 2 * faceted).Within(1e-3));
        }

        [Test]
        public void NormalsAreUnitLengthAndPointOutward()
        {
            foreach (BundleVertex v in bundle.Vertices)
                Assert.That(Math.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz), Is.EqualTo(1).Within(1e-4));

            // On a tube about z, a side vertex's normal is radial and a cap vertex's is along z:
            // the rim is a crease, the side is smooth.
            BundleShape barrel = bundle.Shapes[ShapeOf("Barrel")];
            int side = 0, cap = 0;
            for (uint i = 0; i < barrel.VertexCount; i++)
            {
                BundleVertex v = bundle.Vertices[barrel.VertexStart + i];
                double r = Math.Sqrt(v.Px * v.Px + v.Py * v.Py);
                if (Math.Abs(v.Nz) > 0.999)
                {
                    Assert.That(Math.Sign(v.Nz), Is.EqualTo(Math.Sign(v.Pz)), "a cap normal points away from the centre");
                    cap++;
                }
                else
                {
                    Assert.That(Math.Abs(v.Nz), Is.LessThan(1e-4), "a side normal has no component along the axis");
                    Assert.That((v.Nx * v.Px + v.Ny * v.Py) / r, Is.EqualTo(1).Within(1e-3), "a side normal is radial");
                    side++;
                }
            }
            Assert.That(side, Is.EqualTo(2 * bundle.Segments), "one smooth ring of side vertices at each end");
            Assert.That(cap, Is.EqualTo(2 * bundle.Segments + 2), "each cap: its rim and its centre");
        }

        [Test]
        public void ColourAndMaterialComeThrough()
        {
            BundleVolume disc = bundle.Volumes[Volume("Disc")];
            Assert.That(disc.Flags & VolumeFlags.Visible, Is.EqualTo(VolumeFlags.Visible));
            Assert.That(disc.Rgba >> 24, Is.EqualTo(255u), "opaque unless ROOT says otherwise");
            BundleMaterial silicon = bundle.Materials[disc.Material];
            Assert.That(bundle.Name(silicon.Name), Is.EqualTo("Silicon"));
            Assert.That(silicon.Density, Is.EqualTo(2.33f).Within(1e-4));
            Assert.That(silicon.Z, Is.EqualTo(14f).Within(1e-4));
        }

        // ---- what is drawn, against ROOT ----

        private Rendering.DetectorRenderer Shown(int visLevel)
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var renderer = host.AddComponent<Rendering.DetectorRenderer>();
            renderer.BundlePath = bundleFile;
            renderer.VisLevel = visLevel;
            Rendering.DetectorRenderer.Report report = renderer.Rebuild();
            Assert.That(report.Loaded, report.Error);
            return renderer;
        }

        [Test]
        public void TheRendererDrawsWhatRootsVisibilityRuleSelects()
        {
            Rendering.DetectorRenderer renderer = Shown(3);
            try
            {
                // The barrels are containers whose daughters are shown: 2 x 3 discs and the wedge.
                Assert.That(renderer.LastReport.SolidsDrawn, Is.EqualTo(7));
                Assert.That(renderer.LastReport.NodesVisited, Is.EqualTo(bundle.PlacedNodeCount));
                renderer.VisLevel = 1;
                // At level 1 each barrel stands for its contents.
                Assert.That(renderer.Rebuild().SolidsDrawn, Is.EqualTo(3));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(renderer.gameObject);
            }
        }

        private static readonly object[] Views =
        {
            new object[] { "along the beam", new Physics.Vec3(0, 0, -1), new Physics.Vec3(0, 1, 0) },
            new object[] { "from the side", new Physics.Vec3(-1, 0, 0), new Physics.Vec3(0, 1, 0) },
            new object[] { "from above", new Physics.Vec3(0, -1, 0), new Physics.Vec3(0, 0, 1) },
            new object[] { "obliquely", new Physics.Vec3(-1, -0.6, -1), new Physics.Vec3(0, 1, 0) },
        };

        [TestCaseSource(nameof(Views))]
        public void WhatIsDrawnMatchesRootsOwnRayCast(string name, Physics.Vec3 direction, Physics.Vec3 up)
        {
            Assume.That(Toolchain.BridgeCapabilities.Supports("raycast"), "the built bridge predates raycast; rebuild it");
            // Level 1 and level 3 select different solids; both must agree with ROOT.
            foreach (int visLevel in new[] { 1, 3 })
            {
                Rendering.DetectorRenderer renderer = Shown(visLevel);
                try
                {
                    ReferenceView view = ReferenceView.Around(renderer.LastReport.DetectorMin, renderer.LastReport.DetectorMax, direction, up, 320);
                    ComparisonResult result = ReferenceComparison.Run(renderer, view);
                    Assert.That(result.Error, Is.Null);
                    string context = $"{name}, level {visLevel}: IoU {result.SilhouetteIoU:F4}, median {result.MedianAbsDepthCm:F3} cm, " +
                                     $"p95 {result.P95AbsDepthCm:F3} cm, only ROOT {result.OnlyRoot}, only Unity {result.OnlyUnity}";
                    Assert.That(result.RootHits, Is.GreaterThan(1000), context);
                    // The geometry is asymmetric in every axis, so a mirrored or flipped picture
                    // cannot overlap; what remains below 1 is the faceting of the tubes at their rims.
                    Assert.That(result.SilhouetteIoU, Is.GreaterThan(0.985), context);
                    Assert.That(result.MedianAbsDepthCm, Is.LessThan(0.2), context);
                    Assert.That(result.WithinTolerance, Is.GreaterThan(0.97), context);
                    Assert.That(result.InteriorDisagreements, Is.LessThanOrEqualTo(result.RootHits / 2000),
                        context + $": {result.InteriorDisagreements} pixels disagree away from any edge ({result.EdgePixels} at edges)");
                    Assert.That(result.NormalsFacing, Is.GreaterThan(0.999), context + ": some nearest surfaces face away, so triangles are inside out");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(renderer.gameObject);
                }
            }
        }

        // ---- pointing at it, cutting it, taking it apart ----

        private static int Part(Rendering.DetectorRenderer renderer, string name)
        {
            for (int i = 0; i < renderer.Subsystems.Count; i++)
                if (renderer.Subsystems[i].Name == name) return i;
            Assert.Fail($"no subsystem named {name}");
            return -1;
        }

        [Test]
        public void ARayFindsTheSurfaceItPointsAt()
        {
            Rendering.DetectorRenderer renderer = Shown(3);
            try
            {
                // The left barrel sits at (-50, 5, 7); its top disc is 2 thick, centred 10 above that:
                // a ray down the barrel's axis from z = 200 meets it at z = 18.
                var down = new Physics.Vec3(0, 0, -1);
                Assert.That(renderer.Pick(new Physics.Vec3(-50, 5, 200), down, out Rendering.DetectorRenderer.Hit hit));
                Assert.That(hit.Distance, Is.EqualTo(182).Within(1e-3));
                Assert.That(hit.Point.Z, Is.EqualTo(18).Within(1e-3));
                Assert.That(bundle.Name(bundle.Volumes[hit.Volume].Name), Is.EqualTo("Disc"));
                Assert.That(renderer.Subsystems[hit.Subsystem].Name, Is.EqualTo("left"));

                Assert.That(renderer.Pick(new Physics.Vec3(0, -45, 200), down, out _), Is.False, "nothing lies under that ray");

                // Points a section has removed are passed through: with the top disc "cut away" the
                // ray goes on to the middle one, at z = 7 + 1.
                Assert.That(renderer.Pick(new Physics.Vec3(-50, 5, 200), down, out hit, point => point.Z > 15));
                Assert.That(hit.Point.Z, Is.EqualTo(8).Within(1e-3));

                // A part that has been moved is found where it now is.
                renderer.SetSubsystemOffset(Part(renderer, "left"), new Physics.Vec3(0, 0, 30));
                Assert.That(renderer.Pick(new Physics.Vec3(-50, 5, 200), down, out hit));
                Assert.That(hit.Point.Z, Is.EqualTo(48).Within(1e-3));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(renderer.gameObject);
            }
        }

        [Test]
        public void TheSectionOpensTowardWhoeverIsLooking()
        {
            Rendering.DetectorRenderer renderer = Shown(3);
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                var view = renderer.gameObject.AddComponent<Rendering.DetectorView>();
                view.Axis = Rendering.ViewAxis.Z;
                view.OpeningDegrees = 90;
                Assert.That(view.IsCutAway(new Physics.Vec3(50, 0, 0), camera), Is.False, "nothing is cut until the section is on");
                view.Sectional = true;

                // The viewer stands on the detector's +x side: one metre out is x = -1 m in Unity's
                // mirrored frame. The 90 degree opening is then centred on +x.
                cameraObject.transform.position = new UnityEngine.Vector3(-1f, 0f, 0f);
                Assert.That(view.IsCutAway(new Physics.Vec3(50, 0, 0), camera));
                Assert.That(view.IsCutAway(new Physics.Vec3(50, 49, 7), camera), "just inside the 45 degree edge");
                Assert.That(view.IsCutAway(new Physics.Vec3(50, 51, 7), camera), Is.False, "just outside it");
                Assert.That(view.IsCutAway(new Physics.Vec3(-50, 0, 0), camera), Is.False, "the far side is kept");

                // Walk round to the +y side: the opening comes too.
                cameraObject.transform.position = new UnityEngine.Vector3(0f, 1f, 0f);
                Assert.That(view.IsCutAway(new Physics.Vec3(0, 50, 0), camera));
                Assert.That(view.IsCutAway(new Physics.Vec3(50, 0, 0), camera), Is.False);

                view.OpeningDegrees = 180;
                Assert.That(view.IsCutAway(new Physics.Vec3(80, 10, 0), camera), "half the detector is open at 180 degrees");
                Assert.That(view.IsCutAway(new Physics.Vec3(80, -10, 0), camera), Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(renderer.gameObject);
            }
        }

        [Test]
        public void TheExplodedViewIsWorkedOutFromTheDetectorAndUndoesExactly()
        {
            Rendering.DetectorRenderer renderer = Shown(3);
            try
            {
                var view = renderer.gameObject.AddComponent<Rendering.DetectorView>();
                view.AnimateExplosion = false; // at once, to be measured
                // The test detector is longest in x (barrels at x = -50 and +50), so that is the axis.
                Assert.That(view.ResolvedAxis, Is.EqualTo(0), "the axis is found, not asked for");
                Assert.That(view.ExplodeAxisResolved, Is.EqualTo(0), "and it is the one the detector is taken apart along");

                int left = Part(renderer, "left"), right = Part(renderer, "right"), wedge = Part(renderer, "mirrored");
                view.Separation = 1;
                view.Exploded = true;
                Physics.Vec3 l = renderer.Subsystems[left].Offset, r = renderer.Subsystems[right].Offset, w = renderer.Subsystems[wedge].Offset;
                Assert.That(l.X, Is.LessThan(-1), "a part on the negative side moves further that way");
                Assert.That(r.X, Is.GreaterThan(1), "and one on the positive side the other way");
                Assert.That(w.X, Is.EqualTo(0), "the one part around the centre has nothing to telescope out of");
                Assert.That(new[] { l.Y, l.Z, r.Y, r.Z, w.Y, w.Z }, Is.All.EqualTo(0), "everything moves along the axis only");

                // What is drawn follows: the left barrel's top disc is now found further out.
                Assert.That(renderer.Pick(new Physics.Vec3(-50 + l.X, 5, 200), new Physics.Vec3(0, 0, -1), out Rendering.DetectorRenderer.Hit hit));
                Assert.That(hit.Point.X, Is.EqualTo(-50 + l.X).Within(1e-6));

                view.Separation = 0.5f;
                Assert.That(renderer.Subsystems[left].Offset.X, Is.EqualTo(l.X / 2).Within(1e-6), "separation scales it");
                view.Separation = 2f;
                Assert.That(renderer.Subsystems[left].Offset.X, Is.EqualTo(l.X * 2).Within(1e-6), "up to twice as far apart");
                view.Separation = 100f;
                Assert.That(renderer.Subsystems[left].Offset.X, Is.EqualTo(l.X * 100).Within(1e-4), "up to a hundred times as far apart");
                view.Separation = 120f;
                Assert.That(view.Separation, Is.EqualTo(100f), "and no further");

                // What a section is cut about is the section's business: the detector still comes apart along its length.
                view.Separation = 1;
                view.Axis = Rendering.ViewAxis.Z;
                view.SectionAxes = Rendering.SectionAxes.Y;
                Assert.That(renderer.Subsystems[left].Offset, Is.EqualTo(l), "a section about another axis leaves the exploded view alone");
                // Unless it is asked to come apart along another axis.
                view.ExplodeAxis = Rendering.ViewAxis.Z;
                foreach (Rendering.DetectorRenderer.Subsystem part in renderer.Subsystems)
                    Assert.That(new[] { part.Offset.X, part.Offset.Y }, Is.All.EqualTo(0), part.Name + " moves along z only when z is asked for");
                view.ExplodeAxis = Rendering.ViewAxis.Auto;
                Assert.That(renderer.Subsystems[left].Offset, Is.EqualTo(l), "and back along its length");

                view.Exploded = false;
                foreach (Rendering.DetectorRenderer.Subsystem part in renderer.Subsystems)
                    Assert.That(part.Offset, Is.EqualTo(Physics.Vec3.Zero), part.Name + " is back where the file puts it");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(renderer.gameObject);
            }
        }

        [Test]
        public void ADamagedBundleIsRefusedWithAReason()
        {
            byte[] good = File.ReadAllBytes(bundleFile);

            Assert.That(Assert.Throws<BundleException>(() => DetectorBundle.Parse(new byte[] { 1, 2, 3 })).Message, Does.Contain("not a RootView"));

            byte[] otherSchema = (byte[])good.Clone();
            otherSchema[4] = 99;
            Assert.That(Assert.Throws<BundleException>(() => DetectorBundle.Parse(otherSchema)).Message, Does.Contain("Convert the geometry again"));

            byte[] truncated = good.Take(good.Length / 2).ToArray();
            Assert.That(Assert.Throws<BundleException>(() => DetectorBundle.Parse(truncated)).Message, Does.Contain("truncated"));
        }
    }
}
