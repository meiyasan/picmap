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
                EditorGUILayout.PropertyField(serializedObject.FindProperty("detector"));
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
            string onMap = v == null ? "no viewer" : s.Triggers.Count + " triggers · map " + (l.ReferenceMap.Length > 0 ? l.ReferenceMap + " v" + l.MapVersion : "?");
            if (PicmapStyle.Section("live.placing", "Placing", onMap, "Each trigger is added to the viewer's reference map at the place the producer gives; the map is never fitted again here."))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("viewer"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("classField"), new GUIContent("Cluster Goes In"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("confidenceField"), new GUIContent("Confidence Goes In"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("trainedOn"), new GUIContent("Trained On"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("novelFrom"), new GUIContent("Novel From"));
                if (v != null && l.ReferenceMap.Length > 0)
                {
                    bool there = v.Dataset != null && v.Dataset.folder == l.ReferenceCollection && v.MapName == l.ReferenceMap;
                    using (new EditorGUI.DisabledScope(there))
                        if (GUILayout.Button(there ? "The reference map is shown" : "Show the reference map (" + l.ReferenceCollection + " · " + l.ReferenceMap + ")"))
                        {
                            if (v.Dataset == null || v.Dataset.folder != l.ReferenceCollection) v.OpenDataset(l.ReferenceCollection);
                            v.ShowMap(l.ReferenceMap);
                        }
                }
                PicmapStyle.End();
            }
            // placing here: the reference collection's encoder, from strips (an archive's, or pictures of one's own)
            string refFolder = l.ReferenceFolder;
            bool hasOnnx = LiveEncoder.HasOnnx(refFolder), made = System.IO.File.Exists(LiveEncoder.ModelPath(refFolder));
            string encState = made ? "ready" : hasOnnx ? "not made for Unity yet" : "this collection has none";
            if (PicmapStyle.Section("live.encoder", "Encoder", encState, "The reference collection's encoder places a glitch from its strip without the producer: its 10 nearest reference glitches give its place, cluster and novelty (encoder.json). For archives without places, and strips of your own.", false))
            {
                using (new EditorGUI.DisabledScope(!hasOnnx))
                    if (GUILayout.Button(made ? "Make the encoder again" : "Prepare the encoder (once, about a minute)"))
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
    }
}
