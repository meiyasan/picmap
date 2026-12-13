using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// What a .picmap is to hold, or what is to be taken out of one, chosen before it is written or opened: its
    /// datasets, and in each its maps, values, feature spaces, pictures, principal components, nearest neighbours
    /// and other files, each one ticked or not (a dataset's items always go with it), with what it weighs.
    /// </summary>
    public class PicmapPackWindow : EditorWindow
    {
        [SerializeField] bool exporting;
        [SerializeField] string root, packPath;          // exporting: the data folder; opening: the .picmap
        [SerializeField] List<string> folders = new List<string>();
        [SerializeField] PicmapViewer viewer;
        [SerializeField] List<string> unfolded = new List<string>();
        PicmapPackChoice choice;
        Vector2 scroll;

        /// <summary>Shows the datasets `folders` of the data folder `root` (and its other datasets, left out) to
        /// choose what of them goes in, then writes the .picmap (PicmapPack.Export).</summary>
        public static void ShowExport(string root, List<string> folders)
        {
            var w = GetWindow<PicmapPackWindow>(true, "Export as .picmap", true);
            w.exporting = true;
            w.root = root;
            w.packPath = null;
            w.folders = new List<string>(folders);
            w.viewer = null;
            w.choice = null;
            w.Load();
            w.unfolded = w.choice != null ? w.choice.datasets.Where(d => d.on).Take(1).Select(d => d.folder).ToList() : new List<string>();
            w.minSize = new Vector2(460f, 360f);
        }

        /// <summary>Shows what the .picmap `path` holds to choose what is taken out of it, then opens that in `v`
        /// (PicmapPack.OpenNow).</summary>
        public static void ShowOpen(string path, PicmapViewer v)
        {
            PicmapPackChoice c;
            try { c = PicmapPackChoice.FromPack(path); }
            catch (System.Exception e) { EditorUtility.DisplayDialog("Open a .picmap", Path.GetFileName(path) + " could not be opened: " + e.Message, "OK"); return; }
            var w = GetWindow<PicmapPackWindow>(true, "Open " + Path.GetFileName(path), true);
            w.titleContent = new GUIContent("Open " + Path.GetFileName(path));
            w.exporting = false;
            w.root = null;
            w.packPath = path;
            w.folders = new List<string>();
            w.viewer = v;
            w.choice = c;
            w.unfolded = c.datasets.Take(1).Select(d => d.folder).ToList();
            w.minSize = new Vector2(460f, 360f);
        }

        // after a reload of the scripts: looked at again, as it was at first
        void Load()
        {
            try
            {
                if (exporting && !string.IsNullOrEmpty(root))
                {
                    choice = PicmapPackChoice.FromFolder(root, folders, true);
                    choice.Pictures(PicmapPack.Pictures.None);          // at first, as it was: no pictures
                }
                else if (!exporting && !string.IsNullOrEmpty(packPath) && File.Exists(packPath)) choice = PicmapPackChoice.FromPack(packPath);
            }
            catch (System.Exception) { choice = null; }
        }

        void OnGUI()
        {
            if (choice == null) Load();
            if (choice == null) { EditorGUILayout.HelpBox(exporting ? "The data folder can no longer be read." : "The .picmap can no longer be read.", MessageType.Warning); return; }

            EditorGUILayout.LabelField(exporting ? "What the .picmap holds" : "What is taken out of " + Path.GetFileName(packPath), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(exporting
                ? "Tick what to share. A dataset always takes its items (dataset.json and their names); a map, a value or a feature space left out is taken out of its dataset.json too."
                : "Tick what to open. What is left out stays in the .picmap; a map, a value or a feature space left out is taken out of the dataset.json opened.", EditorStyles.wordWrappedMiniLabel);
            Presets();
            EditorGUILayout.Space(2f);

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (PicmapPackDataset d in choice.datasets) DatasetGUI(d);
            EditorGUILayout.EndScrollView();

            foreach (string w in Warnings()) EditorGUILayout.HelpBox(w, MessageType.Warning);
            Footer();
        }

        // the usual ways at once, in every dataset taken
        void Presets()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("Take", EditorStyles.miniLabel, GUILayout.Width(30f));
            if (GUILayout.Button(new GUIContent("Maps and values", "Its maps and values only: no feature space, no pictures, no components or neighbours, no other file."), EditorStyles.miniButtonLeft))
                Preset(p => p.kind == PicmapPackPart.Kind.Map || p.kind == PicmapPackPart.Kind.Value);
            if (GUILayout.Button(new GUIContent("No pictures", "Everything but the thumbnails and the full pictures."), EditorStyles.miniButtonMid))
                Preset(p => p.kind != PicmapPackPart.Kind.Thumbnails && p.kind != PicmapPackPart.Kind.FullPictures);
            if (GUILayout.Button(new GUIContent("With thumbnails", "Everything but the full pictures."), EditorStyles.miniButtonMid))
                Preset(p => p.kind != PicmapPackPart.Kind.FullPictures);
            if (GUILayout.Button(new GUIContent("Everything", "Every part, the full pictures too."), EditorStyles.miniButtonRight))
                Preset(p => true);
            EditorGUILayout.EndHorizontal();
        }

        void Preset(System.Func<PicmapPackPart, bool> on)
        {
            foreach (PicmapPackDataset d in choice.datasets)
                if (d.on) foreach (PicmapPackPart p in d.parts) p.on = p.Required || on(p);
        }

        static readonly (string name, PicmapPackPart.Kind[] kinds)[] Groups =
        {
            ("Maps", new[] { PicmapPackPart.Kind.Map }),
            ("Values", new[] { PicmapPackPart.Kind.Value }),
            ("Feature spaces", new[] { PicmapPackPart.Kind.Feature }),
            ("Pictures", new[] { PicmapPackPart.Kind.Thumbnails, PicmapPackPart.Kind.FullPictures }),
            ("Components and neighbours", new[] { PicmapPackPart.Kind.Components, PicmapPackPart.Kind.Neighbours }),
            ("Other files", new[] { PicmapPackPart.Kind.Other }),
        };

        void DatasetGUI(PicmapPackDataset d)
        {
            Rect r = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight + 2f);
            bool open = Fold(r, d.folder, d.on);
            Rect size = Right(ref r);
            string label = d.name == d.folder ? d.folder : d.name + "  (" + d.folder + ")";
            d.on = EditorGUI.ToggleLeft(r, new GUIContent(label, d.folder), d.on, EditorStyles.boldLabel);
            GUI.Label(size, Size(d.on ? d.Bytes : 0, d.AllBytes), Mini);
            if (!open || !d.on) { EditorGUILayout.Space(2f); return; }

            EditorGUI.indentLevel++;
            PicmapPackPart items = d.Of(PicmapPackPart.Kind.Items).First();
            using (new EditorGUI.DisabledScope(true)) PartGUI(items);
            foreach (var g in Groups)
            {
                var parts = d.parts.Where(p => g.kinds.Contains(p.kind)).ToList();
                if (parts.Count == 0) continue;
                GroupGUI(d, g.name, parts);
            }
            EditorGUI.indentLevel--;
            EditorGUILayout.Space(4f);
        }

        void GroupGUI(PicmapPackDataset d, string name, List<PicmapPackPart> parts)
        {
            Rect r = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect());
            bool open = Fold(r, d.folder + "/" + name, true);
            Rect size = Right(ref r);
            int taken = parts.Count(p => p.on);
            EditorGUI.showMixedValue = taken > 0 && taken < parts.Count;
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            EditorGUI.BeginChangeCheck();
            bool all = EditorGUI.ToggleLeft(r, name + "  " + taken + " of " + parts.Count, taken == parts.Count);
            if (EditorGUI.EndChangeCheck()) foreach (PicmapPackPart p in parts) p.on = all;
            EditorGUI.showMixedValue = false;
            EditorGUI.indentLevel = indent;
            GUI.Label(size, Size(parts.Where(p => p.on).Sum(p => p.bytes), parts.Sum(p => p.bytes)), Mini);
            if (!open) return;
            EditorGUI.indentLevel++;
            foreach (PicmapPackPart p in parts) PartGUI(p);
            EditorGUI.indentLevel--;
        }

        void PartGUI(PicmapPackPart p)
        {
            Rect r = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect());
            r.xMin += 14f;
            Rect size = Right(ref r);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            string tip = (p.detail ?? "") + (p.Missing ? (string.IsNullOrEmpty(p.detail) ? "" : "\n") + "No file of its own here." : "");
            p.on = EditorGUI.ToggleLeft(r, new GUIContent(p.title, tip), p.Taken) || p.Required;
            EditorGUI.indentLevel = indent;
            GUI.Label(size, p.Missing ? "-" : EditorUtility.FormatBytes(p.bytes), Mini);
        }

        // the foldout arrow at the start of `r` (taken out of it); open or not, kept by `key`
        bool Fold(Rect r, string key, bool can)
        {
            Rect arrow = new Rect(r.x, r.y, 14f, r.height);
            bool open = unfolded.Contains(key);
            if (can)
            {
                bool now = EditorGUI.Foldout(arrow, open, GUIContent.none, true);
                if (now != open) { if (now) unfolded.Add(key); else unfolded.Remove(key); open = now; }
            }
            return open && can;
        }

        // `r` without its arrow and the size at its end, which is returned
        static Rect Right(ref Rect r)
        {
            r.xMin += 14f;
            var size = new Rect(r.xMax - 120f, r.y, 120f, r.height);
            r.xMax -= 124f;
            return size;
        }

        static GUIStyle mini;
        static GUIStyle Mini { get { return mini ?? (mini = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight }); } }

        static string Size(long taken, long all)
        {
            return taken == all ? EditorUtility.FormatBytes(all) : EditorUtility.FormatBytes(taken) + " of " + EditorUtility.FormatBytes(all);
        }

        IEnumerable<string> Warnings()
        {
            var on = choice.datasets.Where(d => d.on).ToList();
            if (on.Count == 0) { yield return "No dataset is ticked."; yield break; }
            foreach (PicmapPackDataset d in on)
            {
                if (d.Of(PicmapPackPart.Kind.Map).Any() && !d.Of(PicmapPackPart.Kind.Map).Any(p => p.on))
                    yield return d.folder + " keeps no map: it has nothing to show.";
                if (!string.IsNullOrEmpty(d.reference))
                {
                    PicmapPackDataset r = choice.Dataset(d.reference);
                    if (r != null && !r.on)
                        yield return d.folder + " is placed on the maps of " + d.reference + ", which is left out" +
                                     (exporting ? ": whoever opens it needs " + d.reference + " already." : ": it is shown only if " + d.reference + " is opened already.");
                }
            }
        }

        void Footer()
        {
            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            long all = choice.datasets.Sum(d => d.AllBytes);
            GUILayout.Label((exporting ? "Holds " : "Takes out ") + Size(choice.Bytes, all) + " (before compression)", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Cancel", GUILayout.Width(80f))) { Close(); GUIUtility.ExitGUI(); }
            using (new EditorGUI.DisabledScope(!choice.datasets.Any(d => d.on)))
                if (GUILayout.Button(exporting ? "Export..." : "Open", GUILayout.Width(90f)))
                    EditorApplication.delayCall += Go;          // out of the GUI: it shows panels and a progress bar
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4f);
        }

        void Go()
        {
            if (this == null || choice == null) return;
            bool done = exporting ? PicmapPack.Export(root, choice) : PicmapPack.OpenNow(packPath, viewer, choice);
            if (done) Close();
        }
    }
}
