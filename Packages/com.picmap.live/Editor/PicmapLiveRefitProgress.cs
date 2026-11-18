using UnityEditor;

namespace Picmap.Live
{
    /// <summary>The producer's refit of the map as one of the editor's background tasks (the progress bar at the
    /// bottom right of the editor, and Window > General > Progress): from the moment it is asked until the new
    /// map has come, with the producer's stage and how far it is when it says so.</summary>
    [InitializeOnLoad]
    static class PicmapLiveRefitProgress
    {
        static int id = -1;

        static PicmapLiveRefitProgress()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;       // an import worker runs start-up code too
            EditorApplication.update += Watch;
        }

        static void Watch()
        {
            PicmapLive l = PicmapLive.Current;
            bool on = l != null && (l.RefitStage.Length > 0 || l.RefitAsked);
            if (!on)
            {
                if (id >= 0 && Progress.Exists(id)) Progress.Finish(id, Progress.Status.Succeeded);
                id = -1;
                return;
            }
            if (id < 0 || !Progress.Exists(id)) id = Progress.Start("Picmap map refit", "The producer fits the map again, taking the new glitches in");
            if (l.RefitStage.Length > 0) Progress.Report(id, l.RefitProgress >= 0f ? l.RefitProgress : 0f, l.RefitStage);
            else Progress.Report(id, 0f, "asked: waiting for the producer");
        }
    }
}
