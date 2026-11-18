using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RootView.Bridge;
using RootView.EditorTools;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>
    /// A geometry's materials as ROOT holds them, changes to a geometry kept apart from its file,
    /// and the geometry written out again with the changes in it — read back, and found changed.
    /// </summary>
    public sealed class GeometryEditTests
    {
        private const string Gdml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<gdml>
 <define/>
 <materials>
  <element name=""Si"" formula=""Si"" Z=""14""><atom value=""28.086""/></element>
  <element name=""Fe"" formula=""Fe"" Z=""26""><atom value=""55.845""/></element>
  <element name=""C"" formula=""C"" Z=""6""><atom value=""12.011""/></element>
  <material name=""Silicon""><D value=""2.33""/><fraction n=""1"" ref=""Si""/></material>
  <material name=""Steel""><D value=""7.85""/><fraction n=""0.98"" ref=""Fe""/><fraction n=""0.02"" ref=""C""/></material>
 </materials>
 <solids>
  <box name=""worldBox"" x=""300"" y=""300"" z=""300"" lunit=""cm""/>
  <tube name=""layer"" rmin=""20"" rmax=""22"" z=""80"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <tube name=""yoke"" rmin=""60"" rmax=""90"" z=""120"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <box name=""plate"" x=""40"" y=""40"" z=""4"" lunit=""cm""/>
 </solids>
 <structure>
  <volume name=""Layer""><materialref ref=""Silicon""/><solidref ref=""layer""/></volume>
  <volume name=""Yoke""><materialref ref=""Steel""/><solidref ref=""yoke""/></volume>
  <volume name=""Plate""><materialref ref=""Silicon""/><solidref ref=""plate""/></volume>
  <volume name=""World""><materialref ref=""Silicon""/><solidref ref=""worldBox""/>
   <physvol name=""layer""><volumeref ref=""Layer""/></physvol>
   <physvol name=""yoke""><volumeref ref=""Yoke""/></physvol>
   <physvol name=""plate""><volumeref ref=""Plate""/><position name=""platep"" x=""0"" y=""0"" z=""100"" unit=""cm""/></physvol>
  </volume>
 </structure>
 <setup name=""Default"" version=""1.0""><world ref=""World""/></setup>
</gdml>";

        private string directory, source;

        [OneTimeSetUp]
        public void WriteGeometry()
        {
            Toolchain.Refresh();
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built");
            Assume.That(Toolchain.BridgeCapabilities.Has("geometryExport") && Toolchain.BridgeCapabilities.Has("geometryEdits") && Toolchain.BridgeCapabilities.Has("materialList"),
                "the bridge was built before it could export and edit a geometry, or this ROOT has no GDML: rebuild it");
            directory = Path.Combine(Path.GetTempPath(), "rootview-edit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            source = Path.Combine(directory, "small.gdml");
            File.WriteAllText(source, Gdml);
        }

        [OneTimeTearDown]
        public void RemoveFiles()
        {
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static MaterialInfo Named(List<MaterialInfo> all, string name) => all.Find(m => m.Name == name);

        [Test]
        public void MaterialsComeFromRootWithWhatTheyAreMadeOf()
        {
            List<MaterialInfo> all = new GeometryEdits().MaterialList(source, out string problem);
            Assert.That(problem, Is.Null);
            MaterialInfo steel = Named(all, "Steel"), silicon = Named(all, "Silicon");
            Assert.That(steel, Is.Not.Null);
            Assert.That(steel.Density, Is.EqualTo(7.85).Within(1e-9));
            Assert.That(steel.Elements.Count, Is.EqualTo(2));
            Assert.That(steel.Elements[0].fraction + steel.Elements[1].fraction, Is.EqualTo(1).Within(1e-9));
            Assert.That(steel.Composition, Does.Contain("98 %").And.Contain("2 %"));
            // Iron's radiation length is 1.757 cm; two per cent of carbon makes it a little longer.
            Assert.That(steel.RadiationLengthCm, Is.EqualTo(1.78).Within(0.05));
            Assert.That(steel.Volumes, Is.EqualTo(1), "the yoke");
            Assert.That(silicon.Volumes, Is.EqualTo(3), "the layer, the plate and the world");
            Assert.That(silicon.RadiationLengthCm, Is.EqualTo(9.37).Within(0.05));
        }

        [Test]
        public void AChangedGeometryIsWrittenOutChanged()
        {
            // As it is: three parts, read back the same.
            string plain = Path.Combine(directory, "plain.gdml");
            GeometryEdits.ExportResult first = new GeometryEdits().Export(source, plain);
            Assert.That(first.Ok, first.Problem);
            Assert.That(first.Parts, Is.EqualTo(3));
            Assert.That(Drawn(plain), Is.EqualTo(3), "the exported file shows the same three solids");

            // The layer given steel, the plate left out (as a hidden part is), and a name that is not there.
            var edits = new GeometryEdits();
            edits.Materials["Layer"] = "Steel";
            edits.Materials["NoSuchVolume"] = "Steel";
            string changed = Path.Combine(directory, "changed.gdml");
            GeometryEdits.ExportResult second = edits.Export(source, changed, new[] { "plate" });
            Assert.That(second.Ok, second.Problem);
            Assert.That(second.Parts, Is.EqualTo(2));
            Assert.That(second.Removed, Is.EquivalentTo(new[] { "plate" }));
            Assert.That(second.MaterialsChanged, Is.EqualTo(1));
            Assert.That(second.NotFound, Has.Count.EqualTo(1).And.Some.Contains("NoSuchVolume"), "what could not be done is said");
            UnityEngine.Debug.Log("RootView geometry test — " + second);

            // Read back by ROOT from the file it wrote: two solids, and two volumes of steel.
            Assert.That(Drawn(changed), Is.EqualTo(2));
            List<MaterialInfo> after = new GeometryEdits().MaterialList(changed, out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(Named(after, "Steel").Volumes, Is.EqualTo(2), "the yoke and now the layer");
            Assert.That(Named(after, "Silicon").Volumes, Is.EqualTo(1), "only the world is left of silicon");

            // The source itself is as it was.
            Assert.That(File.ReadAllText(source), Is.EqualTo(Gdml));

            // The changes are a file of their own: saved, read back the same.
            string kept = Path.Combine(directory, "small.edits.json");
            edits.Save(kept);
            GeometryEdits read = GeometryEdits.Load(kept);
            Assert.That(read.Materials["Layer"], Is.EqualTo("Steel"));
            Assert.That(read.IsEmpty, Is.False);

            // Other formats: a ROOT file that ROOT reads back as the same geometry.
            string asRoot = Path.Combine(directory, "changed.root");
            Assert.That(edits.Export(source, asRoot, new[] { "plate" }).Ok);
            Assert.That(Drawn(asRoot), Is.EqualTo(2));
        }

        /// <summary>
        /// A part moved in the scene — by the move tool, which is to say by its object's transform, or
        /// by number — is moved in the geometry: it is picked where it now is, stays moved when the
        /// detector is built again, and is written out moved.
        /// </summary>
        [Test]
        public void APartMovedInTheSceneIsMovedInTheGeometry()
        {
            string bundle = Path.Combine(directory, "small-for-moving.rvb");
            Assert.That(Toolchain.RunBridge("convert", source, "--out", bundle).Ok);
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundle;
                renderer.VisLevel = 3;
                Assert.That(renderer.Rebuild().Loaded);
                int plate = -1;
                for (int i = 0; i < renderer.Subsystems.Count; i++)
                    if (renderer.Subsystems[i].Name.StartsWith("plate")) plate = i;
                Assert.That(plate, Is.GreaterThanOrEqualTo(0));
                UnityEngine.GameObject part = renderer.ObjectOf(plate);
                Assert.That(part, Is.Not.Null);
                Assert.That(part.GetComponent<DetectorPart>().Subsystem, Is.SameAs(renderer.Subsystems[plate]), "the part's object carries its component");

                // The plate is at z = 100 cm: a ray down the axis meets it at 98.
                RootView.Physics.Vec3 along = new RootView.Physics.Vec3(0, 0, 1);
                Assert.That(renderer.Pick(new RootView.Physics.Vec3(0, 0, 0), along, out DetectorRenderer.Hit hit) && hit.Subsystem == plate);
                Assert.That(hit.Distance, Is.EqualTo(98).Within(1e-6));

                // Moved as the move tool moves it: its object's position, in metres, mirrored in x.
                part.transform.localPosition = new UnityEngine.Vector3(-0.10f, 0f, 0.25f);
                part.transform.localScale = new UnityEngine.Vector3(2f, 1f, 1f);
                part.SendMessage("Update");
                RootView.Physics.Vec3 moved = renderer.Subsystems[plate].Moved;
                Assert.That(moved.X, Is.EqualTo(10).Within(1e-4), "the detector's +x is the scene's -x");
                Assert.That(moved.Z, Is.EqualTo(25).Within(1e-4));
                Assert.That(part.transform.localScale, Is.EqualTo(UnityEngine.Vector3.one), "a part is not stretched: ROOT would need another solid");
                Assert.That(renderer.Pick(new RootView.Physics.Vec3(10, 0, 0), along, out hit) && hit.Subsystem == plate);
                Assert.That(hit.Distance, Is.EqualTo(123).Within(1e-4), "it is picked where it now is");

                // Built again: still moved. An exploded view's displacement is another thing, and adds to it.
                Assert.That(renderer.Rebuild().Loaded);
                Assert.That(renderer.Subsystems[plate].Moved.Z, Is.EqualTo(25).Within(1e-4));
                renderer.SetSubsystemOffset(plate, new RootView.Physics.Vec3(0, 0, 40));
                Assert.That(renderer.Subsystems[plate].Offset.Z, Is.EqualTo(65).Within(1e-4));
                Assert.That(renderer.Subsystems[plate].Moved.Z, Is.EqualTo(25).Within(1e-4), "looking at it exploded does not change where it is");
                renderer.SetSubsystemOffset(plate, RootView.Physics.Vec3.Zero);

                // Turned with the rotate tool: a quarter turn about the detector's y takes the plate from +z to +x.
                renderer.SetSubsystemMoved(plate, RootView.Physics.Vec3.Zero);
                part = renderer.ObjectOf(plate); // the rebuild made the part's object anew
                RootView.Physics.Rotation3 quarter = RootView.Physics.Rotation3.About(new RootView.Physics.Vec3(0, 1, 0), 90);
                part.transform.localRotation = DetectorFrame.Rotation(quarter);
                part.SendMessage("Update");
                Assert.That(renderer.Subsystems[plate].Turned.Equals(quarter, 1e-5), "the object's rotation is the part's turn, through the mirror");
                Assert.That(renderer.Pick(new RootView.Physics.Vec3(0, 0, 0), new RootView.Physics.Vec3(1, 0, 0), out hit, null, plate), "picked where it now is, along +x");
                Assert.That(hit.Distance, Is.EqualTo(98).Within(1e-4));
                Assert.That(hit.Point.X, Is.EqualTo(98).Within(1e-4));
                Assert.That(renderer.Pick(new RootView.Physics.Vec3(0, 0, 0), along, out hit, null, plate), Is.False, "and no longer along +z");
                Assert.That(renderer.Rebuild().Loaded);
                Assert.That(renderer.Subsystems[plate].Turned.Equals(quarter, 1e-5), "still turned after a rebuild");
                var turnedEdits = new GeometryEdits();
                turnedEdits.Turns[renderer.Subsystems[plate].Name] = quarter.ToArray();
                turnedEdits.Moves[renderer.Subsystems[plate].Name] = new double[] { 0, 0, 5 };
                string turnedFile = Path.Combine(directory, "turned.gdml");
                GeometryEdits.ExportResult turnedDone = turnedEdits.Export(source, turnedFile);
                Assert.That(turnedDone.Ok, turnedDone.Problem);
                Assert.That(turnedDone.Turned, Is.EqualTo(1));
                string turnedBundle = Path.Combine(directory, "turned.rvb");
                Assert.That(Toolchain.RunBridge("convert", turnedFile, "--out", turnedBundle).Ok);
                renderer.SetSubsystemTurned(plate, RootView.Physics.Rotation3.Identity);
                renderer.BundlePath = turnedBundle;
                Assert.That(renderer.Rebuild().Loaded);
                for (int i = 0; i < renderer.Subsystems.Count; i++)
                    if (renderer.Subsystems[i].Name.StartsWith("plate")) plate = i;
                DetectorRenderer.Subsystem turnedRead = renderer.Subsystems[plate];
                Assert.That(0.5 * (turnedRead.Min.X + turnedRead.Max.X), Is.EqualTo(100).Within(1e-3), "the exported plate is turned onto +x");
                Assert.That(0.5 * (turnedRead.Min.Z + turnedRead.Max.Z), Is.EqualTo(5).Within(1e-3), "and then moved 5 cm along z");
                renderer.BundlePath = bundle;
                Assert.That(renderer.Rebuild().Loaded);
                for (int i = 0; i < renderer.Subsystems.Count; i++)
                    if (renderer.Subsystems[i].Name.StartsWith("plate")) plate = i;

                // Written out moved, and read back there.
                var edits = new GeometryEdits();
                edits.Moves[renderer.Subsystems[plate].Name] = new[] { moved.X, moved.Y, moved.Z };
                string movedFile = Path.Combine(directory, "moved.gdml");
                GeometryEdits.ExportResult done = edits.Export(source, movedFile);
                Assert.That(done.Ok, done.Problem);
                Assert.That(done.Moved, Is.EqualTo(1));
                string movedBundle = Path.Combine(directory, "moved.rvb");
                Assert.That(Toolchain.RunBridge("convert", movedFile, "--out", movedBundle).Ok);
                renderer.SetSubsystemMoved(plate, RootView.Physics.Vec3.Zero);
                renderer.BundlePath = movedBundle;
                Assert.That(renderer.Rebuild().Loaded);
                for (int i = 0; i < renderer.Subsystems.Count; i++)
                    if (renderer.Subsystems[i].Name.StartsWith("plate")) plate = i;
                DetectorRenderer.Subsystem read = renderer.Subsystems[plate];
                Assert.That(0.5 * (read.Min.Z + read.Max.Z), Is.EqualTo(125).Within(1e-3), "the exported geometry has the plate 25 cm further along z");
                Assert.That(0.5 * (read.Min.X + read.Max.X), Is.EqualTo(10).Within(1e-3));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                // Moving and turning the part in the scene wrote the geometry's changes, kept by its file's name: not left for the next run.
                if (File.Exists(GeometryEdits.PathFor(source))) File.Delete(GeometryEdits.PathFor(source));
            }
        }

        // How many solids a geometry file shows when it is opened as any other is.
        private int Drawn(string geometry)
        {
            string bundle = Path.Combine(directory, Path.GetFileName(geometry) + ".rvb");
            BridgeResult conversion = Toolchain.RunBridge("convert", geometry, "--out", bundle);
            Assert.That(conversion.Ok, conversion.Error + "\n" + conversion.Stderr);
            var host = new UnityEngine.GameObject("RootView test detector") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                var renderer = host.AddComponent<DetectorRenderer>();
                renderer.BundlePath = bundle;
                renderer.VisLevel = 3;
                DetectorRenderer.Report report = renderer.Rebuild();
                Assert.That(report.Loaded, report.Error);
                return (int)report.SolidsDrawn;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }
    }
}
