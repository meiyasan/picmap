using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The traces: the detector's whitened strain (the true time series) and what each beta sees in it
    /// above the noise (R, G, B), then its wavelet picture, on one time axis, as the driver-action viewer shows
    /// its axes and its CWT. Overlaid (one lane, the same zero and scale, the strain under and R, G, B over it,
    /// all half transparent) or one lane each. Values in units of the noise, sigma; the picture on a log
    /// frequency axis, as one picture or one per beta; the cursor marked with its GPS; under the pointer, the
    /// time and the values there. Press: the cursor there; press a mark: that trigger; drag: back or forth.</summary>
    [Serializable]
    public class LiveTracesView : LiveView
    {
        public static readonly string[] Series = { "strain", "R β=3", "G β=30", "B β=300" };
        public static readonly Color[] SeriesColour = { new Color(0.92f, 0.93f, 0.96f), new Color(1f, 0.38f, 0.34f), new Color(0.35f, 0.92f, 0.45f), new Color(0.42f, 0.6f, 1f) };
        static readonly float[] Scale = { 10f, 6f, 6f, 6f };       // each one's half-height alone: fixed, never fitted to the panel
        const float Overlaid = 10f;                                // all of them together: one scale, the strain's
        public const float Left = 58f, Under = 34f;

        [Tooltip("Strain, R, G, B: each drawn or not.")]
        public bool[] shown = { true, true, true, true };
        [Tooltip("The wavelet picture under the series.")]
        public bool showCwt = true;
        [Tooltip("One lane per series rather than all in one.")]
        public bool separate;

        [NonSerialized] float[] lo = new float[0], hi = new float[0];
        [NonSerialized] bool[] has = new bool[0];
        [NonSerialized] LiveCwtPicture[] cwt;              // one, or one per beta
        static readonly bool[] AllOn = { true, true, true };
        static readonly float[] Unit = { 1f, 1f, 1f };
        [NonSerialized] Rect plot, picture;
        [NonSerialized] bool hasPicture, built;
        [NonSerialized] double dragFrom = double.NaN;
        [NonSerialized] float dragX;
        [NonSerialized] bool dragged;

        // a lane: the series it draws (drawn in this order: the strain last, on top), its scale; or the picture
        struct Lane { public Rect rect; public int[] series; public float scale; public bool picture; }

        public override void Dispose()
        {
            if (cwt != null) foreach (LiveCwtPicture c in cwt) c.Dispose();
            cwt = null;
        }

        /// <summary>The plot inside the panel: room on the left for the values, under it for the times.</summary>
        public static Rect PlotOf(Rect area) { return new Rect(area.x + Left, area.y + 4, area.width - Left - 8, area.height - Under - 6); }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            if (cwt == null) cwt = new[] { new LiveCwtPicture(), new LiveCwtPicture(), new LiveCwtPicture() };
            if (dragFrom == 0) dragFrom = double.NaN;
            plot = PlotOf(area);
            built = true;
            hasPicture = false;
            d.Rect(plot, Color.black);
            live.Span(out double start, out double end);
            if (live.source == PicmapLive.Source.Archive)
                d.Text(new Rect(plot.x + 8, plot.y + 20, plot.width - 16, 18), "An archive holds triggers and their pictures, no strain: the traces stay empty.", PicmapFont.Small, new Color(0.75f, 0.77f, 0.8f));
            if (double.IsNaN(end)) return;
            double span = end - start;
            Rect pl = plot;
            Func<double, float> X = t => pl.x + (float)((t - start) / span) * pl.width;

            // the lanes, top to bottom: the series (overlaid in one, or one each), then the picture, taller
            bool split = live.cwtSplit;
            live.Band(live.detector, out double fLo, out double fHi);          // the pictures' band: 1 Hz to fs/2
            List<Lane> lanes = Lanes(plot, split);
            if (lanes.Count == 0) return;
            int columns = Mathf.Max(8, (int)plot.width);
            if (lo == null || lo.Length != columns) { lo = new float[columns]; hi = new float[columns]; has = new bool[columns]; }
            var marks = new List<(LiveTrigger t, float x)>();
            foreach (LiveTrigger t in live.store.Between(start, end, live.detector)) marks.Add((t, X(t.gps)));

            // the picture first (a texture), then the series and marks as lines over everything
            foreach (Lane l in lanes)
            {
                if (!l.picture) continue;
                Rect[] planes = LiveCwtPicture.Planes(l.rect, split ? 3 : 1);
                for (int k = 0; k < planes.Length; k++)
                {
                    Texture2D pic = cwt[k].Build(live, live.detector, start, end, AllOn, Unit, out Rect uv, split ? k : -1);
                    d.Picture(planes[k], pic, uv, false);
                }
            }
            Shade(live, d, start, end, X);
            LiveAxes.Time(d, plot, start, end, double.IsNaN(live.Cursor) ? end : live.Cursor);
            d.BeginLines(plot);
            foreach (Lane l in lanes)
            {
                if (l.picture) continue;
                float y0 = l.rect.y - plot.y, mid = y0 + l.rect.height / 2f, half = l.rect.height / 2f - 2f;
                d.Line(0, y0, plot.width, y0, new Color(1, 1, 1, 0.14f));
                d.Line(0, mid, plot.width, mid, new Color(1, 1, 1, 0.08f));
                foreach (int k in l.series)
                {
                    live.store.Envelope(live.detector, k, start, end, lo, hi, has);
                    Color c = SeriesColour[k];
                    if (!separate) c.a = k == 0 ? 0.45f : 0.6f;          // overlaid: the strain under, the betas over it, all seen through
                    for (int x = 0; x < columns; x++)
                    {
                        if (!has[x]) continue;
                        float a = mid - Mathf.Clamp(hi[x] / l.scale, -1f, 1f) * half, b = mid - Mathf.Clamp(lo[x] / l.scale, -1f, 1f) * half;
                        d.Line(x + 0.5f, a, x + 0.5f, b + 1f, c);
                    }
                }
            }
            foreach (var m in marks)
            {
                Color c = live.ClassColour(m.t.cls);
                c.a = m.t.id == live.Selected ? 1f : 0.55f;
                d.Line(m.x - plot.x, 0, m.x - plot.x, plot.height, c);
            }
            d.EndLines();
            // each lane's axis and what it shows
            foreach (Lane l in lanes)
            {
                if (l.picture)
                {
                    if (!split)
                    {
                        LiveAxes.Frequency(d, l.rect, fLo, fHi);
                        d.Text(new Rect(l.rect.x + 4, l.rect.y + 2, 220, 16), "CWT  R β=3 · G β=30 · B β=300", PicmapFont.Small, new Color(0.8f, 0.8f, 0.85f));
                    }
                    else
                    {
                        Rect[] planes = LiveCwtPicture.Planes(l.rect, 3);
                        for (int k = 0; k < 3; k++) { LiveAxes.Frequency(d, planes[k], fLo, fHi); LiveCwtPicture.PlaneName(d, planes[k], k); }
                    }
                    continue;
                }
                LiveAxes.Values(d, l.rect, l.scale, "σ");
                float lx = l.rect.x + 4;
                for (int j = l.series.Length - 1; j >= 0; j--)
                {
                    int k = l.series[j];
                    string name = k == 0 ? "strain (whitened)" : Series[k] + (separate ? "  (above the noise)" : "");
                    float w = d.Size(name, PicmapFont.Small).x;
                    d.Text(new Rect(lx, l.rect.y + 2, w + 4, 16), name, PicmapFont.Small, SeriesColour[k]);
                    lx += w + 12;
                }
                if (!separate && l.series.Length > 1) d.Text(new Rect(lx, l.rect.y + 2, 260, 16), "R, G, B: what each beta sees above the noise", PicmapFont.Small, new Color(0.6f, 0.62f, 0.66f));
            }
            // each mark's name and confidence along the top, a row lower when the one before is in the way
            float[] rowEnd = { float.MinValue, float.MinValue, float.MinValue };
            foreach (var m in marks)
            {
                string text = m.t.cls.Replace('_', ' ') + " " + Mathf.RoundToInt((float)m.t.p * 100f) + "%" + (m.t.untrained ? " (new detector)" : "") + (m.t.novel ? " novel" : "");
                float w = d.Size(text, PicmapFont.Small).x;
                int r = 0;
                while (r < rowEnd.Length - 1 && rowEnd[r] > m.x) r++;
                rowEnd[r] = m.x + w + 6f;
                d.Text(new Rect(m.x + 3, plot.y + 17 + 14 * r, w + 4, 16), text, PicmapFont.Small, live.ClassColour(m.t.cls));
            }
            LiveAxes.CursorLine(d, plot, start, end, live.Cursor, live.Following, live.store.Newest);
            // under the pointer: the time, and the values there
            if (pointer.HasValue && plot.Contains(pointer.Value))
            {
                Vector2 mouse = pointer.Value;
                double t = start + (mouse.x - plot.x) / plot.width * span;
                string text = "GPS " + t.ToString("0.000") + "   (" + (t - (double.IsNaN(live.Cursor) ? end : live.Cursor)).ToString("+0.000;−0.000") + " s from the cursor)";
                foreach (Lane l in lanes)
                {
                    if (!l.rect.Contains(mouse)) continue;
                    if (!l.picture)
                    {
                        int col = Mathf.Clamp((int)(mouse.x - plot.x), 0, columns - 1);
                        for (int j = l.series.Length - 1; j >= 0; j--)
                        {
                            int k = l.series[j];
                            live.store.Envelope(live.detector, k, start, end, lo, hi, has);
                            text += "\n" + Series[k] + (has[col] ? ":  " + lo[col].ToString("0.00") + " to " + hi[col].ToString("0.00") + " σ" : ":  no data");
                        }
                    }
                    else
                    {
                        Rect at = l.rect;
                        foreach (Rect r in LiveCwtPicture.Planes(l.rect, split ? 3 : 1)) if (mouse.y >= r.y && mouse.y < r.yMax + 3f) at = r;
                        double f = LiveAxes.FrequencyAt(at, mouse.y, fLo, fHi);
                        text += "\n" + f.ToString(f >= 100 ? "0" : "0.0") + " Hz" + LiveAxes.SignificanceAt(live, at, t, mouse.y);
                    }
                }
                LiveAxes.Readout(d, plot, mouse, text);
            }
            // the RGB / R | G | B switch on the picture, over everything
            foreach (Lane l in lanes)
                if (l.picture) { picture = l.rect; hasPicture = true; LiveCwtPicture.Switch(d, l.rect, split); }
        }

        // where the source's flags (its state vector) say the data are bad: shaded over the whole plot, a red strip
        // along the top, and why at the foot of each stretch
        void Shade(PicmapLive live, PicmapDraw d, double start, double end, Func<double, float> X)
        {
            string stream = live.Manifest.StreamOf("flags", live.detector);
            if (stream == null) return;
            var bits = live.Manifest.Bits(stream);
            if (bits.Count == 0) return;
            Color veil = new Color(0.95f, 0.3f, 0.2f, 0.13f), strip = new Color(0.95f, 0.3f, 0.2f, 0.85f);
            double from = double.NaN;
            string why = "";
            void Close(double to)
            {
                float x0 = Mathf.Max(plot.x, X(from)), x1 = Mathf.Min(plot.xMax, X(to));
                if (x1 > x0)
                {
                    d.Rect(new Rect(x0, plot.y, x1 - x0, plot.height), veil);
                    d.Rect(new Rect(x0, plot.y, x1 - x0, 3f), strip);
                    if (x1 - x0 > 60f) d.Text(new Rect(x0 + 3f, plot.yMax - 17f, x1 - x0 - 6f, 14f), why, PicmapFont.Small, strip);   // at the foot: the lanes' names are at the top
                }
                from = double.NaN;
            }
            for (double s = Math.Floor(start); s < end; s += 1.0)
            {
                LiveSecond sec = live.store.At(live.detector, s + 0.5);
                if (sec == null || sec.flags == null) { if (!double.IsNaN(from)) Close(s); continue; }
                double dt = sec.flagsDt > 0 ? sec.flagsDt : 1.0 / sec.flags.Length;
                for (int k = 0; k < sec.flags.Length; k++)
                {
                    double t = sec.t0 + k * dt;
                    string bad = LiveManifest.Bad(sec.flags[k], bits);
                    if (bad.Length > 0 && double.IsNaN(from)) { from = t; why = bad; }
                    else if (bad.Length == 0 && !double.IsNaN(from)) Close(t);
                }
            }
            if (!double.IsNaN(from)) Close(end);
        }

        // the lanes, laid out in the plot top to bottom: the picture gets more room, more again as three planes
        List<Lane> Lanes(Rect plot, bool split)
        {
            var lanes = new List<Lane>();
            if (shown == null || shown.Length != Series.Length) shown = new[] { true, true, true, true };
            if (!separate) { var on = new List<int>(); foreach (int k in new[] { 0, 3, 2, 1 }) if (shown[k]) on.Add(k); if (on.Count > 0) lanes.Add(new Lane { series = on.ToArray(), scale = Overlaid }); }
            else for (int k = 0; k < Series.Length; k++) if (shown[k]) lanes.Add(new Lane { series = new[] { k }, scale = Scale[k] });
            if (showCwt) lanes.Add(new Lane { picture = true });
            float pictureWeight = split ? 3.3f : 2.2f;
            float weights = 0f;
            foreach (Lane l in lanes) weights += l.picture ? pictureWeight : separate ? 1f : 2f;
            float y = plot.y;
            for (int i = 0; i < lanes.Count; i++)
            {
                Lane l = lanes[i];
                float h = plot.height * (l.picture ? pictureWeight : separate ? 1f : 2f) / weights;
                l.rect = new Rect(plot.x, y, plot.width, h);
                lanes[i] = l;
                y += h;
            }
            return lanes;
        }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (!built) return false;
            if (dragFrom == 0) dragFrom = double.NaN;
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) return false;
            double span = end - start;
            if (kind == LivePointer.Down && button == 0 && hasPicture && LiveCwtPicture.SwitchPressed(live, picture, p)) return true;
            // press: paused at once; held there, the cursor runs back or forth - the further from the cursor, the
            // faster; let go without moving: the cursor glides to the time pressed (a mark: its trigger), which comes
            // to the middle; dragged: the traces follow the hand
            if (kind == LivePointer.Down && button == 0 && plot.Contains(p))
            {
                dragFrom = double.IsNaN(live.Cursor) ? end : live.Cursor;
                dragX = p.x;
                dragged = false;
                float cx = plot.x + (float)((dragFrom - start) / span) * plot.width;
                float off = (p.x - cx) / plot.width;                       // -1 .. 1: where the press is from the cursor
                live.Hold(Math.Sign(off) * Math.Max(0.5, Math.Abs(off) * 3.0 * span));
                return true;
            }
            if (kind == LivePointer.Drag && !double.IsNaN(dragFrom))
            {
                if (!dragged && Mathf.Abs(p.x - dragX) > 3f)
                {
                    dragged = true;
                    live.Release();
                    // from where the hold left the cursor, already this far along: no step when the drag starts
                    dragFrom = (double.IsNaN(live.Cursor) ? end : live.Cursor) + (p.x - dragX) / plot.width * span;
                }
                if (dragged) live.MoveTo(dragFrom - (p.x - dragX) / plot.width * span);
                return true;
            }
            if (kind == LivePointer.Up && !double.IsNaN(dragFrom))
            {
                bool ran = live.Release();
                if (!dragged && !ran)
                {
                    LiveTrigger hit = null;
                    foreach (LiveTrigger t in live.store.Between(start, end, live.detector))
                        if (Mathf.Abs(plot.x + (float)((t.gps - start) / span) * plot.width - p.x) < 5f) hit = t;
                    if (hit != null) { live.Select(hit.id); live.GlideTo(hit.gps); }
                    else live.GlideTo(start + (p.x - plot.x) / plot.width * span);
                }
                dragFrom = double.NaN;
                return true;
            }
            return false;
        }
    }
}
