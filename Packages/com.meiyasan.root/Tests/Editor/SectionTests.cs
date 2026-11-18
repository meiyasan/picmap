using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RootView.Bridge;
using RootView.EditorTools;
using RootView.Rendering;
using Vec3 = RootView.Physics.Vec3;

namespace RootView.Tests
{
    /// <summary>
    /// The sectional view against ROOT. ROOT removes the same wedge from the geometry as it is
    /// defined and says, for every pixel, how far the first remaining point is and whether it lies
    /// on a solid's cut face; Unity's picture comes from the detector's real shader passes.
    ///
    /// The cuts are the sectional view's wedge — following the viewer or fixed in the detector, any
    /// opening, turned by any rotation — and the camera's cut, alone and together.
    ///
    /// The geometry is chosen for what goes wrong with cut faces. A hollow ring: an eye ray can
    /// cross the cut plane in its bore and still reach the far wall from inside, and a cut face
    /// must not be painted there. A rod inside that bore and a thin shell outside it: several cut
    /// faces behind one another along one ray. A box and a mirrored wedge standing across the cut
    /// planes, off the axis.
    /// </summary>
    public sealed class SectionTests
    {
        private const string Gdml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<gdml>
 <define/>
 <materials>
  <element name=""Si"" formula=""Si"" Z=""14""><atom value=""28.086""/></element>
  <material name=""Silicon""><D value=""2.33""/><fraction n=""1"" ref=""Si""/></material>
 </materials>
 <solids>
  <box name=""worldBox"" x=""300"" y=""300"" z=""300"" lunit=""cm""/>
  <tube name=""ring"" rmin=""20"" rmax=""30"" z=""60"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <tube name=""rod"" rmax=""8"" z=""90"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <tube name=""shell"" rmin=""40"" rmax=""42"" z=""110"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <box name=""block"" x=""24"" y=""24"" z=""30"" lunit=""cm""/>
  <trd name=""wedge"" x1=""6"" x2=""22"" y1=""20"" y2=""20"" z=""26"" lunit=""cm""/>
 </solids>
 <structure>
  <volume name=""Ring""><materialref ref=""Silicon""/><solidref ref=""ring""/></volume>
  <volume name=""Rod""><materialref ref=""Silicon""/><solidref ref=""rod""/></volume>
  <volume name=""Shell""><materialref ref=""Silicon""/><solidref ref=""shell""/></volume>
  <volume name=""Block""><materialref ref=""Silicon""/><solidref ref=""block""/></volume>
  <volume name=""Wedge""><materialref ref=""Silicon""/><solidref ref=""wedge""/></volume>
  <volume name=""World""><materialref ref=""Silicon""/><solidref ref=""worldBox""/>
   <physvol name=""ring""><volumeref ref=""Ring""/></physvol>
   <physvol name=""rod""><volumeref ref=""Rod""/></physvol>
   <physvol name=""shell""><volumeref ref=""Shell""/></physvol>
   <physvol name=""block""><volumeref ref=""Block""/><position name=""blockp"" x=""52"" y=""52"" z=""-10"" unit=""cm""/><rotation name=""blockr"" z=""20"" unit=""deg""/></physvol>
   <physvol name=""mirrored""><volumeref ref=""Wedge""/><position name=""wedgep"" x=""-55"" y=""50"" z=""12"" unit=""cm""/><scale name=""wedges"" x=""1"" y=""1"" z=""-1""/></physvol>
  </volume>
 </structure>
 <setup name=""Default"" version=""1.0""><world ref=""World""/></setup>
</gdml>";

        private string directory, bundleFile;

