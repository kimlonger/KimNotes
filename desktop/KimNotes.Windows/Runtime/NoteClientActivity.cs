using System;
using System.IO;
using System.Net.Http;
using KimNotes.utils;

namespace KimNotes.Windows.Runtime
{
    internal static class NoteClientActivity
    {
        private static readonly Lazy<string> report = new Lazy<string>(CreateReport);
        private static readonly object gate = new object();
        private static DateTime lastUtc;
        private static string lastAccount;

        // Use the existing identity check or the anonymous feed, never a separate timer.
        // Only a successful request starts the cooldown, so a token refresh can retry.
        internal static Action Attach(HttpRequestMessage request, bool authenticated)
        {
            if (Storage.Incognito || string.Equals(InitConfig.GetConfigValue("clientActivityEnabled"), "false",
                StringComparison.OrdinalIgnoreCase)) return null;

            var sync = CloudSync.Current;
            if (!authenticated && sync?.Session != null && !sync.NeedsLogin) return null;
            string account = authenticated ? (sync?.Session?.UserId ?? "signed") : "guest";
            DateTime now = DateTime.UtcNow;
            lock (gate)
            {
                if (lastAccount == account && now >= lastUtc && now - lastUtc < TimeSpan.FromMinutes(30) &&
                    now.AddHours(8).Date == lastUtc.AddHours(8).Date) return null;
            }

            string value = report.Value;
            if (value == null) return null;
            if (!authenticated) request.Headers.Add("X-Kim-Client", "desktop");
            request.Headers.Add("X-Kim-Note-Activity", value);
            return () =>
            {
                lock (gate)
                {
                    if (now < lastUtc) return;
                    lastUtc = now;
                    lastAccount = account;
                }
            };
        }

        private static string CreateReport()
        {
            try
            {
                // Local to this Windows profile, independent of synced files and account changes.
                string root = Environment.GetEnvironmentVariable("KIMNOTES_DATA_DIR") ??
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KimNotes");
                string path = Path.Combine(root, "client-activity.id");
                if (!File.Exists(path))
                    Storage.Write(path, temp => File.WriteAllText(temp, Guid.NewGuid().ToString("D")), keepBackup: false);
                if (!Guid.TryParseExact(File.ReadAllText(path), "D", out var device)) return null;
                var version = NotesProcess.FileVersionOf(typeof(NoteClientActivity).Assembly.Location);
                string build = version.ToString(version.Revision == 0 ? 3 : 4);
                return device.ToString("D") + ";" + build + (InstalledUpdate.IsInstalled ? ";installed" : ";portable");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is System.Security.SecurityException || error is ArgumentException || error is NotSupportedException ||
                error is System.ComponentModel.Win32Exception)
            {
                // Local statistics are optional. Do not interfere with login or sync.
                return null;
            }
        }
    }
}
