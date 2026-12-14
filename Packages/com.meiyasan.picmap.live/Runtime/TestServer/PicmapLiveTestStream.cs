using System;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The built-in test stream started with this object, for Play mode and builds (an outreach scene
    /// with no producer of its own); the editor's Live tab starts its own instead. Its options are the running
    /// stream's own: what the producer reads as it goes (the rate, the waves, what is kept, the refit's; see
    /// LiveTestOptions.TakeLive) changes in Play from the Inspector at once, the rest when it is enabled again.</summary>
    [AddComponentMenu("Picmap/Live Test Stream")]
    public class PicmapLiveTestStream : MonoBehaviour
    {
        public LiveTestOptions options = new LiveTestOptions();
        [NonSerialized] public string problem = "";
        LiveTestServer mine;

        void OnEnable()
        {
            if (!Application.isPlaying) return;
            try { mine = LiveTestServer.Start(options); problem = ""; }
            catch (Exception e) { problem = e.Message; Debug.LogWarning("Picmap test stream: " + e.Message); }
        }

        void OnDisable()
        {
            if (mine != null) mine.Dispose();
            mine = null;
        }
    }
}
