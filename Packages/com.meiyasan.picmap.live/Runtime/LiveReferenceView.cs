using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The reference the eye trusts, at the cursor: the pictures a source's `reference` stream gives a second each
    /// (a Q-transform, a video frame...), for the group shown, on the axis its manifest gives. It shows the traces'
    /// span with their margins, so stacked under them it lines up: the cursor stands where theirs does and the
    /// pictures, laid end to end, pass behind it. What the picture is, Picmap does not know: its label and axis
    /// come from the manifest.
    /// </summary>
    [Serializable]
    public class LiveReferenceView : LiveView
    {
        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        const int Kept = 400;          // (a second a lane: several instruments over a long span are many)

        [Tooltip("Every detector of the source, one under the other on the same time axis; off: the detector shown alone.")]
        public bool everyDetector;

        /// <summary>Detectors left out (shared with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<string> hide;
        [NonSerialized] Rect all;
        [NonSerialized] Dictionary<string, Texture2D> pictures;
        [NonSerialized] Queue<string> order;
        [NonSerialized] int clearedSeen;      // the screen's Cleared count the pictures were decoded under

        public override void Dispose()
        {
            if (pictures != null) foreach (Texture2D t in pictures.Values) Gone(t);
            pictures = null;
            order = null;
        }

        static void Gone(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
        }

        // a second's picture decoded once, the last few kept
        Texture2D Picture(string group, LiveSecond s)
        {
            if (pictures == null) { pictures = new Dictionary<string, Texture2D>(); order = new Queue<string>(); }
            string key = group + "@" + s.t0.ToString("R");
            if (pictures.TryGetValue(key, out Texture2D t) && t != null) return t;
            t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            if (!t.LoadImage(s.reference, false)) { Gone(t); return null; }
            pictures[key] = t;
            order.Enqueue(key);
            while (order.Count > Kept) { string old = order.Dequeue(); if (pictures.TryGetValue(old, out Texture2D o)) Gone(o); pictures.Remove(old); }
            return t;
        }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            all = area;
            // what was kept let go (deleted, the source begun again): its pictures too - a second at the same time
            // that comes again is another one
            if (live.Cleared != clearedSeen) { Dispose(); clearedSeen = live.Cleared; }
            // (no ground of its own: the panel's, the block's colour)
            var groups = new List<string>();
            if (everyDetector) foreach (string g in live.Detectors) if (hide == null || !hide.Contains(g)) groups.Add(g);
            if (groups.Count == 0) groups.Add(live.detector);
            // one plot for all: the lanes one on the other with nothing between, one time axis under the last
            Rect plot = new Rect(area.x + LiveTracesView.Left, area.y + 4f, area.width - LiveTracesView.Left - 8f, area.height - 4f - LiveTracesView.Under);
            double newest = live.store.Newest, at = double.IsNaN(live.Cursor) ? newest : live.Cursor;
            if (double.IsNaN(at)) { d.Text(new Rect(plot.x + 8f, plot.y + 8f, plot.width - 16f, 16f), "waiting for data", PicmapFont.Small, Dim); return; }
            live.Span(out double from, out double to);
            if (!(to > from)) { from = at - 0.5; to = at + 0.5; }
            float h = plot.height / groups.Count;
            for (int k = 0; k < groups.Count; k++)
            {
                string group = groups[k];
                Rect lane = new Rect(plot.x, plot.y + k * h, plot.width, h - (k < groups.Count - 1 ? 1f : 0f));
                string stream = live.Manifest.StreamOf("reference", group);
                int shown = 0;
                double t = from;
                // every second the span overlaps, its picture cut to the part inside
                for (int guard = 0; stream != null && t < to && guard < 80; guard++)
                {
                    LiveSecond sec = live.store.At(group, t);
                    if (sec == null || sec.t0 > t + 1e-6 || sec.t0 + 1.0 <= t) { t = Math.Floor(t) + 1.0; continue; }
                    double t1 = sec.t0 + 1.0, a = Math.Max(from, sec.t0), b = Math.Min(to, t1);
                    t = t1 + 1e-6;
                    Texture2D tex = sec.reference != null ? Picture(group, sec) : null;
                    if (tex == null || b <= a) continue;
                    float x0 = lane.x + (float)((a - from) / (to - from)) * lane.width, x1 = lane.x + (float)((b - from) / (to - from)) * lane.width;
                    d.Picture(new Rect(x0, lane.y, x1 - x0, lane.height), tex, new Rect((float)(a - sec.t0), 0f, (float)(b - a), 1f), false);
                    shown++;
                }
                if (stream != null) Axis(d, lane, live.Manifest.Axis(stream));
                // whose lane it is, in its corner; what it has not, in a word
                string named = live.DetectorName(group);
                float w = d.Size(named, PicmapFont.Title).x;
                d.Rect(new Rect(lane.x + 4f, lane.y + 3f, w + 10f, 19f), new Color(0f, 0f, 0f, 0.6f));
                d.Text(new Rect(lane.x + 9f, lane.y + 4f, w + 4f, 18f), named, PicmapFont.Title, group == live.detector ? Color.white : Ink);
                if (shown == 0) d.Text(new Rect(lane.x + w + 24f, lane.y + 6f, lane.width - w - 30f, 16f), stream == null ? "the source has no reference picture for it" : "none at this time", PicmapFont.Small, Dim);
            }
            LiveAxes.Time(d, plot, from, to, at);
            LiveAxes.CursorLine(d, plot, from, to, at, live.Following, newest);
        }

        // the wheel: paused, the span of time drawn in (or out) about the time under the pointer
        public override bool Scroll(PicmapLive live, Vector2 p, float rows)
        {
            Rect plot = new Rect(all.x + LiveTracesView.Left, all.y, all.width - LiveTracesView.Left - 8f, all.height);
            if (!plot.Contains(p)) return false;
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) return false;
            float at = Mathf.Clamp01((p.x - plot.x) / plot.width);
            live.ZoomSpan(start + at * (end - start), at, Mathf.Exp(Mathf.Clamp(rows, -4f, 4f) * 0.18f));
            return true;
        }

        // the manifest's axis: octaves when it is a log scale (1 Hz to fs/2 for a detector's whole band), else its ends
        static void Axis(PicmapDraw d, Rect plot, Dictionary<string, object> axis)
        {
            if (axis == null) return;
            double from = axis.Num("from", double.NaN), to = axis.Num("to", double.NaN);
            if (axis.Str("scale") == "log" && from > 0 && to > from) { LiveAxes.Frequency(d, plot, from, to); return; }
            string units = axis.Str("units");
            if (!double.IsNaN(to)) d.Text(new Rect(plot.x - 56f, plot.y, 50f, 14f), to.ToString("0.##") + (units.Length > 0 ? " " + units : ""), PicmapFont.SmallRight, LiveAxes.Ink);
            if (!double.IsNaN(from)) d.Text(new Rect(plot.x - 56f, plot.yMax - 13f, 50f, 14f), from.ToString("0.##"), PicmapFont.SmallRight, LiveAxes.Ink);
            string name = axis.Str("label");
            if (name.Length > 0) d.Text(new Rect(plot.x - 56f, plot.y + plot.height / 2f - 7f, 50f, 14f), name, PicmapFont.SmallRight, LiveAxes.Ink);
        }
    }
}
