using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// The surroundings a detector is looked at in: a plain background and even light.
    ///
    /// A game scene's sky and horizon say "outdoors, standing on the ground", which is wrong for an
    /// object that is examined from every side, underneath included. Geometry viewers draw on a
    /// plain backdrop for that reason, and so does this: no skybox, a single background colour, and
    /// ambient light that is the same from all directions so no side of the detector falls into a
    /// tinted shadow.
    ///
    /// These are settings of the scene itself (RenderSettings) and of its cameras, borrowed while
    /// the component is enabled: what was there before is remembered, put back when the component
    /// is disabled, and put back for the duration of every scene save, so that looking at a
    /// detector never ends up written into somebody's scene file. (It once did: a tool saved the
    /// scene while the stage was on, and the scene kept the stage's lighting.)
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetectorStage : MonoBehaviour
    {
        [Tooltip("Colour behind the detector, in the Scene view and in the cameras of this scene: pitch dark, as event displays have it.")]
        [SerializeField] private Color background = new Color(0.015f, 0.018f, 0.03f, 1f);

        [Tooltip("The Scene view drawn on the same background, not on Unity's sky or the editor's grey. Set for each frame as it is drawn; nothing of the scene's is changed.")]
        [SerializeField] private bool sceneView = true;

        [Tooltip("Light arriving equally from every direction. Higher values flatten the shading; lower ones deepen the unlit sides.")]
        [SerializeField] private Color ambient = new Color(0.52f, 0.52f, 0.54f, 1f);

        [System.Serializable]
        private struct CameraState
        {
            public Camera Camera;
            public CameraClearFlags ClearFlags;
            public Color Background;
        }

        // Serialized so that what was borrowed is still known after a script reload; the object
        // itself outlives reloads, and without this the stage would "remember" its own settings.
        [SerializeField, HideInInspector] private bool saved;
        [SerializeField, HideInInspector] private Material savedSkybox;
        [SerializeField, HideInInspector] private AmbientMode savedAmbientMode;
        [SerializeField, HideInInspector] private Color savedAmbientLight;
        [SerializeField, HideInInspector] private List<CameraState> savedCameras = new List<CameraState>();

        public Color Background
        {
            get => background;
            set { background = value; Apply(); }
        }

        /// <summary>Whether the Scene view is drawn on <see cref="Background"/> too (else Unity's own sky or grey).</summary>
        public bool SceneView { get => sceneView; set => sceneView = value; }

        private void OnEnable()
        {
            Apply();
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += OnSceneSaving;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += OnSceneOpened;
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving -= OnSceneSaving;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened -= OnSceneOpened;
#endif
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            Restore();
        }

#if UNITY_EDITOR
        private void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) => Restore();
        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene) => Apply();

        // A scene that has just been opened has its own sky and cameras again, straight from its
        // file — this object outlives the scene, and what it remembered belongs to the one before.
        // (Unity's test runner reopens the scene after every run; the sky came back each time.)
        private void OnSceneOpened(UnityEngine.SceneManagement.Scene scene, UnityEditor.SceneManagement.OpenSceneMode mode)
        {
            saved = false;
            savedCameras.Clear();
            Apply();
        }
#endif

        private void OnValidate()
        {
            if (isActiveAndEnabled) Apply();
        }

        // The scene's own settings can come back without any event this object hears of: Unity's
        // test runner puts the scene back as it was on disk after every run, and the sky with it.
        // So the backdrop is looked at before anything is drawn, and taken again if it was lost.
        // One comparison a frame.
        private void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (RenderSettings.skybox == null && RenderSettings.ambientMode == AmbientMode.Flat) return;
            saved = false;
            savedCameras.Clear();
            Apply();
        }

        /// <summary>Puts back everything the stage borrowed.</summary>
        // The Scene view's camera is set up by Unity before every frame (its sky, or the editor's
        // grey); it is given the stage's background just before it draws. The camera is the
        // editor's own and is not saved with anything.
        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!sceneView || camera.cameraType != CameraType.SceneView) return;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = background;
        }

        public void Restore()
        {
            if (!saved) return;
            RenderSettings.skybox = savedSkybox;
            RenderSettings.ambientMode = savedAmbientMode;
            RenderSettings.ambientLight = savedAmbientLight;
            foreach (CameraState state in savedCameras)
            {
                if (state.Camera == null) continue;
                state.Camera.clearFlags = state.ClearFlags;
                state.Camera.backgroundColor = state.Background;
            }
            savedCameras.Clear();
            saved = false;
        }

        public void Apply()
        {
            if (!saved)
            {
                savedSkybox = RenderSettings.skybox;
                savedAmbientMode = RenderSettings.ambientMode;
                savedAmbientLight = RenderSettings.ambientLight;
                saved = true;
            }
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = ambient;
            foreach (Camera camera in Camera.allCameras)
            {
                bool known = false;
                foreach (CameraState state in savedCameras) known |= state.Camera == camera;
                if (!known)
                    savedCameras.Add(new CameraState { Camera = camera, ClearFlags = camera.clearFlags, Background = camera.backgroundColor });
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = background;
            }
        }
    }
}
