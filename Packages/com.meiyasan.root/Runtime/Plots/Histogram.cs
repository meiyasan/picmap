using System;

namespace RootView.Plots
{
    /// <summary>One axis of a histogram: equal bins between two edges, as ROOT's TAxis with fixed bins.</summary>
    [Serializable]
    public struct Binning
    {
        public int Bins;
        public double Low, High;

        public Binning(int bins, double low, double high)
        {
            Bins = Math.Max(1, bins);
            Low = low;
            High = high;
        }

        public double Width => (High - Low) / Bins;
        public double Centre(int bin) => Low + (bin + 0.5) * Width;
        public double Edge(int bin) => Low + bin * Width;

        /// <summary>
        /// The bin a value falls in, 0 to Bins - 1; -1 below the axis, Bins at or beyond its top —
        /// ROOT's rule: a bin holds its lower edge and not its upper. A value that is not a number
        /// counts as beyond the top, as in ROOT.
        ///
        /// The arithmetic is TAxis::FindFixBin's, step for step: the bin the division gives, then put
        /// right against that bin's own edges (low + width × bin), because the subtraction loses a
        /// value's last bits — −3e-15 on an axis from −300 has 300 + x = 300 exactly, and the division
        /// alone puts it above an edge at 0 that it lies below. (ROOT before this correction, and
        /// RootView until 2026-10-09, differed for such values; the comparison with the installed
        /// ROOT, bin for bin, is what says which rule that ROOT has.)
        /// </summary>
        public int Find(double value)
        {
            if (double.IsNaN(value)) return Bins;
            if (value < Low) return -1;
            if (!(value < High)) return Bins;
            double width = (High - Low) / Bins;
            int approx = (int)((value - Low) / width);
            return approx - (value < Low + width * approx ? 1 : 0) + (Low + width * (approx + 1) <= value ? 1 : 0);
        }
    }

    /// <summary>
    /// Something that can be drawn as a histogram, whoever filled it: one filled here as events
    /// play, or one ROOT made. <see cref="Version"/> changes whenever the contents do, so that a
    /// drawing is made again only then.
    /// </summary>
    public interface IHistogram
    {
        string Name { get; }
        string Title { get; }
        int Dimensions { get; }
        Binning X { get; }
        Binning Y { get; }
        Binning Z { get; }
        string XLabel { get; }
        string YLabel { get; }
        string ZLabel { get; }
        /// <summary>Content of a bin; for one dimension <paramref name="y"/> is 0, for one or two <paramref name="z"/> is 0.</summary>
        double Content(int x, int y = 0, int z = 0);
        double Error(int x, int y = 0, int z = 0);
        double Entries { get; }
        double Maximum { get; }
        long Version { get; }
    }

    /// <summary>A histogram of one quantity, filled as ROOT's TH1D is.</summary>
    public sealed class Hist1D : IHistogram
    {
        private readonly double[] sum, sum2; // [0] underflow, [1..n] bins, [n + 1] overflow: ROOT's numbering
        private double sumW, sumW2, sumWX, sumWX2;

        public string Name { get; set; }
        public string Title { get; set; }
        public string XLabel { get; set; } = string.Empty;
        public string YLabel { get; set; } = "entries";
        public string ZLabel => string.Empty;
        public Binning X { get; }
        public Binning Y => default;
        public Binning Z => default;
        public int Dimensions => 1;
        public double Entries { get; private set; }
        public long Version { get; private set; }

        public Hist1D(string name, Binning x)
        {
            Name = name;
            Title = name;
            X = x;
            sum = new double[x.Bins + 2];
            sum2 = new double[x.Bins + 2];
        }

        public void Fill(double value, double weight = 1)
        {
            int bin = X.Find(value) + 1;
            sum[bin] += weight;
            sum2[bin] += weight * weight;
            Entries++;
            // The statistics are of what is on the axis, as ROOT's are by default.
            if (bin >= 1 && bin <= X.Bins)
            {
                sumW += weight;
                sumW2 += weight * weight;
                sumWX += weight * value;
                sumWX2 += weight * value * value;
            }
            Version++;
        }

        public void Reset()
        {
            Array.Clear(sum, 0, sum.Length);
            Array.Clear(sum2, 0, sum2.Length);
            sumW = sumW2 = sumWX = sumWX2 = 0;
            Entries = 0;
            Version++;
        }

        /// <summary>Adds another histogram of the same binning into this one.</summary>
        public void Add(Hist1D other)
        {
            for (int i = 0; i < sum.Length; i++)
            {
                sum[i] += other.sum[i];
                sum2[i] += other.sum2[i];
            }
            sumW += other.sumW;
            sumW2 += other.sumW2;
            sumWX += other.sumWX;
            sumWX2 += other.sumWX2;
            Entries += other.Entries;
            Version++;
        }

