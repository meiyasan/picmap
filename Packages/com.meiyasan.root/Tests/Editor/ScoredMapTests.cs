using System;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using RootView.Physics;

namespace RootView.Tests
{
    /// <summary>
    /// Scored maps (A4b): what a FLUKA USRBIN text file and a Geant4 scoring dump hold is read cell for
    /// cell, in the detector's frame, its integral kept; φ ranges given from 0 to 2π are met; and a
    /// FLUKA and a Geant4 map of the same source agree where their cells coincide.
    /// </summary>
    public sealed class ScoredMapTests
    {
        // A source asymmetric in every direction, so that a swapped or mirrored axis shows.
        private static double Source(double x, double y, double z) => 1e-3 * (1 + 0.5 * x / 50) * (2 + 0.25 * y / 40) * (3 + z / 60) * (x > 0 ? 3 : 1);

        private static string F(double v) => v.ToString("0.0000E+00", CultureInfo.InvariantCulture);

        // As usbrea writes it: header, coordinate lines, "Data follow", ten numbers a line, errors after.
        private static string Usrbin(int nx, int ny, int nz, double xl, double xh, double yl, double yh, double zl, double zh, bool errors)
        {
            var text = new StringBuilder();
            text.AppendLine(" *****  synthetic  *****");
            text.AppendLine("  Total number of particles followed       100000, for a total weight of  1.0000E+05");
            text.AppendLine();
            text.AppendLine("  Cartesian binning n.   1  \"Dose      \" , generalized particle n.  228");
            text.AppendLine($"      X coordinate: from {F(xl)} to {F(xh)} cm,   {nx} bins ( {F((xh - xl) / nx)} cm wide)");
            text.AppendLine($"      Y coordinate: from {F(yl)} to {F(yh)} cm,   {ny} bins ( {F((yh - yl) / ny)} cm wide)");
            text.AppendLine($"      Z coordinate: from {F(zl)} to {F(zh)} cm,   {nz} bins ( {F((zh - zl) / nz)} cm wide)");
            text.AppendLine("      Data follow in a matrix A(ix,iy,iz), format (1(5x,1p,10(1x,e11.4)))");
            text.AppendLine();
            text.AppendLine("      accurate deposition along the tracks requested");
            void Matrix(Func<int, int, int, double> value)
            {
                int column = 0;
                text.Append("     ");
                for (int k = 0; k < nz; k++)
                    for (int j = 0; j < ny; j++)
                        for (int i = 0; i < nx; i++)
                        {
                            text.Append(' ').Append(F(value(i, j, k)));
                            if (++column % 10 == 0) text.AppendLine().Append("     ");
                        }
                text.AppendLine();
            }
            Matrix((i, j, k) => Source(xl + (i + 0.5) * (xh - xl) / nx, yl + (j + 0.5) * (yh - yl) / ny, zl + (k + 0.5) * (zh - zl) / nz));
            if (errors)
            {
                text.AppendLine();
                text.AppendLine("      Percentage errors follow in a matrix A(ix,iy,iz), format (1(5x,1p,10(1x,e11.4)))");
                text.AppendLine();
                Matrix((i, j, k) => 1 + i + 2 * j + 3 * k);
            }
            return text.ToString();
        }

        [Test]
        public void AUsrbinTextIsReadCellForCellInTheDetectorsFrame()
        {
            string text = Usrbin(8, 5, 6, -100, 100, -40, 60, -150, 150, true);
            var fields = FlukaUsrbin.Read(text, "synthetic", out string problem);
            Assert.IsNull(problem);
            Assert.AreEqual(1, fields.Count);
            ScoredField f = fields[0];
            Assert.AreEqual("Dose", f.Name);
            Assert.AreEqual("generalized particle n. 228", f.Quantity, "the quantity as the file states it, no table of codes");
            Assert.AreEqual(ScoredGrid.Cartesian, f.Grid);
            Assert.AreEqual(8 * 5 * 6, f.Cells);
            var random = new Random(3);
            double worst = 0;
            for (int n = 0; n < 2000; n++)
            {
                double x = -100 + 200 * random.NextDouble(), y = -40 + 100 * random.NextDouble(), z = -150 + 300 * random.NextDouble();
                int i = (int)((x + 100) / 25), j = (int)((y + 40) / 20), k = (int)((z + 150) / 50);
                double expected = Source(-100 + (i + 0.5) * 25, -40 + (j + 0.5) * 20, -150 + (k + 0.5) * 50);
                // the file holds five significant digits
                worst = Math.Max(worst, Math.Abs(f.ValueAt(new Vec3(x, y, z)) - expected) / expected);
                Assert.AreEqual((1 + i + 2 * j + 3 * k) / 100.0, f.ErrorAt(new Vec3(x, y, z)), 1e-6, "percentage errors as fractions, the same cell");
            }
            Assert.Less(worst, 6e-5, "the value read under a point is the source's in that cell");
            Assert.IsNaN(f.ValueAt(new Vec3(101, 0, 0)), "outside the grid: no value");
            double integral = 0;
            for (int k = 0; k < 6; k++) for (int j = 0; j < 5; j++) for (int i = 0; i < 8; i++)
                integral += double.Parse(F(Source(-100 + (i + 0.5) * 25, -40 + (j + 0.5) * 20, -150 + (k + 0.5) * 50)), CultureInfo.InvariantCulture) * 25 * 20 * 50;
            // values are kept as single-precision floats: each to 6e-8 of itself
            Assert.AreEqual(integral, f.Integral(), 1e-7 * integral, "the integral is kept through reading");
            Assert.Greater(f.ValueAt(new Vec3(50, 0, 0)), 2.5 * f.ValueAt(new Vec3(-50, 0, 0)), "+x is +x: three times the source there");
        }

