using System;
using System.Collections.Generic;

namespace Picmap
{
    /// <summary>
    /// The items' values changed while running, by another script: a group renamed, items moved to another
    /// group (a live source fitted its map again). Held for this session only: the data folder is not written.
    /// The map's colours, legend, names and filters follow at once.
    /// </summary>
    public partial class PicmapViewer
    {
        /// <summary>The items whose value of a category field is `category`.</summary>
        public List<int> ItemsWith(string field, string category)
        {
            List<int> found = new List<int>();
            int f = FieldIndex(field);
            if (f < 0 || cat[f] == null || ds.fields[f].type != "category") return found;
            int c = Array.IndexOf(ds.fields[f].categories, category);
            if (c < 0) return found;
            int[] codes = cat[f];
            for (int i = 0; i < codes.Length; i++) if (codes[i] == c) found.Add(i);
            return found;
        }

        /// <summary>These items' value of a category field set to `category` (a class the field did not have is
        /// added to it). False when the field is not a category of this dataset.</summary>
        public bool SetCategoryOf(string field, IList<int> items, string category, bool refresh = true)
        {
            int f = FieldIndex(field);
            if (f < 0 || cat[f] == null || ds.fields[f].type != "category" || category == null) return false;
            PicField pf = ds.fields[f];
            int c = Array.IndexOf(pf.categories, category);
            if (c < 0)
            {
                // a new class: at the end, so every item's code stays what it was
                List<string> all = new List<string>(pf.categories) { category };
                pf.categories = all.ToArray();
                c = pf.categories.Length - 1;
                if (pf.colours != null && pf.colours.Length > 0)
                {
                    List<UnityEngine.Color32> col = new List<UnityEngine.Color32>(pf.colours) { Palette(c) };
                    pf.colours = col.ToArray();
                }
            }
            int[] codes = cat[f];
            foreach (int i in items) if (i >= 0 && i < codes.Length) codes[i] = c;
            if (refresh) ValuesChanged();
            return true;
        }

        /// <summary>The map brought up to date after several SetCategoryOf(..., refresh: false).</summary>
        public void RefreshValues() { if (ds != null) ValuesChanged(); }

        /// <summary>A category field's classes, and how many items have each (one pass over the items).</summary>
        public int[] CountsOf(string field, out string[] categories)
        {
            categories = new string[0];
            int f = FieldIndex(field);
            if (f < 0 || cat[f] == null || ds.fields[f].type != "category") return new int[0];
            categories = ds.fields[f].categories;
            int[] n = new int[categories.Length];
            foreach (int c in cat[f]) if (c >= 0 && c < n.Length) n[c]++;
            return n;
        }

        /// <summary>A map's positions as shown now (after any SetMapPositions), or null when it is not loaded.</summary>
        public UnityEngine.Vector3[] MapPositions(string name)
        {
            UnityEngine.Vector3[] p;
            return name != null && maps.TryGetValue(name, out p) ? p : null;
        }

        /// <summary>A category field's value per item, as its class's index in `categories` (-1: none); a copy.</summary>
        public int[] CategoryCodes(string field, out string[] categories)
        {
            categories = new string[0];
            int f = FieldIndex(field);
            if (f < 0 || cat[f] == null || ds.fields[f].type != "category") return null;
            categories = ds.fields[f].categories;
            return (int[])cat[f].Clone();
        }

        /// <summary>The items made the selection (as a lasso would).</summary>
        public void SelectItems(IList<int> items)
        {
            if (ds == null) return;
            List<int> l = new List<int>();
            foreach (int i in items) if (i >= 0 && i < ds.n) l.Add(i);
            Select(l, 0);
        }

        void ValuesChanged()
        {
            tags.Clear();                    // tags were placed for the old groups
            tagsFor = "";
            summary = null;
            Recolor();
            if (Changed != null) Changed();
        }

        // the legend's hide switches, one per class of the colouring value plus "no value", kept in step with a
        // class list that grew while running
        void FitHidden(int classes)
        {
            if (hidden.Length == classes + 1) return;
            bool[] now = new bool[classes + 1];
            int keep = Math.Min(hidden.Length - 1, classes);
            for (int k = 0; k < keep; k++) now[k] = hidden[k];
            if (hidden.Length > 0) now[classes] = hidden[hidden.Length - 1];
            hidden = now;
        }
    }
}