        /// <summary>Takes back what <see cref="Add"/> of the same histogram put in.</summary>
        public void Subtract(Hist1D other)
        {
            for (int i = 0; i < sum.Length; i++)
            {
                sum[i] -= other.sum[i];
                sum2[i] -= other.sum2[i];
            }
            sumW -= other.sumW;
            sumW2 -= other.sumW2;
            sumWX -= other.sumWX;
            sumWX2 -= other.sumWX2;
            Entries -= other.Entries;
            Version++;
        }

        public double Content(int x, int y = 0, int z = 0) => sum[x + 1];
        public double Error(int x, int y = 0, int z = 0) => Math.Sqrt(sum2[x + 1]);
        public double Underflow => sum[0];
        public double Overflow => sum[X.Bins + 1];
        /// <summary>The sum of what is on the axis.</summary>
        public double Integral => sumW;
        public double Mean => sumW != 0 ? sumWX / sumW : 0;
        public double StdDev
        {
            get
            {
                if (sumW == 0) return 0;
                double mean = sumWX / sumW;
                return Math.Sqrt(Math.Abs(sumWX2 / sumW - mean * mean));
            }
        }

        public double Maximum
        {
            get
            {
                double most = 0;
                for (int i = 1; i <= X.Bins; i++) most = Math.Max(most, sum[i]);
                return most;
            }
        }
    }

    /// <summary>A histogram of two quantities, filled as ROOT's TH2D is.</summary>
    public sealed class Hist2D : IHistogram
    {
        private readonly double[] sum; // (x + 1) + (X.Bins + 2) * (y + 1): ROOT's global bin
        private double sumW, sumWX, sumWY;

        public string Name { get; set; }
        public string Title { get; set; }
        public string XLabel { get; set; } = string.Empty;
        public string YLabel { get; set; } = string.Empty;
        public string ZLabel => string.Empty;
        public Binning X { get; }
        public Binning Y { get; }
        public Binning Z => default;
        public int Dimensions => 2;
        public double Entries { get; private set; }
        public long Version { get; private set; }

        public Hist2D(string name, Binning x, Binning y)
        {
            Name = name;
            Title = name;
            X = x;
            Y = y;
            sum = new double[(x.Bins + 2) * (y.Bins + 2)];
        }

        public void Fill(double x, double y, double weight = 1)
        {
            int bx = X.Find(x) + 1, by = Y.Find(y) + 1;
            sum[bx + (X.Bins + 2) * by] += weight;
            Entries++;
            if (bx >= 1 && bx <= X.Bins && by >= 1 && by <= Y.Bins)
            {
                sumW += weight;
                sumWX += weight * x;
                sumWY += weight * y;
            }
            Version++;
        }

        public void Reset()
        {
            Array.Clear(sum, 0, sum.Length);
            sumW = sumWX = sumWY = 0;
            Entries = 0;
            Version++;
        }

        public void Add(Hist2D other)
        {
            for (int i = 0; i < sum.Length; i++) sum[i] += other.sum[i];
            sumW += other.sumW;
            sumWX += other.sumWX;
            sumWY += other.sumWY;
            Entries += other.Entries;
            Version++;
        }

        /// <summary>Takes back what <see cref="Add"/> of the same histogram put in.</summary>
        public void Subtract(Hist2D other)
        {
            for (int i = 0; i < sum.Length; i++) sum[i] -= other.sum[i];
            sumW -= other.sumW;
            sumWX -= other.sumWX;
            sumWY -= other.sumWY;
            Entries -= other.Entries;
            Version++;
        }

        public double Content(int x, int y = 0, int z = 0) => sum[x + 1 + (X.Bins + 2) * (y + 1)];
        public double Error(int x, int y = 0, int z = 0) => Math.Sqrt(Math.Abs(Content(x, y)));
        public double Integral => sumW;
        public double MeanX => sumW != 0 ? sumWX / sumW : 0;
        public double MeanY => sumW != 0 ? sumWY / sumW : 0;

        public double Maximum
        {
            get
            {
                double most = 0;
                for (int x = 0; x < X.Bins; x++)
                    for (int y = 0; y < Y.Bins; y++) most = Math.Max(most, Content(x, y));
                return most;
            }
        }
    }

    /// <summary>A histogram of three quantities, filled as ROOT's TH3D is.</summary>
    public sealed class Hist3D : IHistogram
    {
        private readonly double[] sum; // (x + 1) + (X.Bins + 2) * ((y + 1) + (Y.Bins + 2) * (z + 1)): ROOT's global bin
        private double sumW, sumWX, sumWY, sumWZ;

