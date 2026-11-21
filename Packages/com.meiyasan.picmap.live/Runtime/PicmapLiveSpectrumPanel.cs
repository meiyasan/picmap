using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The source's spectra on a Canvas: one curve a detector, as they were at the cursor.</summary>
    [AddComponentMenu("Picmap/Live Spectrum")]
    public class PicmapLiveSpectrumPanel : PicmapLiveCanvasPanel
    {
        public LiveSpectrumView view = new LiveSpectrumView();
        protected override LiveView View { get { return view; } }
    }
}
