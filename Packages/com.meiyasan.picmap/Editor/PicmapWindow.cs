using UnityEditor;
using UnityEngine;

namespace Picmap
{
    [InitializeOnLoad]
    static class PicmapSelection
    {
        static PicmapSelection()
        {
            // A click on the map in a Scene view selects the viewer. The Picmap window is opened from the menu (the
            // Picmap menu, Window > Picmap) or from its Inspector, not by that click; one already open follows it.
            PicmapViewer.SelectedInScene += v => PicmapMainWindow.RepaintAll();
        }
    }

    /// <summary>
    /// Picmap > Map: the Picmap window (the map is always in it, beside its tabs). The window called so before is
    /// one of its former windows: in a saved layout it gives way to the Picmap window.
    /// </summary>
    public class PicmapWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return null; } }

        [MenuItem("Picmap/Map", false, 20)]
        public static void Open() { PicmapMainWindow.Open(null); }

        /// <summary>The viewer the window shows: the one showing its map (the selected one, else the first open).</summary>
        public static PicmapViewer Current(PicmapViewer was)
        {
            PicmapViewer shown = PicmapViewer.Showing;
            if (shown != null) return shown;
            return was != null ? was : FindFirstObjectByType<PicmapViewer>();
        }

        /// <summary>Shows the Picmap window without taking the keyboard from the view being worked in.</summary>
        public static void ShowBeside()
        {
            PicmapMainWindow w = GetWindow<PicmapMainWindow>("Picmap", false);
            w.Repaint();
        }
    }

    // the viewer's panels had windows of their own: now tabs of the Picmap window

    public class PicmapSettingsWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Display"; } }
        [MenuItem("Picmap/Settings", false, 40)]
        public static void Open() { PicmapMainWindow.Open("Display"); }
    }

    public class PicmapLegendWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Legend"; } }
        [MenuItem("Picmap/Legend", false, 41)]
        public static void Open() { PicmapMainWindow.Open("Legend"); }
    }

    public class PicmapSelectionWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Selection"; } }
        [MenuItem("Picmap/Selection and Collections", false, 42)]
        public static void Open() { PicmapMainWindow.Open("Selection"); }
    }

    public class PicmapItemWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Item"; } }
        [MenuItem("Picmap/Item", false, 43)]
        public static void Open() { PicmapMainWindow.Open("Item"); }
    }

    public class PicmapStripWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Strip"; } }
        [MenuItem("Picmap/Strip (Selection in a Row)", false, 44)]
        public static void Open() { PicmapMainWindow.Open("Strip"); }
    }
}