        public string Name { get; set; }
        public string Title { get; set; }
        public string XLabel { get; set; } = string.Empty;
        public string YLabel { get; set; } = string.Empty;
        public string ZLabel { get; set; } = string.Empty;
        public Binning X { get; }
        public Binning Y { get; }
        public Binning Z { get; }
        public int Dimensions => 3;
        public double Entries { get; private set; }
        public long Version { get; private set; }

        public Hist3D(string name, Binning x, Binning y, Binning z)
        {
            Name = name;
            Title = name;
            X = x;
            Y = y;
            Z = z;
            sum = new double[(x.Bins + 2) * (y.Bins + 2) * (z.Bins + 2)];
        }

        private int Global(int bx, int by, int bz) => bx + (X.Bins + 2) * (by + (Y.Bins + 2) * bz);

        public void Fill(double x, double y, double z, double weight = 1)
        {
            int bx = X.Find(x) + 1, by = Y.Find(y) + 1, bz = Z.Find(z) + 1;
            sum[Global(bx, by, bz)] += weight;
            Entries++;
            if (bx >= 1 && bx <= X.Bins && by >= 1 && by <= Y.Bins && bz >= 1 && bz <= Z.Bins)
            {
                sumW += weight;
                sumWX += weight * x;
                sumWY += weight * y;
                sumWZ += weight * z;
            }
            Version++;
        }

        public void Reset()
        {
            Array.Clear(sum, 0, sum.Length);
            sumW = sumWX = sumWY = sumWZ = 0;
            Entries = 0;
            Version++;
        }

        public void Add(Hist3D other)
        {
            for (int i = 0; i < sum.Length; i++) sum[i] += other.sum[i];
            sumW += other.sumW;
            sumWX += other.sumWX;
            sumWY += other.sumWY;
            sumWZ += other.sumWZ;
            Entries += other.Entries;
            Version++;
        }

        /// <summary>Takes back what <see cref="Add"/> of the same histogram put in.</summary>
        public void Subtract(Hist3D other)
        {
            for (int i = 0; i < sum.Length; i++) sum[i] -= other.sum[i];
            sumW -= other.sumW;
            sumWX -= other.sumWX;
            sumWY -= other.sumWY;
            sumWZ -= other.sumWZ;
            Entries -= other.Entries;
            Version++;
        }

        public double Content(int x, int y = 0, int z = 0) => sum[Global(x + 1, y + 1, z + 1)];
        public double Error(int x, int y = 0, int z = 0) => Math.Sqrt(Math.Abs(Content(x, y, z)));
        /// <summary>A bin by ROOT's global number, under- and overflows included: for checking against ROOT.</summary>
        public double ContentAt(int global) => sum[global];
        public int GlobalBins => sum.Length;
        public double Integral => sumW;
        public double MeanX => sumW != 0 ? sumWX / sumW : 0;
        public double MeanY => sumW != 0 ? sumWY / sumW : 0;
        public double MeanZ => sumW != 0 ? sumWZ / sumW : 0;

        public double Maximum
        {
            get
            {
                double most = 0;
                for (int x = 0; x < X.Bins; x++)
                    for (int y = 0; y < Y.Bins; y++)
                        for (int z = 0; z < Z.Bins; z++) most = Math.Max(most, Content(x, y, z));
                return most;
            }
        }

        /// <summary>The x–y projection (summed over z), for drawing flat.</summary>
        public Hist2D ProjectionXY()
        {
            var p = new Hist2D(Name, X, Y) { Title = Title, XLabel = XLabel, YLabel = YLabel };
            for (int x = 0; x < X.Bins; x++)
                for (int y = 0; y < Y.Bins; y++)
                {
                    double c = 0;
                    for (int z = 0; z < Z.Bins; z++) c += Content(x, y, z);
                    if (c != 0) p.Fill(X.Centre(x), Y.Centre(y), c);
                }
            return p;
        }
    }

    /// <summary>
    /// ROOT's drawing options, as a histogram's Draw call names them, those RootView draws: flat on
    /// a pad, or as a thing in the scene. Not every option fits every dimension.
    /// </summary>
    public static class DrawOptions
    {
        public const string Hist = "HIST", Errors = "E", Colz = "COLZ", Box = "BOX", Lego = "LEGO", Lego2 = "LEGO2", Surf = "SURF", Surf2 = "SURF2", Box2 = "BOX2", Scat = "SCAT";

        /// <summary>The options a histogram of so many dimensions can be drawn with, the flat ones first.</summary>
        public static string[] For(int dimensions)
        {
            switch (dimensions)
            {
                case 1: return new[] { Hist, Errors };
                case 2: return new[] { Colz, Box, Lego, Lego2, Surf, Surf2 };
                default: return new[] { Box, Box2, Scat };
            }
        }

