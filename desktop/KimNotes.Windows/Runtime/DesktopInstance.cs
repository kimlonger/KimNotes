using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Threading;
using KimNotes.utils;

namespace KimNotes.Windows.Runtime
{
    internal sealed class DesktopInstance : IDisposable
    {
        internal const string StartupArgument = "--startup";
        internal const string PrepareInstallArgument = "--prepare-install";
        internal const string SaveBeforeSwitchMessage =
            "旧版小羊便签尚未确认保存并退出。请在旧版完成输入、处理保存提示，从托盘退出后再打开新版。";
        private static readonly TimeSpan ReplacementTimeout = TimeSpan.FromSeconds(2);
        internal const string MachineInstanceName = @"Global\KimNotesWpf-Desktop";
        internal static string DefaultProfile => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KimNotes");
        private readonly List<InstanceLease> leases = new List<InstanceLease>();
        internal bool IsPrimary { get; }
        internal string StartupMessage { get; }
        internal event Action ActivateRequested;
        internal event Func<Func<bool>, bool> ReplaceRequested;

        internal DesktopInstance(Dispatcher dispatcher, bool manualLaunch)
            : this(dispatcher, manualLaunch, MachineInstanceName, DefaultProfile) { }

        internal DesktopInstance(Dispatcher dispatcher, bool manualLaunch, string machineName, string legacyDefaultRoot)
        {
            try
            {
                foreach (string name in InstanceNames(machineName, legacyDefaultRoot))
                {
                    var lease = new InstanceLease(name, dispatcher, manualLaunch,
                        () => ActivateRequested?.Invoke(),
                        confirm => name == machineName && ReplaceRequested?.Invoke(confirm) == true);
                    leases.Add(lease);
                    if (!lease.IsPrimary)
                    {
                        StartupMessage = lease.StartupMessage;
                        Dispose();
                        return;
                    }
                }
                IsPrimary = true;
            }
            catch (UnauthorizedAccessException)
            {
                Dispose();
                if (manualLaunch) StartupMessage = "另一会话中的小羊便签仍在运行，请先保存并退出后再试。";
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static IEnumerable<string> InstanceNames(string machineName, string legacyDefaultRoot)
        {
            // Reserve the previous release's names as well so old launchers see the current desktop.
            yield return machineName;
            string standard = ProfileName(legacyDefaultRoot);
            yield return standard;
            string current = ProfileName(Storage.Root);
            if (current != standard) yield return current;
        }

        internal static bool UsesLegacyProfile(string root) =>
            string.Equals(Path.GetFullPath(root).TrimEnd('\\'), DefaultProfile, StringComparison.OrdinalIgnoreCase);

        private static string ProfileName(string root)
        {
            string identity = Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant();
            using (var algorithm = SHA256.Create())
            {
                string hash = BitConverter.ToString(algorithm.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "");
                return @"Local\KimNotesWpf-" + hash;
            }
        }

        internal static bool TryCloseForInstall(string targetExecutable) =>
            TryCloseForInstall(targetExecutable, MachineInstanceName, DefaultProfile);

        internal static bool TryCloseForInstall(string targetExecutable, string machineName, string legacyDefaultRoot)
        {
            try
            {
                if (!NotesProcess.IsPackagedExecutable(targetExecutable)) return false;
                string target = Path.GetFullPath(targetExecutable);
                if (!File.Exists(target)) return true;
                if (NotesProcess.GetExecutableVersion(target, NotesProcess.CurrentAssembly) == null) return false;

                foreach (string name in InstanceNames(machineName, legacyDefaultRoot))
                    if (!CloseForInstall(name, target)) return false;
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException ||
                error is Win32Exception || error is IOException || error is BadImageFormatException ||
                error is UnauthorizedAccessException || error is WaitHandleCannotBeOpenedException)
            {
                Program.LogError(error);
                return false;
            }
        }

        private static bool CloseForInstall(string name, string target)
        {
            using (var launch = new Mutex(false, name + "-launch"))
            {
                if (!TryOwn(launch, TimeSpan.Zero)) return false;
                try
                {
                    if (!Mutex.TryOpenExisting(name, out var owner)) return true;
                    using (owner)
                    {
                        int processId = MutexOwner.FindProcessId(owner);
                        if (TryOwn(owner, TimeSpan.Zero))
                        {
                            owner.ReleaseMutex();
                            return true;
                        }
                        if (processId == 0) return false;
                        using (var process = Process.GetProcessById(processId))
                        {
                            if (NotesProcess.GetVersion(process, NotesProcess.CurrentAssembly, out var ownerPath) == null ||
                                !string.Equals(Path.GetFullPath(ownerPath), target, StringComparison.OrdinalIgnoreCase) ||
                                !EventWaitHandle.TryOpenExisting(name + "-replace", out var signal)) return false;
                            using (signal)
                            {
                                if (!TryReplaceCooperatively(name, owner, signal)) return false;
                                try { return process.WaitForExit((int)ReplacementTimeout.TotalMilliseconds); }
                                finally { owner.ReleaseMutex(); }
                            }
                        }
                    }
                }
                finally { launch.ReleaseMutex(); }
            }
        }

        private static RegisteredWaitHandle Listen(EventWaitHandle signal, Dispatcher dispatcher, Action action) =>
            ThreadPool.RegisterWaitForSingleObject(signal, (state, timedOut) =>
                dispatcher.BeginInvoke(action), null, Timeout.Infinite, false);

        private static bool TryOwn(Mutex target, TimeSpan timeout)
        {
            try { return target.WaitOne(timeout); }
            catch (AbandonedMutexException) { return true; }
        }

        private static bool RequestReplacement(string name, Mutex owner, EventWaitHandle activation, out string message)
        {
            message = SaveBeforeSwitchMessage;
            int ownerId = MutexOwner.FindProcessId(owner);
            if (TryOwn(owner, TimeSpan.Zero)) { message = null; return true; }
            if (ownerId == 0) return false;
            try
            {
                using (var process = Process.GetProcessById(ownerId))
                {
                    var version = NotesProcess.GetVersion(process, NotesProcess.CurrentAssembly, out var ownerPath);
                    if (version != null)
                    {
                        EventWaitHandle.TryOpenExisting(name + "-replace", out var signal);
                        using (signal)
                        {
                            string currentPath = typeof(DesktopInstance).Assembly.Location;
                            int order = version.CompareTo(NotesProcess.CurrentVersion);
                            if (order == 0)
                                order = NotesProcess.FileVersionOf(ownerPath).CompareTo(NotesProcess.FileVersionOf(currentPath));
                            if (order > 0 || (order == 0 && signal != null && !ShouldReplaceSameVersion(currentPath, ownerPath)))
                            {
                                activation.Set();
                                message = null;
                                return TryOwn(owner, TimeSpan.Zero);
                            }
                            if (signal != null && TryReplaceCooperatively(name, owner, signal))
                            {
                                bool exited = false;
                                try
                                {
                                    exited = process.WaitForExit((int)ReplacementTimeout.TotalMilliseconds);
                                    if (!exited) return false;
                                    message = null;
                                    return true;
                                }
                                finally { if (!exited) owner.ReleaseMutex(); }
                            }
                        }
                    }
                }
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException ||
                error is Win32Exception || error is IOException || error is BadImageFormatException || error is UnauthorizedAccessException)
            {
                Program.LogError(error);
            }
            if (!TryOwn(owner, TimeSpan.Zero)) return false;
            message = null;
            return true;
        }

        internal static bool ShouldReplaceSameVersion(string executablePath, string ownerPath) =>
            NotesProcess.IsPackagedExecutable(executablePath) &&
            !string.Equals(Path.GetFullPath(executablePath), Path.GetFullPath(ownerPath), StringComparison.OrdinalIgnoreCase);

        private static bool TryReplaceCooperatively(string name, Mutex owner, EventWaitHandle signal)
        {
            using (var permission = new EventWaitHandle(true, EventResetMode.AutoReset, name + "-replace-permission", out bool created))
            using (var refused = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-replace-refused"))
            {
                if (!created) return false;
                signal.Set();
                int result;
                try { result = WaitHandle.WaitAny(new WaitHandle[] { owner, refused }, ReplacementTimeout); }
                catch (AbandonedMutexException error) when (error.MutexIndex == 0) { return true; }
                if (result == 0) return true;
                // Claim the permission back on timeout. If the old instance has already
                // claimed it, wait for its shutdown to release the shared data directory.
                return result == WaitHandle.WaitTimeout && !permission.WaitOne(0) && TryOwn(owner, ReplacementTimeout);
            }
        }

        public void Dispose()
        {
            for (int i = leases.Count - 1; i >= 0; i--) leases[i].Dispose();
            leases.Clear();
        }

        private sealed class InstanceLease : IDisposable
        {
            private readonly Mutex mutex;
            private readonly EventWaitHandle activation;
            private readonly EventWaitHandle replacement;
            private readonly RegisteredWaitHandle activationListener;
            private readonly RegisteredWaitHandle replacementListener;
            private bool replacementAccepted;
            internal bool IsPrimary { get; }
            internal string StartupMessage { get; }

            internal InstanceLease(string name, Dispatcher dispatcher, bool manualLaunch, Action activate,
                Func<Func<bool>, bool> replace)
            {
                using (var launch = new Mutex(false, name + "-launch"))
                {
                    // Allow only one launch to request a replacement at a time.
                    if (!TryOwn(launch, TimeSpan.Zero)) return;
                    try
                    {
                        activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
                        mutex = new Mutex(false, name);
                        IsPrimary = TryOwn(mutex, TimeSpan.Zero);
                        if (!IsPrimary)
                        {
                            if (!manualLaunch) return;
                            IsPrimary = RequestReplacement(name, mutex, activation, out var message);
                            StartupMessage = message;
                            if (!IsPrimary) return;
                        }

                        replacement = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-replace");
                        activationListener = Listen(activation, dispatcher, activate);
                        replacementListener = Listen(replacement, dispatcher, () => AcceptReplacement(name, replace));
                    }
                    catch
                    {
                        Dispose();
                        throw;
                    }
                    finally { launch.ReleaseMutex(); }
                }
            }

            private void AcceptReplacement(string name, Func<Func<bool>, bool> replace)
            {
                if (replacementAccepted) return;
                if (!EventWaitHandle.TryOpenExisting(name + "-replace-permission", out var permission)) return;
                using (permission)
                {
                    if (!EventWaitHandle.TryOpenExisting(name + "-replace-refused", out var refused)) return;
                    using (refused)
                    {
                        replacementAccepted = replace(() => permission.WaitOne(0));
                        if (!replacementAccepted) refused.Set();
                    }
                }
            }

            public void Dispose()
            {
                replacementListener?.Unregister(null);
                activationListener?.Unregister(null);
                replacement?.Dispose();
                activation?.Dispose();
                if (IsPrimary) mutex.ReleaseMutex();
                mutex?.Dispose();
            }
        }
    }
}
