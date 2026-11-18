using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The score on a Canvas: found since the last Reset, by class, with the Reset button.</summary>
    [AddComponentMenu("Picmap/Live Score")]
    public class PicmapLiveScorePanel : PicmapLiveCanvasPanel
    {
        public LiveScoreView view = new LiveScoreView();
        protected override LiveView View { get { return view; } }
    }
}
