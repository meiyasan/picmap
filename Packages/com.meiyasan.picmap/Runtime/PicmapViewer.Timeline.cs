using UnityEngine;

namespace Picmap
{
    /// <summary>A dataset's timeline: maps of the same items in order (e.g. the rounds of a learning loop), each with the
    /// colouring of its step. A strip at the foot of the map plays it or is dragged: the points glide from one step's map
    /// to the next and take each step's colours. Set by the dataset's timeline, timeline_colors and timeline_labels.</summary>
    public partial class PicmapViewer
    {
        float tlPos = -1f;          // place on the timeline, in steps (between two while gliding); -1: not in use
        float tlShown = -2f;
        bool tlPlay;
        int tlColorStep = -1;
        const float TimelineSpeed = 0.35f;     // steps per second while playing

        bool HasTimeline => ds != null && ds.timeline != null && ds.timeline.Length > 1;

        void StartTimeline()
        {
            foreach (string m in ds.timeline) Run(LoadMap(ds.folder, ds, m, v => { }, e => error = e));
            tlPos = 0f; tlShown = -2f; tlColorStep = -1; anim = 1f;
        }

        /// <summary>Per frame: false when the timeline is not in use (the map is left to the usual glide).</summary>
        bool TickTimeline(float dt)
        {
            if (!HasTimeline || tlPos < 0f) return false;
            int last = ds.timeline.Length - 1;
            if (tlPlay)
            {
                tlPos += dt * TimelineSpeed;
                if (tlPos >= last) { tlPos = last; tlPlay = false; }
            }
            if (tlPos == tlShown) return true;
            int k = Mathf.Min((int)tlPos, last - 1);
            Vector3[] a, b;
            if (!maps.TryGetValue(ds.timeline[k], out a) || !maps.TryGetValue(ds.timeline[k + 1], out b)) return true;   // still loading
            if (a.Length != cur.Length || b.Length != cur.Length) { error = "timeline maps do not hold the dataset's items"; tlPos = -1f; return false; }
            float t = Mathf.SmoothStep(0f, 1f, tlPos - k);
            for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(a[i], b[i], t);
            tlShown = tlPos;
            int step = Mathf.RoundToInt(tlPos);
            mapName = ds.timeline[step];
            if (step != tlColorStep && ds.timeline_colors != null && step < ds.timeline_colors.Length)
            {
                tlColorStep = step;
                for (int f = 0; f < ds.fields.Length; f++) if (ds.fields[f].name == ds.timeline_colors[step]) SetColorBy(f);
            }
            dirty = true;
            return true;
        }

        string StepName(int s)
        {
            return ds.timeline_labels != null && s < ds.timeline_labels.Length ? ds.timeline_labels[s] : ds.timeline[s];
        }

        /// <summary>The strip at the foot of the map: play / pause, the slider, the step shown.</summary>
        void TimelineGui(float H)
        {
            if (!HasTimeline) return;
            int last = ds.timeline.Length - 1;
            float bw = Mathf.Min(720f, view.width - 40f), x = view.x + (view.width - bw) / 2f, y = H - 112f;
            GUI.Box(new Rect(x - 10f, y - 6f, bw + 20f, 46f), GUIContent.none, panel);
            if (tlPos < 0f)
            {
                if (GUI.Button(new Rect(x, y, 160f, 30f), "timeline: " + StepName(0) + " ...")) Later(() => { StartTimeline(); tlPlay = true; });
                GUI.Label(new Rect(x + 170f, y + 6f, bw - 170f, 22f), ds.timeline.Length + " steps: play them, or drag through them", small);
                return;
            }
            if (GUI.Button(new Rect(x, y, 70f, 30f), tlPlay ? "pause" : "play"))
                Later(() => { if (!tlPlay && tlPos >= last) tlPos = 0f; tlPlay = !tlPlay; });
            if (GUI.Button(new Rect(x + 76f, y, 46f, 30f), "end")) Later(() => { tlPos = -1f; tlPlay = false; });
            float sx = x + 132f, sw = bw - 132f - 150f;
            float v = GUI.HorizontalSlider(new Rect(sx, y + 4f, sw, 20f), tlPos, 0f, last);
            if (Mathf.Abs(v - tlPos) > 1e-4f) Later(() => { tlPos = v; tlPlay = false; });
            for (int s = 0; s <= last; s++)
                GUI.Label(new Rect(sx + sw * s / last - 4f, y + 18f, 20f, 16f), s.ToString(), small);
            GUI.Label(new Rect(sx + sw + 12f, y + 4f, 140f, 22f), StepName(Mathf.RoundToInt(tlPos)), small);
        }
    }
}
