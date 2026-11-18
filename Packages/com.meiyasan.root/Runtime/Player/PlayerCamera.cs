using UnityEngine;

namespace RootView.Player
{
    /// <summary>
    /// The camera that goes with the walking figure: on the camera, so that it is seen there and set
    /// there — through the figure's eyes (first person) or from behind it (third person), and how far
    /// behind. The figure says where it is and which way it looks; this puts the camera accordingly,
    /// every frame of play. In edit mode it does nothing to the camera (moving it would change the
    /// scene); its settings are what play starts with.
    ///
    /// Play adds it to the main camera if it is not there; <c>RootView &gt; Player &gt; Camera
    /// follows the figure</c> adds it for good.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public sealed class PlayerCamera : MonoBehaviour
    {
        [Tooltip("The figure followed. Found when play begins if left empty.")]
        public PlayableHuman Player;
        [Tooltip("Through the figure's eyes; off: from behind it.")]
        public bool FirstPerson;
        [Tooltip("Metres behind the figure, seen from behind. The wheel changes it in play.")]
        [Min(1f)] public float Distance = 7f;

        /// <summary>Puts the camera where the figure's view says: in its eyes, or behind it looking at it.</summary>
        public void Place()
        {
            if (Player == null) return;
            Player.ShowBody(!FirstPerson);
            Quaternion look = Quaternion.Euler(Player.Pitch, Player.Yaw, 0f);
            transform.SetPositionAndRotation(FirstPerson ? Player.Eyes : Player.Focus - look * Vector3.forward * Distance, look);
        }
    }
}
