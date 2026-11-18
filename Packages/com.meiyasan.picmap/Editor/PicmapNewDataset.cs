using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Makes a dataset - a Picmap data folder - from pictures, one file per item: a folder of them, or an archive
    /// (.tgz / .tar.gz, .tar, .zip); in subfolders, each subfolder can be a class. Optionally a table of their
    /// values (CSV: the picture's name, then one column per value) and a features file - a model's latent space,
    /// one row per item - kept as the dataset's feature space. It writes what the Python exporters write
    /// (dataset.json, ids.json, atlas_*.png, fields/*.bytes, maps/*.bytes, the entry in index.json) and a first map,
    /// the pictures' main components (PCA, 2-D and 3-D); the Picmap Writer then makes its UMAP and t-SNE mappings.
    /// </summary>
    public class PicmapNewDataset : EditorWindow
    {
        /// <summary>What to make a dataset from.</summary>
        [Serializable]
        public class Request
        {
            public string pictures = "";          // a folder of .png / .jpg / .tif (subfolders too), or an archive of them
            public bool folderClasses = true;     // pictures in subfolders: each subfolder is a class ("folder")
            public string values = "";            // a CSV, optional: first column the picture's name
            public string features = "";          // optional: a model's latent space... one row of numbers per item
            public string featuresName = "latent";
            public string name = "";
            public string about = "";
            public bool glyph;                    // bright shapes on dark: kept as their brightness, tinted by class
            public string[] planes = { "", "", "" };   // a colour picture's red, green and blue are three things: their names
            public int tile = 48;
            public string root = "";              // the data folder (index.json); empty: StreamingAssets/Picmap
        }

        Request request = new Request();
        Job job;
        Vector2 scroll;

        [MenuItem("Picmap/New Dataset...", false, 1)]
        public static void Open() { GetWindow<PicmapNewDataset>("Picmap New Dataset"); }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("A dataset from your own pictures", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("One picture file per item: a folder of them, or an archive (.tgz, .tar, .zip). Values (labels, measurements) in a CSV whose first column is the picture's name; a model's latent space in a features file.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();
            request.pictures = PicturesField(request.pictures);
            EditorGUILayout.LabelField(" ", Seen(request.pictures), EditorStyles.miniLabel);
            request.folderClasses = EditorGUILayout.Toggle(new GUIContent("Subfolders Are Classes", "Pictures sorted into subfolders (cat/, dog/... or 0/, 1/...): the subfolder is a class of each picture, the field \"folder\"."), request.folderClasses);
            request.values = PathField("Values (CSV, optional)", request.values, "csv,tsv,txt");
            request.features = PathField("Features (optional)", request.features, "npy,csv,tsv,txt,bytes,bin",
                "A model's latent space, a classifier's last layer, an embedding: one row of numbers per item. .npy (n x d, in the pictures' order: by their path, as listed in ids.json), .csv / .tsv / .txt (each row starting with the picture's name, or in that order), or float32 .bytes. Kept in the dataset as a feature space: the Picmap Writer makes mappings of it.");
            if (!string.IsNullOrEmpty(request.features))
            {
                EditorGUI.indentLevel++;
                request.featuresName = EditorGUILayout.TextField(new GUIContent("They Are", "In a word or two: \"latent\", \"my model\", \"classifier\"."), request.featuresName);
                EditorGUI.indentLevel--;
            }
            request.name = EditorGUILayout.TextField("Name", request.name);
            request.about = EditorGUILayout.TextField(new GUIContent("About", "One line: what the items are, where they come from."), request.about);
            int kind = EditorGUILayout.Popup(new GUIContent("Pictures are", "Colour: as they are. Bright shapes on dark (digits, glyphs): their brightness, tinted by class."), request.glyph ? 1 : 0, new[] { "Colour", "Bright shapes on dark" });
            request.glyph = kind == 1;
            if (!request.glyph)
            {
                EditorGUILayout.LabelField(new GUIContent("Planes (optional)", "Only if red, green and blue are three different measurements laid over one another (three filters, three time scales): their names. Then mappings are made per plane and per pair of planes."), EditorStyles.miniBoldLabel);
                EditorGUI.indentLevel++;
                string[] col = { "Red", "Green", "Blue" };
                for (int c = 0; c < 3; c++) request.planes[c] = EditorGUILayout.TextField(col[c], request.planes[c]);
                EditorGUI.indentLevel--;
            }
            int[] sizes = { 28, 32, 48, 64 };
            int si = Mathf.Max(0, Array.IndexOf(sizes, request.tile));
            request.tile = sizes[EditorGUILayout.Popup(new GUIContent("Picture size", "Each picture is kept at this many pixels a side."), si, new[] { "28 px", "32 px", "48 px", "64 px" })];
            EditorGUILayout.Space();
            string problem = Check(request);
            using (new EditorGUI.DisabledScope(problem != null || (job != null && !job.Done)))
                if (GUILayout.Button("Make the dataset")) { job = new Job(request); EditorApplication.update += Tick; }
            if (problem != null) EditorGUILayout.LabelField(problem, EditorStyles.wordWrappedMiniLabel);
            if (job != null)
            {
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(), job.Progress, job.Stage);
                if (job.Error != null) EditorGUILayout.HelpBox(job.Error, MessageType.Error);
                else if (job.Done) EditorGUILayout.HelpBox("Made: " + job.Folder + ". The Picmap Viewer shows it; make its mappings with the Picmap Writer" + (string.IsNullOrEmpty(request.features) ? "." : " (Made From: its feature space, or the pictures)."), MessageType.Info);
            }
            EditorGUILayout.EndScrollView();
        }

        void OnDisable()
        {
            if (job != null && !job.Done) job.Cancel();
        }

        void Tick()
        {
            if (job == null || job.Done) { EditorApplication.update -= Tick; return; }
            job.Step();
            Repaint();
            if (job.Done)
            {
                EditorApplication.update -= Tick;
                if (job.Error == null)
                    foreach (PicmapViewer v in FindObjectsByType<PicmapViewer>(FindObjectsSortMode.None)) { v.Reload(); v.OpenDataset(job.Folder); }
            }
        }

        // the pictures: a folder, or an archive of them
        static string PicturesField(string path)
        {
            EditorGUILayout.BeginHorizontal();
            path = EditorGUILayout.TextField(new GUIContent("Pictures", "A folder of pictures (its subfolders too), or an archive of them: .tgz / .tar.gz, .tar, .zip."), path);
            if (GUILayout.Button(new GUIContent("Folder", "Choose a folder of pictures."), EditorStyles.miniButtonLeft, GUILayout.Width(52)))
            {
                string picked = EditorUtility.OpenFolderPanel("A folder of pictures", path, "");
                if (!string.IsNullOrEmpty(picked)) { path = picked; GUI.FocusControl(null); }
            }
            if (GUILayout.Button(new GUIContent("Archive", "Choose a .tgz, .tar.gz, .tar or .zip of pictures."), EditorStyles.miniButtonRight, GUILayout.Width(56)))
            {
                string picked = EditorUtility.OpenFilePanelWithFilters("An archive of pictures", path, new[] { "Archives", "tgz,gz,tar,zip", "All", "*" });
                if (!string.IsNullOrEmpty(picked)) { path = picked; GUI.FocusControl(null); }
            }
            EditorGUILayout.EndHorizontal();
            return path;
        }

        static string PathField(string label, string path, string extensions, string tip = null)
        {
            EditorGUILayout.BeginHorizontal();
            path = EditorGUILayout.TextField(new GUIContent(label, tip), path);
            if (GUILayout.Button("...", GUILayout.Width(28)))
            {
                string picked = EditorUtility.OpenFilePanelWithFilters(label, path, new[] { label, extensions, "All", "*" });
                if (!string.IsNullOrEmpty(picked)) { path = picked; GUI.FocusControl(null); }
            }
            EditorGUILayout.EndHorizontal();
            return path;
        }

        // what the pictures field holds, in a few words (a folder is listed once per path, not at every repaint)
        static string listedPath;
        static List<string> listed;

        static List<string> Listed(string folder)
        {
            if (folder != listedPath) { listedPath = folder; listed = Directory.Exists(folder) ? Pictures(folder) : null; }
            return listed;
        }

        static string Seen(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (PicmapArchive.IsArchive(path)) return File.Exists(path) ? "an archive: unpacked when the dataset is made" : "";
            List<string> l = Listed(path);
            if (l == null) return "";
            HashSet<string> folders = new HashSet<string>();
            foreach (string f in l) folders.Add(Path.GetDirectoryName(f));
            return l.Count + " pictures" + (folders.Count > 1 ? " in " + folders.Count + " folders" : "");
        }

        /// <summary>What stops the request from being made; null when nothing does.</summary>
        public static string Check(Request r)
        {
            if (string.IsNullOrEmpty(r.pictures)) return "Choose the pictures: a folder, or an archive (.tgz, .tar, .zip).";
            if (PicmapArchive.IsArchive(r.pictures)) { if (!File.Exists(r.pictures)) return "The archive is not there."; }
            else if (!Directory.Exists(r.pictures)) return "Choose the pictures: a folder, or an archive (.tgz, .tar, .zip).";
            else if (Listed(r.pictures).Count < 3) return "The folder needs at least 3 pictures (.png, .jpg or .tif).";
            if (!string.IsNullOrEmpty(r.values) && !File.Exists(r.values)) return "The values file is not there.";
            if (!string.IsNullOrEmpty(r.features) && !File.Exists(r.features)) return "The features file is not there.";
            if (string.IsNullOrEmpty(r.name.Trim())) return "Give the dataset a name.";
            return null;
        }

        // the pictures of a folder and its subfolders, in path order (hidden files and macOS's left out)
        static List<string> Pictures(string folder)
        {
            List<string> found = new List<string>();
            foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (!PicmapArchive.IsPicture(f) || Path.GetFileName(f).StartsWith(".") || f.Replace('\\', '/').Contains("/__MACOSX/")) continue;
                found.Add(f);
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        public static string Slug(string name)
        {
            string s = System.Text.RegularExpressions.Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
            return s.Length > 0 ? s : "dataset";
        }

        /// <summary>Making a dataset, a step at a time (Step is called from the editor's update).</summary>
        public class Job
        {
            readonly Request r;
            public string Stage = "reading the pictures", Error, Folder;
            public float Progress;
            public bool Done;

            List<string> files;
            string[] ids;                         // each picture's path inside the folder or archive: its name
            string[] classOf;                     // its subfolder, when the pictures are in subfolders
            string unpacked;                      // an archive's pictures, unpacked here while the dataset is made
            Task<int> unpacking;
            float[] featX;
            int featD;
            int read, n;
            Color32[][] tiles;
            float[] X;
            int d;
            PicmapCompute pca;
            int pcaDims;
            readonly Vector3[][] made = new Vector3[2][];
            string dir;

            public Job(Request request) { r = request; }

            public void Cancel()
            {
                if (pca != null) pca.cancel = true;
                Error = "stopped";
                Done = true;
                CleanUp();
            }

            void CleanUp()
            {
                if (unpacked == null || (unpacking != null && !unpacking.IsCompleted)) return;
                try { Directory.Delete(unpacked, true); } catch (Exception) { }
                unpacked = null;
            }

            public void Step()
            {
                try
                {
                    if (files == null)
                    {
                        string from = r.pictures;
                        if (PicmapArchive.IsArchive(r.pictures))
                        {
                            // unpacked in the background, then read like a folder
                            if (unpacking == null)
                            {
                                unpacked = Path.Combine(Path.GetTempPath(), "picmap_unpack_" + Guid.NewGuid().ToString("N"));
                                string archive = r.pictures, to = unpacked;
                                unpacking = Task.Run(() => PicmapArchive.Unpack(archive, to));
                                Stage = "unpacking " + Path.GetFileName(archive);
                                return;
                            }
                            if (!unpacking.IsCompleted) return;
                            if (unpacking.IsFaulted) throw new Exception("Could not unpack the archive: " + unpacking.Exception.GetBaseException().Message);
                            from = unpacked;
                        }
                        files = Pictures(from);
                        n = files.Count;
                        if (n < 3) throw new Exception("The " + (from == unpacked ? "archive" : "folder") + " has " + n + " pictures (.png, .jpg or .tif); at least 3 are needed.");
                        Names(from);
                        if (!string.IsNullOrEmpty(r.features))
                        {
                            // read now: a file that does not fit the pictures stops it before anything is made
                            string problem = PicmapViewer.ReadFeatures(r.features, n, ids, out featX, out featD);
                            if (problem != null) throw new Exception("Features: " + problem);
                        }
                        tiles = new Color32[n][];
                    }
                    if (read < n)
                    {
                        // a batch of pictures per step, so the editor stays responsive
                        double until = EditorApplication.timeSinceStartup + 0.25;
                        while (read < n && EditorApplication.timeSinceStartup < until) { tiles[read] = Tile(files[read]); read++; }
                        Progress = 0.6f * read / n;
                        Stage = "reading the pictures: " + read + " / " + n;
                        return;
                    }
                    if (X == null) { Features(); return; }
                    if (pca == null && pcaDims < 3)
                    {
                        pcaDims = pcaDims == 0 ? 2 : 3;
                        pca = new PicmapCompute(X, n, d, "pca", pcaDims, 15, 0.1f);
                        pca.Start();
                        Stage = "main components, " + pcaDims + "-D";
                        return;
                    }
                    if (pca != null)
                    {
                        Progress = 0.6f + 0.3f * ((pcaDims - 2) + pca.progress) / 2f;
                        if (!pca.done) return;
                        if (pca.error != null) throw new Exception(pca.error);
                        Vector3[] p = new Vector3[n];
                        int seen = -1;
                        pca.Take(ref seen, p);
                        made[pcaDims - 2] = Normalised(p);
                        pca = null;
                        if (pcaDims == 2) return;
                    }
                    Stage = "writing";
                    Write();
                    Progress = 1f;
                    Stage = "done: " + n + " items";
                    Done = true;
                    CleanUp();
                }
                catch (Exception e)
                {
                    Error = e.Message;
                    Stage = "stopped";
                    Done = true;
                    CleanUp();
                }
            }

            // each picture's name: its path from the folder all of them are in ("3/img_7.png"); and its subfolder
            void Names(string from)
            {
                string[][] parts = new string[n][];
                string root = Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                for (int i = 0; i < n; i++) parts[i] = Path.GetFullPath(files[i]).Substring(root.Length).Replace('\\', '/').Split('/');
                // an archive often wraps everything in one folder (mnist_png/...): that folder is left out of the names
                int common = 0;
                while (Array.TrueForAll(parts, p => p.Length > common + 1 && p[common] == parts[0][common])) common++;
                ids = new string[n];
                classOf = new string[n];
                HashSet<string> folders = new HashSet<string>();
                for (int i = 0; i < n; i++)
                {
                    ids[i] = string.Join("/", parts[i], common, parts[i].Length - common);
                    classOf[i] = parts[i].Length - common > 1 ? parts[i][common] : "";
                    folders.Add(classOf[i]);
                }
                if (!r.folderClasses || folders.Count < 2) classOf = null;
            }

            // one picture, at the tile's size (stretched to a square), as the atlas keeps it
            Color32[] Tile(string file)
            {
                Texture2D src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    if (!PicmapImage.Load(src, File.ReadAllBytes(file))) throw new Exception("not a picture: " + Path.GetFileName(file));
                    int t = r.tile;
                    Color32[] px = new Color32[t * t];
                    for (int y = 0; y < t; y++)
                        for (int x = 0; x < t; x++)
                        {
                            Color c = src.GetPixelBilinear((x + 0.5f) / t, (y + 0.5f) / t);
                            if (r.glyph)
                            {
                                // its brightness, as white of that opacity: tinted by the class colour when drawn
                                float b = Mathf.Clamp01((0.299f * c.r + 0.587f * c.g + 0.114f * c.b) * c.a);
                                px[y * t + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(b * 255f));
                            }
                            else px[y * t + x] = new Color32((byte)Mathf.RoundToInt(c.r * 255f), (byte)Mathf.RoundToInt(c.g * 255f), (byte)Mathf.RoundToInt(c.b * 255f), 255);
                        }
                    return px;
                }
                finally { DestroyImmediate(src); }
            }

            // what the main components are worked from: each picture made small, its planes side by side (as the viewer does)
            void Features()
            {
                int t = r.tile, planes = r.glyph ? 1 : 3;
                int f = Mathf.Max(1, Mathf.CeilToInt(t / (r.glyph ? 28f : 16f))), side = t / f;
                d = side * side * planes;
                X = new float[n * d];
                for (int i = 0; i < n; i++)
                    for (int q = 0; q < planes; q++)
                        for (int y = 0; y < side; y++)
                            for (int x = 0; x < side; x++)
                            {
                                float sum = 0f;
                                for (int yy = 0; yy < f; yy++)
                                    for (int xx = 0; xx < f; xx++)
                                    {
                                        Color32 c = tiles[i][(y * f + yy) * t + x * f + xx];
                                        sum += r.glyph ? c.a : q == 0 ? c.r : q == 1 ? c.g : c.b;
                                    }
                                X[i * d + q * side * side + y * side + x] = sum / (255f * f * f);
                            }
                Stage = "main components";
            }

            static Vector3[] Normalised(Vector3[] p)
            {
                Vector3 mean = Vector3.zero;
                foreach (Vector3 v in p) mean += v;
                mean /= Mathf.Max(1, p.Length);
                float big = 1e-9f;
                for (int i = 0; i < p.Length; i++) { p[i] -= mean; big = Mathf.Max(big, Mathf.Abs(p[i].x), Mathf.Abs(p[i].y), Mathf.Abs(p[i].z)); }
                for (int i = 0; i < p.Length; i++) p[i] /= big;
                return p;
            }

            void Write()
            {
                string root = string.IsNullOrEmpty(r.root) ? Path.Combine(Application.streamingAssetsPath, "Picmap") : r.root;
                Folder = Slug(r.name);
                dir = Path.Combine(root, Folder);
                if (Directory.Exists(dir)) throw new Exception("There is a dataset folder called \"" + Folder + "\" already: give another name.");
                Directory.CreateDirectory(Path.Combine(dir, "maps"));
                Directory.CreateDirectory(Path.Combine(dir, "fields"));

                PicDataset ds = new PicDataset
                {
                    format = 1, folder = Folder, name = r.name.Trim(), mode = "standard", n = n,
                    about = string.IsNullOrEmpty(r.about) ? n + " pictures." : r.about.Trim(),
                    glyph = r.glyph, default_map = "pca2", choices = new string[0], n_choices = 0,
                    channels = !r.glyph && r.planes != null && r.planes.Length == 3 && Array.TrueForAll(r.planes, s => !string.IsNullOrEmpty(s)) ? (string[])r.planes.Clone() : new string[0],
                    picture_axes = new PicPictureAxes(), pc_variance = new float[0], features = new PicFeatureSpace[0]
                };

                // the pictures' names, for values and features given by name
                File.WriteAllText(Path.Combine(dir, "ids.json"), PicmapSource.IdsJson(ids));

                // the pictures, in atlases of at most 4096 pixels a side, row by row from the top
                int t = r.tile, columns = Mathf.Min(4096 / t, Mathf.CeilToInt(Mathf.Sqrt(n))), rowsMax = 4096 / t, perAtlas = columns * rowsMax;
                List<PicAtlas> atlases = new List<PicAtlas>();
                for (int first = 0, k = 0; first < n; first += perAtlas, k++)
                {
                    int count = Mathf.Min(perAtlas, n - first), rows = Mathf.CeilToInt(count / (float)columns);
                    Texture2D atlas = new Texture2D(columns * t, rows * t, TextureFormat.RGBA32, false);
                    atlas.SetPixels32(new Color32[atlas.width * atlas.height]);
                    for (int j = 0; j < count; j++)
                        atlas.SetPixels32((j % columns) * t, atlas.height - (j / columns + 1) * t, t, t, tiles[first + j]);
                    string file = "atlas_" + k + ".png";
                    File.WriteAllBytes(Path.Combine(dir, file), atlas.EncodeToPNG());
                    DestroyImmediate(atlas);
                    atlases.Add(new PicAtlas { file = file, tile = t, columns = columns, rows = rows, first = first, count = count });
                }
                ds.atlases = atlases.ToArray();

                List<PicField> fields = new List<PicField>(Values());
                if (classOf != null)
                {
                    string name = fields.Exists(f => f.name == "folder") ? "subfolder" : "folder";
                    PicField folder = new PicField { name = name, title = "folder", about = "the subfolder the picture was in", file = "fields/" + name + ".bytes", categories = new string[0] };
                    Category(folder, classOf);
                    fields.Add(folder);
                    if (string.IsNullOrEmpty(r.about)) ds.about = n + " pictures in " + folder.categories.Length + " folders.";
                }
                ds.fields = fields.ToArray();
                foreach (PicField f in ds.fields)
                    if (f.type == "category") { ds.default_color = f.name; ds.choices = Append(f.categories, "other"); ds.n_choices = f.categories.Length; break; }
                if (string.IsNullOrEmpty(ds.default_color) && ds.fields.Length > 0) ds.default_color = ds.fields[0].name;

                // the features given: the dataset's feature space, as read (the Writer standardises it when mapping)
                if (featX != null)
                {
                    string slug = Slug(string.IsNullOrEmpty(r.featuresName) ? "features" : r.featuresName);
                    PicFeatureSpace s = new PicFeatureSpace { name = slug, title = string.IsNullOrEmpty(r.featuresName) ? slug : r.featuresName.Trim(), about = "from " + Path.GetFileName(r.features), dims = featD, file = "features/" + slug + ".bytes" };
                    Directory.CreateDirectory(Path.Combine(dir, "features"));
                    byte[] bytes = new byte[featX.Length * 4];
                    Buffer.BlockCopy(featX, 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(Path.Combine(dir, s.file), bytes);
                    ds.features = new[] { s };
                }

                // the first map: the pictures' main components
                List<PicMap> maps = new List<PicMap>();
                for (int k = 0; k < 2; k++)
                {
                    string name = "pca" + (k + 2);
                    WritePoints(Path.Combine(dir, "maps", name + ".bytes"), made[k]);
                    maps.Add(new PicMap { name = name, title = "PCA", method = "pca", dims = k + 2, settings = "the pictures' main components", group = "", file = "maps/" + name + ".bytes", quality = -1f });
                }
                ds.maps = maps.ToArray();
                File.WriteAllText(Path.Combine(dir, "dataset.json"), JsonUtility.ToJson(ds, true));

                // listed in index.json
                string index = Path.Combine(root, "index.json");
                PicIndex idx = File.Exists(index) ? JsonUtility.FromJson<PicIndex>(File.ReadAllText(index)) : null;
                List<PicIndexEntry> list = new List<PicIndexEntry>(idx != null && idx.datasets != null ? idx.datasets : new PicIndexEntry[0]);
                list.RemoveAll(e => e.folder == Folder);
                list.Add(new PicIndexEntry { folder = Folder, name = ds.name, mode = ds.mode, n = n, about = ds.about });
                File.WriteAllText(index, JsonUtility.ToJson(new PicIndex { datasets = list.ToArray() }, true));
                AssetDatabase.Refresh();
            }

            static string[] Append(string[] a, string more) { string[] b = new string[a.Length + 1]; Array.Copy(a, b, a.Length); b[a.Length] = more; return b; }

            static void WritePoints(string file, Vector3[] p)
            {
                byte[] bytes = new byte[p.Length * 12];
                for (int i = 0; i < p.Length; i++)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes(p[i].x), 0, bytes, i * 12, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(p[i].y), 0, bytes, i * 12 + 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(p[i].z), 0, bytes, i * 12 + 8, 4);
                }
                File.WriteAllBytes(file, bytes);
            }

            // a class per item ("" none): its index in the field's categories, whole-number classes in their order
            // (0, 1, 2 ... not as first met); written to the field's file
            void Category(PicField field, string[] values)
            {
                List<string> classes = new List<string>();
                int[] codes = new int[n];
                for (int i = 0; i < n; i++)
                {
                    string v = values[i];
                    if (v.Length == 0) { codes[i] = -1; continue; }                      // no value: no class
                    int k = classes.IndexOf(v);
                    if (k < 0) { classes.Add(v); k = classes.Count - 1; }
                    codes[i] = k;
                }
                int dummy;
                if (classes.TrueForAll(x => int.TryParse(x, out dummy)))
                {
                    List<string> sorted = new List<string>(classes);
                    sorted.Sort((a, b) => int.Parse(a).CompareTo(int.Parse(b)));
                    for (int i = 0; i < n; i++) if (codes[i] >= 0) codes[i] = sorted.IndexOf(classes[codes[i]]);
                    classes = sorted;
                }
                byte[] bytes = new byte[n * 4];
                Buffer.BlockCopy(codes, 0, bytes, 0, bytes.Length);
                field.type = "category"; field.categories = classes.ToArray();
                File.WriteAllBytes(Path.Combine(dir, field.file), bytes);
            }

            // the CSV: first column the picture's name (its path, its file name, with or without its extension); a
            // column of numbers is a value - unless they are whole numbers taking few values (30 at most: a digit, a
            // class code), which are classes - any other a class
            PicField[] Values()
            {
                if (string.IsNullOrEmpty(r.values)) return new PicField[0];
                string[] lines = File.ReadAllLines(r.values);
                if (lines.Length < 2) return new PicField[0];
                char sep = lines[0].Contains(";") && !lines[0].Contains(",") ? ';' : lines[0].Contains("\t") ? '\t' : ',';
                string[] head = Split(lines[0], sep);
                List<string[]> rows = new List<string[]>();
                List<string> names = new List<string>();
                for (int l = 1; l < lines.Length; l++)
                {
                    if (lines[l].Trim().Length == 0) continue;
                    string[] row = Split(lines[l], sep);
                    rows.Add(row);
                    names.Add(row.Length > 0 ? row[0].Trim().Trim('"') : "");
                }
                int[] rowOf = PicmapViewer.RowsByName(names, ids, n);
                if (rowOf == null) throw new Exception("No row of the values file names a picture (its first column must be the picture's name: \"" + ids[0] + "\", or its file name).");
                string[][] cells = new string[n][];
                for (int i = 0; i < n; i++) cells[i] = rowOf[i] >= 0 ? rows[rowOf[i]] : null;
                List<PicField> fields = new List<PicField>();
                for (int c = 1; c < head.Length; c++)
                {
                    string name = Slug(head[c]);
                    bool numbers = true, whole = true;
                    HashSet<string> distinct = new HashSet<string>();
                    for (int i = 0; i < n && numbers; i++)
                    {
                        string v = Cell(cells[i], c);
                        float f;
                        if (v.Length == 0) continue;
                        if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) numbers = false;
                        else { if (f != Mathf.Round(f) || v.Contains(".")) whole = false; distinct.Add(v); }
                    }
                    if (numbers && whole && distinct.Count <= 30) numbers = false;
                    PicField field = new PicField { name = name, title = head[c].Trim(), file = "fields/" + name + ".bytes", categories = new string[0] };
                    if (numbers)
                    {
                        float[] vals = new float[n];
                        float lo = float.MaxValue, hi = float.MinValue;
                        for (int i = 0; i < n; i++)
                        {
                            float f;
                            vals[i] = float.TryParse(Cell(cells[i], c), NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : float.NaN;
                            if (!float.IsNaN(vals[i])) { lo = Mathf.Min(lo, vals[i]); hi = Mathf.Max(hi, vals[i]); }
                        }
                        if (lo > hi) { lo = 0f; hi = 0f; }
                        for (int i = 0; i < n; i++) if (float.IsNaN(vals[i])) vals[i] = lo;      // no value: the lowest
                        byte[] bytes = new byte[n * 4];
                        Buffer.BlockCopy(vals, 0, bytes, 0, bytes.Length);
                        File.WriteAllBytes(Path.Combine(dir, field.file), bytes);
                        field.type = "number"; field.min = lo; field.max = hi;
                    }
                    else
                    {
                        string[] v = new string[n];
                        for (int i = 0; i < n; i++) v[i] = Cell(cells[i], c);
                        Category(field, v);
                    }
                    fields.Add(field);
                }
                return fields.ToArray();
            }

            static string Cell(string[] row, int c) { return row != null && c < row.Length ? row[c].Trim().Trim('"') : ""; }

            static string[] Split(string line, char sep)
            {
                // a cell in quotes may hold the separator
                List<string> cells = new List<string>();
                System.Text.StringBuilder cell = new System.Text.StringBuilder();
                bool quoted = false;
                foreach (char ch in line)
                {
                    if (ch == '"') quoted = !quoted;
                    else if (ch == sep && !quoted) { cells.Add(cell.ToString()); cell.Length = 0; }
                    else cell.Append(ch);
                }
                cells.Add(cell.ToString());
                return cells.ToArray();
            }
        }
    }
}
