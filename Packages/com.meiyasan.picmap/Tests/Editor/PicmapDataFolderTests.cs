using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Picmap.Tests
{
    /// <summary>The data folder: one named but not on this machine is said so; one that is there without its
    /// index.json says that instead; a file:// address reads the folder as its path does. Started from zero, the
    /// data folder is read as ever, the live points are taken away and the dataset's own points hidden; the data
    /// used again shows them. The Start Empty field alone only hides or shows the points: the live ones stay. An Undo
    /// puts the start from zero back and a Redo takes it away.</summary>
    public class PicmapDataFolderTests
    {
        GameObject go;
        string dir;

        [SetUp] public void Make() { dir = Path.Combine(Path.GetTempPath(), "picmap_data_" + System.Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); }

        [TearDown]
        public void Clean()
        {
            if (go != null) Object.DestroyImmediate(go);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        // a viewer reading `root` (in the editor a folder on this machine is read at once)
        PicmapViewer Viewer(string root)
        {
            go = new GameObject("Picmap test viewer");
            var v = go.AddComponent<PicmapViewer>();
            v.dataRoot = root;
            v.dataset = "";
            v.Reload();
            return v;
        }

        // a data folder whose index.json lists no dataset
        string DataFolder(string name)
        {
            string root = Path.Combine(dir, name);
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "index.json"), "{\"datasets\":[]}");
            return root;
        }

        // what the viewer's next tick does with its fields changed (a test runs no editor frame)
        static void ApplyFields(PicmapViewer v)
        {
            MethodInfo apply = typeof(PicmapViewer).GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Assert.IsNotNull(apply, "the viewer applies its fields in Apply");
            apply.Invoke(v, null);
        }

        [Test]
        public void AFolderNotOnThisMachineIsMissing()
        {
            var v = Viewer(Path.Combine(dir, "not_here"));
            Assert.IsTrue(v.DataMissing, "the folder named is not there");
            StringAssert.Contains("not on this machine", v.Error);
            Assert.IsNull(v.Datasets);
        }

        [Test]
        public void AFolderThereWithoutItsIndexIsNotMissing()
        {
            string own = Path.Combine(dir, "glitches");
            Directory.CreateDirectory(own);
            File.WriteAllText(Path.Combine(own, "dataset.json"), "{}");
            var v = Viewer(own);
            Assert.IsFalse(v.DataMissing, "the folder is on this machine");
            StringAssert.Contains("no index.json", v.Error);
            StringAssert.Contains("one dataset's own folder", v.Error, "its dataset.json says what it is");
            StringAssert.DoesNotContain("not on this machine", v.Error);

            string bare = Path.Combine(dir, "empty");
            Directory.CreateDirectory(bare);
            v.dataRoot = bare;
            v.Reload();
            Assert.IsFalse(v.DataMissing);
            StringAssert.Contains("no index.json", v.Error);
            StringAssert.DoesNotContain("dataset's own folder", v.Error, "no dataset.json in it");
        }

        [Test]
        public void AFileAddressReadsTheFolder()
        {
            string root = DataFolder("data");
            var v = Viewer("file://" + root.Replace('\\', '/'));
            Assert.IsFalse(v.DataMissing, "the folder the address names is there");
            Assert.IsTrue(string.IsNullOrEmpty(v.Error), v.Error);
            Assert.IsNotNull(v.Datasets, "its index.json was read");
            Assert.AreEqual(0, v.Datasets.Length);
            Assert.AreEqual(Path.GetFullPath(root), Path.GetFullPath(v.DataFolder), "the folder as a path, not as the address");
        }

        [Test]
        public void StartFromZeroHidesThePointsAndKeepsTheData()
        {
            string root = DataFolder("data");
            var v = Viewer(root);
            Assert.IsNotNull(v.Datasets);
            v.AddLive("before", "umap2", Vector3.zero);

            v.StartFromZero();
            Assert.IsTrue(v.startEmpty);
            Assert.AreEqual(0, v.Live.Count, "the live points taken away at once");
            v.AddLive("after", "umap2", Vector3.one);            // a detection that comes before the next tick
            ApplyFields(v);
            Assert.IsTrue(v.itemsHidden, "the dataset's own points hidden");
            Assert.AreEqual(1, v.Live.Count, "what came after the start is kept");
            Assert.IsNotNull(v.Datasets, "the data folder is still read: its maps are where the detections go");
            Assert.IsFalse(v.DataMissing);
            Assert.IsTrue(string.IsNullOrEmpty(v.Error), v.Error);

            PicIndexEntry[] read = v.Datasets;
            v.ShowData();
            Assert.IsFalse(v.startEmpty, "back to the data");
            ApplyFields(v);
            Assert.IsFalse(v.itemsHidden, "the points shown again");
            Assert.AreEqual(1, v.Live.Count, "the live detections stay");
            Assert.AreSame(read, v.Datasets, "nothing read again");

            v.StartFromZero();
            ApplyFields(v);
            Assert.IsTrue(v.itemsHidden);
            v.UseData(root, "");
            Assert.IsFalse(v.startEmpty, "the data used: the start from zero ends");
            ApplyFields(v);
            Assert.IsFalse(v.itemsHidden, "the points shown again");
            Assert.IsNotNull(v.Datasets);
            Assert.AreNotSame(read, v.Datasets, "the index read again");
        }

        [Test]
        public void TheFieldTurnedOnAndOffHidesAndShowsThePoints()
        {
            var v = Viewer(DataFolder("data"));
            v.AddLive("before", "umap2", Vector3.zero);
            v.startEmpty = true;                                 // as the Inspector, or a script, sets it
            ApplyFields(v);
            Assert.IsTrue(v.itemsHidden);
            Assert.AreEqual(1, v.Live.Count, "the field alone takes no live point away: Start from zero does");
            v.startEmpty = false;
            ApplyFields(v);
            Assert.IsFalse(v.itemsHidden);
        }

        [Test]
        public void AnUndoPutsTheStartBackAndARedoTakesItAway()
        {
            var v = Viewer(DataFolder("data"));
            v.StartFromZero();
            ApplyFields(v);
            v.AddLive("a", "umap2", Vector3.zero);

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(v, "Picmap back to the data");    // as the Inspector's "Back to the data" does
            v.ShowData();
            Undo.FlushUndoRecordObjects();
            ApplyFields(v);
            Assert.IsFalse(v.itemsHidden, "back to the data");
            Assert.AreEqual(1, v.Live.Count, "back to the data keeps the live points");

            // (Unity reads the viewer back on an Undo and enables it again, which starts its map clean - its index read
            // again, its live points gone - as after any Undo on it: what the start from zero does is checked here.)
            PicIndexEntry[] read = v.Datasets;
            Undo.PerformUndo();
            Assert.IsTrue(v.startEmpty, "the undo puts the start from zero back");
            Assert.AreNotSame(read, v.Datasets, "the viewer enabled again by the undo");
            ApplyFields(v);
            Assert.IsTrue(v.itemsHidden, "the points hidden again");

            Undo.PerformRedo();
            Assert.IsFalse(v.startEmpty, "the redo is back to the data");
            ApplyFields(v);
            Assert.IsFalse(v.itemsHidden, "the points shown again");
            Undo.ClearUndo(v);
        }
    }
}
