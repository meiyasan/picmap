using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RootView.Physics
{
    /// <summary>One axis of a regular grid: where it starts, how far apart its points are, how many there are.</summary>
    public readonly struct GridAxis
    {
        public readonly double Min, Step;
        public readonly int Count;

        public GridAxis(double min, double step, int count)
        {
            Min = min;
            Step = step;
            Count = count;
        }

        public double Max => Min + Step * (Count - 1);
        public double At(int index) => Min + Step * index;

        /// <summary>The cell a coordinate falls in and how far across it, or false if it is off the axis.</summary>
        public bool Locate(double value, out int cell, out double across)
        {
            cell = 0;
            across = 0;
            if (Count == 1)
            {
                // A single point along this axis: the map does not vary along it.
                return true;
            }
            double steps = (value - Min) / Step;
            if (!(steps >= 0) || steps > Count - 1) return false;
            cell = Math.Min((int)steps, Count - 2);
            across = steps - cell;
            return true;
        }

        public override string ToString() => Count == 1 ? $"{Min:G6}" : $"{Min:G6} to {Max:G6} in steps of {Step:G4} ({Count})";
    }

    public enum FieldGridKind
    {
        /// <summary>Symmetric about the z axis: given at (r, z) as (Br, Bz).</summary>
        Cylindrical,
        /// <summary>Given at (x, y, z) as (Bx, By, Bz).</summary>
        Cartesian,
    }

    /// <summary>
    /// A magnetic field given on a regular grid, as a field map file gives it, and interpolated
    /// linearly between its points. Outside the grid there is no field.
    ///
    /// Two layouts: symmetric about the z axis — (Br, Bz) at (r, z), which is how a solenoid's map
    /// comes — and a full (Bx, By, Bz) at (x, y, z). Lengths are centimetres and fields tesla once
    /// loaded, whatever the file used. A map can be scaled (a magnet run at another current, or
    /// with the other polarity) and stood somewhere other than the origin.
    /// </summary>
    public sealed class GridField : IField
    {
        public FieldGridKind Kind { get; }
        /// <summary>Cylindrical: r then z. Cartesian: x, y, z.</summary>
        public IReadOnlyList<GridAxis> Axes => axes;
        /// <summary>Multiplies the whole map.</summary>
        public double Scale { get; set; } = 1;
        /// <summary>Where the map's own origin stands in the detector's frame, cm.</summary>
        public Vec3 Origin { get; set; } = Vec3.Zero;
        /// <summary>
        /// How the map stands turned in the detector's frame: its own axes, turned by this, are the
        /// detector's. A point is taken into the map's frame (turned back about <see cref="Origin"/>), the
        /// field read there, and turned forward again — a dipole tilted with its beamline, a map scored
        /// along a magnet's own axis.
        /// </summary>
        public Rotation3 Turn { get; set; } = Rotation3.Identity;
        public string Name { get; set; } = "field map";

        private readonly GridAxis[] axes;
        // Cylindrical: a = Br, b = Bz, index ir * nz + iz. Cartesian: a, b, c = Bx, By, Bz, index (ix * ny + iy) * nz + iz.
        private readonly float[] a, b, c;
        private readonly double largest;

        private GridField(FieldGridKind kind, GridAxis[] axes, float[] a, float[] b, float[] c)
        {
            Kind = kind;
            this.axes = axes;
            this.a = a;
            this.b = b;
            this.c = c;
            double most = 0;
            for (int i = 0; i < a.Length; i++)
            {
                double square = (double)a[i] * a[i] + (double)b[i] * b[i] + (c != null ? (double)c[i] * c[i] : 0);
                if (square > most) most = square;
            }
            largest = Math.Sqrt(most);
        }

        /// <summary>A map symmetric about z: <paramref name="br"/> and <paramref name="bz"/> at index ir * z.Count + iz.</summary>
        public static GridField Cylindrical(GridAxis r, GridAxis z, float[] br, float[] bz)
        {
            if (br.Length != r.Count * z.Count || bz.Length != br.Length) throw new ArgumentException("The field's arrays do not match its grid.");
            return new GridField(FieldGridKind.Cylindrical, new[] { r, z }, br, bz, null);
        }

        /// <summary>A full map: components at index (ix * y.Count + iy) * z.Count + iz.</summary>
        public static GridField Cartesian(GridAxis x, GridAxis y, GridAxis z, float[] bx, float[] by, float[] bz)
        {
            int n = x.Count * y.Count * z.Count;
            if (bx.Length != n || by.Length != n || bz.Length != n) throw new ArgumentException("The field's arrays do not match its grid.");
            return new GridField(FieldGridKind.Cartesian, new[] { x, y, z }, bx, by, bz);
        }

        /// <summary>The values as stored: for what draws the field or writes it out. Cylindrical: Br, Bz. Cartesian: Bx, By, Bz.</summary>
        public float[] Component(int which) => which == 0 ? a : which == 1 ? b : c;

        public double MaxStrength => largest * Math.Abs(Scale);

        public string Description
        {
            get
            {
                string grid = Kind == FieldGridKind.Cylindrical
                    ? $"r {axes[0].Min:G4}–{axes[0].Max:G4} cm, z {axes[1].Min:G4}–{axes[1].Max:G4} cm, {axes[0].Step:G3} cm grid"
                    : $"x {axes[0].Min:G4}–{axes[0].Max:G4}, y {axes[1].Min:G4}–{axes[1].Max:G4}, z {axes[2].Min:G4}–{axes[2].Max:G4} cm";
                return $"{Name}: up to {MaxStrength:F3} T; {grid}" + (Scale != 1 ? $"; scaled by {Scale:G4}" : "");
            }
        }

        public Vec3 At(Vec3 position)
        {
            if (Turn.IsIdentity) return AtUnturned(position - Origin);
            return Turn.Apply(AtUnturned(Turn.Undo(position - Origin)));
        }

        // The field at a point of the map's own frame, in the map's own axes.
        private Vec3 AtUnturned(Vec3 p)
        {
            if (Kind == FieldGridKind.Cylindrical)
            {
                double r = p.Perp;
                if (!axes[0].Locate(r, out int ir, out double fr) || !axes[1].Locate(p.Z, out int iz, out double fz)) return Vec3.Zero;
                int nz = axes[1].Count;
                int i00 = ir * nz + iz, i10 = Math.Min(ir + 1, axes[0].Count - 1) * nz + iz;
                int up = nz > 1 ? 1 : 0;
                double br = Mix(a[i00], a[i10], a[i00 + up], a[i10 + up], fr, fz);
                double bz = Mix(b[i00], b[i10], b[i00 + up], b[i10 + up], fr, fz);
                // On the axis the radial part has no direction, and by symmetry no size.
                if (r < 1e-9) return new Vec3(0, 0, bz * Scale);
                return new Vec3(br * p.X / r * Scale, br * p.Y / r * Scale, bz * Scale);
            }
            if (!axes[0].Locate(p.X, out int ix, out double fx) || !axes[1].Locate(p.Y, out int iy, out double fy) ||
                !axes[2].Locate(p.Z, out int kz, out double fk)) return Vec3.Zero;
            return new Vec3(Trilinear(a, ix, iy, kz, fx, fy, fk), Trilinear(b, ix, iy, kz, fx, fy, fk), Trilinear(c, ix, iy, kz, fx, fy, fk)) * Scale;
        }

        // v00 at (0,0), v10 one step along the first axis, v01 one along the second.
        private static double Mix(double v00, double v10, double v01, double v11, double f0, double f1) =>
            (v00 * (1 - f0) + v10 * f0) * (1 - f1) + (v01 * (1 - f0) + v11 * f0) * f1;

        private double Trilinear(float[] v, int ix, int iy, int iz, double fx, double fy, double fz)
        {
            int ny = axes[1].Count, nz = axes[2].Count;
            int dx = axes[0].Count > 1 ? ny * nz : 0, dy = ny > 1 ? nz : 0, dz = nz > 1 ? 1 : 0;
            int i = (ix * ny + iy) * nz + iz;
            double low = Mix(v[i], v[i + dx], v[i + dy], v[i + dx + dy], fx, fy);
            double high = Mix(v[i + dz], v[i + dx + dz], v[i + dy + dz], v[i + dx + dy + dz], fx, fy);
            return low * (1 - fz) + high * fz;
        }
    }

    /// <summary>Several fields at once: their sum. A solenoid's map with a dipole's beside it.</summary>
    public sealed class SumOfFields : IField
    {
        public IReadOnlyList<IField> Parts { get; }

        public SumOfFields(IReadOnlyList<IField> parts) => Parts = parts;

        public Vec3 At(Vec3 position)
        {
            Vec3 total = Vec3.Zero;
            foreach (IField part in Parts) total += part.At(position);
            return total;
        }

        public double MaxStrength
        {
            get
            {
                double most = 0;
                foreach (IField part in Parts) most += part.MaxStrength;
                return most;
            }
        }

        public string Description
        {
            get
            {
                var lines = new List<string>();
                foreach (IField part in Parts) lines.Add(part.Description);
                return string.Join(" + ", lines);
            }
        }
    }

    /// <summary>How a field map's text file is laid out: what its columns are and in what units.</summary>
    public sealed class FieldMapFormat
    {
        public FieldGridKind Kind = FieldGridKind.Cylindrical;
        /// <summary>What multiplies the file's lengths to make centimetres, and its fields to make tesla.</summary>
        public double LengthToCm = 1, FieldToTesla = 1;
        /// <summary>How the layout and units were arrived at, for the panel.</summary>
        public string Reason = string.Empty;
        /// <summary>
        /// The grid is stated in a header (step and count along x, y, z, where z starts) and the lines
        /// hold the components alone, x fastest — one quarter of the plane across the beam, from the
        /// axis outwards, beside the files for the other three quarters (LHCb's dipole maps are so).
        /// </summary>
        public bool Quadrants;

        public int Columns => Quadrants ? 3 : Kind == FieldGridKind.Cylindrical ? 4 : 6;
    }

    /// <summary>What reading a map found.</summary>
    public sealed class FieldMapReport
    {
        public long Rows, Skipped;
        /// <summary>Grid points the file gave no value for; they are left at zero.</summary>
        public long Missing;
        public double Seconds;
    }

    /// <summary>
    /// Reads field maps from the plain text tables they are published as: one grid point per line,
    /// coordinates then components. The layout is found from the file — four numbers a line is
    /// (r, z, Br, Bz), six is (x, y, z, Bx, By, Bz); the units from what the file's name says
    /// (cm, mm, m; T, kG, G), centimetres and tesla otherwise — and can be given instead.
    /// The grid itself (where it starts, its step, its size) is worked out from the coordinates.
    /// </summary>
    public static class FieldMapReader
    {
        public static FieldMapFormat Detect(string path)
        {
            var format = new FieldMapFormat();
            if (QuadrantHeader(path, out _, out bool cgs) != null)
            {
                format.Kind = FieldGridKind.Cartesian;
                format.Quadrants = true;
                format.LengthToCm = 1;
                format.FieldToTesla = 1e-4;
                int found = QuadrantFiles(path).Count(File.Exists);
                format.Reason = "a grid stated in its header, Bx By Bz a line, one quarter across the beam per file " +
                                (found == 4 ? "(all four found)" : $"({found} of 4 found: the others mirrored from this one)") +
                                (cgs ? "; cm and G as the header says" : "; cm and G assumed");
                return format;
            }
            int columns = 0;
            using (var reader = new StreamReader(path))
            {
                string line;
                int looked = 0;
                var numbers = new double[8];
                while ((line = reader.ReadLine()) != null && looked < 200)
                {
                    int n = Numbers(line, numbers);
                    if (n < 4) continue;
                    columns = n;
                    looked++;
                    break;
                }
            }
            if (columns != 4 && columns < 6)
                throw new InvalidDataException($"A field map has 4 numbers a line (r, z, Br, Bz) or 6 (x, y, z, Bx, By, Bz); this file has {columns}.");
            format.Kind = columns == 4 ? FieldGridKind.Cylindrical : FieldGridKind.Cartesian;
            string name = "_" + Path.GetFileNameWithoutExtension(path).Replace('.', '_').Replace('-', '_') + "_";
            string length = "cm", field = "T";
            if (Has(name, "_mm_")) { format.LengthToCm = 0.1; length = "mm"; }
            else if (Has(name, "_m_")) { format.LengthToCm = 100; length = "m"; }
            if (Has(name, "_kG_") || Has(name, "_kGauss_")) { format.FieldToTesla = 0.1; field = "kG"; }
            else if (Has(name, "_G_") || Has(name, "_Gauss_")) { format.FieldToTesla = 1e-4; field = "G"; }
            bool said = Has(name, "_cm_") || length != "cm" || Has(name, "_T_") || field != "T";
            format.Reason = (columns == 4 ? "4 numbers a line: r, z, Br, Bz" : "6 numbers a line: x, y, z, Bx, By, Bz") +
                            $"; {length} and {field} " + (said ? "from the file's name" : "assumed");
            return format;
        }

        private static bool Has(string name, string token) => name.IndexOf(token, StringComparison.Ordinal) >= 0;

        // ---- a grid stated in a header, one quarter across the beam per file ----------------------

        /// <summary>
        /// The header of a quarter map, or null if the file is not one: after a line "GEOMETRY", the step
        /// along x, y, z, the number of points along each, and where z starts (cm). The quarter's x and
        /// y start on the axis.
        /// </summary>
        private static double[] QuadrantHeader(string path, out int dataLine, out bool cgs)
        {
            dataLine = 0;
            cgs = false;
            using (var reader = new StreamReader(path))
            {
                string line;
                bool geometry = false;
                var numbers = new double[8];
                for (int at = 0; at < 80 && (line = reader.ReadLine()) != null; at++)
                {
                    string text = line.Trim();
                    if (text.IndexOf("cgs", StringComparison.OrdinalIgnoreCase) >= 0) cgs = true;
                    if (text == "GEOMETRY") { geometry = true; continue; }
                    if (!geometry || text.StartsWith("#")) continue;
                    if (Numbers(text, numbers) != 7) return null;
                    dataLine = at + 1;
                    return new[] { numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], numbers[6] };
                }
            }
            return null;
        }

        /// <summary>
        /// The four files of a quarter map, in the order +x+y, −x+y, +x−y, −x−y: the file's name with its
        /// "c1" … "c4" (found as a part of the name between dots, dashes or underscores) put in turn.
        /// Which file is which quarter was found from the maps themselves: the files that agree on
        /// the plane x = 0 and on y = 0 are neighbours there.
        /// </summary>
        public static string[] QuadrantFiles(string path)
        {
            string directory = Path.GetDirectoryName(path) ?? string.Empty, name = Path.GetFileName(path);
            var part = new System.Text.RegularExpressions.Regex(@"(?<=^|[._\-])c[1-4](?=[._\-]|$)");
            System.Text.RegularExpressions.Match match = part.Match(name);
            if (!match.Success) return new[] { path, null, null, null };
            var files = new string[4];
            for (int q = 0; q < 4; q++) files[q] = Path.Combine(directory, name.Substring(0, match.Index) + "c" + (q + 1) + name.Substring(match.Index + 2));
            return files;
        }

        private static GridField ReadQuadrants(string path, FieldMapFormat format, FieldMapReport report)
        {
            double[] header = QuadrantHeader(path, out _, out _);
            int nx = (int)header[3], ny = (int)header[4], nz = (int)header[5];
            int quarter = nx * ny * nz;
            string[] files = QuadrantFiles(path);
            var quarters = new float[4][];
            for (int q = 0; q < 4; q++)
            {
                if (files[q] == null || !File.Exists(files[q])) continue;
                double[] other = QuadrantHeader(files[q], out int skip, out _);
                if (other == null || (int)other[3] != nx || (int)other[4] != ny || (int)other[5] != nz)
                    throw new InvalidDataException($"{Path.GetFileName(files[q])} is not a quarter of the same grid as {Path.GetFileName(path)}.");
                var values = new float[quarter * 3];
                var numbers = new double[8];
                int read = 0, at = 0;
                using (var reader = new StreamReader(files[q], Encoding.ASCII, false, 1 << 16))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null && read < quarter)
                    {
                        if (at++ < skip) continue;
                        if (Numbers(line, numbers) != 3)
                        {
                            if (line.Trim().Length > 0 && !line.TrimStart().StartsWith("#")) report.Skipped++;
                            continue;
                        }
                        for (int k = 0; k < 3; k++) values[read * 3 + k] = (float)(numbers[k] * format.FieldToTesla);
                        read++;
                    }
                }
                if (read < quarter) throw new InvalidDataException($"{Path.GetFileName(files[q])} holds {read:N0} of its grid's {quarter:N0} points.");
                report.Rows += read;
                quarters[q] = values;
            }
            if (quarters[0] == null) quarters[0] = quarters[1] ?? quarters[2] ?? quarters[3];

            // The whole plane: 2n − 1 points across each way, the axis shared. Each file holds its
            // quarter seen as the first (its x and y counted outwards from the axis), so a quarter on
            // the −x side has Bx the other way round, one on the −y side Bz; By is the same.
            int wx = 2 * nx - 1, wy = 2 * ny - 1;
            long total = (long)wx * wy * nz;
            var bx = new float[total];
            var by = new float[total];
            var bz = new float[total];
            for (int q = 0; q < 4; q++)
            {
                float[] values = quarters[q] ?? quarters[0];
                int sx = q == 1 || q == 3 ? -1 : 1, sy = q >= 2 ? -1 : 1;
                for (int iz = 0; iz < nz; iz++)
                for (int iy = 0; iy < ny; iy++)
                for (int ix = 0; ix < nx; ix++)
                {
                    int source = ((iz * ny + iy) * nx + ix) * 3;
                    int gx = nx - 1 + sx * ix, gy = ny - 1 + sy * iy;
                    long index = ((long)gx * wy + gy) * nz + iz;
                    bx[index] = values[source] * sx * sy;
                    by[index] = values[source + 1];
                    bz[index] = values[source + 2] * sy;
                }
            }
            double step = format.LengthToCm;
            GridField field = GridField.Cartesian(
                new GridAxis(-(nx - 1) * header[0] * step, header[0] * step, wx),
                new GridAxis(-(ny - 1) * header[1] * step, header[1] * step, wy),
                new GridAxis(header[6] * step, header[2] * step, nz),
                bx, by, bz);
            field.Name = Path.GetFileName(path);
            return field;
        }

        public static GridField Read(string path, FieldMapFormat format, out FieldMapReport report)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            report = new FieldMapReport();
            if (format.Quadrants)
            {
                GridField quartered = ReadQuadrants(path, format, report);
                report.Seconds = clock.Elapsed.TotalSeconds;
                return quartered;
            }
            int columns = format.Columns, coordinates = columns / 2;
            var rows = new List<double>(1 << 20);
            var numbers = new double[8];
            using (var reader = new StreamReader(path, Encoding.ASCII, false, 1 << 16))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int n = Numbers(line, numbers);
                    if (n < columns)
                    {
                        if (line.Trim().Length > 0) report.Skipped++;
                        continue;
                    }
                    for (int k = 0; k < columns; k++) rows.Add(numbers[k]);
                    report.Rows++;
                }
            }
            if (report.Rows < 2) throw new InvalidDataException("The file has no table of field values.");

            // Each axis from the coordinates that occur along it.
            var axes = new GridAxis[coordinates];
            for (int k = 0; k < coordinates; k++)
            {
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                for (int row = 0; row < report.Rows; row++)
                {
                    double value = rows[row * columns + k];
                    if (value < min) min = value;
                    if (value > max) max = value;
                }
                // The step is the smallest gap between two different values. Every row is looked at:
                // a sample taken at a regular stride can fall in step with the grid and see only
                // every other point.
                double step = double.PositiveInfinity;
                var seen = new SortedSet<double>();
                for (int row = 0; row < report.Rows; row++) seen.Add(rows[row * columns + k]);
                double previous = double.NaN;
                foreach (double value in seen)
                {
                    if (!double.IsNaN(previous) && value - previous > 1e-9 * Math.Max(1, Math.Abs(max - min))) step = Math.Min(step, value - previous);
                    previous = value;
                }
                if (double.IsInfinity(step) || max <= min) axes[k] = new GridAxis(min * format.LengthToCm, 1, 1);
                else
                {
                    double points = Math.Round((max - min) / step) + 1;
                    if (points > 1e6) throw new InvalidDataException("The file's coordinates do not lie on a regular grid: two of them are closer together than a grid's points could be.");
                    axes[k] = new GridAxis(min * format.LengthToCm, step * format.LengthToCm, (int)points);
                }
            }

            long total = 1;
            foreach (GridAxis axis in axes) total *= axis.Count;
            if (total > 400_000_000) throw new InvalidDataException("The grid worked out from the file is too large to be a regular one; its coordinates may not lie on a grid.");
            var components = new float[coordinates][];
            for (int k = 0; k < coordinates; k++) components[k] = new float[total];
            var filled = new bool[total];
            long placed = 0;
            for (int row = 0; row < report.Rows; row++)
            {
                long index = 0;
                bool onGrid = true;
                for (int k = 0; k < coordinates; k++)
                {
                    GridAxis axis = axes[k];
                    double steps = axis.Count == 1 ? 0 : (rows[row * columns + k] * format.LengthToCm - axis.Min) / axis.Step;
                    long i = (long)Math.Round(steps);
                    if (Math.Abs(steps - i) > 0.01 || i < 0 || i >= axis.Count) onGrid = false;
                    index = index * axis.Count + i;
                }
                if (!onGrid)
                {
                    report.Skipped++;
                    continue;
                }
                for (int k = 0; k < coordinates; k++) components[k][index] = (float)(rows[row * columns + coordinates + k] * format.FieldToTesla);
                if (!filled[index])
                {
                    filled[index] = true;
                    placed++;
                }
            }
            report.Missing = total - placed;
            if (placed < total / 2) throw new InvalidDataException($"Only {placed:N0} of the {total:N0} points of the grid worked out from the file have values: its coordinates do not lie on a regular grid.");

            GridField field = format.Kind == FieldGridKind.Cylindrical
                ? GridField.Cylindrical(axes[0], axes[1], components[0], components[1])
                : GridField.Cartesian(axes[0], axes[1], axes[2], components[0], components[1], components[2]);
            field.Name = Path.GetFileName(path);
            report.Seconds = clock.Elapsed.TotalSeconds;
            return field;
        }

        /// <summary>Detects the layout and reads.</summary>
        public static GridField Read(string path, out FieldMapFormat format, out FieldMapReport report)
        {
            format = Detect(path);
            return Read(path, format, out report);
        }

        // The numbers on a line, separated by spaces, tabs or commas; a line that begins with
        // anything else (a comment, a header) has none. Returns how many were read, at most 8.
        private static int Numbers(string line, double[] into)
        {
            int count = 0, at = 0, length = line.Length;
            while (at < length && count < into.Length)
            {
                while (at < length && (line[at] == ' ' || line[at] == '\t' || line[at] == ',' || line[at] == ';')) at++;
                if (at >= length) break;
                int start = at;
                while (at < length && line[at] != ' ' && line[at] != '\t' && line[at] != ',' && line[at] != ';') at++;
                if (!double.TryParse(line.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    return count == 0 ? 0 : count; // text: a header, or the end of the numbers
                into[count++] = value;
            }
            return count;
        }

        // ---- kept in binary, so that a map is parsed once ---------------------------------------

        private const uint Magic = 0x4D465652; // "RVFM"
        private const int Version = 1;

        /// <summary>Writes a map as it is held, with a stamp saying what it was read from.</summary>
        public static void SaveCache(string path, GridField field, string stamp)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(stamp ?? string.Empty);
                w.Write(field.Name ?? string.Empty);
                w.Write((int)field.Kind);
                w.Write(field.Axes.Count);
                foreach (GridAxis axis in field.Axes)
                {
                    w.Write(axis.Min);
                    w.Write(axis.Step);
                    w.Write(axis.Count);
                }
                for (int k = 0; k < field.Axes.Count; k++)
                {
                    float[] values = field.Component(k);
                    var bytes = new byte[values.Length * 4];
                    Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
                    w.Write(values.Length);
                    w.Write(bytes);
                }
            }
        }

        /// <summary>Reads a kept map back, or null if the file is not one, is of another layout, or was made from something else.</summary>
        public static GridField LoadCache(string path, string stamp)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadUInt32() != Magic || r.ReadInt32() != Version || r.ReadString() != (stamp ?? string.Empty)) return null;
                    string name = r.ReadString();
                    var kind = (FieldGridKind)r.ReadInt32();
                    var axes = new GridAxis[r.ReadInt32()];
                    for (int k = 0; k < axes.Length; k++) axes[k] = new GridAxis(r.ReadDouble(), r.ReadDouble(), r.ReadInt32());
                    var components = new float[axes.Length][];
                    for (int k = 0; k < axes.Length; k++)
                    {
                        int count = r.ReadInt32();
                        byte[] bytes = r.ReadBytes(count * 4);
                        components[k] = new float[count];
                        Buffer.BlockCopy(bytes, 0, components[k], 0, bytes.Length);
                    }
                    GridField field = kind == FieldGridKind.Cylindrical
                        ? GridField.Cylindrical(axes[0], axes[1], components[0], components[1])
                        : GridField.Cartesian(axes[0], axes[1], axes[2], components[0], components[1], components[2]);
                    field.Name = name;
                    return field;
                }
            }
            catch (Exception)
            {
                return null; // cut short, or not what it claims: read the source again
            }
        }
    }
}
