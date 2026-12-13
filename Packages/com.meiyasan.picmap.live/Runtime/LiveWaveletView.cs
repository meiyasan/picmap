using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The wavelet picture of the detector shown (R, G, B = beta 3, 30, 300) over the traces' span, on
    /// fixed axes - logarithmic frequency, 1 Hz to 8 kHz; as one picture or one per beta; each colour on or off
    /// with its own gain; the detections' boxes ("class | p %") and the selected one's overlay (the producer's
    /// picture over it: a heat map, a contour). Or the selected
    /// trigger's four fixed views (0.5, 1, 2, 4 s, the whole band). Press a box: that trigger.</summary>
    [Serializable]
    public class LiveWaveletView : LiveView
    {
        public static readonly string[] Views = { "0.5", "1", "2", "4" };

        [Tooltip("R, G, B: each shown or not.")]
        public bool[] on = { true, true, true };
        [Tooltip("Each colour's gain.")]
        public float[] gain = { 1f, 1f, 1f };
        [Tooltip("The detections' boxes, labelled with their class and confidence.")]
        public bool boxes = true;
        [Tooltip("The selected trigger's overlay (the producer's picture over it: a heat map, a contour) over the second it is in.")]
        public bool overlay;
        [Tooltip("The overlay's opacity.")]
        [Range(0.1f, 1f)] public float overlayOpacity = 0.5f;
        [Tooltip("0: the live picture; 1: the selected trigger's four views.")]
        public int mode;

        [NonSerialized] LiveCwtPicture[] picture;          // one, or one per beta
        [NonSerialized] Rect plot;
        [NonSerialized] bool built;
        [NonSerialized] List<KeyValuePair<Rect, string>> boxesDrawn;      // where each box was drawn, for a press on it

        public override void Dispose()
        {
            if (picture != null) foreach (LiveCwtPicture p in picture) p.Dispose();
            picture = null;
        }

        /// <summary>The plot inside the panel: room on the left for the frequencies, under it for the times.</summary>
        public static Rect PlotOf(Rect area) { return new Rect(area.x + 58, area.y + 4, area.width - 66, area.height - 40); }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            if (picture == null) picture = new[] { new LiveCwtPicture(), new LiveCwtPicture(), new LiveCwtPicture() };
            if (on == null || on.Length != 3) on = new[] { true, true, true };
            if (gain == null || gain.Length != 3) gain = new[] { 1f, 1f, 1f };
            plot = PlotOf(area);
            built = true;
            Boxes().Clear();
            if (mode == 0) LiveView(live, d, pointer);
            else SelectedViews(live, d);
            // whose picture this is: the detector's name, at the top left over everything
            string who = live.DetectorName(live.detector);
            if (who.Length > 0)
            {
                float w = d.Size(who, PicmapFont.Title).x;
                d.Rect(new Rect(plot.x + 6f, plot.y + 5f, w + 12f, 20f), new Color(0f, 0f, 0f, 0.6f));
                d.Text(new Rect(plot.x + 12f, plot.y + 6f, w + 4f, 18f), who, PicmapFont.Title, Color.white);
            }
        }

        List<KeyValuePair<Rect, string>> Boxes() { return boxesDrawn ?? (boxesDrawn = new List<KeyValuePair<Rect, string>>()); }

        // the betas drawn: -1 for the one picture of them together, else each beta switched on (and shown by the
        // Betas table), a plane each
        int[] Shown(PicmapLive live)
        {
            if (!live.cwtSplit) return new[] { -1 };
            var ks = new List<int>();
            for (int k = 0; k < 3; k++) if (on[k] && live.ChannelShown(k)) ks.Add(k);
            return ks.ToArray();
        }

        // the betas switched on here that the Betas table shows
        bool[] OnShown(PicmapLive live)
        {
            var now = new bool[on.Length];
            for (int k = 0; k < on.Length; k++) now[k] = on[k] && live.ChannelShown(k);
            return now;
        }

        void LiveView(PicmapLive live, PicmapDraw d, Vector2? pointer)
        {
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) { LiveCwtPicture.Switch(d, plot, live.cwtSplit); return; }
            double span = end - start;
            int[] ks = Shown(live);
            bool[] lit = OnShown(live);
            Rect[] planes = LiveCwtPicture.Planes(plot, ks.Length);
            for (int i = 0; i < ks.Length; i++)
            {
                Texture2D pic = picture[i].Build(live, live.detector, start, end, lit, gain, out Rect uv, ks[i]);
                d.Picture(planes[i], pic, uv, false);
            }
            live.SourceBand(live.detector, out double lo, out double hi);            // the pictures' band: 1 Hz to fs/2
            for (int i = 0; i < ks.Length; i++) { LiveAxes.Frequency(d, planes[i], lo, hi); if (ks[i] >= 0) LiveCwtPicture.PlaneName(d, planes[i], LiveCwtPicture.PlaneNameOf(live, live.detector, ks[i]), LiveCwtPicture.HueOf(live, ks[i], 3)); }
            LiveAxes.Time(d, plot, start, end, double.IsNaN(live.Cursor) ? end : live.Cursor);
            Rect pl0 = plot;
            Func<double, float> X = t => pl0.x + (float)((t - start) / span) * pl0.width;
            // the selected trigger's overlay, over the second it is in, on each plane
            LiveTrigger sel = live.store.Trigger(live.Selected);
            if (overlay && sel != null && sel.ifo == live.detector)
            {
                Texture2D heat = live.pictures.Heat(live.KeyOf(sel.overlayUrl), out string state);
                double t0 = Math.Floor(sel.gps);
                foreach (Rect pl in planes)
                {
                    Rect r = Rect.MinMaxRect(Mathf.Max(plot.x, X(t0)), pl.y, Mathf.Min(plot.xMax, X(t0 + 1)), pl.yMax);
                    if (heat == null || r.width <= 0) continue;
                    float u0 = (r.x - X(t0)) / (X(t0 + 1) - X(t0)), u1 = (r.xMax - X(t0)) / (X(t0 + 1) - X(t0));
                    d.Picture(r, heat, new Rect(u0, 0, u1 - u0, 1), true, new Color(1, 1, 1, overlayOpacity));
                }
            }
            if (boxes)
            {
                // each detection's box, dashed, on every plane; labelled "class | p %" above it on the first
                Color gold = new Color(1f, 0.85f, 0.3f);
                foreach (LiveTrigger t in live.store.Between(start, end, live.detector))
                {
                    bool chosen = t.id == live.Selected;
                    for (int i = 0; i < planes.Length; i++)
                    {
                        Rect pl = planes[i];
                        Rect box = Rect.MinMaxRect(X(t.t0), LiveAxes.YOf(pl, t.fHi, lo, hi), Mathf.Max(X(t.t1), X(t.t0) + 6f), LiveAxes.YOf(pl, t.fLo, lo, hi));
                        box = Rect.MinMaxRect(box.xMin - 2, Mathf.Max(pl.y, box.yMin - 2), box.xMax + 2, Mathf.Min(pl.yMax, box.yMax + 2));
                        Boxes().Add(new KeyValuePair<Rect, string>(box, t.id));
                        Dashed(d, box, chosen ? Color.white : new Color(1f, 0.85f, 0.3f, live.Passes(t) ? 0.95f : 0.3f));
                        if (i != 0) continue;
                        string also = live.DetectorNames(live.store.Also(t));
                        string text = t.Label + " | " + (t.p * 100).ToString("0.0") + "%" + (also.Length > 0 ? "  also " + also : "");
                        Vector2 size = d.Size(text, PicmapFont.Bold);
                        Rect lr = new Rect(box.x, Mathf.Max(pl.y + 1, box.y - 17), size.x + 6, 16);       // kept inside the picture
                        d.Rect(lr, new Color(0, 0, 0, 0.75f));
                        d.Text(new Rect(lr.x + 3, lr.y, size.x + 4, 16), text, PicmapFont.Bold, chosen ? Color.white : gold);
                    }
                }
            }
            // the cursor, and under the pointer the time, the frequency and each beta's significance there
            LiveAxes.CursorLine(d, plot, start, end, live.Cursor, live.Following, live.store.Newest);
            if (pointer.HasValue && plot.Contains(pointer.Value))
            {
                Vector2 mouse = pointer.Value;
                Rect at = plot;
                foreach (Rect r in planes) if (mouse.y >= r.y && mouse.y < r.yMax + 3f) at = r;
                double t = start + (mouse.x - plot.x) / plot.width * (end - start), f = LiveAxes.FrequencyAt(at, mouse.y, lo, hi);
                string text = "GPS " + t.ToString("0.000") + "   (" + (t - (double.IsNaN(live.Cursor) ? end : live.Cursor)).ToString("+0.000;−0.000") + " s from the cursor)\n" + f.ToString(f >= 100 ? "0" : "0.0") + " Hz";
                LiveAxes.Readout(d, plot, mouse, text + LiveAxes.SignificanceAt(live, at, t, mouse.y));
            }
            LiveCwtPicture.Switch(d, plot, live.cwtSplit);
        }

        static void Dashed(PicmapDraw d, Rect r, Color c)
        {
            const float Dash = 5f, Gap = 3f;
            for (float x = r.x; x < r.xMax; x += Dash + Gap)
            {
                float l = Mathf.Min(Dash, r.xMax - x);
                d.Rect(new Rect(x, r.y, l, 1), c);
                d.Rect(new Rect(x, r.yMax - 1, l, 1), c);
            }
            for (float y = r.y; y < r.yMax; y += Dash + Gap)
            {
                float l = Mathf.Min(Dash, r.yMax - y);
                d.Rect(new Rect(r.x, y, 1, l), c);
                d.Rect(new Rect(r.xMax - 1, y, 1, l), c);
            }
        }

        // the selected trigger's four fixed windows, side by side, each the whole band on the same axis; split,
        // a row of them per beta
        void SelectedViews(PicmapLive live, PicmapDraw d)
        {
            LiveTrigger t = live.store.Trigger(live.Selected);
            if (t == null)
            {
                d.Text(new Rect(plot.x + 8, plot.y + 8, 400, 18), "Select a trigger: a box, a mark on the traces, a bar on the timeline.", PicmapFont.Small, PicmapDraw.Own);
                LiveCwtPicture.Switch(d, plot, live.cwtSplit);
                return;
            }
            int[] ks = Shown(live);
            int rows = Mathf.Max(1, ks.Length);
            float side = Mathf.Min((plot.width - 3 * 6f) / 4f, (plot.height - 36f - (rows - 1) * 6f) / rows);
            for (int j = 0; j < ks.Length; j++)
            {
                float y = plot.y + j * (side + 6f);
                live.SourceBand(live.detector, out double lo, out double hi);
                LiveAxes.Frequency(d, new Rect(plot.x, y, side, side), lo, hi);
                for (int k = 0; k < Views.Length; k++)
                {
                    Rect r = new Rect(plot.x + k * (side + 6f), y, side, side);
                    Texture2D v = live.pictures.Get(live.KeyOf((t.viewsUrl ?? "").Replace("{view}", Views[k])), out string state);
                    d.Rect(r, new Color(0.07f, 0.07f, 0.09f));
                    if (v != null)
                    {
                        // these are drawn as sent: one beta keeps its own channel; each colour on or off, a gain
                        // above 1 needs the live picture
                        int b = ks[j];
                        Color tint = b >= 0 ? new Color(b == 0 ? Mathf.Min(1f, gain[0]) : 0f, b == 1 ? Mathf.Min(1f, gain[1]) : 0f, b == 2 ? Mathf.Min(1f, gain[2]) : 0f, 1f)
                                            : new Color(on[0] ? Mathf.Min(1f, gain[0]) : 0f, on[1] ? Mathf.Min(1f, gain[1]) : 0f, on[2] ? Mathf.Min(1f, gain[2]) : 0f, 1f);
                        d.Picture(r, v, new Rect(0, 0, 1, 1), false, tint);
                    }
                    else d.Text(new Rect(r.x + 4, r.y + 4, r.width - 8, 18), state == "loading" ? "loading..." : state, PicmapFont.Small, PicmapDraw.Own);
                    if (k == 0 && ks[j] >= 0) LiveCwtPicture.PlaneName(d, r, LiveCwtPicture.PlaneNameOf(live, live.detector, ks[j]), LiveCwtPicture.HueOf(live, ks[j], 3));
                    if (j == ks.Length - 1) d.Text(new Rect(r.x, r.yMax + 2, side, 16), Views[k] + " s", PicmapFont.SmallCentre, PicmapDraw.Own);
                }
            }
            d.Text(new Rect(plot.x, plot.y + rows * (side + 6f) + 12, plot.width, 16), t.id + "  ·  " + t.cls.Replace('_', ' ') + " | " + (t.p * 100).ToString("0.0") + "%", PicmapFont.Small, PicmapDraw.Own);
            LiveCwtPicture.Switch(d, plot, live.cwtSplit);
        }

        // the wheel: paused, the span of time drawn in (or out) about the time under the pointer
        public override bool Scroll(PicmapLive live, Vector2 p, float rows)
        {
            if (!built || !plot.Contains(p)) return false;
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) return false;
            float at = Mathf.Clamp01((p.x - plot.x) / plot.width);
            live.ZoomSpan(start + at * (end - start), at, Mathf.Exp(Mathf.Clamp(rows, -4f, 4f) * 0.18f));
            return true;
        }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (!built || kind != LivePointer.Down || button != 0) return false;
            if (LiveCwtPicture.SwitchPressed(live, plot, p)) return true;
            if (mode != 0 || !boxes) return false;
            foreach (var b in Boxes())
                if (b.Key.Contains(p))
                {
                    // a box pressed: that detection selected everywhere, and the time brought to it (paused)
                    LiveTrigger t = live.store.Trigger(b.Value);
                    live.Select(b.Value);
                    if (t != null) live.GlideTo(t.gps);
                    return true;
                }
            return false;
        }
    }
}