        [Test]
        public void ACylindricalBinningWithPhiFromZeroToTwoPiIsMetAllTheWayRound()
        {
            var text = new StringBuilder();
            text.AppendLine("  R - Phi - Z binning n.   2  \"Fluence   \" , generalized particle n.  201");
            text.AppendLine("      R coordinate: from  0.0000E+00 to  1.0000E+02 cm,     2 bins ( 5.0000E+01 cm wide)");
            text.AppendLine("      P coordinate: from  0.0000E+00 to  6.2832E+00 rad,     4 bins ( 1.5708E+00 rad wide)");
            text.AppendLine("      Z coordinate: from -1.0000E+02 to  1.0000E+02 cm,     1 bins ( 2.0000E+02 cm wide)");
            text.AppendLine("      Data follow in a matrix A(ir,iphi,iz), format (1(5x,1p,10(1x,e11.4)))");
            text.AppendLine();
            // value = 10 × φ bin + r bin
            text.AppendLine("      0.0000E+00  1.0000E+00  1.0000E+01  1.1000E+01  2.0000E+01  2.1000E+01  3.0000E+01  3.1000E+01");
            var fields = FlukaUsrbin.Read(text.ToString(), "synthetic", out string problem);
            Assert.IsNull(problem);
            ScoredField f = fields[0];
            Assert.AreEqual(ScoredGrid.Cylindrical, f.Grid);
            Assert.AreEqual(0, f.ValueAt(new Vec3(10, 10, 0)), "first quadrant, inner ring");
            Assert.AreEqual(11, f.ValueAt(new Vec3(-60, 20, 0)), "second quadrant, outer ring");
            Assert.AreEqual(30, f.ValueAt(new Vec3(10, -10, 0)), "below the x axis: φ = −π/4 is 7π/4, the fourth bin");
            Assert.AreEqual(IntegralOf(f), f.Integral(), 1e-9 * IntegralOf(f));
        }

        private static double IntegralOf(ScoredField f)
        {
            double sum = 0;
            for (int j = 0; j < 4; j++)
                for (int i = 0; i < 2; i++)
                    sum += (10 * j + i) * 0.5 * ((i + 1) * 50.0 * (i + 1) * 50.0 - i * 50.0 * i * 50.0) * (6.2832 / 4) * 200; // φ as the file states it: to 6.2832 rad
            return sum;
        }

        [Test]
        public void AFlukaAndAGeant4MapOfTheSameSourceAgreeCellForCell()
        {
            // the same box, 8 × 5 × 6 cells, centred on (0, 10, 0)
            FlukaUsrbin.Read(Usrbin(8, 5, 6, -100, 100, -40, 60, -150, 150, false), "synthetic", out string problem).ForEach(_ => { });
            ScoredField fluka = FlukaUsrbin.Read(Usrbin(8, 5, 6, -100, 100, -40, 60, -150, 150, false), "synthetic", out problem)[0];
            var csv = new StringBuilder();
            csv.AppendLine("# mesh name: boxMesh_1");
            csv.AppendLine("# primitive scorer name: dose");
            csv.AppendLine("# iX, iY, iZ, total(value) [Gy], total(val^2), entry");
            for (int i = 0; i < 8; i++) for (int j = 0; j < 5; j++) for (int k = 0; k < 6; k++)
            {
                double v = Source(-100 + (i + 0.5) * 25, -40 + (j + 0.5) * 20, -150 + (k + 0.5) * 50);
                csv.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3:R},{4:R},{5}", i, j, k, v, v * v / 10, 10));
            }
            var mesh = new Geant4Scoring.Mesh { Half = new Vec3(100, 50, 150), Centre = new Vec3(0, 10, 0) };
            ScoredField geant4 = Geant4Scoring.Read(csv.ToString(), mesh, "synthetic", out problem);
            Assert.IsNull(problem);
            Assert.AreEqual("Gy", geant4.Unit, "the unit as the dump states it");
            Assert.AreEqual(fluka.Cells, geant4.Cells);
            var random = new Random(5);
            for (int n = 0; n < 1000; n++)
            {
                var p = new Vec3(-99 + 198 * random.NextDouble(), -39 + 98 * random.NextDouble(), -149 + 298 * random.NextDouble());
                Assert.AreEqual(geant4.ValueAt(p), fluka.ValueAt(p), 6e-5 * Math.Abs(geant4.ValueAt(p)), "at " + p);
            }
            Assert.AreEqual(0, geant4.ErrorAt(new Vec3(0, 10, 0)), 1e-6, "ten equal entries: no spread");
        }