        /// <summary>True for options drawn as objects in the scene (bars, surfaces, boxes), false for those drawn flat on a pad.</summary>
        public static bool IsSpatial(string option, int dimensions)
        {
            if (dimensions >= 3) return true;
            string o = (option ?? string.Empty).ToUpperInvariant();
            return o.StartsWith(Lego) || o.StartsWith(Surf);
        }

        /// <summary>The option, or the first that fits when it is empty or does not fit the dimensions.</summary>
        public static string Fit(string option, int dimensions)
        {
            string[] fits = For(dimensions);
            foreach (string f in fits)
                if (string.Equals(f, option, StringComparison.OrdinalIgnoreCase)) return f;
            return fits[0];
        }
    }

    /// <summary>Tick marks at round numbers, as an axis is expected to have: 1, 2 or 5 times a power of ten apart.</summary>
    public static class AxisTicks
    {
        /// <summary>The spacing of about <paramref name="wanted"/> ticks across a range.</summary>
        public static double Step(double low, double high, int wanted = 6)
        {
            double span = Math.Abs(high - low);
            if (!(span > 0) || double.IsInfinity(span)) return 1;
            double rough = span / Math.Max(1, wanted);
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double fraction = rough / power;
            double nice = fraction < 1.5 ? 1 : fraction < 3.5 ? 2 : fraction < 7.5 ? 5 : 10;
            return nice * power;
        }

        /// <summary>The first tick at or above <paramref name="low"/>.</summary>
        public static double First(double low, double step) => Math.Ceiling(low / step - 1e-9) * step;

        /// <summary>A tick's value as it is written: no more digits than the spacing needs.</summary>
        public static string Label(double value, double step)
        {
            if (Math.Abs(value) < step * 1e-6) return "0";
            int decimals = Math.Max(0, (int)Math.Ceiling(-Math.Log10(step) - 1e-9));
            double size = Math.Abs(value);
            if (size >= 1e5 || size < 1e-4) return value.ToString("0.##E+0", System.Globalization.CultureInfo.InvariantCulture);
            return value.ToString("F" + Math.Min(decimals, 8), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// ROOT writes axis titles in its own TLatex (#eta, p_{T}, #chi^{2}). Here they are shown as
    /// plain text: the Greek letters as themselves, short subscripts and superscripts in the
    /// characters Unicode has for them, and anything else left as it is.
    /// </summary>
    public static class RootText
    {
        private static readonly string[,] Greek =
        {
            { "#alpha", "α" }, { "#beta", "β" }, { "#gamma", "γ" }, { "#delta", "δ" }, { "#epsilon", "ε" }, { "#eta", "η" }, { "#theta", "θ" },
            { "#lambda", "λ" }, { "#mu", "μ" }, { "#nu", "ν" }, { "#pi", "π" }, { "#rho", "ρ" }, { "#sigma", "σ" }, { "#tau", "τ" }, { "#phi", "φ" },
            { "#chi", "χ" }, { "#psi", "ψ" }, { "#omega", "ω" }, { "#Delta", "Δ" }, { "#Sigma", "Σ" }, { "#Phi", "Φ" }, { "#Omega", "Ω" }, { "#pm", "±" }, { "#times", "×" },
        };

        private const string Digits = "0123456789", Sub = "₀₁₂₃₄₅₆₇₈₉", Super = "⁰¹²³⁴⁵⁶⁷⁸⁹";

        public static string Plain(string text)
        {
            if (string.IsNullOrEmpty(text) || (text.IndexOf('#') < 0 && text.IndexOf('{') < 0)) return text ?? string.Empty;
            for (int i = 0; i < Greek.GetLength(0); i++) text = text.Replace(Greek[i, 0], Greek[i, 1]);
            var plain = new System.Text.StringBuilder();
            for (int at = 0; at < text.Length; at++)
            {
                char c = text[at];
                if ((c == '_' || c == '^') && at + 1 < text.Length && text[at + 1] == '{')
                {
                    int close = text.IndexOf('}', at + 2);
                    if (close > 0)
                    {
                        string inside = text.Substring(at + 2, close - at - 2);
                        bool digits = inside.Length > 0;
                        foreach (char d in inside)
                            if (Digits.IndexOf(d) < 0) digits = false;
                        if (digits)
                            foreach (char d in inside) plain.Append((c == '_' ? Sub : Super)[Digits.IndexOf(d)]);
                        else plain.Append(c == '^' ? "^" : string.Empty).Append(inside); // p_{T} reads as pT
                        at = close;
                        continue;
                    }
                }
                plain.Append(c);
            }
            return plain.ToString();
        }
    }
}
