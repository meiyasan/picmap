using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// A .picmap: datasets whose maps are already made, in one file, to be taken to another machine and opened there
    /// without computing anything again. It is a zip whose top is a small data folder: its index.json (the datasets
    /// in it, as in any data folder) and each dataset's own folder - dataset.json, its maps (the UMAP spaces...),
    /// values, ids and neighbours; its pictures (the thumbnails, the full pictures) only when asked for, since they
    /// are most of its size and the maps are what cannot be made again elsewhere. Without them its points are
    /// shown coloured by their values. A dataset placed on another's maps (its "reference", e.g. detections on a
    /// catalogue) brings that one along.
    ///
    /// Written from the open dataset (Picmap > Export Dataset as .picmap...). Opened with Picmap > Open .picmap...,
    /// by dropping it on the viewer's Inspector or the Map window, or by double-clicking it in the Project window:
    /// it is unpacked into the project's PicmapOpened folder (beside Assets, kept out of the repository), whose
    /// index.json lists every dataset opened so, and the viewer shows it.
    /// </summary>
    public static class PicmapPack
    {
        /// <summary>The folder, beside Assets, the datasets of the .picmap files opened are unpacked into.</summary>
        public const string OpenedFolder = "PicmapOpened";
        /// <summary>The folder beside Assets with the .picmap files the project shares (in the repository).</summary>
        public const string SharedFolder = "share";

        /// <summary>A dataset's full pictures, when its full_image_url names no folder of its own for them: large,
        /// and left out unless asked for.</summary>
        const string FullFolder = "full";

        /// <summary>The pictures put in a .picmap with the maps and values.</summary>
        public enum Pictures { None, Thumbnails, All }

        [Serializable] class Head { public string reference = ""; public int n = -1; public PicAtlas[] atlases = null; public string full_image_url = ""; }
        [Serializable] class Atlases { public PicAtlas[] atlases = null; }

        static Head ReadHead(string folder)
        {
            string json = Path.Combine(folder, "dataset.json");
            try { return File.Exists(json) ? JsonUtility.FromJson<Head>(File.ReadAllText(json)) ?? new Head() : new Head(); }
            catch (Exception) { return new Head(); }
        }

        // a dataset's thumbnails: the atlases its dataset.json names
        static HashSet<string> Thumbnails(Head h)
        {
            return new HashSet<string>(h.atlases != null ? h.atlases.Where(a => a != null && !string.IsNullOrEmpty(a.file)).Select(a => a.file.Replace('\\', '/')) : Enumerable.Empty<string>());
        }

        // the folder of a dataset's full pictures: the first folder of its full_image_url when that is a path in the
        // dataset's own folder ("pictures/{id}/{view}.png": pictures), as the viewer finds them; else "full"
        static string FullPictures(Head h) { return FullPicturesFolder(h.full_image_url); }

        /// <summary>The folder of a dataset's full pictures, from its full_image_url.</summary>
        public static string FullPicturesFolder(string full_image_url)
        {
            string url = full_image_url ?? "";
            int slash = url.IndexOf('/');
            if (!url.Contains("://") && slash > 0 && url.IndexOf('{') > slash)
            {
                string top = url.Substring(0, slash);
                if (top != "." && top != "..") return top;
            }
            return FullFolder;
        }

        public static bool IsPack(string path) { return !string.IsNullOrEmpty(path) && path.EndsWith(".picmap", StringComparison.OrdinalIgnoreCase); }

        static string ProjectRoot { get { return Path.GetDirectoryName(Application.dataPath); } }

        /// <summary>The .picmap files the project shares (its share/ folder), by name.</summary>
        public static string[] Shared()
        {
            string folder = Path.Combine(ProjectRoot, SharedFolder);
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.picmap").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0];
        }

        /// <summary>The dataset folders a .picmap holds, as its index names them, its own first (none when it cannot
        /// be read).</summary>
        public static List<string> Folders(string path)
        {
            var folders = new List<string>();
            try
            {
                using (var stream = File.OpenRead(path))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry entry = zip.GetEntry("index.json");
                    if (entry == null) return folders;
                    PicIndex index;
                    using (var r = new StreamReader(entry.Open())) index = JsonUtility.FromJson<PicIndex>(r.ReadToEnd());
                    if (index != null && index.datasets != null)
                        foreach (PicIndexEntry d in index.datasets) if (d != null && !string.IsNullOrEmpty(d.folder) && !folders.Contains(d.folder)) folders.Add(d.folder);
                }
            }
            catch (Exception) { }                        // not a pack that can be read
            return folders;
        }

        /// <summary>The first dataset of the first .picmap the project shares, unpacked into PicmapOpened/ if it is
        /// not there yet: what a viewer with nothing chosen shows. False when the project shares none.</summary>
        public static bool SharedDataset(out string folder)
        {
            folder = "";
            foreach (string name in Shared())
            {
                string path = Path.Combine(ProjectRoot, SharedFolder, name);
                List<string> folders = Folders(path);
                if (folders.Count == 0) continue;
                string into = Path.Combine(ProjectRoot, OpenedFolder);
                try { if (!File.Exists(Path.Combine(into, folders[0], "dataset.json"))) Unpack(path, into); }
                catch (Exception e) { Debug.LogWarning("Picmap: " + name + " could not be opened: " + e.Message); continue; }
                folder = folders[0];
                return true;
            }
            return false;
        }

        /// <summary>Where a file panel for a .picmap starts: the project's share/ folder when it has some.</summary>
        public static string StartFolder { get { return Shared().Length > 0 ? Path.Combine(ProjectRoot, SharedFolder) : ""; } }

        // ---- writing ---------------------------------------------------------------------------------------------

        [MenuItem("Picmap/Export Dataset as .picmap...", false, 3)]
        static void ExportMenu()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            PicmapPackWindow.ShowExport(v.DataFolder, Folders(v.DataFolder, v.Dataset.folder));
        }

        /// <summary>Asks where, then writes the .picmap `choice` says (its datasets of the data folder `root`), and
        /// shows it in the Finder. False when nothing was written (no place given, cancelled, failed: said).</summary>
        public static bool Export(string root, PicmapPackChoice choice)
        {
            PicmapPackDataset first = choice.datasets.FirstOrDefault(d => d.on);
            if (first == null) return false;
            string path = EditorUtility.SaveFilePanel("Export " + first.folder + " as .picmap", "", first.folder + ".picmap", "picmap");
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                int files = Write(root, choice, path);
                Debug.Log("Picmap: " + string.Join(", ", choice.datasets.Where(d => d.on).Select(d => d.folder)) + " written to " + path + " (" + files + " files, " +
                          EditorUtility.FormatBytes(new FileInfo(path).Length) + ").");
                EditorUtility.RevealInFinder(path);
                return true;
            }
            catch (OperationCanceledException) { }          // Write took away what it had written; a file already there is as it was
            catch (Exception e) { EditorUtility.DisplayDialog("Export as .picmap", "The file could not be written: " + e.Message, "OK"); }
            return false;
        }

        [MenuItem("Picmap/Export Dataset as .picmap...", true)]
        static bool CanExport()
        {
            PicmapViewer v = PicmapWindow.Current(null);
            return v != null && v.Dataset != null && !string.IsNullOrEmpty(v.DataFolder) && Directory.Exists(Path.Combine(v.DataFolder, v.Dataset.folder));
        }

        /// <summary>The dataset's folder, then the one it is placed on (its "reference"), when that one is in the
        /// same data folder.</summary>
        public static List<string> Folders(string root, string folder)
        {
            var folders = new List<string> { folder };
            string reference = ReadHead(Path.Combine(root, folder)).reference;
            if (!string.IsNullOrEmpty(reference) && reference != folder && Directory.Exists(Path.Combine(root, reference))) folders.Add(reference);
            return folders;
        }

        /// <summary>Writes the datasets `folders` of the data folder `root` into the .picmap `path`, whole but for the
        /// pictures `what`; returns how many files it holds (see the other Write).</summary>
        public static int Write(string root, IList<string> folders, string path, Pictures what, bool progress = true)
        {
            PicmapPackChoice choice = PicmapPackChoice.FromFolder(root, folders);
            choice.Pictures(what);
            return Write(root, choice, path, progress);
        }

        /// <summary>Writes into the .picmap `path` the datasets of the data folder `root` that `choice` takes, each
        /// with the parts it takes (its dataset.json without the maps, values and feature spaces left out; never a
        /// system file nor a copy kept before an edit), with its note (picmap-pack.json: the data folder it is written
        /// from and what it leaves out, for it to be written again); returns how many files it holds. It is written beside it
        /// first (`path`.part) and takes the place of a file already there only once whole: when the progress bar is
        /// cancelled (OperationCanceledException) or the writing fails, that one is left as it was.</summary>
        public static int Write(string root, PicmapPackChoice choice, string path, bool progress = true)
        {
            PicIndex index = ReadIndex(Path.Combine(root, "index.json"));
            var entries = new List<PicIndexEntry>();
            var taken = choice.datasets.Where(d => d.on).ToList();
            foreach (PicmapPackDataset d in taken)
            {
                PicIndexEntry e = index != null && index.datasets != null ? index.datasets.FirstOrDefault(x => x != null && x.folder == d.folder) : null;
                entries.Add(e ?? new PicIndexEntry { folder = d.folder, name = d.folder, mode = "standard" });
            }
            // (name in the pack, file on disk, or its text when it is written as it goes in)
            var files = new List<(string name, string file, string text)>();
            foreach (PicmapPackDataset d in taken)
            {
                string dir = Path.Combine(root, d.folder);
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(dir.Length + 1).Replace('\\', '/');
                    if (!d.Takes(rel)) continue;
                    string text = rel == "dataset.json" ? d.DatasetJson() : rel == "mappings.json" ? d.MappingsJson() : null;
                    files.Add((d.folder + "/" + rel, file, text));
                }
            }
            string part = path + ".part";
            bool replacing = false;
            try
            {
                using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry("index.json", System.IO.Compression.CompressionLevel.Optimal).Open()))
                        w.Write(JsonUtility.ToJson(new PicIndex { datasets = entries.ToArray() }, true));
                    // where it was written from and what it left out: how it is written again (Update Shared Packs)
                    using (var w = new StreamWriter(zip.CreateEntry(PicmapPackNote.Entry, System.IO.Compression.CompressionLevel.Optimal).Open()))
                        w.Write(JsonUtility.ToJson(choice.Note(root, ProjectRoot), true));
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (progress && EditorUtility.DisplayCancelableProgressBar("Export as .picmap", files[i].name, (float)i / files.Count))
                            throw new OperationCanceledException();
                        // pictures are compressed already: stored as they are, the rest compressed
                        string ext = Path.GetExtension(files[i].file).ToLowerInvariant();
                        var level = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp" ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal;
                        using (Stream to = zip.CreateEntry(files[i].name, level).Open())
                        {
                            if (files[i].text != null)
                                using (var w = new StreamWriter(to)) w.Write(files[i].text);
                            else
                                using (Stream from = File.OpenRead(files[i].file)) from.CopyTo(to);
                        }
                    }
                }
                // written whole: only now does it take the place of a file already there
                if (File.Exists(path)) File.Delete(path);
                replacing = true;              // from here the one written is the only copy: kept, should the move fail
                File.Move(part, path);
            }
            catch (Exception)
            {
                if (!replacing && File.Exists(part)) File.Delete(part);
                throw;
            }
            finally { if (progress) EditorUtility.ClearProgressBar(); }
            return files.Count + 2;
        }

        static PicIndex ReadIndex(string path)
        {
            if (!File.Exists(path)) return null;
            try { return JsonUtility.FromJson<PicIndex>(File.ReadAllText(path)); } catch (Exception) { return null; }
        }

        // ---- opening ---------------------------------------------------------------------------------------------

        [MenuItem("Picmap/Open .picmap...", false, 2)]
        static void OpenMenu()
        {
            string path = EditorUtility.OpenFilePanel("Open a .picmap", StartFolder, "picmap");
            if (!string.IsNullOrEmpty(path)) Open(path, PicmapWindow.Current(null));
        }

        /// <summary>A .picmap double-clicked in the Project window is opened in the scene's viewer.</summary>
        [OnOpenAsset]
        static bool OpenAsset(int instanceId, int line)
        {
#pragma warning disable CS0618         // (the int form OnOpenAsset still hands over)
            string path = AssetDatabase.GetAssetPath(instanceId);
#pragma warning restore CS0618
            if (!IsPack(path)) return false;
            Open(Path.GetFullPath(path), PicmapWindow.Current(null));
            return true;
        }

        /// <summary>Shows what the .picmap `path` holds, to choose what is taken out of it; then opens that in `v`
        /// (OpenNow).</summary>
        public static void Open(string path, PicmapViewer v) { PicmapPackWindow.ShowOpen(path, v); }

        /// <summary>Unpacks the .picmap `path` (what `choice` takes of it; null: all of it) into the project's
        /// PicmapOpened folder and shows its first dataset in `v` (else in the scene's viewer, or in a new one when
        /// there is none). A viewer that is not enabled is given the dataset all the same, and a dialog says so: it
        /// shows it once it is enabled. False when nothing was opened (cancelled, failed: said).</summary>
        public static bool OpenNow(string path, PicmapViewer v, PicmapPackChoice choice)
        {
            string into = Path.Combine(ProjectRoot, OpenedFolder);
            List<string> folders;
            try { folders = Unpack(path, into, choice); }
            catch (OperationCanceledException) { return false; }          // nothing opened before was touched
            catch (Exception e) { EditorUtility.DisplayDialog("Open a .picmap", Path.GetFileName(path) + " could not be opened: " + e.Message, "OK"); return false; }
            if (folders.Count == 0) { EditorUtility.DisplayDialog("Open a .picmap", Path.GetFileName(path) + (choice != null ? ": no dataset was chosen." : " holds no dataset."), "OK"); return false; }
            string opened = string.Join(", ", folders);
            if (v == null) v = UnityEngine.Object.FindFirstObjectByType<PicmapViewer>(FindObjectsInactive.Include);      // even one not active
            if (v == null) { PicmapMenu.Create(); v = PicmapWindow.Current(null); }
            if (v == null)
            {
                EditorUtility.DisplayDialog("Open a .picmap", Path.GetFileName(path) + " was unpacked into " + into + " (" + opened + "), but there is no Picmap Viewer to show it.", "OK");
                return false;
            }
            Undo.RecordObject(v, "Open .picmap");
            bool same = v.dataRoot == OpenedFolder && !v.startEmpty;
            v.UseData(OpenedFolder, folders[0]);
            EditorUtility.SetDirty(v);
            if (same) v.Reload();                     // the index was read before this dataset was in it
            Debug.Log("Picmap: " + Path.GetFileName(path) + " opened into " + OpenedFolder + "/" + string.Join(", " + OpenedFolder + "/", folders) + ".");
            if (!v.isActiveAndEnabled)
                EditorUtility.DisplayDialog("Open a .picmap", Path.GetFileName(path) + " was unpacked into " + OpenedFolder + " (" + opened + "). The viewer \"" + v.name +
                    "\" is not enabled: it shows " + folders[0] + " once it is.", "OK");
            return true;
        }

        /// <summary>How the folder a .picmap's files are first taken out into begins: one per opening, in the folder
        /// it is opened into, removed once they are in place.</summary>
        const string Incoming = ".incoming-";

        /// <summary>Unpacks the datasets of the .picmap `path` into the data folder `into` and adds them to its
        /// index.json; returns their folders, the pack's own dataset first.
        ///
        /// Every file is first taken out into a folder of its own in `into`: a cancel (OperationCanceledException)
        /// or a damaged pack leaves the datasets opened before as they were. Only then do they go in place. The
        /// pack's dataset, opened before, takes the pack's files in place of the same ones and keeps the others (maps
        /// made here, mappings.json, and its pictures while its items are the same ones). A dataset the pack only
        /// brings along (the one it is placed on)
        /// is kept as it is when it is there already, with its entry in the index. A folder the pack's index names
        /// that is not a plain folder name throws InvalidDataException, before anything is written or deleted.</summary>
        public static List<string> Unpack(string path, string into, bool progress = true) { return Unpack(path, into, null, progress); }

        /// <summary>The same, taking out only what `choice` takes (null: everything): the datasets it leaves out are
        /// not opened, and of the others only the parts it takes, each dataset.json without the maps, values and
        /// feature spaces left out.</summary>
        public static List<string> Unpack(string path, string into, PicmapPackChoice choice, bool progress = true)
        {
            string full = Path.GetFullPath(into).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            using (var stream = File.OpenRead(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                ZipArchiveEntry indexEntry = zip.GetEntry("index.json");
                if (indexEntry == null) throw new InvalidDataException("it has no index.json: not a .picmap");
                PicIndex index;
                using (var r = new StreamReader(indexEntry.Open())) index = JsonUtility.FromJson<PicIndex>(r.ReadToEnd());
                var datasets = new List<PicIndexEntry>();               // each folder once, in the pack's order
                foreach (PicIndexEntry d in index != null && index.datasets != null ? index.datasets : new PicIndexEntry[0])
                {
                    if (d == null) continue;
                    if (!PlainFolder(d.folder, full)) throw new InvalidDataException("its index names the folder \"" + d.folder + "\", which is not a plain folder name");
                    if (!datasets.Any(o => o.folder == d.folder)) datasets.Add(d);
                }
                if (choice != null) datasets.RemoveAll(d => { PicmapPackDataset c = choice.Dataset(d.folder); return c != null && !c.on; });
                List<string> folders = datasets.Select(d => d.folder).ToList();
                if (folders.Count == 0) return folders;
                Directory.CreateDirectory(into);
                foreach (string left in Directory.GetDirectories(into, Incoming + "*"))      // left by an opening cut short (the editor quit)
                    if (Path.GetFileName(left).StartsWith(Incoming, StringComparison.Ordinal)) Remove(left);
                string incoming = Path.Combine(into, Incoming + Guid.NewGuid().ToString("N"));
                try
                {
                    // every file taken out, each only into its own dataset's folder
                    var own = new Dictionary<string, string>();
                    foreach (string f in folders)
                    {
                        Directory.CreateDirectory(Path.Combine(incoming, f));
                        own[f] = Path.GetFullPath(Path.Combine(incoming, f)) + Path.DirectorySeparatorChar;
                    }
                    var entries = zip.Entries.Where(e => e.FullName != "index.json" && !e.FullName.EndsWith("/")).ToList();
                    for (int i = 0; i < entries.Count; i++)
                    {
                        ZipArchiveEntry e = entries[i];
                        string top = e.FullName.Split('/')[0];
                        if (!own.ContainsKey(top)) continue;
                        string target = Path.GetFullPath(Path.Combine(incoming, e.FullName));
                        if (!target.StartsWith(own[top], StringComparison.Ordinal)) continue;      // nothing written outside it
                        string rel = e.FullName.Substring(top.Length + 1);
                        PicmapPackDataset chosen = choice != null ? choice.Dataset(top) : null;
                        if (chosen != null && !chosen.Takes(rel)) continue;                    // left in the pack
                        if (progress && EditorUtility.DisplayCancelableProgressBar("Open a .picmap", e.FullName, (float)i / entries.Count))
                            throw new OperationCanceledException();
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        string text = chosen == null ? null : rel == "dataset.json" ? chosen.DatasetJson() : rel == "mappings.json" ? chosen.MappingsJson() : null;
                        if (text != null) { File.WriteAllText(target, text); continue; }
                        using (Stream from = e.Open())
                        using (Stream to = new FileStream(target, FileMode.Create, FileAccess.Write))
                            from.CopyTo(to);
                    }
                    foreach (string f in folders)
                        if (File.Exists(Path.Combine(into, f))) throw new IOException("a file named " + f + " is in the way in " + into);
                    // all taken out: in place
                    var kept = new HashSet<string>();
                    for (int k = 0; k < folders.Count; k++)
                    {
                        string from = Path.Combine(incoming, folders[k]), to = Path.Combine(into, folders[k]);
                        if (!Directory.Exists(to)) Directory.Move(from, to);
                        else if (k == 0) { ForgetOtherPictures(from, to); MoveOver(from, to); }
                        else kept.Add(folders[k]);
                    }
                    // the data folder's index: these datasets in place of the entries of the same folder (but those
                    // kept as they were), the others kept
                    string indexPath = Path.Combine(into, "index.json");
                    PicIndex was = ReadIndex(indexPath);
                    var all = new List<PicIndexEntry>(was != null && was.datasets != null ? was.datasets.Where(d => d != null) : Enumerable.Empty<PicIndexEntry>());
                    foreach (PicIndexEntry d in datasets)
                    {
                        int at = all.FindIndex(o => o.folder == d.folder);
                        if (at < 0) all.Add(d);
                        else if (!kept.Contains(d.folder)) all[at] = d;
                    }
                    File.WriteAllText(indexPath, JsonUtility.ToJson(new PicIndex { datasets = all.ToArray() }, true));
                }
                finally
                {
                    if (progress) EditorUtility.ClearProgressBar();
                    Remove(incoming);
                }
                return folders;
            }
        }

        // a folder a pack's index names: a plain name, of a folder right in `full` (the whole path of the folder it
        // is opened into, with a separator at its end) - not a path, not a drive ("C:x"), not hidden, not a name the
        // system would read as another (a dot or a space at its end), not the name of the folder's own index.json
        // (in any case: a folder of that name would stand where the index is written, and no opening would work)
        static bool PlainFolder(string f, string full)
        {
            if (string.IsNullOrEmpty(f) || f != f.Trim() || f.StartsWith(".") || f.EndsWith(".") || f.EndsWith(" ")) return false;
            if (string.Equals(f, "index.json", StringComparison.OrdinalIgnoreCase)) return false;
            if (f.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || f.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            try { return !Path.IsPathRooted(f) && Path.GetFileName(f) == f && Path.GetFullPath(Path.Combine(full, f)) == full + f; }
            catch (Exception) { return false; }
        }

        // The dataset opened before (`to`) keeps its pictures when the pack (`from`) brings none: but only while its
        // items are the same ones, in the same order, on the same atlases. A pack of it made again with other items
        // (or in another order) would show the tiles kept at the wrong points: the thumbnails kept, and the full
        // pictures found by their number ({index}), that the pack does not bring are taken away.
        static void ForgetOtherPictures(string from, string to)
        {
            Head was = ReadHead(to), now = ReadHead(from);
            if (SameItems(from, to, was, now)) return;
            string inside = Path.GetFullPath(to).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            foreach (string atlas in Thumbnails(was))
            {
                string target = Path.GetFullPath(Path.Combine(to, atlas));
                if (target.StartsWith(inside, StringComparison.Ordinal) && File.Exists(target) && !File.Exists(Path.Combine(from, atlas))) File.Delete(target);
            }
            string full = FullPictures(was);
            string url = was.full_image_url ?? "";
            if (url.StartsWith(full + "/", StringComparison.Ordinal) && url.Contains("{index}") && !Directory.Exists(Path.Combine(from, full)))
            {
                string target = Path.GetFullPath(Path.Combine(to, full));
                if (target.StartsWith(inside, StringComparison.Ordinal)) Remove(target);
            }
        }

        // the same items in the same order: as many, the same names (ids.json), the same atlases
        static bool SameItems(string from, string to, Head was, Head now)
        {
            if (was.n < 0 || was.n != now.n) return false;
            if (JsonUtility.ToJson(new Atlases { atlases = was.atlases }) != JsonUtility.ToJson(new Atlases { atlases = now.atlases })) return false;
            string idsWas = Path.Combine(to, "ids.json"), idsNow = Path.Combine(from, "ids.json");
            if (File.Exists(idsWas) != File.Exists(idsNow)) return false;
            return !File.Exists(idsNow) || File.ReadAllBytes(idsWas).SequenceEqual(File.ReadAllBytes(idsNow));
        }

        // the files of the folder `from` moved into the folder `to`, each in place of the one of the same name there;
        // the others there kept
        static void MoveOver(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(to, file.Substring(from.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target)) File.Delete(target);
                File.Move(file, target);
            }
        }

        // a folder of taken-out files removed; one that cannot be now is removed at the next opening
        static void Remove(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- dropping --------------------------------------------------------------------------------------------

        /// <summary>A .picmap dragged over `area` (the whole window when it is empty) is taken and opened in `v`;
        /// call from OnGUI. True when one was opened.</summary>
        public static bool HandleDrop(Rect area, PicmapViewer v)
        {
            Event e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return false;
            if (area.width > 0f && !area.Contains(e.mousePosition)) return false;
            string pack = DragAndDrop.paths != null ? DragAndDrop.paths.FirstOrDefault(IsPack) : null;
            if (pack == null) return false;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragUpdated) { e.Use(); return false; }
            DragAndDrop.AcceptDrag();
            e.Use();
            string full = Path.GetFullPath(pack);
            EditorApplication.delayCall += () => Open(full, v);          // not inside the GUI event: it shows progress
            return true;
        }
    }

    /// <summary>
    /// A viewer whose data folder is not on this machine (a copy of the project: data folders are not in the
    /// repository) shows the same dataset from the .picmap the project shares in share/, with nothing to do: the pack
    /// is unpacked into PicmapOpened/ once (later, the folder is used as it is) and the viewer reads it from there.
    /// Each viewer is tried once per dataset and folder; the Inspector still offers the other ways on.
    /// </summary>
    [InitializeOnLoad]
    static class PicmapSharedFallback
    {
        static readonly HashSet<string> tried = new HashSet<string>();
        static double next;

        static PicmapSharedFallback()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update += Look;
        }

        static void Look()
        {
            if (EditorApplication.timeSinceStartup < next) return;
            next = EditorApplication.timeSinceStartup + 1.0;
            foreach (PicmapViewer v in UnityEngine.Object.FindObjectsByType<PicmapViewer>(FindObjectsSortMode.None))
            {
                if (v == null || !v.DataMissing || string.IsNullOrEmpty(v.dataset) || v.dataRoot == PicmapPack.OpenedFolder) continue;
                if (!tried.Add(v.GetInstanceID() + "|" + v.dataRoot + "|" + v.dataset)) continue;
                string pack = Holding(v.dataset);
                if (pack == null) continue;
                string root = Path.GetDirectoryName(Application.dataPath), into = Path.Combine(root, PicmapPack.OpenedFolder);
                try
                {
                    if (!File.Exists(Path.Combine(into, v.dataset, "dataset.json"))) PicmapPack.Unpack(pack, into);
                }
                catch (Exception e) { Debug.LogWarning("Picmap: " + Path.GetFileName(pack) + " could not be opened: " + e.Message); continue; }
                Debug.Log("Picmap: the data folder \"" + v.dataRoot + "\" is not on this machine; " + v.name + " shows " + v.dataset + " from " +
                          PicmapPack.SharedFolder + "/" + Path.GetFileName(pack) + ", which the project shares (unpacked into " + PicmapPack.OpenedFolder + "/).");
                if (!Application.isPlaying) Undo.RecordObject(v, "Picmap shared data");
                v.UseData(PicmapPack.OpenedFolder, v.dataset);
                if (!Application.isPlaying) EditorUtility.SetDirty(v);
            }
        }

        // the shared .picmap that holds `dataset` (its index names it), else null
        static string Holding(string dataset)
        {
            string folder = Path.Combine(Path.GetDirectoryName(Application.dataPath), PicmapPack.SharedFolder);
            foreach (string name in PicmapPack.Shared())
            {
                string path = Path.Combine(folder, name);
                if (PicmapPack.Folders(path).Contains(dataset)) return path;
            }
            return null;
        }
    }
}
