using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>A Picmap Live panel in a window of its own, in the editor's colours; the plots in it are black.
    /// Each can be docked wherever it serves.</summary>
    public abstract class PicmapLivePanel : EditorWindow
    {
        protected PicmapLive live;

        void OnEnable()
        {
            wantsMouseMove = true;
            PicmapLive.Changed += Repaint;
        }

        void OnDisable() { PicmapLive.Changed -= Repaint; }
        void OnSelectionChange() { Repaint(); }

        void OnGUI()
        {
            live = PicmapLive.Current;
            if (live == null)
            {
                GUILayout.Space(10);
                GUILayout.Label("No Picmap Live in the open scene.", EditorStyles.boldLabel);
                if (GUILayout.Button("Add it to the Picmap Viewer", GUILayout.Width(200))) PicmapLiveMenu.Add();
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
    public class PicmapLivePlayerWindow : PicmapLivePanel
    {

        [MenuItem("Picmap/Live/Player", false, 80)]
        public static void Open() { GetWindow<PicmapLivePlayerWindow>("Live Player"); }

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
                    bool now = GUILayout.Toggle(live.detector == ifo, ifo, EditorStyles.miniButton, GUILayout.Width(44));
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

    /// <summary>Picmap > Live > Traces: the traces panel (LiveTracesView) in a window, its options in the
    /// toolbar above it. Click: the cursor there; click a mark: that trigger; drag: back or forth in time.</summary>
    public class PicmapLiveTracesWindow : PicmapLivePanel
    {
        [SerializeField] LiveTracesView view = new LiveTracesView();
        readonly PicmapDraw draw = new PicmapDraw();

        [MenuItem("Picmap/Live/Traces", false, 81)]
        public static void Open() { GetWindow<PicmapLiveTracesWindow>("Live Traces"); }

        void OnDestroy() { view.Dispose(); }

        protected override void Body()
        {
            Event e = Event.current;
            if (e.type == EventType.MouseMove) Repaint();                 // the readout follows the mouse
            EditorGUILayout.BeginHorizontal();
            LivePlayerBar.Draw(live, false);
            GUILayout.Space(12);
            for (int k = 0; k < LiveTracesView.Series.Length; k++) view.shown[k] = GUILayout.Toggle(view.shown[k], LiveTracesView.Series[k], EditorStyles.miniButton, GUILayout.Width(64));
            view.showCwt = GUILayout.Toggle(view.showCwt, "CWT", EditorStyles.miniButton, GUILayout.Width(50));
            GUILayout.Space(10);
            view.separate = GUILayout.Toolbar(view.separate ? 1 : 0, new[] { "overlaid", "separate" }, EditorStyles.miniButton, GUILayout.Width(130)) == 1;
            GUILayout.FlexibleSpace();
            GUILayout.Label(LivePlayerBar.State(live) + "  ·  " + live.window.ToString("0") + " s shown", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, this);
        }
    }

    /// <summary>Picmap > Live > Summary: what is running, at a glance (LiveSummaryView): the data, the glitches
    /// found, how well it goes, the map's next refit.</summary>
    public class PicmapLiveSummaryWindow : PicmapLivePanel
    {
        [SerializeField] LiveSummaryView view = new LiveSummaryView();
        readonly PicmapDraw draw = new PicmapDraw();

        [MenuItem("Picmap/Live/Summary", false, 84)]
        public static void Open() { GetWindow<PicmapLiveSummaryWindow>("Live Summary"); }

        void OnDestroy() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, this);
        }
    }

    /// <summary>Picmap > Live > Reference: the source's reference picture at the cursor (LiveReferenceView).</summary>
    public class PicmapLiveReferenceWindow : PicmapLivePanel
    {
        [SerializeField] LiveReferenceView view = new LiveReferenceView();
        readonly PicmapDraw draw = new PicmapDraw();

        [MenuItem("Picmap/Live/Reference", false, 85)]
        public static void Open() { GetWindow<PicmapLiveReferenceWindow>("Live Reference"); }

        void OnDestroy() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, this);
        }
    }

    /// <summary>Picmap > Live > Score: found since the last Reset, by class (LiveScoreView).</summary>
    public class PicmapLiveScoreWindow : PicmapLivePanel
    {
        [SerializeField] LiveScoreView view = new LiveScoreView();
        readonly PicmapDraw draw = new PicmapDraw();

        [MenuItem("Picmap/Live/Score", false, 86)]
        public static void Open() { GetWindow<PicmapLiveScoreWindow>("Live Score"); }

        void OnDestroy() { view.Dispose(); }

        protected override void Body()
        {
            Rect all = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LiveDrawGui.Show(view, live, draw, all, this);
        }
    }

    public static class PicmapLiveMenu
    {
        /// <summary>Picmap Live on the scene's Picmap Viewer (one is made when there is none).</summary>
        [MenuItem("Picmap/Live/Add to the Viewer", false, 79)]
        public static void Add()
        {
            PicmapViewer v = UnityEngine.Object.FindFirstObjectByType<PicmapViewer>();
            if (v == null) { PicmapMenu.Create(); v = UnityEngine.Object.FindFirstObjectByType<PicmapViewer>(); }
            PicmapLive l = v.GetComponent<PicmapLive>();
            if (l == null) l = Undo.AddComponent<PicmapLive>(v.gameObject);
            Selection.activeGameObject = v.gameObject;
        }

        /// <summary>Every Live panel, docked together to start with: drag them where they serve.</summary>
        [MenuItem("Picmap/Live/All Windows", false, 90)]
        public static void All()
        {
            PicmapLivePlayerWindow p = EditorWindow.GetWindow<PicmapLivePlayerWindow>("Live Player");
            EditorWindow.GetWindow<PicmapLiveTimelineWindow>("Live Timeline", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveTracesWindow>("Live Traces", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveWaveletWindow>("Live Wavelet", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveTriggerWindow>("Live Trigger", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveClustersWindow>("Live Clusters", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveSummaryWindow>("Live Summary", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveReferenceWindow>("Live Reference", false, typeof(PicmapLivePlayerWindow));
            EditorWindow.GetWindow<PicmapLiveScoreWindow>("Live Score", false, typeof(PicmapLivePlayerWindow));
            p.Focus();
        }
    }
}
