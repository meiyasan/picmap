using System;
using System.IO;
using System.IO.Compression;

namespace Picmap.Live
{
    /// <summary>
    /// The test stream's pictures, made off Unity's thread: PNG written and read with no Unity call (8-bit RGB,
    /// RGBA read too), the noise of a significance plane, a glitch drawn as a stand-in, a real one pasted.
    /// Pictures are RGB bytes, row-major, the top row first.
    /// </summary>
    public static class LiveTestPictures
    {
        public const int Rows = 256, Cols = 128;
        public const double FLo = 1.0, FHi = 8192.0;

        // ---- PNG -------------------------------------------------------------------------------------------

        static uint[] crcTable;

        static uint Crc(byte[] kind, byte[] data)
        {
            if (crcTable == null)
            {
                var t = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    t[n] = c;
                }
                crcTable = t;
            }
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in kind) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (byte b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        static void BigEndian(Stream s, uint v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }

        static void Chunk(Stream s, string kind, byte[] data)
        {
            byte[] k = System.Text.Encoding.ASCII.GetBytes(kind);
            BigEndian(s, (uint)data.Length);
            s.Write(k, 0, 4);
            s.Write(data, 0, data.Length);
            BigEndian(s, Crc(k, data));
        }

        /// <summary>A PNG of w x h RGB pixels.</summary>
        public static byte[] Png(int w, int h, byte[] rgb)
        {
            // the rows, each after its filter byte (none), deflated in a zlib frame
            var raw = new MemoryStream(h * (w * 3 + 1));
            for (int y = 0; y < h; y++) { raw.WriteByte(0); raw.Write(rgb, y * w * 3, w * 3); }
            byte[] rows = raw.ToArray();
            var z = new MemoryStream();
            z.WriteByte(0x78); z.WriteByte(0x9C);
            using (var d = new DeflateStream(z, CompressionLevel.Fastest, true)) d.Write(rows, 0, rows.Length);
            uint a = 1, b = 0;
            foreach (byte x in rows) { a = (a + x) % 65521; b = (b + a) % 65521; }
            BigEndian(z, (b << 16) | a);

            var png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
            var ihdr = new MemoryStream();
            BigEndian(ihdr, (uint)w); BigEndian(ihdr, (uint)h);
            ihdr.Write(new byte[] { 8, 2, 0, 0, 0 }, 0, 5);
            Chunk(png, "IHDR", ihdr.ToArray());
            Chunk(png, "IDAT", z.ToArray());
            Chunk(png, "IEND", new byte[0]);
            return png.ToArray();
        }

        static uint ReadBig(byte[] d, int at) { return (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]); }

