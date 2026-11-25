using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Picmap
{
    /// <summary>The Writer's Inspector: the dataset, the list of mappings the viewer offers (made, renamed,
    /// reordered, removed here), and a new mapping: a method, its options, a title.</summary>
    [CustomEditor(typeof(PicmapWriter))]
    public class PicmapWriterEditor : Editor
    {
        readonly List<string> keys = new List<string>();
        ReorderableList list;
        PicmapViewer v;
        string listOf = "";

        public override bool RequiresConstantRepaint()
        {
            return ((PicmapWriter)target).Computing;
        }

        static string Clean(string s)
        {
            return (s ?? "").Replace("/", " per ").Replace("&", "and");
        }

        void MakeList()
        {
            list = new ReorderableList(keys, typeof(string), true, true, true, true);
            list.elementHeight = EditorGUIUtility.singleLineHeight * 2f + 6f;
            list.drawHeaderCallback = r => EditorGUI.LabelField(r, new GUIContent("Mappings of " + listOf, "The viewer's Mapping list for this dataset, in this order and under these names. Drag to reorder; the name can be edited."));
            list.drawElementCallback = (r, i, active, focused) =>
            {
                if (v == null || i >= keys.Count) return;
                string key = keys[i];
                float h = EditorGUIUtility.singleLineHeight;
                Rect top = new Rect(r.x, r.y + 2f, r.width, h);
                string title = v.MappingTitle(key);
                string renamed = EditorGUI.DelayedTextField(top, title);
                if (renamed != title) v.RenameMapping(key, renamed);
                Rect bottom = new Rect(r.x, r.y + h + 4f, r.width, h);
                // the one the viewer shows, and a way to show any other
                if (key == v.CurrentMapping) EditorGUI.LabelField(new Rect(bottom.xMax - 48f, bottom.y, 48f, h), "shown", EditorStyles.miniBoldLabel);
                else if (GUI.Button(new Rect(bottom.xMax - 48f, bottom.y, 48f, h), "Show", EditorStyles.miniButton)) v.ShowMapping(key);
                bottom.width -= 52f;
                bool incomplete = !v.MappingComplete(key);
                if (incomplete)
                {
                    using (new EditorGUI.DisabledScope(v.Computing))
                        if (GUI.Button(new Rect(bottom.xMax - 96f, bottom.y, 96f, h), "Make the rest", EditorStyles.miniButton)) v.MakeMissing(key, true);
                    bottom.width -= 100f;
                }
                EditorGUI.LabelField(bottom, v.MappingGroup(key) + " · " + v.MappingInfo(key), EditorStyles.miniLabel);
            };
            list.onReorderCallback = l => v.SetMappingOrder(keys);
            list.onRemoveCallback = l =>
            {
                string key = keys[l.index];
                bool own = !v.MappingIsPlanes(key);
                if (EditorUtility.DisplayDialog("Remove", "Remove \"" + v.MappingTitle(key) + "\" from the list?" +
                    (own ? "\n\nIt is the dataset's own: it is only hidden, and can be shown again (+)." : "\n\nThe maps the Writer made for it are deleted."), "Remove", "Cancel"))
                    v.RemoveMapping(key);
            };
            list.onAddDropdownCallback = (r, l) =>
            {
                GenericMenu menu = new GenericMenu();
                menu.AddDisabledItem(new GUIContent("New: set it up below, then Make"));
                foreach (string key in v.HiddenMappings())
                {
                    string k = key;
                    menu.AddItem(new GUIContent("Show again/" + Clean(v.MappingTitle(k))), false, () => v.ShowMappingAgain(k));
                }
                menu.DropDown(r);
            };
        }

        public override void OnInspectorGUI()
        {
            PicmapWriter g = (PicmapWriter)target;
            v = g.Viewer;
            PicDataset ds = v != null ? v.Dataset : null;
            if (!PicmapMainWindow.Hosting)
            {
                string holds = v == null ? "No Picmap Viewer beside it." : g.Computing && v.MakingStatus.Length > 0 ? "making " + v.MakingStatus
                             : v.Mappings().Count + " mappings" + (ds != null ? " of " + ds.name : "") + "  ·  next: " + g.Title;
                PicmapMainWindow.Card(holds, "Writer");
                return;
            }

            // a new mapping: a dataset, a method and its options, the dimensions, a title
            bool newOpen = PicmapStyle.Section("writer.new", "New Mapping", g.Computing && v != null && v.MakingStatus.Length > 0 ? "making " + v.MakingStatus : g.Title,
                                               "A mapping made here: from the pictures or from features, by UMAP, t-SNE or PCA, in 2-D and 3-D.");
            if (newOpen && v != null)
            {
                // the dataset is the viewer's: one choice for both
                SerializedObject vo = new SerializedObject(v);
                vo.Update();
                SerializedProperty dataset = vo.FindProperty("dataset");
                PicIndexEntry[] all = v.Datasets;
                if (all != null && all.Length > 0)
                {
                    List<string> values = new List<string>(), shown = new List<string>();
                    foreach (PicIndexEntry e in all) { values.Add(e.folder); shown.Add(Clean(e.name) + "   (" + e.n + ")"); }
                    shown.Add("");
                    shown.Add("New dataset: a folder or archive of pictures...");
                    int at = values.IndexOf(dataset.stringValue);
                    int pick = EditorGUILayout.Popup(new GUIContent("Dataset", "The pictures the mapping is made from; it is kept in this dataset's folder, and the Viewer's Dataset is the same choice. The last entry makes a new dataset."), at, shown.ToArray());
                    if (pick == shown.Count - 1) PicmapNewDataset.Open();
                    else if (pick != at && pick >= 0 && pick < values.Count) dataset.stringValue = values[pick];
                }
                else EditorGUILayout.PropertyField(dataset);
                vo.ApplyModifiedProperties();
            }
            if (v == null || ds == null) { EditorGUILayout.HelpBox("Open a dataset to write its mappings.", MessageType.Info); return; }
            if (newOpen) NewMapping(g, ds);
            MappingList(g);
        }

        void NewMapping(PicmapWriter g, PicDataset ds)
        {
            serializedObject.Update();
            // made from the pictures, or from features of your own (a classifier's last layer, an embedding...)
            // the choices: the pictures, each of the dataset's feature spaces (a model's latent space...), a file
            SerializedProperty source = serializedObject.FindProperty("source"), space = serializedObject.FindProperty("space");
            List<PicFeatureSpace> spaces = v.FeatureSpaces;
            List<string> fromShown = new List<string> { "The pictures" };
            foreach (PicFeatureSpace s in spaces) fromShown.Add("Its feature space: " + Clean(s.Shown) + "  (" + s.dims + " numbers)");
            fromShown.Add("A features file (a model's latent space...)");
            int fileAt = fromShown.Count - 1;
            int spaceAt = spaces.FindIndex(s => s.name == space.stringValue);
            if (source.stringValue == "space" && spaceAt < 0) source.stringValue = "pictures";     // a space no longer there
            int from =source.stringValue == "features" ? fileAt : source.stringValue == "space" && spaceAt >= 0 ? 1 + spaceAt : 0;
            int fromPick = EditorGUILayout.Popup(new GUIContent("Made From", "The dataset's pictures; one of its feature spaces (kept in its folder: a model's latent space, a classifier's last layer...); or a features file of your own, one row of numbers per item. Nothing about labels is used either way."), from, fromShown.ToArray());
            if (fromPick != from)
            {
                source.stringValue = fromPick == 0 ? "pictures" : fromPick == fileAt ? "features" : "space";
                if (fromPick > 0 && fromPick < fileAt) space.stringValue = spaces[fromPick - 1].name;
            }
            if (fromPick > 0 && fromPick < fileAt)
            {
                PicFeatureSpace s = spaces[fromPick - 1];
                EditorGUILayout.LabelField(" ", s.dims + " numbers per item" + (string.IsNullOrEmpty(s.about) ? "" : " · " + s.about) + " · " + s.file, EditorStyles.miniLabel);
            }
            if (fromPick == fileAt)
            {
                SerializedProperty file = serializedObject.FindProperty("featuresFile");
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PropertyField(file, new GUIContent("File", "One row of numbers per item: .npy (n x d), .csv / .tsv / .txt (rows in the dataset's order, or each starting with the picture's name), or float32 .bytes."));
                if (GUILayout.Button("...", GUILayout.Width(28)))
                {
                    string picked = EditorUtility.OpenFilePanelWithFilters("Features: one row per item", file.stringValue, new[] { "Features", "npy,csv,tsv,txt,bytes,bin", "All", "*" });
                    if (!string.IsNullOrEmpty(picked)) file.stringValue = picked;
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.PropertyField(serializedObject.FindProperty("featuresName"), new GUIContent("They Are", "In a word or two (\"latent\", \"classifier\"): the mapping is listed under \"<this> features\", and a kept feature space under this name."));
                serializedObject.ApplyModifiedProperties();
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(g.featuresFile) || !System.IO.File.Exists(g.featuresFile)))
                    if (GUILayout.Button(new GUIContent("Keep it in the dataset", "Copies the features into the dataset folder (features/, listed in mappings.json) as a feature space: chosen from Made From from then on, and made by Make Everything. Keeping it again under the same name replaces it (a model trained further)."), EditorStyles.miniButton))
                    {
                        Undo.RecordObject(g, "Keep features in the dataset");
                        if (g.KeepFeatures()) EditorUtility.SetDirty(g);
                    }
                serializedObject.Update();
            }
            if (fromPick > 0 && !string.IsNullOrEmpty(g.LastProblem)) EditorGUILayout.HelpBox(g.LastProblem, MessageType.Warning);       // ("" after a success: no box)
            SerializedProperty method = serializedObject.FindProperty("method");
            string[] ways = { "umap", "tsne", "pca" };
            int wi = Mathf.Max(0, System.Array.IndexOf(ways, method.stringValue));
            wi = EditorGUILayout.Popup("Method", wi, new[] { "UMAP", "t-SNE", "PCA" });
            if (method.stringValue != ways[wi]) method.stringValue = ways[wi];
            if (wi == 0)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("neighbours"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("minDistance"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("repulsion"), new GUIContent("Repulsion", "How hard random other items push each item away: umap-learn's repulsion_strength, 1 by default. More spreads the clusters apart; less lets them pack."));
            }
            else if (wi == 1) EditorGUILayout.PropertyField(serializedObject.FindProperty("perplexity"));
            if (fromPick == 0 && v.HasTimeAxis)
            {
                // the pictures each cover their own stretch of time: laid on one fixed window, a second is as wide in each
                SerializedProperty window = serializedObject.FindProperty("timeWindow");
                float[] windows = { 0f, 0.5f, 1f, 2f, 4f, -1f };      // -1: the four time slices together
                int at = window.floatValue < 0f ? windows.Length - 1 : System.Array.IndexOf(windows, window.floatValue);
                List<string> names = new List<string> { "Each picture's own" };
                for (int k = 1; k < windows.Length - 1; k++) names.Add(windows[k] + " s, fixed");
                names.Add("Time slices: 0.5 + 1 + 2 + 4 s, an RGB each");
                if (at < 0) { names.Add(window.floatValue + " s, fixed"); at = names.Count - 1; }
                int pick = EditorGUILayout.Popup(new GUIContent("Time Window", "Each picture covers its own stretch of " + v.TimeAxisName + ": taken as they are, a short glitch is stretched across the picture and a long one squeezed, and the map sorts them by how they were cut. A fixed window lays every picture on the same seconds about its middle (as the frequency range is fixed), before the map is made: a short glitch stays narrow, a long one is cut to the window. Time slices: every picture on the four windows at once, each with its R, G and B - a blip seen finely on 0.5 s, a long glitch whole on 4 s - and the map made from all of them."), at, names.ToArray());
                if (pick != at && pick < windows.Length) window.floatValue = windows[pick];
            }
            SerializedProperty dims = serializedObject.FindProperty("makeDimensions");
            int[] dimValues = { 0, 2, 3 };
            int di = Mathf.Max(0, System.Array.IndexOf(dimValues, dims.intValue));
            int dPick = EditorGUILayout.Popup(new GUIContent("Dimensions", "2-D and 3-D, or one of them (half the maps, about half the time); the other can be made later (\"Make the rest\"). Pictures with planes: each plane, each pair and all three, in each."), di, new[] { "2-D and 3-D", "2-D", "3-D" });
            if (dimValues[dPick] != dims.intValue) dims.intValue = dimValues[dPick];
            SerializedProperty title = serializedObject.FindProperty("title");
            EditorGUILayout.PropertyField(title, new GUIContent("Title", "Empty: \"" + g.Title + "\" - the dataset, the method and its options."));
            serializedObject.ApplyModifiedProperties();

            bool exists = v.Mappings().Contains(g.Title) || v.HiddenMappings().Contains(g.Title);
            bool fromFile = g.source == "features" || g.source == "space";
            using (new EditorGUI.DisabledScope(g.Computing || (!fromFile && !v.HasPictures)))
                if (GUILayout.Button((exists ? "Make the rest of \"" : "Make \"") + g.Title + "\"  (" + (fromFile ? (g.makeDimensions == 0 ? 2 : 1) : v.MapsPerMapping(g.makeDimensions)) + " maps)")) g.Make();
            if (!fromFile && !v.HasPictures) EditorGUILayout.LabelField("This dataset has no pictures to make mappings from.", EditorStyles.miniLabel);
            // everything at once, with the usual settings: then every view is shown without waiting
            using (new EditorGUI.DisabledScope(g.Computing))
                if (GUILayout.Button(new GUIContent("Make Everything", "With the usual settings, whatever is not made yet: the pictures by UMAP, t-SNE and PCA (each plane combination, 2-D and 3-D)" +
                                                    (spaces.Count == 0 ? "" : ", each feature space of the dataset by the same three") +
                                                    (string.IsNullOrEmpty(g.featuresFile) || g.source == "space" ? "" : ", and the features file by the same three") + ". Then every mapping, layout and plane switch shows at once.")))
                {
                    int queued = g.MakeEverything();
                    if (queued == 0) EditorUtility.DisplayDialog("Make Everything", "Everything is made already.", "OK");
                }
            if (GUILayout.Button(new GUIContent("New Dataset from pictures...", "A dataset from a folder or an archive (.tgz, .tar, .zip) of your own pictures, one file per item; if you have them, a CSV of their values and a features file (a model's latent space)."), EditorStyles.miniButton)) PicmapNewDataset.Open();
            if (g.Computing && v.MakingStatus.Length > 0)
            {
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(), 0f, v.MakingStatus);
                if (GUILayout.Button("Stop")) g.Cancel();
            }
            if (!string.IsNullOrEmpty(v.Error)) EditorGUILayout.HelpBox(v.Error, MessageType.Error);
            PicmapStyle.End();
        }

        // the mappings of this dataset: the Viewer's Mapping list, and the names of its groups
        void MappingList(PicmapWriter g)
        {
            if (list == null) MakeList();
            if (GUIUtility.hotControl == 0)
            {
                List<string> now = v.Mappings();
                if (string.Join("|", now.ToArray()) != string.Join("|", keys.ToArray()))
                {
                    keys.Clear();
                    keys.AddRange(now);
                }
            }
            listOf = g.DatasetName;
            if (PicmapStyle.Section("writer.list", "Mappings", keys.Count + " of " + listOf + (v.HiddenMappings().Count > 0 ? " · " + v.HiddenMappings().Count + " hidden" : ""),
                                    "The viewer's Mapping list for this dataset, in this order and under these names."))
            {
                list.DoLayoutList();
                PicmapStyle.End();
            }
            // the groups the list is shown in (made from where the maps come from): renamed here
            List<string> groups = v.MappingGroupsMade();
            int renamedCount = 0;
            foreach (string made in groups) if (v.MappingGroupOf(made) != made) renamedCount++;
            if (PicmapStyle.Section("writer.groups", "Group Names", groups.Count + " groups" + (renamedCount > 0 ? " · " + renamedCount + " renamed" : ""),
                                    "The Viewer's mapping list groups mappings by where they come from; rename a group here (empty: its own name).", false))
            {
                foreach (string made in groups)
                {
                    string shown = v.MappingGroupOf(made);
                    string renamed = EditorGUILayout.DelayedTextField(made, shown == made ? "" : shown);
                    if (renamed != (shown == made ? "" : shown)) v.RenameGroup(made, renamed);
                }
                PicmapStyle.End();
            }
        }
    }
}
