using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>A Picmap Live panel: a tab of the Live group in the Picmap window, in the editor's colours; the plots
    /// in it are black.</summary>
    public abstract class PicmapLivePanel
    {
        protected PicmapLive live;
        protected PicmapMainWindow host;

        /// <summary>The tab's zone in the Picmap window (what a window's position was to it).</summary>
        protected Rect position { get { return host != null ? new Rect(0f, 0f, host.Area.width, host.Area.height) : new Rect(0f, 0f, 400f, 300f); } }

        protected void Repaint() { if (host != null) host.Repaint(); }

        /// <summary>What it holds outside Unity's own objects (textures), let go.</summary>
        public virtual void Release() { }

        public void Draw(PicmapMainWindow w)
        {
            host = w;
            if (w != null) w.wantsMouseMove = true;
            OnGUI();
        }

        void OnGUI()
        {
            live = PicmapLive.Current;
            if (live == null)
            {
                GUILayout.Space(10);
                GUILayout.Label("No Picmap Live on the viewer shown.", EditorStyles.boldLabel);
                if (GUILayout.Button(new GUIContent("Add Picmap Live", "The live detections on the map: Picmap Live added to the viewer the Picmap window shows (the scene's, else the window's own)."), GUILayout.Width(200))) PicmapLiveMenu.Add();
                return;
            }
            if (live.Proprietary) Banner();
            LivePlayerBar.Keys(live);                          // Space: pause / run; ← →: the previous / next trigger
            Body();
        }

        // real detector data not yet public: said on every panel
        static void Banner()
        {
            Rect r = GUILayoutUtility.GetRect(0, 20, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(0.55f, 0.12f, 0.1f));
            GUI.Label(r, "LVK proprietary: nothing received is written anywhere", new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } });
        }

        protected abstract void Body();

        protected static string Gps(double t) { return double.IsNaN(t) ? "-" : t.ToString("0.0"); }
    }

    /// <summary>Picmap > Live > Player: the connection, the detector shown, and the cursor in the time kept.</summary>
    public class LivePlayerTab : PicmapLivePanel
    {


        protected override void Body()
        {
            LiveStore s = live.store;
            // the connection, in one line
            EditorGUILayout.BeginHorizontal();
            Color dot = live.State == LiveRedis.State.Open ? new Color(0.3f, 0.85f, 0.4f) : live.State == LiveRedis.State.Off ? Color.grey : new Color(0.95f, 0.7f, 0.2f);
            Rect d = GUILayoutUtility.GetRect(12, 18, GUILayout.Width(12));
            EditorGUI.DrawRect(new Rect(d.x + 2, d.y + 5, 8, 8), dot);
            string state = live.State == LiveRedis.State.Open ? live.Mode + " · " + string.Join(" ", live.Detectors) + " · " + (live.Received / 1024) + " kB"
                         : live.State == LiveRedis.State.Off ? "off" : "connecting to " + live.host + ":" + live.port + (live.Problem.Length > 0 ? " (" + live.Problem + ")" : "");
            GUILayout.Label(state, EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            bool on = GUILayout.Toggle(live.connect, "Connect", EditorStyles.miniButton, GUILayout.Width(64));
            if (on != live.connect) { Undo.RecordObject(live, "Connect"); live.connect = on; }
            EditorGUILayout.EndHorizontal();

            // the detector shown: one at a time
            if (live.Detectors.Count > 0)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PrefixLabel("Detector");
                foreach (string ifo in live.Detectors)
                {
                    string name = live.DetectorName(ifo);
                    bool now = GUILayout.Toggle(live.detector == ifo, name, EditorStyles.miniButton, GUILayout.Width(Mathf.Max(44f, EditorStyles.miniButton.CalcSize(new GUIContent(name)).x + 8f)));
                    if (now && live.detector != ifo) { Undo.RecordObject(live, "Detector"); live.detector = ifo; }
                }
                EditorGUILayout.EndHorizontal();
            }

            // the player
            EditorGUILayout.BeginHorizontal();
            LivePlayerBar.Draw(live, false);
            double oldest = s.Oldest, newest = s.Newest;
            if (!double.IsNaN(oldest) && newest > oldest)
            {
                // moved only while dragged: rounding of 1.4e9 s GPS times must never take the cursor out of live
                float at = (float)((live.Cursor - oldest) / (newest - oldest));
                float moved = GUILayout.HorizontalSlider(at, 0f, 1f, GUILayout.ExpandWidth(true));
                if (Mathf.Abs(moved - at) > 1e-4f && GUIUtility.hotControl != 0) live.MoveTo(oldest + moved * (newest - oldest));
            }
            else GUILayout.Label("waiting for data", EditorStyles.miniLabel, GUILayout.ExpandWidth(true));
            EditorGUILayout.EndHorizontal();

            string where = live.Following ? "live" : (live.Playing ? "playing " : "") + (live.Cursor - newest).ToString("0.0") + " s";
            int kept = double.IsNaN(oldest) ? 0 : (int)(newest - oldest);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("GPS " + Gps(live.Cursor) + "  ·  " + where + "  ·  " + kept + " s kept  ·  " + s.Triggers.Count + " triggers", EditorStyles.miniLabel);
            // new glitches placed since the map was fitted, against the number that calls for a refit
            GUILayout.Label(new GUIContent(live.AddedSinceFit + " / " + live.RefitAfter + " new since the fit" + (live.RefitAsked ? " · refit asked" : ""),
                "Placing a glitch never refits the map. After this many new ones the producer is asked once to fit it again, taking them in."), EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
        }
    }

    /// <summary>Picmap > Live > Traces: the screen's left block in a window, with the editor's own controls: tabs for
    /// Time series, CWT and Q-transform; a switch per detector; a switch per channel, a line of its colour under it;
    /// the player. Under them the views the screen draws: the time series (LiveTracesView), the same lanes as wavelet
    /// pictures, or the Q-transform at the cursor (LiveReferenceView), every detector in lanes. Its settings are in the
    /// Picmap window's Live > Source page.</summary>
    public class LiveTracesTab : PicmapLivePanel
    {
        static readonly string[] Panes = { "Time series", "CWT", "Q-transform" };

        readonly LiveTracesView traces = new LiveTracesView { everyDetector = true, noSwitch = true, showCwt = false };
        readonly LiveReferenceView reference = new LiveReferenceView { everyDetector = true };
        readonly PicmapDraw draw = new PicmapDraw();
        readonly List<string> hidden = new List<string>();          // detectors left out, in every tab
        readonly List<int> hiddenChannels = new List<int>();         // channels left out, by their place
        [SerializeField] int pane;                                   // 0 time series, 1 CWT, 2 Q-transform


        public override void Release() { traces.Dispose(); }

        protected override void Body()
        {
            traces.hide = reference.hide = hidden;
            traces.hideChannels = hiddenChannels;
            if (Event.current.type == EventType.MouseMove) Repaint();     // the readout follows the mouse
            GUILayout.Space(2f);
            // the tabs, as the screen's: what the block shows
            EditorGUILayout.BeginHorizontal();
            pane = GUILayout.Toolbar(pane, Panes, EditorStyles.toolbarButton, GUILayout.Width(270f));
            GUILayout.FlexibleSpace();
            bool only = GUILayout.Toggle(live.mapTracesOnly, new GUIContent("Map: these only", "The map shows the glitches of these traces only - the detections within the span shown, moving with the cursor - and not the dataset's own points; it keeps its fit (frame and zoom). What is clicked here is then always on the map."), EditorStyles.toolbarButton, GUILayout.Width(110f));
            if (only != live.mapTracesOnly) { Undo.RecordObject(live, "Map: traces only"); live.mapTracesOnly = only; EditorUtility.SetDirty(live); }
            PicmapViewer v = live.Viewer;
            using (new EditorGUI.DisabledScope(v == null))
            {
                bool shown = v != null && !v.itemsHidden;
                bool show = GUILayout.Toggle(shown, new GUIContent("Reference", "The reference glitches: the dataset's own points, shown or hidden. The live detections stay on the map either way, and the map keeps its fit."), EditorStyles.toolbarButton, GUILayout.Width(74f));
                if (v != null && show != shown) v.HideItems(!show);
            }
            if (GUILayout.Button(new GUIContent("Delete...", "Delete the live detections and their traces (asked first): the map keeps its reference glitches, and what comes next is shown as it comes."), EditorStyles.toolbarButton, GUILayout.Width(62f))
                && EditorUtility.DisplayDialog("Delete the live detections and their traces?", "The map keeps its reference glitches; what comes next is shown as it comes.", "Delete", "Keep"))
                live.ClearData();
            EditorGUILayout.EndHorizontal();
            Switches();
            EditorGUILayout.BeginHorizontal();
            LivePlayerBar.Draw(live, false);
            GUILayout.FlexibleSpace();
            GUILayout.Label(LivePlayerBar.State(live), EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            if (traces.pictures != (pane == 1)) traces.pictures = pane == 1;
            Rect all = GUILayoutUtility.GetRect(100f, 100f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (pane == 2) LiveDrawGui.Show(reference, live, draw, all, host);
            else LiveDrawGui.Show(traces, live, draw, all, host);
        }

        // a switch per detector (the last one shown stays), then a switch per channel with a line of its colour under
        // it, shown or left out of the series and the pictures alike; the channels go to a row of their own when the
        // window is too narrow for both. The detectors and the channels are Picmap Live's Detectors and Betas tables.
        void Switches()
        {
            hidden.RemoveAll(g => { foreach (string d in live.Detectors) if (d == g) return false; return true; });     // (another source's)
            while (hidden.Count > 0 && hidden.Count >= live.Detectors.Count) hidden.RemoveAt(hidden.Count - 1);         // the last one shown stays, whatever the table left out
            string first = live.Detectors.Count > 0 ? live.Detectors[0] : null;
            int planes = first != null ? live.ChannelCount : 0;
            hiddenChannels.RemoveAll(k => k >= planes);
            IReadOnlyList<LiveChannelEntry> channels = first != null ? live.ChannelEntries : new List<LiveChannelEntry>();
            GUIStyle style = EditorStyles.miniButton;
            float ifoW = 0f, chW = 0f;
            foreach (string ifo in live.Detectors) ifoW += Mathf.Max(30f, style.CalcSize(new GUIContent(live.DetectorName(ifo))).x + 8f) + 2f;
            foreach (LiveChannelEntry e in channels) chW += Mathf.Max(30f, style.CalcSize(new GUIContent(e.name)).x + 8f) + 2f;
            bool oneRow = ifoW + 12f + chW < position.width - 8f;
            EditorGUILayout.BeginHorizontal();
            foreach (string ifo in live.Detectors)
            {
                string name = live.DetectorName(ifo);
                bool on = !hidden.Contains(ifo);
                bool now = GUILayout.Toggle(on, name, style, GUILayout.Width(Mathf.Max(30f, style.CalcSize(new GUIContent(name)).x + 8f)));
                if (now != on) { if (now) hidden.Remove(ifo); else if (hidden.Count < live.Detectors.Count - 1) hidden.Add(ifo); }
            }
            if (oneRow) GUILayout.Space(12f);
            else { GUILayout.FlexibleSpace(); EditorGUILayout.EndHorizontal(); EditorGUILayout.BeginHorizontal(); }
            foreach (LiveChannelEntry e in channels)
            {
                int k = e.channel;
                bool on = !hiddenChannels.Contains(k);
                bool now = GUILayout.Toggle(on, e.name, style, GUILayout.Width(Mathf.Max(30f, style.CalcSize(new GUIContent(e.name)).x + 8f)));
                Rect r = GUILayoutUtility.GetLastRect();
                Color c = e.colour;
                if (!on) c.a = 0.35f;
                EditorGUI.DrawRect(new Rect(r.x + 3f, r.yMax - 2f, r.width - 6f, 2f), c);
                if (now != on) { if (now) hiddenChannels.Remove(k); else hiddenChannels.Add(k); }
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }
    }

    /// <summary>Picmap > Live > Summary: what is running, at a glance (LiveSummaryView): the data, the glitches
    /// found, how well it goes, the map's next refit.</summary>
    public class LiveSummaryTab : PicmapLivePanel
    {
        [SerializeField] LiveSummaryView view = new LiveSummaryView();
        readonly PicmapDraw draw = new PicmapDraw();


        public override void Release() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, host);
        }
    }

    /// <summary>Picmap > Live > Reference: the source's reference picture at the cursor (LiveReferenceView).</summary>
    public class LiveReferenceTab : PicmapLivePanel
    {
        [SerializeField] LiveReferenceView view = new LiveReferenceView();
        readonly PicmapDraw draw = new PicmapDraw();


        public override void Release() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, host);
        }
    }

    /// <summary>Picmap > Live > Score: found since the last Reset, by class (LiveScoreView).</summary>
    public class LiveScoreTab : PicmapLivePanel
    {
        [SerializeField] LiveScoreView view = new LiveScoreView();
        readonly PicmapDraw draw = new PicmapDraw();


        public override void Release() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, host);
        }
    }

    public static class PicmapLiveMenu
    {
        /// <summary>Picmap Live on the scene's Picmap Viewer (one is made when there is none).</summary>
        [MenuItem("Picmap/Live/Add to the Viewer", false, 79)]
        public static void Add()
        {
            // the viewer shown - the scene's, else the Picmap window's own -, else one made in the scene
            PicmapViewer v = PicmapWindow.Current(null);
            if (v == null) { PicmapMenu.Create(); v = PicmapWindow.Current(null); }
            if (v == null) return;
            PicmapLive l = v.GetComponent<PicmapLive>();
            if (l == null) l = Undo.AddComponent<PicmapLive>(v.gameObject);
            if (v.Offstage) { PicmapOwnViewer.Save(); PicmapMainWindow.RepaintAll(); }
            else Selection.activeGameObject = v.gameObject;
        }
    }
}
