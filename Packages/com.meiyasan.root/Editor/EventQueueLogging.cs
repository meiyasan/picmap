using RootView.Physics;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Reports sinks that throw. The physics assembly has no engine reference and cannot log, so it
    /// raises <see cref="EventQueue.SinkFailed"/> and carries on with the other sinks; this is
    /// where the failure becomes visible.
    /// </summary>
    [InitializeOnLoad]
    internal static class EventQueueLogging
    {
        static EventQueueLogging()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EventQueue.SinkFailed -= Report;
            EventQueue.SinkFailed += Report;
        }

        private static void Report(IEventSink sink, System.Exception failure)
        {
            Debug.LogError($"RootView: {sink.GetType().Name} failed while handling an event and was skipped.\n{failure}",
                sink as Object);
        }
    }
}
