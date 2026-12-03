using NUnit.Framework;
using RootView.EditorTools;

namespace RootView.Tests
{
    /// <summary>Files dropped on the view: what each is taken for.</summary>
    public sealed class FileDropTests
    {
        private const string Geometry = "var/data/epic_craterlake_10x100.root", Map = "var/data/fields/solenoid.BMap.txt", Magnets = "var/data/fields/epic_craterlake_10x100.fields.json", Events = "var/data/podio/plain.eicrecon.root";

        private static FileDrop.Role InScene(string path) => FileDrop.RoleOf(path, Geometry, Map, Magnets, Events);
        private static FileDrop.Role Anywhere(string path) => FileDrop.RoleOf(path, null, null, null, null);

        [Test]
        public void AFileWithTheNameTheSceneExpectsIsThatFileWhereverItComesFrom()
        {
            Assert.That(InScene("/Users/someone/Downloads/epic_craterlake_10x100.root"), Is.EqualTo(FileDrop.Role.Geometry));
            Assert.That(InScene("/Users/someone/Downloads/plain.eicrecon.root"), Is.EqualTo(FileDrop.Role.Events));
            Assert.That(InScene("/Volumes/Disk/solenoid.BMap.txt"), Is.EqualTo(FileDrop.Role.FieldMap));
            Assert.That(InScene("/tmp/epic_craterlake_10x100.fields.json"), Is.EqualTo(FileDrop.Role.Magnets));
        }

        [Test]
        public void OtherwiseTheExtensionSaysAndForARootFileItsName()
        {
            Assert.That(Anywhere("/data/atlas.gdml"), Is.EqualTo(FileDrop.Role.Geometry));
            Assert.That(Anywhere("/data/map.txt"), Is.EqualTo(FileDrop.Role.FieldMap));
            Assert.That(Anywhere("/data/magnets.json"), Is.EqualTo(FileDrop.Role.Magnets));
            Assert.That(Anywhere("/data/run12.edm4hep.root"), Is.EqualTo(FileDrop.Role.Events));
            Assert.That(Anywhere("/data/pythia8.eicrecon.root"), Is.EqualTo(FileDrop.Role.Events));
            Assert.That(Anywhere("/data/detector_geometry.root"), Is.EqualTo(FileDrop.Role.Geometry));
        }

        [Test]
        public void ARootFileThatDoesNotSayIsAskedAboutAndAnythingElseIsLeftAlone()
        {
            Assert.That(Anywhere("/data/output.root"), Is.EqualTo(FileDrop.Role.RootFile));
            Assert.That(Anywhere("/data/picture.png"), Is.EqualTo(FileDrop.Role.None));
            Assert.That(Anywhere(""), Is.EqualTo(FileDrop.Role.None));
        }
    }
}
