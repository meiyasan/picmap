using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Picmap.Tests
{
    /// <summary>The .picmap: written from a data folder, opened into another, the same files; what is left out; a
    /// file written over only once the new one is whole; a dataset's reference brought along; opened again over what
    /// is there (what was made there kept, a reference already there kept as it is); nothing written outside the
    /// folder it is opened into, nor anything touched by a pack that is refused or damaged.</summary>
    public class PicmapPackTests
    {
        string dir;

        [SetUp] public void Make() { dir = Path.Combine(Path.GetTempPath(), "picmap_pack_" + System.Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); }
        [TearDown] public void Clean() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        // a data folder: index.json and the datasets named, each with its dataset.json, a map, an atlas, full
        // pictures, a copy kept before an edit and a system file
        string DataFolder(string name, params (string folder, string reference)[] datasets)
        {
            string root = Path.Combine(dir, name);
            Directory.CreateDirectory(root);
            var entries = new List<PicIndexEntry>();
            foreach (var (folder, reference) in datasets)
            {
                string d = Path.Combine(root, folder);
                Directory.CreateDirectory(Path.Combine(d, "maps"));
                Directory.CreateDirectory(Path.Combine(d, "full", "item1"));
                File.WriteAllText(Path.Combine(d, "dataset.json"), "{\"format\":1,\"folder\":\"" + folder + "\",\"n\":3,\"atlases\":[{\"file\":\"atlas_0.png\",\"columns\":2,\"count\":3,\"tile\":8}]" + (reference != null ? ",\"reference\":\"" + reference + "\"" : "") + "}");
                File.WriteAllBytes(Path.Combine(d, "maps", "umap2.bytes"), Enumerable.Range(0, 24).Select(i => (byte)i).ToArray());
                File.WriteAllBytes(Path.Combine(d, "atlas_0.png"), new byte[] { 137, 80, 78, 71, 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(d, "full", "item1", "Q1.png"), new byte[] { 137, 80, 78, 71, 9 });
                File.WriteAllText(Path.Combine(d, "dataset.json.bak"), "old");
                File.WriteAllText(Path.Combine(d, ".DS_Store"), "x");
                entries.Add(new PicIndexEntry { folder = folder, name = folder + " name", mode = "standard", n = 3, about = "about " + folder });
            }
            File.WriteAllText(Path.Combine(root, "index.json"), JsonUtility.ToJson(new PicIndex { datasets = entries.ToArray() }, true));
            return root;
        }

        // its entries but its note
        static List<string> Names(string pack)
        {
            using (var s = File.OpenRead(pack))
            using (var z = new ZipArchive(s, ZipArchiveMode.Read))
                return z.Entries.Select(e => e.FullName).Where(n => n != PicmapPackNote.Entry).OrderBy(n => n).ToList();
        }

        // every folder ("name/") and file under `folder`, by its path in it, with the file's bytes
        static SortedDictionary<string, byte[]> Snapshot(string folder)
        {
            var all = new SortedDictionary<string, byte[]>(System.StringComparer.Ordinal);
            foreach (string d in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories)) all[d.Substring(folder.Length + 1).Replace('\\', '/') + "/"] = new byte[0];
            foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) all[f.Substring(folder.Length + 1).Replace('\\', '/')] = File.ReadAllBytes(f);
            return all;
        }

        static void AssertSame(SortedDictionary<string, byte[]> before, SortedDictionary<string, byte[]> after, string message)
        {
            CollectionAssert.AreEqual(before.Keys.ToList(), after.Keys.ToList(), message);
            foreach (var kv in before) CollectionAssert.AreEqual(kv.Value, after[kv.Key], message + ": " + kv.Key);
        }

        // a .picmap of the index `index` and an entry for each of `entries`
        static void Pack(string path, string index, params string[] entries)
        {
            using (var s = new FileStream(path, FileMode.Create))
            using (var z = new ZipArchive(s, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("index.json").Open())) w.Write(index);
                foreach (string e in entries)
                    using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write("from the pack");
            }
        }

        // the entry `name` of the .picmap `pack` made unreadable: the first byte of its deflated data says a kind of
        // block deflate does not have (the third), which no inflater reads
        static void Damage(string pack, string name)
        {
            byte[] zip = File.ReadAllBytes(pack);
            byte[] wanted = System.Text.Encoding.UTF8.GetBytes(name);
            for (int at = 0; at + 30 + wanted.Length < zip.Length; at++)
            {
                if (zip[at] != 0x50 || zip[at + 1] != 0x4b || zip[at + 2] != 3 || zip[at + 3] != 4) continue;      // a local file header
                int nameLength = zip[at + 26] | zip[at + 27] << 8, extraLength = zip[at + 28] | zip[at + 29] << 8;
                if (nameLength != wanted.Length || !zip.Skip(at + 30).Take(nameLength).SequenceEqual(wanted)) continue;
                Assert.AreEqual(8, zip[at + 8] | zip[at + 9] << 8, name + " is deflated");
                zip[at + 30 + nameLength + extraLength] = 0xFF;
                File.WriteAllBytes(pack, zip);
                return;
            }
            Assert.Fail(name + " is not in " + pack);
        }

        [Test]
        public void MapsAndValuesOnlyLeaveEveryPictureOut()
        {
            string root = DataFolder("source", ("glitches", null));
            string pack = Path.Combine(dir, "bare.picmap");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false);
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes" }, Names(pack),
                "the maps and values; no thumbnail, no full picture, no .bak copy nor system file");
        }

        [Test]
        public void WrittenThenOpenedGivesTheSameFiles()
        {
            string root = DataFolder("source", ("glitches", null));
            string pack = Path.Combine(dir, "glitches.picmap");
            PicmapPack.Write(root, PicmapPack.Folders(root, "glitches"), pack, PicmapPack.Pictures.Thumbnails, false);
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes", "glitches/atlas_0.png" }, Names(pack),
                "the maps, values and thumbnails; not the full pictures, the .bak copy nor the system file");

            string into = Path.Combine(dir, "opened");
            List<string> folders = PicmapPack.Unpack(pack, into, false);
            CollectionAssert.AreEqual(new[] { "glitches" }, folders);
            foreach (string rel in new[] { "dataset.json", "maps/umap2.bytes", "atlas_0.png" })
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(root, "glitches", rel)), File.ReadAllBytes(Path.Combine(into, "glitches", rel)), rel);
            PicIndex index = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(into, "index.json")));
            Assert.AreEqual(1, index.datasets.Length);
            Assert.AreEqual("glitches name", index.datasets[0].name, "the dataset's entry as its data folder's index has it");
            Assert.AreEqual("about glitches", index.datasets[0].about);
        }

        [Test]
        public void FullPicturesOnlyWhenAsked()
        {
            string root = DataFolder("source", ("glitches", null));
            string pack = Path.Combine(dir, "full.picmap");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.All, false);
            CollectionAssert.Contains(Names(pack), "glitches/full/item1/Q1.png");
        }

        [Test]
        public void FullPicturesAreWhereTheDatasetSays()
        {
            string root = DataFolder("source", ("glitches", null));
            string d = Path.Combine(root, "glitches");
            Directory.Delete(Path.Combine(d, "full"), true);
            File.WriteAllText(Path.Combine(d, "dataset.json"), "{\"format\":1,\"folder\":\"glitches\",\"n\":3,\"atlases\":[{\"file\":\"atlas_0.png\",\"columns\":2,\"count\":3,\"tile\":8}],\"full_image_url\":\"pictures/{id}/{view}.png\"}");
            Directory.CreateDirectory(Path.Combine(d, "pictures", "item1"));
            File.WriteAllBytes(Path.Combine(d, "pictures", "item1", "Q1.png"), new byte[] { 137, 80, 78, 71, 9 });
            string none = Path.Combine(dir, "none.picmap"), thumbnails = Path.Combine(dir, "thumbnails.picmap"), all = Path.Combine(dir, "all.picmap");
            PicmapPack.Write(root, new[] { "glitches" }, none, PicmapPack.Pictures.None, false);
            PicmapPack.Write(root, new[] { "glitches" }, thumbnails, PicmapPack.Pictures.Thumbnails, false);
            PicmapPack.Write(root, new[] { "glitches" }, all, PicmapPack.Pictures.All, false);
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes" }, Names(none),
                "the full pictures are in pictures/, as its full_image_url says: left out with the thumbnails");
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes", "glitches/atlas_0.png" }, Names(thumbnails),
                "the thumbnails without the full pictures");
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes", "glitches/atlas_0.png", "glitches/pictures/item1/Q1.png" }, Names(all),
                "every picture");
        }

        [Test]
        public void WrittenOverAFileTakesItsPlace()
        {
            string root = DataFolder("source", ("glitches", null));
            string pack = Path.Combine(dir, "glitches.picmap");
            File.WriteAllText(pack, "an older file, not even a zip");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false);
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/maps/umap2.bytes" }, Names(pack), "the new one in its place");
            Assert.IsFalse(File.Exists(pack + ".part"), "nothing left beside it");
            CollectionAssert.IsEmpty(Directory.GetFiles(dir, "*.part", SearchOption.AllDirectories));
        }

        [Test]
        public void AnExportThatFailsLeavesTheFileThereAsItWas()
        {
            string root = DataFolder("source", ("glitches", null));
            string pack = Path.Combine(dir, "glitches.picmap");
            File.WriteAllText(pack, "the earlier export");
            // one of the dataset's files held open by another, so that it cannot be read partway through the export
            string map = Path.Combine(root, "glitches", "maps", "umap2.bytes");
            using (new FileStream(map, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                try
                {
                    using (File.OpenRead(map)) { }
                    Assert.Inconclusive("a file held open is read all the same here: no export can be made to fail so");
                }
                catch (IOException) { }
                Assert.Catch(() => PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false), "the map held open cannot be read");
            }
            Assert.AreEqual("the earlier export", File.ReadAllText(pack), "the file there is as it was");
            Assert.IsFalse(File.Exists(pack + ".part"), "nothing left beside it");
            CollectionAssert.IsEmpty(Directory.GetFiles(dir, "*.part", SearchOption.AllDirectories));
        }

        [Test]
        public void ADatasetBringsTheOneItIsPlacedOn()
        {
            string root = DataFolder("source", ("detections", "catalogue"), ("catalogue", null));
            CollectionAssert.AreEqual(new[] { "detections", "catalogue" }, PicmapPack.Folders(root, "detections"));
            CollectionAssert.AreEqual(new[] { "catalogue" }, PicmapPack.Folders(root, "catalogue"));
            string pack = Path.Combine(dir, "detections.picmap");
            PicmapPack.Write(root, PicmapPack.Folders(root, "detections"), pack, PicmapPack.Pictures.None, false);
            List<string> folders = PicmapPack.Unpack(pack, Path.Combine(dir, "opened"), false);
            CollectionAssert.AreEqual(new[] { "detections", "catalogue" }, folders, "the dataset first: it is the one shown");
        }

        [Test]
        public void OpenedAgainTakesThePacksFilesAndKeepsTheRest()
        {
            string into = Path.Combine(dir, "opened");
            string a = DataFolder("a", ("one", null)), b = DataFolder("b", ("two", null));
            string packA = Path.Combine(dir, "one.picmap"), packB = Path.Combine(dir, "two.picmap");
            PicmapPack.Write(a, new[] { "one" }, packA, PicmapPack.Pictures.None, false);
            PicmapPack.Write(b, new[] { "two" }, packB, PicmapPack.Pictures.None, false);
            PicmapPack.Unpack(packA, into, false);
            string one = Path.Combine(into, "one");
            File.WriteAllText(Path.Combine(one, "maps", "made_here.bytes"), "a map made here");
            File.WriteAllText(Path.Combine(one, "mappings.json"), "{\"made\":\"here\"}");
            File.WriteAllText(Path.Combine(one, "dataset.json"), "edited here");
            PicmapPack.Unpack(packB, into, false);
            // a newer pack of it: its entry in the index renamed
            PicIndex source = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(a, "index.json")));
            source.datasets[0].name = "one renamed";
            File.WriteAllText(Path.Combine(a, "index.json"), JsonUtility.ToJson(source, true));
            PicmapPack.Write(a, new[] { "one" }, packA, PicmapPack.Pictures.None, false);
            CollectionAssert.AreEqual(new[] { "one" }, PicmapPack.Unpack(packA, into, false));
            PicIndex index = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(into, "index.json")));
            CollectionAssert.AreEquivalent(new[] { "one", "two" }, index.datasets.Select(d => d.folder).ToArray(), "each once");
            Assert.AreEqual("one renamed", index.datasets.Single(d => d.folder == "one").name, "the dataset's entry is the pack's");
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(a, "one", "dataset.json")), File.ReadAllBytes(Path.Combine(one, "dataset.json")), "a file the pack has is the pack's");
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(a, "one", "maps", "umap2.bytes")), File.ReadAllBytes(Path.Combine(one, "maps", "umap2.bytes")));
            Assert.AreEqual("a map made here", File.ReadAllText(Path.Combine(one, "maps", "made_here.bytes")), "a map made here is kept");
            Assert.AreEqual("{\"made\":\"here\"}", File.ReadAllText(Path.Combine(one, "mappings.json")), "so are its mappings");
            Assert.IsTrue(File.Exists(Path.Combine(into, "two", "dataset.json")), "another dataset opened before is kept");
            CollectionAssert.AreEquivalent(new[] { "one", "two" }, Directory.GetDirectories(into).Select(Path.GetFileName).ToArray(), "no folder the files were taken out into is left");
        }

        [Test]
        public void TheThumbnailsKeptStayOnlyWhileTheItemsAreTheSame()
        {
            string root = DataFolder("source", ("glitches", null));
            string into = Path.Combine(dir, "opened"), pack = Path.Combine(dir, "glitches.picmap");
            string atlas = Path.Combine(into, "glitches", "atlas_0.png");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.Thumbnails, false);
            PicmapPack.Unpack(pack, into, false);
            Assert.IsTrue(File.Exists(atlas));
            // the same dataset, its maps and values only: the thumbnails opened before are its own still
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false);
            PicmapPack.Unpack(pack, into, false);
            Assert.IsTrue(File.Exists(atlas), "the same items: their thumbnails kept");
            // made again with another item: the tiles kept would be shown at the wrong points
            File.WriteAllText(Path.Combine(root, "glitches", "dataset.json"), "{\"format\":1,\"folder\":\"glitches\",\"n\":4,\"atlases\":[{\"file\":\"atlas_0.png\",\"columns\":2,\"count\":4,\"tile\":8}]}");
            File.WriteAllText(Path.Combine(into, "glitches", "mappings.json"), "{\"made\":\"here\"}");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false);
            PicmapPack.Unpack(pack, into, false);
            Assert.IsFalse(File.Exists(atlas), "other items: the thumbnails of the earlier ones taken away");
            Assert.IsTrue(File.Exists(Path.Combine(into, "glitches", "mappings.json")), "what was made here is kept all the same");
            StringAssert.Contains("\"n\":4", File.ReadAllText(Path.Combine(into, "glitches", "dataset.json")));
        }

        [Test]
        public void AnAtlasNamedOutsideTheFolderIsNotTouched()
        {
            string into = Path.Combine(dir, "opened");
            Directory.CreateDirectory(Path.Combine(into, "glitches"));
            string outside = Path.Combine(into, "outside.png");
            File.WriteAllText(outside, "not the dataset's");
            File.WriteAllText(Path.Combine(into, "glitches", "dataset.json"), "{\"n\":3,\"atlases\":[{\"file\":\"../outside.png\"}]}");
            string pack = Path.Combine(dir, "glitches.picmap");
            Pack(pack, "{\"datasets\":[{\"folder\":\"glitches\"}]}", "glitches/dataset.json");
            PicmapPack.Unpack(pack, into, false);
            Assert.IsTrue(File.Exists(outside), "only files in the dataset's own folder are taken away");
        }

        [Test]
        public void AReferenceAlreadyThereIsKeptAsItIs()
        {
            string root = DataFolder("source", ("detections", "catalogue"), ("catalogue", null));
            string into = Path.Combine(dir, "opened");
            string first = Path.Combine(dir, "catalogue.picmap");
            PicmapPack.Write(root, new[] { "catalogue" }, first, PicmapPack.Pictures.Thumbnails, false);
            PicmapPack.Unpack(first, into, false);
            string catalogue = Path.Combine(into, "catalogue");
            Assert.IsTrue(File.Exists(Path.Combine(catalogue, "atlas_0.png")), "opened with its thumbnails");
            File.WriteAllBytes(Path.Combine(catalogue, "atlas_1.png"), new byte[] { 137, 80, 78, 71, 4 });
            var before = Snapshot(catalogue);
            // the catalogue the next pack brings is another: its dataset.json and its entry changed
            File.WriteAllText(Path.Combine(root, "catalogue", "dataset.json"), "{\"format\":1,\"folder\":\"catalogue\",\"n\":2,\"atlases\":[{\"file\":\"atlas_0.png\",\"columns\":2,\"count\":2,\"tile\":8}]}");
            PicIndex source = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(root, "index.json")));
            source.datasets.Single(d => d.folder == "catalogue").name = "catalogue renamed";
            File.WriteAllText(Path.Combine(root, "index.json"), JsonUtility.ToJson(source, true));
            string second = Path.Combine(dir, "detections.picmap");
            PicmapPack.Write(root, PicmapPack.Folders(root, "detections"), second, PicmapPack.Pictures.None, false);
            CollectionAssert.Contains(Names(second), "catalogue/dataset.json", "the maps-only pack brings the catalogue");
            CollectionAssert.DoesNotContain(Names(second), "catalogue/atlas_0.png", "without its pictures");

            List<string> folders = PicmapPack.Unpack(second, into, false);
            CollectionAssert.AreEqual(new[] { "detections", "catalogue" }, folders, "the dataset first: it is the one shown");
            AssertSame(before, Snapshot(catalogue), "the catalogue opened before, with its pictures, is kept as it was");
            Assert.IsTrue(File.Exists(Path.Combine(into, "detections", "dataset.json")));
            PicIndex index = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(into, "index.json")));
            CollectionAssert.AreEquivalent(new[] { "catalogue", "detections" }, index.datasets.Select(d => d.folder).ToArray(), "each once");
            Assert.AreEqual("catalogue name", index.datasets.Single(d => d.folder == "catalogue").name, "and so is its entry");
        }

        [Test]
        public void NothingIsWrittenOutsideItsOwnFolder()
        {
            string into = Path.Combine(dir, "opened");
            Directory.CreateDirectory(Path.Combine(into, "y"));
            File.WriteAllText(Path.Combine(into, "y", "dataset.json"), "opened before");
            string pack = Path.Combine(dir, "bad.picmap");
            Pack(pack, "{\"datasets\":[{\"folder\":\"x\",\"name\":\"x\"}]}",
                "x/../../escaped.txt", "x/../../../escaped.txt", "x/../y/dataset.json", "x/dataset.json", "../escaped2.txt", "y/dataset.json");
            List<string> folders = PicmapPack.Unpack(pack, into, false);
            CollectionAssert.AreEqual(new[] { "x" }, folders);
            Assert.IsTrue(File.Exists(Path.Combine(into, "x", "dataset.json")));
            Assert.AreEqual("opened before", File.ReadAllText(Path.Combine(into, "y", "dataset.json")), "another dataset is not written into, from its folder or from another's");
            CollectionAssert.IsEmpty(Directory.GetFiles(dir, "escaped*", SearchOption.AllDirectories), "nothing outside");
            CollectionAssert.AreEquivalent(new[] { "x", "y" }, Directory.GetDirectories(into).Select(Path.GetFileName).ToArray(), "no folder the files were taken out into is left");
        }

        [Test]
        public void AFolderThatIsNotAPlainNameIsRefusedWithNothingTouched()
        {
            // what is there: datasets opened before, the index, a hidden folder; and a folder beside
            string into = Path.Combine(dir, "opened");
            foreach (string f in new[] { "x", "a", ".hidden" })
            {
                Directory.CreateDirectory(Path.Combine(into, f));
                File.WriteAllText(Path.Combine(into, f, "dataset.json"), "opened before");
            }
            File.WriteAllText(Path.Combine(into, "index.json"), "{\"datasets\":[{\"folder\":\"x\",\"name\":\"x\"},{\"folder\":\"a\",\"name\":\"a\"}]}");
            Directory.CreateDirectory(Path.Combine(dir, "beside"));
            File.WriteAllText(Path.Combine(dir, "beside", "keep.txt"), "kept");
            string[] bad = { "C:x", "x:y", "...", ".hidden", "a.", " a", "a/b", "..", "", "index.json" };
            string packs = Path.Combine(dir, "packs");
            Directory.CreateDirectory(packs);
            for (int i = 0; i < bad.Length; i++)          // each after a plain one, refused with it
                Pack(Path.Combine(packs, i + ".picmap"), "{\"datasets\":[{\"folder\":\"x\",\"name\":\"x\"},{\"folder\":\"" + bad[i] + "\",\"name\":\"bad\"}]}",
                    "x/dataset.json", bad[i] + "/dataset.json");
            var before = Snapshot(dir);
            for (int i = 0; i < bad.Length; i++)
            {
                string pack = Path.Combine(packs, i + ".picmap");
                var e = Assert.Throws<InvalidDataException>(() => PicmapPack.Unpack(pack, into, false), "\"" + bad[i] + "\" is refused");
                StringAssert.Contains("\"" + bad[i] + "\"", e.Message, "the message names it");
                AssertSame(before, Snapshot(dir), "nothing deleted nor written for \"" + bad[i] + "\"");
            }
        }

        [Test]
        public void AFolderNamedAsTheIndexIsRefused()
        {
            // the first pack opened into a data folder: no index.json there yet, for a folder of that name to take its place
            string into = Path.Combine(dir, "opened");
            string bad = Path.Combine(dir, "bad.picmap");
            foreach (string name in new[] { "index.json", "Index.JSON" })
            {
                Pack(bad, "{\"datasets\":[{\"folder\":\"" + name + "\",\"name\":\"bad\"}]}", name + "/dataset.json");
                var e = Assert.Throws<InvalidDataException>(() => PicmapPack.Unpack(bad, into, false), "\"" + name + "\" is refused");
                StringAssert.Contains("\"" + name + "\"", e.Message, "the message names it");
                Assert.IsFalse(Directory.Exists(into), "nothing made for \"" + name + "\"");
            }
            // a pack opened after it opens as any other
            string a = DataFolder("a", ("one", null));
            string pack = Path.Combine(dir, "one.picmap");
            PicmapPack.Write(a, new[] { "one" }, pack, PicmapPack.Pictures.None, false);
            CollectionAssert.AreEqual(new[] { "one" }, PicmapPack.Unpack(pack, into, false));
            Assert.IsTrue(File.Exists(Path.Combine(into, "index.json")), "its index is a file");
            PicIndex index = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(into, "index.json")));
            CollectionAssert.AreEqual(new[] { "one" }, index.datasets.Select(d => d.folder).ToArray());
        }

        [Test]
        public void ADamagedPackLeavesWhatWasOpenedAsItWas()
        {
            string a = DataFolder("a", ("one", null));
            string into = Path.Combine(dir, "opened");
            string pack = Path.Combine(dir, "one.picmap");
            PicmapPack.Write(a, new[] { "one" }, pack, PicmapPack.Pictures.None, false);
            PicmapPack.Unpack(pack, into, false);
            File.WriteAllText(Path.Combine(into, "one", "maps", "made_here.bytes"), "a map made here");
            var before = Snapshot(into);
            // a newer pack of it, every file changed, one of them damaged
            File.WriteAllText(Path.Combine(a, "one", "dataset.json"), "{\"format\":1,\"folder\":\"one\",\"n\":4}");
            File.WriteAllBytes(Path.Combine(a, "one", "maps", "umap2.bytes"), Enumerable.Range(0, 32).Select(i => (byte)(i * 7)).ToArray());
            PicmapPack.Write(a, new[] { "one" }, pack, PicmapPack.Pictures.None, false);
            Damage(pack, "one/maps/umap2.bytes");
            Assert.Catch(() => PicmapPack.Unpack(pack, into, false), "the damaged entry cannot be read");
            AssertSame(before, Snapshot(into), "the dataset opened before and the index are as they were, and no folder the files were taken out into is left");
        }

        // a dataset with two maps, two values, a feature space, components, neighbours, a map made here, an atlas and
        // full pictures, its dataset.json with a key Picmap does not know and numbers written as they were
        string FullDataset(string root, string folder)
        {
            string d = Path.Combine(root, folder);
            foreach (string sub in new[] { "maps", "fields", "features", Path.Combine("full", "item1") }) Directory.CreateDirectory(Path.Combine(d, sub));
            File.WriteAllText(Path.Combine(d, "dataset.json"), "{\n \"format\": 1,\n \"folder\": \"" + folder + "\",\n \"n\": 3,\n" +
                " \"maps\": [{\"name\": \"umap2\", \"dims\": 2, \"file\": \"maps/umap2.bytes\"}, {\"name\": \"umap3\", \"dims\": 3, \"file\": \"maps/umap3.bytes\"}],\n" +
                " \"fields\": [{\"name\": \"label\", \"type\": \"category\", \"file\": \"fields/label.bytes\"}, {\"name\": \"snr\", \"type\": \"float\", \"file\": \"fields/snr.bytes\"}],\n" +
                " \"features\": [{\"name\": \"latent\", \"dims\": 4, \"file\": \"features/latent.bytes\"}],\n" +
                " \"atlases\": [{\"file\": \"atlas_0.png\", \"columns\": 2, \"count\": 3, \"tile\": 8}],\n" +
                " \"full_image_url\": \"full/{id}/Q1.png\",\n \"default_map\": \"umap2\",\n \"default_color\": \"label\",\n" +
                " \"n_pcs\": 50,\n \"k_neighbors\": 10,\n \"scale\": 2.50,\n \"note\": \"caf\\u00e9\",\n \"extra\": {\"kept\": [1, 2.0e-3, true, null]}\n}\n");
            File.WriteAllText(Path.Combine(d, "ids.json"), "[\"a\",\"b\",\"c\"]");
            File.WriteAllText(Path.Combine(d, "mappings.json"), "{\"maps\":[{\"name\":\"mine\",\"dims\":2,\"file\":\"maps/mine.bytes\"}],\"features\":[]}");
            foreach (string f in new[] { "maps/umap2.bytes", "maps/umap3.bytes", "maps/mine.bytes", "fields/label.bytes", "fields/snr.bytes", "features/latent.bytes", "pcs.bytes", "neighbors.bytes", "notes.txt" })
                File.WriteAllBytes(Path.Combine(d, f), Enumerable.Range(0, 12).Select(i => (byte)(i + f.Length)).ToArray());
            File.WriteAllBytes(Path.Combine(d, "atlas_0.png"), new byte[] { 137, 80, 78, 71, 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(d, "full", "item1", "Q1.png"), new byte[] { 137, 80, 78, 71, 9 });
            File.WriteAllText(Path.Combine(d, ".DS_Store"), "x");
            return d;
        }

        string FullDataFolder(string name, params string[] folders)
        {
            string root = Path.Combine(dir, name);
            Directory.CreateDirectory(root);
            foreach (string f in folders) FullDataset(root, f);
            File.WriteAllText(Path.Combine(root, "index.json"), JsonUtility.ToJson(new PicIndex { datasets = folders.Select(f => new PicIndexEntry { folder = f, name = f + " name", mode = "standard", n = 3 }).ToArray() }, true));
            return root;
        }

        static string EntryText(string pack, string name)
        {
            using (var s = File.OpenRead(pack))
            using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            using (var r = new StreamReader(z.GetEntry(name).Open())) return r.ReadToEnd();
        }

        [System.Serializable] class Note { public string note; }

        static PicmapPackPart Part(PicmapPackDataset d, PicmapPackPart.Kind kind, string key = null)
        {
            PicmapPackPart p = d.parts.FirstOrDefault(x => x.kind == kind && (key == null || x.key == key));
            Assert.IsNotNull(p, kind + " " + key + " is a part of " + d.folder);
            return p;
        }

        [Test]
        public void ADatasetIsSeenPartByPart()
        {
            string root = FullDataFolder("data", "glitches");
            PicmapPackDataset d = PicmapPackChoice.FromFolder(root, new[] { "glitches" }).Dataset("glitches");
            CollectionAssert.AreEquivalent(new[] { "dataset.json", "ids.json", "mappings.json" }, Part(d, PicmapPackPart.Kind.Items).files);
            CollectionAssert.AreEqual(new[] { "umap2", "umap3", "mine" }, d.Of(PicmapPackPart.Kind.Map).Select(p => p.key).ToArray());
            Assert.IsTrue(Part(d, PicmapPackPart.Kind.Map, "mine").madeHere, "the map listed in mappings.json is made here");
            CollectionAssert.AreEqual(new[] { "label", "snr" }, d.Of(PicmapPackPart.Kind.Value).Select(p => p.key).ToArray());
            CollectionAssert.AreEqual(new[] { "features/latent.bytes" }, Part(d, PicmapPackPart.Kind.Feature, "latent").files);
            CollectionAssert.AreEqual(new[] { "atlas_0.png" }, Part(d, PicmapPackPart.Kind.Thumbnails).files);
            CollectionAssert.AreEqual(new[] { "full/item1/Q1.png" }, Part(d, PicmapPackPart.Kind.FullPictures).files);
            CollectionAssert.AreEqual(new[] { "pcs.bytes" }, Part(d, PicmapPackPart.Kind.Components).files);
            CollectionAssert.AreEqual(new[] { "neighbors.bytes" }, Part(d, PicmapPackPart.Kind.Neighbours).files);
            CollectionAssert.AreEqual(new[] { "notes.txt" }, Part(d, PicmapPackPart.Kind.Other, "notes.txt").files);
            Assert.IsFalse(d.parts.Any(p => p.files.Contains(".DS_Store")), "a system file is in no part");
            Assert.IsTrue(Part(d, PicmapPackPart.Kind.Thumbnails).on, "thumbnails taken at first");
            Assert.IsFalse(Part(d, PicmapPackPart.Kind.FullPictures).on, "full pictures left out at first");
            Assert.AreEqual(12, Part(d, PicmapPackPart.Kind.Map, "umap3").bytes);
        }

        [Test]
        public void WithNothingLeftOutItsDatasetJsonIsAsItWas()
        {
            string root = FullDataFolder("data", "glitches");
            string pack = Path.Combine(dir, "all.picmap");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "glitches" });
            c.Pictures(PicmapPack.Pictures.All);
            PicmapPack.Write(root, c, pack, false);
            Assert.AreEqual(File.ReadAllText(Path.Combine(root, "glitches", "dataset.json")), EntryText(pack, "glitches/dataset.json"), "byte for byte");
            Assert.AreEqual(File.ReadAllText(Path.Combine(root, "glitches", "mappings.json")), EntryText(pack, "glitches/mappings.json"));
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/ids.json", "glitches/mappings.json", "glitches/maps/umap2.bytes", "glitches/maps/umap3.bytes",
                "glitches/maps/mine.bytes", "glitches/fields/label.bytes", "glitches/fields/snr.bytes", "glitches/features/latent.bytes", "glitches/pcs.bytes", "glitches/neighbors.bytes",
                "glitches/notes.txt", "glitches/atlas_0.png", "glitches/full/item1/Q1.png" }, Names(pack));
        }

        [Test]
        public void WhatIsLeftOutIsNeitherWrittenNorNamed()
        {
            string root = FullDataFolder("data", "glitches");
            string pack = Path.Combine(dir, "some.picmap");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "glitches" });
            PicmapPackDataset d = c.Dataset("glitches");
            Part(d, PicmapPackPart.Kind.Map, "umap2").on = false;          // the default map
            Part(d, PicmapPackPart.Kind.Map, "mine").on = false;           // made here
            Part(d, PicmapPackPart.Kind.Value, "label").on = false;        // the default colouring
            Part(d, PicmapPackPart.Kind.Feature, "latent").on = false;
            Part(d, PicmapPackPart.Kind.Components).on = false;
            Part(d, PicmapPackPart.Kind.Other, "notes.txt").on = false;
            Part(d, PicmapPackPart.Kind.Items).on = false;                 // cannot be left out
            PicmapPack.Write(root, c, pack, false);
            CollectionAssert.AreEquivalent(new[] { "index.json", "glitches/dataset.json", "glitches/ids.json", "glitches/mappings.json", "glitches/maps/umap3.bytes",
                "glitches/fields/snr.bytes", "glitches/neighbors.bytes", "glitches/atlas_0.png" }, Names(pack));
            string json = EntryText(pack, "glitches/dataset.json");
            PicDataset h = JsonUtility.FromJson<PicDataset>(json);
            CollectionAssert.AreEqual(new[] { "umap3" }, h.maps.Select(m => m.name).ToArray());
            CollectionAssert.AreEqual(new[] { "snr" }, h.fields.Select(f => f.name).ToArray());
            Assert.AreEqual(0, h.features.Length);
            Assert.AreEqual("umap3", h.default_map, "the default map left out gives way to the first kept");
            Assert.AreEqual("snr", h.default_color);
            Assert.AreEqual(0, h.n_pcs, "no components");
            Assert.AreEqual(10, h.k_neighbors, "the neighbours kept");
            StringAssert.Contains("\"scale\": 2.50", json, "a number as it was written");
            StringAssert.Contains("2.0e-3", json);
            Assert.AreEqual("caf\u00e9", JsonUtility.FromJson<Note>(json).note, "a string's text kept");
            StringAssert.Contains("\"kept\"", json, "a key Picmap does not know kept");
            Assert.Less(json.IndexOf("\"format\""), json.IndexOf("\"extra\""), "the keys in their order");
            PicMappings own = JsonUtility.FromJson<PicMappings>(EntryText(pack, "glitches/mappings.json"));
            Assert.AreEqual(0, own.maps.Length, "the map made here left out of mappings.json");
        }

        [Test]
        public void OpeningTakesOutOnlyWhatIsChosen()
        {
            string root = FullDataFolder("data", "one", "two");
            string pack = Path.Combine(dir, "both.picmap");
            PicmapPack.Write(root, new[] { "one", "two" }, pack, PicmapPack.Pictures.All, false);
            PicmapPackChoice c = PicmapPackChoice.FromPack(pack);
            CollectionAssert.AreEqual(new[] { "one", "two" }, c.datasets.Select(d => d.folder).ToArray());
            Assert.IsTrue(c.datasets.All(d => d.parts.All(p => p.on)), "everything in the pack taken at first");
            Assert.AreEqual("one name", c.Dataset("one").name);
            c.Dataset("two").on = false;
            PicmapPackDataset one = c.Dataset("one");
            Part(one, PicmapPackPart.Kind.Map, "umap3").on = false;
            Part(one, PicmapPackPart.Kind.Neighbours).on = false;
            Part(one, PicmapPackPart.Kind.FullPictures).on = false;
            string into = Path.Combine(dir, "opened");
            CollectionAssert.AreEqual(new[] { "one" }, PicmapPack.Unpack(pack, into, c, false));
            Assert.IsFalse(Directory.Exists(Path.Combine(into, "two")), "the dataset left out is not opened");
            PicIndex index = JsonUtility.FromJson<PicIndex>(File.ReadAllText(Path.Combine(into, "index.json")));
            CollectionAssert.AreEqual(new[] { "one" }, index.datasets.Select(d => d.folder).ToArray());
            string at = Path.Combine(into, "one");
            Assert.IsFalse(File.Exists(Path.Combine(at, "maps", "umap3.bytes")));
            Assert.IsFalse(File.Exists(Path.Combine(at, "neighbors.bytes")));
            Assert.IsFalse(Directory.Exists(Path.Combine(at, "full")));
            Assert.IsTrue(File.Exists(Path.Combine(at, "maps", "umap2.bytes")));
            Assert.IsTrue(File.Exists(Path.Combine(at, "atlas_0.png")));
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(root, "one", "pcs.bytes")), File.ReadAllBytes(Path.Combine(at, "pcs.bytes")));
            PicDataset h = JsonUtility.FromJson<PicDataset>(File.ReadAllText(Path.Combine(at, "dataset.json")));
            CollectionAssert.AreEqual(new[] { "umap2" }, h.maps.Select(m => m.name).ToArray());
            Assert.AreEqual(0, h.k_neighbors);
            Assert.AreEqual(50, h.n_pcs);
            // with no choice, all of it, as before
            string all = Path.Combine(dir, "all");
            CollectionAssert.AreEqual(new[] { "one", "two" }, PicmapPack.Unpack(pack, all, false));
            var whole = Snapshot(Path.Combine(root, "one"));
            whole.Remove(".DS_Store");
            AssertSame(whole, Snapshot(Path.Combine(all, "one")), "the whole dataset");
        }

        [Test]
        public void NoDatasetChosenOpensNothing()
        {
            string root = FullDataFolder("data", "one");
            string pack = Path.Combine(dir, "one.picmap");
            PicmapPack.Write(root, new[] { "one" }, pack, PicmapPack.Pictures.None, false);
            PicmapPackChoice c = PicmapPackChoice.FromPack(pack);
            c.Dataset("one").on = false;
            string into = Path.Combine(dir, "opened");
            Assert.AreEqual(0, PicmapPack.Unpack(pack, into, c, false).Count);
            Assert.IsFalse(Directory.Exists(into), "nothing made");
        }

        [Test]
        public void TheDataFoldersOtherDatasetsAreOfferedLeftOut()
        {
            string root = FullDataFolder("data", "one", "two");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "two" }, true);
            CollectionAssert.AreEqual(new[] { "two", "one" }, c.datasets.Select(d => d.folder).ToArray());
            Assert.IsTrue(c.Dataset("two").on);
            Assert.IsFalse(c.Dataset("one").on);
            Assert.AreEqual(0, c.Dataset("one").Bytes, "left out: it weighs nothing");
            string pack = Path.Combine(dir, "two.picmap");
            PicmapPack.Write(root, c, pack, false);
            Assert.IsFalse(Names(pack).Any(n => n.StartsWith("one/")));
            CollectionAssert.AreEqual(new[] { "two" }, JsonUtility.FromJson<PicIndex>(EntryText(pack, "index.json")).datasets.Select(d => d.folder).ToArray());
        }

        [Test]
        public void APackNotesWhatItLeftOut()
        {
            string root = FullDataFolder("data", "glitches");
            File.WriteAllText(Path.Combine(root, "glitches", "dataset.json"), File.ReadAllText(Path.Combine(root, "glitches", "dataset.json")).Replace("\"n\": 3,", "\"n\": 3,\n \"reference\": \"catalogue\","));
            FullDataset(root, "catalogue");
            string pack = Path.Combine(dir, "some.picmap");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "glitches", "catalogue" });
            c.Dataset("catalogue").on = false;
            Part(c.Dataset("glitches"), PicmapPackPart.Kind.Map, "umap2").on = false;
            int files = PicmapPack.Write(root, c, pack, false);
            Assert.AreEqual(Names(pack).Count + 1, files, "its note is one of its files");
            PicmapPackNote note = PicmapPackChoice.ReadNote(pack);
            Assert.IsNotNull(note);
            Assert.AreEqual("", note.source, "a data folder outside the project is not named");
            var left = note.left_out.Select(l => l.folder + " " + l.kind + " " + l.key).ToList();
            CollectionAssert.AreEquivalent(new[] { "glitches Map umap2", "glitches FullPictures full", "catalogue Dataset " }, left);
            // opened, the note is not taken out
            string into = Path.Combine(dir, "opened");
            CollectionAssert.AreEqual(new[] { "glitches" }, PicmapPack.Unpack(pack, into, false));
            Assert.IsFalse(File.Exists(Path.Combine(into, PicmapPackNote.Entry)));
            Assert.IsFalse(File.Exists(Path.Combine(into, "glitches", PicmapPackNote.Entry)));
        }

        [Test]
        public void WrittenAgainItTakesWhatIsNewAndLeavesOutWhatItLeftOut()
        {
            string root = FullDataFolder("data", "glitches");
            string d = Path.Combine(root, "glitches");
            string pack = Path.Combine(dir, "glitches.picmap");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "glitches" });
            PicmapPackDataset g = c.Dataset("glitches");
            Part(g, PicmapPackPart.Kind.Map, "umap2").on = false;
            Part(g, PicmapPackPart.Kind.Value, "label").on = false;
            Part(g, PicmapPackPart.Kind.Other, "notes.txt").on = false;
            PicmapPack.Write(root, c, pack, false);
            Assert.IsFalse(PicmapSharedPacks.Prepare(pack, new[] { root }, false).Changes, "the same data: the same pack");

            // since: a new map, a value changed, a new file
            File.WriteAllText(Path.Combine(d, "dataset.json"), File.ReadAllText(Path.Combine(d, "dataset.json")).Replace("{\"name\": \"umap3\"", "{\"name\": \"umap4\", \"dims\": 3, \"file\": \"maps/umap4.bytes\"}, {\"name\": \"umap3\""));
            File.WriteAllBytes(Path.Combine(d, "maps", "umap4.bytes"), new byte[] { 4, 4, 4, 4 });
            File.WriteAllBytes(Path.Combine(d, "fields", "snr.bytes"), new byte[] { 9, 9 });
            File.WriteAllText(Path.Combine(d, "more.txt"), "more");
            byte[] before = File.ReadAllBytes(pack);
            PicmapSharedPacks.Update u = PicmapSharedPacks.Prepare(pack, new[] { Path.Combine(dir, "nowhere"), root }, false);
            Assert.IsNull(u.problem);
            Assert.AreEqual(Path.GetFullPath(root), Path.GetFullPath(u.root), "the data folder that holds it");
            CollectionAssert.AreEquivalent(new[] { "glitches/maps/umap4.bytes", "glitches/more.txt" }, u.added);
            CollectionAssert.AreEquivalent(new[] { "glitches/dataset.json", "glitches/fields/snr.bytes" }, u.changed);
            CollectionAssert.IsEmpty(u.removed);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(pack), "nothing in place before it is asked");
            PicmapSharedPacks.Apply(u);
            Assert.IsNull(u.written);
            List<string> names = Names(pack);
            CollectionAssert.Contains(names, "glitches/maps/umap4.bytes");
            CollectionAssert.Contains(names, "glitches/atlas_0.png", "the thumbnails it held");
            foreach (string gone in new[] { "glitches/maps/umap2.bytes", "glitches/fields/label.bytes", "glitches/notes.txt", "glitches/full/item1/Q1.png" })
                CollectionAssert.DoesNotContain(names, gone, "left out again");
            PicDataset h = JsonUtility.FromJson<PicDataset>(EntryText(pack, "glitches/dataset.json"));
            CollectionAssert.AreEqual(new[] { "umap4", "umap3", "mine" }, h.maps.Select(m => m.name).ToArray().Concat(JsonUtility.FromJson<PicMappings>(EntryText(pack, "glitches/mappings.json")).maps.Select(m => m.name)).ToArray());
            Assert.IsFalse(PicmapSharedPacks.Prepare(pack, new[] { root }, false).Changes, "up to date");
        }

        [Test]
        public void APackWithNoNoteIsWrittenAgainWithWhatItHeld()
        {
            string root = FullDataFolder("data", "glitches");
            string pack = Path.Combine(dir, "old.picmap");
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "glitches" });
            Part(c.Dataset("glitches"), PicmapPackPart.Kind.Components).on = false;
            Part(c.Dataset("glitches"), PicmapPackPart.Kind.Thumbnails).on = false;
            PicmapPack.Write(root, c, pack, false);
            using (var z = new ZipArchive(new FileStream(pack, FileMode.Open), ZipArchiveMode.Update)) z.GetEntry(PicmapPackNote.Entry).Delete();
            Assert.IsNull(PicmapPackChoice.ReadNote(pack), "as packs were written before notes");
            PicmapPackChoice again = PicmapPackChoice.Again(pack, root);
            PicmapPackDataset g = again.Dataset("glitches");
            Assert.IsFalse(Part(g, PicmapPackPart.Kind.Components).on, "components it did not hold");
            Assert.IsFalse(Part(g, PicmapPackPart.Kind.Thumbnails).on, "pictures it did not hold");
            Assert.IsFalse(Part(g, PicmapPackPart.Kind.FullPictures).on);
            Assert.IsTrue(Part(g, PicmapPackPart.Kind.Neighbours).on, "neighbours it held");
            Assert.IsTrue(g.Of(PicmapPackPart.Kind.Map).All(p => p.on) && g.Of(PicmapPackPart.Kind.Value).All(p => p.on), "every map and value");
            PicmapSharedPacks.Update u = PicmapSharedPacks.Prepare(pack, new[] { root }, false);
            CollectionAssert.AreEqual(new[] { PicmapPackNote.Entry }, u.added, "only its note is new");
            CollectionAssert.IsEmpty(u.changed);
            PicmapSharedPacks.Forget(u);
        }

        [Test]
        public void WrittenAgainItBringsTheOneItIsPlacedOnUnlessLeftOut()
        {
            string root = DataFolder("data", ("detections", "catalogue"), ("catalogue", null), ("other", null));
            string with = Path.Combine(dir, "with.picmap"), without = Path.Combine(dir, "without.picmap"), later = Path.Combine(dir, "later.picmap");
            PicmapPack.Write(root, PicmapPack.Folders(root, "detections"), with, PicmapPack.Pictures.None, false);
            PicmapPackChoice c = PicmapPackChoice.FromFolder(root, new[] { "detections", "catalogue" });
            c.Dataset("catalogue").on = false;
            PicmapPack.Write(root, c, without, false);
            CollectionAssert.AreEqual(new[] { "detections", "catalogue" }, PicmapPackChoice.Again(with, root).datasets.Select(d => d.folder).ToArray());
            CollectionAssert.AreEqual(new[] { "detections" }, PicmapPackChoice.Again(without, root).datasets.Select(d => d.folder).ToArray(), "left out, it stays out");
            // a dataset placed on another since: that one brought along
            PicmapPack.Write(root, new[] { "other" }, later, PicmapPack.Pictures.None, false);
            File.WriteAllText(Path.Combine(root, "other", "dataset.json"), "{\"format\":1,\"folder\":\"other\",\"n\":3,\"reference\":\"catalogue\"}");
            CollectionAssert.AreEqual(new[] { "other", "catalogue" }, PicmapPackChoice.Again(later, root).datasets.Select(d => d.folder).ToArray());
            PicmapSharedPacks.Update u = PicmapSharedPacks.Prepare(later, new[] { root }, false);
            CollectionAssert.Contains(u.added, "catalogue/dataset.json");
            CollectionAssert.DoesNotContain(u.added, "catalogue/atlas_0.png", "without pictures it did not hold");
            PicmapSharedPacks.Forget(u);
        }

        [Test]
        public void ASharedPackIsWrittenAgainFromItsOwnDataNotFromWhereItIsOpened()
        {
            string project = Path.Combine(dir, "project");
            foreach (string f in new[] { PicmapPack.OpenedFolder, "dataA", "dataB", "notData" }) Directory.CreateDirectory(Path.Combine(project, f));
            foreach (string f in new[] { PicmapPack.OpenedFolder, "dataA", "dataB" }) File.WriteAllText(Path.Combine(project, f, "index.json"), "{\"datasets\":[]}");
            List<string> sources = PicmapSharedPacks.Sources(project, new PicmapPackNote { source = "dataB" });
            Assert.AreEqual(Path.GetFullPath(Path.Combine(project, "dataB")), sources[0], "the one its note names first");
            CollectionAssert.Contains(sources, Path.GetFullPath(Path.Combine(project, "dataA")));
            CollectionAssert.DoesNotContain(sources, Path.GetFullPath(Path.Combine(project, PicmapPack.OpenedFolder)), "never where packs are opened");
            CollectionAssert.DoesNotContain(sources, Path.GetFullPath(Path.Combine(project, "notData")), "a folder with no index");
            // none of them holds it: said, nothing written (the project's own StreamingAssets/Picmap, last of them, may)
            string root = FullDataFolder("data", "glitches");
            string pack = Path.Combine(dir, "glitches.picmap");
            PicmapPack.Write(root, new[] { "glitches" }, pack, PicmapPack.Pictures.None, false);
            PicmapSharedPacks.Update u = PicmapSharedPacks.Prepare(pack, sources.Where(f => f.StartsWith(Path.GetFullPath(project))).ToList(), false);
            Assert.IsNotNull(u.problem);
            StringAssert.Contains("glitches", u.problem);
            Assert.IsNull(u.written);
            Assert.IsFalse(u.Changes);
        }

        [Test]
        public void NotAPicmapSaysSo()
        {
            string pack = Path.Combine(dir, "empty.picmap");
            using (var s = new FileStream(pack, FileMode.Create))
            using (var z = new ZipArchive(s, ZipArchiveMode.Create))
                using (var w = new StreamWriter(z.CreateEntry("readme.txt").Open())) w.Write("hello");
            Assert.Throws<InvalidDataException>(() => PicmapPack.Unpack(pack, Path.Combine(dir, "opened"), false));
        }
    }
}
