using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEngine;

namespace Picmap
{
    /// <summary>One part of a dataset a .picmap may take or leave: a map, a value, a feature space, the thumbnails,
    /// the full pictures, the principal components, the nearest neighbours, another file or folder; its items
    /// (dataset.json and the items' names) are always taken.</summary>
    public sealed class PicmapPackPart
    {
        public enum Kind { Items, Map, Value, Feature, Thumbnails, FullPictures, Components, Neighbours, Other }

        public Kind kind;
        /// <summary>A map's, value's or feature space's name; another file's or folder's path in the dataset.</summary>
        public string key;
        public string title, detail;
        /// <summary>A map or feature space made in the editor (listed in mappings.json, not in dataset.json).</summary>
        public bool madeHere;
        /// <summary>Its files, by their path in the dataset's folder.</summary>
        public readonly List<string> files = new List<string>();
        public long bytes;
        public bool on = true;

        public bool Required { get { return kind == Kind.Items; } }
        /// <summary>Named by the dataset but with no file of its own here (taken as named, which changes nothing).</summary>
        public bool Missing { get { return files.Count == 0; } }
        public bool Taken { get { return on || Required; } }
    }

    /// <summary>A dataset a .picmap may hold, part by part.</summary>
    public sealed class PicmapPackDataset
    {
        public string folder, name, reference;
        public bool on = true;
        public readonly List<PicmapPackPart> parts = new List<PicmapPackPart>();
        internal string datasetJson, mappingsJson;
        readonly Dictionary<string, PicmapPackPart> owner = new Dictionary<string, PicmapPackPart>(StringComparer.Ordinal);

        public IEnumerable<PicmapPackPart> Of(PicmapPackPart.Kind kind) { return parts.Where(p => p.kind == kind); }

        /// <summary>What it puts in, in bytes (nothing when it is left out).</summary>
        public long Bytes { get { return on ? parts.Where(p => p.Taken).Sum(p => p.bytes) : 0; } }
        public long AllBytes { get { return parts.Sum(p => p.bytes); } }

        /// <summary>True when the file `rel` (its path in the dataset's folder) goes in: a file of a part taken; not a
        /// system file, a copy kept before an edit, nor a file it did not have when it was looked at.</summary>
        public bool Takes(string rel) { return owner.TryGetValue(rel, out PicmapPackPart p) && p.Taken; }

        internal void Own(string rel, long size, PicmapPackPart p)
        {
            if (owner.ContainsKey(rel)) return;
            owner[rel] = p;
            p.files.Add(rel);
            p.bytes += size;
        }

        /// <summary>Its dataset.json as it goes in: without the maps, values and feature spaces left out (a default
        /// map or colouring left out gives way to the first one kept), saying it has no principal components or
        /// neighbours when those are left out; as it was, byte for byte, when nothing named in it is left out.</summary>
        public string DatasetJson() { return Filtered(datasetJson, false); }

        /// <summary>Its mappings.json (the maps made in the editor) as it goes in; null when it has none.</summary>
        public string MappingsJson() { return Filtered(mappingsJson, true); }

        string Filtered(string json, bool made)
        {
            if (json == null) return null;
            var off = parts.Where(p => !p.Taken && p.madeHere == made).ToList();
            bool noPcs = !made && parts.Any(p => p.kind == PicmapPackPart.Kind.Components && !p.Taken);
            bool noNn = !made && parts.Any(p => p.kind == PicmapPackPart.Kind.Neighbours && !p.Taken);
            var offMaps = new HashSet<string>(off.Where(p => p.kind == PicmapPackPart.Kind.Map).Select(p => p.key));
            var offValues = new HashSet<string>(off.Where(p => p.kind == PicmapPackPart.Kind.Value).Select(p => p.key));
            var offFeatures = new HashSet<string>(off.Where(p => p.kind == PicmapPackPart.Kind.Feature).Select(p => p.key));
            if (offMaps.Count == 0 && offValues.Count == 0 && offFeatures.Count == 0 && !noPcs && !noNn) return json;
            PicmapJson.JsonObject o;
            try { o = PicmapJson.Parse(json) as PicmapJson.JsonObject; }
            catch (FormatException) { return json; }
            if (o == null) return json;
            Drop(o, "maps", offMaps);
            Drop(o, "fields", offValues);
            Drop(o, "features", offFeatures);
            if (noPcs && o.Has("n_pcs")) o["n_pcs"] = PicmapJson.JsonRaw.Number(0);
            if (noNn && o.Has("k_neighbors")) o["k_neighbors"] = PicmapJson.JsonRaw.Number(0);
            if (!made)
            {
                if (offMaps.Contains(o.Text("default_map") ?? "")) o["default_map"] = FirstName(o["maps"]) ?? "";
                if (offValues.Contains(o.Text("default_color") ?? "")) o["default_color"] = FirstName(o["fields"]) ?? "";
            }
            return PicmapJson.Write(o) + "\n";
        }

