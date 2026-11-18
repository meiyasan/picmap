using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RootView.Physics
{
    /// <summary>
    /// Events written out and read back, exactly: every item of every kind, as the contract holds
    /// it. What keeps the events one is looking at through a script reload, into play mode and
    /// across a restart of the editor; and the form in which a reader outside Unity can hand
    /// events over.
    ///
    /// The file says what it is and which version of this layout it has; a file that is neither is
    /// refused with a reason, never misread. Little-endian, doubles as doubles.
    ///
    /// Layout 2 added the process name and the timestamp to each event's header; layout 1 (what
    /// the Geant4 bridge writes) is still read, the two left unknown.
    /// </summary>
    public static class EventIO
    {
        private const uint Magic = 0x56455652; // "RVEV"
        public const int Version = 2;
        private const int Oldest = 1;

        public static void Write(Stream stream, IReadOnlyList<Event> events)
        {
            using (var w = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(events.Count);
                foreach (Event one in events) Write(w, one);
            }
        }

        public static List<Event> Read(Stream stream)
        {
            using (var r = new BinaryReader(stream, Encoding.UTF8, true))
            {
                if (r.ReadUInt32() != Magic) throw new InvalidDataException("This is not a file of RootView events.");
                int version = r.ReadInt32();
                if (version < Oldest || version > Version) throw new InvalidDataException($"These events were written in layout {version}; this RootView reads layouts {Oldest} to {Version}.");
                int count = r.ReadInt32();
                if (count < 0) throw new InvalidDataException("The file of events is damaged.");
                var events = new List<Event>(count);
                for (int i = 0; i < count; i++) events.Add(Read(r, version));
                return events;
            }
        }

        public static void Save(string path, IReadOnlyList<Event> events)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            // Written beside and moved into place, so that a crash half way leaves the old file whole.
            string partial = path + ".partial";
            using (FileStream stream = File.Create(partial)) Write(stream, events);
            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
        }

        public static List<Event> Load(string path)
        {
            using (FileStream stream = File.OpenRead(path)) return Read(stream);
        }

        private static void Write(BinaryWriter w, in Vec3 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }

        private static Vec3 ReadVec3(BinaryReader r) => new Vec3(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());

        private static void Write(BinaryWriter w, ItemRef reference)
        {
            w.Write((byte)reference.Kind);
            w.Write(reference.Index);
        }

        private static ItemRef ReadRef(BinaryReader r) => new ItemRef((ItemKind)r.ReadByte(), r.ReadInt32());

        private static void Common(BinaryWriter w, Event e, ItemTable table, int i)
        {
            w.Write((byte)table.Stage[i]);
            w.Write(table.Collection[i]);
            w.Write(table.Id[i]);
        }

        private static void Write(BinaryWriter w, Event e)
        {
            EventHeader header = e.Header;
            w.Write(header.Run);
            w.Write(header.Number);
            w.Write(header.Source ?? string.Empty);
            w.Write(header.Entry);
            w.Write(header.TimeOrigin);
            w.Write(header.Process ?? string.Empty);
            w.Write(header.Timestamp);

            w.Write(e.Collections.Count);
            foreach (string name in e.Collections) w.Write(name ?? string.Empty);

            ParticleTable p = e.Particles;
            w.Write(p.Count);
            for (int i = 0; i < p.Count; i++)
            {
                Common(w, e, p, i);
                w.Write(p.Pdg[i]);
                w.Write(p.Charge[i]);
                w.Write(p.Mass[i]);
                w.Write((byte)p.Status[i]);
                Write(w, p.Vertex[i]);
                Write(w, p.Momentum[i]);
                w.Write(p.Time[i]);
                Write(w, p.Endpoint[i]);
                w.Write(p.HasEndpoint[i]);
                w.Write(p.Parent[i]);
            }

            TrackPointTable tp = e.TrackPoints;
            w.Write(tp.Count);
            for (int i = 0; i < tp.Count; i++)
            {
                Common(w, e, tp, i);
                Write(w, tp.Position[i]);
                Write(w, tp.Momentum[i]);
                w.Write(tp.HasMomentum[i]);
                w.Write(tp.Time[i]);
                w.Write(tp.PathLength[i]);
                Write(w, tp.Owner[i]);
            }

            HitTable h = e.Hits;
            w.Write(h.Count);
            for (int i = 0; i < h.Count; i++)
            {
                Common(w, e, h, i);
                Write(w, h.Position[i]);
                w.Write(h.Energy[i]);
                w.Write(h.Time[i]);
                w.Write(h.CellId[i]);
                w.Write(h.Particle[i]);
            }

            ClusterTable c = e.Clusters;
            w.Write(c.Count);
            for (int i = 0; i < c.Count; i++)
            {
                Common(w, e, c, i);
                Write(w, c.Position[i]);
                w.Write(c.Energy[i]);
                w.Write(c.Time[i]);
                w.Write(c.Size[i]);
            }

            TrackTable t = e.Tracks;
            w.Write(t.Count);
            for (int i = 0; i < t.Count; i++)
            {
                Common(w, e, t, i);
                w.Write(t.QOverP[i]);
                w.Write(t.Theta[i]);
                w.Write(t.Phi[i]);
                w.Write(t.D0[i]);
                w.Write(t.Z0[i]);
                w.Write(t.Chi2[i]);
                w.Write(t.Ndf[i]);
                w.Write(t.FirstPoint[i]);
                w.Write(t.PointCount[i]);
            }

            LinkTable l = e.Links;
            w.Write(l.Count);
            for (int i = 0; i < l.Count; i++)
            {
                Common(w, e, l, i);
                Write(w, l.From[i]);
                Write(w, l.To[i]);
                w.Write(l.Weight[i]);
            }
        }

        private static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0) throw new InvalidDataException("The file of events is damaged.");
            return n;
        }

        private static Event Read(BinaryReader r, int version)
        {
            var builder = new EventBuilder();
            var header = new EventHeader
            {
                Run = r.ReadInt64(), Number = r.ReadInt64(), Source = r.ReadString(), Entry = r.ReadInt64(), TimeOrigin = r.ReadDouble(),
            };
            if (version >= 2)
            {
                header.Process = r.ReadString();
                header.Timestamp = r.ReadInt64();
            }
            builder.Header = header;
            var names = new string[Count(r)];
            for (int i = 0; i < names.Length; i++) names[i] = r.ReadString();
            string Name(int index) => index >= 0 && index < names.Length ? names[index] : string.Empty;

            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new Particle { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.Pdg = r.ReadInt32();
                row.Charge = r.ReadDouble();
                row.Mass = r.ReadDouble();
                row.Status = (ParticleStatus)r.ReadByte();
                row.Vertex = ReadVec3(r);
                row.Momentum = ReadVec3(r);
                row.Time = r.ReadDouble();
                row.Endpoint = ReadVec3(r);
                row.HasEndpoint = r.ReadBoolean();
                row.Parent = r.ReadInt32();
                builder.Add(row);
            }
            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new TrackPoint { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.Position = ReadVec3(r);
                row.Momentum = ReadVec3(r);
                row.HasMomentum = r.ReadBoolean();
                row.Time = r.ReadDouble();
                row.PathLength = r.ReadDouble();
                row.Owner = ReadRef(r);
                builder.Add(row);
            }
            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new Hit { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.Position = ReadVec3(r);
                row.Energy = r.ReadDouble();
                row.Time = r.ReadDouble();
                row.CellId = r.ReadUInt64();
                row.Particle = r.ReadInt32();
                builder.Add(row);
            }
            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new Cluster { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.Position = ReadVec3(r);
                row.Energy = r.ReadDouble();
                row.Time = r.ReadDouble();
                row.Size = r.ReadInt32();
                builder.Add(row);
            }
            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new Track { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.QOverP = r.ReadDouble();
                row.Theta = r.ReadDouble();
                row.Phi = r.ReadDouble();
                row.D0 = r.ReadDouble();
                row.Z0 = r.ReadDouble();
                row.Chi2 = r.ReadDouble();
                row.Ndf = r.ReadInt32();
                row.FirstPoint = r.ReadInt32();
                row.PointCount = r.ReadInt32();
                builder.Add(row);
            }
            for (int i = 0, n = Count(r); i < n; i++)
            {
                var row = new Link { Stage = (Stage)r.ReadByte(), Collection = Name(r.ReadInt32()), Id = r.ReadInt64() };
                row.From = ReadRef(r);
                row.To = ReadRef(r);
                row.Weight = r.ReadDouble();
                builder.Add(row);
            }
            return builder.Build();
        }
    }
}
