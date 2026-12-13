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
        [Tooltip("The state vector's bits, each a row of its own under the series (those marked shown in Picmap Live's State Vector).")]
        public bool showFlags;
        [Tooltip("A detector's scalar stream (its range) drawn as a line over its time series, from 0 at the lane's foot.")]
        public bool showScalar = true;
        [Tooltip("Every detector of the source, one under the other on the same time axis, with what they found in common marked across them; off: the detector shown alone.")]
        public bool everyDetector;
        /// <summary>Channels left out, by their place (0 the first), of the series and of the pictures alike (shared
        /// with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<int> hideChannels;

        [NonSerialized] PicmapLive tables;                 // the Picmap Live drawn: its Betas table says which channels there are

        // a channel the Betas table shows, and one switched on besides
        bool Offered(int k) { return tables == null || tables.ChannelShown(k); }
        bool ChannelOn(int k) { return Offered(k) && (hideChannels == null || !hideChannels.Contains(k)); }

        // the planes of a detector's picture switched on, and those drawn when they are shown apart
        // (every Q off: the series keep only the strain, but a picture with no plane would be empty - it shows them
        // all, those the Betas table shows)
        bool NoneOn(int n) { for (int k = 0; k < n; k++) if (ChannelOn(k)) return false; return true; }
        bool AnyOffered(int n) { for (int k = 0; k < n; k++) if (Offered(k)) return true; return false; }
        bool PlaneOn(int k, bool all, bool any) { return all ? !any || Offered(k) : ChannelOn(k); }
        bool[] PlanesOn(int n) { bool all = NoneOn(n), any = AnyOffered(n); var on = new bool[n]; for (int k = 0; k < n; k++) on[k] = PlaneOn(k, all, any); return on; }
        List<int> PlanesApart(int n) { bool all = NoneOn(n), any = AnyOffered(n); var ks = new List<int>(); for (int k = 0; k < n; k++) if (PlaneOn(k, all, any)) ks.Add(k); return ks; }

        /// <summary>Detectors left out of the lanes (shared with the screen's own switches); none: all shown.</summary>
        [NonSerialized] public List<string> hide;
        [Tooltip("The pictures always superimposed, with no switch on them (the channels are chosen elsewhere).")]
        public bool noSwitch;
        [Tooltip("Each detector's lane shows its wavelet picture in place of its series.")]
        public bool pictures;

        [NonSerialized] float[] lo = new float[0], hi = new float[0];
        [NonSerialized] bool[] has = new bool[0];
        [NonSerialized] LiveCwtPicture[] cwt;              // one, or one per beta
        [NonSerialized] Dictionary<string, LiveCwtPicture[]> cwtOf;       // each detector's, for its own lane
        static readonly bool[] AllOn = { true, true, true };
        static readonly float[] Unit = { 1f, 1f, 1f };
        [NonSerialized] Rect plot, picture;
        [NonSerialized] bool hasPicture, built;
        [NonSerialized] double dragFrom = double.NaN;
        [NonSerialized] float dragX;
        [NonSerialized] bool dragged;
        [NonSerialized] double pressedTime;                // the time under the pointer when it was pressed
        [NonSerialized] string pressedIfo, pressedHit;     // the detector's lane pressed, and the detection there (none: null)

        // a lane: the series it draws (drawn in this order: the strain last, on top), its scale; or the picture
        struct Lane { public Rect rect; public string ifo; public int[] series; public float scale; public bool picture; }
        [NonSerialized] List<Lane> laid = new List<Lane>();

        // what the wheel on the y axis set: the series' amplitude (1: as drawn at first; 2: twice as tall), and the
        // pictures' band of frequencies (NaN: the whole band)
        // each lane's own amplitude zoom (1: as drawn at first), by its detector and first series
        [NonSerialized] Dictionary<string, float> ampOf = new Dictionary<string, float>();
        static string AmpKey(Lane l) { return l.ifo + ":" + (l.series != null && l.series.Length > 0 ? l.series[0] : -1); }
        float Amp(Lane l) { if (ampOf == null) ampOf = new Dictionary<string, float>(); float a; return ampOf.TryGetValue(AmpKey(l), out a) ? a : 1f; }
        void ZoomAmp(Lane l, float f) { float a = Mathf.Clamp(Amp(l) / f, 0.25f, 64f); if (Mathf.Abs(a - 1f) < 1e-3f) ampOf.Remove(AmpKey(l)); else ampOf[AmpKey(l)] = a; }
        /// <summary>How many lanes have an amplitude of their own (for tests).</summary>
        public int LanesZoomed { get { return ampOf != null ? ampOf.Count : 0; } }
        [NonSerialized] float lastDown = -1f;
        [NonSerialized] Vector2 lastDownAt;
        [NonSerialized] double bandLo = double.NaN, bandHi = double.NaN;

        // the band a picture lane shows, within the whole band lo..hi
        void Shown(double lo, double hi, out double a, out double b)
        {
            a = double.IsNaN(bandLo) ? lo : Math.Max(lo, bandLo);
            b = double.IsNaN(bandHi) ? hi : Math.Min(hi, bandHi);
            if (!(b > a * 1.0001)) { a = lo; b = hi; }
        }

        // the part of a picture (its uv, rows going up from the lowest frequency) that band a..b is
        static Rect BandUv(Rect uv, double lo, double hi, double a, double b)
        {
            double span = Math.Log(hi / lo);
            float y0 = (float)(Math.Log(a / lo) / span), y1 = (float)(Math.Log(b / lo) / span);
            return new Rect(uv.x, uv.y + y0 * uv.height, uv.width, (y1 - y0) * uv.height);
        }

        // A detector's series: the strain (0), then as many channels as its source sends - three, six, any number.
        // Their names are the source's own (its manifest), their colours red, green, blue for three and round the
        // wheel for more; the Betas table's, where it changes them.
        static int Channels(PicmapLive live, string ifo) { return live.store.Channels(ifo); }

        static string Name(PicmapLive live, string ifo, int k)
        {
            if (k == 0) return "strain";
            return live.ChannelName(k - 1, live.SourceChannelName(ifo, k - 1, true));
        }

        /// <summary>A preliminary detection's mark: a dashed line, 4 drawn, 4 left out.</summary>
        public static void Dashed(PicmapDraw d, float x, float from, float to, Color c)
        {
            for (float y = from; y < to; y += 8f) d.Line(x, y, x, Mathf.Min(to, y + 4f), c);
        }

        static Color Colour(int k, int n)
        {
            if (k == 0) return SeriesColour[0];
            if (n == 3) return SeriesColour[k];
            return Color.HSVToRGB((k - 1f) / n, 0.62f, 1f);
        }

        static Color Colour(PicmapLive live, int k, int n) { return k == 0 ? Colour(k, n) : live.ChannelColour(k - 1, Colour(k, n)); }

        bool Shown(int k) { return (shown == null || k >= shown.Length || shown[k]) && (k == 0 || ChannelOn(k - 1)); }

        public override void Dispose()
        {
            if (cwt != null) foreach (LiveCwtPicture c in cwt) c.Dispose();
            cwt = null;
            if (cwtOf != null) foreach (var each in cwtOf.Values) foreach (LiveCwtPicture c in each) c.Dispose();
            cwtOf = null;
        }

        /// <summary>The plot inside the panel: room on the left for the values, under it for the times.</summary>
        public static Rect PlotOf(Rect area) { return new Rect(area.x + Left, area.y + 4, area.width - Left - 8, area.height - Under - 6); }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            if (cwt == null) cwt = new[] { new LiveCwtPicture(), new LiveCwtPicture(), new LiveCwtPicture() };
            tables = live;
            if (dragFrom == 0) dragFrom = double.NaN;
            if (laid == null) laid = new List<Lane>();
            plot = PlotOf(area);
            // room at the right for the scalar's own axis (the range, in its units), when a group sends one
            bool scalarAxis = false;
            if (showScalar && !pictures) foreach (string g in live.Detectors) if (live.Manifest.StreamOf("scalar", g) != null) scalarAxis = true;
            if (scalarAxis) plot.width -= ScalarAxisW;
            built = true;
            hasPicture = false;
            // (no fill of its own: the block's ground, from edge to edge, is the plot's too)
            live.Span(out double start, out double end);
            if (live.source == PicmapLive.Source.Archive)
                d.Text(new Rect(plot.x + 8, plot.y + 20, plot.width - 16, 18), "An archive holds triggers and their pictures, no strain: the traces stay empty.", PicmapFont.Small, new Color(0.75f, 0.77f, 0.8f));
            if (double.IsNaN(end)) return;
            double span = end - start;
            Rect pl = plot;
            Func<double, float> X = t => pl.x + (float)((t - start) / span) * pl.width;

            // the lanes, top to bottom: each detector's series (overlaid in one, or one each), then the picture, taller
            bool split = live.cwtSplit && !noSwitch;
            live.Band(live.detector, out double fLo, out double fHi);          // the pictures' band: 1 Hz to fs/2
            List<Lane> lanes = Lanes(live, plot, split);
            // each detector's state vector, quietly, at the foot of its last lane (the lane gives up that much)
            FlagAreas(live, lanes);
            laid = lanes;
            if (lanes.Count == 0) return;
            bool several = false;
            foreach (Lane l in lanes) if (l.ifo != lanes[0].ifo) several = true;
            int columns = Mathf.Max(8, (int)plot.width);
            if (lo == null || lo.Length != columns) { lo = new float[columns]; hi = new float[columns]; has = new bool[columns]; }

            // the picture first (a texture), then the series and marks as lines over everything
            foreach (Lane l in lanes)
            {
                if (!l.picture) continue;
                if (cwtOf == null) cwtOf = new Dictionary<string, LiveCwtPicture[]>();
                int count = live.store.Planes(l.ifo);
                List<int> apart = PlanesApart(count);
                if (!cwtOf.TryGetValue(l.ifo, out LiveCwtPicture[] own) || own.Length < count)
                {
                    if (own != null) foreach (LiveCwtPicture c in own) c.Dispose();
                    cwtOf[l.ifo] = own = new LiveCwtPicture[Mathf.Max(1, count)];
                    for (int k = 0; k < own.Length; k++) own[k] = new LiveCwtPicture();
                }
                Rect[] planes = LiveCwtPicture.Planes(l.rect, split ? apart.Count : 1);
                bool[] on = PlanesOn(count);
                for (int k = 0; k < planes.Length; k++)
                {
                    Texture2D pic = own[k].Build(live, l.ifo, start, end, on, null, out Rect uv, split ? apart[k] : -1);
                    live.SourceBand(l.ifo, out double wLo, out double wHi);
                    live.Band(l.ifo, out double cLo, out double cHi);
                    Shown(cLo, cHi, out double sLo, out double sHi);
                    d.Picture(planes[k], pic, BandUv(uv, wLo, wHi, sLo, sHi), false);
                }
            }
            Scalars(live, d, lanes, start, end);
            Shade(live, d, lanes, start, end, X);
            Flags(live, d, start, end, X);
            LiveAxes.Time(d, plot, start, end, double.IsNaN(live.Cursor) ? end : live.Cursor);
            d.BeginLines(plot);
            // what several detectors found at the same time: a pale band through all of them, under the series
            if (several)
                foreach (LiveTrigger t in live.store.Between(start, end))
                {
                    if (t.coinc.Count == 0) continue;
                    float x = X(t.gps) - plot.x;
                    for (int w = -2; w <= 2; w++) d.Line(x + w, 0, x + w, plot.height, new Color(1f, 0.95f, 0.7f, 0.10f));
                }
            foreach (Lane l in lanes)
            {
                int n = Channels(live, l.ifo);
                float y0 = l.rect.y - plot.y, mid = y0 + l.rect.height / 2f, half = l.rect.height / 2f - 2f;
                d.Line(0, y0, plot.width, y0, new Color(1, 1, 1, 0.14f));
                if (!l.picture) d.Line(0, mid, plot.width, mid, new Color(1, 1, 1, 0.08f));
                if (!l.picture) foreach (int k in l.series)
                {
                    live.store.Envelope(l.ifo, k, start, end, lo, hi, has);
                    Color c = Colour(live, k, n);
                    // the strain under, light, whatever is over it (alone too); the channels over it, seen through
                    if (k == 0 && !separate) c.a = 0.45f;
                    else if (l.series.Length > 1) c.a = 0.6f;
                    for (int x = 0; x < columns; x++)
                    {
                        if (!has[x]) continue;
                        float sc = l.scale / Amp(l);
                        float a = mid - Mathf.Clamp(hi[x] / sc, -1f, 1f) * half, b = mid - Mathf.Clamp(lo[x] / sc, -1f, 1f) * half;
                        d.Line(x + 0.5f, a, x + 0.5f, b + 1f, c);
                    }
                }
                // this detector's own marks, in its lane
                foreach (LiveTrigger t in live.store.Between(start, end, l.ifo))
                {
                    Color c = live.ColourOf(t);
                    c.a = t.id == live.Selected ? 1f : 0.55f;
                    float x = X(t.gps) - plot.x;
                    if (t.Preliminary) Dashed(d, x, y0, y0 + l.rect.height, c);      // (its box and class may still change)
                    else d.Line(x, y0, x, y0 + l.rect.height, c);
                }
            }
            d.EndLines();
            // each lane's axis and what it shows
            string before = null;
            foreach (Lane l in lanes)
            {
                int n = Channels(live, l.ifo);
                float lx = l.rect.x + 4;
                if (l.picture)
                {
                    live.Band(l.ifo, out double bLo, out double bHi);
                    LiveSecond here = live.store.At(l.ifo, double.IsNaN(live.Cursor) ? end - 0.5 : live.Cursor);
                    if (here == null || here.cwt == null)
                        d.Text(new Rect(l.rect.x + 60, l.rect.y + l.rect.height * 0.5f - 9, l.rect.width - 120, 18), "loading the picture...", PicmapFont.Small, new Color(0.75f, 0.77f, 0.8f));
                    Shown(bLo, bHi, out bLo, out bHi);
                    if (!split) LiveAxes.Frequency(d, l.rect, bLo, bHi);
                    else
                    {
                        int count = live.store.Planes(l.ifo);
                        List<int> apart = PlanesApart(count);
                        Rect[] planes = LiveCwtPicture.Planes(l.rect, apart.Count);
                        for (int k = 0; k < planes.Length; k++)
                        {
                            LiveAxes.Frequency(d, planes[k], bLo, bHi);
                            // (the detector's name is at the first plane's corner: the plane's name stands after it)
                            Rect named = k == 0 ? new Rect(planes[k].x + 34f, planes[k].y, planes[k].width - 34f, planes[k].height) : planes[k];
                            LiveCwtPicture.PlaneName(d, named, LiveCwtPicture.PlaneNameOf(live, l.ifo, apart[k]), LiveCwtPicture.HueOf(live, apart[k], count));
                        }
                    }
                }
                else LiveAxes.Values(d, l.rect, l.scale / Amp(l), "σ");
                if (several || l.picture)
                {
                    // the detector's name, once, at its first lane: bright for the one whose picture is shown
                    if (l.ifo != before)
                    {
                        string named = live.DetectorName(l.ifo);
                        float w = d.Size(named, PicmapFont.Title).x;
                        d.Text(new Rect(lx, l.rect.y + 1, w + 4, 18), named, PicmapFont.Title, l.ifo == live.detector ? Color.white : new Color(0.62f, 0.66f, 0.72f));
                        lx += w + 14;
                    }
                }
                // the detector's state at the cursor, beside its name (its first lane)
                if (l.ifo != before)
                {
                    LiveState st = live.StateAt(l.ifo, double.IsNaN(live.Cursor) ? end - 0.5 : live.Cursor);
                    if (st != LiveState.Unknown)
                    {
                        if (!(several || l.picture)) lx += 2f;
                        string say = live.StateWords(l.ifo, st);
                        float w = d.Size(say, PicmapFont.Small).x;
                        d.Text(new Rect(lx, l.rect.y + 3, w + 4, 16), say, PicmapFont.Small, PicmapLive.StateColour(st));
                        lx += w + 14;
                    }
                }
                before = l.ifo;
                // (the series' names: left out where the screen has a switch in each one's colour already)
                if (!l.picture && !noSwitch) for (int j = l.series.Length - 1; j >= 0; j--)
                {
                    int k = l.series[j];
                    string name = Name(live, l.ifo, k);
                    float w = d.Size(name, PicmapFont.Small).x;
                    d.Text(new Rect(lx, l.rect.y + 2, w + 4, 16), name, PicmapFont.Small, Colour(live, k, n));
                    lx += w + 12;
                }
                // Each mark's name and confidence under the lane's top: at the right of its mark (at its left near
                // the plot's right edge), in the first row where it meets no other name; as many rows as the lane
                // has room for, and none when every row is taken: names never overlap (the mark stays, and the
                // list and the pointer say what it is). The one selected is placed first.
                int rows = Mathf.Clamp((int)((l.rect.height - 17f - ScalarFoot) / 14f), 0, 12);
                if (placed == null) placed = new List<Rect>();
                placed.Clear();
                NamesLeftOut = 0;
                for (int pass = 0; pass < 2 && rows > 0; pass++)
                    foreach (LiveTrigger t in live.store.Between(start, end, l.ifo))
                    {
                        if ((t.id == live.Selected) != (pass == 0)) continue;
                        float mx = X(t.gps);
                        string also = live.DetectorNames(live.store.Also(t));
                        string text = t.Label + " " + Mathf.RoundToInt((float)t.p * 100f) + "%" + (also.Length > 0 ? "  also " + also : "");
                        float w = d.Size(text, PicmapFont.Small).x;
                        float tx = mx + 3 + w > plot.xMax ? mx - w - 5 : mx + 3;
                        if (tx < plot.x) { NamesLeftOut++; continue; }
                        bool put = false;
                        for (int r = 0; r < rows && !put; r++)
                        {
                            Rect at = new Rect(tx - 4f, l.rect.y + 17 + 14 * r, w + 10f, 14f);
                            bool free = true;
                            foreach (Rect o in placed) if (o.Overlaps(at)) { free = false; break; }
                            if (!free) continue;
                            placed.Add(at);
                            d.Text(new Rect(tx, at.y, w + 4, 16), text, PicmapFont.Small, live.ColourOf(t));
                            put = true;
                        }
                        if (!put) NamesLeftOut++;
                    }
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
                        if (several) text += "\n" + live.DetectorName(l.ifo);
                        for (int j = l.series.Length - 1; j >= 0; j--)
                        {
                            int k = l.series[j];
                            live.store.Envelope(l.ifo, k, start, end, lo, hi, has);
                            text += "\n" + Name(live, l.ifo, k) + (has[col] ? ":  " + lo[col].ToString("0.00") + " to " + hi[col].ToString("0.00") + " σ" : ":  no data");
                        }
                    }
                    else
                    {
                        Rect at = l.rect;
                        foreach (Rect r in LiveCwtPicture.Planes(l.rect, live.cwtSplit && !noSwitch ? PlanesApart(live.store.Planes(l.ifo)).Count : 1)) if (mouse.y >= r.y && mouse.y < r.yMax + 3f) at = r;
                        Shown(fLo, fHi, out double vLo, out double vHi);
                        double f = LiveAxes.FrequencyAt(at, mouse.y, vLo, vHi);
                        text += "\n" + f.ToString(f >= 100 ? "0" : "0.0") + " Hz" + LiveAxes.SignificanceAt(live, l.ifo, at, t, mouse.y);
                    }
                }
                LiveAxes.Readout(d, plot, mouse, text);
            }
            // the RGB / R | G | B switch on the picture, over everything
            foreach (Lane l in lanes)
                if (l.picture) { picture = l.rect; hasPicture = true; if (!noSwitch) LiveCwtPicture.Switch(d, l.rect, split); }
        }

        /// <summary>Seconds of the span last drawn in each state, all detectors together (for tests): observing,
        /// getting ready, down; and seconds under another flag (an injection).</summary>
        [NonSerialized] public double[] StateSeconds = new double[4];
        [NonSerialized] public double FlaggedSeconds;

        // Each detector's state over its own lanes, from its state vector: a thin line along the top - green
        // observing, orange getting ready (locked, not observing yet), red down - and, where it is not observing,
        // a faint veil of that colour, with the state in words at the foot of a stretch the cursor is not in (the
        // state at the cursor is beside the detector's name). Its other flags (an injection) are a grey veil and
        // line with their names.
        void Shade(PicmapLive live, PicmapDraw d, List<Lane> lanes, double start, double end, Func<double, float> X)
        {
            if (StateSeconds == null || StateSeconds.Length != 4) StateSeconds = new double[4];
            for (int k = 0; k < 4; k++) StateSeconds[k] = 0;
            FlaggedSeconds = 0;
            Color flagged = new Color(0.72f, 0.74f, 0.78f);          // another flag (an injection): grey
            double cursorAt = double.IsNaN(live.Cursor) ? end - 0.5 : live.Cursor;
            var done = new List<string>();
            foreach (Lane first in lanes)
            {
                string ifo = first.ifo;
                if (done.Contains(ifo)) continue;
                done.Add(ifo);
                var bits = live.StateBits(ifo);
                if (bits.Count == 0) continue;
                uint stateMask = live.StateMask(ifo);
                var others = new List<LiveBit>();
                foreach (LiveBit b in bits) if ((stateMask & (1u << (b.bit & 31))) == 0) others.Add(b);
                float top = float.MaxValue, foot = float.MinValue;
                foreach (Lane l in lanes) if (l.ifo == ifo) { top = Mathf.Min(top, l.rect.y); foot = Mathf.Max(foot, l.rect.yMax); }
                // a stretch's words stand at the lane's top, in the row of the detector's name, and slide toward it
                // with the time: clear of the name and of the state at the cursor written after it
                LiveState atCursor = live.StateAt(ifo, cursorAt);
                float labelEnd = plot.x + 8f + d.Size(ifo, PicmapFont.Title).x + 14f
                               + (atCursor != LiveState.Unknown ? d.Size(live.StateWords(ifo, atCursor), PicmapFont.Small).x + 18f : 0f);
                double from = double.NaN;
                LiveState was = LiveState.Unknown;
                string wasWhy = "";
                void Close(double to)
                {
                    float x0 = Mathf.Max(plot.x, X(from)), x1 = Mathf.Min(plot.xMax, X(to));
                    if (x1 > x0)
                    {
                        double seconds = Math.Min(to, end) - Math.Max(from, start);
                        StateSeconds[(int)was] += seconds;
                        string say = "";
                        if (was != LiveState.Unknown)
                        {
                            Color c = PicmapLive.StateColour(was);
                            d.Rect(new Rect(x0, top, x1 - x0, 2f), new Color(c.r, c.g, c.b, was == LiveState.Observing ? 0.55f : 0.9f));
                            if (was != LiveState.Observing) d.Rect(new Rect(x0, top, x1 - x0, foot - top), new Color(c.r, c.g, c.b, 0.12f));
                            // a stretch not observing says so at its foot, unless the cursor stands in it: the state
                            // there is beside the detector's name
                            if (was != LiveState.Observing && !(cursorAt >= from && cursorAt < to)) say = live.StateWords(ifo, was);
                        }
                        if (wasWhy.Length > 0)
                        {
                            FlaggedSeconds += seconds;
                            d.Rect(new Rect(x0, top, x1 - x0, foot - top), new Color(flagged.r, flagged.g, flagged.b, 0.10f));
                            d.Rect(new Rect(x0, top + 2f, x1 - x0, 2f), new Color(flagged.r, flagged.g, flagged.b, 0.9f));
                        }
                        // at the lane's top, after the detector's name
                        float tx = Mathf.Max(x0 + 3f, labelEnd), w = x1 - 3f - tx;
                        if (say.Length > 0 && w > d.Size(say, PicmapFont.Small).x + 4f)
                        {
                            float sw = d.Size(say, PicmapFont.Small).x;
                            d.Text(new Rect(tx, top + 3f, w, 14f), say, PicmapFont.Small, PicmapLive.StateColour(was));
                            tx += sw + 12f; w -= sw + 12f;
                        }
                        if (wasWhy.Length > 0 && w > 60f) d.Text(new Rect(tx, top + 3f, w, 14f), wasWhy, PicmapFont.Small, flagged);
                    }
                    from = double.NaN;
                }
                for (double s = Math.Floor(start); s < end; s += 1.0)
                {
                    LiveSecond sec = live.store.At(ifo, s + 0.5);
                    if (sec == null || sec.flags == null) { if (!double.IsNaN(from)) Close(s); continue; }
                    int count = sec.FlagCount;
                    double dt = sec.flagsDt > 0 ? sec.flagsDt : 1.0 / Math.Max(1, count);
                    for (int k = 0; k < count; k++)
                    {
                        double t = sec.t0 + k * dt;
                        uint word = sec.Flag(k);
                        LiveState st = live.StateOf(ifo, word);
                        // with no bits that make a state, every bit is a flag of its own
                        string why = others.Count > 0 ? LiveManifest.Bad(word, others) : "";
                        if (double.IsNaN(from)) { from = t; was = st; wasWhy = why; }
                        else if (st != was || why != wasWhy) { Close(t); from = t; was = st; wasWhy = why; }
                    }
                    if (!double.IsNaN(from) && sec.t0 + count * dt < s + 1.0 - 1e-6) Close(sec.t0 + count * dt);
                }
                if (!double.IsNaN(from)) Close(end);
            }
        }

        [NonSerialized] List<Rect> placed = new List<Rect>();
        /// <summary>How many marks' names found no room in the last lane drawn (for tests).</summary>
        [NonSerialized] public int NamesLeftOut;

        static readonly Color ScalarInk = new Color(0.45f, 0.85f, 1f);
        const float ScalarAxisW = 44f;       // room at the plot's right for the scalar's axis
        const float ScalarFoot = 24f;        // room kept at a lane's foot for the state's line and words
        /// <summary>The top of the scalar's scale when last drawn (0: none drawn), for tests.</summary>
        [NonSerialized] public float ScalarTop;

        // A detector's scalar (its range, in the stream's units) over its first series lane: a line from 0 at the
        // lane's foot to the scale's top at its head - one scale for every detector, so the lanes compare - with
        // its value at the cursor said at the lane's right.
        void Scalars(PicmapLive live, PicmapDraw d, List<Lane> lanes, double start, double end)
        {
            ScalarTop = 0f;
            if (!showScalar) return;
            // the scale: the largest value in the span, any detector's, rounded up
            float max = 0f;
            var first = new List<Lane>();
            string before = null;
            foreach (Lane l in lanes)
            {
                if (l.picture || l.ifo == before) continue;
                before = l.ifo;
                if (live.Manifest.StreamOf("scalar", l.ifo) == null) continue;
                first.Add(l);
                for (double s = Math.Floor(start); s < end; s += 1.0)
                {
                    LiveSecond sec = live.store.At(l.ifo, s + 0.5);
                    if (sec != null && sec.scalar != null) foreach (float v in sec.scalar) if (v > max) max = v;
                }
            }
            if (first.Count == 0 || !(max > 0f)) return;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(max)));
            float top = (float)(Math.Ceiling(max / mag * 2.0) / 2.0 * mag);      // 1, 1.5, 2, ... times a power of ten
            if (live.scalarTop > 0f) top = live.scalarTop;                       // (the Inspector's, when it gives one)
            ScalarTop = top;
            double span = end - start;
            d.BeginLines(plot);
            foreach (Lane l in first)
            {
                // (0 stands above the state's line and words at the lane's foot; the top under the names)
                float y0 = l.rect.yMax - plot.y - ScalarFoot, h = Mathf.Max(8f, l.rect.height - ScalarFoot - 22f);
                float px = float.NaN, py = 0f;
                for (double s = Math.Floor(start); s < end; s += 1.0)
                {
                    LiveSecond sec = live.store.At(l.ifo, s + 0.5);
                    if (sec == null || sec.scalar == null || sec.scalar.Length == 0) { px = float.NaN; continue; }
                    double dt = sec.scalarDt > 0 ? sec.scalarDt : 1.0 / sec.scalar.Length;
                    for (int k = 0; k < sec.scalar.Length; k++)
                    {
                        // a value holds for its dt: a step
                        float xa = (float)((sec.t0 + k * dt - start) / span) * plot.width, xb = (float)((sec.t0 + (k + 1) * dt - start) / span) * plot.width;
                        if (xb <= 0f || xa >= plot.width) { px = float.NaN; continue; }      // (outside the span shown)
                        xa = Mathf.Max(0f, xa); xb = Mathf.Min(plot.width, xb);
                        float y = y0 - Mathf.Clamp01(sec.scalar[k] / top) * h;
                        if (!float.IsNaN(px)) d.Line(px, py, xa, y, ScalarInk);
                        d.Line(xa, y, xb, y, ScalarInk);
                        px = xb; py = y;
                    }
                }
            }
            d.EndLines();
            // its axis at the right of each lane: 0, half, the top, and the units at the top
            foreach (Lane l in first)
            {
                string units = live.Manifest.Units(live.Manifest.StreamOf("scalar", l.ifo));
                float y0 = l.rect.yMax - ScalarFoot, h = Mathf.Max(8f, l.rect.height - ScalarFoot - 22f);
                Color ink = new Color(ScalarInk.r, ScalarInk.g, ScalarInk.b, 0.8f);
                for (int k = 0; k <= 2; k++)
                {
                    float y = y0 - h * k / 2f;
                    d.Rect(new Rect(plot.xMax, y, 4f, 1f), ink);
                    if (k == 1 && h < 60f) continue;
                    string label = (top * k / 2f).ToString("0.##") + (k == 2 && units.Length > 0 ? " " + units : "");
                    d.Text(new Rect(plot.xMax + 6f, y - 7f, ScalarAxisW + 20f, 14f), label, PicmapFont.Small, ink);
                }
            }
            foreach (Lane l in first)
            {
                string stream = live.Manifest.StreamOf("scalar", l.ifo);
                float now = live.store.ScalarAt(l.ifo, double.IsNaN(live.Cursor) ? end - 0.5 : live.Cursor);
                string units = live.Manifest.Units(stream);
                string text = live.Manifest.Label(stream, "value") + " " + (float.IsNaN(now) ? "-" : now.ToString(now >= 100 ? "0" : "0.0")) + (units.Length > 0 ? " " + units : "");
                float w = d.Size(text, PicmapFont.Small).x;
                // (clear of the cursor's line: to its left when the line would run through it)
                float right = l.rect.xMax - 6f;
                if (!double.IsNaN(live.Cursor) && live.Cursor >= start && live.Cursor <= end)
                {
                    float cx = plot.x + (float)((live.Cursor - start) / (end - start)) * plot.width;
                    if (cx > right - w - 10f) right = cx - 8f;
                }
                d.Rect(new Rect(right - w - 4f, l.rect.yMax - 18f, w + 8f, 15f), new Color(0f, 0f, 0f, 0.6f));
                d.Text(new Rect(right - w, l.rect.yMax - 18f, w + 4f, 14f), text, PicmapFont.Small, ScalarInk);
            }
        }

        const float FlagRow = 11f;
        struct FlagArea { public string ifo; public Rect rect; public List<LiveBit> rows; }
        [NonSerialized] List<FlagArea> flagAreas = new List<FlagArea>();
        [NonSerialized] Rect flagsRect;
        /// <summary>Where the state vector's rows of the detector shown were last drawn (no height: none).</summary>
        public Rect FlagsRect { get { return flagsRect; } }
        /// <summary>How many detectors had their rows drawn (for tests).</summary>
        public int FlagAreasDrawn { get { return flagAreas != null ? flagAreas.Count : 0; } }
        /// <summary>How long each bit of the detector shown was set in the span last drawn (seconds), in the rows'
        /// order (for tests).</summary>
        [NonSerialized] public List<double> FlagSet = new List<double>();

        // the bits drawn as rows for a detector: those marked so
        List<LiveBit> FlagRows(PicmapLive live, string ifo)
        {
            var rows = new List<LiveBit>();
            if (!showFlags) return rows;
            foreach (LiveBit b in live.StateBits(ifo)) if (b.shown) rows.Add(b);
            return rows;
        }

        // each detector's last lane gives its foot to that detector's rows (never more than a third of it)
        void FlagAreas(PicmapLive live, List<Lane> lanes)
        {
            if (flagAreas == null) flagAreas = new List<FlagArea>();
            flagAreas.Clear();
            flagsRect = default(Rect);
            for (int i = lanes.Count - 1; i >= 0; i--)
            {
                Lane l = lanes[i];
                bool seen = false;
                foreach (FlagArea a in flagAreas) if (a.ifo == l.ifo) seen = true;
                if (seen) continue;
                List<LiveBit> rows = FlagRows(live, l.ifo);
                if (rows.Count == 0) continue;
                float h = Mathf.Min(rows.Count * FlagRow + 2f, l.rect.height / 3f);
                var area = new FlagArea { ifo = l.ifo, rows = rows, rect = new Rect(l.rect.x, l.rect.yMax - h, l.rect.width, h) };
                l.rect = new Rect(l.rect.x, l.rect.y, l.rect.width, l.rect.height - h);
                lanes[i] = l;
                flagAreas.Add(area);
                if (l.ifo == live.detector) flagsRect = area.rect;
            }
        }

        // The state vector as binary time series, quietly under each detector's series: one thin row a bit, a bar
        // where it is set - green when set is good, red when set is bad - and a hairline where a bit that should
        // be set is not; the bit's name small at the left.
        void Flags(PicmapLive live, PicmapDraw d, double start, double end, Func<double, float> X)
        {
            if (FlagSet == null) FlagSet = new List<double>();
            FlagSet.Clear();
            Color good = new Color(0.3f, 0.85f, 0.45f, 0.6f), bad = new Color(0.95f, 0.3f, 0.2f, 0.7f), name = new Color(0.7f, 0.73f, 0.78f, 0.75f);
            foreach (FlagArea a in flagAreas)
            {
                d.Rect(a.rect, new Color(0.04f, 0.05f, 0.07f, 1f));
                for (int r = 0; r < a.rows.Count; r++)
                {
                    LiveBit b = a.rows[r];
                    float y = a.rect.y + 1f + r * FlagRow;
                    bool fits = y + FlagRow <= a.rect.yMax + 0.5f;
                    uint mask = 1u << (b.bit & 31);
                    double from = double.NaN, total = 0;
                    bool was = false;
                    void Close(double to)
                    {
                        float x0 = Mathf.Max(plot.x, X(from)), x1 = Mathf.Min(plot.xMax, X(to));
                        if (x1 > x0)
                        {
                            if (was) total += Math.Min(to, end) - Math.Max(from, start);
                            if (fits)
                            {
                                if (was) d.Rect(new Rect(x0, y + 4f, Mathf.Max(1f, x1 - x0), 3f), b.good ? good : bad);
                                else if (b.good) d.Rect(new Rect(x0, y + 5f, x1 - x0, 1f), bad);
                            }
                        }
                        from = double.NaN;
                    }
                    for (double s = Math.Floor(start); s < end; s += 1.0)
                    {
                        LiveSecond sec = live.store.At(a.ifo, s + 0.5);
                        if (sec == null || sec.flags == null) { if (!double.IsNaN(from)) Close(s); continue; }
                        int count = sec.FlagCount;
                        double dt = sec.flagsDt > 0 ? sec.flagsDt : 1.0 / Math.Max(1, count);
                        for (int k = 0; k < count; k++)
                        {
                            double t = sec.t0 + k * dt;
                            bool set = (sec.Flag(k) & mask) != 0;
                            if (double.IsNaN(from)) { from = t; was = set; }
                            else if (set != was) { Close(t); from = t; was = set; }
                        }
                        if (!double.IsNaN(from) && sec.t0 + count * dt < s + 1.0 - 1e-6) Close(sec.t0 + count * dt);
                    }
                    if (!double.IsNaN(from)) Close(end);
                    if (a.ifo == live.detector) FlagSet.Add(total);
                    if (fits)
                    {
                        string text = b.name.Length > 0 ? b.name : "bit " + b.bit;
                        float w = d.Size(text, PicmapFont.Small).x;
                        d.Rect(new Rect(plot.x + 2f, y, w + 6f, FlagRow), new Color(0.04f, 0.05f, 0.07f, 0.85f));
                        d.Text(new Rect(plot.x + 5f, y - 2f, w + 4f, 14f), text, PicmapFont.Small, name);
                    }
                }
            }
            ObservationMode = live.StateAt(live.detector, double.IsNaN(live.Cursor) ? end - 0.5 : live.Cursor) == LiveState.Observing;
        }

        /// <summary>Whether the detector shown was observing at the cursor when last drawn.</summary>
        [NonSerialized] public bool ObservationMode;

        // the lanes, laid out in the plot top to bottom: each detector's series, then the picture, which gets more
        // room, more again as three planes
        List<Lane> Lanes(PicmapLive live, Rect plot, bool split)
        {
            var lanes = new List<Lane>();
            var ifos = new List<string>();
            if (everyDetector) foreach (string i in live.Detectors) if (hide == null || !hide.Contains(i)) ifos.Add(i);
            if (ifos.Count == 0) ifos.Add(live.detector);
            foreach (string ifo in ifos)
            {
                int n = Channels(live, ifo);
                if (pictures) { lanes.Add(new Lane { ifo = ifo, picture = true, series = new int[0] }); continue; }
                if (!separate)
                {
                    // the strain first (under), then the channels from the last to the first
                    var on = new List<int>();
                    if (Shown(0)) on.Add(0);
                    for (int k = n; k >= 1; k--) if (Shown(k)) on.Add(k);
                    if (on.Count > 0) lanes.Add(new Lane { ifo = ifo, series = on.ToArray(), scale = Overlaid });
                }
                else for (int k = 0; k <= n; k++) if (Shown(k)) lanes.Add(new Lane { ifo = ifo, series = new[] { k }, scale = k == 0 ? 10f : 6f });
            }
            if (showCwt && !pictures) lanes.Add(new Lane { picture = true, ifo = live.detector, series = new int[0] });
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

        // the detector whose lane is at p (none: null)
        string DetectorAt(Vector2 p)
        {
            if (laid != null) foreach (Lane l in laid) if (l.rect.Contains(p)) return l.ifo;
            return null;
        }

        // The wheel (or two fingers on a trackpad) where it is: on the y axis of a series lane, the amplitude; on the
        // y axis of a picture lane, the band of frequencies, about the frequency under the pointer; on the plot or
        // the time axis under it, the span of time, about the time under the pointer (and paused).
        public override bool Scroll(PicmapLive live, Vector2 p, float rows)
        {
            if (!built) return false;
            float f = Mathf.Exp(Mathf.Clamp(rows, -4f, 4f) * 0.18f);        // above 1: out
            if (p.x < plot.x && laid != null)
            {
                foreach (Lane l in laid)
                {
                    if (p.y < l.rect.y || p.y > l.rect.yMax) continue;
                    if (!l.picture) { ZoomAmp(l, f); return true; }
                    live.Band(l.ifo, out double lo, out double hi);
                    Shown(lo, hi, out double a, out double b);
                    // the frequency under the pointer stays where it is
                    double at = LiveAxes.FrequencyAt(l.rect, p.y, a, b);
                    double la = Math.Log(at), lspanA = Math.Log(at / a) * f, lspanB = Math.Log(b / at) * f;
                    double na = Math.Exp(la - lspanA), nb = Math.Exp(la + lspanB);
                    if (na < lo) { nb *= lo / na; na = lo; }
                    if (nb > hi) { na *= hi / nb; nb = hi; }
                    bandLo = Math.Max(lo, na); bandHi = Math.Min(hi, nb);
                    if (bandHi / bandLo < 1.5) { double c = Math.Sqrt(bandLo * bandHi); bandLo = c / 1.2247; bandHi = c * 1.2247; }
                    if (bandLo <= lo * 1.0001 && bandHi >= hi * 0.9999) bandLo = bandHi = double.NaN;
                    return true;
                }
                return false;
            }
            if (p.x < plot.x || p.x > plot.xMax || p.y < plot.y || p.y > plot.yMax + Under) return false;
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) return false;
            float t = Mathf.Clamp01((p.x - plot.x) / plot.width);
            live.ZoomSpan(start + t * (end - start), t, f);
            return true;
        }

        /// <summary>The amplitude and the band back as they were (a double click on an axis).</summary>
        public void ResetAxes() { if (ampOf != null) ampOf.Clear(); bandLo = bandHi = double.NaN; }

        // Sideways (two fingers on a trackpad, Shift + wheel): the span of time compressed or dilated, wherever the
        // pointer is over the traces. Up and down over a lane: that lane's own scale (its amplitude, or the band of
        // its picture); over the time axis: the span, as before.
        public override bool ScrollXY(PicmapLive live, Vector2 p, Vector2 rows)
        {
            if (!built) return false;
            if (Mathf.Abs(rows.x) > Mathf.Abs(rows.y))
            {
                if (p.x < plot.x - Left || p.x > plot.xMax || p.y < plot.y || p.y > plot.yMax + Under) return false;
                live.Span(out double start, out double end);
                if (double.IsNaN(end)) return false;
                float f = Mathf.Exp(Mathf.Clamp(rows.x, -4f, 4f) * 0.18f);
                float t = Mathf.Clamp01((p.x - plot.x) / plot.width);
                live.ZoomSpan(start + t * (end - start), t, f);
                return true;
            }
            if (rows.y == 0f) return false;
            if (plot.Contains(p) && laid != null)
                foreach (Lane l in laid)
                    if (p.y >= l.rect.y && p.y <= l.rect.yMax)
                        return Scroll(live, new Vector2(plot.x - 1f, p.y), rows.y);       // as over its axis
            return Scroll(live, p, rows.y);
        }

        // a double click on a lane's axis: that lane's scale as at first (all lanes' when it was already);
        // on the time axis: the span of time as at first
        bool AxisDoubleClick(PicmapLive live, Vector2 p)
        {
            if (p.x < plot.x && laid != null)
            {
                foreach (Lane l in laid)
                {
                    if (p.y < l.rect.y || p.y > l.rect.yMax) continue;
                    bool already = l.picture ? double.IsNaN(bandLo) : Mathf.Approximately(Amp(l), 1f);
                    if (already) ResetAxes();
                    else if (l.picture) bandLo = bandHi = double.NaN;
                    else ampOf.Remove(AmpKey(l));
                    return true;
                }
                return false;
            }
            if (p.x >= plot.x && p.x <= plot.xMax && p.y > plot.yMax && p.y <= plot.yMax + Under)
            {
                live.WindowTo(live.homeSpan);
                return true;
            }
            return false;
        }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (!built) return false;
            if (dragFrom == 0) dragFrom = double.NaN;
            // a double click on an axis puts its scale back
            if (kind == LivePointer.Down && button == 0 && !plot.Contains(p))
            {
                float now = Time.realtimeSinceStartup;
                bool twice = lastDown >= 0f && now - lastDown < 0.4f && (p - lastDownAt).sqrMagnitude < 64f;
                lastDown = twice ? -1f : now; lastDownAt = p;
                if (twice && AxisDoubleClick(live, p)) return true;
            }
            live.Span(out double start, out double end);
            if (double.IsNaN(end)) return false;
            double span = end - start;
            // the switch is on every picture lane: a press on any of them
            if (kind == LivePointer.Down && button == 0 && laid != null && !noSwitch)
                foreach (Lane l in laid) if (l.picture && LiveCwtPicture.SwitchPressed(live, l.rect, p)) return true;
            // press: paused at once; held there, the cursor runs back or forth - the further from the cursor, the
            // faster; let go without moving: the cursor glides to the time pressed (a mark: its trigger), which comes
            // to the middle; dragged: the traces follow the hand
            if (kind == LivePointer.Down && button == 0 && plot.Contains(p))
            {
                dragFrom = double.IsNaN(live.Cursor) ? end : live.Cursor;
                dragX = p.x;
                dragged = false;
                // what is under the pointer is read now, as it is drawn: once paused the span slides (the cursor
                // goes to the middle), and read at the release the time would be another
                pressedTime = start + (p.x - plot.x) / plot.width * span;
                pressedIfo = DetectorAt(p) ?? live.detector;
                pressedHit = null;
                double nearest = double.MaxValue;
                foreach (LiveTrigger t in live.store.Between(start - 1, end + 1, pressedIfo))
                {
                    // on its mark (5 pixels either side), or anywhere over its length
                    double slack = 5.0 / plot.width * span;
                    if (pressedTime < Math.Min(t.t0, t.gps - slack) || pressedTime > Math.Max(t.t1, t.gps + slack)) continue;
                    double off0 = Math.Abs(t.gps - pressedTime);
                    if (off0 < nearest) { nearest = off0; pressedHit = t.id; }
                }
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
                    // in the lane pressed: its detector is the one shown from now on (its picture, its classification)
                    live.detector = pressedIfo ?? live.detector;
                    LiveTrigger hit = pressedHit != null ? live.store.Trigger(pressedHit) : null;
                    if (hit != null) { live.Select(hit.id); live.GlideTo(hit.gps); }
                    else live.GlideTo(pressedTime);
                }
                dragFrom = double.NaN;
                return true;
            }
            return false;
        }
    }
}