        [OneTimeSetUp]
        public void ConvertOnce()
        {
            Toolchain.Refresh();
            Tool root = Toolchain.Get("root");
            Assume.That(root != null && root.Found, "ROOT (root-config) is not installed on this machine");
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built: ROOT > Toolchain > Build Bridge");
            Assume.That(Toolchain.BridgeCapabilities.Has("gdml"), "this ROOT cannot read GDML");
            Assume.That(Toolchain.BridgeCapabilities.Has("raycastSection"), "the built bridge cannot cut a section in its ray cast; rebuild it");

            directory = Path.Combine(Path.GetTempPath(), "rootview-section-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string gdmlFile = Path.Combine(directory, "section.gdml");
            bundleFile = Path.Combine(directory, "section.rvb");
            File.WriteAllText(gdmlFile, Gdml);
            BridgeResult conversion = Toolchain.RunBridge("convert", gdmlFile, "--out", bundleFile);
            Assert.That(conversion.Ok, conversion.Error + "\n" + conversion.Stderr);
            Assert.That(conversion.RootErrors, Is.EqualTo(0), string.Join("\n", conversion.RootMessages));
        }

        [OneTimeTearDown]
        public void RemoveFiles()
        {
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static readonly object[] Cases =
        {
            // name, viewing direction, up, opening (degrees), follows the viewer, rotation (degrees),
            // camera cut as cm beyond the detector's centre (NaN: none)
            new object[] { "from the side, a quarter open", new Vec3(-1, 0, 0), new Vec3(0, 1, 0), 90f, true, 0f, double.NaN },
            new object[] { "from above, a quarter open", new Vec3(0, -1, 0), new Vec3(0, 0, 1), 90f, true, 0f, double.NaN },
            new object[] { "obliquely, a quarter open", new Vec3(-1, -0.6, -1), new Vec3(0, 1, 0), 90f, true, 0f, double.NaN },
            new object[] { "obliquely from behind, a narrow slot", new Vec3(0.7, -0.4, 1), new Vec3(0, 1, 0), 30f, true, 0f, double.NaN },
            new object[] { "obliquely, half open", new Vec3(-1, -0.6, -1), new Vec3(0, 1, 0), 180f, true, 0f, double.NaN },
            new object[] { "obliquely, more open than not", new Vec3(-0.3, -1, -0.8), new Vec3(0, 0, 1), 230f, true, 0f, double.NaN },
            new object[] { "along the axis, a quarter open", new Vec3(0, 0, -1), new Vec3(0, 1, 0), 90f, true, 0f, double.NaN },
            // The wedge turned away from the viewer by the rotation alone.
            new object[] { "obliquely, a quarter open, turned 70 degrees", new Vec3(-1, -0.6, -1), new Vec3(0, 1, 0), 90f, true, 70f, double.NaN },
            // Fixed in the detector and seen from its side: rays cross the wedge that is left, and
            // near the axis they enter and leave it inside the rod, whose own surfaces are all cut away.
            new object[] { "a fixed wedge of what is left, seen across it", new Vec3(-1, 0, 0), new Vec3(0, 1, 0), 300f, false, -90f, double.NaN },
            // Fixed, and seen from beside the opening: rays start in what is left, cross the opening
            // and come out of it again inside a solid.
            new object[] { "a fixed quarter cut, seen from beside it", new Vec3(0.2, -1, -0.4), new Vec3(0, 0, 1), 90f, false, 20f, double.NaN },
            // The camera's cut alone, through the middle and off it, and with a wedge as well.
            new object[] { "the camera's cut through the middle", new Vec3(-1, -0.6, -1), new Vec3(0, 1, 0), 0f, true, 0f, 0.0 },
            new object[] { "the camera's cut off centre, from the side", new Vec3(-1, 0, 0), new Vec3(0, 1, 0), 0f, true, 0f, -14.0 },
            new object[] { "the camera's cut and a fixed quarter cut", new Vec3(-0.6, -0.5, -1), new Vec3(0, 1, 0), 90f, false, 200f, -20.0 },
        };

        [TestCaseSource(nameof(Cases))]
        public void CutFacesAreWhereRootSaysTheSolidsAreCut(string name, Vec3 direction, Vec3 up, float opening, bool follow, float rotation, double cutDepth)
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var others = new System.Collections.Generic.List<DetectorCut>(DetectorCut.All);
            foreach (DetectorCut other in others) other.enabled = false;
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                DetectorRenderer.Report report = renderer.Rebuild();
                Assert.That(report.Loaded, report.Error);
                Assert.That(report.SolidsDrawn, Is.EqualTo(5));
                var section = host.AddComponent<DetectorView>();
                section.Axis = ViewAxis.Z;
                section.OpeningDegrees = opening;
                section.FollowCamera = follow;
                section.RotationDegrees = rotation;
                section.Sectional = opening > 0;
                section.CameraCut = !double.IsNaN(cutDepth); // where the plane is, the view below says
                Assume.That(DetectorView.CanFillCutFaces, "this GPU cannot make the images filled cut faces are decided from");

                ReferenceView view = ReferenceView.Around(report.DetectorMin, report.DetectorMax, direction, up, 360);
                if (!double.IsNaN(cutDepth)) view.CutDepthCm = cutDepth;
                ComparisonResult result = ReferenceComparison.Run(renderer, view);
                Assert.That(result.Error, Is.Null);
                Assert.That(result.Sectional, "the comparison was of the sectional view");
                string context = $"{name}: {result.RootHits} pixels, {result.InteriorDisagreements} disagree away from an edge ({result.EdgePixels} at edges), " +
                                 $"cut faces ROOT {result.CutFaceRoot} / Unity {result.CutFaceUnity} / both {result.CutFaceBoth}, " +
                                 $"insides of skins {result.InnerSurfacePixels}, median {result.MedianAbsDepthCm:F3} cm, IoU {result.SilhouetteIoU:F4}";
                UnityEngine.Debug.Log("RootView section test — " + context);

                Assert.That(result.RootHits, Is.GreaterThan(2000), context);
                Assert.That(result.SilhouetteIoU, Is.GreaterThan(0.985), context);
                Assert.That(result.MedianAbsDepthCm, Is.LessThan(0.2), context);
                Assert.That(result.InteriorDisagreements, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                // Solids are solid: with every cut filled, nowhere is the inside of a skin on show.
                Assert.That(result.InnerSurfacePixels, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                // Along the axis the cut planes are seen edge-on and no cut face has any area.
                bool axial = Math.Abs(direction.X) + Math.Abs(direction.Y) < 1e-9 && double.IsNaN(cutDepth);
                if (!axial) Assert.That(result.CutFaceRoot, Is.GreaterThan(800), context + ": the view shows too little cut face to test anything");
                // Which pixels are cut face, as an overlap. Looser than the distances above because it
                // is all outline: the thin shell's cut face is five pixels wide here, and where its
                // edge falls within a pixel is the tessellation's business, not the cut's.
                long either = result.CutFaceRoot + result.CutFaceUnity - result.CutFaceBoth;
                if (either > 200) Assert.That((double)result.CutFaceBoth / either, Is.GreaterThan(0.93), context);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                foreach (DetectorCut other in others)
                    if (other != null) other.enabled = true;
            }
        }

        private static readonly object[] SphereCases =
        {
            // name, viewing direction, up, spheres as (x, y, z, r) in cm in the detector's frame,
            // wedge opening (0: none), camera cut as cm beyond the centre (NaN: none)
            new object[] { "a sphere biting into the side", new Vec3(-1, -0.3, -0.2), new Vec3(0, 1, 0), new[] { 42.0, 0, 0, 30 }, 0f, double.NaN },
            new object[] { "a sphere through the ring's wall, from the side", new Vec3(-1, 0, 0), new Vec3(0, 1, 0), new[] { 30.0, 10, 5, 22 }, 0f, double.NaN },
            new object[] { "a bite out of the top, seen from above", new Vec3(-0.4, -1, -0.3), new Vec3(0, 0, 1), new[] { 0.0, 42, 0, 25 }, 0f, double.NaN },
            new object[] { "two spheres that overlap", new Vec3(-0.5, -1, -0.7), new Vec3(0, 0, 1), new[] { 20.0, 30, 0, 26, -15, 35, 10, 24 }, 0f, double.NaN },
            new object[] { "a sphere and a quarter wedge", new Vec3(-1, -0.6, -1), new Vec3(0, 1, 0), new[] { 10.0, 35, -20, 25 }, 90f, double.NaN },
            new object[] { "a sphere, a wedge and the camera's cut", new Vec3(-0.6, -0.5, -1), new Vec3(0, 1, 0), new[] { -30.0, -20, 0, 28 }, 90f, -25.0 },
        };

        [TestCaseSource(nameof(SphereCases))]
        public void ACutObjectOpensTheDetectorAroundItself(string name, Vec3 direction, Vec3 up, double[] spheres, float opening, double cutDepth)
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var made = new System.Collections.Generic.List<UnityEngine.GameObject>();
            // Cut objects act on every detector: any the user has in the scene stand down meanwhile.
            var others = new System.Collections.Generic.List<DetectorCut>(DetectorCut.All);
            foreach (DetectorCut other in others) other.enabled = false;
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                DetectorRenderer.Report report = renderer.Rebuild();
                Assert.That(report.Loaded, report.Error);
                var section = host.AddComponent<DetectorView>();
                section.Axis = ViewAxis.Z;
                section.OpeningDegrees = opening;
                section.Sectional = opening > 0;
                section.CameraCut = !double.IsNaN(cutDepth);
                Assume.That(DetectorView.CanFillCutFaces, "this GPU cannot make the images filled cut faces are decided from");
                Assume.That(Toolchain.BridgeCapabilities.Has("raycastSpheres"), "the built bridge cannot cut spheres in its ray cast; rebuild it");
                for (int i = 0; i + 3 < spheres.Length; i += 4)
                {
                    var holder = new UnityEngine.GameObject("RootView test cut") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
                    made.Add(holder);
                    holder.transform.position = host.transform.TransformPoint(DetectorFrame.Point(new Vec3(spheres[i], spheres[i + 1], spheres[i + 2])));
                    holder.AddComponent<DetectorCut>().Radius = (float)(spheres[i + 3] * DetectorFrame.MetresPerCentimetre);
                }
                Assert.That(DetectorCut.All.Count, Is.EqualTo(spheres.Length / 4));

                ReferenceView view = ReferenceView.Around(report.DetectorMin, report.DetectorMax, direction, up, 360);
                if (!double.IsNaN(cutDepth)) view.CutDepthCm = cutDepth;
                ComparisonResult result = ReferenceComparison.Run(renderer, view);
                Assert.That(result.Error, Is.Null);
                string context = $"{name}: {result.RootHits} pixels, {result.InteriorDisagreements} disagree away from an edge ({result.EdgePixels} at edges), " +
                                 $"cut faces ROOT {result.CutFaceRoot} / Unity {result.CutFaceUnity} / both {result.CutFaceBoth}, " +
                                 $"insides of skins {result.InnerSurfacePixels}, median {result.MedianAbsDepthCm:F3} cm, IoU {result.SilhouetteIoU:F4}";
                UnityEngine.Debug.Log("RootView section test — " + context);
                Assert.That(result.RootHits, Is.GreaterThan(2000), context);
                Assert.That(result.SilhouetteIoU, Is.GreaterThan(0.985), context);
                Assert.That(result.InteriorDisagreements, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                Assert.That(result.InnerSurfacePixels, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                Assert.That(result.CutFaceRoot, Is.GreaterThan(800), context + ": the view shows too little cut face to test anything");
                long either = result.CutFaceRoot + result.CutFaceUnity - result.CutFaceBoth;
                Assert.That((double)result.CutFaceBoth / either, Is.GreaterThan(0.93), context);
            }
            finally
            {
                foreach (UnityEngine.GameObject holder in made) UnityEngine.Object.DestroyImmediate(holder);
                UnityEngine.Object.DestroyImmediate(host);
                foreach (DetectorCut other in others)
                    if (other != null) other.enabled = true;
            }
        }

        [Test]
        public void TheOpeningRunsFromNothingToEverything()
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                Assert.That(renderer.Rebuild().Loaded);
                var section = host.AddComponent<DetectorView>();
                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                cameraObject.transform.position = new UnityEngine.Vector3(-3f, 0f, 0f); // on the detector's +x side
                section.Axis = ViewAxis.Z;
                section.Sectional = true;

                section.OpeningDegrees = 0;
                Assert.That(section.OpeningDegrees, Is.EqualTo(0f));
                Assert.That(section.WedgeIsCut, Is.False, "an opening of nothing cuts nothing");
                Assert.That(section.IsCutAway(new Vec3(25, 0, 0), camera), Is.False);

                section.OpeningDegrees = 360;
                Assert.That(section.OpeningDegrees, Is.EqualTo(360f));
                foreach (Vec3 point in new[] { new Vec3(25, 0, 0), new Vec3(-25, 1, 0), new Vec3(0, 41, 5), new Vec3(3, -41, -5) })
                    Assert.That(section.IsCutAway(point, camera), $"{point} is gone when the opening is the whole turn");

                // The rotation turns the wedge without the camera moving; following off pins it to the detector.
                section.OpeningDegrees = 90;
                Assert.That(section.IsCutAway(new Vec3(25, 0, 0), camera), "toward the viewer");
                section.RotationDegrees = 90;
                Assert.That(section.IsCutAway(new Vec3(25, 0, 0), camera), Is.False);
                Assert.That(section.IsCutAway(new Vec3(0, 25, 0), camera), "a quarter turn on, toward +y");
                section.FollowCamera = false;
                section.RotationDegrees = 135; // the fixed edge; 90 degrees on from it, the middle is at 180
                Assert.That(section.OpeningSide, Is.EqualTo(1));
                cameraObject.transform.position = new UnityEngine.Vector3(0f, 3f, 2f);
                Assert.That(section.IsCutAway(new Vec3(-25, 0, 0), camera), "fixed toward -x wherever the viewer goes");
                Assert.That(section.IsCutAway(new Vec3(0, 25, 0), camera), Is.False);

                // One edge stays: opening it wider moves only the other. Toward the other side, the other way round.
                section.OpeningDegrees = 180; // 135 to 315 degrees
                Assert.That(section.IsCutAway(new Vec3(0, -25, 0), camera), "270 degrees: now inside");
                Assert.That(section.IsCutAway(new Vec3(0, 25, 0), camera), Is.False, "90 degrees: the fixed edge did not move past it");
                section.OpeningSide = -1; // 135 down to -45 degrees
                Assert.That(section.IsCutAway(new Vec3(0, 25, 0), camera), "90 degrees: on the other side of the fixed edge now");
                Assert.That(section.IsCutAway(new Vec3(0, -25, 0), camera), Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static readonly object[] PlaneCases =
        {
            // name, viewing direction, up, the two axes that span the plane, where it is along the
            // third (cm), remove the other side, the side follows the viewer
            new object[] { "the xy plane through the middle, seen obliquely", new Vec3(-0.6, -0.5, -1), new Vec3(0, 1, 0), SectionAxes.XY, 0.0, false, true },
            new object[] { "the xy plane off centre, fixed, seen from the end it removes", new Vec3(0.3, -0.4, -1), new Vec3(0, 1, 0), SectionAxes.XY, 12.0, false, false },
            new object[] { "the yz plane through the ring's wall", new Vec3(-1, -0.5, -0.6), new Vec3(0, 1, 0), SectionAxes.YZ, 24.0, false, true },
            new object[] { "the zx plane below the middle, the other side removed", new Vec3(-0.5, 1, -0.7), new Vec3(0, 0, 1), SectionAxes.ZX, -10.0, true, false },
            new object[] { "the yz plane, seen from the side that is kept", new Vec3(-1, -0.3, -0.5), new Vec3(0, 1, 0), SectionAxes.YZ, 5.0, true, true },
        };

        /// <summary>
        /// The section as a plane: two axes chosen, and everything on one side of the plane they span
        /// removed. ROOT removes the same half and says where each ray then stops.
        /// </summary>
        [TestCaseSource(nameof(PlaneCases))]
        public void APlaneAcrossAnAxisCutsWhereRootSaysItDoes(string name, Vec3 direction, Vec3 up, SectionAxes axes, double offsetCm, bool flip, bool follow)
        {
            Assume.That(Toolchain.BridgeCapabilities.Has("raycastSlab"), "the built bridge cannot cut a plane across an axis in its ray cast; rebuild it");
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var others = new System.Collections.Generic.List<DetectorCut>(DetectorCut.All);
            foreach (DetectorCut other in others) other.enabled = false;
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                DetectorRenderer.Report report = renderer.Rebuild();
                Assert.That(report.Loaded, report.Error);
                var section = host.AddComponent<DetectorView>();
                section.Axis = ViewAxis.Z;
                section.SectionAxes = axes;
                Assert.That(section.SectionIsPlane);
                section.PlaneOffset = (float)(offsetCm * 0.01);
                section.PlaneFlip = flip;
                section.FollowCamera = follow;
                section.Sectional = true;
                Assert.That(section.PlaneIsCut && !section.WedgeIsCut);
                Assume.That(DetectorView.CanFillCutFaces, "this GPU cannot make the images filled cut faces are decided from");

                ReferenceView view = ReferenceView.Around(report.DetectorMin, report.DetectorMax, direction, up, 360);
                ComparisonResult result = ReferenceComparison.Run(renderer, view);
                Assert.That(result.Error, Is.Null);
                Assert.That(result.Sectional, "the comparison was of the sectional view");
                string context = $"{name}: {result.RootHits} pixels, {result.InteriorDisagreements} disagree away from an edge ({result.EdgePixels} at edges), " +
                                 $"cut faces ROOT {result.CutFaceRoot} / Unity {result.CutFaceUnity} / both {result.CutFaceBoth}, " +
                                 $"insides of skins {result.InnerSurfacePixels}, median {result.MedianAbsDepthCm:F3} cm, IoU {result.SilhouetteIoU:F4}";
                UnityEngine.Debug.Log("RootView section test — " + context);

                Assert.That(result.RootHits, Is.GreaterThan(2000), context);
                Assert.That(result.SilhouetteIoU, Is.GreaterThan(0.985), context);
                Assert.That(result.MedianAbsDepthCm, Is.LessThan(0.2), context);
                Assert.That(result.InteriorDisagreements, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                Assert.That(result.InnerSurfacePixels, Is.LessThanOrEqualTo(result.RootHits / 2000), context);
                long either = result.CutFaceRoot + result.CutFaceUnity - result.CutFaceBoth;
                if (either > 200) Assert.That((double)result.CutFaceBoth / either, Is.GreaterThan(0.93), context);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                foreach (DetectorCut other in others)
                    if (other != null) other.enabled = true;
            }
        }

        /// <summary>
        /// The axes chosen say what the section is: one a wedge about it, two the plane they span
        /// (standing across the third), none a wedge about the view's axis; and which side of a
        /// plane goes is the viewer's while it follows.
        /// </summary>
        [Test]
        public void TheAxesChosenSayWhatTheSectionIs()
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                Assert.That(renderer.Rebuild().Loaded);
                var view = host.AddComponent<DetectorView>();
                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                view.Axis = ViewAxis.Z;
                view.Sectional = true;
                view.OpeningDegrees = 90;

                Assert.That(view.SectionIsPlane, Is.False);
                Assert.That(view.SectionAxis, Is.EqualTo(2), "none chosen: about the view's axis");
                view.SectionAxes = SectionAxes.X;
                Assert.That(view.SectionAxis, Is.EqualTo(0));
                Assert.That(view.WedgeIsCut && !view.PlaneIsCut);
                Assert.That(view.CutsFor(camera).Section.x, Is.EqualTo(1f));
                Assert.That(view.CutsFor(camera).Section.y, Is.EqualTo(0f), "the wedge is about x");
                // A wedge about x, fixed, its middle toward +y: +y is gone, -y and +z are not.
                view.FollowCamera = false;
                view.RotationDegrees = -45; // the fixed edge, so that the middle is at 0
                Assert.That(view.IsCutAway(new Vec3(3, 25, 0), camera));
                Assert.That(view.IsCutAway(new Vec3(3, -25, 0), camera), Is.False);
                Assert.That(view.IsCutAway(new Vec3(3, 0, 25), camera), Is.False);

                view.SectionAxes = SectionAxes.XY;
                Assert.That(view.SectionIsPlane && view.PlaneIsCut && !view.WedgeIsCut);
                Assert.That(view.SectionAxis, Is.EqualTo(2), "the xy plane stands across z");
                view.PlaneOffset = 0.1f; // z = 10 cm
                Assert.That(view.CutsFor(camera).Section, Is.EqualTo(new UnityEngine.Vector4(2f, 2f, 10f, 1f)));
                Assert.That(view.IsCutAway(new Vec3(0, 0, 11), camera), "fixed: what lies beyond the plane goes");
                Assert.That(view.IsCutAway(new Vec3(0, 0, 9), camera), Is.False);
                view.PlaneFlip = true;
                Assert.That(view.IsCutAway(new Vec3(0, 0, 9), camera));
                Assert.That(view.IsCutAway(new Vec3(0, 0, 11), camera), Is.False);
                view.PlaneFlip = false;

                // Following: the side the viewer is on. Unity's z is the detector's z.
                view.FollowCamera = true;
                cameraObject.transform.position = new UnityEngine.Vector3(0.2f, 0.1f, -3f);
                Assert.That(view.IsCutAway(new Vec3(0, 0, 9), camera), "the viewer is at z = -3 m: that side goes");
                Assert.That(view.IsCutAway(new Vec3(0, 0, 11), camera), Is.False);
                cameraObject.transform.position = new UnityEngine.Vector3(0.2f, 0.1f, 3f);
                Assert.That(view.IsCutAway(new Vec3(0, 0, 11), camera));

                view.SectionAxes = SectionAxes.YZ;
                Assert.That(view.SectionAxis, Is.EqualTo(0), "the yz plane stands across x");
                view.SectionAxes = SectionAxes.ZX;
                Assert.That(view.SectionAxis, Is.EqualTo(1));
                view.SectionAxes = SectionAxes.X | SectionAxes.Y | SectionAxes.Z;
                Assert.That(view.SectionAxes, Is.EqualTo(SectionAxes.Auto), "all three name nothing to cut along");

                // The switches: a click turns one on or off, and a third takes the place of the first.
                Assert.That(DetectorViewPanelEditor.Toggled(SectionAxes.Auto, SectionAxes.Y), Is.EqualTo(SectionAxes.Y));
                Assert.That(DetectorViewPanelEditor.Toggled(SectionAxes.Y, SectionAxes.Z), Is.EqualTo(SectionAxes.YZ));
                Assert.That(DetectorViewPanelEditor.Toggled(SectionAxes.YZ, SectionAxes.Y), Is.EqualTo(SectionAxes.Z));
                Assert.That(DetectorViewPanelEditor.Toggled(SectionAxes.XY, SectionAxes.Z), Is.EqualTo(SectionAxes.YZ));
                Assert.That(DetectorViewPanelEditor.Toggled(SectionAxes.YZ, SectionAxes.X), Is.EqualTo(SectionAxes.ZX));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        /// <summary>
        /// A subsystem hidden from the Geometry window is passed through by picking — what is behind
        /// it is what is found — and stays hidden when the detector is built again.
        /// </summary>
        [Test]
        public void AHiddenSubsystemIsPassedThrough()
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                Assert.That(renderer.Rebuild().Loaded);
                string Met()
                {
                    // From outside along -x through the axis: the shell (r 42), the ring (r 30), the rod (r 8).
                    return renderer.Pick(new Vec3(200, 0, 0), new Vec3(-1, 0, 0), out DetectorRenderer.Hit hit) ? renderer.Subsystems[hit.Subsystem].Name : "nothing";
                }
                int Index(string name)
                {
                    for (int k = 0; k < renderer.Subsystems.Count; k++)
                        if (renderer.Subsystems[k].Name.StartsWith(name)) return k;
                    return -1;
                }
                Assert.That(Met(), Does.StartWith("shell"));
                int version = renderer.VisibilityVersion;
                renderer.SetSubsystemVisible(Index("shell"), false);
                Assert.That(renderer.VisibilityVersion, Is.GreaterThan(version));
                Assert.That(renderer.Subsystems[Index("shell")].Hidden);
                Assert.That(Met(), Does.StartWith("ring"), "the shell is hidden: the ring behind it is met");
                renderer.SetSubsystemVisible(Index("ring"), false);
                Assert.That(Met(), Does.StartWith("rod"));

                // Built again (as a change of level does): what was hidden is still hidden.
                Assert.That(renderer.Rebuild().Loaded);
                Assert.That(renderer.Subsystems[Index("shell")].Hidden && renderer.Subsystems[Index("ring")].Hidden);
                Assert.That(Met(), Does.StartWith("rod"));
                renderer.ShowAllSubsystems();
                Assert.That(Met(), Does.StartWith("shell"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        /// <summary>
        /// A camera without perspective has no eye: the Scene view parks it wherever suits the
        /// editor, and a cut measured from there cut nothing at all over the whole of its slider.
        /// Its cut is a depth into the detector, the same wherever along its view the camera is.
        /// </summary>
        [Test]
        public void AnOrthographicCamerasCutIsADepthIntoTheDetector()
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                DetectorRenderer.Report report = renderer.Rebuild();
                Assert.That(report.Loaded, report.Error);
                var view = host.AddComponent<DetectorView>();
                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = 1f;
                cameraObject.transform.rotation = UnityEngine.Quaternion.LookRotation(UnityEngine.Vector3.right);
                view.CameraCut = true;
                view.CameraCutDistance = 0.25f;

                UnityEngine.Bounds bounds = report.WorldBounds;
                float last = float.NaN;
                // Far in front of the detector, just in front of it, and in the middle of it.
                foreach (float x in new[] { bounds.min.x - 16f, bounds.min.x - 0.1f, bounds.center.x })
                {
                    cameraObject.transform.position = new UnityEngine.Vector3(x, 0.1f, -0.2f);
                    view.CameraCutRange(camera, out float from, out float depth);
                    Assert.That(from, Is.EqualTo(bounds.min.x - x).Within(1e-4), "measured from the detector's nearest point along the view");
                    Assert.That(depth, Is.EqualTo(bounds.size.x).Within(1e-4), "and the detector is that deep");
                    float plane = x + view.CutsFor(camera).CameraCut.y; // where the plane is, in the world
                    Assert.That(plane, Is.EqualTo(bounds.min.x + 0.25f).Within(1e-4), $"camera at x = {x}");
                    if (!float.IsNaN(last)) Assert.That(plane, Is.EqualTo(last).Within(1e-4), "the same plane wherever the camera is along its view");
                    last = plane;
                }
                // World x is the detector's -x: the view enters the detector at its largest x.
                double entry = report.DetectorMax.X;
                Assert.That(view.IsCutAway(new Vec3(entry - 1, 0, 0), camera), "1 cm deep, with 25 cm removed");
                Assert.That(view.IsCutAway(new Vec3(entry - 26, 0, 0), camera), Is.False, "26 cm deep");
                view.CameraCutDistance = 0f;
                Assert.That(view.IsCutAway(new Vec3(entry - 0.1, 0, 0), camera), Is.False, "a depth of nothing cuts nothing");

                // With perspective there is an eye, and the cut is so far in front of it.
                camera.orthographic = false;
                camera.nearClipPlane = 0.05f; // nothing nearer than that is drawn, so the cut is never nearer
                view.CameraCutDistance = 0.25f;
                Assert.That(view.CutsFor(camera).CameraCut.y, Is.EqualTo(0.25f).Within(1e-6));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        /// <summary>
        /// The outline of what a cut removed is drawn along that part's edges, never across its faces,
        /// however obliquely a face is seen. Its edges were once found by the distance along each
        /// pixel's ray — which curves across a flat face seen obliquely — and a whole face, seen at a
        /// grazing angle, came out filled with dashes.
        /// </summary>
        [Test]
        public void TheOutlineOfWhatIsCutAwayStaysOnItsEdgesAtAGrazingAngle()
        {
            // A slab 2 m square and 20 cm thick, its top half cut away: the removed part's nearest surface
            // is its top face, a plane wide enough to show whether it is filled.
            string slabGdml = Path.Combine(directory, "slab.gdml"), slabBundle = Path.Combine(directory, "slab.rvb");
            File.WriteAllText(slabGdml, Gdml
                .Replace(@"<tube name=""ring""", @"<box name=""slab"" x=""200"" y=""200"" z=""20"" lunit=""cm""/>" + "\n  " + @"<tube name=""ring""")
                .Replace(@"<volume name=""World"">", @"<volume name=""Slab""><materialref ref=""Silicon""/><solidref ref=""slab""/></volume>" + "\n  " + @"<volume name=""World"">")
                .Replace(@"<physvol name=""ring""><volumeref ref=""Ring""/></physvol>
   <physvol name=""rod""><volumeref ref=""Rod""/></physvol>
   <physvol name=""shell""><volumeref ref=""Shell""/></physvol>
   <physvol name=""block""><volumeref ref=""Block""/><position name=""blockp"" x=""52"" y=""52"" z=""-10"" unit=""cm""/><rotation name=""blockr"" z=""20"" unit=""deg""/></physvol>
   <physvol name=""mirrored""><volumeref ref=""Wedge""/><position name=""wedgep"" x=""-55"" y=""50"" z=""12"" unit=""cm""/><scale name=""wedges"" x=""1"" y=""1"" z=""-1""/></physvol>",
                         @"<physvol name=""slab""><volumeref ref=""Slab""/></physvol>"));
            BridgeResult conversion = Toolchain.RunBridge("convert", slabGdml, "--out", slabBundle);
            Assert.That(conversion.Ok, conversion.Error + "\n" + conversion.Stderr);

            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var image = new UnityEngine.RenderTexture(320, 240, 24, UnityEngine.RenderTextureFormat.ARGB32);
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = slabBundle;
                renderer.VisLevel = 3;
                Assert.That(renderer.Rebuild().Loaded);
                var view = host.AddComponent<DetectorView>();
                // The plane across z at +5 cm, removing what lies beyond: the slab's top face (z = 10 cm) is cut away whole.
                view.SectionAxes = SectionAxes.XY;
                view.PlaneOffset = 0.05f;
                view.FollowCamera = false;
                view.PlaneFlip = false;
                view.Sectional = true;
                view.OutlineRemoved = true;
                view.OutlineColour = new UnityEngine.Color(1f, 0f, 1f);
                view.OutlineOpacity = 1f;

                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                camera.fieldOfView = 40f;
                camera.nearClipPlane = 0.05f;
                camera.farClipPlane = 50f;
                camera.clearFlags = UnityEngine.CameraClearFlags.SolidColor;
                camera.backgroundColor = UnityEngine.Color.black;
                camera.targetTexture = image;
                cameraObject.transform.position = new UnityEngine.Vector3(2f, 0f, 1f);
                Assert.That(view.IsCutAway(new Vec3(30, 20, 9), camera), "the slab's top is cut away");
                Assert.That(view.IsCutAway(new Vec3(30, 20, 1), camera), Is.False, "and its bottom is not");
                // The face, seen from 45, 8 and 5 degrees above its plane, 3 m away (world z = detector z). At 320 x 240
                // and 40 degrees of view, a pixel there spans 2 to 3 % of the distance along the face, more
                // than the outline allows between neighbours of one surface: a test on distance alone fills the face.
                foreach (bool inner in new[] { false, true })
                {
                    view.OutlineInner = inner;
                    var outline = new List<int>();
                    foreach (float degrees in new[] { 45f, 8f, 5f })
                    {
                        float a = degrees * UnityEngine.Mathf.Deg2Rad;
                        var target = new UnityEngine.Vector3(0f, 0f, 0.10f);
                        cameraObject.transform.position = target + new UnityEngine.Vector3(3f * UnityEngine.Mathf.Cos(a), 0f, 3f * UnityEngine.Mathf.Sin(a));
                        cameraObject.transform.LookAt(target);
                        camera.Render();
                        UnityEngine.RenderTexture.active = image;
                        var read = new UnityEngine.Texture2D(image.width, image.height, UnityEngine.TextureFormat.RGB24, false);
                        read.ReadPixels(new UnityEngine.Rect(0, 0, image.width, image.height), 0, 0);
                        read.Apply();
                        UnityEngine.RenderTexture.active = null;
                        int magenta = 0;
                        foreach (UnityEngine.Color32 p in read.GetPixels32())
                            if (p.r > 180 && p.g < 80 && p.b > 180) magenta++;
                        UnityEngine.Object.DestroyImmediate(read);
                        outline.Add(magenta);
                    }
                    UnityEngine.Debug.Log($"RootView outline test{(inner ? " (inner lines too)" : "")}: outline pixels at 45, 8, 5 degrees: {string.Join(", ", outline)}");
                    Assert.That(outline[0], Is.GreaterThan(50), "the outline is drawn");
                    // Edges only: as the face turns edge-on its outline gets shorter, not fuller.
                    Assert.That(outline[1], Is.LessThanOrEqualTo(outline[0] * 1.2f), "at 8 degrees the face is not filled");
                    Assert.That(outline[2], Is.LessThanOrEqualTo(outline[0] * 1.2f), "nor at 5");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(host);
                image.Release();
                UnityEngine.Object.DestroyImmediate(image);
            }
        }
    

        [Test]
        public void EachSubsystemInsideWhatIsCutAwayHasItsOwnOutline()
        {
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var cameraObject = new UnityEngine.GameObject("RootView test camera") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var image = new UnityEngine.RenderTexture(480, 360, 24, UnityEngine.RenderTextureFormat.ARGB32);
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundleFile;
                renderer.VisLevel = 3;
                Assert.That(renderer.Rebuild().Loaded);
                var view = host.AddComponent<DetectorView>();
                // A quarter cut away about z, toward azimuth 0: of the shell, the ring inside it and the rod.
                view.SectionAxes = SectionAxes.Z;
                view.FollowCamera = false;
                view.OpeningDegrees = 90;
                view.ReferenceDegrees = -45;
                view.Sectional = true;
                view.OutlineRemoved = true;
                view.OutlineColour = new UnityEngine.Color(1f, 0f, 1f);
                view.OutlineOpacity = 1f;

                UnityEngine.Camera camera = cameraObject.AddComponent<UnityEngine.Camera>();
                camera.enabled = false;
                camera.fieldOfView = 40f;
                camera.nearClipPlane = 0.05f;
                camera.farClipPlane = 50f;
                camera.clearFlags = UnityEngine.CameraClearFlags.SolidColor;
                camera.backgroundColor = UnityEngine.Color.black;
                camera.targetTexture = image;
                // From the side that was cut away: what was removed of the shell lies in front of what was removed of the ring.
                UnityEngine.Vector3 toward = view.DirectionAtAzimuth(0);
                cameraObject.transform.position = toward * 2.5f + new UnityEngine.Vector3(0f, 0f, 0.9f);
                cameraObject.transform.LookAt(UnityEngine.Vector3.zero);
                Assert.That(view.IsCutAway(new Vec3(25, 0, 0), camera), "the ring is cut away there");
                Assert.That(view.IsCutAway(new Vec3(41, 0, 0), camera), "and the shell in front of it");

                var counts = new List<int>();
                foreach (bool inner in new[] { false, true })
                {
                    view.OutlineInner = inner;
                    camera.Render();
                    UnityEngine.RenderTexture.active = image;
                    var read = new UnityEngine.Texture2D(image.width, image.height, UnityEngine.TextureFormat.RGB24, false);
                    read.ReadPixels(new UnityEngine.Rect(0, 0, image.width, image.height), 0, 0);
                    read.Apply();
                    UnityEngine.RenderTexture.active = null;
                    int darker = 0; // the inner outlines: the outline's colour at 0.55 in linear light, about 196 of 255 on screen
                    foreach (UnityEngine.Color32 p in read.GetPixels32())
                        if (p.r > 165 && p.r < 228 && p.g < 60 && p.b > 165 && p.b < 228 && System.Math.Abs(p.r - p.b) < 30) darker++;
                    UnityEngine.Object.DestroyImmediate(read);
                    counts.Add(darker);
                }
                UnityEngine.Debug.Log($"RootView subsystem outline test: darker outline pixels without and with the inner outlines: {counts[0]}, {counts[1]}");
                Assert.That(counts[1], Is.GreaterThan(counts[0] + 100), "with them on, the ring and rod are outlined behind the shell");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(host);
                image.Release();
                UnityEngine.Object.DestroyImmediate(image);
            }
        }
    }
}
