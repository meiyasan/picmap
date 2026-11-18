using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// What an event's links say: which reconstructed item stands for which truth item, as the file's
    /// association (or link) collections give it. A link is read either way round, so a particle
    /// finds its tracks and a track its particle.
    /// </summary>
    public static class TruthLinks
    {
        /// <summary>The items linked to <paramref name="item"/>, of one kind (or of any, if null), with their weights.</summary>
        public static List<(ItemRef Item, double Weight)> Of(Event e, ItemRef item, ItemKind? kind = null)
        {
            var found = new List<(ItemRef, double)>();
            if (e == null || !item.IsValid) return found;
            LinkTable l = e.Links;
            for (int i = 0; i < l.Count; i++)
            {
                ItemRef other;
                if (l.From[i].Equals(item)) other = l.To[i];
                else if (l.To[i].Equals(item)) other = l.From[i];
                else continue;
                if (kind == null || other.Kind == kind.Value) found.Add((other, l.Weight[i]));
            }
            return found;
        }

        /// <summary>The indices of the items of one kind linked to an item.</summary>
        public static HashSet<int> IndicesOf(Event e, ItemRef item, ItemKind kind)
        {
            var found = new HashSet<int>();
            foreach ((ItemRef other, double _) in Of(e, item, kind)) found.Add(other.Index);
            return found;
        }

        /// <summary>How many items of a kind have at least one link.</summary>
        public static int Matched(Event e, ItemKind kind)
        {
            if (e == null) return 0;
            var seen = new HashSet<int>();
            LinkTable l = e.Links;
            for (int i = 0; i < l.Count; i++)
            {
                if (l.From[i].Kind == kind) seen.Add(l.From[i].Index);
                if (l.To[i].Kind == kind) seen.Add(l.To[i].Index);
            }
            return seen.Count;
        }
    }
}