        static void Drop(PicmapJson.JsonObject o, string key, HashSet<string> names)
        {
            if (names.Count == 0 || !(o[key] is List<object> list)) return;
            list.RemoveAll(e => e is PicmapJson.JsonObject entry && names.Contains(entry.Text("name") ?? ""));
        }

        static string FirstName(object list)
        {
            if (!(list is List<object> l)) return null;
            foreach (object e in l) if (e is PicmapJson.JsonObject o && !string.IsNullOrEmpty(o.Text("name"))) return o.Text("name");
            return null;
        }
    }

    /// <summary>What a .picmap was written from and what of it was left out (its picmap-pack.json, beside its index):
    /// how it is written again from the same data as they are then (PicmapSharedPacks).</summary>
    [Serializable]
    public class PicmapPackNote
    {
        public const string Entry = "picmap-pack.json";
        /// <summary>The data folder it was written from, by its path in the project ("" when it is not in it).</summary>
        public string source = "";
        public PicmapPackLeftOut[] left_out = new PicmapPackLeftOut[0];
    }

    /// <summary>A part of a dataset a .picmap left out (`kind` a PicmapPackPart.Kind), or a dataset it is placed on
    /// that it left out (`kind` "Dataset").</summary>
    [Serializable]
    public class PicmapPackLeftOut { public string folder = "", kind = "", key = ""; }

    /// <summary>
    /// What a .picmap is to hold (written from a data folder) or what is to be taken out of one (opened): its
    /// datasets and each one's parts, every one of which can be left out but a dataset's items. Looked at once,
    /// then chosen (PicmapPackWindow), then written (PicmapPack.Write) or opened (PicmapPack.Unpack).
    /// </summary>
    public sealed class PicmapPackChoice
    {
        public readonly List<PicmapPackDataset> datasets = new List<PicmapPackDataset>();

        public PicmapPackDataset Dataset(string folder) { return datasets.FirstOrDefault(d => d.folder == folder); }

        public const string DatasetKind = "Dataset";

        /// <summary>The note of the .picmap it writes from the data folder `root`: that folder by its path in the
        /// project `projectRoot` ("" outside it), and what it leaves out - the parts not taken of the datasets taken,
        /// the datasets they are placed on that are not taken.</summary>
        public PicmapPackNote Note(string root, string projectRoot)
        {
            var left = new List<PicmapPackLeftOut>();
            foreach (PicmapPackDataset d in datasets.Where(x => x.on))
            {
                foreach (PicmapPackPart p in d.parts)
                    if (!p.Taken) left.Add(new PicmapPackLeftOut { folder = d.folder, kind = p.kind.ToString(), key = p.key ?? "" });
                PicmapPackDataset r = string.IsNullOrEmpty(d.reference) ? null : Dataset(d.reference);
                if (r != null && !r.on && !left.Any(l => l.folder == r.folder && l.kind == DatasetKind))
                    left.Add(new PicmapPackLeftOut { folder = r.folder, kind = DatasetKind });
            }
            return new PicmapPackNote { source = Inside(root, projectRoot), left_out = left.ToArray() };
        }

