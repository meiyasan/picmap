using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>Picmap > Live > Timeline: the whole time kept, one lane per cluster name (and "novel", "new detector"),
    /// one bar per trigger of the detector shown - its colour the class's, its strength the confidence; dimmed
    /// when the map's filters leave it out. The cursor and the traces' span on it. Click a bar: that trigger;
    /// click or drag elsewhere: the cursor.</summary>
    public class PicmapLiveTimelineWindow : PicmapLivePanel
    {
        bool allClasses;
        bool dragging;

        [MenuItem("Picmap/Live/Timeline", false, 82)]
        public static void Open() { GetWindow<PicmapLiveTimelineWindow>("Live Timeline"); }

        static string LaneOf(LiveTrigger t) { return t.untrained ? "new detector" : t.novel ? "novel" : t.cls; }

        protected override void Body()
        {
            LiveStore s = live.store;
            double oldest = s.Oldest, newest = s.Newest;
            List<LiveTrigger> mine = new List<LiveTrigger>();
            if (!double.IsNaN(oldest)) foreach (LiveTrigger t in s.Between(oldest, newest, live.detector)) mine.Add(t);
            EditorGUILayout.BeginHorizontal();
            LivePlayerBar.Draw(live, false);
            GUILayout.Space(10);
            GUILayout.Label(LivePlayerBar.State(live) + "  ·  " + mine.Count + " triggers  ·  " + (double.IsNaN(oldest) ? 0 : (int)(newest - oldest)) + " s", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            allClasses = GUILayout.Toggle(allClasses, "every class", EditorStyles.miniButton, GUILayout.Width(80));
            EditorGUILayout.EndHorizontal();

            // the lanes: the classes in the server's order, then novel and untrained; only those used, unless asked
            List<string> lanes = new List<string>();
            HashSet<string> used = new HashSet<string>();
            foreach (LiveTrigger t in mine) used.Add(LaneOf(t));
            foreach (string c in live.Classes) if (allClasses || used.Contains(c)) lanes.Add(c);
            foreach (string c in new[] { "novel", "new detector" }) if (allClasses || used.Contains(c)) lanes.Add(c);
            foreach (string c in used) if (!lanes.Contains(c)) lanes.Add(c);

            Rect all = GUILayoutUtility.GetRect(100, 60, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            const float Names = 130f;
            Rect plot = new Rect(all.x + Names, all.y + 2, all.width - Names - 6, all.height - 20);
            EditorGUI.DrawRect(new Rect(all.x + 4, plot.y, all.width - 10, plot.height), Color.black);
            if (double.IsNaN(oldest) || newest <= oldest || lanes.Count == 0) { GUI.Label(plot, "  no triggers yet", EditorStyles.miniLabel); return; }
            float laneH = Mathf.Min(18f, plot.height / lanes.Count);
            Func<double, float> X = t => plot.x + (float)((t - oldest) / (newest - oldest)) * plot.width;
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                GUIStyle name = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(0.75f, 0.77f, 0.8f) } };
                for (int k = 0; k < lanes.Count; k++)
                {
                    float y = plot.y + k * laneH;
                    if (k % 2 == 1) EditorGUI.DrawRect(new Rect(plot.x, y, plot.width, laneH), new Color(1, 1, 1, 0.03f));
                    GUI.Label(new Rect(all.x + 6, y, Names - 12, laneH), lanes[k].Replace('_', ' '), name);
                }
                // the traces' span, and the cursor
                double c = double.IsNaN(live.Cursor) ? newest : live.Cursor;
                EditorGUI.DrawRect(new Rect(X(c - live.window), plot.y, Mathf.Max(1f, X(c) - X(c - live.window)), plot.height), new Color(1, 1, 1, 0.07f));
                EditorGUI.DrawRect(new Rect(X(c) - 0.5f, plot.y, 1.5f, plot.height), new Color(1, 1, 1, 0.8f));
            }
            LiveTrigger hit = null;
            foreach (LiveTrigger t in mine)
            {
                int k = lanes.IndexOf(LaneOf(t));
                if (k < 0) continue;
                float x0 = X(t.t0), x1 = Mathf.Max(X(t.t1), x0 + 3f);
                Rect bar = new Rect(x0, plot.y + k * laneH + 3, x1 - x0, laneH - 6);
                if (e.type == EventType.Repaint)
                {
                    Color col = live.ClassColour(t.cls);
                    col.a = live.Passes(t) ? 0.35f + 0.65f * (float)t.p : 0.12f;
                    EditorGUI.DrawRect(bar, col);
                    if (t.id == live.Selected)
                    {
                        Color w = Color.white;
                        EditorGUI.DrawRect(new Rect(bar.x - 1, bar.y - 1, bar.width + 2, 1), w);
                        EditorGUI.DrawRect(new Rect(bar.x - 1, bar.yMax, bar.width + 2, 1), w);
                        EditorGUI.DrawRect(new Rect(bar.x - 1, bar.y, 1, bar.height), w);
                        EditorGUI.DrawRect(new Rect(bar.xMax, bar.y, 1, bar.height), w);
                    }
                }
                Rect grab = new Rect(bar.x - 3, bar.y - 2, bar.width + 6, bar.height + 4);
                if (grab.Contains(e.mousePosition)) hit = t;
            }
            if (e.type == EventType.Repaint)
            {
                GUIStyle tick = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter };
                double span = newest - oldest;
                double step = span > 600 ? 120 : span > 240 ? 60 : span > 60 ? 15 : 5;
                for (double a = step; a < span; a += step)
                {
                    float x = X(newest - a);
                    if (x - plot.x > 20 && plot.xMax - x > 190) GUI.Label(new Rect(x - 24, plot.yMax + 1, 48, 16), "-" + a.ToString("0") + " s", tick);
                }
                GUI.Label(new Rect(plot.xMax - 160, plot.yMax + 1, 160, 16), "GPS " + Gps(newest), new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperRight });
            }
            if (e.type == EventType.MouseDown && e.button == 0 && plot.Contains(e.mousePosition))
            {
                if (hit != null)
                {
                    live.Select(hit.id);
                    live.GlideTo(hit.gps);
                }
                else { dragging = true; live.MoveTo(oldest + (e.mousePosition.x - plot.x) / plot.width * (newest - oldest)); }
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && dragging)
            {
                live.MoveTo(oldest + Mathf.Clamp01((e.mousePosition.x - plot.x) / plot.width) * (newest - oldest));
                e.Use();
            }
            else if (e.type == EventType.MouseUp) dragging = false;
        }
    }

    /// <summary>Picmap > Live > Wavelet: the wavelet panel (LiveWaveletView) in a window, its options in the
    /// toolbar above it. Click a box: that trigger.</summary>
    public class PicmapLiveWaveletWindow : PicmapLivePanel
    {
        static readonly string[] Planes = { "R β=3", "G β=30", "B β=300" };
        [SerializeField] LiveWaveletView view = new LiveWaveletView();
        readonly PicmapDraw draw = new PicmapDraw();

        [MenuItem("Picmap/Live/Wavelet", false, 83)]
        public static void Open() { GetWindow<PicmapLiveWaveletWindow>("Live Wavelet"); }

        void OnDestroy() { view.Dispose(); }

        protected override void Body()
        {
            EditorGUILayout.BeginHorizontal();
            LivePlayerBar.Draw(live, false);
            GUILayout.Space(10);
            view.mode = GUILayout.Toolbar(view.mode, new[] { "picture", "selected" }, EditorStyles.miniButton, GUILayout.Width(120));
            GUILayout.Space(8);
            for (int k = 0; k < 3; k++)
            {
                // (under its name in the Betas table when it changes it there)
                view.on[k] = GUILayout.Toggle(view.on[k], live.ChannelName(k, Planes[k]), EditorStyles.miniButton, GUILayout.Width(66));
                using (new EditorGUI.DisabledScope(!view.on[k]))
                    view.gain[k] = GUILayout.HorizontalSlider(view.gain[k], 0.25f, 4f, GUILayout.Width(44));
            }
            GUILayout.Space(8);
            view.boxes = GUILayout.Toggle(view.boxes, "boxes", EditorStyles.miniButton, GUILayout.Width(46));
            view.overlay = GUILayout.Toggle(view.overlay, new GUIContent("overlay", "The selected trigger's overlay from the producer (a heat map, a contour) over its second"), EditorStyles.miniButton, GUILayout.Width(56));
            using (new EditorGUI.DisabledScope(!view.overlay)) view.overlayOpacity = GUILayout.HorizontalSlider(view.overlayOpacity, 0.1f, 1f, GUILayout.Width(44));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.MouseMove) Repaint();                 // the readout follows the mouse
            LiveDrawGui.Show(view, live, draw, all, this);
        }
    }

    /// <summary>Picmap > Live > Trigger: the selected trigger - where and when, its class probabilities (most
    /// likely first), its strip of views, its nearest known glitches - and the label buttons; a label goes to the
    /// server only.</summary>
    public class PicmapLiveTriggerWindow : PicmapLivePanel
    {
        Vector2 scroll;
        string newName = "";
        int renameFor = -2;
        string renameText = "";

        [MenuItem("Picmap/Live/Trigger", false, 84)]
        public static void Open() { GetWindow<PicmapLiveTriggerWindow>("Live Trigger"); }

        protected override void Body()
        {
            LiveTrigger t = live.store.Trigger(live.Selected);
            if (t == null) { GUILayout.Label("Select a trigger: a box, a mark on the traces, a bar on the timeline.", EditorStyles.miniLabel); return; }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            GUILayout.Label(t.cls.Replace('_', ' ') + "  |  " + (t.p * 100).ToString("0.000") + " %" + (t.untrained ? "   (new detector)" : "") + (t.novel ? "   novel" : ""), EditorStyles.boldLabel);
            GUILayout.Label(t.id + "  ·  " + t.ifo + "  ·  " + (t.t1 - t.t0).ToString("0.000") + " s  ·  " + t.fLo.ToString("0") + "-" + t.fHi.ToString("0") + " Hz  ·  S " + t.S.ToString("0.#") + "  ·  novelty " + t.novelty.ToString("0.00") +
                            (t.userLabel != null ? "  ·  your label: " + t.userLabel : ""), EditorStyles.miniLabel);
            // its cluster, named or renamed here: shown everywhere at once, sent to the producer
            if (t.cluster >= 0)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label("Cluster " + t.cluster, EditorStyles.miniBoldLabel, GUILayout.Width(80));
                if (renameFor != t.cluster) { renameFor = t.cluster; renameText = live.NameOf(t.cluster) == PicmapLive.Unnamed ? "" : live.NameOf(t.cluster); }
                renameText = EditorGUILayout.TextField(renameText, GUILayout.MinWidth(120));
                using (new EditorGUI.DisabledScope(renameText.Trim() == (live.NameOf(t.cluster) == PicmapLive.Unnamed ? "" : live.NameOf(t.cluster))))
                    if (GUILayout.Button(live.NameOf(t.cluster) == PicmapLive.Unnamed ? "Name it" : "Rename", EditorStyles.miniButton, GUILayout.Width(64))) live.Rename(t.cluster, renameText);
                if (live.Renaming(t.cluster)) GUILayout.Label("waiting for the producer", EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
                if (live.RenameProblem.Length > 0) GUILayout.Label(live.RenameProblem, EditorStyles.miniLabel);
            }
            else GUILayout.Label("In no cluster yet: a refit may give it one.", EditorStyles.miniLabel);

            // its strip: the four views, shortest first
            Texture2D strip = live.pictures.Get(live.KeyOf(t.stripUrl), out string state);
            float sw = Mathf.Min(position.width - 24f, 512f);                 // known before the layout is: the same in every pass
            Rect sr = GUILayoutUtility.GetRect(sw, sw / 4f + 8f, GUILayout.Width(sw), GUILayout.Height(sw / 4f + 8f));
            sr = new Rect(sr.x, sr.y + 4, sw, sw / 4f);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(sr, Color.black);
                if (strip != null) GUI.DrawTexture(sr, strip, ScaleMode.StretchToFill, false);
                else GUI.Label(sr, "  " + (state == "loading" ? "loading..." : state), EditorStyles.miniLabel);
            }

            // coincidences: the same glitch seen by other detectors within 30 ms (click: that trigger)
            if (t.coinc.Count > 0)
            {
                GUILayout.Label("Coincident in other detectors", EditorStyles.miniBoldLabel);
                foreach (string c in t.coinc)
                {
                    LiveTrigger o = live.store.Trigger(c);
                    if (GUILayout.Button(c + (o != null ? "   " + o.cls.Replace('_', ' ') + " " + (o.p * 100).ToString("0") + "%" : "   (no longer kept)"), EditorStyles.linkLabel) && o != null)
                    {
                        live.Select(o.id);
                        live.detector = o.ifo;
                    }
                }
            }
            // what its nearest known glitches are: the map's own answer, by their vote (the producer gives a
            // cluster when 6 of the 10 agree); a novel glitch is one whose neighbours are all far away
            NeighbourVote(t);

            // the label: one of the names, a new one, or not a glitch - when the producer takes labels
            if (!live.LabelsAccepted) { GUILayout.Label("This producer takes no labels: the system learns without them.", EditorStyles.miniLabel); EditorGUILayout.EndScrollView(); return; }
            GUILayout.Label("Label it", EditorStyles.miniBoldLabel);
            // the names the producer gave (not the stand-ins for a trigger without a cluster)
            List<string> names = new List<string>();
            foreach (string c in live.Classes) if (c != "no cluster" && !c.StartsWith("cluster ")) names.Add(c);
            int per = Mathf.Max(1, (int)(position.width / 130));
            for (int k = 0; k < names.Count; k += per)
            {
                EditorGUILayout.BeginHorizontal();
                for (int j = k; j < Mathf.Min(k + per, names.Count); j++)
                {
                    string c = names[j];
                    bool mine = t.userLabel == c;
                    if (GUILayout.Toggle(mine, c.Replace('_', ' '), EditorStyles.miniButton, GUILayout.Width(124)) && !mine) live.Label(t.id, c);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("No glitch", EditorStyles.miniButton, GUILayout.Width(124))) live.Label(t.id, "No_Glitch");
            newName = EditorGUILayout.TextField(newName, GUILayout.Width(124));
            using (new EditorGUI.DisabledScope(newName.Trim().Length == 0))
                if (GUILayout.Button("new class", EditorStyles.miniButton, GUILayout.Width(80))) { live.Label(t.id, "new: " + newName.Trim()); newName = ""; }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
        }

        // the nearest known glitches' names, counted (most common first), and their own pictures: click one to hold
        // it on the map. Only when the viewer shows the reference collection (their names and pictures are in it).
        void NeighbourVote(LiveTrigger t)
        {
            if (t.neighbors.Count == 0) return;
            PicmapViewer v = live.Viewer;
            bool here = v != null && v.Dataset != null && v.Dataset.folder == live.ReferenceCollection;
            GUILayout.Label("Its " + t.neighbors.Count + " nearest known glitches" + (t.novel ? "  (all far away: novel)" : ""), EditorStyles.miniBoldLabel);
            if (!here)
            {
                foreach (string n in t.neighbors) GUILayout.Label(n, EditorStyles.miniLabel);
                GUILayout.Label("Show the reference map (" + live.ReferenceCollection + ") for their names and pictures.", EditorStyles.miniLabel);
                return;
            }
            List<int> items = new List<int>();
            Dictionary<string, int> votes = new Dictionary<string, int>();
            foreach (string n in t.neighbors)
            {
                int i = v.ItemIndex(n);
                items.Add(i);
                string name = i >= 0 ? v.ValueOf(live.classField, i) : "(not in the collection)";
                if (name.Length == 0) name = "(none)";
                votes[name] = votes.TryGetValue(name, out int c) ? c + 1 : 1;
            }
            List<KeyValuePair<string, int>> order = new List<KeyValuePair<string, int>>(votes);
            order.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            foreach (var p in order)
            {
                Rect r = GUILayoutUtility.GetRect(100, 16, GUILayout.ExpandWidth(true));
                float bar = Mathf.Min(140f, r.width * 0.35f), share = (float)p.Value / t.neighbors.Count;
                EditorGUI.DrawRect(new Rect(r.x, r.y + 4, bar, 8), new Color(1, 1, 1, 0.07f));
                EditorGUI.DrawRect(new Rect(r.x, r.y + 4, bar * share, 8), live.ClassColour(p.Key));
                GUI.Label(new Rect(r.x + bar + 6, r.y, r.width - bar - 6, 16), p.Key.Replace('_', ' ') + "   " + p.Value + " of " + t.neighbors.Count +
                          (p.Key == t.cls ? "   its cluster" : "") + (p.Key == t.userLabel ? "   your label" : ""), EditorStyles.miniLabel);
            }
            // their pictures, in a row (two when they do not fit)
            int per = Mathf.Max(1, Mathf.Min(items.Count, (int)((position.width - 24f) / 52f)));
            float side = Mathf.Min(72f, (position.width - 24f) / per - 4f);
            for (int a = 0; a < items.Count; a += per)
            {
                Rect row = GUILayoutUtility.GetRect(side, side + 4f, GUILayout.ExpandWidth(true), GUILayout.Height(side + 4f));
                for (int j = a; j < Mathf.Min(a + per, items.Count); j++)
                {
                    Rect q = new Rect(row.x + (j - a) * (side + 4f), row.y + 2f, side, side);
                    int i = items[j];
                    if (Event.current.type == EventType.Repaint)
                    {
                        EditorGUI.DrawRect(q, Color.black);
                        if (i >= 0) v.DrawItemPicture(q, i);
                    }
                    if (i >= 0 && GUI.Button(q, new GUIContent("", t.neighbors[j] + "\n" + v.ValueOf(live.classField, i) + "\nclick: hold it on the map"), GUIStyle.none)) v.HoldItem(i);
                }
            }
        }
    }

    /// <summary>Picmap > Live > Clusters: every cluster of the map, its name (edit it to rename: at once
    /// everywhere, and sent to the producer), how many known and live glitches it holds; "select" picks its
    /// known glitches on the map. The unnamed ones (a refit's new families) can be listed alone.</summary>
    public class PicmapLiveClustersWindow : PicmapLivePanel
    {
        Vector2 scroll;
        bool unnamedOnly;
        string search = "";

        [MenuItem("Picmap/Live/Clusters", false, 85)]
        public static void Open() { GetWindow<PicmapLiveClustersWindow>("Live Clusters"); }

        protected override void Body()
        {
            var all = live.Clusters();
            int unnamed = 0, waiting = 0;
            foreach (var c in all) { if (c.name == PicmapLive.Unnamed) unnamed++; if (live.Renaming(c.id)) waiting++; }
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(all.Count + " clusters  ·  " + unnamed + " unnamed" + (waiting > 0 ? "  ·  " + waiting + " waiting for the producer" : ""), EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField, GUILayout.Width(140));
            unnamedOnly = GUILayout.Toggle(unnamedOnly, "unnamed only", EditorStyles.miniButton, GUILayout.Width(90));
            EditorGUILayout.EndHorizontal();
            PicmapViewer v = live.Viewer;
            bool here = v != null && v.Dataset != null && v.Dataset.folder == live.ReferenceCollection;
            if (!here) EditorGUILayout.HelpBox("Show the reference map (" + live.ReferenceCollection + ") to count and select the known glitches of each cluster.", MessageType.None);
            if (live.RenameProblem.Length > 0) EditorGUILayout.HelpBox(live.RenameProblem, MessageType.Warning);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            NewFamilies();
            GUILayout.Label("A refit numbers the clusters anew; their names follow them.", EditorStyles.miniLabel);
            foreach (var c in all)
            {
                if (unnamedOnly && c.name != PicmapLive.Unnamed) continue;
                if (search.Length > 0 && c.name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0 && c.id.ToString() != search) continue;
                EditorGUILayout.BeginHorizontal();
                Rect sw = GUILayoutUtility.GetRect(12, 16, GUILayout.Width(12));
                EditorGUI.DrawRect(new Rect(sw.x + 1, sw.y + 4, 9, 9), live.ClassColour(c.name));
                GUILayout.Label(c.id.ToString(), EditorStyles.miniLabel, GUILayout.Width(30));
                // edited and left (Enter, or the field let go): renamed
                string shown = c.name == PicmapLive.Unnamed ? "" : c.name;
                string typed = EditorGUILayout.DelayedTextField(shown, GUILayout.MinWidth(120));
                if (typed != shown) live.Rename(c.id, typed);
                GUILayout.Label(c.reference + " known" + (c.live > 0 ? "  ·  " + c.live + " live" : "") + (live.Renaming(c.id) ? "  ·  waiting" : ""), EditorStyles.miniLabel, GUILayout.Width(150));
                using (new EditorGUI.DisabledScope(!here || c.reference == 0))
                    if (GUILayout.Button("select", EditorStyles.miniButton, GUILayout.Width(48))) v.SelectItems(v.ItemsWith(live.clusterField, c.id.ToString()));
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        string[] typedNames = new string[0];

        // Suggested new classes: the families a refit found among the live glitches, with no name yet. Each is named
        // (it becomes a class, everywhere) or dismissed (its glitches go back to no cluster, and it is not proposed
        // again); "Refit now" asks the source to cluster again at once, taking in the glitches since.
        void NewFamilies()
        {
            var families = live.NewFamilies();
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Suggested new classes  (" + families.Count + ")",
                "Clusters the source found among the live glitches at its last refit, no name yet: name one to make it a class, or dismiss it."), EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            string stage = live.RefitAsked ? (live.RefitStage.Length > 0 ? live.RefitStage + (live.RefitProgress >= 0 ? " " + Mathf.RoundToInt(live.RefitProgress * 100f) + " %" : "") : "refit asked") : "";
            if (stage.Length > 0) GUILayout.Label(stage, EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(live.RefitAsked || live.source == PicmapLive.Source.Archive || live.State != LiveRedis.State.Open))
                if (GUILayout.Button(new GUIContent("Refit now", "Ask the source to fit the map and find the clusters again now, with the glitches come since."), EditorStyles.miniButton, GUILayout.Width(70)))
                    live.RequestRefit();
            EditorGUILayout.EndHorizontal();
            if (families.Count == 0) GUILayout.Label("none: a refit finds them among the glitches no class holds", EditorStyles.miniLabel);
            if (typedNames.Length != families.Count) typedNames = new string[families.Count];
            for (int k = 0; k < families.Count; k++)
            {
                var f = families[k];
                EditorGUILayout.BeginHorizontal();
                Rect sw = GUILayoutUtility.GetRect(12, 16, GUILayout.Width(12));
                EditorGUI.DrawRect(new Rect(sw.x + 1, sw.y + 4, 9, 9), live.ColourOf(f.newest));
                GUILayout.Label(f.id.ToString(), EditorStyles.miniLabel, GUILayout.Width(36));
                GUILayout.Label(f.count + " found  ·  " + Mathf.RoundToInt((float)f.newest.fLo) + "-" + Mathf.RoundToInt((float)f.newest.fHi) + " Hz", EditorStyles.miniLabel, GUILayout.Width(130));
                // a name typed and Enter (or the field let go): named
                string typed = EditorGUILayout.DelayedTextField(typedNames[k] ?? "", GUILayout.MinWidth(100));
                if (typed.Trim().Length > 0) { live.Rename(f.id, typed); typedNames[k] = ""; }
                if (GUILayout.Button(new GUIContent("show", "Select its newest glitch: on the map, the traces and the card."), EditorStyles.miniButton, GUILayout.Width(40)))
                { live.Select(f.newest.id); live.MoveTo(f.newest.gps); }
                if (GUILayout.Button(new GUIContent("dismiss", "No class: its glitches go back to no cluster, and the source does not propose it again."), EditorStyles.miniButton, GUILayout.Width(54)))
                    live.Dismiss(f.id);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.Space(6);
        }
    }
}
