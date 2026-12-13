using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The wavelet picture of one detector over a span of time, built from the 1 s tiles kept: built
    /// again only when what it shows changed. Frequency on a log axis, 1 Hz at the bottom to 8192 Hz at the top.
    /// R, G, B together, or one beta alone in its own colour.</summary>
    public class LiveCwtPicture : IDisposable
    {
        public const int PerSecond = 128, Rows = 256;
        /// <summary>The most columns a picture holds: about as many as a wide plot has pixels (more would be drawn
        /// for nothing: at 32 s and 128 a second, four times as many, a zoom took over a second a frame).</summary>
        public const int Columns = 1024;
        Texture2D tex;
        Color32[] pix;
        string built = "";

        /// <summary>The picture over whole seconds up to the last one start..end reaches, and `uv`, the part of it
        /// start..end covers: as the view glides, the same picture slides. Columns a second are a power of two, as
        /// many as `Columns` allows for the seconds shown, and the picture holds as many seconds as fit at that rate:
        /// a zoom within twice or half the span keeps it, drawing only the seconds that come into view. Built a
        /// second at a time: when the span moves its columns are moved along, and only a second that came into view,
        /// or got its tile, is drawn again - drawing the whole picture at every new second took up to 0.8 s a frame
        /// for five detectors. `only`: one plane alone, or -1 for all.</summary>
        public Texture2D Build(PicmapLive live, string ifo, double start, double end, bool[] on, float[] gain, out Rect uv, int only = -1)
        {
            double v0 = Math.Floor(start), v1 = Math.Max(v0 + 1, Math.Ceiling(end));
            int shown = Math.Max(1, (int)Math.Round(v1 - v0));
            int cps = PerSecond;
            while (cps > 2 && shown * cps > Columns) cps /= 2;
            int secs = Math.Max(shown, Columns / cps);
            double s0 = v1 - secs;
            uv = new Rect((float)((start - s0) / secs), 0f, (float)((end - start) / secs), 1f);
            int w = secs * cps, h = Rows;
            float all = Mathf.Max(0.05f, live.pictureGain);
            // the planes' colours: the Betas table's when it changes some (null: each plane's own, Hue)
            Color[] hues = null;
            if (live.ChannelColoursChanged)
            {
                int planes = live.store.Planes(ifo);
                hues = new Color[planes];
                for (int k = 0; k < planes; k++) hues[k] = HueOf(live, k, planes);
            }
            string look = ifo + "/" + (on != null ? string.Join(",", on) : "") + "/" + (gain != null ? string.Join(",", gain) : "") + "/" + only + "/" + all.ToString("0.00") + "/" + cps + "/" + live.TablesVersion;
            bool full = tex == null || tex.width != w || look != built || drawn == null || drawn.Length != secs;
            bool moved = false;
            if (!full && s0 != builtFrom)
            {
                // the span moved: its columns moved along, the seconds that came in left to draw
                int shift = (int)Math.Round(s0 - builtFrom);
                if (Math.Abs(shift) >= secs) full = true;
                else
                {
                    int move = shift * cps;
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * w;
                        if (move > 0) Array.Copy(pix, row + move, pix, row, w - move);
                        else Array.Copy(pix, row, pix, row - move, w + move);
                    }
                    var was = (object[])drawn.Clone();
                    for (int i = 0; i < secs; i++) { int k = i + shift; drawn[i] = k >= 0 && k < secs ? was[k] : Unset; }
                    moved = true;
                }
            }
            if (full)
            {
                if (tex == null || tex.width != w)
                {
                    Gone(tex);
                    tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                    pix = new Color32[w * h];
                }
                drawn = new object[secs];
                for (int i = 0; i < secs; i++) drawn[i] = Unset;
                built = look;
            }
            builtFrom = s0;
            factorsOf = -1;                                    // the planes' colours and gains worked out again, once
            bool any = false;
            // the seconds in view (and the one before, which the picture's edge is smoothed with); the others wait
            // until they come into view
            for (int i = Math.Max(0, secs - shown - 1); i < secs; i++)
            {
                LiveSecond sec = live.store.At(ifo, s0 + i + 0.5);
                object stamp = sec != null && sec.cwt != null ? (object)sec.cwt : None;
                if (ReferenceEquals(drawn[i], stamp)) continue;
                drawn[i] = stamp;
                any = true;
                for (int j = 0; j < cps; j++) Column(i * cps + j, w, h, sec, s0 + i + (j + 0.5) / cps, on, gain, only, all, hues);
            }
            Drawn = any ? Drawn + 1 : Drawn;
            // sent to the texture when a second was drawn, and when the columns moved along even with none to draw
            // (a zoom in that moves the span back: kept in the picture, they were shown where they were before)
            if (any || moved) { tex.SetPixels32(pix); tex.Apply(false); }
            return tex;
        }

        static readonly object Unset = new object(), None = new object();
        object[] drawn;
        double builtFrom = double.NaN;
        /// <summary>How many times the texture was drawn again (for tests).</summary>
        public int Drawn { get; private set; }

        // each plane's colour times its gain (0 when it is off), for the planes of a tile of `factorsOf` planes;
        // the plane shown alone (-1: all added), its colour and its gain
        int factorsOf = -1, alone;
        float[] fr = new float[0], fg = new float[0], fb = new float[0];
        Color aloneHue;
        float aloneGain;

        void Factors(int n, bool[] on, float[] gain, int only, float all, Color[] hues)
        {
            if (n == factorsOf) return;
            factorsOf = n;
            if (fr.Length < n) { fr = new float[n]; fg = new float[n]; fb = new float[n]; }
            // (one plane alone switched on among those superimposed: drawn as a plane shown apart is, not at a
            // sixth of the brightness)
            alone = only;
            int lit = 0, which = -1;
            for (int k = 0; k < n; k++)
            {
                bool isOn = On(on, k);
                if (isOn) { lit++; which = k; }
                Color c = HueAt(hues, k, n);
                float f = isOn ? Gain(gain, k) * all : 0f;
                fr[k] = f * c.r; fg[k] = f * c.g; fb[k] = f * c.b;
            }
            if (alone < 0 && on != null && lit == 1) alone = which;
            if (alone >= 0) { aloneHue = HueAt(hues, alone, n); aloneGain = Gain(gain, alone) * all / 255f; }
        }

        // one column of the picture: the tile's column at time t, its rows to the picture's
        void Column(int x, int w, int h, LiveSecond sec, double t, bool[] on, float[] gain, int only, float all, Color[] hues)
        {
            Color32 none = new Color32(18, 18, 22, 255);
            if (sec == null || sec.cwt == null) { for (int y = 0; y < h; y++) pix[y * w + x] = none; return; }
            int col = Mathf.Clamp((int)((t - sec.t0) * sec.cols), 0, sec.cols - 1);
            int n = sec.planes;
            Factors(n, on, gain, only, all, hues);
            int one = alone;
            bool plain = one < 0 && n == 3 && Mathf.Approximately(all, 1f) && hues == null;
            byte[] cwt = sec.cwt;
            for (int y = 0; y < h; y++)
            {
                int row = Mathf.Clamp((int)((h - 1 - y) / (float)h * sec.rows), 0, sec.rows - 1);      // texture rows go up; row 0 is the top
                int at = (row * sec.cols + col) * n;
                if (one >= 0)
                {
                    // one plane alone: black, through its own colour, to white at the strongest
                    float v = one < n ? Mathf.Min(1f, cwt[at + one] * aloneGain) : 0f;
                    Color c = aloneHue * Mathf.Min(1f, v * 1.4f);
                    c = Color.Lerp(c, Color.white, Mathf.Clamp01((v - 0.7f) / 0.3f) * 0.7f);
                    pix[y * w + x] = new Color32((byte)(c.r * 255f), (byte)(c.g * 255f), (byte)(c.b * 255f), 255);
                }
                else if (plain)
                    pix[y * w + x] = new Color32(Ch(cwt[at], on, gain, 0), Ch(cwt[at + 1], on, gain, 1), Ch(cwt[at + 2], on, gain, 2), 255);
                else
                {
                    // superimposed: every plane switched on added in its own colour
                    float r = 0f, g = 0f, b = 0f;
                    for (int k = 0; k < n; k++)
                    {
                        byte v = cwt[at + k];
                        r += v * fr[k]; g += v * fg[k]; b += v * fb[k];
                    }
                    pix[y * w + x] = new Color32((byte)Mathf.Min(255f, r), (byte)Mathf.Min(255f, g), (byte)Mathf.Min(255f, b), 255);
                }
            }
        }

        // one beta alone: black, through its own colour, to white at the strongest
        public static readonly Color[] Hues = { new Color(1f, 0.36f, 0.3f), new Color(0.3f, 0.92f, 0.42f), new Color(0.4f, 0.6f, 1f) };
        static readonly Color32[][] Ramps = MakeRamps();

        static Color32[][] MakeRamps()
        {
            Color32[][] r = new Color32[3][];
            for (int k = 0; k < 3; k++)
            {
                r[k] = new Color32[256];
                for (int v = 0; v < 256; v++)
                {
                    float t = v / 255f;
                    Color c = Hues[k] * Mathf.Min(1f, t * 1.4f);
                    c = Color.Lerp(c, Color.white, Mathf.Clamp01((t - 0.7f) / 0.3f) * 0.7f);
                    c.a = 1f;
                    r[k][v] = c;
                }
            }
            return r;
        }

        static bool On(bool[] on, int k) { return on == null || k >= on.Length || on[k]; }
        static Color HueAt(Color[] hues, int k, int n) { return hues != null && k < hues.Length ? hues[k] : Hue(k, n); }
        static float Gain(float[] gain, int k) { return gain == null || k >= gain.Length ? 1f : gain[k]; }

        /// <summary>A plane's colour among `n`: red, green, blue for three; round the wheel for more.</summary>
        public static Color Hue(int k, int n)
        {
            if (n == 3 && k < 3) return Hues[k];
            return Color.HSVToRGB((float)k / Mathf.Max(1, n), 0.75f, 1f);
        }

        /// <summary>A detector's planes' names: the Betas table's when it changes them, else the source's own (its
        /// manifest), else live:meta's betas, else beta's for three, else numbered.</summary>
        public static string PlaneNameOf(PicmapLive live, string ifo, int k)
        {
            return live.ChannelName(k, live.SourceChannelName(ifo, k, false));
        }

        /// <summary>A plane's colour among `n`: the Betas table's when it changes it, else Hue.</summary>
        public static Color HueOf(PicmapLive live, int k, int n) { return live.ChannelColour(k, Hue(k, n)); }

        static readonly string[] SwitchNames = { "superimposed", "separate" };

        /// <summary>Where the RGB / R | G | B switch is: the picture's top-right corner, under the cursor's tag.</summary>
        public static Rect SwitchRect(Rect pic) { return new Rect(pic.xMax - 178, pic.y + 20, 172, 18); }

        /// <summary>The switch: RGB (one picture) or R | G | B (one per beta), on a dark backing.</summary>
        public static void Switch(PicmapDraw d, Rect pic, bool split)
        {
            Rect r = SwitchRect(pic);
            d.Rect(new Rect(r.x - 3, r.y - 3, r.width + 6, r.height + 6), new Color(0, 0, 0, 0.7f));
            d.Choice(r, SwitchNames, split ? 1 : 0);
        }

        /// <summary>A press on the switch at `p`: true when it was on it (and the choice is made).</summary>
        public static bool SwitchPressed(PicmapLive live, Rect pic, Vector2 p)
        {
            int at = PicmapDraw.ChoiceAt(SwitchRect(pic), SwitchNames.Length, p);
            if (at < 0) return false;
            live.cwtSplit = at == 1;
            return true;
        }

        /// <summary>The picture's area cut in `n` stacked planes, the same height each.</summary>
        public static Rect[] Planes(Rect pic, int n)
        {
            const float Gap = 3f;
            Rect[] r = new Rect[n];
            float h = (pic.height - (n - 1) * Gap) / Mathf.Max(1, n);
            for (int i = 0; i < n; i++) r[i] = new Rect(pic.x, pic.y + i * (h + Gap), pic.width, h);
            return r;
        }

        /// <summary>A plane's name in a colour, top-left.</summary>
        public static void PlaneName(PicmapDraw d, Rect plane, string name, Color colour) { d.Text(new Rect(plane.x + 4, plane.y + 2, 160, 16), name, PicmapFont.Bold, colour); }

        static byte Ch(byte v, bool[] on, float[] gain, int k) { return On(on, k) ? (byte)Mathf.Min(255, v * Gain(gain, k)) : (byte)0; }

        public void Dispose() { Gone(tex); tex = null; }

        internal static void Gone(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        /// <summary>The significance S = -ln p a pixel value stands for (0: noise).</summary>
        public static double Significance(byte v) { return v == 0 ? 0 : 3.0 * Math.Pow(100000.0 / 3.0, v / 255.0); }
    }

    /// <summary>The axes, the cursor and the readout every Live plot shares.</summary>
    public static class LiveAxes
    {
        public static readonly Color Cursor = new Color(1f, 0.78f, 0.25f);
        /// <summary>The axes' text.</summary>
        public static readonly Color Ink = new Color(0.72f, 0.74f, 0.78f);

        /// <summary>Seconds between two time ticks: a round step leaving about 70 pixels between them.</summary>
        public static double Step(double span, float width)
        {
            double[] steps = { 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 30, 60, 120, 300, 600 };
            foreach (double s in steps) if (s / span * width >= 70f) return s;
            return 600;
        }

        static string Seconds(double s, double step)
        {
            string f = step < 0.1 ? "0.00" : step < 1 ? "0.0" : "0";
            return (s > 0 ? "+" : s < 0 ? "−" : "") + Math.Abs(s).ToString(f) + " s";
        }

        /// <summary>The time axis under `plot`: a faint line up the plot at each tick, the tick's time from the
        /// cursor under it, and the GPS times of both ends on a second row.</summary>
        public static void Time(PicmapDraw d, Rect plot, double start, double end, double cursor)
        {
            if (!(end > start)) return;
            double span = end - start, step = Step(span, plot.width);
            for (double s = Math.Ceiling((start - cursor) / step) * step; cursor + s <= end; s += step)
            {
                float x = plot.x + (float)((cursor + s - start) / span) * plot.width;
                d.Rect(new Rect(x, plot.y, 1, plot.height), new Color(1, 1, 1, Math.Abs(s) < step * 0.01 ? 0f : 0.07f));
                d.Rect(new Rect(x, plot.yMax, 1, 4), new Color(1, 1, 1, 0.4f));
                if (x > plot.x + 18 && x < plot.xMax - 18) d.Text(new Rect(x - 30, plot.yMax + 3, 60, 14), Seconds(Math.Abs(s) < step * 0.01 ? 0 : s, step), PicmapFont.SmallCentre, Ink);
            }
            // the second row: the span's ends and the caption, each left out where the cursor's tag stands (CursorLine)
            float cx = double.IsNaN(cursor) ? float.NaN : plot.x + (float)((cursor - start) / span) * plot.width;
            Func<float, float, bool> free = (a, b) => float.IsNaN(cx) || b < cx - 95f || a > cx + 95f;
            if (free(plot.x, plot.x + 110f)) d.Text(new Rect(plot.x, plot.yMax + 16, 200, 14), "GPS " + start.ToString("0.00"), PicmapFont.Small, Ink);
            if (free(plot.xMax - 110f, plot.xMax)) d.Text(new Rect(plot.xMax - 200, plot.yMax + 16, 200, 14), "GPS " + end.ToString("0.00"), PicmapFont.SmallTopRight, Ink);
            float mid = plot.x + plot.width / 2;
            if (free(mid - 60f, mid + 60f)) d.Text(new Rect(mid - 100, plot.yMax + 16, 200, 14), "time from the cursor", PicmapFont.SmallCentre, Ink);
        }

        /// <summary>A value axis on the left of one lane: +scale, 0, −scale, in `unit`.</summary>
        public static void Values(PicmapDraw d, Rect lane, float scale, string unit)
        {
            float mid = lane.y + lane.height / 2f, half = lane.height / 2f - 2f;
            foreach (float v in new[] { scale, scale / 2f, 0f, -scale / 2f, -scale })
            {
                float y = mid - v / scale * half;
                d.Rect(new Rect(lane.x - 4, y, 4, 1), new Color(1, 1, 1, 0.4f));
                // the end labels kept inside their lane, so two lanes' never meet at the boundary
                float ly = v == scale ? y : v == -scale ? y - 13 : y - 7;
                if (v == 0f || (Mathf.Abs(v) == scale && lane.height >= 60f))
                    d.Text(new Rect(lane.x - 56, ly, 50, 14), (v > 0 ? "+" : v < 0 ? "−" : "") + Mathf.Abs(v).ToString("0") + (v == scale ? " " + unit : ""), PicmapFont.SmallRight, Ink);
            }
        }

        /// <summary>The frequency axis on the left of a picture on a log axis from `lo` at the bottom to `hi` at the
        /// top - the source's band, 1 Hz to fs/2 for a detector's whole band - in octaves: a dashed line at every power
        /// of two between them (the bottom drawn solid, to be found at once), labelled as often as the picture's
        /// height leaves room for, the top labelled with its own value.</summary>
        public static void Frequency(PicmapDraw d, Rect pic, double lo = 1.0, double hi = 8192.0)
        {
            if (!(lo > 0) || !(hi > lo)) { lo = 1.0; hi = 8192.0; }
            double octaves = Math.Log(hi / lo, 2);
            float per = pic.height / (float)octaves;
            int every = 1;
            while (every < 8 && every * per < 16f) every *= 2;      // labels at least 16 units apart
            int first = (int)Math.Ceiling(Math.Log(lo, 2) - 1e-9), last = (int)Math.Floor(Math.Log(hi, 2) + 1e-9);
            d.BeginLines(pic);
            for (int k = first; k <= last; k++)
            {
                double f = Math.Pow(2, k);
                if (f <= lo * 1.0001 || f >= hi * 0.9999) continue;   // the picture's own edges
                float y = YOf(pic, f, lo, hi) - pic.y;
                Color c = new Color(1f, 1f, 1f, 0.22f);
                for (float x = 0f; x < pic.width; x += 8f) d.Line(x, y, Mathf.Min(x + 4f, pic.width), y, c);
            }
            d.EndLines();
            d.Rect(new Rect(pic.x, pic.yMax - 1f, pic.width, 1f), new Color(1f, 1f, 1f, 0.45f));    // the band's bottom
            void Label(double f, float y, bool top, bool bottom)
            {
                d.Rect(new Rect(pic.x - 4, y, 4, 1), new Color(1, 1, 1, 0.4f));
                float ly = top ? y : bottom ? y - 13 : y - 7;                                      // the ends inside the picture
                d.Text(new Rect(pic.x - 56, ly, 50, 14), f.ToString(f < 10 ? "0.##" : "0") + (top ? " Hz" : ""), PicmapFont.SmallRight, Ink);
            }
            Label(hi, pic.y, true, false);
            Label(lo, pic.yMax, false, true);
            for (int k = first; k <= last; k++)
            {
                double f = Math.Pow(2, k);
                if (f <= lo * 1.0001 || f >= hi * 0.9999) continue;
                float y = YOf(pic, f, lo, hi);
                d.Rect(new Rect(pic.x - 4, y, 4, 1), new Color(1, 1, 1, 0.4f));
                if ((k - first) % every != 0) continue;
                if (y - pic.y < 20f || pic.yMax - y < 20f) continue;  // none too close to the ends' labels
                Label(f, y, false, false);
            }
        }

        /// <summary>Where frequency f is on a picture whose log axis runs from lo (bottom) to hi (top).</summary>
        public static float YOf(Rect pic, double f, double lo = 1.0, double hi = 8192.0)
        {
            return pic.y + (float)(Math.Log(hi / Math.Max(lo, Math.Min(hi, f))) / Math.Log(hi / lo)) * pic.height;
        }

        public static double FrequencyAt(Rect pic, float y, double lo = 1.0, double hi = 8192.0)
        {
            return hi * Math.Pow(lo / hi, Mathf.Clamp01((y - pic.y) / pic.height));
        }

        /// <summary>The cursor: a line down the plot and its tag on top (GPS, and how far behind the newest data).</summary>
        public static void CursorLine(PicmapDraw d, Rect plot, double start, double end, double cursor, bool live, double newest)
        {
            if (double.IsNaN(cursor) || cursor < start || cursor > end) return;
            float x = Mathf.Min(plot.xMax - 1f, plot.x + (float)((cursor - start) / (end - start)) * plot.width);      // (at the right edge: whole)
            d.Rect(new Rect(x - 1, plot.y, 2, plot.height), Cursor);
            string text = live ? "live  ·  GPS " + cursor.ToString("0.00") : "cursor  ·  GPS " + cursor.ToString("0.00") + "  ·  " + (cursor - newest).ToString("0.0") + " s";
            float w = d.Size(text, PicmapFont.BoldCentre).x + 10f;
            // under the plot, on the time axis's second row: the plot's top keeps its legend
            Rect r = new Rect(Mathf.Clamp(x - w / 2f, plot.x, plot.xMax - w), plot.yMax + 15, w, 15);
            d.Rect(r, Cursor);
            d.Text(r, text, PicmapFont.BoldCentre, Color.black);
        }

        /// <summary>A small box of text by the pointer, inside the plot.</summary>
        public static void Readout(PicmapDraw d, Rect plot, Vector2 mouse, string text)
        {
            d.Rect(new Rect(mouse.x, plot.y, 1, plot.height), new Color(1, 1, 1, 0.35f));
            Vector2 size = d.Size(text, PicmapFont.Small);
            Rect r = new Rect(mouse.x + 10, mouse.y + 10, size.x + 10, size.y + 4);
            if (r.xMax > plot.xMax) r.x = mouse.x - 10 - r.width;
            if (r.yMax > plot.yMax) r.y = mouse.y - 10 - r.height;
            d.Rect(r, new Color(0, 0, 0, 0.85f));
            d.Text(new Rect(r.x + 5, r.y + 2, size.x + 2, size.y), text, PicmapFont.Small, Color.white);
        }

        /// <summary>The significance of each beta at time `t` and height `y` of a wavelet picture `pic`: "S:  R 4 · G 0 · B 3".</summary>
        public static string SignificanceAt(PicmapLive live, Rect pic, double t, float y)
        {
            LiveSecond s = live.store.At(live.detector, t);
            if (s == null || s.cwt == null) return "";
            int col = Mathf.Clamp((int)((t - s.t0) * s.cols), 0, s.cols - 1);
            int row = Mathf.Clamp((int)((y - pic.y) / pic.height * s.rows), 0, s.rows - 1);
            return SignificanceAt(live, live.detector, pic, t, y);
        }

        /// <summary>The same for a detector by name: every plane's significance there, in order.</summary>
        public static string SignificanceAt(PicmapLive live, string ifo, Rect pic, double t, float y)
        {
            LiveSecond s = live.store.At(ifo, t);
            if (s == null || s.cwt == null) return "";
            int col = Mathf.Clamp((int)((t - s.t0) * s.cols), 0, s.cols - 1);
            int row = Mathf.Clamp((int)((y - pic.y) / pic.height * s.rows), 0, s.rows - 1);
            int at = (row * s.cols + col) * s.planes;
            string text = "   S:";
            for (int k = 0; k < s.planes; k++) text += (k > 0 ? " ·" : "") + " " + LiveCwtPicture.Significance(s.cwt[at + k]).ToString("0");
            return text;
        }
    }
}
