using RootView.Physics;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Player
{
    /// <summary>
    /// Sets a detector up to be played: when play begins it finds the detector that is shown, makes
    /// its human figure walkable (<see cref="PlayableHuman"/>), puts a camera behind the figure, and
    /// shows the panel (<see cref="PlayPanel"/>) that sets the view as the Scene view's overlay does
    /// in the editor. Nothing has to be placed in a scene for it; when play ends it takes it all away.
    /// </summary>
    public sealed class PlayDirector : MonoBehaviour
    {
        public static PlayDirector Current { get; private set; }

        public DetectorRenderer Detector { get; private set; }
        public DetectorView View { get; private set; }
        public TrackLayer Tracks { get; private set; }
        public PlayableHuman Human { get; private set; }
        public DetectorCut HumanCut { get; private set; }
        public Camera Camera { get; private set; }

        private bool madeCamera, madeFigure, madeRig, ready;

        /// <summary>True in an outreach scene: the camera turns by itself (<see cref="OutreachCamera"/>) and nobody walks.</summary>
        public bool Kiosk { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Begin()
        {
            if (Current != null) return;
            var host = new GameObject("RootView play");
            Current = host.AddComponent<PlayDirector>();
            host.AddComponent<PlayPanel>();
        }

        private void Update()
        {
            // The detector may be shown a moment after play begins: looked for until it is there.
            if (!ready) SetUp();

            // The event player's clock: in play it is the game's time that passes.
            EventPlayer.Listen();
            PlayInput input = PlayInput.Read();
            if (input.PlayPause)
            {
                if (EventPlayer.Playing) EventPlayer.Pause();
                else EventPlayer.Play();
            }
            if (input.NextEvent) EventPlayer.Next();
            if (input.PreviousEvent) EventPlayer.Previous();
            EventPlayer.Advance(Mathf.Min(Time.unscaledDeltaTime, 0.25f));
        }

        private void SetUp()
        {
            DetectorRenderer shown = null;
            foreach (DetectorRenderer candidate in DetectorRenderer.All)
                if (candidate != null && candidate.LastReport != null && candidate.LastReport.Loaded && candidate.LastReport.SolidsDrawn > 0) shown = candidate;
            if (shown == null) return;
            Detector = shown;
            View = shown.GetComponent<DetectorView>();
            if (View == null) View = shown.gameObject.AddComponent<DetectorView>();
            // What draws the events' tracks, on the detector so that they land where it is.
            Tracks = shown.GetComponent<TrackLayer>();
            if (Tracks == null) Tracks = shown.gameObject.AddComponent<TrackLayer>();
            if (shown.GetComponent<HitLayer>() == null) shown.gameObject.AddComponent<HitLayer>();

            ScaleFigure figure = shown.GetComponentInChildren<ScaleFigure>(true);
            if (figure == null)
            {
                // In the editor the figure is stood beside the detector when a geometry is opened; a
                // detector that comes without one gets one here, on its floor beside it.
                var body = new GameObject("Human figure");
                body.transform.SetParent(shown.transform, false);
                figure = body.AddComponent<ScaleFigure>();
                Bounds bounds = shown.LastReport.WorldBounds;
                body.transform.position = new Vector3(bounds.center.x + 0.3f * bounds.size.x + 1f, bounds.min.y, bounds.center.z);
                madeFigure = true;
            }
            ready = true;
            Camera = Camera.main;
            if (Camera != null && Camera.GetComponent<OutreachCamera>() != null)
            {
                // The outreach scene's camera does its own turning; the figure stays where it stands.
                Kiosk = true;
                HumanCut = figure.GetComponent<DetectorCut>();
                return;
            }
            HumanCut = figure.GetComponent<DetectorCut>();
            if (HumanCut == null)
            {
                HumanCut = figure.gameObject.AddComponent<DetectorCut>();
                HumanCut.enabled = false;
                HumanCut.Radius = 1.5f;
                HumanCut.Centre = new Vector3(0f, 0.5f * figure.Height, 0f);
            }

            Camera = Camera.main;
            if (Camera == null)
            {
                var eye = new GameObject("RootView play camera");
                Camera = eye.AddComponent<Camera>();
                eye.tag = "MainCamera";
                madeCamera = true;
            }
            Camera.nearClipPlane = 0.05f;
            // Smoothed edges in the game, as in the Scene view: URP's own SMAA, which needs the camera's
            // post-processing; switched on for that alone, the scene's volumes are kept out of it.
            var cameraData = UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(Camera);
            if (cameraData != null && EdgeSmoothing.On)
            {
                if (!cameraData.renderPostProcessing)
                {
                    cameraData.renderPostProcessing = true;
                    cameraData.volumeLayerMask = 0;
                }
                cameraData.antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                cameraData.antialiasingQuality = UnityEngine.Rendering.Universal.AntialiasingQuality.High;
            }
            Camera.farClipPlane = Mathf.Max(Camera.farClipPlane, 4f * shown.LastReport.WorldBounds.size.magnitude + 100f);

            Human = figure.GetComponent<PlayableHuman>();
            if (Human == null) Human = figure.gameObject.AddComponent<PlayableHuman>();
            Human.Follower = Camera;
            // The camera's own component places it: seen on the camera, set there, kept if it was put there in the editor.
            PlayerCamera rig = Camera.GetComponent<PlayerCamera>();
            if (rig == null)
            {
                rig = Camera.gameObject.AddComponent<PlayerCamera>();
                madeRig = true;
            }
            rig.Player = Human;
            bool chosenInEditor = !madeRig;
            // Looking past the figure at the middle of the detector, from far enough to see both.
            Vector3 toDetector = View.transform.position - Human.Focus;
            Human.LookAlong(new Vector3(toDetector.x, -0.25f * toDetector.magnitude, toDetector.z));
            if (!chosenInEditor) Human.Distance = Mathf.Clamp(0.9f * toDetector.magnitude, 4f, 12f);
            Human.PlaceCamera();
        }

        private void OnDestroy()
        {
            // The figure outlives play (it belongs to the detector): what was added to it does not.
            if (Human != null)
            {
                if (madeFigure) Destroy(Human.gameObject);
                else DestroyImmediate(Human);
            }
            if (madeCamera && Camera != null) Destroy(Camera.gameObject);
            if (Current == this) Current = null;
        }
    }
}
