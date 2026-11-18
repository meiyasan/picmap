using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RootView.Physics
{
    /// <summary>How a scored map's cells are laid out.</summary>
    public enum ScoredGrid
    {
        /// <summary>x, y, z (cm).</summary>
        Cartesian,
        /// <summary>r (cm), φ (rad, about z, from +x toward +y), z (cm). An r–z map is this with one φ bin.</summary>
        Cylindrical,
    }

    /// <summary>
    /// One scalar quantity scored on one grid over the detector — dose, fluence, energy deposited —
    /// in the detector's frame (cm, right-handed). Values (and, when the source has them, relative
    /// errors) as flat arrays, the first axis running fastest. What the quantity is, its unit and its
    /// particle are as the file states them, never taken from a built-in list; the normalisation is
    /// the user's (what one unit of the stored value is per, and a scale to what is wanted).
    /// </summary>
    public sealed class ScoredField
    {
        public string Name = string.Empty;
        /// <summary>The quantity as the file names it ("generalized particle n. 228", "eDep", a histogram's title).</summary>
        public string Quantity = string.Empty;
        /// <summary>The unit as the file states it; empty when it does not (FLUKA's text output does not).</summary>
        public string Unit = string.Empty;
        /// <summary>Where it came from and how it was read.</summary>
        public string Source = string.Empty;

        public ScoredGrid Grid;
        /// <summary>Bin edges along each axis as stored (uniform or not): x, y, z (cm), or r (cm), φ (rad), z (cm).</summary>
        public double[] Edges0 = Array.Empty<double>(), Edges1 = Array.Empty<double>(), Edges2 = Array.Empty<double>();
        /// <summary>Where the grid's own origin is in the detector's frame (cm): a map scored in another frame is moved here.</summary>
        public Vec3 Origin;
        /// <summary>One value per cell, the first axis fastest: <see cref="Index"/>.</summary>
        public float[] Values = Array.Empty<float>();
        /// <summary>Relative statistical error per cell (0.05 = 5 %), or null when the source has none.</summary>
        public float[] Errors;

        /// <summary>What a stored value is multiplied by to give what is shown (per fb⁻¹, per year …), and what that then is.</summary>
        public double Scale = 1;
        public string Normalisation = string.Empty;

        public int N0 => Math.Max(0, Edges0.Length - 1);
        public int N1 => Math.Max(0, Edges1.Length - 1);
        public int N2 => Math.Max(0, Edges2.Length - 1);
        public int Cells => N0 * N1 * N2;
        public int Index(int i, int j, int k) => i + N0 * (j + N1 * k);

        /// <summary>Uniform edges from low to high in n bins.</summary>
        public static double[] Uniform(double low, double high, int n)
        {
            var edges = new double[Math.Max(1, n) + 1];
            for (int i = 0; i <= n; i++) edges[i] = low + (high - low) * i / n;
            return edges;
        }

        /// <summary>A point of the detector frame (cm) in the grid's own coordinates: x y z, or r φ z.</summary>
        public Vec3 GridCoordinates(Vec3 detector)
        {
            double x = detector.X - Origin.X, y = detector.Y - Origin.Y, z = detector.Z - Origin.Z;
            if (Grid == ScoredGrid.Cartesian) return new Vec3(x, y, z);
            double phi = Math.Atan2(y, x);
            // φ ranges given from 0 to 2π (FLUKA allows it) are met by turning a negative φ round once
            if (N1 > 0 && phi < Edges1[0]) phi += 2 * Math.PI;
            else if (N1 > 0 && phi >= Edges1[N1]) phi -= 2 * Math.PI;
            return new Vec3(Math.Sqrt(x * x + y * y), phi, z);
        }

        private static int Find(double[] edges, double v)
        {
            int n = edges.Length - 1;
            if (n < 1 || !(v >= edges[0]) || !(v < edges[n])) return -1;
            int lo = 0, hi = n;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (v >= edges[mid]) lo = mid;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>The cell holding a point of the detector frame (cm), as scored: the nearest-cell value, no interpolation.</summary>
        public bool TryCell(Vec3 detector, out int i, out int j, out int k)
        {
            Vec3 g = GridCoordinates(detector);
            i = Find(Edges0, g.X);
            j = N1 == 1 && Grid == ScoredGrid.Cylindrical && Edges1[1] - Edges1[0] >= 2 * Math.PI - 1e-6 ? 0 : Find(Edges1, g.Y);
            k = Find(Edges2, g.Z);
            return i >= 0 && j >= 0 && k >= 0;
        }

        /// <summary>The value at a point of the detector frame (cm), scaled; NaN outside the grid.</summary>
        public double ValueAt(Vec3 detector) => TryCell(detector, out int i, out int j, out int k) ? Values[Index(i, j, k)] * Scale : double.NaN;

        /// <summary>The relative error at a point, NaN outside the grid or when the source gave none.</summary>
        public double ErrorAt(Vec3 detector) => Errors != null && TryCell(detector, out int i, out int j, out int k) ? Errors[Index(i, j, k)] : double.NaN;

        /// <summary>A cell's volume (cm³).</summary>
        public double CellVolume(int i, int j, int k)
        {
            double a = Edges0[i + 1] - Edges0[i], c = Edges2[k + 1] - Edges2[k];
            if (Grid == ScoredGrid.Cartesian) return a * (Edges1[j + 1] - Edges1[j]) * c;
            // an annular sector: ½ (r₂² − r₁²) Δφ Δz
            return 0.5 * (Edges0[i + 1] * Edges0[i + 1] - Edges0[i] * Edges0[i]) * (Edges1[j + 1] - Edges1[j]) * c;
        }

        /// <summary>Σ value × volume over the grid, unscaled: what loading must preserve.</summary>
        public double Integral()
        {
            double sum = 0;
            for (int k = 0; k < N2; k++)
                for (int j = 0; j < N1; j++)
                    for (int i = 0; i < N0; i++) sum += Values[Index(i, j, k)] * CellVolume(i, j, k);
            return sum;
        }

        /// <summary>The smallest value above zero and the largest, scaled (for a logarithmic colour bar).</summary>
        public void Range(out double lowestPositive, out double highest)
        {
            lowestPositive = double.PositiveInfinity;
            highest = double.NegativeInfinity;
            foreach (float v in Values)
            {
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                if (v > 0 && v < lowestPositive) lowestPositive = v;
                if (v > highest) highest = v;
            }
            lowestPositive *= Scale;
            highest *= Scale;
        }

        /// <summary>Says what is wrong with the field, or null: edges ascending, as many values as cells.</summary>
        public string Check()
        {
            foreach (double[] edges in new[] { Edges0, Edges1, Edges2 })
            {
                if (edges.Length < 2) return "an axis has no bin";
                for (int i = 1; i < edges.Length; i++) if (!(edges[i] > edges[i - 1])) return "an axis' edges do not ascend";
            }
            if (Values.Length != Cells) return $"{Values.Length} values for {Cells} cells";
            if (Errors != null && Errors.Length != Cells) return $"{Errors.Length} errors for {Cells} cells";
            return null;
        }
    }

    /// <summary>A source of scored maps: what a file offers, and each read.</summary>
    public interface IScoredFieldSource
    {
        string Name { get; }
        IReadOnlyList<string> Fields { get; }
        ScoredField Load(int which);
    }

    /// <summary>
    /// FLUKA's USRBIN, as its text conversion (usbrea, or flair's) writes it: one or more binnings, each a
    /// header — the binning's kind and name, the generalized particle, the coordinates' ranges and bins —
    /// then the values ("Data follow in a matrix A(ix,iy,iz)…"), then, when present, the percentage errors.
    /// Cartesian and R–Z / R–Φ–Z binnings; region and lattice binnings are per volume and are refused here.
    /// </summary>
    public static class FlukaUsrbin
    {
        private static readonly Regex Binning = new Regex(@"(Cartesian|R\s*-\s*Phi\s*-\s*Z|R\s*-\s*Z|Region|Lattice)[^\n]*?binning\s+n\.\s*(\d+)\s*""([^""]*)""(?:\s*,\s*generalized\s+particle\s+n\.\s*(-?\d+))?", RegexOptions.IgnoreCase);
        private static readonly Regex Coordinate = new Regex(@"(X|Y|Z|R|P)\s+coordinate:\s+from\s+(\S+)\s+to\s+(\S+)\s+(cm|rad)\s*,\s*(\d+)\s+bins", RegexOptions.IgnoreCase);
        private static readonly Regex Number = new Regex(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");

        public static List<ScoredField> Read(string text, string source, out string problem)
        {
            problem = null;
            var found = new List<ScoredField>();
            MatchCollection headers = Binning.Matches(text);
            if (headers.Count == 0) { problem = "no USRBIN binning in this file (looked for \"… binning n. N \"name\"\")"; return found; }
            for (int h = 0; h < headers.Count; h++)
            {
                Match header = headers[h];
                int end = h + 1 < headers.Count ? headers[h + 1].Index : text.Length;
                string block = text.Substring(header.Index, end - header.Index);
                string kind = Regex.Replace(header.Groups[1].Value, @"\s", "").ToLowerInvariant();
                if (kind == "region" || kind == "lattice") { problem = $"binning {header.Groups[2].Value} is per region or lattice cell: not a grid"; continue; }
                var field = new ScoredField
                {
                    Name = header.Groups[3].Value.Trim(),
                    Quantity = header.Groups[4].Success ? "generalized particle n. " + header.Groups[4].Value : "",
                    Grid = kind == "cartesian" ? ScoredGrid.Cartesian : ScoredGrid.Cylindrical,
                    Source = source + " (FLUKA USRBIN, binning " + header.Groups[2].Value + ")",
                };
                if (field.Name.Length == 0) field.Name = "binning " + header.Groups[2].Value;
                var axes = new Dictionary<char, double[]>();
                foreach (Match c in Coordinate.Matches(block))
                {
                    char axis = char.ToUpperInvariant(c.Groups[1].Value[0]);
                    if (!Parse(c.Groups[2].Value, out double low) || !Parse(c.Groups[3].Value, out double high)) continue;
                    axes[axis] = ScoredField.Uniform(low, high, int.Parse(c.Groups[5].Value, CultureInfo.InvariantCulture));
                }
                if (field.Grid == ScoredGrid.Cartesian)
                {
                    if (!axes.TryGetValue('X', out field.Edges0) || !axes.TryGetValue('Y', out field.Edges1) || !axes.TryGetValue('Z', out field.Edges2))
                    { problem = $"\"{field.Name}\": an X, Y or Z coordinate line is missing"; continue; }
                }
                else
                {
                    if (!axes.TryGetValue('R', out field.Edges0) || !axes.TryGetValue('Z', out field.Edges2))
                    { problem = $"\"{field.Name}\": an R or Z coordinate line is missing"; continue; }
                    field.Edges1 = axes.TryGetValue('P', out double[] phi) ? phi : ScoredField.Uniform(-Math.PI, Math.PI, 1);
                }
                int data = block.IndexOf("Data follow", StringComparison.OrdinalIgnoreCase);
                if (data < 0) { problem = $"\"{field.Name}\": no \"Data follow\" line"; continue; }
                int errorsAt = block.IndexOf("Percentage errors follow", data, StringComparison.OrdinalIgnoreCase);
                // the numbers begin after the line that announces them (its own "format (…)" holds digits)
                int valuesFrom = NextLine(block, data);
                string values = errorsAt >= 0 ? block.Substring(valuesFrom, errorsAt - valuesFrom) : block.Substring(valuesFrom);
                field.Values = Numbers(values, field.Cells);
                if (errorsAt >= 0)
                {
                    float[] percent = Numbers(block.Substring(NextLine(block, errorsAt)), field.Cells);
                    if (percent.Length == field.Cells)
                    {
                        field.Errors = new float[percent.Length];
                        for (int i = 0; i < percent.Length; i++) field.Errors[i] = percent[i] / 100f;
                    }
                }
                string wrong = field.Check();
                if (wrong != null) { problem = $"\"{field.Name}\": {wrong}"; continue; }
                found.Add(field);
            }
            return found;
        }

        /// <summary>
        /// USRBIN as FLUKA writes it (and usbsuw sums it): Fortran unformatted records — 4-byte length,
        /// the bytes, the length again, little-endian. A run header (title, date, weight, primaries), then
        /// for each binning a header of 86 bytes (number, name, type, scored quantity, then for each axis
        /// low, high, bins, width) and its values as single floats, the first axis fastest; after a record
        /// "STATISTICS", when present (usbsuw's sums), one record of relative errors per binning.
        /// Read as flair reads it. Type 1 and 11 (and 4, 14) are R–Φ–Z (x is r, y is φ); 2, 5, 8 (region,
        /// special) are not grids and are refused; the rest are Cartesian.
        /// </summary>
        public static List<ScoredField> ReadBinary(byte[] bytes, string source, out string problem)
        {
            problem = null;
            var found = new List<ScoredField>();
            var records = new List<(int Start, int Length)>();
            int at = 0;
            while (at + 8 <= bytes.Length)
            {
                int n = BitConverter.ToInt32(bytes, at);
                if (n < 0 || at + 8 + n > bytes.Length || BitConverter.ToInt32(bytes, at + 4 + n) != n)
                {
                    problem = "not a Fortran unformatted file (a record's two lengths disagree)";
                    return found;
                }
                records.Add((at + 4, n));
                at += 8 + n;
            }
            if (records.Count < 3 || records[0].Length < 116 || records[0].Length > 128) { problem = "no USRBIN run header (a first record of 116 to 128 bytes)"; return found; }
            string title = System.Text.Encoding.ASCII.GetString(bytes, records[0].Start, 80).Trim();
            var errorsFor = new List<ScoredField>();
            bool statistics = false;
            for (int r = 1; r < records.Count; r++)
            {
                (int start, int length) = records[r];
                if (length == 14 && System.Text.Encoding.ASCII.GetString(bytes, start, 10) == "STATISTICS") { statistics = true; continue; }
                if (statistics)
                {
                    // the errors, in order, one record of as many floats as the binning has cells
                    foreach (ScoredField f in errorsFor)
                        if (f.Errors == null && length == f.Cells * 4)
                        {
                            f.Errors = new float[f.Cells];
                            Buffer.BlockCopy(bytes, start, f.Errors, 0, length);
                            break;
                        }
                    continue;
                }
                if (length != 86) continue;
                int number = BitConverter.ToInt32(bytes, start);
                string name = System.Text.Encoding.ASCII.GetString(bytes, start + 4, 10).Trim();
                int type = BitConverter.ToInt32(bytes, start + 14), score = BitConverter.ToInt32(bytes, start + 18);
                float F(int offset) => BitConverter.ToSingle(bytes, start + offset);
                int I(int offset) => BitConverter.ToInt32(bytes, start + offset);
                int kind = Math.Abs(type) % 10;
                int cells = I(30) * I(46) * I(62);
                if (r + 1 >= records.Count || records[r + 1].Length != cells * 4) { problem = $"binning {number} \"{name}\": its values are not the record after it"; continue; }
                if (kind == 2 || kind == 5 || kind == 8) { problem = $"binning {number} \"{name}\" is per region or special: not a grid"; r++; continue; }
                var field = new ScoredField
                {
                    Name = name.Length > 0 ? name : "binning " + number,
                    Quantity = "generalized particle n. " + score,
                    Grid = kind == 1 || kind == 4 ? ScoredGrid.Cylindrical : ScoredGrid.Cartesian,
                    Source = source + " (FLUKA USRBIN binary" + (title.Length > 0 ? ", \"" + title + "\"" : "") + ", binning " + number + ")",
                    Edges0 = ScoredField.Uniform(F(22), F(26), I(30)),
                    Edges1 = ScoredField.Uniform(F(38), F(42), I(46)),
                    Edges2 = ScoredField.Uniform(F(54), F(58), I(62)),
                    Values = new float[cells],
                };
                Buffer.BlockCopy(bytes, records[r + 1].Start, field.Values, 0, cells * 4);
                r++;
                string wrong = field.Check();
                if (wrong != null) { problem = $"\"{field.Name}\": {wrong}"; continue; }
                found.Add(field);
                errorsFor.Add(field);
            }
            if (found.Count == 0 && problem == null) problem = "no grid binning in this file";
            return found;
        }

        private static int NextLine(string text, int at)
        {
            int newline = text.IndexOf('\n', at);
            return newline < 0 ? text.Length : newline + 1;
        }

        // The numbers of the text, up to `count` of them; lines of words between them (FLUKA writes
        // "accurate deposition along the tracks requested" and the like) are passed over.
        private static float[] Numbers(string text, int count)
        {
            var values = new List<float>(count);
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || char.IsLetter(trimmed[0])) continue;
                foreach (Match m in Number.Matches(trimmed))
                {
                    if (values.Count >= count) break;
                    if (Parse(m.Value, out double v)) values.Add((float)v);
                }
                if (values.Count >= count) break;
            }
            return values.ToArray();
        }

        private static bool Parse(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    /// <summary>
    /// Geant4's command-based scoring as /score/dumpQuantityToFile writes it: comment lines naming the
    /// mesh, the scorer and the columns ("# iX, iY, iZ, total(value) [MeV], total(val^2), entry"), then one
    /// line per cell. The dump does not say where the mesh is or how large: those are given here
    /// (<see cref="Mesh"/>), as they were given to /score/create/boxMesh or cylinderMesh.
    /// </summary>
    public static class Geant4Scoring
    {
        public sealed class Mesh
        {
            public bool Cylinder;
            /// <summary>Box: half-lengths along x, y, z (cm). Cylinder: radius (cm), unused, half-length along z (cm).</summary>
            public Vec3 Half = new Vec3(100, 100, 100);
            /// <summary>Where its middle is, in the detector's frame (cm).</summary>
            public Vec3 Centre;
        }

        public static ScoredField Read(string text, Mesh mesh, string source, out string problem)
        {
            problem = null;
            string meshName = "", scorer = "", unit = "";
            string[] columns = null;
            var rows = new List<double[]>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#')
                {
                    string body = line.TrimStart('#').Trim();
                    if (body.StartsWith("mesh name:", StringComparison.OrdinalIgnoreCase)) meshName = body.Substring(10).Trim();
                    else if (body.StartsWith("primitive scorer name:", StringComparison.OrdinalIgnoreCase)) scorer = body.Substring(22).Trim();
                    else if (body.Contains(",")) columns = body.Split(',');
                    continue;
                }
                string[] parts = line.Split(',');
                var row = new double[parts.Length];
                bool ok = true;
                for (int i = 0; i < parts.Length; i++) ok &= double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out row[i]);
                if (ok) rows.Add(row);
            }
            if (columns == null) { problem = "no line naming the columns (\"# iX, iY, iZ, total(value) …\")"; return null; }
            int a = -1, b = -1, c = -1, value = -1, squares = -1, entries = -1;
            for (int i = 0; i < columns.Length; i++)
            {
                string name = columns[i].Trim().ToLowerInvariant();
                if (name == "ix" || name == "ir") a = i;
                else if (name == "iy" || name == "iphi") b = i;
                else if (name == "iz") c = i;
                else if (name.StartsWith("total(value)")) { value = i; int open = columns[i].IndexOf('['), close = columns[i].IndexOf(']'); if (open >= 0 && close > open) unit = columns[i].Substring(open + 1, close - open - 1).Trim(); }
                else if (name.StartsWith("total(val^2)")) squares = i;
                else if (name == "entry") entries = i;
            }
            if (a < 0 || b < 0 || c < 0 || value < 0) { problem = "the columns are not the three indices and total(value)"; return null; }
            int n0 = 0, n1 = 0, n2 = 0;
            foreach (double[] row in rows) { n0 = Math.Max(n0, (int)row[a] + 1); n1 = Math.Max(n1, (int)row[b] + 1); n2 = Math.Max(n2, (int)row[c] + 1); }
            var field = new ScoredField
            {
                Name = scorer.Length > 0 ? scorer : meshName, Quantity = scorer, Unit = unit,
                Source = source + " (Geant4 scoring, mesh " + meshName + ")",
                Grid = mesh.Cylinder ? ScoredGrid.Cylindrical : ScoredGrid.Cartesian,
                Origin = mesh.Centre,
            };
            if (mesh.Cylinder)
            {
                field.Edges0 = ScoredField.Uniform(0, mesh.Half.X, n0);
                field.Edges1 = ScoredField.Uniform(0, 2 * Math.PI, n1); // Geant4's cylinder mesh starts φ at 0
                field.Edges2 = ScoredField.Uniform(-mesh.Half.Z, mesh.Half.Z, n2);
            }
            else
            {
                field.Edges0 = ScoredField.Uniform(-mesh.Half.X, mesh.Half.X, n0);
                field.Edges1 = ScoredField.Uniform(-mesh.Half.Y, mesh.Half.Y, n1);
                field.Edges2 = ScoredField.Uniform(-mesh.Half.Z, mesh.Half.Z, n2);
            }
            field.Values = new float[field.Cells];
            if (squares >= 0 && entries >= 0) field.Errors = new float[field.Cells];
            foreach (double[] row in rows)
            {
                int at = field.Index((int)row[a], (int)row[b], (int)row[c]);
                field.Values[at] = (float)row[value];
                if (field.Errors == null) continue;
                // relative error of the sum from the sum of squares and the number of entries
                double sum = row[value], sum2 = row[squares], n = row[entries];
                field.Errors[at] = n > 1 && sum != 0 ? (float)(Math.Sqrt(Math.Max(0, n * sum2 - sum * sum) / (n - 1)) / Math.Abs(sum)) : float.NaN;
            }
            problem = field.Check();
            return problem == null ? field : null;
        }
    }
}
