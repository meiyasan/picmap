using RootView.Physics;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Player
{
    /// <summary>
    /// The camera of an outreach scene: for a screen at an open day or in a lobby. With it in the
    /// scene the detector is shown in the outreach look, and in play mode the camera turns slowly
    /// round the event's interaction point while the events are played one after another, round and
    /// round. Nobody walks: the play director leaves the figure alone when this camera is there.
    /// Tab still shows the debugging panel, for whoever runs the screen.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public sealed class OutreachCamera : MonoBehaviour
    {
        [Tooltip("Degrees a second the camera turns round the event, about the vertical. 0: it stands still.")]
        public float DegreesPerSecond = 5f;
        [Tooltip("Degrees above the horizontal it looks down from.")]
        public float Elevation = 18f;
        [Tooltip("Metres from the interaction point; 0: from the detector's size.")]
        public float Distance;
        [Tooltip("In play mode, play the events one after another, round and round.")]
        public bool PlayEvents = true;

        private float azimuth = 40f;
        private bool switched, started;

        private static DetectorRenderer Detector
        {
            get
            {
                foreach (DetectorRenderer one in DetectorRenderer.All)
                    if (one != null && one.LastReport != null && one.LastReport.Loaded && one.LastReport.SolidsDrawn > 0) return one;
                return null;
            }
        }

        private void Update()
        {
            DetectorRenderer detector = Detector;
            if (detector == null) return;
            // The look is switched on once for this scene; turned off by hand, it stays off.
            if (!switched)
            {
                OutreachDisplay display = detector.GetComponent<OutreachDisplay>();
                if (display == null) return; // the editor adds it, with the user's look, in a moment
                switched = true;
                if (!display.Look.On)
                {
                    display.Look.On = true;
                    display.Apply();
                }
            }
            if (!Application.isPlaying) return;
            if (!started)
            {
                started = true;
                if (PlayEvents && EventPlayer.Events.Count > 0)
                {
                    EventPlayer.Loop = false; // each event once, then the next, round and round
                    EventPlayer.Continuous = true;
                    if (EventPlayer.Index < 0) EventPlayer.Show(0);
                    EventPlayer.Play();
                }
            }
            DetectorView view = detector.GetComponent<DetectorView>();
            Vector3 centre = view != null && InteractionPoint.TryFind(EventQueue.Current, out Vec3 point) ? view.DetectorToWorld(point) : detector.transform.position;
            float distance = Distance;
            if (distance <= 0)
            {
                // The central detector, not its 100 m of beamline: its width across the beam.
                DetectorRenderer.Report report = detector.LastReport;
                double across = System.Math.Max(report.DetectorMax.X - report.DetectorMin.X, report.DetectorMax.Y - report.DetectorMin.Y);
                distance = Mathf.Clamp((float)(across * DetectorFrame.MetresPerCentimetre) * 2.1f, 2f, 200f);
            }
            azimuth = Mathf.Repeat(azimuth + DegreesPerSecond * Time.unscaledDeltaTime, 360f);
            Quaternion look = Quaternion.Euler(Elevation, azimuth, 0f);
            transform.SetPositionAndRotation(centre - look * Vector3.forward * distance, look);
        }
    }
}
