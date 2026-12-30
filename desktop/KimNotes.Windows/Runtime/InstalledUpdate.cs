using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Threading;
using System.Windows.Threading;
using KimNotes.Windows.Presentation;
using Microsoft.Win32;

namespace KimNotes.Windows.Runtime
{
    internal static partial class InstalledUpdate
    {
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KimNotes";
        private const string WorkerArgument = "--apply-installed-update";
        private const string TrialArgument = "--confirm-installed-update";
        private const string ExecutableName = InstalledUpdatePackage.ExecutableName;
        private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(6);
        private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static string StagingRoot => Path.Combine(LocalAppData, "KimNotes", "UpdateStaging");

        internal static bool IsInstalled
        {
            get
            {
                try
                {
                    string installed = GetInstalledExecutable();
                    return installed != null && SamePath(installed, typeof(InstalledUpdate).Assembly.Location);
                }
                catch (Exception error) when (IsFileError(error)) { return false; }
            }
        }

        internal static string CreateStagingDirectory()
        {
            EnsureDirectory(LocalAppData);
            EnsureDirectory(Path.GetDirectoryName(StagingRoot), create: true);
            EnsureDirectory(StagingRoot, create: true);
            foreach (var previous in Directory.EnumerateDirectories(StagingRoot))
            {
                if (!IsStagingDirectory(previous) || Directory.Exists(Path.Combine(previous, "backup"))) continue;
                if (Directory.GetLastWriteTimeUtc(previous) < DateTime.UtcNow.AddDays(-1))
                    DiscardStagingDirectory(previous);
            }
            string directory = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
            EnsureDirectory(directory, create: true);
            using (new FileStream(Path.Combine(directory, "session"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return directory;
        }

        internal static void DiscardStagingDirectory(string stagingDirectory)
        {
            if (string.IsNullOrEmpty(stagingDirectory)) return;
            try
            {
                if (!IsStagingDirectory(stagingDirectory) || !Directory.Exists(stagingDirectory) ||
                    Directory.Exists(Path.Combine(stagingDirectory, "backup"))) return;
                ValidateStagingDirectory(stagingDirectory);
                DeleteStageChild(stagingDirectory, "payload");
                DeleteStageChild(stagingDirectory, "worker");
                if (Directory.GetFileSystemEntries(stagingDirectory).Length != 1) return;
                File.Delete(Path.Combine(stagingDirectory, "session"));
                Directory.Delete(stagingDirectory);
            }
            catch (Exception error) when (IsFileError(error)) { Program.LogError(error); }
        }

        internal static bool Start(string stagingDirectory)
        {
            string installed = GetInstalledExecutable();
            if (installed == null || !SamePath(installed, typeof(InstalledUpdate).Assembly.Location)) return false;
            ValidateStagingDirectory(stagingDirectory);
            ValidatePayload(Path.Combine(stagingDirectory, "payload"), installed);

            string workerDirectory = Path.Combine(stagingDirectory, "worker");
            EnsureDirectory(workerDirectory, create: true);
            foreach (var name in InstalledUpdatePackage.WorkerFiles)
                File.Copy(Path.Combine(Path.GetDirectoryName(installed), name), Path.Combine(workerDirectory, name));

            using (var parent = Process.GetCurrentProcess())
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(stagingDirectory, "ready")))
            using (var proceed = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(stagingDirectory, "proceed")))
            {
                string arguments = string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", WorkerArgument,
                    parent.Id, parent.StartTime.ToUniversalTime().Ticks);
                var worker = new ProcessStartInfo(Path.Combine(workerDirectory, ExecutableName), arguments)
                {
                    WorkingDirectory = workerDirectory,
                    UseShellExecute = false
                };
                using (var child = Process.Start(worker))
                    return child != null && ready.WaitOne(HandshakeTimeout) && !child.HasExited && proceed.Set();
            }
        }

