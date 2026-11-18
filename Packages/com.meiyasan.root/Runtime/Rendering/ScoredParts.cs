using System.Collections.Generic;
using RootView.Physics;

namespace RootView.Rendering
{
    /// <summary>
    /// A scored map per part of the detector: for each subsystem, the volume-weighted mean, the largest
    /// value and the integral (Σ value × volume) of the map over the cells it holds. A cell belongs to
    /// the part whose smallest volume's box holds its middle (<see cref="CollectionPlaces.SubsystemAt"/>,
    /// the same walk down the volume tree the event's collections are placed by); large maps are
    /// sampled — every n-th cell along each axis, each standing for the n³ it stands among. A box is
    /// not the solid: a cell in a part's own air, or in the corner of a box the solid does not fill,
    /// counts for that part.
    /// </summary>
    public static class ScoredParts
    {
        public sealed class Row
        {
            public int Subsystem;
            public string Name;
            public double Mean, Max, Integral, Volume;
            public int Cells;
        }

        /// <summary>Per part, largest integral first; <paramref name="step"/> says how sparsely the map was sampled (1: every cell).</summary>
        public static List<Row> Of(ScoredField field, DetectorRenderer detector, int maxSamples, out int step, out int outside)
        {
            step = 1;
            outside = 0;
            var rows = new Dictionary<int, Row>();
            if (field == null || detector == null || detector.Bundle == null) return new List<Row>();
            while ((long)(field.N0 / step + 1) * (field.N1 / step + 1) * (field.N2 / step + 1) > maxSamples) step++;
            int s1 = field.Grid == ScoredGrid.Cylindrical && field.N1 == 1 ? 1 : step;
            for (int k = 0; k < field.N2; k += step)
                for (int j = 0; j < field.N1; j += s1)
                    for (int i = 0; i < field.N0; i += step)
                    {
                        float v = field.Values[field.Index(i, j, k)];
                        if (float.IsNaN(v)) continue;
                        double a = 0.5 * (field.Edges0[i] + field.Edges0[i + 1]), b = 0.5 * (field.Edges1[j] + field.Edges1[j + 1]), c = 0.5 * (field.Edges2[k] + field.Edges2[k + 1]);
                        // an r–z cell stands for the whole ring: its middle is taken on the +x side
                        Vec3 local = field.Grid == ScoredGrid.Cartesian ? new Vec3(a, b, c) : new Vec3(a * System.Math.Cos(field.N1 == 1 ? 0 : b), a * System.Math.Sin(field.N1 == 1 ? 0 : b), c);
                        var at = new Vec3(local.X + field.Origin.X, local.Y + field.Origin.Y, local.Z + field.Origin.Z);
                        int part = CollectionPlaces.SubsystemAt(detector, at);
                        if (part < 0) { outside++; continue; }
                        // what this sample stands for: the cells it was picked among
                        double volume = 0;
                        for (int kk = k; kk < System.Math.Min(k + step, field.N2); kk++)
                            for (int jj = j; jj < System.Math.Min(j + s1, field.N1); jj++)
                                for (int ii = i; ii < System.Math.Min(i + step, field.N0); ii++) volume += field.CellVolume(ii, jj, kk);
                        if (!rows.TryGetValue(part, out Row row))
                            rows[part] = row = new Row { Subsystem = part, Name = part < detector.Subsystems.Count ? detector.Subsystems[part].Name : "part " + part, Max = double.MinValue };
                        double scaled = v * field.Scale;
                        row.Integral += scaled * volume;
                        row.Volume += volume;
                        row.Max = System.Math.Max(row.Max, scaled);
                        row.Cells++;
                    }
            var list = new List<Row>(rows.Values);
            foreach (Row row in list) row.Mean = row.Volume > 0 ? row.Integral / row.Volume : 0;
            list.Sort((x, y) => y.Integral.CompareTo(x.Integral));
            return list;
        }
    }
}
