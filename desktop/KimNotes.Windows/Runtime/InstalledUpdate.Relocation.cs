using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using KimNotes.utils;
using Microsoft.Win32;

namespace KimNotes.Windows.Runtime
{
    internal static partial class InstalledUpdate
    {
        // A failed launch, a portable copy or an installer helper must never retire the old app.
        internal static void CleanPreviousInstallations()
        {
            string running = typeof(InstalledUpdate).Assembly.Location;
            if (!NotesProcess.IsPackagedExecutable(running) || !DesktopInstance.UsesLegacyProfile(Storage.Root)) return;
            try
            {
                using (var registration = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    CompleteRelocation(registration, running);
            }
            catch (Exception error) when (IsFileError(error) || error is Win32Exception)
            {
                Program.LogError(error);
            }
        }

        private static void CompleteRelocation(RegistryKey registration, string running)
        {
            using (var pending = registration?.OpenSubKey("PreviousInstallations", writable: true))
            {
                if (pending == null || pending.ValueCount == 0) return;
                string current = Path.GetDirectoryName(running);
                if (!IsLocalInstallDirectory(current) ||
                    !SamePath(ResolveInstalledExecutable(registration.GetValue("InstallLocation") as string), running)) return;

                foreach (string previous in pending.GetValueNames())
                {
                    try
                    {
                        string stamp = pending.GetValue(previous, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (!string.IsNullOrEmpty(stamp) && IsLocalInstallDirectory(previous) && !SamePath(previous, current))
                            RemovePreviousFiles(registration, previous, current, stamp);
                        pending.DeleteValue(previous, false);
                    }
                    catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException ||
                        error is ArgumentException || error is BadImageFormatException || error is NotSupportedException)
                    {
                        pending.DeleteValue(previous, false);
                    }
                    catch (Exception error) when (IsFileError(error) || error is Win32Exception)
                    {
                        // In-use files are retried only after another successful installed launch.
                        Program.LogError(error);
                    }
                }
            }
        }

        private static bool IsLocalInstallDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length <= 3 || path[1] != ':' || path[2] != '\\' ||
                !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return false;
            var drive = new DriveInfo(path.Substring(0, 3));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return false;
            for (var folder = new DirectoryInfo(path); folder != null; folder = folder.Parent)
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }

        private static void RemovePreviousFiles(RegistryKey registration, string previous, string current, string stamp)
        {
            string executable = ResolveInstalledExecutable(previous);
            string uninstaller = Path.Combine(previous, "uninstall.exe");
            if (executable == null || FileStamp(executable) + FileStamp(uninstaller) != stamp ||
                NotesProcess.FileVersionOf(executable) > NotesProcess.FileVersionOf(Path.Combine(current, ExecutableName))) return;
            var product = FileVersionInfo.GetVersionInfo(uninstaller);
            if (product.ProductName != "小羊便签" || product.FileDescription != "小羊便签安装程序") return;

            // Never invoke an old uninstaller. Preserve edited or unrelated files even if their names match.
            var files = new List<string> { executable, uninstaller };
            foreach (string name in InstalledUpdatePackage.Files)
            {
                if (name == ExecutableName) continue;
                string oldFile = Path.Combine(previous, name);
                string newFile = Path.Combine(current, name);
                if (IsUnchangedFile(oldFile, newFile)) files.Add(oldFile);
            }

            // Check all locks before removing the first file. Never recurse into data directories.
            foreach (string file in files)
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            if (!SamePath(registration.GetValue("InstallLocation") as string, current)) return;
            foreach (string file in files) File.Delete(file);
            if (!Directory.EnumerateFileSystemEntries(previous).Any()) Directory.Delete(previous);
        }

        // NSIS GetFileTime stores the high and low words as eight hexadecimal digits each.
        private static string FileStamp(string path) => File.GetLastWriteTimeUtc(path).ToFileTimeUtc().ToString("X16");

        private static bool IsUnchangedFile(string previous, string current)
        {
            if (!File.Exists(previous) || !File.Exists(current) ||
                (File.GetAttributes(previous) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            using (var oldFile = File.OpenRead(previous))
            using (var newFile = File.OpenRead(current))
            using (var hash = SHA256.Create())
                return oldFile.Length == newFile.Length && hash.ComputeHash(oldFile).SequenceEqual(hash.ComputeHash(newFile));
        }
    }
}
