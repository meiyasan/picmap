using UnityEngine;
using UnityEngine.SceneManagement;

namespace Picmap.Live
{
    /// <summary>
    /// The root of an outreach Canvas (its own scene, beside the map's): while it is loaded the viewer stays out
    /// of the Game view - the map is in the Canvas's Map panel - and comes back when it goes. The viewer's own
    /// setting is not changed. In Play mode and in a build it opens the map's scene beside its own when that is
    /// not open yet, so a build can start from this scene alone.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Picmap/Live Outreach")]
    public class PicmapLiveOutreach : MonoBehaviour
    {
        [Tooltip("The scene with the map (the viewer and Picmap Live), by name: opened beside this one in Play mode and in a build when it is not open. Empty: none.")]
        public string mapScene = "";

        void OnEnable()
        {
            PicmapViewer.TakeGameView(this);
            if (Application.isPlaying && mapScene.Length > 0 && !SceneManager.GetSceneByName(mapScene).isLoaded)
                SceneManager.LoadScene(mapScene, LoadSceneMode.Additive);
        }

        void OnDisable() { PicmapViewer.GiveGameView(this); }
    }
}
