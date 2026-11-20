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
        const int Kept = 40;

        [Tooltip("Every detector of the source, one under the other on the same time axis; off: the detector shown alone.")]
        public bool everyDetector;

        /// <summary>Detectors left out (shared with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<string> hide;
        [NonSerialized] Rect all;
        [NonSerialized] Dictionary<string, Texture2D> pictures;
        [NonSerialized] Queue<string> order;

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
            var groups = new List<string>();
            if (everyDetector) foreach (string g in live.Detectors) if (hide == null || !hide.Contains(g)) groups.Add(g);
            if (groups.Count == 0) groups.Add(live.detector);
            float h = area.height / groups.Count;
            for (int k = 0; k < groups.Count; k++) BuildOne(live, d, new Rect(area.x, area.y + k * h, area.width, h), groups[k]);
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

        void BuildOne(PicmapLive live, PicmapDraw d, Rect area, string group)
        {
            d.Rect(area, Ground);
            string stream = live.Manifest.StreamOf("reference", group);
            Rect plot = new Rect(area.x + LiveTracesView.Left, area.y + 24f, area.width - LiveTracesView.Left - 8f, area.height - 24f - LiveTracesView.Under);
            string label = stream != null ? live.Manifest.Label(stream, "reference") : "reference";
            if (stream == null)
            {
                d.Text(new Rect(area.x + 10f, area.y + 4f, area.width - 20f, 18f), label + "  ·  " + group, PicmapFont.Bold, Ink);
                d.Text(new Rect(area.x + 10f, area.y + 26f, area.width - 20f, 16f), "The source declares no reference for " + group + ".", PicmapFont.Small, Dim);
                return;
            }
            double newest = live.store.Newest, at = double.IsNaN(live.Cursor) ? newest : live.Cursor;
            if (double.IsNaN(at))
            {
                d.Text(new Rect(area.x + 10f, area.y + 4f, area.width - 20f, 18f), label + "  ·  " + group, PicmapFont.Bold, Ink);
                d.Text(new Rect(area.x + 10f, area.y + 26f, area.width - 20f, 16f), "none near the cursor yet", PicmapFont.Small, Dim);
                return;
            }
            live.Span(out double from, out double to);
            if (!(to > from)) { from = at - 0.5; to = at + 0.5; }
            d.Rect(plot, Color.black);
            // every second the window overlaps, its picture cut to the part inside
            int shown = 0;
            double t = from;
            for (int guard = 0; t < to && guard < 80; guard++)
            {
                LiveSecond sec = live.store.At(group, t);
                if (sec == null || sec.t0 > t + 1e-6 || sec.t0 + 1.0 <= t) { t = Math.Floor(t) + 1.0; continue; }
                double t1 = sec.t0 + 1.0, a = Math.Max(from, sec.t0), b = Math.Min(to, t1);
                t = t1 + 1e-6;
                Texture2D tex = sec.reference != null ? Picture(group, sec) : null;
                if (tex == null || b <= a) continue;
                float x0 = plot.x + (float)((a - from) / (to - from)) * plot.width, x1 = plot.x + (float)((b - from) / (to - from)) * plot.width;
                d.Picture(new Rect(x0, plot.y, x1 - x0, plot.height), tex, new Rect((float)(a - sec.t0), 0f, (float)(b - a), 1f), false);
                shown++;
            }
            string when = "GPS " + at.ToString("0.00") + (live.Following ? "" : "  ·  " + (at - newest).ToString("0.0") + " s");
            d.Text(new Rect(area.x + 10f, area.y + 4f, area.width - 20f, 18f), label + "  ·  " + group + "  ·  " + when, PicmapFont.Bold, Ink);
            if (shown == 0) d.Text(new Rect(plot.x + 8f, plot.y + 8f, plot.width - 16f, 16f), "none near the cursor yet", PicmapFont.Small, Dim);
            Axis(d, plot, live.Manifest.Axis(stream));
            LiveAxes.Time(d, plot, from, to, at);
            LiveAxes.CursorLine(d, plot, from, to, at, live.Following, newest);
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
