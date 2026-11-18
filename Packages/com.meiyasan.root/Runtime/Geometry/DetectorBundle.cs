using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json.Linq;
using RootView.Physics;

namespace RootView.Geometry
{
    /// <summary>A bundle that cannot be used, with a reason fit to show.</summary>
    public sealed class BundleException : Exception
    {
        public BundleException(string message) : base(message) { }
    }

    // The records below mirror Native~/src/Bundle.h field for field. Both sides state their sizes
    // (static_assert there, a load-time check here), so a layout that drifts fails loudly instead
    // of reading shifted numbers.

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BundleVertex
    {
        public float Px, Py, Pz;
        public float Nx, Ny, Nz;
    }

    [Flags]
    public enum ShapeFlags : uint
    {
        None = 0,
        /// <summary>Every edge is shared by exactly two triangles: the solid can be capped when cut.</summary>
        Closed = 1,
        /// <summary>And consistently wound.</summary>
        Oriented = 2,
        /// <summary>The result of a boolean operation.</summary>
        Boolean = 4,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BundleShape
    {
        public uint Name;
        public uint ClassName;
        public uint VertexStart;
        public uint VertexCount;
        public uint IndexStart;
        public uint IndexCount;
        public ShapeFlags Flags;
        public uint Reserved;
        public float MinX, MinY, MinZ;
        public float MaxX, MaxY, MaxZ;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BundleMaterial
    {
        public uint Name;
        /// <summary>g/cm3.</summary>
        public float Density;
        public float Z;
        public float A;
        /// <summary>cm.</summary>
        public float RadiationLength;
        public float InteractionLength;
    }

    [Flags]
    public enum VolumeFlags : uint
    {
        None = 0,
        Visible = 1,
        VisibleDaughters = 2,
        /// <summary>A grouping with no solid of its own.</summary>
        Assembly = 4,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BundleVolume
    {
        public uint Name;
        /// <summary>Index into <see cref="DetectorBundle.Shapes"/>, or -1.</summary>
        public int Shape;
        /// <summary>Index into <see cref="DetectorBundle.Materials"/>, or -1.</summary>
        public int Material;
        /// <summary>0xAABBGGRR, as ROOT resolved the volume's colour; alpha from its transparency.</summary>
        public uint Rgba;
        public VolumeFlags Flags;
        /// <summary>This volume's daughters are Nodes[FirstNode .. FirstNode + NodeCount).</summary>
        public uint FirstNode;
        public uint NodeCount;
        public int RootColor;
    }

    [Flags]
    public enum NodeFlags : uint
    {
        None = 0,
        /// <summary>The placement mirrors its daughter; triangle winding is reversed under it.</summary>
        Reflection = 1,
    }

    /// <summary>One placement of a volume inside its mother. The matrix maps daughter coordinates to mother's.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BundleNode
    {
        public uint Name;
        public uint Volume;
        public int CopyNumber;
        public NodeFlags Flags;
        public double M00, M01, M02, Tx;
        public double M10, M11, M12, Ty;
        public double M20, M21, M22, Tz;

        /// <summary>Daughter point to mother point, cm.</summary>
        public Vec3 Transform(Vec3 p) => new Vec3(
            M00 * p.X + M01 * p.Y + M02 * p.Z + Tx,
            M10 * p.X + M11 * p.Y + M12 * p.Z + Ty,
            M20 * p.X + M21 * p.Y + M22 * p.Z + Tz);
    }

    /// <summary>
    /// A detector geometry as written by <c>root-bridge convert</c>: ROOT's volume hierarchy with every
    /// solid already turned into triangles. Lengths are centimetres, the frame is the detector's
    /// right-handed one. Nothing here knows about Unity; the display mapping happens later.
    ///
    /// The hierarchy is a DAG, as in ROOT: a volume appears once however many times it is placed.
    /// <see cref="Volumes"/>[<see cref="TopVolume"/>] is the world; a volume's daughters are a run
    /// of <see cref="Nodes"/>, each naming the volume it places.
    /// </summary>
    public sealed class DetectorBundle
    {
        /// <summary>The bundle layout this reader understands.</summary>
        public const int SupportedSchema = 1;

        public JObject Meta { get; private set; }
        public int Schema { get; private set; }
        public string RootVersion => Meta.Value<string>("rootVersion") ?? string.Empty;
        public string Source => Meta.Value<string>("source") ?? string.Empty;
        public string SourceHash => Meta.Value<string>("sourceHash") ?? string.Empty;
        public int Segments => Meta.Value<int?>("nsegments") ?? 0;
        public int TopVolume => Meta.Value<int?>("topVolume") ?? 0;

        public BundleVertex[] Vertices { get; private set; }
        public uint[] Indices { get; private set; }
        public BundleShape[] Shapes { get; private set; }
        public BundleMaterial[] Materials { get; private set; }
        public BundleVolume[] Volumes { get; private set; }
        public BundleNode[] Nodes { get; private set; }

        private string[] strings;

        public string Name(uint id) => id < strings.Length ? strings[id] : string.Empty;

        public static DetectorBundle Load(string path)
        {
            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (IOException failure)
            {
                throw new BundleException($"Cannot read the bundle at {path}: {failure.Message}");
            }
            return Parse(data);
        }

        public static DetectorBundle Parse(byte[] data)
        {
            if (!BitConverter.IsLittleEndian)
                throw new BundleException("Bundles are little-endian and this machine is not.");
            if (data.Length < 16 || data[0] != 'R' || data[1] != 'V' || data[2] != 'B' || data[3] != '0')
                throw new BundleException("This is not a RootView geometry bundle (it does not start with RVB0).");

            var bundle = new DetectorBundle { Schema = (int)BitConverter.ToUInt32(data, 4) };
            if (bundle.Schema != SupportedSchema)
                throw new BundleException(
                    $"The bundle uses layout {bundle.Schema}; this RootView reads layout {SupportedSchema}. Convert the geometry again.");

            uint sectionCount = BitConverter.ToUInt32(data, 8);
            var sections = new Dictionary<string, (uint stride, long offset, long bytes, long count)>();
            for (int i = 0; i < sectionCount; i++)
            {
                int at = 16 + i * 32;
                if (at + 32 > data.Length) throw new BundleException("The bundle is truncated (section table).");
                string id = Encoding.ASCII.GetString(data, at, 4);
                uint stride = BitConverter.ToUInt32(data, at + 4);
                long offset = (long)BitConverter.ToUInt64(data, at + 8);
                long bytes = (long)BitConverter.ToUInt64(data, at + 16);
                long count = (long)BitConverter.ToUInt64(data, at + 24);
                if (offset < 0 || bytes < 0 || offset + bytes > data.Length)
                    throw new BundleException($"The bundle is truncated (section {id}).");
                sections[id] = (stride, offset, bytes, count);
            }

            ReadOnlySpan<byte> Raw(string id)
            {
                if (!sections.TryGetValue(id, out var s)) throw new BundleException($"The bundle has no {id} section.");
                return new ReadOnlySpan<byte>(data, (int)s.offset, (int)s.bytes);
            }

            T[] Records<T>(string id) where T : struct
            {
                if (!sections.TryGetValue(id, out var s)) throw new BundleException($"The bundle has no {id} section.");
                int size = Marshal.SizeOf<T>();
                if (s.stride != size || s.bytes != s.count * size)
                    throw new BundleException(
                        $"Section {id} has {s.stride}-byte records; this reader expects {size}. The bundle and RootView are out of step.");
                return MemoryMarshal.Cast<byte, T>(new ReadOnlySpan<byte>(data, (int)s.offset, (int)s.bytes)).ToArray();
            }

            try
            {
                bundle.Meta = JObject.Parse(Encoding.UTF8.GetString(Raw("META")));
            }
            catch (Newtonsoft.Json.JsonException failure)
            {
                throw new BundleException("The bundle's description is not valid JSON: " + failure.Message);
            }

            uint[] offsets = Records<uint>("STRO");
            ReadOnlySpan<byte> blob = Raw("STRB");
            bundle.strings = new string[Math.Max(0, offsets.Length - 1)];
            for (int i = 0; i + 1 < offsets.Length; i++)
            {
                if (offsets[i] > offsets[i + 1] || offsets[i + 1] > blob.Length)
                    throw new BundleException("The bundle's name table is damaged.");
                bundle.strings[i] = Encoding.UTF8.GetString(blob.Slice((int)offsets[i], (int)(offsets[i + 1] - offsets[i])));
            }

            bundle.Vertices = Records<BundleVertex>("VERT");
            bundle.Indices = Records<uint>("INDX");
            bundle.Shapes = Records<BundleShape>("SHPS");
            bundle.Materials = Records<BundleMaterial>("MATS");
            bundle.Volumes = Records<BundleVolume>("VOLS");
            bundle.Nodes = Records<BundleNode>("NODE");
            bundle.Validate();
            return bundle;
        }

        /// <summary>
        /// Checks every reference in the bundle once, so nothing downstream has to: a damaged file
        /// is a clear message here rather than an index error in a mesh builder.
        /// </summary>
        private void Validate()
        {
            if (Volumes.Length == 0) throw new BundleException("The bundle contains no volumes.");
            if (TopVolume < 0 || TopVolume >= Volumes.Length) throw new BundleException("The bundle's top volume does not exist.");

            for (int i = 0; i < Shapes.Length; i++)
            {
                BundleShape s = Shapes[i];
                if ((long)s.VertexStart + s.VertexCount > Vertices.Length || (long)s.IndexStart + s.IndexCount > Indices.Length || s.IndexCount % 3 != 0)
                    throw new BundleException($"Solid {i} ({Name(s.Name)}) points outside the bundle's mesh data.");
                for (uint k = 0; k < s.IndexCount; k++)
                    if (Indices[s.IndexStart + k] >= s.VertexCount)
                        throw new BundleException($"Solid {i} ({Name(s.Name)}) has a triangle index beyond its own vertices.");
            }
            for (int i = 0; i < Volumes.Length; i++)
            {
                BundleVolume v = Volumes[i];
                if (v.Shape < -1 || v.Shape >= Shapes.Length || v.Material < -1 || v.Material >= Materials.Length ||
                    (long)v.FirstNode + v.NodeCount > Nodes.Length)
                    throw new BundleException($"Volume {i} ({Name(v.Name)}) refers to something that is not in the bundle.");
            }
            for (int i = 0; i < Nodes.Length; i++)
                if (Nodes[i].Volume >= Volumes.Length)
                    throw new BundleException($"Placement {i} ({Name(Nodes[i].Name)}) places a volume that is not in the bundle.");

            // A volume can never contain itself, however indirectly. Checked because everything that
            // walks the hierarchy would otherwise never finish.
            var state = new byte[Volumes.Length]; // 0 unseen, 1 on the current path, 2 done
            var stack = new Stack<(int volume, uint next)>();
            stack.Push((TopVolume, 0));
            state[TopVolume] = 1;
            while (stack.Count > 0)
            {
                (int volume, uint next) = stack.Pop();
                BundleVolume v = Volumes[volume];
                if (next >= v.NodeCount)
                {
                    state[volume] = 2;
                    continue;
                }
                stack.Push((volume, next + 1));
                int daughter = (int)Nodes[v.FirstNode + next].Volume;
                if (state[daughter] == 1)
                    throw new BundleException($"Volume {Name(Volumes[daughter].Name)} contains itself.");
                if (state[daughter] == 0)
                {
                    state[daughter] = 1;
                    stack.Push((daughter, 0));
                }
            }
        }

        // ---- questions about the hierarchy, answered on the DAG --------------------------------

        private long[] placedBelow;
        private int[] depthBelow;

        private void Measure()
        {
            if (placedBelow != null) return;
            var placed = new long[Volumes.Length];
            var depth = new int[Volumes.Length];
            var done = new bool[Volumes.Length];
            // Children before parents, without recursion: the hierarchy can be deep.
            var stack = new Stack<(int volume, bool expanded)>();
            stack.Push((TopVolume, false));
            while (stack.Count > 0)
            {
                (int volume, bool expanded) = stack.Pop();
                if (done[volume]) continue;
                BundleVolume v = Volumes[volume];
                if (!expanded)
                {
                    stack.Push((volume, true));
                    for (uint k = 0; k < v.NodeCount; k++)
                    {
                        int daughter = (int)Nodes[v.FirstNode + k].Volume;
                        if (!done[daughter]) stack.Push((daughter, false));
                    }
                    continue;
                }
                long count = 0;
                int deepest = 0;
                for (uint k = 0; k < v.NodeCount; k++)
                {
                    int daughter = (int)Nodes[v.FirstNode + k].Volume;
                    count += 1 + placed[daughter];
                    deepest = Math.Max(deepest, 1 + depth[daughter]);
                }
                placed[volume] = count;
                depth[volume] = deepest;
                done[volume] = true;
            }
            placedBelow = placed;
            depthBelow = depth;
        }

        /// <summary>
        /// How many nodes the fully expanded tree has, counting the world: what ROOT's
        /// TGeoManager::CountNodes reports. Computed on the DAG, so it costs the same for a million
        /// placements as for a hundred.
        /// </summary>
        public long PlacedNodeCount
        {
            get
            {
                Measure();
                return placedBelow[TopVolume] + 1;
            }
        }

        /// <summary>Nodes in the expanded subtree below a volume, not counting the volume itself.</summary>
        public long PlacedBelow(int volume)
        {
            Measure();
            return placedBelow[volume];
        }

        /// <summary>Levels below the world.</summary>
        public int MaxDepth
        {
            get
            {
                Measure();
                return depthBelow[TopVolume];
            }
        }

        /// <summary>Signed volume enclosed by a solid's triangles, cm3. Positive when wound outward.</summary>
        public double SignedVolume(int shape)
        {
            BundleShape s = Shapes[shape];
            double six = 0;
            for (uint t = 0; t < s.IndexCount; t += 3)
            {
                BundleVertex a = Vertices[s.VertexStart + Indices[s.IndexStart + t]];
                BundleVertex b = Vertices[s.VertexStart + Indices[s.IndexStart + t + 1]];
                BundleVertex c = Vertices[s.VertexStart + Indices[s.IndexStart + t + 2]];
                six += (double)a.Px * ((double)b.Py * c.Pz - (double)b.Pz * c.Py)
                     - (double)a.Py * ((double)b.Px * c.Pz - (double)b.Pz * c.Px)
                     + (double)a.Pz * ((double)b.Px * c.Py - (double)b.Py * c.Px);
            }
            return six / 6;
        }
    }
}
