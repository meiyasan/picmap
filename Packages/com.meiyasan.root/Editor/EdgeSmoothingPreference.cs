using RootView.Rendering;
using UnityEditor;

namespace RootView.EditorTools
{
    /// <summary>Scene view anti-aliasing (<see cref="EdgeSmoothing"/>): on unless switched off, kept with the editor's preferences.</summary>
    [InitializeOnLoad]
    public static class EdgeSmoothingPreference
    {
        private const string Key = "RootView.SmoothEdges";

        static EdgeSmoothingPreference()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EdgeSmoothing.On = EditorPrefs.GetBool(Key, true);
            EdgeSmoothing.Listen();
        }

        public static bool On
        {
            get => EdgeSmoothing.On;
            set
            {
                EdgeSmoothing.On = value;
                EditorPrefs.SetBool(Key, value);
                SceneView.RepaintAll();
            }
        }
    }
}
