using RootView.Physics;
using RootView.Plots;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// Draws a histogram the way ROOT draws one: a frame with ticks at round numbers, one quantity
    /// as a stepped outline ("HIST") with its statistics in a box, two as coloured cells ("COLZ")
    /// with the colour scale beside them.
    ///
    /// Drawn with Unity's immediate-mode GUI, so the same code serves an editor window and a panel
    /// over the game. A two-dimensional histogram's cells are a small texture, made again only when
    /// the histogram's <see cref="IHistogram.Version"/> has changed.
    /// </summary>
    public sealed class PlotPainter
    {
        public Color Background = new Color(1f, 1f, 1f, 1f);
        public Color Ink = new Color(0.05f, 0.05f, 0.05f, 1f);
        /// <summary>The outline's colour: ROOT's default for histograms is its colour 602.</summary>
        public Color Line = new Color(0f, 0f, 0.6f, 1f);
        public bool LogY;
        /// <summary>A two-dimensional histogram's colours on a logarithmic scale, from its smallest content above zero to its largest.</summary>
        public bool LogZ;
        public bool Statistics = true;

        /// <summary>A curve drawn over a one-dimensional histogram: a fit's, as points in the axis' own units.</summary>
        public sealed class Curve
        {
            public double[] X = new double[0], Y = new double[0];
            /// <summary>Lines written in a box of its own: the fit's formula, chi-square and parameters.</summary>
            public string[] Lines = new string[0];
            public Color Colour = new Color(0.85f, 0.1f, 0.1f, 1f);
        }

        /// <summary>The curve drawn over the histogram, or null.</summary>
        public Curve Fit;

        private static Texture2D white;
        private Texture2D cells;
        private long cellsVersion = -1;
        private bool cellsLog;
        private IHistogram cellsOf;
        /// <summary>One of several histograms drawn in the same frame: its outline in its colour, named in the legend.</summary>
        public sealed class Series
        {
            public Hist1D Histogram;
            public Color Colour = Color.black;
            public string Name = string.Empty;
        }

        /// <summary>
        /// Histograms to draw in place of the one handed to <see cref="Draw"/>, all on its axes
        /// (the same binning): for comparing — the generator's against the reconstruction's. The
        /// frame is as tall as the tallest of them. Null or empty: the one histogram, as ever.
        /// </summary>
        public System.Collections.Generic.List<Series> Overlays;

        private GUIStyle small, title, right;

        // The text keeps its ink whatever the pointer does: the skin's label pales under it (hover).
        private void InkEvery(GUIStyle style)
        {
            style.normal.textColor = style.hover.textColor = style.active.textColor = style.focused.textColor = Ink;
            style.onNormal.textColor = style.onHover.textColor = style.onActive.textColor = style.onFocused.textColor = Ink;
        }

        private static Texture2D White
        {
            get
            {
                if (white == null)
                {
                    white = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                    white.SetPixel(0, 0, Color.white);
                    white.Apply();
                }
                return white;
            }
        }

        private static void Fill(Rect area, Color colour)
        {
            Color was = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(area, White);
            GUI.color = was;
        }

        private static void Horizontal(float x0, float x1, float y, Color colour, float thick = 1f) => Fill(new Rect(Mathf.Min(x0, x1), y - 0.5f * thick, Mathf.Abs(x1 - x0), thick), colour);
        private static void Vertical(float x, float y0, float y1, Color colour, float thick = 1f) => Fill(new Rect(x - 0.5f * thick, Mathf.Min(y0, y1), thick, Mathf.Abs(y1 - y0)), colour);

        /// <summary>Where the frame was last drawn, and what its axes ran over: for checking a drawing against its histogram.</summary>
        public Rect LastFrame { get; private set; }
        public double LastTop { get; private set; }

        private Hist3D projectionOf;
        private long projectionVersion = -1;
        private Hist2D projection;

        public void Draw(Rect area, IHistogram histogram)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint || histogram == null) return;
            if (small == null)
            {
                small = new GUIStyle(GUI.skin.label) { fontSize = 9, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow, wordWrap = false };
                right = new GUIStyle(small) { alignment = TextAnchor.MiddleRight };
                title = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow };
            }
            InkEvery(small); InkEvery(right); InkEvery(title);
            Fill(area, Background);
            // Three dimensions drawn flat: the x–y projection, as ROOT's TH3::Project3D("yx") would be.
            if (histogram.Dimensions == 3 && histogram is Hist3D cube)
            {
                if (projectionOf != cube || projectionVersion != cube.Version)
                {
                    projection = cube.ProjectionXY();
                    projection.Title = cube.Title + "  (summed over " + (string.IsNullOrEmpty(cube.ZLabel) ? "z" : RootText.Plain(cube.ZLabel)) + ")";
                    projectionOf = cube;
                    projectionVersion = cube.Version;
                }
                histogram = projection;
            }
            bool two = histogram.Dimensions == 2;
            var frame = new Rect(area.x + 46, area.y + 26, area.width - 46 - (two ? 52 : 12), area.height - 26 - 34);
            if (frame.width < 20 || frame.height < 20) return;
            LastFrame = frame;
            GUI.Label(new Rect(frame.x, area.y + 2, frame.width, 16), histogram.Title, title);

            Binning xb = histogram.X;
            double top;
            if (two)
            {
                top = histogram.Maximum;
                DrawCells(frame, histogram, top);
                YAxis(frame, histogram.Y.Low, histogram.Y.High, false);
                // The colour scale.
                // (Drawn as a column of slices: a picture turned on its side is clipped by the
                // window as if it had not been turned, and came out cut off.)
                var bar = new Rect(frame.xMax + 6, frame.y, 10, frame.height);
                const int slices = 64;
                for (int k = 0; k < slices; k++)
                    Fill(new Rect(bar.x, bar.yMax - (k + 1) * bar.height / slices, bar.width, bar.height / slices + 0.5f), RootPalette.Sample((k + 0.5f) / slices));
                if (LogZ && top > 0 && cellsLowest > 0 && cellsLowest < top)
                {
                    // as the cells: from the smallest filled bin to the largest, a power of ten a tick
                    double low = System.Math.Log10(cellsLowest), high = System.Math.Log10(top);
                    for (int power = (int)System.Math.Ceiling(low - 1e-9); power <= (int)System.Math.Floor(high + 1e-9); power++)
                    {
                        float y = frame.yMax - (float)((power - low) / System.Math.Max(1e-9, high - low)) * frame.height;
                        string text = power >= 0 && power <= 4 ? System.Math.Pow(10, power).ToString("0") : "1e" + power;
                        GUI.Label(new Rect(bar.xMax + 2, y - 7, 34, 14), text, new GUIStyle(small) { alignment = TextAnchor.MiddleLeft });
                    }
                }
                else
                {
                    double step = AxisTicks.Step(0, top > 0 ? top : 1, 4);
                    for (double tick = 0; tick <= (top > 0 ? top : 1) * 1.0001; tick += step)
                    {
                        float y = frame.yMax - (float)(tick / (top > 0 ? top : 1)) * frame.height;
                        GUI.Label(new Rect(bar.xMax + 2, y - 7, 34, 14), AxisTicks.Label(tick, step), new GUIStyle(small) { alignment = TextAnchor.MiddleLeft });
                    }
                }
            }
            else
            {
                // ROOT leaves a twentieth of headroom above the tallest bin.
                bool several = Overlays != null && Overlays.Count > 0;
                double most = histogram.Maximum;
                if (several)
                {
                    most = 0;
                    foreach (Series series in Overlays) most = System.Math.Max(most, series.Histogram.Maximum);
                }
                top = most > 0 ? most * 1.05 : 1;
                double bottom = 0;
                if (LogY)
                {
                    top = most > 0 ? Mathf.Pow(10f, Mathf.Ceil(Mathf.Log10((float)most) + 0.02f)) : 10;
                    bottom = most > 0 ? System.Math.Min(0.5, top * 1e-4) : 0.1;
                }
                float Height(double value)
                {
                    if (!LogY) return (float)(value / top) * frame.height;
                    if (value <= bottom) return 0f;
                    return (float)((System.Math.Log10(value) - System.Math.Log10(bottom)) / (System.Math.Log10(top) - System.Math.Log10(bottom))) * frame.height;
                }
                float binWidth = frame.width / xb.Bins;
                void Outline(IHistogram drawn, Color line, float fill)
                {
                    float previous = 0f;
                    for (int bin = 0; bin < xb.Bins; bin++)
                    {
                        float height = Mathf.Min(Height(drawn.Content(bin)), frame.height);
                        float x0 = frame.x + bin * binWidth, yTop = frame.yMax - height;
                        if (fill > 0f) Fill(new Rect(x0, yTop, binWidth, height), new Color(line.r, line.g, line.b, fill));
                        Horizontal(x0, x0 + binWidth, yTop, line, 1.5f);
                        Vertical(x0, frame.yMax - previous, yTop, line, 1.5f);
                        previous = height;
                    }
                    Vertical(frame.xMax, frame.yMax - previous, frame.yMax, line, 1.5f);
                }
                if (several)
                    foreach (Series series in Overlays)
                    {
                        if (series.Histogram.Entries > 0) Outline(series.Histogram, series.Colour, 0.06f);
                    }
                else Outline(histogram, Line, 0.10f);
                YAxis(frame, bottom, top, LogY);
                if (Fit != null && Fit.X.Length > 1)
                {
                    // The curve, on the same scales, kept inside the frame.
                    Vector2 At(int k) => new Vector2(frame.x + (float)((Fit.X[k] - xb.Low) / (xb.High - xb.Low)) * frame.width,
                                                     frame.yMax - Mathf.Clamp(Height(Fit.Y[k]), 0f, frame.height));
                    for (int k = 1; k < Fit.X.Length && k < Fit.Y.Length; k++)
                    {
                        if (Fit.X[k] < xb.Low || Fit.X[k - 1] > xb.High) continue;
                        Segment(At(k - 1), At(k), Fit.Colour, 2f, frame);
                    }
                    if (Fit.Lines.Length > 0)
                    {
                        float boxHeight = 4 + 13 * Fit.Lines.Length;
                        var fitBox = new Rect(frame.xMax - 164, frame.y + (Statistics ? 52 : 4), 160, boxHeight);
                        Fill(fitBox, Background);
                        Horizontal(fitBox.x, fitBox.xMax, fitBox.y, Ink);
                        Horizontal(fitBox.x, fitBox.xMax, fitBox.yMax, Ink);
                        Vertical(fitBox.x, fitBox.y, fitBox.yMax, Ink);
                        Vertical(fitBox.xMax, fitBox.y, fitBox.yMax, Ink);
                        var fitText = new GUIStyle(small) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
                        for (int i = 0; i < Fit.Lines.Length; i++) GUI.Label(new Rect(fitBox.x + 4, fitBox.y + 2 + 13 * i, fitBox.width - 8, 13), Fit.Lines[i], fitText);
                    }
                }
                if (several)
                {
                    // In place of the statistics box: each histogram by name, in its colour, with its entries and mean.
                    float boxWidth = Mathf.Min(214f, frame.width - 8f);
                    var legend = new Rect(frame.xMax - boxWidth - 4, frame.y + 4, boxWidth, 4 + 13 * Overlays.Count);
                    Fill(legend, Background);
                    Horizontal(legend.x, legend.xMax, legend.y, Ink);
                    Horizontal(legend.x, legend.xMax, legend.yMax, Ink);
                    Vertical(legend.x, legend.y, legend.yMax, Ink);
                    Vertical(legend.xMax, legend.y, legend.yMax, Ink);
                    var leftText = new GUIStyle(small) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
                    for (int i = 0; i < Overlays.Count; i++)
                    {
                        Series series = Overlays[i];
                        float y = legend.y + 2 + 13 * i;
                        Horizontal(legend.x + 4, legend.x + 20, y + 6.5f, series.Colour, 2.5f);
                        bool any = series.Histogram.Entries > 0;
                        GUI.Label(new Rect(legend.x + 24, y, 82, 13), series.Name, leftText);
                        GUI.Label(new Rect(legend.x + 104, y, legend.width - 108, 13), any ? series.Histogram.Entries.ToString("N0") + "   mean " + series.Histogram.Mean.ToString("G4") : "none in this event", right);
                    }
                }
                else if (Statistics && histogram is Hist1D one)
                {
                    var box = new Rect(frame.xMax - 104, frame.y + 4, 100, 44);
                    Fill(box, Background);
                    Horizontal(box.x, box.xMax, box.y, Ink);
                    Horizontal(box.x, box.xMax, box.yMax, Ink);
                    Vertical(box.x, box.y, box.yMax, Ink);
                    Vertical(box.xMax, box.y, box.yMax, Ink);
                    var left = new GUIStyle(small) { alignment = TextAnchor.MiddleLeft };
                    string[] names = { "Entries", "Mean", "Std Dev" };
                    string[] values = { one.Entries.ToString("0"), one.Mean.ToString("G4"), one.StdDev.ToString("G4") };
                    for (int i = 0; i < 3; i++)
                    {
                        GUI.Label(new Rect(box.x + 4, box.y + 2 + 13 * i, 50, 13), names[i], left);
                        GUI.Label(new Rect(box.x + 44, box.y + 2 + 13 * i, 52, 13), values[i], right);
                    }
                }
            }
            LastTop = top;

            // The frame and the x axis.
            Horizontal(frame.x, frame.xMax, frame.y, Ink);
            Horizontal(frame.x, frame.xMax, frame.yMax, Ink);
            Vertical(frame.x, frame.y, frame.yMax, Ink);
            Vertical(frame.xMax, frame.y, frame.yMax, Ink);
            double xStep = AxisTicks.Step(xb.Low, xb.High, Mathf.Max(3, (int)(frame.width / 60f)));
            for (double tick = AxisTicks.First(xb.Low, xStep); tick <= xb.High + 1e-9 * xStep; tick += xStep)
            {
                float x = frame.x + (float)((tick - xb.Low) / (xb.High - xb.Low)) * frame.width;
                Vertical(x, frame.yMax - 5, frame.yMax, Ink);
                GUI.Label(new Rect(x - 30, frame.yMax + 1, 60, 12), AxisTicks.Label(tick, xStep), small);
            }
            GUI.Label(new Rect(frame.x, frame.yMax + 14, frame.width, 14), RootText.Plain(histogram.XLabel), new GUIStyle(small) { alignment = TextAnchor.UpperRight, fontSize = 10 });
            if (!string.IsNullOrEmpty(histogram.YLabel))
                GUI.Label(new Rect(area.x + 4, area.y + 2, frame.x - area.x + 60, 14), RootText.Plain(histogram.YLabel), new GUIStyle(small) { alignment = TextAnchor.UpperLeft, fontSize = 10 });
        }

        // A straight line between two points. Immediate-mode GUI draws upright rectangles only, so
        // the line is a thin one turned about one of its ends — the end from which the unturned
        // rectangle stays inside `within`, because clipping is done before the turn.
        private static void Segment(Vector2 a, Vector2 b, Color colour, float thick, Rect within)
        {
            float length = Vector2.Distance(a, b);
            if (length < 0.5f) return;
            Vector2 from = a, to = b;
            bool forward = from.x + length <= within.xMax;
            if (!forward && to.x + length <= within.xMax)
            {
                from = b;
                to = a;
                forward = true;
            }
            float angle = Mathf.Atan2(to.y - from.y, to.x - from.x) * Mathf.Rad2Deg;
            Matrix4x4 was = GUI.matrix;
            if (forward)
            {
                GUIUtility.RotateAroundPivot(angle, from);
                Fill(new Rect(from.x, from.y - 0.5f * thick, length, thick), colour);
            }
            else
            {
                // Laid out to the left of its end and turned half a turn further.
                GUIUtility.RotateAroundPivot(angle + 180f, from);
                Fill(new Rect(from.x - length, from.y - 0.5f * thick, length, thick), colour);
            }
            GUI.matrix = was;
        }

        /// <summary>
        /// Draws a spider plot: an axis for each quantity round a centre, every item a closed line
        /// through its values, their average a heavier one. <paramref name="colourOf"/> gives an
        /// item's colour by its index in the event (null: the painter's line colour).
        /// </summary>
        public void Draw(Rect area, SpiderPlot spider, System.Func<int, Color> colourOf = null)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint || spider == null) return;
            if (small == null)
            {
                small = new GUIStyle(GUI.skin.label) { fontSize = 9, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow, wordWrap = false };
                right = new GUIStyle(small) { alignment = TextAnchor.MiddleRight };
                title = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow };
            }
            InkEvery(small); InkEvery(right); InkEvery(title);
            Fill(area, Background);
            // To one side: the first axis' name is at the top, in the middle.
            GUI.Label(new Rect(area.x + 6, area.y + 2, area.width - 12, 16), spider.Definition.Name, new GUIStyle(title) { alignment = TextAnchor.UpperLeft });
            int n = spider.Axes.Count;
            if (n < 3) return;
            var centre = new Vector2(area.center.x, area.y + 22 + 0.5f * (area.height - 22 - 8));
            float radius = Mathf.Min(0.5f * (area.height - 22 - 8) - 16f, 0.5f * area.width - 90f);
            if (radius < 20f) return;
            LastFrame = new Rect(centre.x - radius, centre.y - radius, 2 * radius, 2 * radius);
            Vector2 Direction(int axis)
            {
                float angle = (90f - 360f * axis / n) * Mathf.Deg2Rad; // the first axis up, then clockwise
                return new Vector2(Mathf.Cos(angle), -Mathf.Sin(angle));
            }
            // The web: rings at a quarter, a half, three quarters and the whole, and the axes.
            var web = new Color(Ink.r, Ink.g, Ink.b, 0.22f);
            for (int ring = 1; ring <= 4; ring++)
                for (int a = 0; a < n; a++)
                    Segment(centre + Direction(a) * radius * ring / 4f, centre + Direction((a + 1) % n) * radius * ring / 4f, ring == 4 ? new Color(Ink.r, Ink.g, Ink.b, 0.6f) : web, 1f, area);
            for (int a = 0; a < n; a++)
            {
                Vector2 d = Direction(a);
                Segment(centre, centre + d * radius, new Color(Ink.r, Ink.g, Ink.b, 0.6f), 1f, area);
                Quantity quantity = spider.Axes[a];
                string name = RootText.Plain(quantity.AxisLabel);
                string range = spider.Selected > 0 ? $"{spider.Low[a]:G3} … {spider.High[a]:G3}" : string.Empty;
                Vector2 at = centre + d * (radius + 6f);
                var anchor = Mathf.Abs(d.x) < 0.3f ? TextAnchor.MiddleCenter : d.x > 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
                var box = new Rect(anchor == TextAnchor.MiddleLeft ? at.x : anchor == TextAnchor.MiddleRight ? at.x - 84 : at.x - 42, at.y - 12 + (d.y < -0.3f ? -8 : d.y > 0.3f ? 8 : 0), 84, 24);
                GUI.Label(box, name + "\n" + range, new GUIStyle(small) { alignment = anchor, fontSize = 9 });
            }
            // Every item reached, then their average over them.
            int drawn = Mathf.Min(spider.Filled, 300);
            for (int i = spider.Filled - drawn; i < spider.Filled; i++)
            {
                double[] values = spider.Values(i);
                Color colour = colourOf != null ? colourOf(spider.Item(i)) : Line;
                colour.a = Mathf.Clamp(6f / Mathf.Max(6, drawn), 0.25f, 0.9f);
                for (int a = 0; a < n; a++)
                {
                    int b = (a + 1) % n;
                    Segment(centre + Direction(a) * radius * (float)spider.Along(a, values[a]), centre + Direction(b) * radius * (float)spider.Along(b, values[b]), colour, 1.2f, area);
                }
            }
            if (spider.Filled > 0 && spider.Mean.Length == n)
                for (int a = 0; a < n; a++)
                {
                    int b = (a + 1) % n;
                    Segment(centre + Direction(a) * radius * (float)spider.Along(a, spider.Mean[a]), centre + Direction(b) * radius * (float)spider.Along(b, spider.Mean[b]), Ink, 2.5f, area);
                }
            GUI.Label(new Rect(area.x + 6, area.yMax - 16, area.width - 12, 14), $"{spider.Filled} of {spider.Selected}; the heavy line is their average", new GUIStyle(small) { alignment = TextAnchor.MiddleLeft });
        }

        private void YAxis(Rect frame, double low, double high, bool log)
        {
            if (log)
            {
                for (double decade = System.Math.Pow(10, System.Math.Ceiling(System.Math.Log10(low))); decade <= high * 1.0001; decade *= 10)
                {
                    float y = frame.yMax - (float)((System.Math.Log10(decade) - System.Math.Log10(low)) / (System.Math.Log10(high) - System.Math.Log10(low))) * frame.height;
                    Horizontal(frame.x, frame.x + 5, y, Ink);
                    GUI.Label(new Rect(frame.x - 36, y - 7, 32, 14), decade.ToString("0.##E+0", System.Globalization.CultureInfo.InvariantCulture), right);
                }
                return;
            }
            double step = AxisTicks.Step(low, high, Mathf.Max(3, (int)(frame.height / 34f)));
            for (double tick = AxisTicks.First(low, step); tick <= high + 1e-9 * step; tick += step)
            {
                float y = frame.yMax - (float)((tick - low) / (high - low)) * frame.height;
                Horizontal(frame.x, frame.x + 5, y, Ink);
                GUI.Label(new Rect(frame.x - 36, y - 7, 32, 14), AxisTicks.Label(tick, step), right);
            }
        }

        // One texel a cell, through the palette; an empty cell is left the background's colour, as COLZ does.
        // the smallest filled bin's content, which the log colour scale starts at
        private double cellsLowest;

        private void DrawCells(Rect frame, IHistogram histogram, double top)
        {
            int nx = histogram.X.Bins, ny = histogram.Y.Bins;
            if (cells == null || cells.width != nx || cells.height != ny)
            {
                if (cells != null) Object.DestroyImmediate(cells);
                cells = new Texture2D(nx, ny, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                cellsVersion = -1;
            }
            if (cellsVersion != histogram.Version || !ReferenceEquals(cellsOf, histogram) || cellsLog != LogZ)
            {
                cellsLog = LogZ;
                double lowestPositive = double.MaxValue;
                if (LogZ)
                    for (int y = 0; y < ny; y++)
                        for (int x = 0; x < nx; x++) { double c = histogram.Content(x, y); if (c > 0 && c < lowestPositive) lowestPositive = c; }
                var pixels = new Color[nx * ny];
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        double content = histogram.Content(x, y);
                        float level = !LogZ ? (float)(content / top) : (float)((System.Math.Log10(content) - System.Math.Log10(lowestPositive)) / System.Math.Max(1e-9, System.Math.Log10(top) - System.Math.Log10(lowestPositive)));
                        pixels[y * nx + x] = content > 0 && top > 0 ? RootPalette.Sample(level) : Background;
                    }
                cells.SetPixels(pixels);
                cells.Apply(false);
                cellsVersion = histogram.Version;
                cellsOf = histogram;
                cellsLowest = lowestPositive == double.MaxValue ? 0 : lowestPositive;
            }
            GUI.DrawTexture(frame, cells, ScaleMode.StretchToFill);
        }
    }
}
