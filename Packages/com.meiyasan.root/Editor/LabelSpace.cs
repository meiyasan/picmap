using System.Collections.Generic;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The room what is written over a Scene view takes, by standing, so that the writers give way to
    /// one another: the name of the part picked or under the pointer first, then the magnets' names,
    /// then the field's values, then the parts' names. Each writer says where it wrote; one of lower
    /// standing leaves out what would lie on something of a higher one. The writers draw in no set
    /// order, so one that draws before a higher one gives way to where that one wrote at the drawing
    /// before: a frame late at most, which is not seen.
    /// </summary>
    public static class LabelSpace
    {
        /// <summary>The standings, the first before the rest.</summary>
        public const int Picked = 0, Magnets = 1, FieldValues = 2, PartNames = 3;
        private const int Standings = 4;

        private static readonly Dictionary<int, List<Rect>[]> views = new Dictionary<int, List<Rect>[]>();

        private static List<Rect>[] Of(int view)
        {
            if (!views.TryGetValue(view, out List<Rect>[] taken))
            {
                taken = new List<Rect>[Standings];
                for (int i = 0; i < Standings; i++) taken[i] = new List<Rect>();
                views[view] = taken;
            }
            return taken;
        }

        /// <summary>A writer starts a drawing of a view: what it wrote there before is forgotten.</summary>
        public static void Begin(int view, int standing) => Of(view)[standing].Clear();

        /// <summary>Something is written here.</summary>
        public static void Take(int view, int standing, Rect rect) => Of(view)[standing].Add(rect);

        /// <summary>Whether nothing of a higher standing is written where this would be (with a little room around it).</summary>
        public static bool Free(int view, int standing, Rect rect, float room = 2f)
        {
            var wide = new Rect(rect.x - room, rect.y - room, rect.width + 2f * room, rect.height + 2f * room);
            List<Rect>[] taken = Of(view);
            for (int higher = 0; higher < standing && higher < Standings; higher++)
                foreach (Rect other in taken[higher])
                    if (other.Overlaps(wide)) return false;
            return true;
        }

        /// <summary>Whether nothing of the same standing is written there either.</summary>
        public static bool FreeAmongItsOwn(int view, int standing, Rect rect, float room = 2f)
        {
            var wide = new Rect(rect.x - room, rect.y - room, rect.width + 2f * room, rect.height + 2f * room);
            foreach (Rect other in Of(view)[standing])
                if (other.Overlaps(wide)) return false;
            return true;
        }

        /// <summary>Everything forgotten (a view closed, a test).</summary>
        public static void Clear() => views.Clear();
    }
}
