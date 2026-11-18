using System.Collections.Generic;

namespace RootView.Plots
{
    /// <summary>
    /// The plots that are being filled, where everything that draws plots can find them: the
    /// editor's Plots window, the Inspector, and the panel over the game in play mode. The editor's
    /// tools add and remove them and keep their definitions between sessions.
    /// </summary>
    public static class PlotBook
    {
        public static readonly List<LiveHistogram> Histograms = new List<LiveHistogram>();
        public static readonly List<SpiderPlot> Spiders = new List<SpiderPlot>();

        public static int Count => Histograms.Count + Spiders.Count;
    }
}