        // the folder `folder` by its path in `projectRoot`; "" when it is not in it
        static string Inside(string folder, string projectRoot)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(projectRoot)) return "";
            string f = Path.GetFullPath(folder).TrimEnd('/', '\\'), p = Path.GetFullPath(projectRoot).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            return f.StartsWith(p, StringComparison.Ordinal) ? f.Substring(p.Length).Replace('\\', '/') : "";
        }

        /// <summary>The note of the .picmap `path`; null when it has none (written before notes) or cannot be read.</summary>
        public static PicmapPackNote ReadNote(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    string json = Entry(zip, PicmapPackNote.Entry);
                    PicmapPackNote note = json != null ? JsonUtility.FromJson<PicmapPackNote>(json) : null;
                    if (note != null && note.left_out == null) note.left_out = new PicmapPackLeftOut[0];
                    return note;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>The .picmap `path` as it is to be written again from the data folder `root`, as the data are now:
        /// its datasets, with the ones they are placed on now unless it left them out, each part taken but those its
        /// note says it left out (a map, a value, a feature space... added since is taken). Pictures are taken only
        /// when it holds them: thumbnails or full pictures made since are not added. A pack with no note (written
        /// before notes, every part but the pictures) leaves out the components and neighbours it does not hold.</summary>
        public static PicmapPackChoice Again(string path, string root)
        {
            PicmapPackNote note = ReadNote(path);
            PicmapPackChoice held = FromPack(path);
            var left = new HashSet<string>(note != null ? note.left_out.Where(l => l != null).Select(l => l.folder + "\n" + l.kind + "\n" + (l.key ?? "")) : Enumerable.Empty<string>());
            var folders = new List<string>();
            foreach (PicmapPackDataset d in held.datasets)
            {
                if (!folders.Contains(d.folder)) folders.Add(d.folder);
                foreach (string f in PicmapPack.Folders(root, d.folder).Skip(1))
                    if (!folders.Contains(f) && !left.Contains(f + "\n" + DatasetKind + "\n")) folders.Add(f);
            }
            PicmapPackChoice c = FromFolder(root, folders);
            foreach (PicmapPackDataset d in c.datasets)
            {
                PicmapPackDataset was = held.Dataset(d.folder);
                foreach (PicmapPackPart p in d.parts)
                {
                    bool picture = p.kind == PicmapPackPart.Kind.Thumbnails || p.kind == PicmapPackPart.Kind.FullPictures;
                    bool heldKind = was != null && was.parts.Any(x => x.kind == p.kind && !x.Missing);
                    if (picture) p.on = heldKind;
                    else if (note != null) p.on = !left.Contains(d.folder + "\n" + p.kind + "\n" + (p.key ?? ""));
                    else if (p.kind == PicmapPackPart.Kind.Components || p.kind == PicmapPackPart.Kind.Neighbours) p.on = was == null || heldKind;
                    else p.on = true;
                }
            }
            return c;
        }

        /// <summary>What goes in, in bytes.</summary>
        public long Bytes { get { return datasets.Sum(d => d.Bytes); } }

        /// <summary>The pictures taken: none, the thumbnails, or the thumbnails and the full pictures (every dataset).</summary>
        public void Pictures(PicmapPack.Pictures what)
        {
            foreach (PicmapPackDataset d in datasets)
                foreach (PicmapPackPart p in d.parts)
                {
                    if (p.kind == PicmapPackPart.Kind.Thumbnails) p.on = what != PicmapPack.Pictures.None;
                    if (p.kind == PicmapPackPart.Kind.FullPictures) p.on = what == PicmapPack.Pictures.All;
                }
        }

        /// <summary>The datasets `folders` of the data folder `root`, taken, with their thumbnails and not their full
        /// pictures; with `others`, the data folder's other datasets too (its index's), left out.</summary>
        public static PicmapPackChoice FromFolder(string root, IList<string> folders, bool others = false)
        {
            var c = new PicmapPackChoice();
            var names = new Dictionary<string, string>();
            PicIndex index = ReadIndex(Path.Combine(root, "index.json"));
            if (index != null && index.datasets != null)
                foreach (PicIndexEntry e in index.datasets) if (e != null && !string.IsNullOrEmpty(e.folder) && !names.ContainsKey(e.folder)) names[e.folder] = e.name;
            var all = new List<string>(folders);
            if (others) all.AddRange(names.Keys.Where(f => !all.Contains(f) && Directory.Exists(Path.Combine(root, f))));
            foreach (string f in all)
            {
                string dir = Path.Combine(root, f);
                var files = Directory.Exists(dir)
                    ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(p => new KeyValuePair<string, long>(p.Substring(dir.Length + 1).Replace('\\', '/'), new FileInfo(p).Length)).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList()
                    : new List<KeyValuePair<string, long>>();
                string json = Text(Path.Combine(dir, "dataset.json")), made = Text(Path.Combine(dir, "mappings.json"));
                PicmapPackDataset d = Build(f, names.TryGetValue(f, out string n) ? n : f, json, made, files);
                d.on = folders.Contains(f);
                c.datasets.Add(d);
            }
            c.Pictures(PicmapPack.Pictures.Thumbnails);
            return c;
        }

        /// <summary>The datasets of the .picmap `path`, every part taken.</summary>
        public static PicmapPackChoice FromPack(string path)
        {
            var c = new PicmapPackChoice();
            using (var stream = File.OpenRead(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                ZipArchiveEntry indexEntry = zip.GetEntry("index.json");
                if (indexEntry == null) throw new InvalidDataException("it has no index.json: not a .picmap");
                PicIndex index;
                using (var r = new StreamReader(indexEntry.Open())) index = JsonUtility.FromJson<PicIndex>(r.ReadToEnd());
                foreach (PicIndexEntry e in index != null && index.datasets != null ? index.datasets : new PicIndexEntry[0])
                {
                    if (e == null || string.IsNullOrEmpty(e.folder) || c.Dataset(e.folder) != null) continue;
                    string top = e.folder + "/";
                    var files = zip.Entries.Where(z => z.FullName.StartsWith(top, StringComparison.Ordinal) && !z.FullName.EndsWith("/"))
                                           .Select(z => new KeyValuePair<string, long>(z.FullName.Substring(top.Length), z.Length)).ToList();
                    c.datasets.Add(Build(e.folder, string.IsNullOrEmpty(e.name) ? e.folder : e.name, Entry(zip, top + "dataset.json"), Entry(zip, top + "mappings.json"), files));
                }
            }
            return c;
        }

        static string Entry(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) return null;
            using (var r = new StreamReader(e.Open())) return r.ReadToEnd();
        }

        static string Text(string path) { return File.Exists(path) ? File.ReadAllText(path) : null; }

        static PicIndex ReadIndex(string path)
        {
            if (!File.Exists(path)) return null;
            try { return JsonUtility.FromJson<PicIndex>(File.ReadAllText(path)); } catch (Exception) { return null; }
        }

        static T Read<T>(string json) where T : class, new()
        {
            if (string.IsNullOrEmpty(json)) return new T();
            try { return JsonUtility.FromJson<T>(json) ?? new T(); } catch (Exception) { return new T(); }
        }

        /// <summary>System files and the copies kept before an edit: never in a .picmap.</summary>
        public static bool Hidden(string rel)
        {
            string name = Path.GetFileName(rel);
            return name.StartsWith(".") || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
        }

        static string Norm(string file) { return (file ?? "").Replace('\\', '/'); }

        // a dataset's parts, from its dataset.json, its mappings.json and its files (path in its folder, size)
        static PicmapPackDataset Build(string folder, string name, string json, string made, IEnumerable<KeyValuePair<string, long>> files)
        {
            var d = new PicmapPackDataset { folder = folder, name = name, datasetJson = json, mappingsJson = made };
            PicDataset head = Read<PicDataset>(json);
            PicMappings own = Read<PicMappings>(made);
            d.reference = head.reference;
            PicmapPackPart Add(PicmapPackPart.Kind kind, string key, string title, string detail, bool here = false)
            {
                var p = new PicmapPackPart { kind = kind, key = key, title = title, detail = detail, madeHere = here };
                d.parts.Add(p);
                return p;
            }
            var items = Add(PicmapPackPart.Kind.Items, "", "Its items", "dataset.json and the items' names: always taken");
            var byFile = new Dictionary<string, PicmapPackPart>(StringComparer.Ordinal);
            void Named(PicmapPackPart p, string file) { if (!string.IsNullOrEmpty(file) && !byFile.ContainsKey(Norm(file))) byFile[Norm(file)] = p; }
            foreach (PicMap m in head.maps ?? new PicMap[0])
                if (m != null) Named(Add(PicmapPackPart.Kind.Map, m.name, MapTitle(m), m.settings), m.file);
            foreach (PicMap m in own.maps ?? new PicMap[0])
                if (m != null) Named(Add(PicmapPackPart.Kind.Map, m.name, MapTitle(m) + " (made here)", m.settings, true), m.file);
            foreach (PicField f in head.fields ?? new PicField[0])
                if (f != null) Named(Add(PicmapPackPart.Kind.Value, f.name, f.Shown, f.about), f.file);
            foreach (PicFeatureSpace f in head.features ?? new PicFeatureSpace[0])
                if (f != null) Named(Add(PicmapPackPart.Kind.Feature, f.name, f.Shown + " (" + f.dims + " numbers)", f.about), f.file);
            foreach (PicFeatureSpace f in own.features ?? new PicFeatureSpace[0])
                if (f != null) Named(Add(PicmapPackPart.Kind.Feature, f.name, f.Shown + " (" + f.dims + " numbers, made here)", f.about, true), f.file);
            var thumbnails = Add(PicmapPackPart.Kind.Thumbnails, "", "Thumbnails", "the small pictures drawn on the map");
            foreach (PicAtlas a in head.atlases ?? new PicAtlas[0]) if (a != null) Named(thumbnails, a.file);
            string full = PicmapPack.FullPicturesFolder(head.full_image_url);
            var fullPart = Add(PicmapPackPart.Kind.FullPictures, full, "Full pictures", "shown when an item is opened (" + full + "/)");
            var pcs = Add(PicmapPackPart.Kind.Components, "pcs.bytes", "Principal components", (head.n_pcs > 0 ? head.n_pcs + " an item: " : "") + "the mapping PCA on any component, the maps made here, new items placed on the maps");
            var nn = Add(PicmapPackPart.Kind.Neighbours, "neighbors.bytes", "Nearest neighbours", (head.k_neighbors > 0 ? head.k_neighbors + " an item: " : "") + "listed in the Item panel");
            var others = new Dictionary<string, PicmapPackPart>(StringComparer.Ordinal);
            foreach (var kv in files)
            {
                string rel = Norm(kv.Key);
                if (Hidden(rel)) continue;
                PicmapPackPart p;
                if (rel == "dataset.json" || rel == "ids.json" || rel == "mappings.json") p = items;
                else if (byFile.TryGetValue(rel, out PicmapPackPart named)) p = named;
                else if (rel == full || rel.StartsWith(full + "/", StringComparison.Ordinal)) p = fullPart;
                else if (rel == "pcs.bytes") p = pcs;
                else if (rel == "neighbors.bytes") p = nn;
                else
                {
                    int slash = rel.IndexOf('/');
                    string top = slash > 0 ? rel.Substring(0, slash) : rel;
                    if (!others.TryGetValue(top, out p))
                        others[top] = p = Add(PicmapPackPart.Kind.Other, top, slash > 0 ? top + "/" : top, slash > 0 ? "a folder of the dataset" : "a file of the dataset");
                }
                d.Own(rel, kv.Value, p);
            }
            // pictures, components and neighbours it does not have: nothing to choose
            d.parts.RemoveAll(p => p.Missing && (p.kind == PicmapPackPart.Kind.Thumbnails || p.kind == PicmapPackPart.Kind.FullPictures ||
                                                 p.kind == PicmapPackPart.Kind.Components || p.kind == PicmapPackPart.Kind.Neighbours));
            return d;
        }

        static string MapTitle(PicMap m)
        {
            string t = string.IsNullOrEmpty(m.title) ? m.name : m.title;
            return m.dims > 0 && !t.Contains(m.dims + "-D") ? t + " (" + m.dims + "-D)" : t;
        }
    }
}
