using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The time kept, in one strip: one lane per group (a detector), a mark per detection in its class's colour
    /// (taller for what is not the source's usual thing: a gravitational wave), the span the other panels show as
    /// a pale window, and the cursor. Press or drag: the cursor there (past the newest data: live again); press a
    /// mark: that detection, everywhere.
    /// </summary>
    [Serializable]
    public class LiveTimelineView : LiveView
    {
        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        const float Left = 58f, Right = 8f, Under = 16f;

        /// <summary>Groups left out (shared with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<string> hide;
        /// <summary>Whether a detection is among those the screen is restricted to (none given: all are); the
        /// others are drawn pale.</summary>
        [NonSerialized] public Func<LiveTrigger, bool> passes;

        [NonSerialized] Rect track;
        [NonSerialized] double from, to;
        [NonSerialized] bool built, dragging;
        /// <summary>Seconds veiled as not observing when last drawn, all lanes together (for tests).</summary>
        [NonSerialized] public double NotObserving;
        [NonSerialized] Rect backLive;                 // the "back to live" button, shown while a time is held

        /// <summary>The "back to live" button as last drawn (no width while the newest data is followed).</summary>
        public Rect BackLive { get { return backLive; } }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            // (no ground of its own: the panel's, the block's colour)
            track = new Rect(area.x + Left, area.y + 4f, area.width - Left - Right, area.height - Under - 6f);
            built = false;
            LiveStore s = live.store;
            // (from as far back as the cursor may go: the detections kept for the whole session go back further than the data)
            double oldest = s.Reach, newest = s.Newest;
            if (double.IsNaN(newest) || double.IsNaN(oldest) || !(newest > oldest) || track.width < 20f || track.height < 6f) return;
            // (its right end runs with the clock, its left end stays the time kept behind it: neither steps a second
            // at a time, which made everything in the strip jump)
            to = Math.Min(newest, live.SmoothNewest);
            // the time shown: all that is kept, or less when zoomed with the wheel (at least LeastSpan); zoomed,
            // its right end stays "now" while the cursor is in it, else it is brought round the cursor
            double all = Math.Max(1.0, Math.Min(Kept(live), to - oldest));
            double shown = double.IsNaN(zoomSpan) ? all : Math.Max(LeastSpan, Math.Min(all, zoomSpan));
            if (!double.IsNaN(live.Cursor) && live.Cursor < to - shown) to = Math.Min(to, live.Cursor + shown * 0.5);
            from = Math.Max(oldest, to - shown);
            if (!(to > from)) { from = oldest; to = newest; }
            built = true;
            Rect tr = track;
            double f0 = from, span = to - from;
            Func<double, float> X = t => tr.x + (float)((t - f0) / span) * tr.width;

            var groups = new List<string>();
            foreach (string g in live.Detectors) if (hide == null || !hide.Contains(g)) groups.Add(g);
            if (groups.Count == 0) groups.Add(live.detector);
            float laneH = track.height / groups.Count;

            // the span the other panels show
            live.Span(out double a, out double b);
            if (!double.IsNaN(b))
            {
                float x0 = Mathf.Max(track.x, X(a)), x1 = Mathf.Min(track.xMax, X(b));
                if (x1 > x0) d.Rect(new Rect(x0, track.y, Mathf.Max(2f, x1 - x0), track.height), new Color(1f, 1f, 1f, 0.10f));
            }
            // where a detector was not observing: a faint veil over its lane, orange while getting ready, red while down
            NotObserving = 0;
            for (int k = 0; k < groups.Count; k++)
            {
                string g = groups[k];
                if (live.StateMask(g) == 0) continue;
                double off = double.NaN;
                LiveState was = LiveState.Unknown;
                float ly = track.y + k * laneH;
                void Veil(double until)
                {
                    float x0 = Mathf.Max(track.x, X(off)), x1 = Mathf.Min(track.xMax, X(until));
                    if (x1 > x0 && (was == LiveState.Ready || was == LiveState.Down))
                    {
                        Color c = PicmapLive.StateColour(was); c.a = 0.24f;
                        d.Rect(new Rect(x0, ly, Mathf.Max(1f, x1 - x0), laneH), c);
                        NotObserving += until - off;
                    }
                    off = double.NaN;
                }
                for (double sec = Math.Floor(from); sec < to; sec += 1.0)
                {
                    LiveSecond ls = s.At(g, sec + 0.5);
                    if (ls == null || ls.flags == null) { if (!double.IsNaN(off)) Veil(sec); continue; }
                    int count = ls.FlagCount;
                    double dt = ls.flagsDt > 0 ? ls.flagsDt : 1.0 / Math.Max(1, count);
                    for (int i = 0; i < count; i++)
                    {
                        LiveState st = live.StateOf(g, ls.Flag(i));
                        if (double.IsNaN(off)) { off = ls.t0 + i * dt; was = st; }
                        else if (st != was) { Veil(ls.t0 + i * dt); off = ls.t0 + i * dt; was = st; }
                    }
                }
                if (!double.IsNaN(off)) Veil(to);
            }
            d.BeginLines(track);
            for (int k = 0; k < groups.Count; k++)
            {
                float y0 = k * laneH;
                if (k > 0) d.Line(0f, y0, track.width, y0, new Color(1f, 1f, 1f, 0.10f));
                foreach (LiveTrigger t in s.Between(from, to, groups[k]))
                {
                    Color c = live.ColourOf(t);
                    bool special = !string.IsNullOrEmpty(t.kind);
                    bool on = passes == null || passes(t);
                    c.a = t.id == live.Selected ? 1f : on ? 0.85f : 0.18f;
                    float x = X(t.gps) - track.x;
                    // the usual thing: the lane's lower two thirds; anything else: its whole height
                    float top = special ? y0 + 1f : y0 + laneH * 0.34f;
                    if (t.Preliminary) { LiveTracesView.Dashed(d, x, top, y0 + laneH - 1f, c); continue; }     // (it may still change)
                    d.Line(x, top, x, y0 + laneH - 1f, c);
                    if (special || t.id == live.Selected) d.Line(x + 1f, top, x + 1f, y0 + laneH - 1f, c);
                }
            }
            d.EndLines();
            for (int k = 0; k < groups.Count; k++)
                d.Text(new Rect(area.x + 4f, track.y + k * laneH + laneH * 0.5f - 8f, Left - 10f, 16f), live.DetectorName(groups[k]), PicmapFont.Small, groups[k] == live.detector ? Ink : Dim);
            // the cursor, and the ends in words
            if (!double.IsNaN(live.Cursor))
            {
                float cx = Mathf.Clamp(X(live.Cursor), track.x, track.xMax - 1f);
                d.Rect(new Rect(cx, track.y, 2f, track.height), LiveAxes.Cursor);
            }
            double kept = to - from;
            d.Text(new Rect(track.x, track.yMax + 1f, 160f, 14f), kept >= 90 ? "-" + (kept / 60.0).ToString("0") + " min" : "-" + kept.ToString("0") + " s", PicmapFont.Small, Dim);
            // following: "now"; held at a time: a button back to the newest data, saying how far behind it is
            backLive = default(Rect);
            if (live.Following || double.IsNaN(live.Cursor)) d.Text(new Rect(track.xMax - 160f, track.yMax + 1f, 160f, 14f), "now", PicmapFont.SmallTopRight, Dim);
            else
            {
                double behind = Math.Max(0.0, to - live.Cursor);
                string back = (behind >= 90 ? (behind / 60.0).ToString("0.0") + " min" : behind.ToString("0") + " s") + " behind  ·  back to live";
                float bw = d.Size(back, PicmapFont.Small).x + 12f;
                backLive = new Rect(track.xMax - bw, track.yMax + 1f, bw, 15f);
                d.Rect(backLive, LiveAxes.Cursor);
                d.Text(new Rect(backLive.x + 6f, backLive.y, bw - 6f, 14f), back, PicmapFont.Small, Color.black);
            }
            // under the pointer: how long ago, and the detection there (its name, detector and confidence)
            if (pointer.HasValue && track.Contains(pointer.Value))
            {
                LiveTrigger under = MarkAt(live, pointer.Value);
                if (under != null)
                {
                    string also = live.store.Also(under);
                    string say = under.Label + "  ·  " + live.DetectorNames(under.ifo) + (also.Length > 0 ? " + " + live.DetectorNames(also) : "") + "  ·  " + Mathf.RoundToInt((float)under.p * 100f) + " %  ·  " + under.GravitySpyId;
                    float sw = d.Size(say, PicmapFont.Small).x + 12f;
                    float sx = Mathf.Clamp(pointer.Value.x - sw * 0.5f, track.x, track.xMax - sw);
                    Rect tag = new Rect(sx, Mathf.Max(area.y, track.y - 1f), sw, 16f);
                    d.Rect(tag, new Color(0.05f, 0.06f, 0.08f, 0.92f));
                    d.Rect(new Rect(tag.x, tag.yMax - 2f, tag.width, 2f), live.ClassColour(under.cls));
                    d.Text(new Rect(tag.x + 6f, tag.y, sw - 6f, 14f), say, PicmapFont.Small, Ink);
                    Hovered = under.id;
                }
                else Hovered = null;
                double t = from + (pointer.Value.x - track.x) / track.width * span;
                d.Rect(new Rect(pointer.Value.x, track.y, 1f, track.height), new Color(1f, 1f, 1f, 0.35f));
                string ago = (to - t) >= 90 ? ((to - t) / 60.0).ToString("0.0") + " min ago" : (to - t).ToString("0") + " s ago";
                float w = d.Size(ago, PicmapFont.Small).x;
                d.Text(new Rect(Mathf.Clamp(pointer.Value.x - w * 0.5f, track.x + 170f, track.xMax - Mathf.Max(170f, backLive.width + 8f) - w), track.yMax + 1f, w + 4f, 14f), ago, PicmapFont.Small, Ink);
            }
        }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (!built || button != 0) return false;
            if (kind == LivePointer.Down)
            {
                if (backLive.width > 0f && backLive.Contains(p)) { live.Follow(); return true; }
                if (!track.Contains(p)) return false;
                // the right end is "now": live again, whatever mark stands there
                if (p.x >= track.xMax - 6f) { live.Follow(); return true; }
                // A press takes the window: held and moved, the window follows the pointer. A mark is chosen by a
                // click on it (pressed and let go without moving): with marks all along the strip, a press was
                // nearly always on one, and the window could not be dragged.
                dragging = true; pressedAt = p; moved = false;
                Go(live, p);
                return true;
            }
            if (kind == LivePointer.Drag && dragging)
            {
                if (Mathf.Abs(p.x - pressedAt.x) > 3f) moved = true;
                Go(live, p);
                return true;
            }
            if (kind == LivePointer.Up && dragging)
            {
                dragging = false;
                if (!moved)
                {
                    // a click: the mark under the pointer, if there is one, is the detection chosen
                    LiveTrigger hit = MarkAt(live, pressedAt);
                    if (hit != null) { live.Select(hit.id); live.GlideTo(hit.gps); }
                }
                return true;
            }
            return false;
        }

        // the time shown when zoomed with the wheel (NaN: all that is kept), and the least it may come to
        [NonSerialized] double zoomSpan = double.NaN;
        const double LeastSpan = 30.0;
        /// <summary>The detection under the pointer when last drawn (for tests), null for none.</summary>
        [NonSerialized] public string Hovered;
        /// <summary>The time the strip shows when last drawn (seconds).</summary>
        public double Shown { get { return to - from; } }

        // the mark nearest the pointer, within 4 pixels, of a lane shown
        LiveTrigger MarkAt(PicmapLive live, Vector2 p)
        {
            double span = to - from;
            if (!(span > 0)) return null;
            LiveTrigger hit = null; float best = 4f;
            foreach (LiveTrigger t in live.store.Between(from, to))
            {
                if (live.Hides(t.ifo, hide)) continue;
                float dx = Mathf.Abs(track.x + (float)((t.gps - from) / span) * track.width - p.x);
                if (dx <= best) { best = dx; hit = t; }
            }
            return hit;
        }

        // The wheel (sideways, or up and down): the time shown compressed or dilated about the pointer, from all
        // that is kept down to LeastSpan; out to all of it again, it follows what is kept.
        public override bool ScrollXY(PicmapLive live, Vector2 p, Vector2 rows)
        {
            if (!built || !track.Contains(p)) return false;
            float r = Mathf.Abs(rows.x) > Mathf.Abs(rows.y) ? rows.x : rows.y;
            if (r == 0f) return false;
            double all = Math.Max(1.0, Math.Min(Kept(live), to - live.store.Reach));
            double now = double.IsNaN(zoomSpan) ? to - from : zoomSpan;
            double next = now * Math.Exp(Mathf.Clamp(r, -4f, 4f) * 0.18);
            zoomSpan = next >= all * 0.98 ? double.NaN : Math.Max(LeastSpan, next);
            return true;
        }

        // the longest span the strip shows: the time kept, or the whole session when the detections are kept for it
        static double Kept(PicmapLive live) { return live.keepWholeSession ? double.PositiveInfinity : live.keptMinutes * 60.0; }

        [NonSerialized] Vector2 pressedAt;
        [NonSerialized] bool moved;

        void Go(PicmapLive live, Vector2 p)
        {
            double t = from + Mathf.Clamp01((p.x - track.x) / track.width) * (to - from);
            // at the right end: live again
            if (p.x >= track.xMax - 3f) live.Follow(); else live.MoveTo(t);
        }
    }
}
