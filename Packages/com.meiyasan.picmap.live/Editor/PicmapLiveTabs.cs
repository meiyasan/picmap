using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The Live panels as the Live group of the Picmap window's tabs: Player, Traces, Wavelet, Timeline, Trigger,
    /// Clusters, Summary, Reference, Score. The Picmap window is drawn again when the live data moves while one of
    /// them is shown.
    /// </summary>
    [InitializeOnLoad]
    public static class PicmapLiveTabs
    {
        public const string Group = "Live";

        static readonly Dictionary<string, PicmapLivePanel> tabs = new Dictionary<string, PicmapLivePanel>
        {
            { "Player", new LivePlayerTab() },
            { "Traces", new LiveTracesTab() },
            { "Wavelet", new LiveWaveletTab() },
            { "Timeline", new LiveTimelineTab() },
            { "Trigger", new LiveTriggerTab() },
            { "Clusters", new LiveClustersTab() },
            { "Summary", new LiveSummaryTab() },
            { "Reference", new LiveReferenceTab() },
            { "Score", new LiveScoreTab() },
        };

        static PicmapLiveTabs()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            int order = 0;
            foreach (KeyValuePair<string, PicmapLivePanel> t in tabs)
            {
                PicmapLivePanel panel = t.Value;
                PicmapMainWindow.AddTab(t.Key, Group, order++, w => panel.Draw(w));
            }
            PicmapLive.Changed += Repaint;
            AssemblyReloadEvents.beforeAssemblyReload += () => { foreach (PicmapLivePanel p in tabs.Values) p.Release(); };
        }

        /// <summary>Whether `tab` is one of the Live group's.</summary>
        public static bool Holds(string tab) { return tab != null && tabs.ContainsKey(tab); }

        static void Repaint()
        {
            foreach (PicmapMainWindow w in Resources.FindObjectsOfTypeAll<PicmapMainWindow>())
                if (Holds(w.Chosen)) w.Repaint();
        }
    }

    // The Live windows Picmap had before its one window: their menus open the Picmap window on their tab, and one
    // still in a saved layout gives its place to it.

    public class PicmapLivePlayerWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Player"; } }
        [MenuItem("Picmap/Live/Player", false, 80)] public static void Open() { PicmapMainWindow.Open("Player"); }
    }

    public class PicmapLiveTracesWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Traces"; } }
        [MenuItem("Picmap/Live/Traces", false, 81)] public static void Open() { PicmapMainWindow.Open("Traces"); }
    }

    public class PicmapLiveTimelineWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Timeline"; } }
        [MenuItem("Picmap/Live/Timeline", false, 82)] public static void Open() { PicmapMainWindow.Open("Timeline"); }
    }

    public class PicmapLiveWaveletWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Wavelet"; } }
        [MenuItem("Picmap/Live/Wavelet", false, 83)] public static void Open() { PicmapMainWindow.Open("Wavelet"); }
    }

    public class PicmapLiveTriggerWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Trigger"; } }
        [MenuItem("Picmap/Live/Trigger", false, 84)] public static void Open() { PicmapMainWindow.Open("Trigger"); }
    }

    public class PicmapLiveClustersWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Clusters"; } }
        [MenuItem("Picmap/Live/Clusters", false, 85)] public static void Open() { PicmapMainWindow.Open("Clusters"); }
    }

    public class PicmapLiveSummaryWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Summary"; } }
        [MenuItem("Picmap/Live/Summary", false, 86)] public static void Open() { PicmapMainWindow.Open("Summary"); }
    }

    public class PicmapLiveReferenceWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Reference"; } }
        [MenuItem("Picmap/Live/Reference", false, 87)] public static void Open() { PicmapMainWindow.Open("Reference"); }
    }

    public class PicmapLiveScoreWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Score"; } }
        [MenuItem("Picmap/Live/Score", false, 88)] public static void Open() { PicmapMainWindow.Open("Score"); }
    }
}
