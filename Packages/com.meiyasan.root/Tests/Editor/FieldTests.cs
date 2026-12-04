using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using RootView.EditorTools;
using RootView.Physics;

namespace RootView.Tests
{
    /// <summary>
    /// The magnetic field: a map on a grid, read from the text tables maps are published as, and
    /// checked for size, sign and orientation against the experiment's own map where it is on this
    /// machine.
    /// </summary>
    public sealed class FieldTests
    {
        private string directory;

        [OneTimeSetUp]
        public void MakeDirectory()
        {
            directory = Path.Combine(Path.GetTempPath(), "rootview-field-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
        }

        [OneTimeTearDown]
        public void RemoveDirectory()
        {
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        // A smooth field that is its own divergence-free pair to first order: a solenoid-like bump.
        private static void Smooth(double r, double z, out double br, out double bz)
        {
            const double length = 150;
            bz = -1.7 * Math.Exp(-(r * r + z * z) / (2 * length * length));
            br = -0.5 * r * z / (length * length) * bz;
        }

        private static GridField SmoothGrid(double step)
        {
            var r = new GridAxis(0, step, (int)Math.Round(400 / step) + 1);
            var z = new GridAxis(-400, step, (int)Math.Round(800 / step) + 1);
            var br = new float[r.Count * z.Count];
            var bz = new float[br.Length];
            for (int i = 0; i < r.Count; i++)
                for (int k = 0; k < z.Count; k++)
                {
                    Smooth(r.At(i), z.At(k), out double a, out double b);
                    br[i * z.Count + k] = (float)a;
                    bz[i * z.Count + k] = (float)b;
                }
            return GridField.Cylindrical(r, z, br, bz);
        }

        [Test]
        public void AGridGivesItsOwnValuesAtItsPointsAndStraightLinesBetween()
        {
            // Br = 0.01 r, Bz = 2 - 0.004 z: linear, so linear interpolation is exact.
            var r = new GridAxis(0, 10, 6);
            var z = new GridAxis(-20, 5, 9);
            var br = new float[r.Count * z.Count];
            var bz = new float[br.Length];
            for (int i = 0; i < r.Count; i++)
                for (int k = 0; k < z.Count; k++)
                {
                    br[i * z.Count + k] = (float)(0.01 * r.At(i));
                    bz[i * z.Count + k] = (float)(2 - 0.004 * z.At(k));
                }
            GridField field = GridField.Cylindrical(r, z, br, bz);
            Assert.That(field.At(new Vec3(30, 0, 5)).X, Is.EqualTo(0.3).Within(1e-6), "at a grid point");
            Assert.That(field.At(new Vec3(30, 0, 5)).Z, Is.EqualTo(1.98).Within(1e-6));
            // Between points, and off the x axis: the radial part points away from the axis.
            Vec3 b = field.At(new Vec3(12, -16, 7.3));
            Assert.That(b.X, Is.EqualTo(0.12).Within(1e-6));
            Assert.That(b.Y, Is.EqualTo(-0.16).Within(1e-6));
            Assert.That(b.Z, Is.EqualTo(2 - 0.004 * 7.3).Within(1e-6));
            Assert.That(field.At(new Vec3(0, 0, 3)).Perp, Is.EqualTo(0), "nothing radial on the axis");
            // Outside the grid there is no field; its very edge is still inside.
            Assert.That(field.At(new Vec3(50, 0, 20)).Z, Is.EqualTo(1.92).Within(1e-6));
            Assert.That(field.At(new Vec3(50.01, 0, 0)), Is.EqualTo(Vec3.Zero));
            Assert.That(field.At(new Vec3(0, 0, -20.01)), Is.EqualTo(Vec3.Zero));
            Assert.That(field.MaxStrength, Is.EqualTo(Math.Sqrt(0.5 * 0.5 + 2.08 * 2.08)).Within(1e-6));
            // Scaled and stood elsewhere.
            field.Scale = -0.5;
            field.Origin = new Vec3(100, 0, 0);
            Assert.That(field.At(new Vec3(130, 0, 5)).X, Is.EqualTo(-0.15).Within(1e-6));
            Assert.That(field.MaxStrength, Is.EqualTo(0.5 * Math.Sqrt(0.5 * 0.5 + 2.08 * 2.08)).Within(1e-6));
        }

        [Test]
        public void InterpolationErrorShrinksWithTheSquareOfTheGrid()
        {
            var random = new System.Random(11);
            double Worst(GridField field)
            {
                double worst = 0;
                for (int n = 0; n < 20000; n++)
                {
                    double r = random.NextDouble() * 400, z = -400 + random.NextDouble() * 800, phi = random.NextDouble() * 2 * Math.PI;
                    Smooth(r, z, out double br, out double bz);
                    Vec3 got = field.At(new Vec3(r * Math.Cos(phi), r * Math.Sin(phi), z));
                    var expected = new Vec3(br * Math.Cos(phi), br * Math.Sin(phi), bz);
                    worst = Math.Max(worst, (got - expected).Magnitude);
                }
                return worst;
            }
            double coarse = Worst(SmoothGrid(8)), fine = Worst(SmoothGrid(2));
            UnityEngine.Debug.Log($"RootView field test — worst interpolation error at 20,000 random points of a 1.7 T bump 1.5 m wide: {coarse * 1e4:F2} G on an 8 cm grid, {fine * 1e4:F3} G on a 2 cm grid (ratio {coarse / fine:F1})");
            Assert.That(fine, Is.LessThan(1e-4), "under a gauss on a 2 cm grid");
            Assert.That(coarse / fine, Is.InRange(10, 22), "second order: a grid four times finer is sixteen times closer");
        }

        [Test]
        public void AMapIsReadFromItsTextTableWhateverOrderItsRowsAreIn()
        {
            // r in mm, field in kG, said by the name; rows in a scrambled order under a header line.
            string path = Path.Combine(directory, "test_rad_coords_mm_kG.txt");
            var lines = new List<string>();
            for (int i = 0; i < 4; i++)
                for (int k = 0; k < 5; k++)
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2}\t{3}", 100 * i, -200 + 100 * k, 0.5 * i, 10 + k));
            var random = new System.Random(3);
            for (int i = lines.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (lines[i], lines[j]) = (lines[j], lines[i]);
            }
            lines.Insert(0, "# r z Br Bz");
            File.WriteAllLines(path, lines, Encoding.ASCII);

            GridField field = FieldMapReader.Read(path, out FieldMapFormat format, out FieldMapReport report);
            Assert.That(format.Kind, Is.EqualTo(FieldGridKind.Cylindrical));
            Assert.That(format.LengthToCm, Is.EqualTo(0.1));
            Assert.That(format.FieldToTesla, Is.EqualTo(0.1));
            Assert.That(report.Rows, Is.EqualTo(20));
            Assert.That(report.Missing, Is.EqualTo(0));
            Assert.That(field.Axes[0].Count, Is.EqualTo(4));
            Assert.That(field.Axes[0].Step, Is.EqualTo(10).Within(1e-9), "100 mm is 10 cm");
            Assert.That(field.Axes[1].Min, Is.EqualTo(-20).Within(1e-9));
            Assert.That(field.Axes[1].Count, Is.EqualTo(5));
            // r = 200 mm, z = 100 mm: Br = 1 kG, Bz = 13 kG.
            Vec3 b = field.At(new Vec3(20, 0, 10));
            Assert.That(b.X, Is.EqualTo(0.1).Within(1e-6));
            Assert.That(b.Z, Is.EqualTo(1.3).Within(1e-6));

            // Kept in binary and read back the same; a stamp that does not match is refused.
            string cache = Path.Combine(directory, "test.rvf");
            FieldMapReader.SaveCache(cache, field, "stamp-1");
            GridField back = FieldMapReader.LoadCache(cache, "stamp-1");
            Assert.That(back, Is.Not.Null);
            Assert.That(back.At(new Vec3(13, 4, -7)), Is.EqualTo(field.At(new Vec3(13, 4, -7))));
            Assert.That(FieldMapReader.LoadCache(cache, "stamp-2"), Is.Null, "made from another file: read the source again");

            // Six numbers a line: a full map, here with a field along x that grows with y.
            string full = Path.Combine(directory, "dipole_XYZ_coords_cm_T.txt");
            var rows = new List<string>();
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    for (int k = 0; k < 2; k++)
                        rows.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3} 0 0", -10 + 10 * i, 5 * j, 100 * k, 0.2 * j));
            File.WriteAllLines(full, rows, Encoding.ASCII);
            GridField dipole = FieldMapReader.Read(full, out FieldMapFormat fullFormat, out _);
            Assert.That(fullFormat.Kind, Is.EqualTo(FieldGridKind.Cartesian));
            Assert.That(dipole.At(new Vec3(-3, 7.5, 40)).X, Is.EqualTo(0.3).Within(1e-6));
            Assert.That(dipole.At(new Vec3(-3, 7.5, 40)).Y, Is.EqualTo(0));
            Assert.That(dipole.At(new Vec3(-3, 11, 40)), Is.EqualTo(Vec3.Zero), "outside in y");

            // A table that is not a grid is refused, not turned into one.
            string scattered = Path.Combine(directory, "scattered.txt");
            var points = new List<string>();
            for (int n = 0; n < 60; n++)
                points.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1} 0 1", random.NextDouble() * 100, random.NextDouble() * 100));
            File.WriteAllLines(scattered, points, Encoding.ASCII);
            Assert.Throws<InvalidDataException>(() => FieldMapReader.Read(scattered, out _, out _));
        }

