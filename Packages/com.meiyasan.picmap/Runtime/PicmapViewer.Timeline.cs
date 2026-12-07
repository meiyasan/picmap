using System.Collections.Generic;
using UnityEngine;

namespace Picmap
{
    /// <summary>A dataset's timelines (dataset.json "timelines", see PicTimeline; or the first form: timeline,
    /// timeline_colors, timeline_labels): steps of the same items in order, e.g. the rounds of a learning loop, or the
    /// items arriving one after another. A strip at the foot of the map plays one or is dragged: the points glide from
    /// one step's map to the next and take each step's colours, and with an arrival field they come onto the map in its
    /// order, those with no value being there from the start (none: the map starts empty).</summary>
    public partial class PicmapViewer
    {
        float tlPos = -1f;          // place on the timeline, in steps (between two while gliding); -1: not in use
        float tlShown = -2f;
        bool tlPlay;
        int tlColorStep = -1;
        int tlWhich;                // which of the dataset's timelines
        float[] tlArrival;          // its arrival per item (null: every item on the map)
        float[] tlSorted;           // those arrivals in order, the items with none left out
        float tlUntil = float.PositiveInfinity;   // the items arriving after this are not on the map yet
        int tlArrived = -1;         // how many of them are
        const float TimelineSpeed = 0.35f;     // steps per second while playing
        PicTimeline[] tlList;
        PicDataset tlListOf;

        PicTimeline[] Timelines
        {
            get
            {
                if (ds == null) return new PicTimeline[0];
                if (tlListOf == ds && tlList != null) return tlList;
                var all = new List<PicTimeline>();
                if (ds.timelines != null)
                    foreach (PicTimeline t in ds.timelines) if (t != null && t.maps != null && t.maps.Length > 0 && Steps(t) > 1) all.Add(t);
                if (ds.timeline != null && ds.timeline.Length > 1)
                    all.Add(new PicTimeline { name = "timeline", maps = ds.timeline, colors = ds.timeline_colors, labels = ds.timeline_labels });
                tlList = all.ToArray();
                tlListOf = ds;
                return tlList;
            }
        }

        bool HasTimeline => Timelines.Length > 0;
        PicTimeline Tl => Timelines[Mathf.Clamp(tlWhich, 0, Timelines.Length - 1)];

        static int Steps(PicTimeline t) { return Mathf.Max(t.maps != null ? t.maps.Length : 0, t.until != null ? t.until.Length : 0); }
        static string StepMap(PicTimeline t, int s) { return t.maps[Mathf.Min(s, t.maps.Length - 1)]; }

        void StartTimeline(int which)
        {
            tlWhich = which;
            PicTimeline t = Tl;
            var asked = new HashSet<string>();
            for (int s = 0; s < Steps(t); s++)
            {
                string m = StepMap(t, s);
                if (asked.Add(m)) Run(LoadMap(ds.folder, ds, m, v => { }, e => error = e));
            }
            tlArrival = null; tlSorted = null; tlUntil = float.PositiveInfinity; tlArrived = -1;
            if (!string.IsNullOrEmpty(t.arrival))
            {
                int f = FieldIndex(t.arrival);
                if (f < 0 || num[f] == null) error = "the timeline's arrival is not a number of the dataset: " + t.arrival;
                else
                {
                    tlArrival = num[f];
                    var v = new List<float>();
                    foreach (float a in tlArrival) if (!float.IsNaN(a)) v.Add(a);
                    v.Sort();
                    tlSorted = v.ToArray();
                }
            }
            tlPos = 0f; tlShown = -2f; tlColorStep = -1; anim = 1f;
        }

        void EndTimeline(bool recolor)
        {
            bool arrivals = tlArrival != null;
            tlPos = -1f; tlPlay = false;
            tlArrival = null; tlSorted = null; tlUntil = float.PositiveInfinity; tlArrived = -1;
            if (arrivals && recolor && ds != null) Recolor();          // every item back on the map
        }

        /// <summary>The arrival reached at a place on the timeline: the step's own, in between: in proportion.</summary>
        float UntilAt(float pos)
        {
            PicTimeline t = Tl;
            int last = Steps(t) - 1, k = Mathf.Clamp((int)pos, 0, last);
            if (t.until != null && t.until.Length > 0)
            {
                float a = t.until[Mathf.Min(k, t.until.Length - 1)], b = t.until[Mathf.Min(k + 1, t.until.Length - 1)];
                return Mathf.Lerp(a, b, Mathf.Clamp01(pos - k));
            }
            if (tlSorted.Length == 0 || pos <= 0f) return float.NegativeInfinity;
            float lo = tlSorted[0], hi = tlSorted[tlSorted.Length - 1];
            return lo + (hi - lo) * pos / last;
        }

