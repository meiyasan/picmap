using System.Collections.Generic;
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
            string state = l.State == LiveRedis.State.Open ? "open · " + l.Mode + " · " + string.Join(" ", l.SourceDetectors)
                         : l.State == LiveRedis.State.Off ? "off" : "connecting" + (l.Problem.Length > 0 ? " · " + l.Problem : "");
            bool archive = l.source == PicmapLive.Source.Archive;
            if (archive) state = l.ArchiveNote.Length > 0 ? "archive · " + l.ArchiveNote : "archive";
            if (!PicmapMainWindow.Hosting) { PicmapMainWindow.Card(state, PicmapLiveStreams.Page); return; }
            // the source is the Source page's own section, above this one in the window
            LiveStore s = l.store;
            int kept = double.IsNaN(s.Oldest) ? 0 : (int)(s.Newest - s.Oldest);
            if (PicmapStyle.Section("live.player", "Player", l.DetectorName(l.detector) + " · " + (l.Following ? "live" : "browsing") + " · " + kept + " s kept", "The detector shown, the traces' span, how much is kept to browse."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("runOutsidePlay"), new GUIContent("Run Outside Play", "Connected and running in the editor without Play too. Off: only while the game plays."));
                GroupPopup(l);
                EditorGUILayout.PropertyField(serializedObject.FindProperty("window"), new GUIContent("Traces (s)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("mapTracesOnly"), new GUIContent("Map: Traces Only", "The map shows the glitches of the traces only - the detections within the span the traces show, moving with the cursor - and not the dataset's own points; it keeps its fit (frame and zoom)."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("cursorMargin"), new GUIContent("Cursor Margin (s)", "Seconds between the live cursor and the right edge of the traces: the newest second just received shows to its right. 0: the cursor at the edge."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("keptMinutes"), new GUIContent("Kept (min)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("keptPictureMinutes"), new GUIContent("Pictures Kept (min)"));
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Player")) PicmapLivePlayerWindow.Open();
                if (GUILayout.Button("Traces")) PicmapLiveTracesWindow.Open();
                if (GUILayout.Button("Source")) PicmapMainWindow.Open(PicmapLiveStreams.Page);
                EditorGUILayout.EndHorizontal();
                PicmapStyle.End();
            }
            // the detectors' and the channels' switches: a row each, bound to the source's streams
            bool tablesEdited = DetectorsTable(l);
            tablesEdited |= ChannelsTable(l);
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
            if (tablesEdited) l.Touched();                 // every panel drawn again with the tables as they are now
        }

        string encoderNote = "";

        // -- the Detectors and Betas tables ------------------------------------------------------------------------
        // A row each: what the Inspector keeps are the rows as edited; with none kept, the table is the source's own
        // (every detector it announces, every channel it sends) and the switches are as they always were. The first
        // edit keeps the whole table as it stands; Reset lets it go. A name or a colour the user did not give is kept
        // as the source's own (an empty name, a colour not set): it follows the source, and the row when it is bound
        // to another stream or channel.

        const float RowGap = 4f, Toggle = 16f, Arrow = 20f, Swatch = 44f;
        static GUIStyle rowNote;

        // a row's note (why it shows nothing, or that it is new), small, under its name
        static void Note(string note)
        {
            if (string.IsNullOrEmpty(note)) return;
            if (rowNote == null) rowNote = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
            Rect r = EditorGUILayout.GetControlRect(false, 14f);
            r.xMin += 4f;
            Color was = GUI.color;
            if (note != "new from the source") GUI.color = new Color(1f, 0.72f, 0.45f);
            GUI.Label(r, note, rowNote);
            GUI.color = was;
        }

        // the order arrows and the row taken out, at the end of a row: -1 up, 1 down, 2 out, 0 nothing pressed
        static int RowButtons(Rect r, int i, int count, string what)
        {
            Rect up = new Rect(r.xMax - 3f * Arrow, r.y, Arrow, r.height), down = new Rect(up.xMax, r.y, Arrow, r.height), out_ = new Rect(down.xMax, r.y, Arrow, r.height);
            int pressed = 0;
            using (new EditorGUI.DisabledScope(i == 0))
                if (GUI.Button(up, new GUIContent("▲", "Up: its switch one place to the left."), EditorStyles.miniButtonLeft)) pressed = -1;
            using (new EditorGUI.DisabledScope(i == count - 1))
                if (GUI.Button(down, new GUIContent("▼", "Down: its switch one place to the right."), EditorStyles.miniButtonMid)) pressed = 1;
            if (GUI.Button(out_, new GUIContent("−", "Take the row out. " + what), EditorStyles.miniButtonRight)) pressed = 2;
            return pressed;
        }

        // The detectors shown: a row each - the name it is shown under, the source's group it shows, shown or not, its
        // place among the switches. True when it was edited.
        bool DetectorsTable(PicmapLive l)
        {
            var notes = new List<string>();
            List<LiveDetectorEntry> rows = l.DetectorTable(notes);
            SerializedProperty kept = serializedObject.FindProperty("detectorEntries");
            string noun = l.Manifest != null ? l.Manifest.GroupNouns : "detectors";
            string holds = rows.Count == 0 ? "none announced yet" : (l.Detectors.Count == 0 ? "none shown" : l.DetectorNames(string.Join(" ", l.Detectors)))
                         + (kept.arraySize == 0 ? " · as the source sends them" : " · set here");
            if (!PicmapStyle.Section("live.detectors", "Detectors", holds, "The " + noun + " shown, a row each: the name it is shown under, the stream group it shows (strain:<group>, cwt:<group>...), shown or not, its place among the switches. Nothing set here: every one the source announces, in its order, under its own name; one it announces later gets a row of its own.")) return false;
            bool edited = false;
            if (rows.Count == 0) EditorGUILayout.LabelField("The source has announced none yet: a row comes with each.", EditorStyles.wordWrappedMiniLabel);
            else
            {
                var offered = new List<string>(l.DetectorGroups);
                // (the last one shown stays, as with the screen's own switches)
                int showing = 0;
                for (int i = 0; i < rows.Count; i++) if (rows[i].shown && (notes[i].Length == 0 || notes[i] == "new from the source")) showing++;
                Rect head = EditorGUILayout.GetControlRect(false, 14f);
                DetectorColumns(head, out Rect hn, out Rect hg, out Rect hs);
                GUI.Label(hn, new GUIContent("Name", "The name it is shown under: on its switch, its lanes, its lines in the lists."), EditorStyles.miniLabel);
                GUI.Label(hg, new GUIContent("Stream", "The source's group whose streams it shows (strain, bands, wavelet tiles, state... of that group)."), EditorStyles.miniLabel);
                GUI.Label(new Rect(hs.x - 2f, hs.y, 60f, hs.height), new GUIContent("Shown", "Its switch and its lanes; off, it is left out everywhere, its detections too."), EditorStyles.miniLabel);
                int move = -1, by = 0, removed = -1;
                for (int i = 0; i < rows.Count; i++)
                {
                    LiveDetectorEntry e = rows[i];
                    Rect r = EditorGUILayout.GetControlRect();
                    DetectorColumns(r, out Rect nameR, out Rect groupR, out Rect shownR);
                    EditorGUI.BeginChangeCheck();
                    string name = EditorGUI.DelayedTextField(nameR, LiveEntries.ShownName(e));
                    // the groups the source sends streams of, none, and the row's own when the source no longer sends it
                    var options = new List<string> { "" };
                    options.AddRange(offered);
                    if (e.group.Length > 0 && !options.Contains(e.group)) options.Add(e.group);
                    var labels = new GUIContent[options.Count];
                    for (int k = 0; k < options.Count; k++)
                        labels[k] = new GUIContent(options[k].Length == 0 ? "(none)" : offered.Contains(options[k]) ? options[k] : options[k] + " (not sent now)");
                    int at = EditorGUI.Popup(groupR, options.IndexOf(e.group), labels);
                    bool shown = EditorGUI.ToggleLeft(shownR, new GUIContent("", "Shown: its switch and its lanes. Off: left out everywhere, its detections too."), e.shown);
                    if (EditorGUI.EndChangeCheck())
                    {
                        // (a name the user gave stays with the row when it is bound to another stream; the group's own
                        // follows it, and an emptied one is the group's own)
                        string group = at >= 0 ? options[at] : e.group;
                        shown = shown || (e.shown && showing <= 1 && group.Length > 0 && offered.Contains(group) && (notes[i].Length == 0 || notes[i] == "new from the source"));
                        rows[i] = LiveEntries.Edited(e, name, group, shown);
                        edited = true;
                    }
                    int pressed = RowButtons(r, i, rows.Count, "One the source announces comes back at the end: to leave it out, untick Shown.");
                    if (pressed == 2) removed = i;
                    else if (pressed != 0) { move = i; by = pressed; }
                    Note(notes[i]);
                }
                if (move >= 0) { LiveDetectorEntry e = rows[move]; rows.RemoveAt(move); rows.Insert(move + by, e); edited = true; }
                if (removed >= 0) { rows.RemoveAt(removed); edited = true; }
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("Add a row", "A row showing no stream yet: choose its stream."), EditorStyles.miniButton, GUILayout.Width(80f)))
                {
                    rows.Add(new LiveDetectorEntry { name = "", group = "", shown = true });
                    edited = true;
                }
                bool reset;
                using (new EditorGUI.DisabledScope(kept.arraySize == 0))
                    reset = GUILayout.Button(new GUIContent("Reset", "Back to the source's own: every " + (l.Manifest != null ? l.Manifest.GroupNoun : "detector") + " it announces, in its order, under its own name."), EditorStyles.miniButton, GUILayout.Width(60f));
                EditorGUILayout.EndHorizontal();
                if (reset) { kept.arraySize = 0; edited = true; }
                else if (edited) KeepDetectors(kept, rows);
            }
            PicmapStyle.End();
            return edited;
        }

        // a Detectors row's columns: name, stream, shown, then the three buttons at the right end
        static void DetectorColumns(Rect r, out Rect name, out Rect group, out Rect shown)
        {
            float rest = r.width - Toggle - 3f * Arrow - 3f * RowGap;
            name = new Rect(r.x, r.y, Mathf.Floor(rest * 0.45f), r.height);
            group = new Rect(name.xMax + RowGap, r.y, rest - name.width - RowGap, r.height);
            shown = new Rect(group.xMax + RowGap + 2f, r.y, Toggle, r.height);
        }

        // (a name that is the group's own kept empty: the group's own still when the source or the row changes)
        static void KeepDetectors(SerializedProperty list, List<LiveDetectorEntry> rows)
        {
            list.arraySize = rows.Count;
            for (int i = 0; i < rows.Count; i++)
            {
                LiveDetectorEntry e = LiveEntries.Kept(rows[i]);
                SerializedProperty p = list.GetArrayElementAtIndex(i);
                p.FindPropertyRelative("name").stringValue = e.name;
                p.FindPropertyRelative("group").stringValue = e.group;
                p.FindPropertyRelative("shown").boolValue = e.shown;
            }
        }

        // The channels' switches (the betas): a row each - the name it is shown under, the channel of the series and
        // the pictures it stands for, its colour, shown or not, its place among the switches. True when it was edited.
        bool ChannelsTable(PicmapLive l)
        {
            var notes = new List<string>();
            List<LiveChannelEntry> rows = l.ChannelTable(notes);
            SerializedProperty kept = serializedObject.FindProperty("channelEntries");
            var names = new List<string>();
            foreach (LiveChannelEntry e in l.ChannelEntries) names.Add(e.name);
            string holds = (names.Count == 0 ? "none shown" : string.Join(" ", names)) + (kept.arraySize == 0 ? " · as the source sends them" : " · set here");
            if (!PicmapStyle.Section("live.channels", "Betas", holds, "The channels' switches, a row each: the betas of the wavelet transform (or the Q planes, any channels the source sends), the name each is shown under, the channel of the series and the pictures it stands for, its colour, shown or not. Nothing set here: every channel the source sends, under its names (the manifest's, else live:meta's betas), red, green and blue for three.")) return false;
            bool edited = false;
            IReadOnlyList<string> defaults = l.ChannelDefaults;
            var own = new List<string>(defaults);            // (the same: the source's names, one per channel)
            Rect head = EditorGUILayout.GetControlRect(false, 14f);
            ChannelColumns(head, out Rect hn, out Rect hc, out Rect hk, out Rect hs);
            GUI.Label(hn, new GUIContent("Name", "The name it is shown under: on its switch, the pictures' planes, the series."), EditorStyles.miniLabel);
            GUI.Label(hc, new GUIContent("Channel", "The channel it stands for, as the source sends them: the bands' series and the wavelet tiles' planes, in their order."), EditorStyles.miniLabel);
            GUI.Label(hk, new GUIContent("Colour", "Its colour: the line under its switch, its series, its plane of the pictures."), EditorStyles.miniLabel);
            GUI.Label(new Rect(hs.x - 2f, hs.y, 60f, hs.height), new GUIContent("Shown", "Its switch, its series and its plane; off, it is left out of the series and the pictures."), EditorStyles.miniLabel);
            int move = -1, by = 0, removed = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                LiveChannelEntry e = rows[i];
                Rect r = EditorGUILayout.GetControlRect();
                ChannelColumns(r, out Rect nameR, out Rect chanR, out Rect colourR, out Rect shownR);
                EditorGUI.BeginChangeCheck();
                string name = EditorGUI.DelayedTextField(nameR, LiveEntries.ShownName(e, own));
                // the channels the source sends, by their place and the source's name; the row's own when it sends fewer
                int n = Mathf.Max(defaults.Count, e.channel + 1);
                var labels = new GUIContent[n];
                for (int k = 0; k < n; k++) labels[k] = new GUIContent((k + 1) + ": " + (k < defaults.Count ? defaults[k].Replace('/', '∕') : "(not sent now)"));
                int channel = EditorGUI.Popup(chanR, Mathf.Max(0, e.channel), labels);
                Color colour = EditorGUI.ColorField(colourR, GUIContent.none, LiveEntries.ShownColour(e, own), false, false, false);
                bool shown = EditorGUI.ToggleLeft(shownR, new GUIContent("", "Shown: its switch, its series and its plane. Off: left out of the series and the pictures."), e.shown);
                if (EditorGUI.EndChangeCheck())
                {
                    // (a name or a colour the user gave stays with the row when it is bound to another channel; the
                    // source's own follows it, and an emptied name is the source's own)
                    rows[i] = LiveEntries.Edited(e, name, channel, colour, shown, own);
                    edited = true;
                }
                int pressed = RowButtons(r, i, rows.Count, "A channel the source sends comes back at the end: to leave it out, untick Shown.");
                if (pressed == 2) removed = i;
                else if (pressed != 0) { move = i; by = pressed; }
                Note(notes[i]);
            }
            if (move >= 0) { LiveChannelEntry e = rows[move]; rows.RemoveAt(move); rows.Insert(move + by, e); edited = true; }
            if (removed >= 0) { rows.RemoveAt(removed); edited = true; }
            EditorGUILayout.BeginHorizontal();
            bool reset;
            using (new EditorGUI.DisabledScope(kept.arraySize == 0))
                reset = GUILayout.Button(new GUIContent("Reset", "Back to the source's own: every channel it sends, under its names, in its colours."), EditorStyles.miniButton, GUILayout.Width(60f));
            EditorGUILayout.EndHorizontal();
            if (reset) { kept.arraySize = 0; edited = true; }
            else if (edited) KeepChannels(kept, rows, own);
            PicmapStyle.End();
            return edited;
        }

        // a Betas row's columns: name, channel, colour, shown, then the three buttons at the right end
        static void ChannelColumns(Rect r, out Rect name, out Rect channel, out Rect colour, out Rect shown)
        {
            float rest = r.width - Swatch - Toggle - 3f * Arrow - 4f * RowGap;
            name = new Rect(r.x, r.y, Mathf.Floor(rest * 0.45f), r.height);
            channel = new Rect(name.xMax + RowGap, r.y, rest - name.width - RowGap, r.height);
            colour = new Rect(channel.xMax + RowGap, r.y, Swatch, r.height);
            shown = new Rect(colour.xMax + RowGap + 2f, r.y, Toggle, r.height);
        }

        // (a name or a colour that is the source's own for its channel kept empty or not set: the source's own still
        // when the source or the row changes)
        static void KeepChannels(SerializedProperty list, List<LiveChannelEntry> rows, IList<string> defaults)
        {
            list.arraySize = rows.Count;
            for (int i = 0; i < rows.Count; i++)
            {
                LiveChannelEntry e = LiveEntries.Kept(rows[i], defaults);
                SerializedProperty p = list.GetArrayElementAtIndex(i);
                p.FindPropertyRelative("name").stringValue = e.name;
                p.FindPropertyRelative("channel").intValue = e.channel;
                p.FindPropertyRelative("colour").colorValue = e.colour;
                p.FindPropertyRelative("shown").boolValue = e.shown;
            }
        }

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
            var all = new System.Collections.Generic.List<string>(l.SourceDetectors);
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
            for (int i = 0; i < all.Count; i++) shown[i] = all[i].Length == 0 ? "(none)" : l.Detectors.Count > 0 && !Contains(l.Detectors, all[i]) ? all[i] + " (not shown now)" : l.DetectorName(all[i]);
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