        /// <summary>
        /// The radius of curvature from first principles — the SI values of the charge and the
        /// speed of light — and not from the 0.2998 the stepper carries: R = p / (q B).
        /// </summary>
        [Test]
        public void TheRadiusIsRightFromFirstPrinciples()
        {
            const double electronCharge = 1.602176634e-19, lightSpeed = 299792458.0; // exact, SI 2019
            double momentumSi = 1.0e9 * electronCharge / lightSpeed;                   // 1 GeV/c in kg m/s
            double metres = momentumSi / (electronCharge * 1.7);
            Assert.That(metres, Is.EqualTo(1.96214).Within(1e-5));
            Assert.That(LorentzStepper.Radius(1.0, 1.7, 1) / 100, Is.EqualTo(metres).Within(1e-12));
            // Orders of magnitude one should know by heart: 1 GeV/c in 1 T turns in 3.3 m; an LHC
            // proton (7 TeV) in 8.33 T in 2.8 km.
            Assert.That(LorentzStepper.Radius(1.0, 1.0, 1) / 100, Is.EqualTo(3.3356).Within(1e-4));
            Assert.That(LorentzStepper.Radius(7000.0, 8.33, 1) / 100, Is.EqualTo(2803).Within(1));
        }

        /// <summary>
        /// The field drawn in the scene is read where the detector's frame says, mirror included:
        /// a field that grows toward the detector's +x is found growing toward the world's -x, and
        /// z is z.
        /// </summary>
        [Test]
        public void TheFieldShownLandsWhereTheDetectorsFrameSays()
        {
            var x = new GridAxis(-100, 100, 3);
            var y = new GridAxis(-100, 100, 3);
            var z = new GridAxis(-200, 100, 5);
            int n = x.Count * y.Count * z.Count;
            var bx = new float[n];
            var by = new float[n];
            var bz = new float[n];
            for (int i = 0; i < x.Count; i++)
                for (int j = 0; j < y.Count; j++)
                    for (int k = 0; k < z.Count; k++)
                        bz[(i * y.Count + j) * z.Count + k] = (float)(1 + 0.004 * x.At(i) + 0.001 * z.At(k)); // 0.6 to 1.4 across x, 0.8 to 1.2 along z
            GridField field = GridField.Cartesian(x, y, z, bx, by, bz);
            var host = new UnityEngine.GameObject("RootView test field") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            try
            {
                host.transform.position = new UnityEngine.Vector3(3f, -1f, 2f);
                var volume = host.AddComponent<RootView.Rendering.FieldVolume>();
                volume.Show(field, new Vec3(-100, -100, -200), new Vec3(100, 100, 200));
                Assert.That(volume.Drawn, Does.Contain("sampled"));
                Assert.That(volume.BoxMin, Is.EqualTo(new Vec3(-100, -100, -200)));
                UnityEngine.Vector3 at = host.transform.position;
                Assert.That(volume.StrengthAtWorld(at), Is.EqualTo(1.0).Within(1e-6));
                Assert.That(volume.StrengthAtWorld(at + new UnityEngine.Vector3(-0.5f, 0, 0)), Is.EqualTo(1.2).Within(1e-5), "the detector's +x is the world's -x");
                Assert.That(volume.StrengthAtWorld(at + new UnityEngine.Vector3(0.5f, 0, 0)), Is.EqualTo(0.8).Within(1e-5));
                Assert.That(volume.StrengthAtWorld(at + new UnityEngine.Vector3(0, 0, 1.5f)), Is.EqualTo(1.15).Within(1e-5), "z is z");
                Assert.That(volume.StrengthAtWorld(at + new UnityEngine.Vector3(0, 0, -1.5f)), Is.EqualTo(0.85).Within(1e-5));
                Assert.That(volume.ScaleTop, Is.EqualTo(1.6f).Within(1e-5), "the scale's top is the field's largest");
                Assert.That(host.transform.Find("Field (generated)"), Is.Not.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        /// <summary>
        /// A map given a quarter of the plane across the beam per file, each seen as the first quarter
        /// (LHCb's dipole maps): put together into the whole plane with Bx and Bz the right way round on
        /// each side. The field here is known everywhere — By = −1 + 0.001 z, Bx = 1e-5 x y, Bz = 2e-4 y,
        /// a dipole's symmetries — and each file holds it seen from its own quarter.
        /// </summary>
        [Test]
        public void AMapGivenAQuarterPerFileIsPutTogetherTheRightWayRound()
        {
            const int nx = 4, ny = 3, nz = 5;
            Vec3 Field(double x, double y, double z) => new Vec3(1e-5 * x * y, -1 + 0.001 * z, 2e-4 * y);
            for (int q = 0; q < 4; q++)
            {
                var lines = new List<string> { "DETECTOR", "# Units are in cgs", "GEOMETRY", "#  DX DY DZ NX NY NZ Z_OFFSET",
                    string.Format(CultureInfo.InvariantCulture, "10.0 20.0 50.0 {0} {1} {2} -100.0", nx, ny, nz) };
                for (int iz = 0; iz < nz; iz++)
                    for (int iy = 0; iy < ny; iy++)
                        for (int ix = 0; ix < nx; ix++)
                        {
                            Vec3 b = Field(10 * ix, 20 * iy, -100 + 50 * iz); // seen from the first quarter
                            lines.Add(string.Format(CultureInfo.InvariantCulture, "{0:R} {1:R} {2:R}", b.X * 1e4, b.Y * 1e4, b.Z * 1e4));
                        }
                lines.Add("END GEOMETRY");
                File.WriteAllLines(Path.Combine(directory, $"dipole.c{q + 1}.down.cdf"), lines, Encoding.ASCII);
            }
            string path = Path.Combine(directory, "dipole.c1.down.cdf");
            GridField field = FieldMapReader.Read(path, out FieldMapFormat format, out FieldMapReport report);
            Assert.That(format.Quadrants, Is.True, format.Reason);
            Assert.That(report.Rows, Is.EqualTo(4 * nx * ny * nz));
            Assert.That(field.Axes[0].Count, Is.EqualTo(2 * nx - 1));
            Assert.That(field.Axes[0].Min, Is.EqualTo(-30).Within(1e-9));
            Assert.That(field.Axes[1].Max, Is.EqualTo(40).Within(1e-9));
            Assert.That(field.Axes[2].Min, Is.EqualTo(-100).Within(1e-9));
            var random = new System.Random(5);
            double worst = 0;
            for (int n = 0; n < 2000; n++)
            {
                double x = -30 + 60 * random.NextDouble(), y = -40 + 80 * random.NextDouble(), z = -100 + 200 * random.NextDouble();
                worst = Math.Max(worst, (field.At(new Vec3(x, y, z)) - Field(x, y, z)).Magnitude);
            }
            // Bx = 1e-5 x y is bilinear in each cell, and so interpolated exactly; so is the rest.
            Assert.That(worst, Is.LessThan(1e-6), "every quarter's field the right way round");

            // LHCb's own map, where it is on this machine: the dipole's 1 T or so downwards.
            string lhcb = Path.Combine(Toolchain.VarDirectory, "data", "lhcb", "field", "field.v8r1.c1.down.cdf");
            if (!File.Exists(lhcb)) return;
            GridField dipole = FieldMapReader.Read(lhcb, out _, out FieldMapReport read);
            Vec3 centre = dipole.At(new Vec3(0, 0, 500));
            double integral = 0;
            for (double z = -50; z < 1400; z += 1) integral += dipole.At(new Vec3(0, 0, z)).Y * 0.01;
            UnityEngine.Debug.Log($"RootView field test — LHCb {dipole.Description}; {read.Rows:N0} rows in {read.Seconds:F2} s; B at z = 5 m: ({centre.X:F4}, {centre.Y:F4}, {centre.Z:F4}) T; ∫By dz on the axis {integral:F3} T·m");
            Assert.That(centre.Y, Is.InRange(-1.2, -0.9), "the 'down' polarity: By along −y");
            Assert.That(Math.Abs(integral), Is.InRange(3.6, 4.4), "the dipole's 4 T·m");
        }

        private static string Marco()
        {
            string fields = Path.Combine(Toolchain.VarDirectory, "data", "fields");
            if (!Directory.Exists(fields)) return null;
            string[] found = Directory.GetFiles(fields, "MARCO*BMap.txt");
            return found.Length > 0 ? found[0] : null;
        }

        /// <summary>
        /// A detector's own solenoid map, as its experiment publishes it (kept on this machine): its size, its sign (the field is
        /// along -z), its lopsidedness in z (which shows that z has not been turned round), and how
        /// well a 2 cm grid is interpolated — measured by leaving out every other point and asking
        /// for it back.
        /// </summary>
        [Test]
        public void TheSolenoidMapIsReadTheRightWayRoundAndTheRightSize()
        {
            string path = Marco();
            Assume.That(path != null, "the sample solenoid field map is not in var/data/fields on this machine");
            GridField field = FieldMapReader.Read(path, out FieldMapFormat format, out FieldMapReport report);
            UnityEngine.Debug.Log($"RootView field test — {Path.GetFileName(path)}: {format.Reason}; {report.Rows:N0} rows in {report.Seconds:F2} s; r {field.Axes[0]}, z {field.Axes[1]}; up to {field.MaxStrength:F4} T");
            Assert.That(format.Kind, Is.EqualTo(FieldGridKind.Cylindrical));
            Assert.That(report.Missing, Is.EqualTo(0));
            Assert.That(field.Axes[0].Step, Is.EqualTo(2).Within(1e-9));
            Assert.That(field.Axes[1].Step, Is.EqualTo(2).Within(1e-9));

            // The numbers in the file itself (read with awk, not with this reader).
            Assert.That(field.At(Vec3.Zero).Z, Is.EqualTo(-1.7063).Within(1e-4), "1.7 T, along -z");
            Assert.That(field.At(new Vec3(0, 0, -200)).Z, Is.EqualTo(-0.8703).Within(1e-4));
            Assert.That(field.At(new Vec3(0, 0, 200)).Z, Is.EqualTo(-0.7399).Within(1e-4), "weaker at +2 m than at -2 m: z is the right way round");
            Assert.That(field.At(new Vec3(200, 0, 0)).Z, Is.EqualTo(0.9158).Within(1e-4), "the flux returns outside the coil");
            Assert.That(field.At(new Vec3(0, 200, 0)).Z, Is.EqualTo(0.9158).Within(1e-4), "the same all the way round");
            Assert.That(field.MaxStrength, Is.EqualTo(2.0030).Within(1e-3));
            Assert.That(field.At(new Vec3(0, 0, 500)).Magnitude, Is.LessThan(0.01), "gone by 5 m along the beam");

            // Leave out every other point, interpolate it back from its neighbours 4 cm apart.
            GridAxis r = field.Axes[0], z = field.Axes[1];
            float[] br = field.Component(0), bz = field.Component(1);
            double worst = 0, sum = 0;
            long n = 0;
            int worstR = 0, worstZ = 0;
            for (int i = 1; i + 1 < r.Count; i += 2)
                for (int k = 1; k + 1 < z.Count; k += 2)
                {
                    double zr = 0.25 * (br[(i - 1) * z.Count + k - 1] + br[(i + 1) * z.Count + k - 1] + br[(i - 1) * z.Count + k + 1] + br[(i + 1) * z.Count + k + 1]);
                    double zz = 0.25 * (bz[(i - 1) * z.Count + k - 1] + bz[(i + 1) * z.Count + k - 1] + bz[(i - 1) * z.Count + k + 1] + bz[(i + 1) * z.Count + k + 1]);
                    double error = Math.Sqrt(Math.Pow(zr - br[i * z.Count + k], 2) + Math.Pow(zz - bz[i * z.Count + k], 2));
                    sum += error;
                    n++;
                    if (error > worst)
                    {
                        worst = error;
                        worstR = i;
                        worstZ = k;
                    }
                }
            // Inside the tracker (r < 80 cm, |z| < 150 cm), where tracks are measured.
            double inner = 0;
            for (int i = 1; r.At(i) < 80; i += 2)
                for (int k = 1; k + 1 < z.Count; k += 2)
                {
                    if (Math.Abs(z.At(k)) > 150) continue;
                    double zz = 0.25 * (bz[(i - 1) * z.Count + k - 1] + bz[(i + 1) * z.Count + k - 1] + bz[(i - 1) * z.Count + k + 1] + bz[(i + 1) * z.Count + k + 1]);
                    inner = Math.Max(inner, Math.Abs(zz - bz[i * z.Count + k]));
                }
            UnityEngine.Debug.Log($"RootView field test — every other point left out and interpolated back from 4 cm: mean error {sum / n * 1e4:F2} G, worst {worst * 1e4:F0} G at r = {r.At(worstR):F0}, z = {z.At(worstZ):F0} cm (in the return steel, where the field jumps from plate to gap); inside the tracker worst {inner * 1e4:F2} G. On the file's own 2 cm grid the error is about a quarter of these.");
            Assert.That(inner, Is.LessThan(5e-4), "under 5 gauss inside the tracker even from 4 cm");
        }

        /// <summary>In that solenoid's field a positive particle turns the other way than in a field along +z.</summary>
        [Test]
        public void APositiveParticleInTheSolenoidMapsFieldTurnsTowardPlusY()
        {
            string path = Marco();
            Assume.That(path != null, "the sample solenoid field map is not in var/data/fields on this machine");
            GridField field = FieldMapReader.Read(path, out _, out _);
            var points = new List<TrackPoint>();
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 60;
            LorentzStepper.Propagate(Vec3.Zero, new Vec3(1, 0, 0), +1, 0.13957, 0, field, options, points, new ItemRef(ItemKind.Particle, 0), Stage.Generator, "test");
            Vec3 end = points[points.Count - 1].Position;
            // F = q v x B with v along +x and B along -z: along +y.
            Assert.That(end.Y, Is.GreaterThan(0));
            // The sagitta of a 60 cm arc of radius p / (0.3 B): s^2 / (2 R), with B about 1.71 to 1.74 T on the way.
            double radius = LorentzStepper.Radius(1.0, 1.72, 1);
            Assert.That(end.Y, Is.EqualTo(60.0 * 60.0 / (2 * radius)).Within(0.25), "9.3 cm of bend in 60 cm");
            Assert.That(Math.Abs(end.Z), Is.LessThan(0.5), "in the midplane the field is along the axis: the track stays in it");
        }

        // ---- magnets of a detector description (DD4hep's MultipoleMagnet) ----------------------------

        [Test]
        public void AMultipoleMagnetIsDd4hepsFormulaInItsTiltedRegion()
        {
            // A dipole of 1.2 T and a quadrupole of -8 T/m, in a tube of radius 20 cm and length 120 cm,
            // at x = -15 cm, z = 640 cm, turned by -25 mrad about y (DD4hep's placement, row by row).
            double a = -0.025, c = Math.Cos(a), s = Math.Sin(a);
            double[] placement = { c, 0, s, -15, 0, 1, 0, 0, -s, 0, c, 640 };
            var m = new MultipoleField("test", new[] { 1.2, -8.0 }, new[] { 0.0, 0.0 }, 0, placement, true, 0, 20, 0, 0, 60);
            Vec3 Inside(double x, double y, double z) => m.ToDetector(new Vec3(x, y, z));
            // On the axis: the dipole alone, along the magnet's y (which is the detector's y here).
            Vec3 b = m.At(Inside(0, 0, 0));
            Assert.That(b.Y, Is.EqualTo(1.2).Within(1e-12));
            Assert.That(Math.Abs(b.X) + Math.Abs(b.Z), Is.LessThan(1e-12));
            // 5 cm along the magnet's x: By = B0 + g x (x in metres), turned back with the magnet.
            b = m.At(Inside(5, 0, 30));
            Assert.That(b.Y, Is.EqualTo(1.2 - 8.0 * 0.05).Within(1e-12));
            // 4 cm along its y: Bx = g y, in the magnet's x, which is tilted in the detector by the turn.
            b = m.At(Inside(0, 4, -50));
            Assert.That(b.X, Is.EqualTo(-8.0 * 0.04 * c).Within(1e-12));
            Assert.That(b.Z, Is.EqualTo(-8.0 * 0.04 * -s).Within(1e-12));
            // Outside the region: nothing.
            Assert.That(m.At(Inside(21, 0, 0)).Magnitude, Is.EqualTo(0));
            Assert.That(m.At(Inside(0, 0, 61)).Magnitude, Is.EqualTo(0));
            // The point goes in and comes back.
            Vec3 p = new Vec3(3, -7, 700);
            Assert.That((m.ToDetector(m.ToLocal(p)) - p).Magnitude, Is.LessThan(1e-9));
            Assert.That(m.Kind, Does.Contain("dipole 1.2 T").And.Contain("quadrupole -8 T/m"));
        }

        // The fields of a detector's DD4hep description, as DD4hep evaluated them in its experiment's container
        // (Native~/share/dd4hep_fields.C), with DD4hep's own field at 154 points. Kept on this machine for checking.
        private static string MagnetSample
        {
            get
            {
                string fields = Path.Combine(Toolchain.VarDirectory, "data", "fields");
                string[] found = Directory.Exists(fields) ? Directory.GetFiles(fields, "*.fields.json") : new string[0];
                return found.Length > 0 ? found[0] : Path.Combine(fields, "sample.fields.json");
            }
        }

        [Test]
        public void TheMagnetsOfADescriptionAreDd4hepsAtItsOwnPoints()
        {
            Assume.That(File.Exists(MagnetSample), "the sample fields file is not on this machine");
            MagnetFields read = MagnetFields.Read(MagnetSample, out string problem);
            Assert.That(read, Is.Not.Null, problem);
            Assert.That(read.Magnets.Count, Is.EqualTo(15));
            Assert.That(read.NotDescribed.Count, Is.EqualTo(3), "the three field maps of the experiment's own class");
            var sum = new SumOfFields(read.Magnets.ToArray());
            int compared = 0;
            double worst = 0;
            foreach ((Vec3 at, Vec3 b) in read.Samples)
            {
                bool inMagnet = false;
                foreach (MultipoleField m in read.Magnets) inMagnet |= m.Inside(m.ToLocal(at));
                if (!inMagnet) continue;
                Vec3 d = sum.At(at) - b;
                worst = Math.Max(worst, Math.Sqrt(d.X * d.X + d.Y * d.Y)); // along z DD4hep adds its solenoid map's tail
                compared++;
            }
            Assert.That(compared, Is.GreaterThan(80));
            Assert.That(worst, Is.LessThan(1e-9), $"the transverse field as DD4hep has it, to {worst:G2} T");

            // A proton of the beam's momentum follows the design orbit through the forward magnets.
            var momentum = new Vec3(-100 * Math.Sin(0.025), 0, 100 * Math.Cos(0.025));
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 4300;
            options.StepCm = 1;
            var path = new List<TrackPoint>();
            LorentzStepper.Propagate(new Vec3(0, 0, 0), momentum, 1, 0.938272, 0, sum, options, path);
            foreach (MultipoleField m in read.Magnets)
            {
                if (m.Centre.Z < 500 || m.Centre.X == 0) continue; // the hadron side's magnets
                TrackPoint there = path.Find(point => point.Position.Z >= m.Centre.Z);
                Vec3 local = m.ToLocal(there.Position);
                Assert.That(Math.Sqrt(local.X * local.X + local.Y * local.Y), Is.LessThan(2.0), $"{m.Name}: the proton passes within 2 cm of its axis");
            }
        }

        [Test]
        public void AMapStandsWhereItIsPutAndTurnedAsItIsTurned()
        {
            // a dipole's map in its own frame: 1 T along its own x, in a box 20 × 20 × 100 cm about its origin
            int nx = 3, ny = 3, nz = 5;
            var bx = new float[nx * ny * nz];
            var by = new float[bx.Length];
            var bz = new float[bx.Length];
            for (int i = 0; i < bx.Length; i++) bx[i] = 1f;
            GridField map = GridField.Cartesian(new GridAxis(-10, 10, nx), new GridAxis(-10, 10, ny), new GridAxis(-50, 25, nz), bx, by, bz);
            map.Origin = new Vec3(0, 0, 1000);   // ten metres down the beamline
            Assert.AreEqual(0, map.At(new Vec3(0, 0, 0)).Magnitude, 1e-12, "nothing at the origin: the map is ten metres away");
            Assert.AreEqual(1, map.At(new Vec3(0, 0, 1000)).X, 1e-12, "where it stands, as it is");
            // turned 90° about z: its x is the detector's y
            map.Turn = Rotation3.About(new Vec3(0, 0, 1), 90);
            Vec3 b = map.At(new Vec3(0, 0, 1000));
            Assert.AreEqual(0, b.X, 1e-12);
            Assert.AreEqual(1, b.Y, 1e-12, "the field turns with the map");
            // turned 90° about y: its z (the long side, 100 cm) lies along the detector's x
            map.Turn = Rotation3.About(new Vec3(0, 1, 0), 90);
            Assert.AreEqual(1, map.At(new Vec3(40, 0, 1000)).Magnitude, 1e-12, "40 cm along x is inside the long side");
            Assert.AreEqual(0, map.At(new Vec3(0, 0, 1040)).Magnitude, 1e-12, "40 cm along z is outside the short side");
            Assert.AreEqual(-1, map.At(new Vec3(0, 0, 1000)).Z, 1e-12, "its x, turned about y by 90°, points along −z");
        }
    }
}
