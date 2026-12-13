using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Picmap > Update Shared Packs...: each .picmap of the project's share/ folder written again from the data it
    /// was made from, as they are now, the same parts taken (what it left out left out again; a map, a value... added
    /// since taken; the dataset it is placed on brought along), and put in place, once asked, only when it changes.
    /// </summary>
    public static class PicmapSharedPacks
    {
        /// <summary>A shared pack written again, not yet in place.</summary>
        public sealed class Update
        {
            public string pack, root;
            /// <summary>Why it is not written again (its data are not here...), or null.</summary>
            public string problem;
            /// <summary>The pack written again, beside the system's other temporary files; null once in place, given
            /// up or when it is the same.</summary>
            public string written;
            public readonly List<string> added = new List<string>(), changed = new List<string>(), removed = new List<string>();
            public string Name { get { return Path.GetFileName(pack); } }
            public bool Changes { get { return added.Count + changed.Count + removed.Count > 0; } }
        }

        static string ProjectRoot { get { return Path.GetDirectoryName(Application.dataPath); } }

        [MenuItem("Picmap/Update Shared Packs...", false, 4)]
        static void Menu()
        {
            var updates = new List<Update>();
            try
            {
                foreach (string name in PicmapPack.Shared())
                {
                    string path = Path.Combine(ProjectRoot, PicmapPack.SharedFolder, name);
                    updates.Add(Prepare(path, Sources(ProjectRoot, PicmapPackChoice.ReadNote(path)), true));
                }
            }
            catch (OperationCanceledException) { foreach (Update u in updates) Forget(u); return; }
            string said = string.Join("\n\n", updates.Select(Said));
            var changing = updates.Where(u => u.written != null).ToList();
            if (changing.Count == 0) { EditorUtility.DisplayDialog("Update shared packs", said, "OK"); return; }
            if (!EditorUtility.DisplayDialog("Update shared packs", said, "Update", "Cancel")) { foreach (Update u in updates) Forget(u); return; }
            foreach (Update u in changing)
            {
                try { Apply(u); Debug.Log("Picmap: " + PicmapPack.SharedFolder + "/" + u.Name + " written again from " + u.root + " (" + Count(u) + ")."); }
                catch (Exception e) { Forget(u); EditorUtility.DisplayDialog("Update shared packs", u.Name + " could not be put in place: " + e.Message, "OK"); }
            }
        }

        [MenuItem("Picmap/Update Shared Packs...", true)]
        static bool CanUpdate() { return PicmapPack.Shared().Length > 0; }

        static string Said(Update u)
        {
            if (u.problem != null) return u.Name + ": not written again, " + u.problem + ".";
            string from = Shown(u.root);
            if (!u.Changes) return u.Name + ": up to date with " + from + ".";
            const int most = 8;
            var lines = u.added.Select(n => "+ " + n).Concat(u.changed.Select(n => "~ " + n)).Concat(u.removed.Select(n => "- " + n)).ToList();
            return u.Name + ", from " + from + ": " + Count(u) + "\n" + string.Join("\n", lines.Take(most)) + (lines.Count > most ? "\n... and " + (lines.Count - most) + " more" : "");
        }

        static string Count(Update u)
        {
            var parts = new List<string>();
            if (u.added.Count > 0) parts.Add(u.added.Count + " added");
            if (u.changed.Count > 0) parts.Add(u.changed.Count + " changed");
            if (u.removed.Count > 0) parts.Add(u.removed.Count + " taken away");
            return string.Join(", ", parts);
        }

        static string Shown(string folder)
        {
            string p = Path.GetFullPath(ProjectRoot).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            return folder.StartsWith(p, StringComparison.Ordinal) ? folder.Substring(p.Length) + "/" : folder;
        }

        /// <summary>The data folders a shared pack may have been made from, the likeliest first: the one its note
        /// names, those the scene's viewers show, the project's folders beside Assets that hold an index.json, and
        /// StreamingAssets/Picmap; never PicmapOpened/, where the packs themselves are opened.</summary>
        public static List<string> Sources(string projectRoot, PicmapPackNote note)
        {
            var list = new List<string>();
            string opened = Path.GetFullPath(Path.Combine(projectRoot, PicmapPack.OpenedFolder)).TrimEnd('/', '\\');
            void Add(string folder)
            {
                if (string.IsNullOrEmpty(folder)) return;
                string f;
                try { f = Path.GetFullPath(folder).TrimEnd('/', '\\'); } catch (Exception) { return; }
                if (f == opened || list.Contains(f) || !File.Exists(Path.Combine(f, "index.json"))) return;
                list.Add(f);
            }
            if (note != null && !string.IsNullOrEmpty(note.source)) Add(Path.Combine(projectRoot, note.source));
            foreach (PicmapViewer v in UnityEngine.Object.FindObjectsByType<PicmapViewer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) Add(v.DataFolder);
            if (Directory.Exists(projectRoot))
                foreach (string dir in Directory.GetDirectories(projectRoot).OrderBy(d => d, StringComparer.Ordinal)) Add(dir);
            Add(Path.Combine(Application.streamingAssetsPath, "Picmap"));
            return list;
        }

        /// <summary>The .picmap `pack` written again (beside the system's temporary files) from the first of the data
        /// folders `sources` that holds all its datasets, and what that changes in it; nothing written when it is the
        /// same. Throws OperationCanceledException when its progress bar is cancelled.</summary>
        public static Update Prepare(string pack, IList<string> sources, bool progress = true)
        {
            var u = new Update { pack = pack };
            List<string> folders = PicmapPack.Folders(pack);
            if (folders.Count == 0) { u.problem = "it cannot be read, or holds no dataset"; return u; }
            u.root = sources.FirstOrDefault(r => folders.All(f => File.Exists(Path.Combine(r, f, "dataset.json"))));
            if (u.root == null) { u.problem = "no data folder here holds " + string.Join(" and ", folders) + " (only " + PicmapPack.OpenedFolder + "/, opened from it, may)"; return u; }
            string temp = Path.Combine(Path.GetTempPath(), "picmap_update_" + Guid.NewGuid().ToString("N") + ".picmap");
            try
            {
                PicmapPack.Write(u.root, PicmapPackChoice.Again(pack, u.root), temp, progress);
                Compare(pack, temp, u);
            }
            catch (OperationCanceledException) { if (File.Exists(temp)) File.Delete(temp); throw; }
            catch (Exception e) { if (File.Exists(temp)) File.Delete(temp); u.problem = "it could not be written: " + e.Message; return u; }
            if (u.Changes) u.written = temp;
            else File.Delete(temp);
            return u;
        }

        /// <summary>The pack written again in the place of the shared one.</summary>
        public static void Apply(Update u)
        {
            if (u.written == null) return;
            File.Copy(u.written, u.pack, true);
            File.Delete(u.written);
            u.written = null;
        }

        /// <summary>The pack written again given up.</summary>
        public static void Forget(Update u)
        {
            if (u.written != null && File.Exists(u.written)) File.Delete(u.written);
            u.written = null;
        }

        // what is in `now` and not in `was`, what is in both with other bytes, what is only in `was` (by name; when
        // each file was written does not count)
        static void Compare(string was, string now, Update u)
        {
            using (var a = new ZipArchive(File.OpenRead(was), ZipArchiveMode.Read))
            using (var b = new ZipArchive(File.OpenRead(now), ZipArchiveMode.Read))
            {
                var old = a.Entries.Where(e => !e.FullName.EndsWith("/")).ToDictionary(e => e.FullName, StringComparer.Ordinal);
                foreach (ZipArchiveEntry e in b.Entries.Where(e => !e.FullName.EndsWith("/")).OrderBy(e => e.FullName, StringComparer.Ordinal))
                {
                    if (!old.TryGetValue(e.FullName, out ZipArchiveEntry o)) u.added.Add(e.FullName);
                    else if (!Same(o, e)) u.changed.Add(e.FullName);
                    old.Remove(e.FullName);
                }
                u.removed.AddRange(old.Keys.OrderBy(n => n, StringComparer.Ordinal));
            }
        }

        static bool Same(ZipArchiveEntry a, ZipArchiveEntry b)
        {
            if (a.Length != b.Length) return false;
            using (Stream x = a.Open())
            using (Stream y = b.Open())
            {
                var bx = new byte[1 << 16];
                var by = new byte[1 << 16];
                while (true)
                {
                    int nx = Fill(x, bx), ny = Fill(y, by);
                    if (nx != ny) return false;
                    if (nx == 0) return true;
                    for (int i = 0; i < nx; i++) if (bx[i] != by[i]) return false;
                }
            }
        }

        static int Fill(Stream s, byte[] buffer)
        {
            int n = 0;
            while (n < buffer.Length)
            {
                int r = s.Read(buffer, n, buffer.Length - n);
                if (r == 0) break;
                n += r;
            }
            return n;
        }
    }
}