        int ArrivedBy(float until)
        {
            int lo = 0, hi = tlSorted.Length;
            while (lo < hi) { int m = (lo + hi) >> 1; if (tlSorted[m] <= until) lo = m + 1; else hi = m; }
            return lo;
        }

        /// <summary>Per frame: false when no timeline is in use (the map is left to the usual glide).</summary>
        bool TickTimeline(float dt)
        {
            if (tlPos < 0f || !HasTimeline) return false;
            PicTimeline t = Tl;
            int last = Steps(t) - 1;
            if (tlPlay)
            {
                tlPos += dt * TimelineSpeed;
                if (tlPos >= last) { tlPos = last; tlPlay = false; }
            }
            if (tlPos == tlShown) return true;
            int k = Mathf.Min((int)tlPos, last - 1);
            Vector3[] a, b;
            if (!maps.TryGetValue(StepMap(t, k), out a) || !maps.TryGetValue(StepMap(t, k + 1), out b)) return true;   // still loading
            if (a.Length != cur.Length || b.Length != cur.Length) { error = "timeline maps do not hold the dataset's items"; EndTimeline(true); return false; }
            float s = Mathf.SmoothStep(0f, 1f, tlPos - k);
            for (int i = 0; i < cur.Length; i++) cur[i] = Vector3.LerpUnclamped(a[i], b[i], s);
            tlShown = tlPos;
            int step = Mathf.RoundToInt(tlPos);
            mapName = StepMap(t, step);
            bool recolor = false;
            if (tlArrival != null)
            {
                float u = UntilAt(tlPos);
                int c = ArrivedBy(u);
                if (c != tlArrived) { tlArrived = c; tlUntil = u; recolor = true; }
            }
            if (step != tlColorStep)
            {
                tlColorStep = step;
                int f = t.colors != null && step < t.colors.Length ? FieldIndex(t.colors[step]) : -1;
                if (f >= 0) { SetColorBy(f); recolor = false; }
            }
            if (recolor) Recolor();
            dirty = true;
            return true;
        }

        string StepName(int s)
        {
            PicTimeline t = Tl;
            return t.labels != null && s < t.labels.Length ? t.labels[s] : StepMap(t, s);
        }

        /// <summary>The strip at the foot of the map: a timeline to start, then play / pause, the slider, the step shown.</summary>
        void TimelineGui(float H)
        {
            PicTimeline[] all = Timelines;
            if (all.Length == 0) return;
            float bw = Mathf.Min(720f, view.width - 40f), x = view.x + (view.width - bw) / 2f, y = H - 112f;
            GUI.Box(new Rect(x - 10f, y - 6f, bw + 20f, 46f), GUIContent.none, panel);
            if (tlPos < 0f)
            {
                float bx = x;
                for (int k = 0; k < all.Length; k++)
                {
                    int which = k;
                    string text = "timeline: " + (string.IsNullOrEmpty(all[k].name) ? (k + 1).ToString() : all[k].name);
                    float w = Mathf.Max(120f, GUI.skin.button.CalcSize(new GUIContent(text)).x + 16f);
                    if (GUI.Button(new Rect(bx, y, w, 30f), text)) Later(() => { StartTimeline(which); tlPlay = true; });
                    bx += w + 6f;
                }
                if (x + bw - bx > 60f)
                    GUI.Label(new Rect(bx + 4f, y + 6f, x + bw - bx - 4f, 22f), all.Length == 1 ? Steps(all[0]) + " steps: play them, or drag through them" : "play one, or drag through it", small);
                return;
            }
            int last = Steps(Tl) - 1;
            if (GUI.Button(new Rect(x, y, 70f, 30f), tlPlay ? "pause" : "play"))
                Later(() => { if (!tlPlay && tlPos >= last) tlPos = 0f; tlPlay = !tlPlay; });
            if (GUI.Button(new Rect(x + 76f, y, 46f, 30f), "end")) Later(() => EndTimeline(true));
            float sx = x + 132f, sw = bw - 132f - 200f;
            float v = GUI.HorizontalSlider(new Rect(sx, y + 4f, sw, 20f), tlPos, 0f, last);
            if (Mathf.Abs(v - tlPos) > 1e-4f) Later(() => { tlPos = v; tlPlay = false; });
            int every = Mathf.Max(1, Mathf.CeilToInt(last / 12f));
            for (int s = 0; s <= last; s += every)
                GUI.Label(new Rect(sx + sw * s / last - 4f, y + 18f, 20f, 16f), s.ToString(), small);
            string where = StepName(Mathf.RoundToInt(tlPos));
            if (tlArrival != null) where += "\n" + Mathf.Max(0, tlArrived) + " of " + tlSorted.Length + " arrived";
            GUI.Label(new Rect(sx + sw + 12f, y - 2f, 188f, 36f), where, small);
        }
    }
}
