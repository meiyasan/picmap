using RootView.Rendering;
using UnityEngine;

namespace RootView.Player
{
    /// <summary>
    /// The human figure, walked about in play mode as in a first-person game.
    ///
    /// The mouse stays the user's, always seen: it is needed for what is drawn over the game. The
    /// view turns while it is dragged with the left button (or the right) — a drag begun in the
    /// game itself, not on a panel: one begun on a slider is the slider's however far it strays,
    /// and one begun in the game goes on looking when it passes over a panel.
    ///
    /// W A S D or the arrows move, in the direction faced; Space rises and Shift sinks — a detector
    /// is not a floor, and its middle is some metres up; Ctrl goes fast. V (or F5) changes between
    /// seeing through the figure's eyes and seeing it from behind, where the wheel sets how far
    /// behind. H takes the figure back to where it started.
    ///
    /// The figure passes through the detector: it is the viewer, not a part. With its cut switched
    /// on (it carries a <see cref="DetectorCut"/>), the detector opens around it as it goes.
    ///
    /// Added to the figure when play begins and taken off when it ends; the figure is then back where
    /// it stood.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayableHuman : MonoBehaviour
    {
        [Tooltip("Metres per second.")]
        public float WalkSpeed = 4.3f;
        [Tooltip("How many times faster with Ctrl held.")]
        public float FastFactor = 5f;
        [Tooltip("Degrees of turn per pixel of pointer movement.")]
        public float LookSpeed = 0.12f;

        /// <summary>The camera that follows; found or made when play begins. It carries a <see cref="PlayerCamera"/>, which places it.</summary>
        public Camera Follower;

        private bool firstPerson;
        private float distance = 7f;
        private PlayerCamera Rig => Follower != null ? Follower.GetComponent<PlayerCamera>() : null;

        /// <summary>Seen through the figure's eyes (true) or from behind it (false): the camera's own setting when it has a <see cref="PlayerCamera"/>.</summary>
        public bool FirstPerson
        {
            get => Rig != null ? Rig.FirstPerson : firstPerson;
            set { if (Rig != null) Rig.FirstPerson = value; else firstPerson = value; }
        }

        /// <summary>How far behind the figure the camera is when it is seen from behind, metres.</summary>
        public float Distance
        {
            get => Rig != null ? Rig.Distance : distance;
            set { if (Rig != null) Rig.Distance = value; else distance = value; }
        }
        /// <summary>Which way the view looks: degrees about the vertical, and downward.</summary>
        public float Yaw, Pitch = 14f;
        /// <summary>False while the pointer is over the panel: a click there is the panel's, not the game's.</summary>
        public bool AcceptsPointer = true;

        /// <summary>True while a drag begun in the game is turning the view.</summary>
        public bool Looking { get; private set; }

        private bool buttonWasHeld;

        private Vector3 startPosition;
        private Quaternion startRotation;
        private bool started;
        private float height = 1.75f;
        private Renderer[] body;
        private bool bodyHidden;

        private float Scale => transform.lossyScale.y;
        /// <summary>The point the camera looks at from behind: the figure's chest.</summary>
        public Vector3 Focus => transform.position + Vector3.up * (0.75f * height * Scale);
        /// <summary>Where the figure's eyes are.</summary>
        public Vector3 Eyes => transform.position + Vector3.up * (0.93f * height * Scale);

        private void OnEnable()
        {
            startPosition = transform.position;
            startRotation = transform.rotation;
            started = true;
            var figure = GetComponent<ScaleFigure>();
            if (figure != null) height = figure.Height;
            // The pointer is the user's throughout: nothing here hides it or holds it.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void OnDisable()
        {
            // Play is over, or the component is being taken away: the figure is seen again and goes
            // back where it stood.
            Looking = false;
            ShowBody(true);
            if (!started) return;
            transform.SetPositionAndRotation(startPosition, startRotation);
        }

        /// <summary>Back to where play began.</summary>
        public void GoHome() => transform.SetPositionAndRotation(startPosition, startRotation);

        /// <summary>Turns the view to look along a direction (it need not be level).</summary>
        public void LookAlong(Vector3 direction)
        {
            if (direction.sqrMagnitude < 1e-8f) return;
            direction.Normalize();
            Yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            Pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg, -89f, 89f);
        }

        private void Update() => Step(PlayInput.Read(), Time.unscaledDeltaTime);

        /// <summary>One frame of play. Separate from Update so that it can be driven and checked without a keyboard.</summary>
        public void Step(PlayInput input, float seconds)
        {
            if (input.TogglePerspective) FirstPerson = !FirstPerson;
            if (input.Home) GoHome();

            // Looking: a drag, and whose it is is settled where the button goes down — in the game,
            // it turns the view until the button is let go; on a panel, it never does.
            bool held = input.LeftHeld || input.RightHeld;
            if (!held || input.Release) Looking = false;
            else if (!buttonWasHeld) Looking = AcceptsPointer;
            buttonWasHeld = held;
            if (Looking)
            {
                Yaw = Mathf.Repeat(Yaw + input.PointerDelta.x * LookSpeed + 180f, 360f) - 180f;
                Pitch = Mathf.Clamp(Pitch - input.PointerDelta.y * LookSpeed, -89f, 89f);
            }
            // A notch of the wheel is about 120: each takes a tenth off the distance behind, or adds it.
            if (!FirstPerson && AcceptsPointer && Mathf.Abs(input.Zoom) > 0.01f)
                Distance = Mathf.Clamp(Distance * Mathf.Exp(-input.Zoom / 120f * 0.12f), 1f, 400f);

            // Movement is level, along the direction faced, whatever the pitch; rising is separate.
            Quaternion heading = Quaternion.Euler(0f, Yaw, 0f);
            Vector3 move = heading * new Vector3(input.Move.x, 0f, input.Move.y);
            if (move.sqrMagnitude > 1f) move.Normalize();
            float speed = WalkSpeed * (input.Fast ? FastFactor : 1f);
            transform.position += (move + Vector3.up * input.Rise) * (speed * seconds);

            // The figure faces the way it is looking: at once through its own eyes, easing round when seen from behind.
            if (FirstPerson) transform.rotation = heading;
            else if (move.sqrMagnitude > 1e-4f || Looking)
                transform.rotation = Quaternion.Slerp(transform.rotation, heading, 1f - Mathf.Exp(-12f * seconds));
            PlaceCamera();
        }

        /// <summary>Puts the camera in the figure's eyes, or behind it looking at it.</summary>
        public void PlaceCamera()
        {
            PlayerCamera rig = Rig;
            if (rig != null)
            {
                rig.Player = this;
                rig.Place();
                return;
            }
            ShowBody(!FirstPerson);
            if (Follower == null) return;
            Quaternion look = Quaternion.Euler(Pitch, Yaw, 0f);
            Follower.transform.SetPositionAndRotation(FirstPerson ? Eyes : Focus - look * Vector3.forward * Distance, look);
        }

        // Through its own eyes the figure is not drawn: one would be looking at the inside of its head.
        internal void ShowBody(bool show)
        {
            if (bodyHidden == !show) return;
            if (body == null) body = GetComponentsInChildren<Renderer>(true);
            foreach (Renderer part in body)
                if (part != null) part.enabled = show;
            bodyHidden = !show;
        }
    }
}
