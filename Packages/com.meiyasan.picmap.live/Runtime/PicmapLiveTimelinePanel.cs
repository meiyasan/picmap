using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The time kept on a Canvas, in one strip: a lane per detector, a mark per detection, the cursor.</summary>
    [AddComponentMenu("Picmap/Live Timeline")]
    public class PicmapLiveTimelinePanel : PicmapLiveCanvasPanel
    {
        public LiveTimelineView view = new LiveTimelineView();
        protected override LiveView View { get { return view; } }
    }
}
