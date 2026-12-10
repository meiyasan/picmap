using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The spectra the source sends (its `spectrum` streams: a detector's noise spectrum, say), one curve a group on
    /// the same axes, as they were at the cursor: the stream's own axis across (log or linear), the values on a
    /// log scale up, in decades. Under the pointer: the frequency there and each curve's value.
    /// </summary>
    [Serializable]
    public class LiveSpectrumView : LiveView
    {
        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        const float Left = 66f, Top = 30f, Right = 14f, Under = 36f;

        /// <summary>Groups left out (shared with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<string> hide;
        /// <summary>How many curves were last drawn, and the decades the value axis ran over (for tests).</summary>
        [NonSerialized] public int Curves;
        [NonSerialized] public double Lowest, Highest;

        static string Hz(double f) { return f >= 1000 ? (f / 1000).ToString("0.#") + " k" : f.ToString(f >= 10 ? "0" : "0.#"); }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            Curves = 0;
            // (no ground of its own: the panel's, the block's colour)
            Rect plot = new Rect(area.x + Left, area.y + Top, area.width - Left - Right, area.height - Top - Under);
            if (plot.width < 40f || plot.height < 40f) return;
            // the groups that send a spectrum, and theirs at the cursor
            double t = double.IsNaN(live.Cursor) ? live.store.Newest : live.Cursor;
            var names = new List<string>();
            var curves = new List<float[]>();
            var hues = new List<Color>();
            string stream = null;
            double newest = double.NaN;
            int count = live.Detectors.Count;
            for (int k = 0; k < count; k++)
            {
                string g = live.Detectors[k];
                string s = live.Manifest.StreamOf("spectrum", g);
                if (s == null) continue;
                if (stream == null) stream = s;
                if (hide != null && hide.Contains(g)) continue;
                double when = double.NaN;
                float[] v = double.IsNaN(t) ? null : live.store.SpectrumAt(g, t, out when);
                if (v == null || v.Length < 2) continue;
                names.Add(g); curves.Add(v); hues.Add(LiveCwtPicture.Hue(k, count));
                if (double.IsNaN(newest) || when > newest) newest = when;
            }
            if (stream == null)
            {
                d.Text(new Rect(plot.x + 10, plot.y + 10, plot.width - 20, 18), "The source sends no spectrum.", PicmapFont.Small, Dim);
                return;
            }
            string units = live.Manifest.Units(stream);
            string title = live.Manifest.Label(stream, "spectrum") + (units.Length > 0 ? "  (" + units + ")" : "");
            if (!double.IsNaN(newest)) title += "   ·   as of " + Math.Max(0.0, t - newest).ToString("0") + " s before the cursor";
            d.Text(new Rect(area.x + 8, area.y + 6, area.width - 16, 18), title, PicmapFont.Bold, Ink);
            if (curves.Count == 0)
            {
                d.Text(new Rect(plot.x + 10, plot.y + 10, plot.width - 20, 18), "No spectrum yet for this time.", PicmapFont.Small, Dim);
                return;
            }
            // across: the stream's axis; up: the values' decades
            Dictionary<string, object> axis = live.Manifest.Axis(stream);
            double f0 = axis != null ? axis.Num("from", 1) : 1, f1 = axis != null ? axis.Num("to", 2) : 2;
            bool log = axis != null && axis.Str("scale") == "log" && f0 > 0 && f1 > f0;
            if (!(f1 > f0)) { f0 = 0; f1 = 1; }
            Func<double, double> FAt = u => log ? f0 * Math.Pow(f1 / f0, u) : f0 + (f1 - f0) * u;
            Func<double, double> UOf = f => log ? Math.Log(f / f0) / Math.Log(f1 / f0) : (f - f0) / (f1 - f0);
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (float[] v in curves) foreach (float x in v) if (!float.IsInfinity(x) && !float.IsNaN(x)) { if (x < lo) lo = x; if (x > hi) hi = x; }
            if (lo > hi) { lo = -1; hi = 0; }
            lo = Math.Floor(lo); hi = Math.Ceiling(hi);
            if (hi - lo < 1) hi = lo + 1;
            Lowest = lo; Highest = hi;
            Func<double, float> Y = l => plot.y + (float)((hi - l) / (hi - lo)) * plot.height;
            // the value axis: a line a decade
            int every = Math.Max(1, (int)Math.Ceiling((hi - lo) / Math.Max(1.0, plot.height / 28.0)));
            for (double l = lo; l <= hi; l += 1)
            {
                float y = Y(l);
                d.Rect(new Rect(plot.x, y, plot.width, 1), new Color(1, 1, 1, 0.08f));
                if (((int)(l - lo)) % every == 0) d.Text(new Rect(plot.x - 62, y - 7, 56, 14), "1e" + l.ToString("0"), PicmapFont.SmallRight, Dim);
            }
            // the frequency axis: a line a decade on a log axis, five steps on a linear one
            if (log)
                for (double k = Math.Ceiling(Math.Log10(f0)); Math.Pow(10, k) <= f1 * 1.0001; k += 1)
                {
                    double f = Math.Pow(10, k);
                    float x = plot.x + (float)UOf(f) * plot.width;
                    d.Rect(new Rect(x, plot.y, 1, plot.height), new Color(1, 1, 1, 0.08f));
                    d.Text(new Rect(x - 30, plot.yMax + 3, 60, 14), Hz(f), PicmapFont.SmallCentre, Dim);
                }
            else
                for (int k = 0; k <= 5; k++)
                {
                    double f = f0 + (f1 - f0) * k / 5.0;
                    float x = plot.x + plot.width * k / 5f;
                    d.Rect(new Rect(x, plot.y, 1, plot.height), new Color(1, 1, 1, 0.08f));
                    d.Text(new Rect(x - 30, plot.yMax + 3, 60, 14), Hz(f), PicmapFont.SmallCentre, Dim);
                }
            string across = axis != null ? axis.Str("label", "") : "";
            string acrossUnits = axis != null ? axis.Str("units", "") : "";
            d.Text(new Rect(plot.x, plot.yMax + 18, plot.width, 14), across + (acrossUnits.Length > 0 ? " (" + acrossUnits + ")" : ""), PicmapFont.SmallCentre, Dim);
            // the curves: the detector shown last, over the others
            d.BeginLines(plot);
            for (int pass = 0; pass < 2; pass++)
                for (int c = 0; c < curves.Count; c++)
                {
                    bool shown = names[c] == live.detector;
                    if (shown != (pass == 1)) continue;
                    float[] v = curves[c];
                    Color col = hues[c];
                    col.a = shown ? 1f : 0.8f;
                    float px = 0, py = 0;
                    bool had = false;
                    for (int i = 0; i < v.Length; i++)
                    {
                        if (float.IsInfinity(v[i]) || float.IsNaN(v[i])) { had = false; continue; }
                        float x = plot.width * i / (v.Length - 1), y = Y(v[i]) - plot.y;
                        if (had) { d.Line(px, py, x, y, col); if (shown) d.Line(px, py + 1f, x, y + 1f, col); }
                        px = x; py = y; had = true;
                    }
                    Curves++;
                }
            d.EndLines();
            // whose curve is whose, at the top right
            float lx = plot.xMax - 8f;
            for (int c = curves.Count - 1; c >= 0; c--)
            {
                string named = live.DetectorName(names[c]);
                float w = d.Size(named, PicmapFont.Bold).x;
                lx -= w + 22f;
                d.Rect(new Rect(lx, plot.y + 12f, 12f, 3f), hues[c]);
                d.Text(new Rect(lx + 16f, plot.y + 5f, w + 4f, 16f), named, PicmapFont.Bold, names[c] == live.detector ? Color.white : Ink);
            }
            // under the pointer: the frequency there and each curve's value
            if (pointer.HasValue && plot.Contains(pointer.Value))
            {
                double u = (pointer.Value.x - plot.x) / plot.width;
                d.Rect(new Rect(pointer.Value.x, plot.y, 1f, plot.height), new Color(1f, 1f, 1f, 0.35f));
                string text = Hz(FAt(u)) + (acrossUnits.Length > 0 ? " " + acrossUnits : "");
                for (int c = 0; c < curves.Count; c++)
                {
                    float[] v = curves[c];
                    float x = v[Mathf.Clamp(Mathf.RoundToInt((float)u * (v.Length - 1)), 0, v.Length - 1)];
                    text += "\n" + live.DetectorName(names[c]) + "  " + (float.IsInfinity(x) || float.IsNaN(x) ? "-" : Math.Pow(10.0, x).ToString("0.00e0"));
                }
                LiveAxes.Readout(d, plot, pointer.Value, text);
            }
        }
    }
}
