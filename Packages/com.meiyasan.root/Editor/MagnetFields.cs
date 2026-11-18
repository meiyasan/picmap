using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RootView.Physics;

namespace RootView.EditorTools
{
    /// <summary>
    /// The magnets of a detector description, as DD4hep evaluated them: the JSON that
    /// Native~/share/dd4hep_fields.C writes from a compact XML — every field the description defines,
    /// with its numbers as the experiment's simulation uses them, and DD4hep's own value of the whole
    /// field at points inside each magnet. Multipole magnets become <see cref="MultipoleField"/>s;
    /// constant fields too when they have a region; anything else (a field map of the experiment's own
    /// class) is listed as not described. Nothing here knows any experiment's magnets.
    /// </summary>
    public sealed class MagnetFields
    {
        public string Path;
        public string Compact;
        public readonly List<MultipoleField> Magnets = new List<MultipoleField>();
        /// <summary>Fields the file names but RootView cannot evaluate: name and class.</summary>
        public readonly List<string> NotDescribed = new List<string>();
        /// <summary>DD4hep's value of the whole field at points (cm, tesla): what RootView is checked against.</summary>
        public readonly List<(Vec3 At, Vec3 B)> Samples = new List<(Vec3, Vec3)>();

        /// <summary>What each sub-detector of the description is: its placement (the part's name in a geometry exported from it), sensitive types and type flags.</summary>
        public sealed class Detector
        {
            public string Name, Placement, Type;
            public readonly HashSet<string> Sensitive = new HashSet<string>(), Flags = new HashSet<string>();
        }

        public readonly List<Detector> Detectors = new List<Detector>();

