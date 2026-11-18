using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Picmap
{
    /// <summary>
    /// Unpacks the pictures of an archive - .tgz / .tar.gz, .tar or .zip - into a folder, keeping their folders
    /// (a class per folder, as image datasets are often packed). Only pictures are taken; macOS's resource files
    /// (__MACOSX/, ._*) and anything that would land outside the folder are left out.
    /// </summary>
    public static class PicmapArchive
    {
        public static bool IsArchive(string path)
        {
            string p = (path ?? "").ToLowerInvariant();
            return p.EndsWith(".tgz") || p.EndsWith(".tar.gz") || p.EndsWith(".tar") || p.EndsWith(".zip");
        }

        public static bool IsPicture(string path)
        {
            return PicmapImage.IsPicture(path ?? "");
        }

        /// <summary>Unpacks `archive` into `folder`; returns how many pictures it held.</summary>
        public static int Unpack(string archive, string folder)
        {
            Directory.CreateDirectory(folder);
            string p = archive.ToLowerInvariant();
            if (p.EndsWith(".zip"))
            {
                int count = 0;
                using (ZipArchive zip = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string to = Target(folder, e.FullName);
                        if (to == null) continue;
                        using (Stream from = e.Open()) Save(from, e.Length, to);
                        count++;
                    }
                return count;
            }
            using (Stream file = File.OpenRead(archive))
            using (Stream tar = p.EndsWith(".tar") ? file : new GZipStream(file, CompressionMode.Decompress))
                return UnpackTar(tar, folder);
        }

        // a tar: 512-byte headers, each followed by its file in 512-byte blocks (ustar, GNU long names, pax paths)
        static int UnpackTar(Stream s, string folder)
        {
            byte[] h = new byte[512];
            string longName = null;
            int count = 0;
            while (Read(s, h, 512))
            {
                bool empty = true;
                for (int i = 0; i < 512 && empty; i++) if (h[i] != 0) empty = false;
                if (empty) break;
                string name = Text(h, 0, 100);
                if (Text(h, 257, 5) == "ustar") { string prefix = Text(h, 345, 155); if (prefix.Length > 0) name = prefix + "/" + name; }
                if (longName != null) { name = longName; longName = null; }
                long size = Size(h);
                char type = (char)h[156];
                if (type == 'L' || type == 'x')
                {
                    // the next entry's long name: GNU's as the data, pax's as its "path=" record
                    byte[] data = new byte[size];
                    if (!Read(s, data, (int)size)) break;
                    Skip(s, Pad(size));
                    string text = Encoding.UTF8.GetString(data);
                    if (type == 'L') longName = text.TrimEnd('\0');
                    else foreach (string record in text.Split('\n'))
                        {
                            int at = record.IndexOf(" path=", StringComparison.Ordinal);
                            if (at >= 0) longName = record.Substring(at + 6);
                        }
                    continue;
                }
                string to = type == '0' || type == '\0' ? Target(folder, name) : null;
                if (to != null) { Save(s, size, to); count++; }
                else Skip(s, size);
                Skip(s, Pad(size));
            }
            return count;
        }

        // where an entry goes in the folder; null for one that is not a picture, or would land outside it
        static string Target(string folder, string name)
        {
            name = (name ?? "").Replace('\\', '/').TrimStart('/');
            if (name.Length == 0 || name.EndsWith("/") || !IsPicture(name)) return null;
            if (name.StartsWith("__MACOSX/") || name.Contains("/__MACOSX/") || Path.GetFileName(name).StartsWith(".")) return null;
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string to = Path.GetFullPath(Path.Combine(root, name));
            return to.StartsWith(root, StringComparison.Ordinal) ? to : null;
        }

        static void Save(Stream from, long size, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            byte[] buffer = new byte[81920];
            using (FileStream f = File.Create(to))
                while (size > 0)
                {
                    int got = from.Read(buffer, 0, (int)Math.Min(buffer.Length, size));
                    if (got <= 0) throw new Exception("the archive ends inside " + Path.GetFileName(to));
                    f.Write(buffer, 0, got);
                    size -= got;
                }
        }

        static long Pad(long size) { return (512 - size % 512) % 512; }

        static long Size(byte[] h)
        {
            if ((h[124] & 0x80) != 0)
            {
                // base 256, for files of 8 GB and more
                long v = 0;
                for (int i = 125; i < 136; i++) v = (v << 8) | h[i];
                return v;
            }
            string octal = Text(h, 124, 12).Trim();
            return octal.Length > 0 ? Convert.ToInt64(octal, 8) : 0;
        }

        static string Text(byte[] h, int at, int length)
        {
            int end = at;
            while (end < at + length && h[end] != 0) end++;
            return Encoding.UTF8.GetString(h, at, end - at);
        }

        static bool Read(Stream s, byte[] into, int count)
        {
            int got = 0;
            while (got < count)
            {
                int k = s.Read(into, got, count - got);
                if (k <= 0) return false;
                got += k;
            }
            return true;
        }

        static void Skip(Stream s, long count)
        {
            byte[] buffer = new byte[8192];
            while (count > 0)
            {
                int k = s.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                if (k <= 0) return;
                count -= k;
            }
        }
    }
}
