using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// One part of the detector — a daughter of the world — as an object of the scene.
    ///
    /// It is what is listed under the detector in the Hierarchy and what a click on the part selects;
    /// its Inspector says what the part is and lets it be shown, hidden and moved. The meshes that
    /// draw it are kept out of the Hierarchy beneath it (one mesh is a batch of thousands of solids,
    /// and nothing one would select).
    ///
    /// The object is made by the <see cref="DetectorRenderer"/> each time the detector is built and
    /// is not saved with the scene; what the user does to it — hiding it, moving it — is kept by
    /// name and put back on the part made next time.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [SelectionBase]
    public sealed class DetectorPart : MonoBehaviour
    {
        /// <summary>The detector it is part of, and which of its subsystems it is.</summary>
        public DetectorRenderer Detector { get; internal set; }
        public int Index { get; internal set; } = -1;

        /// <summary>The subsystem it stands for; null if the detector has been rebuilt without it.</summary>
        public DetectorRenderer.Subsystem Subsystem =>
            Detector != null && Index >= 0 && Index < Detector.Subsystems.Count && Detector.ObjectOf(Index) == gameObject ? Detector.Subsystems[Index] : null;

        // Moved with the move tool, or by its transform in the Inspector: the move becomes the part's own.
        private void Update()
        {
            if (Detector == null || !transform.hasChanged) return;
            Detector.PartTransformChanged(Index);
        }
    }
}
