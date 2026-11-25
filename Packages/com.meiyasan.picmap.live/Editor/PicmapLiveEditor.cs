using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>Picmap Live's Inspector: the producer's Redis, what is kept and shown, how triggers go onto the map.</summary>
    [CustomEditor(typeof(PicmapLive))]
    public class PicmapLiveEditor : Editor
    {
        void OnEnable() { PicmapLive.Changed += Repaint; }
        void OnDisable() { PicmapLive.Changed -= Repaint; }

        public override void OnInspectorGUI()
        {
            PicmapLive l = (PicmapLive)target;
            if (l == null) return;                              // its object destroyed (leaving Play): nothing to show
            serializedObject.Update();
            string state = l.State == LiveRedis.State.Open ? "open · " + l.Mode + " · " + string.Join(" ", l.Detectors)
                         : l.State == LiveRedis.State.Off ? "off" : "connecting" + (l.Problem.Length > 0 ? " · " + l.Problem : "");
            bool archive = l.source == PicmapLive.Source.Archive;
            if (archive) state = l.ArchiveNote.Length > 0 ? "archive · " + l.ArchiveNote : "archive";
            if (!PicmapMainWindow.Hosting) { PicmapMainWindow.Card(state, "Live"); return; }
            // the source is the Live tab's own section, above this one in the window
            LiveStore s = l.store;
            int kept = double.IsNaN(s.Oldest) ? 0 : (int)(s.Newest - s.Oldest);
            if (PicmapStyle.Section("live.player", "Player", l.detector + " · " + (l.Following ? "live" : "browsing") + " · " + kept + " s kept", "The detector shown, the traces' span, how much is kept to browse."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("runOutsidePlay"), new GUIContent("Run Outside Play", "Connected and running in the editor without Play too. Off: only while the game plays."));
                GroupPopup(l);
                EditorGUILayout.PropertyField(serializedObject.FindProperty("window"), new GUIContent("Traces (s)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("cursorMargin"), new GUIContent("Cursor Margin (s)", "Seconds between the live cursor and the right edge of the traces: the newest second just received shows to its right. 0: the cursor at the edge."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("keptMinutes"), new GUIContent("Kept (min)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("keptPictureMinutes"), new GUIContent("Pictures Kept (min)"));
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Player")) PicmapLivePlayerWindow.Open();
                if (GUILayout.Button("Traces")) PicmapLiveTracesWindow.Open();
                if (GUILayout.Button("All")) PicmapLiveMenu.All();
                EditorGUILayout.EndHorizontal();
                PicmapStyle.End();
            }
            // what the wheel may zoom to, and the scales
            string zoom = l.shortestSpan.ToString("0.##") + " - " + l.longestSpan.ToString("0.##") + " s"
                        + (l.lowestFrequency > 0f || l.highestFrequency > 0f ? " · " + (l.lowestFrequency > 0f ? l.lowestFrequency.ToString("0.#") : "source") + " - " + (l.highestFrequency > 0f ? l.highestFrequency.ToString("0.#") : "source") + " Hz" : "");
            if (PicmapStyle.Section("live.scales", "Zoom and scales", zoom, "The spans of time and the band of frequency the wheel may zoom to, the range line's scale, the wavelet pictures' brightness."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("shortestSpan"), new GUIContent("Shortest Span (s)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("longestSpan"), new GUIContent("Longest Span (s)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("lowestFrequency"), new GUIContent("Lowest Frequency (Hz)", "0: the source's own."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("highestFrequency"), new GUIContent("Highest Frequency (Hz)", "0: the source's own, half its sampling rate."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("scalarTop"), new GUIContent("Range Scale Top", "The top of the range line's scale, in the stream's units (Mpc). 0: by itself, from the largest value shown."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("pictureGain"), new GUIContent("Picture Gain", "How bright the wavelet pictures are drawn: 1, as sent."));
                PicmapStyle.End();
            }
            // the state vector: which bits make the detector's state, and the bits themselves when the source names none
            int listed = l.stateBits != null ? l.stateBits.Count : 0;
            if (PicmapStyle.Section("live.state", "State vector", listed > 0 ? listed + " bits listed here" : "the source's own bits", "Green where an observing bit is set, orange where a locked bit is set and it is not observing, red where neither is."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("observingBit"), new GUIContent("Observing Bits", "Names of the bits that mean observing, separated by commas."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("lockedBit"), new GUIContent("Locked Bits", "Names of the bits that mean locked, separated by commas."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("stateBits"), new GUIContent("Bits", "Place, name, good when set. Empty: the bits the source declares."), true);
                PicmapStyle.End();
            }
            PicmapViewer v = l.Viewer;
            string onMap = v == null ? "no viewer" : s.Triggers.Count + " detections · on " + (l.ReferenceMap.Length > 0 ? l.ReferenceMap + " v" + l.MapVersion : "the map the source names");
            if (PicmapStyle.Section("live.placing", "Placing", onMap, "Where each detection goes on the map, and which of the reference collection's values its class, cluster and confidence go in. The map is never fitted here."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("viewer"));
                PicDataset ds = v != null ? v.Dataset : null;
                FieldPopup(ds, "classField", "Class Field", "category", false, "The reference collection's category value a detection's class goes in: coloured, filtered and counted with the map's own.");
                FieldPopup(ds, "clusterField", "Cluster Field", "category", false, "The reference collection's value holding each item's cluster number: a refit's new numbering and the clusters' names are read from it.");
                FieldPopup(ds, "confidenceField", "Confidence Field", "number", true, "The reference collection's number value a detection's confidence goes in (none: not kept).");
                GroupsPopup(l);
                EditorGUILayout.PropertyField(serializedObject.FindProperty("novelFrom"), new GUIContent("Novel From", "Novelty (the source's distance to the nearest known items, 1 ordinary) from which a detection is marked Unrecognized when no family holds it."));
                // how a detection lands on each kind of map: nothing to set, said so it is not guessed
                if (v != null && ds != null)
                {
                    int withPcs = 0, withNear = 0;
                    foreach (LiveTrigger t in s.Triggers) { if (t.pcs != null) withPcs++; if (t.neighbors.Count > 0) withNear++; }
                    string refMap = l.ReferenceMap.Length > 0 ? l.ReferenceMap : "the map the source names";
                    EditorGUILayout.HelpBox(
                        "On " + refMap + ": where the source puts it.\n" +
                        "On a PCA map: at its own principal components" + (ds.n_pcs > 0 ? " (" + ds.n_pcs + " in the collection's basis)" : "") + ", when the source sends them" + (s.Triggers.Count > 0 ? ": " + withPcs + " of " + s.Triggers.Count : "") + ".\n" +
                        "On any other map: at the middle of its 10 nearest reference items" + (s.Triggers.Count > 0 ? " (" + withNear + " of " + s.Triggers.Count + " have them)" : "") + ".",
                        MessageType.None);
                }
                if (v != null && l.ReferenceMap.Length > 0)
                {
                    bool there = v.Dataset != null && v.Dataset.folder == l.ReferenceCollection && v.MapName == l.ReferenceMap;
                    using (new EditorGUI.DisabledScope(there))
                        if (GUILayout.Button(new GUIContent(there ? "The reference map is shown" : "Show the reference map", l.ReferenceCollection + " · " + l.ReferenceMap)))
                        {
                            if (v.Dataset == null || v.Dataset.folder != l.ReferenceCollection) v.OpenDataset(l.ReferenceCollection);
                            v.ShowMap(l.ReferenceMap);
                        }
                }
                PicmapStyle.End();
            }
            // repetitions one detection cannot show: grouped by their times
            {
                PicDataset tds = v != null ? v.Dataset : null;
                string[] cats = Categories(tds, l.classField);
                string trainSay = l.trainClasses.Trim().Length == 0 || l.blipTrainGap <= 0f ? "off" : Shown(l.trainName) + " · gap " + l.blipTrainGap.ToString("0.##") + " s · " + s.Trains.Count + " now";
                if (PicmapStyle.Section("live.trains", "Trains", trainSay, "Some kinds cannot be told from one detection: one blip and a repetition of blips look the same. Detections of the Train Classes in one group, each within the gap of the one before, are one train, counted and listed once."))
                {
                    MultiPopup("trainClasses", "Train Classes", cats, "none: no trains", "The classes one detection of cannot tell from a repetition of it; grouped into trains by their times.");
                    OnePopup("trainName", "Train Name", cats, null, "What a train of two or more is called.");
                    OnePopup("trainSingle", "One Alone Reads", cats, "(its own class)", "What one of the Train Classes alone reads as.");
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("blipTrainGap"), new GUIContent("Gap (s)", "Seconds from one detection of a train to the next, at most. 0: no trains."));
                    PicmapStyle.End();
                }
            }
            // placing here: the reference collection's encoder, from strips (an archive's, or pictures of one's own)
            string refFolder = l.ReferenceFolder;
            bool hasOnnx = LiveEncoder.HasOnnx(refFolder), made = System.IO.File.Exists(LiveEncoder.ModelPath(refFolder));
            string encState = made ? "ready" : hasOnnx ? "not made for Unity yet" : "this collection has none";
            if (PicmapStyle.Section("live.encoder", "Encoder", encState, "The reference collection's encoder places a glitch from its strip without the producer: its 10 nearest reference glitches give its place, cluster and novelty (encoder.json). For archives without places, and strips of your own.", false))
            {
                using (new EditorGUI.DisabledScope(!hasOnnx))
                    if (GUILayout.Button(new GUIContent(made ? "Make the encoder again" : "Prepare the encoder", "Once, about a minute.")))
                    {
                        encoderNote = PicmapLiveEncoderPrep.Prepare(refFolder);
                        l.ReloadEncoder();
                    }
                using (new EditorGUI.DisabledScope(!made))
                    if (GUILayout.Button("Place strips..."))
                    {
                        string picked = EditorUtility.OpenFolderPanel("A folder of strips (512 x 128 PNG: the four views 0.5, 1, 2, 4 s)", "", "");
                        if (!string.IsNullOrEmpty(picked))
                        {
                            int n = l.PlaceStripFiles(System.IO.Directory.GetFiles(picked, "*.png"), out string why);
                            encoderNote = n + " strips placed on the map" + (why.Length > 0 ? "; not all: " + why : "");
                        }
                    }
                if (encoderNote.Length > 0) EditorGUILayout.LabelField(" ", encoderNote, EditorStyles.miniLabel);
                PicmapStyle.End();
            }
            serializedObject.ApplyModifiedProperties();
        }

        string encoderNote = "";

        // a value of the reference collection, chosen from its own fields of that type (what is set kept when the
        // collection is not open or lacks it, marked so)
        void FieldPopup(PicDataset ds, string prop, string label, string type, bool noneAllowed, string tip)
        {
            SerializedProperty p = serializedObject.FindProperty(prop);
            var names = new System.Collections.Generic.List<string>();
            if (noneAllowed) names.Add("");
            if (ds != null && ds.fields != null) foreach (PicField f in ds.fields) if (f.type == type) names.Add(f.name);
            if (!names.Contains(p.stringValue)) names.Add(p.stringValue);
            string[] shown = new string[names.Count];
            for (int i = 0; i < names.Count; i++)
                shown[i] = names[i].Length == 0 ? "(none)" : ds != null && !HasField(ds, names[i]) ? names[i] + " (not in this collection)" : names[i];
            int at = names.IndexOf(p.stringValue);
            int now = EditorGUILayout.Popup(new GUIContent(label, tip), at, shown);
            if (now != at) p.stringValue = names[now];
        }

        static bool HasField(PicDataset ds, string name)
        {
            if (ds.fields != null) foreach (PicField f in ds.fields) if (f.name == name) return true;
            return false;
        }

        // the groups (detectors, cameras, sides...) the models were trained on, chosen from those the source sends;
        // none chosen: every group is trusted
        void GroupsPopup(PicmapLive l)
        {
            SerializedProperty p = serializedObject.FindProperty("trainedOn");
            var chosen = new System.Collections.Generic.List<string>();
            foreach (string g in (p.stringValue ?? "").Split(',')) if (g.Trim().Length > 0) chosen.Add(g.Trim());
            var all = new System.Collections.Generic.List<string>(l.Detectors);
            foreach (string g in chosen) if (!all.Contains(g)) all.Add(g);
            string nouns = l.Manifest != null ? l.Manifest.GroupNouns : "groups";
            string shown = chosen.Count == 0 ? "all " + nouns : string.Join(", ", chosen);
            Rect r = EditorGUILayout.GetControlRect();
            r = EditorGUI.PrefixLabel(r, new GUIContent("Trained On", "The " + nouns + " the models were trained on: another one's class and cluster are marked as not to be trusted. None chosen: all."));
            if (EditorGUI.DropdownButton(r, new GUIContent(shown), FocusType.Keyboard))
            {
                var menu = new GenericMenu();
                string path = p.propertyPath;
                Object target = serializedObject.targetObject;
                menu.AddItem(new GUIContent("All " + nouns), chosen.Count == 0, () => Set(target, path, ""));
                menu.AddSeparator("");
                if (all.Count == 0) menu.AddDisabledItem(new GUIContent("(the source has named no " + nouns + " yet)"));
                foreach (string g in all)
                {
                    string each = g;
                    menu.AddItem(new GUIContent(each), chosen.Contains(each), () =>
                    {
                        var c = new System.Collections.Generic.List<string>(chosen);
                        if (c.Contains(each)) c.Remove(each); else c.Add(each);
                        Set(target, path, string.Join(",", c));
                    });
                }
                menu.DropDown(r);
            }
        }

        // the group shown in the player, the traces and the wavelet picture: one of those the source sends
        void GroupPopup(PicmapLive l)
        {
            SerializedProperty p = serializedObject.FindProperty("detector");
            var all = new System.Collections.Generic.List<string>(l.Detectors);
            if (!all.Contains(p.stringValue)) all.Add(p.stringValue);
            string noun = l.Manifest != null ? l.Manifest.GroupNoun : "group";
            string[] shown = new string[all.Count];
            for (int i = 0; i < all.Count; i++) shown[i] = all[i].Length == 0 ? "(none)" : l.Detectors.Count > 0 && !Contains(l.Detectors, all[i]) ? all[i] + " (not sent now)" : all[i];
            int at = all.IndexOf(p.stringValue);
            int now = EditorGUILayout.Popup(new GUIContent(char.ToUpper(noun[0]) + noun.Substring(1), "The " + noun + " shown in the player, the traces and the wavelet picture, from those the source sends."), at, shown);
            if (now != at) p.stringValue = all[now];
        }

        static bool Contains(System.Collections.Generic.IReadOnlyList<string> list, string s)
        {
            foreach (string x in list) if (x == s) return true;
            return false;
        }

        static string Shown(string c) { return (c ?? "").Replace('_', ' '); }

        // the categories of a collection's category field (none: empty)
        static string[] Categories(PicDataset ds, string field)
        {
            if (ds != null && ds.fields != null) foreach (PicField f in ds.fields) if (f.name == field && f.categories != null) return f.categories;
            return new string[0];
        }

        // one value from a list (`none` the empty choice's words, or null for no empty choice)
        void OnePopup(string prop, string label, string[] options, string none, string tip)
        {
            SerializedProperty p = serializedObject.FindProperty(prop);
            var names = new System.Collections.Generic.List<string>();
            if (none != null) names.Add("");
            names.AddRange(options);
            if (!names.Contains(p.stringValue)) names.Add(p.stringValue);
            string[] shown = new string[names.Count];
            for (int i = 0; i < names.Count; i++) shown[i] = names[i].Length == 0 ? none ?? "(none)" : Shown(names[i]);
            int at = names.IndexOf(p.stringValue);
            int now = EditorGUILayout.Popup(new GUIContent(label, tip), at, shown);
            if (now != at) p.stringValue = names[now];
        }

        // several values from a list, kept separated by commas
        void MultiPopup(string prop, string label, string[] options, string noneWords, string tip)
        {
            SerializedProperty p = serializedObject.FindProperty(prop);
            var chosen = new System.Collections.Generic.List<string>();
            foreach (string g in (p.stringValue ?? "").Split(',')) if (g.Trim().Length > 0) chosen.Add(g.Trim());
            var all = new System.Collections.Generic.List<string>(options);
            foreach (string g in chosen) if (!all.Contains(g)) all.Add(g);
            var words = new System.Collections.Generic.List<string>();
            foreach (string c in chosen) words.Add(Shown(c));
            Rect r = EditorGUILayout.GetControlRect();
            r = EditorGUI.PrefixLabel(r, new GUIContent(label, tip));
            if (EditorGUI.DropdownButton(r, new GUIContent(chosen.Count == 0 ? noneWords : string.Join(", ", words)), FocusType.Keyboard))
            {
                var menu = new GenericMenu();
                string path = p.propertyPath;
                Object target = serializedObject.targetObject;
                menu.AddItem(new GUIContent("None"), chosen.Count == 0, () => Set(target, path, ""));
                menu.AddSeparator("");
                foreach (string g in all)
                {
                    string each = g;
                    menu.AddItem(new GUIContent(Shown(each)), chosen.Contains(each), () =>
                    {
                        var c = new System.Collections.Generic.List<string>(chosen);
                        if (c.Contains(each)) c.Remove(each); else c.Add(each);
                        Set(target, path, string.Join(",", c));
                    });
                }
                menu.DropDown(r);
            }
        }

        static void Set(Object target, string path, string value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(path).stringValue = value;
            so.ApplyModifiedProperties();
        }
    }
}
