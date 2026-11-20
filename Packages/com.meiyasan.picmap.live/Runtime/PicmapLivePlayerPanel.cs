using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The player on a Canvas: the buttons, the speed, the detector, the time kept as a track.</summary>
    [AddComponentMenu("Picmap/Live Player")]
    public class PicmapLivePlayerPanel : PicmapLiveCanvasPanel
    {
        public LivePlayerView view = new LivePlayerView();
        protected override LiveView View { get { return view; } }
    }
}
