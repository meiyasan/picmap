using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The wavelet picture on a Canvas, with its boxes, as Picmap > Live > Wavelet.</summary>
    [AddComponentMenu("Picmap/Live Wavelet")]
    public class PicmapLiveWaveletPanel : PicmapLiveCanvasPanel
    {
        public LiveWaveletView view = new LiveWaveletView();
        protected override LiveView View { get { return view; } }
    }
}
