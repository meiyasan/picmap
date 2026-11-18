using RootView.Rendering;
using UnityEditor;

namespace RootView.EditorTools
{
    /// <summary>
    /// Hands the tracks the field they are curved through between points stored far apart
    /// (<see cref="TrackLayer.FieldSource"/>, <see cref="Physics.SegmentCurve"/>): the field RootView
    /// uses — the map, the magnets, further maps — or none when no field is chosen (straight lines).
    /// The curves are traced again whenever that field changes.
    /// </summary>
    [InitializeOnLoad]
    internal static class TrackCurves
    {
        static TrackCurves()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            TrackLayer.FieldSource = () => FieldTools.Settings.Source == FieldSource.None ? null : FieldTools.Current;
            FieldTools.Changed -= TrackLayer.FieldChanged;
            FieldTools.Changed += TrackLayer.FieldChanged;
        }
    }
}