        // A Fortran unformatted record: its length, its bytes, its length again (little-endian).
        private static void Record(System.IO.BinaryWriter w, byte[] body)
        {
            w.Write(body.Length);
            w.Write(body);
            w.Write(body.Length);
        }

        private static byte[] Floats(float[] values)
        {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        // A binning's header as FLUKA writes it: "=i10siiffifffifffififff", 86 bytes.
        private static byte[] BinningHeader(int number, string name, int type, int score, float[] lo, float[] hi, int[] n)
        {
            var m = new System.IO.MemoryStream();
            var w = new System.IO.BinaryWriter(m);
            w.Write(number);
            w.Write(Encoding.ASCII.GetBytes(name.PadRight(10).Substring(0, 10)));
            w.Write(type);
            w.Write(score);
            for (int a = 0; a < 3; a++) { w.Write(lo[a]); w.Write(hi[a]); w.Write(n[a]); w.Write((hi[a] - lo[a]) / n[a]); }
            w.Write(0); w.Write(0f); w.Write(0f); w.Write(0f);
            return m.ToArray();
        }

        [Test]
        public void AUsrbinBinaryFileIsReadAsFlukaWritesIt()
        {
            var m = new System.IO.MemoryStream();
            var w = new System.IO.BinaryWriter(m);
            // run header: title, date, weight, primaries (120 bytes)
            var header = new System.IO.MemoryStream();
            var h = new System.IO.BinaryWriter(header);
            h.Write(Encoding.ASCII.GetBytes("synthetic run".PadRight(80)));
            h.Write(Encoding.ASCII.GetBytes("14/10/2026 12:00".PadRight(32)));
            h.Write(1e5f);
            h.Write(100000);
            Record(w, header.ToArray());
            // a Cartesian binning, 4 × 3 × 2, then an R–Φ–Z one, 2 × 4 × 1
            var cart = new float[24];
            for (int k = 0; k < 2; k++) for (int j = 0; j < 3; j++) for (int i = 0; i < 4; i++) cart[i + 4 * (j + 3 * k)] = 100 * i + 10 * j + k + 1;
            Record(w, BinningHeader(1, "DoseCart", 10, 228, new[] { -100f, -60f, -50f }, new[] { 100f, 60f, 50f }, new[] { 4, 3, 2 }));
            Record(w, Floats(cart));
            var cyl = new float[8];
            for (int j = 0; j < 4; j++) for (int i = 0; i < 2; i++) cyl[i + 2 * j] = 10 * j + i;
            Record(w, BinningHeader(2, "Fluence", 11, 201, new[] { 0f, 0f, -100f }, new[] { 100f, 6.2831855f, 100f }, new[] { 2, 4, 1 }));
            Record(w, Floats(cyl));
            // usbsuw's sums: STATISTICS, then each binning's relative errors
            Record(w, Encoding.ASCII.GetBytes("STATISTICS".PadRight(14)));
            var err = new float[24];
            for (int c = 0; c < 24; c++) err[c] = 0.01f * (c + 1);
            Record(w, Floats(err));
            var fields = FlukaUsrbin.ReadBinary(m.ToArray(), "synthetic.bnn", out string problem);
            Assert.IsNull(problem);
            Assert.AreEqual(2, fields.Count);
            ScoredField a = fields[0], b = fields[1];
            Assert.AreEqual("DoseCart", a.Name);
            Assert.AreEqual(ScoredGrid.Cartesian, a.Grid, "type 10 (Cartesian, with symmetry flags) is a Cartesian grid");
            Assert.AreEqual(100 * 3 + 10 * 2 + 1 + 1, a.ValueAt(new Vec3(80, 50, 30)), "cell (3, 2, 1), x fastest");
            Assert.AreEqual(0.01 * (3 + 4 * (2 + 3 * 1) + 1), a.ErrorAt(new Vec3(80, 50, 30)), 1e-6, "its error from the STATISTICS block");
            Assert.AreEqual(ScoredGrid.Cylindrical, b.Grid, "type 11: R–Φ–Z");
            Assert.AreEqual(31, b.ValueAt(new Vec3(60, -10, 0)), "outer ring, φ just below 2π: the fourth bin");
            Assert.IsNull(b.Errors, "no errors were written for it");
            StringAssert.Contains("synthetic run", a.Source);
            FlukaUsrbin.ReadBinary(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, "x", out problem);
            StringAssert.Contains("Fortran", problem);
        }

        [Test]
        public void AFileThatIsNotAGridIsRefusedAndSaysWhy()
        {
            FlukaUsrbin.Read("nothing here", "x", out string problem);
            StringAssert.Contains("no USRBIN binning", problem);
            Assert.IsNull(Geant4Scoring.Read("1,2,3\n", new Geant4Scoring.Mesh(), "x", out problem));
            StringAssert.Contains("columns", problem);
        }
    }
}
