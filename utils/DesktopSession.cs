using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace KimNotes.utils
{
    internal static class DesktopSession
    {
        internal static bool Exiting;
        internal static bool Restoring;
        private static string PathName => Path.Combine(Storage.Root, "open-notes.json");
        private static string lastSaved;

        internal static List<string> Read()
        {
            var paths = ReadRecordedPaths();
            if (paths == null) return null;
            try
            {
                var directory = Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue("notesPath"), "."));
                return paths.Where(path => CanReopen(path, directory)).ToList();
            }
            catch (Exception e) { Program.LogError(e); return null; }
        }

        internal static List<string> ReadRecordedPaths()
        {
            if (Storage.Incognito || (!File.Exists(PathName) && !File.Exists(PathName + ".bak"))) return null;
            try
            {
                return Storage.ReadJson(PathName, () => new List<string>()).Select(NormalizeNotePath)
                    .Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) { Program.LogError(e); return null; }
        }

        private static string NormalizeNotePath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase)) return null;
            try { return Path.IsPathRooted(path) ? Path.GetFullPath(path) : null; }
            catch (Exception error) when (error is ArgumentException || error is IOException || error is NotSupportedException) { return null; }
        }

        internal static bool CanReopen(string path, string directory) =>
            string.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(path) && CloudStore.CanShow(path);

        internal static void RememberOpenPaths(IEnumerable<string> openPaths)
        {
            if (Storage.Incognito || Exiting || Restoring) return;
            try
            {
                var paths = openPaths.ToList();
                string text = Newtonsoft.Json.JsonConvert.SerializeObject(paths);
                if (text == lastSaved && File.Exists(PathName)) return;
                Storage.WriteText(PathName, text);
                lastSaved = text;
            }
            catch (Exception e) { Program.LogError(e); }
        }
    }
}
