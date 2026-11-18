using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The traces on a Canvas: strain and R, G, B, then the wavelet picture, as Picmap > Live > Traces.</summary>
    [AddComponentMenu("Picmap/Live Traces")]
    public class PicmapLiveTracesPanel : PicmapLiveCanvasPanel
    {
        public LiveTracesView view = new LiveTracesView();
        protected override LiveView View { get { return view; } }
    }
}
