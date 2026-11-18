using UnityEngine;

namespace Picmap.Live
{
    /// <summary>What is running, at a glance, on a Canvas, as Picmap > Live > Summary.</summary>
    [AddComponentMenu("Picmap/Live Summary")]
    public class PicmapLiveSummaryPanel : PicmapLiveCanvasPanel
    {
        public LiveSummaryView view = new LiveSummaryView();
        protected override LiveView View { get { return view; } }
    }
}
