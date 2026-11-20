using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The reference at the cursor on a Canvas: the source's reference picture (a Q-transform...).</summary>
    [AddComponentMenu("Picmap/Live Reference")]
    public class PicmapLiveReferencePanel : PicmapLiveCanvasPanel
    {
        public LiveReferenceView view = new LiveReferenceView();
        protected override LiveView View { get { return view; } }
    }
}
