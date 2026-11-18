using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// A picture read from its file's bytes: PNG and JPEG by Unity, TIFF here. The TIFF of science and imaging is
    /// read whole: little or big endian; strips or tiles; uncompressed, LZW, Deflate or PackBits, with or without the
    /// horizontal predictor; 1 to 4 samples of 8, 16 or 32 bits, unsigned, signed or floating point; grey (either
    /// way round), RGB, RGBA or a palette. Samples deeper than 8 bits are stretched to 8 over the picture's own
    /// range, as a viewer shows them. Only the first page of a multi-page file is read.
    /// </summary>
    public static class PicmapImage
    {
        /// <summary>The extensions read: .png, .jpg, .jpeg, .tif, .tiff.</summary>
        public static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff" };

        /// <summary>True for a file name with one of those extensions.</summary>
        public static bool IsPicture(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            return Array.IndexOf(Extensions, e) >= 0;
        }

        /// <summary>True when the bytes are a TIFF ("II*\0" or "MM\0*").</summary>
        public static bool IsTiff(byte[] b)
        {
            return b != null && b.Length >= 8 && ((b[0] == 'I' && b[1] == 'I' && b[2] == 42 && b[3] == 0) || (b[0] == 'M' && b[1] == 'M' && b[2] == 0 && b[3] == 42));
        }

        /// <summary>The bytes into `tex` (resized to the picture): true when they were a picture.</summary>
        public static bool Load(Texture2D tex, byte[] data, bool readOnly = false)
        {
            if (!IsTiff(data)) return tex.LoadImage(data, readOnly);
            try
            {
                Color32[] px = Tiff(data, out int w, out int h);
                if (tex.width != w || tex.height != h || tex.format != TextureFormat.RGBA32) tex.Reinitialize(w, h, TextureFormat.RGBA32, false);
                tex.SetPixels32(px);
                tex.Apply(false, readOnly);
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---- TIFF ---------------------------------------------------------------------------------------------

        sealed class Reader
        {
            readonly byte[] b; readonly bool le;
            public Reader(byte[] bytes) { b = bytes; le = bytes[0] == 'I'; }
            public int U16(long at) { return le ? b[at] | b[at + 1] << 8 : b[at] << 8 | b[at + 1]; }
            public uint U32(long at) { return le ? (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24) : (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]); }
            public bool LittleEndian { get { return le; } }
            public byte[] Bytes { get { return b; } }
        }

        // a tag's values (SHORT or LONG, as many as it has)
        static uint[] Values(Reader r, long entry)
        {
            int type = r.U16(entry + 2);
            uint count = r.U32(entry + 4);
            int size = type == 3 ? 2 : type == 4 ? 4 : type == 1 ? 1 : 0;
            if (size == 0 || count > 1 << 26) return new uint[0];
            long at = size * count <= 4 ? entry + 8 : r.U32(entry + 8);
            var v = new uint[count];
            for (int k = 0; k < count; k++) v[k] = size == 2 ? (uint)r.U16(at + 2 * k) : size == 4 ? r.U32(at + 4 * k) : r.Bytes[at + k];
            return v;
        }

        static Color32[] Tiff(byte[] data, out int width, out int height)
        {
            var r = new Reader(data);
            long ifd = r.U32(4);
            int n = r.U16(ifd);
            var tags = new Dictionary<int, uint[]>();
            for (int k = 0; k < n; k++) { long e = ifd + 2 + 12 * k; tags[r.U16(e)] = Values(r, e); }
            uint One(int tag, uint or) { return tags.TryGetValue(tag, out uint[] v) && v.Length > 0 ? v[0] : or; }

            width = (int)One(256, 0); height = (int)One(257, 0);
            if (width <= 0 || height <= 0) throw new Exception("no size");
            int spp = (int)One(277, 1);
            int bits = (int)One(258, 1);
            int compression = (int)One(259, 1), photometric = (int)One(262, 1), planar = (int)One(284, 1);
            int predictor = (int)One(317, 1), format = (int)One(339, 1);
            if (bits != 1 && bits != 8 && bits != 16 && bits != 32) throw new Exception(bits + "-bit samples");
            int bytesPer = Math.Max(1, bits / 8);

            // the picture's samples, decoded block by block (strips, or tiles) into one array, row by row
            bool tiled = tags.ContainsKey(322);
            int bw = tiled ? (int)One(322, 0) : width, bh = tiled ? (int)One(323, 0) : (int)Math.Min(One(278, (uint)height), (uint)height);
            uint[] offsets = tiled ? tags[324] : tags[273], counts = tiled ? tags[325] : tags[279];
            int planes = planar == 2 ? spp : 1, perPixel = planar == 2 ? 1 : spp;
            int across = (width + bw - 1) / bw, down = (height + bh - 1) / bh;
            long rowBytes = bits == 1 ? (width + 7) / 8 : (long)width * spp * bytesPer;
            var raw = new byte[bits == 1 ? rowBytes * height : (long)width * height * spp * bytesPer];
            for (int p = 0; p < planes; p++)
                for (int by = 0; by < down; by++)
                    for (int bx = 0; bx < across; bx++)
                    {
                        int block = p * across * down + by * across + bx;
                        if (block >= offsets.Length) continue;
                        long blockRow = bits == 1 ? (bw + 7) / 8 : (long)bw * perPixel * bytesPer;
                        int rowsHere = tiled ? bh : Math.Min(bh, height - by * bh);
                        byte[] got = Decode(data, offsets[block], counts[block], compression, blockRow * rowsHere);
                        if (predictor == 2) Undo(got, blockRow, rowsHere, perPixel, bytesPer, r.LittleEndian);
                        else if (predictor == 3) throw new Exception("floating-point predictor");
                        for (int y = 0; y < rowsHere; y++)
                        {
                            int py = by * bh + y;
                            if (py >= height) break;
                            int cols = Math.Min(bw, width - bx * bw);
                            for (int x = 0; x < cols; x++)
                            {
                                int px = bx * bw + x;
                                if (bits == 1)
                                {
                                    long src = y * blockRow + x / 8, dst = py * rowBytes + px / 8;
                                    if (src < got.Length && ((got[src] >> (7 - x % 8)) & 1) != 0) raw[dst] |= (byte)(1 << (7 - px % 8));
                                    continue;
                                }
                                for (int s = 0; s < perPixel; s++)
                                {
                                    long src = y * blockRow + ((long)x * perPixel + s) * bytesPer;
                                    long dst = ((long)py * width + px) * spp * bytesPer + (long)(planar == 2 ? p : s) * bytesPer;
                                    if (src + bytesPer <= got.Length) Buffer.BlockCopy(got, (int)src, raw, (int)dst, bytesPer);
                                }
                            }
                        }
                    }

            // the samples as numbers, then stretched to 0..255 when deeper than a byte
            var value = new float[(long)width * height * spp];
            for (long k = 0; k < value.Length; k++)
            {
                if (bits == 1) { long pix = k; int x = (int)(pix % width), y = (int)(pix / width); value[k] = (raw[y * rowBytes + x / 8] >> (7 - x % 8) & 1) * 255f; continue; }
                long at = k * bytesPer;
                if (bits == 8) value[k] = format == 2 ? (sbyte)raw[at] : raw[at];
                else if (bits == 16) { int u = r.LittleEndian ? raw[at] | raw[at + 1] << 8 : raw[at] << 8 | raw[at + 1]; value[k] = format == 2 ? (short)u : u; }
                else
                {
                    uint u = r.LittleEndian ? (uint)(raw[at] | raw[at + 1] << 8 | raw[at + 2] << 16 | raw[at + 3] << 24) : (uint)(raw[at] << 24 | raw[at + 1] << 16 | raw[at + 2] << 8 | raw[at + 3]);
                    value[k] = format == 3 ? BitConverter.ToSingle(BitConverter.GetBytes(u), 0) : format == 2 ? (int)u : u;
                }
            }
            bool stretch = bits > 8 || format == 2;
            int colour = Math.Min(spp, photometric == 2 ? 3 : 1);
            float lo = 0f, hi = 255f;
            if (stretch)
            {
                lo = float.MaxValue; hi = float.MinValue;
                for (long k = 0; k < value.Length; k++)
                {
                    if (photometric == 2 && spp >= 4 && k % spp >= 3) continue;      // alpha keeps its own scale
                    float f = value[k];
                    if (float.IsNaN(f) || float.IsInfinity(f)) continue;
                    if (f < lo) lo = f; if (f > hi) hi = f;
                }
                if (!(hi > lo)) { lo = 0f; hi = Math.Max(1f, hi); }
            }
            float To8(float f) { return float.IsNaN(f) ? 0f : Mathf.Clamp((f - lo) / (hi - lo) * 255f, 0f, 255f); }
            uint[] map = tags.TryGetValue(320, out uint[] cm) ? cm : null;
            int entries = 1 << Math.Min(bits, 16);

            // into pictures' order: Unity's rows go up from the bottom
            var outPx = new Color32[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    long k = ((long)y * width + x) * spp;
                    byte R, G, B, A = 255;
                    if (photometric == 3 && map != null && map.Length >= 3 * entries)
                    {
                        int ix = (int)Mathf.Clamp(value[k], 0, entries - 1);
                        R = (byte)(map[ix] >> 8); G = (byte)(map[entries + ix] >> 8); B = (byte)(map[2 * entries + ix] >> 8);
                    }
                    else if (photometric == 2 && spp >= 3)
                    {
                        R = (byte)(stretch ? To8(value[k]) : value[k]); G = (byte)(stretch ? To8(value[k + 1]) : value[k + 1]); B = (byte)(stretch ? To8(value[k + 2]) : value[k + 2]);
                        if (spp >= 4) A = (byte)(bits == 8 ? value[k + 3] : Mathf.Clamp01(value[k + 3] / (bits == 16 ? 65535f : 1f)) * 255f);
                    }
                    else
                    {
                        float g = stretch ? To8(value[k]) : value[k];
                        if (photometric == 0) g = 255f - g;
                        R = G = B = (byte)g;
                        if (spp >= 2) A = (byte)(bits == 8 ? value[k + 1] : 255);
                    }
                    outPx[(height - 1 - y) * width + x] = new Color32(R, G, B, A);
                }
            return outPx;
        }

        // one strip or tile, decompressed to (at least) `expected` bytes
        static byte[] Decode(byte[] data, uint offset, uint count, int compression, long expected)
        {
            count = (uint)Math.Min(count, data.Length - offset);
            switch (compression)
            {
                case 1:
                    var plain = new byte[count]; Buffer.BlockCopy(data, (int)offset, plain, 0, (int)count); return plain;
                case 5: return Lzw(data, (int)offset, (int)count, expected);
                case 8: case 32946: return Inflate(data, (int)offset, (int)count);
                case 32773: return PackBits(data, (int)offset, (int)count, expected);
                default: throw new Exception("compression " + compression);
            }
        }

        static byte[] Inflate(byte[] data, int offset, int count)
        {
            // zlib: two bytes of header before the deflate stream (and four of checksum after it, left unread)
            using (var src = new MemoryStream(data, offset + 2, count - 2))
            using (var z = new DeflateStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream())
            {
                z.CopyTo(dst);
                return dst.ToArray();
            }
        }

        static byte[] PackBits(byte[] data, int offset, int count, long expected)
        {
            var o = new List<byte>((int)Math.Min(expected, 1 << 26));
            int i = offset, end = offset + count;
            while (i < end && o.Count < expected)
            {
                sbyte c = (sbyte)data[i++];
                if (c >= 0) { for (int k = 0; k <= c && i < end; k++) o.Add(data[i++]); }
                else if (c != -128) { byte v = data[i++]; for (int k = 0; k < 1 - c; k++) o.Add(v); }
            }
            return o.ToArray();
        }

        // TIFF's LZW: codes MSB first, 256 clear, 257 end, the code width growing one code early
        static byte[] Lzw(byte[] data, int offset, int count, long expected)
        {
            var o = new List<byte>((int)Math.Min(expected, 1 << 26));
            var table = new List<byte[]>(4096);
            void Reset() { table.Clear(); for (int k = 0; k < 256; k++) table.Add(new[] { (byte)k }); table.Add(null); table.Add(null); }
            Reset();
            int width = 9; long bitPos = (long)offset * 8, bitEnd = (long)(offset + count) * 8;
            byte[] prev = null;
            while (bitPos + width <= bitEnd)
            {
                int code = 0;
                for (int k = 0; k < width; k++) { long b = bitPos + k; code = code << 1 | (data[b >> 3] >> (7 - (int)(b & 7)) & 1); }
                bitPos += width;
                if (code == 257) break;
                if (code == 256) { Reset(); width = 9; prev = null; continue; }
                byte[] entry;
                if (code < table.Count && table[code] != null) entry = table[code];
                else if (prev != null) { entry = new byte[prev.Length + 1]; Buffer.BlockCopy(prev, 0, entry, 0, prev.Length); entry[prev.Length] = prev[0]; }
                else break;
                o.AddRange(entry);
                if (prev != null && table.Count < 4096)
                {
                    var add = new byte[prev.Length + 1]; Buffer.BlockCopy(prev, 0, add, 0, prev.Length); add[prev.Length] = entry[0];
                    table.Add(add);
                }
                prev = entry;
                if (table.Count + 1 >= (1 << width) && width < 12) width++;
            }
            return o.ToArray();
        }

        // the horizontal predictor undone: each sample was stored as the difference from the one before it in the row
        static void Undo(byte[] b, long rowBytes, int rows, int samples, int bytesPer, bool le)
        {
            for (int y = 0; y < rows; y++)
            {
                long row = y * rowBytes;
                if (bytesPer == 1)
                {
                    for (long k = samples; k < rowBytes && row + k < b.Length; k++) b[row + k] = (byte)(b[row + k] + b[row + k - samples]);
                }
                else if (bytesPer == 2)
                {
                    for (long k = samples; k < rowBytes / 2 && row + 2 * k + 1 < b.Length; k++)
                    {
                        long a = row + 2 * k, p = a - 2 * samples;
                        int cur = le ? b[a] | b[a + 1] << 8 : b[a] << 8 | b[a + 1];
                        int was = le ? b[p] | b[p + 1] << 8 : b[p] << 8 | b[p + 1];
                        int v = (cur + was) & 0xFFFF;
                        if (le) { b[a] = (byte)v; b[a + 1] = (byte)(v >> 8); } else { b[a] = (byte)(v >> 8); b[a + 1] = (byte)v; }
                    }
                }
            }
        }
    }
}