        public static MagnetFields Read(string path, out string problem)
        {
            problem = null;
            JObject json;
            try
            {
                json = JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception failure)
            {
                problem = "The fields file could not be read: " + failure.Message;
                return null;
            }
            if (json.Value<int?>("rootviewFields") == null || !(json["fields"] is JArray fields))
            {
                problem = "That file is not a fields file of dd4hep_fields.C.";
                return null;
            }
            var read = new MagnetFields { Path = path, Compact = json.Value<string>("compact") ?? string.Empty };
            double[] Numbers(JToken token)
            {
                if (!(token is JArray list)) return null;
                var values = new double[list.Count];
                for (int i = 0; i < list.Count; i++) values[i] = list[i].Value<double>();
                return values;
            }
            foreach (JToken field in fields)
            {
                string name = field.Value<string>("name") ?? "field", type = field.Value<string>("type") ?? "other";
                if (field.Value<bool?>("magnetic") == false) continue;
                JToken shape = field["shape"];
                bool tube = shape != null && shape.Type == JTokenType.Object && (shape.Value<string>("class") ?? string.Empty).StartsWith("TGeoTube", StringComparison.Ordinal);
                bool box = shape != null && shape.Type == JTokenType.Object && !tube && shape["dx"] != null;
                if (type == "multipole" && (tube || box))
                {
                    read.Magnets.Add(new MultipoleField(name, Numbers(field["coefficients"]), Numbers(field["skews"]), field.Value<double?>("Bz") ?? 0, Numbers(field["transform"]),
                        tube, tube ? shape.Value<double>("rmin") : 0, tube ? shape.Value<double>("rmax") : 0,
                        box ? shape.Value<double>("dx") : 0, box ? shape.Value<double>("dy") : 0, tube ? shape.Value<double>("dz") : shape.Value<double>("dz_box")));
                }
                else if (type == "constant" && (tube || box))
                {
                    // A constant field in a region: a "multipole" of one term along each direction, placed by the inverse of its inverse.
                    double[] direction = Numbers(field["direction"]) ?? new double[3];
                    double[] inverse = Numbers(field["inverse"]);
                    double[] placement = Invert(inverse);
                    // In the region's frame the field is the direction turned back: B_local = Rᵀ B.
                    var m = new MultipoleField(name, new double[0], new double[0], 0, placement, tube, tube ? shape.Value<double>("rmin") : 0, tube ? shape.Value<double>("rmax") : 0,
                        box ? shape.Value<double>("dx") : 0, box ? shape.Value<double>("dy") : 0, tube ? shape.Value<double>("dz") : shape.Value<double>("dz_box"));
                    // Simplest exact form: a dipole along local y plus skew along local x plus axial along local z.
                    Vec3 local = m.ToLocal(m.Centre + new Vec3(direction[0], direction[1], direction[2])) ;
                    read.Magnets.Add(new MultipoleField(name, new[] { local.Y }, new[] { local.X }, local.Z, placement, m.Tube, m.RMin, m.RMax, m.HalfX, m.HalfY, m.HalfZ));
                }
                else read.NotDescribed.Add($"{name} ({Readable(field.Value<string>("class"))}" + (type == "constant" ? ", everywhere: use a uniform field" : "") + ")");
            }
            if (json["detectors"] is JArray detectors)
                foreach (JToken d in detectors)
                {
                    var one = new Detector { Name = d.Value<string>("name") ?? string.Empty, Placement = d.Value<string>("placement") ?? string.Empty, Type = d.Value<string>("type") ?? string.Empty };
                    foreach (string s in (d.Value<string>("sensitive") ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) one.Sensitive.Add(s.Trim());
                    if (d["flags"] is JArray flags) foreach (JToken flag in flags) one.Flags.Add(flag.ToString());
                    read.Detectors.Add(one);
                }
            if (json["samples"] is JArray samples)
                foreach (JToken s in samples)
                {
                    double[] at = Numbers(s["at"]), b = Numbers(s["B"]);
                    if (at != null && b != null && at.Length == 3 && b.Length == 3) read.Samples.Add((new Vec3(at[0], at[1], at[2]), new Vec3(b[0], b[1], b[2])));
                }
            return read;
        }

        // A C++ type name as typeid gives it ("N6dd4hep14MultipoleFieldE", "9FieldMapB") made readable.
        private static string Readable(string mangled)
        {
            if (string.IsNullOrEmpty(mangled)) return "unknown type";
            var parts = new List<string>();
            int i = mangled[0] == 'N' ? 1 : 0;
            while (i < mangled.Length && char.IsDigit(mangled[i]))
            {
                int start = i;
                while (i < mangled.Length && char.IsDigit(mangled[i])) i++;
                int length = int.Parse(mangled.Substring(start, i - start));
                if (i + length > mangled.Length) break;
                parts.Add(mangled.Substring(i, length));
                i += length;
            }
            return parts.Count > 0 ? string.Join("::", parts) : mangled;
        }

        // The placement whose inverse DD4hep keeps (3×4, row by row): R' = Rᵀ, t' = −Rᵀ t.
        private static double[] Invert(double[] m)
        {
            if (m == null || m.Length < 12) return null;
            double[] r = { m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10] };
            double tx = m[3], ty = m[7], tz = m[11];
            return new[]
            {
                r[0], r[3], r[6], -(r[0] * tx + r[3] * ty + r[6] * tz),
                r[1], r[4], r[7], -(r[1] * tx + r[4] * ty + r[7] * tz),
                r[2], r[5], r[8], -(r[2] * tx + r[5] * ty + r[8] * tz),
            };
        }

        /// <summary>
        /// The magnets' field against DD4hep's at its own sample points: the largest difference (tesla),
        /// and at how many points. <paramref name="others"/> is what else DD4hep adds there (its solenoid
        /// map, which RootView takes from its own map): those points are left out.
        /// </summary>
        public double Check(out int compared)
        {
            compared = 0;
            double worst = 0;
            var sum = new SumOfFields(Magnets.ToArray());
            foreach ((Vec3 at, Vec3 b) in Samples)
            {
                // Inside a magnet's region and far from the solenoid (whose map DD4hep holds and this does not).
                bool inMagnet = false;
                foreach (MultipoleField m in Magnets) inMagnet |= m.Inside(m.ToLocal(at));
                if (!inMagnet || Math.Abs(at.Z) < 500) continue;
                worst = Math.Max(worst, (sum.At(at) - b).Magnitude);
                compared++;
            }
            return worst;
        }
    }
}
