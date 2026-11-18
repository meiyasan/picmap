using System.Collections.Generic;
using RootView.Physics;

namespace RootView.Rendering
{
    /// <summary>
    /// The collections of the event shown — one detector's hits, one algorithm's tracks, the
    /// particles — each with what it holds, grouped by the part of the detector its items lie in
    /// (<see cref="CollectionPlaces"/>), and switched on and off through the filter
    /// (<see cref="EventFilter.HiddenCollections"/>). The one list behind the Events panel's switches,
    /// the player bar's menu and the play panel's section.
    /// </summary>
    public static class EventCollections
    {
        public sealed class Entry
        {
            public string Name;
            public ItemKind Kind;
            public Stage Stage;
            public int Count;
            /// <summary>The detector part its items lie in, or empty.</summary>
            public string Part = string.Empty;
        }

        public sealed class Group
        {
            /// <summary>A detector part's name, or empty for collections that lie in none (particles, tracks, vertices).</summary>
            public string Part;
            public readonly List<Entry> Entries = new List<Entry>();
            public string Title => Part.Length > 0 ? Part : "Not in a detector part";
            public bool AllOn(EventFilter filter)
            {
                foreach (Entry e in Entries) if (filter.HiddenCollections.Contains(e.Name)) return false;
                return true;
            }
            public bool AnyOn(EventFilter filter)
            {
                foreach (Entry e in Entries) if (!filter.HiddenCollections.Contains(e.Name)) return true;
                return false;
            }
        }

        /// <summary>What a kind of item is called in a list.</summary>
        public static string KindWord(ItemKind kind, int count)
        {
            string one = kind == ItemKind.TrackPoint ? "point" : kind.ToString().ToLowerInvariant();
            return count == 1 ? one : one + "s";
        }

        /// <summary>One line about a collection: its name, and how many of what, of which stage.</summary>
        public static string Describe(Entry entry) => $"{entry.Name}   {entry.Count:N0} {KindWord(entry.Kind, entry.Count)}, {entry.Stage.ToString().ToLowerInvariant()}";

        /// <summary>The event's collections in groups: the detector's parts in the geometry's order, then those in no part; a hidden collection of no event stays listed so that it can be switched back on.</summary>
        public static List<Group> Groups(Event e, EventFilter filter)
        {
            var entries = new Dictionary<string, Entry>();
            void Count(ItemKind kind, ItemTable table)
            {
                for (int i = 0; i < table.Count; i++)
                {
                    string name = e.CollectionName(kind, i);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!entries.TryGetValue(name, out Entry entry)) entries[name] = entry = new Entry { Name = name, Kind = kind, Stage = table.Stage[i] };
                    entry.Count++;
                }
            }
            Count(ItemKind.Particle, e.Particles);
            Count(ItemKind.Hit, e.Hits);
            Count(ItemKind.Cluster, e.Clusters);
            Count(ItemKind.Track, e.Tracks);
            Count(ItemKind.Link, e.Links);
            foreach (string hidden in filter.HiddenCollections)
                if (!string.IsNullOrEmpty(hidden) && !entries.ContainsKey(hidden)) entries[hidden] = new Entry { Name = hidden, Kind = ItemKind.Hit };

            DetectorRenderer detector = null;
            foreach (DetectorRenderer one in DetectorRenderer.All) detector = one;
            IReadOnlyDictionary<string, string> places = CollectionPlaces.Of(e, detector);
            var byPart = new Dictionary<string, Group>();
            var order = new List<Group>();
            Group For(string part)
            {
                if (!byPart.TryGetValue(part, out Group group)) { byPart[part] = group = new Group { Part = part }; order.Add(group); }
                return group;
            }
            if (detector != null)
                foreach (DetectorRenderer.Subsystem part in detector.Subsystems) For(part.Name);
            var names = new List<string>(entries.Keys);
            names.Sort(System.StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                Entry entry = entries[name];
                entry.Part = places.TryGetValue(name, out string part) ? part : string.Empty;
                For(entry.Part).Entries.Add(entry);
            }
            // Parts with nothing in them are left out; the unplaced come last.
            var groups = new List<Group>();
            foreach (Group group in order) if (group.Entries.Count > 0 && group.Part.Length > 0) groups.Add(group);
            if (byPart.TryGetValue(string.Empty, out Group unplaced) && unplaced.Entries.Count > 0) groups.Add(unplaced);
            return groups;
        }

        public static void Set(EventFilter filter, string collection, bool on)
        {
            if (on) filter.HiddenCollections.Remove(collection);
            else if (!filter.HiddenCollections.Contains(collection)) filter.HiddenCollections.Add(collection);
        }

        public static void Set(EventFilter filter, Group group, bool on)
        {
            foreach (Entry e in group.Entries) Set(filter, e.Name, on);
        }

        /// <summary>Only this group's collections on, every other off.</summary>
        public static void Only(EventFilter filter, List<Group> groups, Group keep)
        {
            foreach (Group g in groups) Set(filter, g, ReferenceEquals(g, keep));
        }
    }
}