        /// <summary>An 8-bit RGB or RGBA PNG, not interlaced, as RGB bytes; null when it is not one.</summary>
        public static byte[] ReadPng(byte[] data, out int w, out int h)
        {
            w = h = 0;
            int kind = 0, at = 8;
            var idat = new MemoryStream();
            while (at + 8 <= data.Length)
            {
                int n = (int)ReadBig(data, at);
                string tag = System.Text.Encoding.ASCII.GetString(data, at + 4, 4);
                if (tag == "IHDR")
                {
                    w = (int)ReadBig(data, at + 8);
                    h = (int)ReadBig(data, at + 12);
                    int depth = data[at + 16];
                    kind = data[at + 17];
                    if (depth != 8 || (kind != 2 && kind != 6) || data[at + 20] != 0) return null;
                }
                else if (tag == "IDAT") idat.Write(data, at + 8, n);
                at += 12 + n;
            }
            int bpp = kind == 2 ? 3 : 4, stride = w * bpp;
            byte[] z = idat.ToArray();
            byte[] raw;
            using (var src = new MemoryStream(z, 2, z.Length - 2))             // past the zlib header
            using (var inflate = new DeflateStream(src, CompressionMode.Decompress))
            using (var o = new MemoryStream())
            {
                inflate.CopyTo(o);
                raw = o.ToArray();
            }
            byte[] outRgb = new byte[w * h * 3];
            byte[] prev = new byte[stride], line = new byte[stride];
            for (int y = 0; y < h; y++)
            {
                int f = raw[y * (stride + 1)];
                Buffer.BlockCopy(raw, y * (stride + 1) + 1, line, 0, stride);
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? line[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    if (f == 1) line[i] = (byte)(line[i] + a);
                    else if (f == 2) line[i] = (byte)(line[i] + b);
                    else if (f == 3) line[i] = (byte)(line[i] + (a + b) / 2);
                    else if (f == 4)
                    {
                        int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
                        line[i] = (byte)(line[i] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                    }
                }
                for (int x = 0; x < w; x++)
                    for (int p = 0; p < 3; p++) outRgb[(y * w + x) * 3 + p] = line[x * bpp + p];
                byte[] t = prev; prev = line; line = t;
            }
            return outRgb;
        }

        // ---- noise and glitches ----------------------------------------------------------------------------

        static readonly byte[] NoiseTable = MakeNoiseTable();

        static byte[] MakeNoiseTable()
        {
            var t = new byte[256];
            for (int b = 0; b < 256; b++) t[b] = (byte)(int)(25 * Math.Pow(b / 255.0, 4));
            return t;
        }

        /// <summary>Noise as the significance planes look on Gaussian noise: mostly below 20, now and then a speck.</summary>
        public static byte[] Noise(int w, int h, int seed)
        {
            var rnd = new Random(seed);
            byte[] pix = new byte[w * h * 3];
            rnd.NextBytes(pix);
            for (int i = 0; i < pix.Length; i++) pix[i] = NoiseTable[pix[i]];
            return pix;
        }

        /// <summary>The row of frequency f on the log axis, row 0 the highest.</summary>
        public static double RowOf(double f, int rows = Rows)
        {
            f = Math.Min(Math.Max(f, FLo), FHi);
            return (rows - 1) * Math.Log(FHi / f) / Math.Log(FHi / FLo);
        }

        /// <summary>The colour plane each drawn shape lives in: blip R, line G, arch B.</summary>
        public static int PlaneOf(string shape) { return shape == "blip" ? 0 : shape == "line" ? 1 : 2; }

        /// <summary>A stand-in shape from a class's name.</summary>
        public static string ShapeOf(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            foreach (string k in new[] { "scatter", "low_freq", "low frequency", "arch", "wandering" }) if (n.Contains(k)) return "arch";
            foreach (string k in new[] { "line", "whistle", "violin", "harmonic", "ripple", "power", "air_comp", "air comp" }) if (n.Contains(k)) return "line";
            return "blip";
        }

        /// <summary>A drawn glitch into an RGB picture covering tFrom..tTo (s) and the whole band.</summary>
        public static void Draw(byte[] pix, int w, int h, LiveTestGlitch g, double tFrom, double tTo, double strength = 1.0)
        {
            int plane = PlaneOf(g.Shape);
            double span = tTo - tFrom;
            void Put(int x, int y, double v, int p)
            {
                if (x < 0 || x >= w || y < 0 || y >= h) return;
                int k = (y * w + x) * 3 + p;
                int val = Math.Min(255, (int)(v * strength));
                if (val > pix[k]) pix[k] = (byte)val;
            }
            int X(double t) { return (int)((t - tFrom) / span * w); }
            int Y(double f) { return (int)RowOf(f, h); }
            if (g.Shape == "blip")
            {
                int x0 = X(g.Gps), half = Math.Max(1, (int)(g.Dur / span * w / 2));
                for (int y = Y(g.FHi); y <= Y(g.FLo); y++)
                    for (int x = x0 - half; x <= x0 + half; x++)
                    {
                        Put(x, y, 230 - 60.0 * Math.Abs(x - x0) / (half + 1), plane);
                        Put(x, y, 90, (plane + 1) % 3);
                    }
            }
            else if (g.Shape == "chirp")
            {
                // an inspiral: one rising track, in all three planes (white), brighter toward the merger
                int steps = Math.Max(16, 4 * (X(g.T1) - X(g.T0)));
                for (int s = 0; s <= steps; s++)
                {
                    double u = (double)s / steps, t = g.T0 + u * (g.T1 - g.T0);
                    int x = X(t), y = Y(ChirpF(g, t));
                    for (int dy = -1; dy <= 1; dy++)
                        for (int p = 0; p < 3; p++) Put(x, y + dy, 120 + 120 * u - 40 * Math.Abs(dy), p);
                }
            }
            else if (g.Shape == "line")
            {
                int y0 = Y(Math.Sqrt(g.FLo * g.FHi));
                for (int x = X(g.T0); x <= X(g.T1); x++)
                    for (int dy = -1; dy <= 1; dy++) Put(x, y0 + dy, 210 - 70 * Math.Abs(dy), plane);
            }
            else
            {
                int steps = Math.Max(8, X(g.T1) - X(g.T0));
                for (int s = 0; s <= steps; s++)
                {
                    double u = (double)s / steps;
                    double f = g.FLo * Math.Pow(g.FHi / g.FLo, Math.Sin(Math.PI * u));
                    int x = X(g.T0 + u * (g.T1 - g.T0)), y = Y(f);
                    for (int dy = -2; dy <= 2; dy++) Put(x, y + dy, 200 - 40 * Math.Abs(dy), plane);
                }
            }
        }

        /// <summary>An injected inspiral's frequency at time t: rising as (time to merger)^(-3/8), from FLo at its
        /// start to FHi at the merger.</summary>
        public static double ChirpF(LiveTestGlitch g, double t)
        {
            double u = Math.Min(1.0, Math.Max(0.0, (t - g.T0) / (g.T1 - g.T0)));
            double k = 1.0 - Math.Pow(g.FLo / g.FHi, 8.0 / 3.0);
            return g.FLo * Math.Pow(Math.Max(1e-6, 1.0 - u * k), -3.0 / 8.0);
        }

        /// <summary>The window's edges faded out (a Tukey window over 15 % each side): no seam where it ends.</summary>
        public static double Fade(int vx)
        {
            double edge = 0.15 * 128, d = Math.Min(vx + 0.5, 128 - vx - 0.5);
            return d >= edge ? 1.0 : 0.5 - 0.5 * Math.Cos(Math.PI * d / edge);
        }

        /// <summary>A real glitch's 1 s view (centred on its peak) into the 1 s tile starting at t0, where they overlap.</summary>
        public static void Paste(byte[] tile, double t0, LiveTestGlitch g)
        {
            for (int x = 0; x < Cols; x++)
            {
                int vx = (int)Math.Floor(((t0 + (x + 0.5) / Cols) - (g.Gps - 0.5)) * 128);
                if (vx < 0 || vx >= 128) continue;
                double w = Fade(vx);
                for (int r = 0; r < Rows; r++)
                {
                    int src = ((r * 128 / Rows) * 512 + 128 + vx) * 3, k = (r * Cols + x) * 3;
                    for (int p = 0; p < 3; p++)
                    {
                        int v = (int)(g.Rgb[src + p] * w);
                        if (v > tile[k + p]) tile[k + p] = (byte)v;
                    }
                }
            }
        }
    }

    /// <summary>A glitch of the test stream: drawn from a class's shape, or a real reference glitch's strip.</summary>
    public sealed class LiveTestGlitch
    {
        public string Shape = "blip";
        public double Gps, Dur, T0, T1, FLo, FHi, S;
        public bool Real;
        public int Row = -1;
        public byte[] Png, Rgb;                 // a real one's strip as stored, and its 512 x 128 RGB
        public double[][] Amp;                  // a real one's amplitude above the noise per beta, per view column
        public double Amp0;                     // an injected wave's strength at its start
        public bool Wave;                       // an injected gravitational wave: every detector sees it

        public LiveTestGlitch Copy() { return (LiveTestGlitch)MemberwiseClone(); }
    }
}