        internal static bool TryRun(string[] args, out int exitCode)
        {
            exitCode = 0;
            if (args.Length == 0 || !string.Equals(args[0], WorkerArgument, StringComparison.Ordinal)) return false;
            exitCode = 1;
            if (args.Length != 3 ||
                !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) ||
                !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart)) return true;

            string worker = typeof(InstalledUpdate).Assembly.Location;
            string staging = Path.GetDirectoryName(Path.GetDirectoryName(worker));
            string installed = null;
            string destination = null;
            bool confirmed = false;
            bool restart = false;
            try
            {
                ValidateStagingDirectory(staging);
                EnsureDirectory(Path.Combine(staging, "worker"));
                if (!SamePath(worker, Path.Combine(staging, "worker", ExecutableName))) return true;
                installed = GetInstalledExecutable();
                if (installed == null) return true;

                using (var ready = EventWaitHandle.OpenExisting(EventName(staging, "ready")))
                using (var proceed = EventWaitHandle.OpenExisting(EventName(staging, "proceed")))
                using (var parent = Process.GetProcessById(parentId))
                {
                    if (parent.StartTime.ToUniversalTime().Ticks != parentStart ||
                        NotesProcess.GetVersion(parent, NotesProcess.CurrentAssembly, out var parentPath) != NotesProcess.CurrentVersion ||
                        !SamePath(parentPath, installed)) return true;
                    ValidatePayload(Path.Combine(staging, "payload"), installed);
                    ready.Set();
                    if (!proceed.WaitOne(HandshakeTimeout)) return true;
                    confirmed = true;
                    if (!parent.WaitForExit(30000)) throw new IOException("正在运行的小羊便签还未退出，请稍后重试。");
                }

                destination = Path.GetDirectoryName(installed);
                List<string> addedFiles;
                using (var lease = new DesktopInstance(Dispatcher.CurrentDispatcher, manualLaunch: false))
                {
                    if (!lease.IsPrimary) throw new IOException("小羊便签已重新打开，请在当前窗口重新升级。");
                    if (!SamePath(installed, GetInstalledExecutable()))
                        throw new IOException("安装位置已变更，请从当前安装位置打开小羊便签后重试。");
                    restart = true;
                    addedFiles = ReplacePayload(staging, destination);
                }
                ConfirmOrRestore(staging, destination, addedFiles, TimeSpan.FromSeconds(60),
                    DesktopInstance.MachineInstanceName, DesktopInstance.DefaultProfile);
                RefreshInstalledVersion(installed);
                exitCode = 0;
            }
            catch (Exception error) when (IsFileError(error) || error is InvalidOperationException ||
                error is Win32Exception || error is WaitHandleCannotBeOpenedException)
            {
                Program.LogError(error);
                if (confirmed)
                {
                    string backup = destination == null ? null : Path.Combine(TransactionDirectory(staging, destination), "backup");
                    bool recoveryNeeded = backup != null && Directory.Exists(backup);
                    string message = recoveryNeeded
                        ? "部分程序文件未能恢复。请保留备份目录并从官网重新安装。\n" + backup
                        : error is IOException ? error.Message : "请重新打开小羊便签后重试。";
                    DesktopDialog.Show("在线升级未完成", message);
                    if (restart && !recoveryNeeded)
                        try { StartInstalled(installed); }
                        catch (Exception launchError) when (IsFileError(launchError) || launchError is Win32Exception)
                        { Program.LogError(launchError); }
                }
            }
            finally
            {
                // The running worker holds its executable open. Remove the payload now and collect
                // the remaining worker from the next update session once the process has exited.
                if (confirmed)
                    try { DeleteStageChild(staging, "payload"); }
                    catch (Exception error) when (IsFileError(error)) { Program.LogError(error); }
            }
            return true;
        }

        private static void ConfirmOrRestore(string staging, string destination, List<string> addedFiles, TimeSpan timeout,
            string machineName, string legacyDefaultRoot)
        {
            try { StartAndConfirmInstalled(Path.Combine(destination, ExecutableName), timeout); }
            catch (Exception error) when (IsFileError(error) || error is Win32Exception || error is InvalidOperationException)
            {
                using (var lease = new DesktopInstance(Dispatcher.CurrentDispatcher, false, machineName, legacyDefaultRoot))
                    if (lease.IsPrimary) RestorePayload(staging, destination, addedFiles);
                throw new IOException("升级后的程序未能启动，请稍后重试。", error);
            }
            DeleteTransaction(staging, destination);
        }

        private static string TransactionDirectory(string stagingDirectory, string installDirectory) =>
            Path.Combine(installDirectory, ".kimnotes-update-" + Path.GetFileName(stagingDirectory));

        private static List<string> ReplacePayload(string stagingDirectory, string installDirectory)
        {
            string payload = Path.Combine(stagingDirectory, "payload");
            string transaction = TransactionDirectory(stagingDirectory, installDirectory);
            string incoming = Path.Combine(transaction, "incoming");
            string backup = Path.Combine(transaction, "backup");
            string installed = Path.Combine(installDirectory, ExecutableName);
            EnsureDirectory(installDirectory);
            ValidatePayload(payload, installed);
            foreach (string name in InstalledUpdatePackage.Files)
            {
                string destination = Path.Combine(installDirectory, name);
                if (Directory.Exists(destination))
                    throw new IOException("安装目录存在同名文件夹，请重新安装后重试。");
                if (File.Exists(destination)) EnsureFile(destination);
            }

            if (Directory.Exists(transaction) || File.Exists(transaction))
                throw new IOException("安装目录已存在本次升级的暂存文件，请稍后重试。");
            EnsureDirectory(transaction, create: true);
            var addedFiles = new List<string>();
            try
            {
                // Put temporary files and backups on the installation volume before replacing any live file.
                EnsureDirectory(incoming, create: true);
                foreach (string name in InstalledUpdatePackage.Files)
                    File.Copy(Path.Combine(payload, name), Path.Combine(incoming, name));
                EnsureDirectory(backup, create: true);
                foreach (string name in InstalledUpdatePackage.Files)
                {
                    string source = Path.Combine(incoming, name);
                    string destination = Path.Combine(installDirectory, name);
                    if (File.Exists(destination)) File.Replace(source, destination, Path.Combine(backup, name));
                    else
                    {
                        File.Move(source, destination);
                        addedFiles.Add(name);
                    }
                }
            }
            catch (Exception original) when (IsFileError(original))
            {
                RestorePayload(stagingDirectory, installDirectory, addedFiles);
                throw new IOException("升级程序文件时出错，请确认程序目录可写后重试。", original);
            }
            return addedFiles;
        }

        private static void RestorePayload(string stagingDirectory, string installDirectory, List<string> addedFiles)
        {
            string backup = Path.Combine(TransactionDirectory(stagingDirectory, installDirectory), "backup");
            bool restored = true;
            for (int index = InstalledUpdatePackage.Files.Length - 1; index >= 0; index--)
            {
                string name = InstalledUpdatePackage.Files[index];
                string destination = Path.Combine(installDirectory, name);
                string previous = Path.Combine(backup, name);
                try
                {
                    if (File.Exists(previous))
                    {
                        if (File.Exists(destination)) File.Replace(previous, destination, null);
                        else File.Move(previous, destination);
                    }
                    else if (addedFiles.Contains(name)) File.Delete(destination);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    restored = false;
                    Program.LogError(error);
                }
            }
            if (restored) DeleteTransaction(stagingDirectory, installDirectory);
        }

        private static void DeleteTransaction(string stagingDirectory, string installDirectory)
        {
            string transaction = TransactionDirectory(stagingDirectory, installDirectory);
            try
            {
                EnsureDirectory(transaction);
                foreach (string name in new[] { "backup", "incoming" })
                {
                    string directory = Path.Combine(transaction, name);
                    if (!Directory.Exists(directory)) continue;
                    EnsureDirectory(directory);
                    foreach (string file in InstalledUpdatePackage.Files)
                        File.Delete(Path.Combine(directory, file));
                    Directory.Delete(directory);
                }
                Directory.Delete(transaction);
            }
            catch (Exception error) when (IsFileError(error)) { Program.LogError(error); }
        }

        private static void ValidatePayload(string payload, string installed)
        {
            EnsureDirectory(payload);
            EnsureFile(installed);
            foreach (string name in InstalledUpdatePackage.Files) EnsureFile(Path.Combine(payload, name));
            Version current = NotesProcess.GetExecutableVersion(installed, NotesProcess.CurrentAssembly);
            Version incoming = NotesProcess.GetExecutableVersion(Path.Combine(payload, ExecutableName), NotesProcess.CurrentAssembly);
            if (current == null || incoming == null || incoming <= current)
                throw new IOException("安装程序版本与更新包不匹配，请重新检查更新。");
        }

        private static void StartInstalled(string executable)
        {
            using (var process = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false
            }))
            {
                if (process == null) throw new IOException("请从开始菜单重新打开小羊便签。");
            }
        }

        internal static string TrialId(string[] args) =>
            args.Length == 2 && args[0] == TrialArgument && Guid.TryParseExact(args[1], "N", out var id)
                ? id.ToString("N") : null;

        internal static bool ConfirmStartup(string trialId)
        {
            if (!EventWaitHandle.TryOpenExisting(EventName(trialId, "initialized"), out var initialized))
                return false;
            using (initialized)
            {
                if (!EventWaitHandle.TryOpenExisting(EventName(trialId, "accepted"), out var accepted))
                    return false;
                using (accepted)
                {
                    initialized.Set();
                    return accepted.WaitOne(HandshakeTimeout);
                }
            }
        }

        private static void StartAndConfirmInstalled(string executable, TimeSpan timeout)
        {
            string trialId = Guid.NewGuid().ToString("N");
            var start = new ProcessStartInfo(executable, TrialArgument + " " + trialId)
            {
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false
            };
            using (var initialized = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(trialId, "initialized")))
            using (var accepted = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(trialId, "accepted")))
            using (var child = Process.Start(start))
            {
                if (child == null) throw new IOException("新版便签未能启动。");
                var timer = Stopwatch.StartNew();
                while (!child.HasExited && timer.Elapsed < timeout)
                {
                    if (initialized.WaitOne(100) && !child.HasExited)
                    {
                        accepted.Set();
                        return;
                    }
                }
                // This is precisely the unacknowledged trial we launched, still behind the startup barrier.
                if (!child.HasExited)
                {
                    try { child.Kill(); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                }
                if (!child.WaitForExit(6000)) throw new IOException("新版进程未能退出，已保留升级备份。");
                throw new IOException("新版便签未完成初始化。");
            }
        }

        private static void RefreshInstalledVersion(string executable)
        {
            try
            {
                Version version = NotesProcess.GetExecutableVersion(executable, NotesProcess.CurrentAssembly);
                if (version == null) return;
                using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true))
                {
                    string location = key?.GetValue("InstallLocation") as string;
                    if (SamePath(location, Path.GetDirectoryName(executable)))
                        key.SetValue("DisplayVersion", version.ToString(version.Revision > 0 ? 4 : 3));
                }
            }
            catch (Exception error) when (IsFileError(error)) { Program.LogError(error); }
        }

        private static string GetInstalledExecutable()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return ResolveInstalledExecutable(key?.GetValue("InstallLocation") as string);
        }

        internal static string ResolveInstalledExecutable(string location)
        {
            if (string.IsNullOrWhiteSpace(location) || !Path.IsPathRooted(location)) return null;
            string directory = Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(directory, location.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                SamePath(location, Path.GetPathRoot(location))) return null;

            EnsureDirectory(directory);
            EnsureFile(Path.Combine(directory, "uninstall.exe"));
            string executable = Path.Combine(directory, ExecutableName);
            EnsureFile(executable);
            return NotesProcess.GetExecutableVersion(executable, NotesProcess.CurrentAssembly) != null ? executable : null;
        }

        private static string EventName(string directory, string suffix) =>
            @"Local\KimNotes-InstalledUpdate-" + Path.GetFileName(directory) + "-" + suffix;

        private static bool IsStagingDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) return false;
            string normalized = Path.GetFullPath(directory);
            string parent = Path.GetDirectoryName(normalized);
            return parent != null && SamePath(parent, StagingRoot) && Guid.TryParseExact(Path.GetFileName(normalized), "N", out _);
        }

        private static void ValidateStagingDirectory(string directory)
        {
            if (!IsStagingDirectory(directory)) throw new IOException("升级临时目录无效。");
            EnsureDirectory(LocalAppData);
            EnsureDirectory(Path.GetDirectoryName(StagingRoot));
            EnsureDirectory(StagingRoot);
            EnsureDirectory(directory);
            EnsureFile(Path.Combine(directory, "session"));
        }

        private static void DeleteStageChild(string stagingDirectory, string name)
        {
            string child = Path.Combine(stagingDirectory, name);
            if (!Directory.Exists(child)) return;
            EnsureDirectory(child);
            Directory.Delete(child, recursive: true);
        }

        private static void EnsureDirectory(string path, bool create = false)
        {
            if (create) Directory.CreateDirectory(path);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("升级目录无效。");
        }

        private static void EnsureFile(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("升级文件无效。");
        }

        private static bool SamePath(string first, string second) =>
            first != null && second != null && string.Equals(
                Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

        private static bool IsFileError(Exception error) => error is IOException || error is UnauthorizedAccessException ||
            error is SecurityException || error is ArgumentException || error is BadImageFormatException || error is NotSupportedException;
    }
}
