using System;
using System.IO;
using UnityEditor;

namespace RootView.EditorTools
{
    /// <summary>
    /// A record of what happens to UserSettings/RootView.json: every creation, deletion and renaming
    /// of it (by anyone), and every save RootView makes with where it was called from. Written to
    /// Library/RootView/settings-file.log. It is what caught Unity's asset import workers running
    /// RootView's start-up hooks and racing the editor to save the file (2026-10-07; see
    /// ToolchainSettings.Save); kept, cheaply, so that anything else touching the file is seen too.
    /// </summary>
    [InitializeOnLoad]
    internal static class SettingsFileWatch
    {
        private static readonly FileSystemWatcher watcher;
        public static string LogPath => Path.Combine(Toolchain.ProjectDirectory, "Library", "RootView", "settings-file.log");
        private static readonly object gate = new object();
        private static string logPath;

        static SettingsFileWatch()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            try
            {
                logPath = LogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                string folder = Path.GetDirectoryName(ToolchainSettings.FilePath);
                Directory.CreateDirectory(folder);
                watcher = new FileSystemWatcher(folder, "RootView.json*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                watcher.Created += (_, e) => Note("created " + e.Name);
                watcher.Deleted += (_, e) => Note("DELETED " + e.Name + (File.Exists(ToolchainSettings.FilePath) ? "" : "  (RootView.json is now missing)"));
                watcher.Renamed += (_, e) => Note("renamed " + e.OldName + " -> " + e.Name);
                watcher.EnableRaisingEvents = true;
                Note("watching (domain loaded)");
                AssemblyReloadEvents.beforeAssemblyReload += () => Note("before assembly reload");
                EditorApplication.quitting += () => Note("quitting");
            }
            catch (Exception failure)
            {
                UnityEngine.Debug.LogWarning("RootView: the settings file cannot be watched: " + failure.Message);
            }
        }

        /// <summary>Adds a line to the record: the time and what happened.</summary>
        public static void Note(string what)
        {
            if (logPath == null) return;
            try
            {
                lock (gate) File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + what + Environment.NewLine);
            }
            catch (IOException) { }
        }
    }
}
