using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace KimNotes.Windows.Runtime
{
    internal static class NotesProcess
    {
        private const string ProductName = "小羊便签";
        private const string LegacyAssembly = "KimNotes";
        private const string LegacyExitSignal = "KimNotes_RestartSignal";
        private const uint TokenQuery = 0x0008;
        private const int ExitTimeout = 2000;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private static readonly Version MachineProtocolVersion = new Version(1, 4, 26, 1);

        internal static Version CurrentVersion => typeof(NotesProcess).Assembly.GetName().Version;
        internal static string CurrentAssembly => typeof(NotesProcess).Assembly.GetName().Name;
        internal static Version FileVersionOf(string path) => VersionOf(FileVersionInfo.GetVersionInfo(path));
        private static Version VersionOf(FileVersionInfo file) =>
            new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart, file.FilePrivatePart);

        internal static bool IsPackagedExecutable(string path) =>
            string.Equals(Path.GetFileName(path), "KimNotes.exe", StringComparison.OrdinalIgnoreCase);

        internal static Version GetVersion(Process process, string expectedAssembly, out string executablePath)
        {
            executablePath = null;
            using (var current = Process.GetCurrentProcess())
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (process.Id == current.Id || process.SessionId != current.SessionId || process.HasExited) return null;
                if (!OpenProcessToken(process.SafeHandle, TokenQuery, out var token))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                using (token)
                using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    if (!Equals(owner.User, identity.User)) return null;
            }

            var image = new StringBuilder(32768);
            int length = image.Capacity;
            if (!QueryFullProcessImageName(process.SafeHandle, 0, image, ref length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            executablePath = image.ToString();
            return GetExecutableVersion(executablePath, expectedAssembly);
        }

        internal static Version GetExecutableVersion(string path, string expectedAssembly)
        {
            if (!string.Equals(FileVersionInfo.GetVersionInfo(path).ProductName, ProductName, StringComparison.Ordinal))
                return null;
            var assembly = AssemblyName.GetAssemblyName(path);
            return string.Equals(assembly.Name, expectedAssembly, StringComparison.OrdinalIgnoreCase) ? assembly.Version : null;
        }

        internal static bool CloseLegacyVersions(bool manualLaunch)
        {
            var processes = Process.GetProcessesByName(LegacyAssembly)
                .Concat(Process.GetProcessesByName(CurrentAssembly)).ToArray();
            try
            {
                var winForms = new List<Process>();
                using (var current = Process.GetCurrentProcess())
                using (var user = WindowsIdentity.GetCurrent())
                {
                    foreach (var process in processes)
                    {
                        if (process.Id == current.Id) continue;
                        switch (InspectRunningVersion(process, current.SessionId, user.User))
                        {
                            case LegacyProcessRole.LocalWinForms:
                                if (!manualLaunch) return false;
                                winForms.Add(process);
                                break;
                            case LegacyProcessRole.OtherDesktop:
                                return false;
                        }
                    }
                }
                if (winForms.Count != 0) TrySignalLegacyExit();
                foreach (var process in winForms)
                    if (!process.WaitForExit(ExitTimeout)) return false;
                return true;
            }
            catch (Exception error) when (error is Win32Exception || error is IOException || error is UnauthorizedAccessException ||
                error is ManagementException || error is System.Runtime.InteropServices.COMException || error is System.Security.SecurityException)
            {
                Program.LogError(error);
                return false;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }

        private enum LegacyProcessRole { Ignore, LocalWinForms, OtherDesktop }

        private static LegacyProcessRole InspectRunningVersion(Process process, int currentSession, SecurityIdentifier user)
        {
            // A limited query handle can identify an older desktop in a different Windows
            // session. Only an older WinForms desktop owned by this user may be signalled.
            using (var handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id))
            {
                if (handle.IsInvalid)
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == 87) return LegacyProcessRole.Ignore; // exited after enumeration
                    throw new Win32Exception(code);
                }
                var image = new StringBuilder(32768);
                int length = image.Capacity;
                if (!QueryFullProcessImageName(handle, 0, image, ref length))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                string path = image.ToString();
                var file = FileVersionInfo.GetVersionInfo(path);
                if (file.ProductName != ProductName) return LegacyProcessRole.Ignore;
                AssemblyName assembly;
                try { assembly = AssemblyName.GetAssemblyName(path); }
                catch (BadImageFormatException) { return LegacyProcessRole.Ignore; }
                if (string.Equals(assembly.Name, CurrentAssembly, StringComparison.OrdinalIgnoreCase))
                {
                    if (VersionOf(file) >= MachineProtocolVersion || IsUpdateHelper(path, process.Id)) return LegacyProcessRole.Ignore;
                    return LegacyProcessRole.OtherDesktop;
                }
                if (!string.Equals(assembly.Name, LegacyAssembly, StringComparison.OrdinalIgnoreCase)) return LegacyProcessRole.Ignore;
                if (assembly.Version > CurrentVersion || process.SessionId != currentSession) return LegacyProcessRole.OtherDesktop;
                if (!OpenProcessToken(handle, TokenQuery, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error());
                using (token)
                using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    return Equals(owner.User, user) ? LegacyProcessRole.LocalWinForms : LegacyProcessRole.OtherDesktop;
            }
        }

        private static bool IsUpdateHelper(string path, int processId)
        {
            if (!IsPackagedExecutable(path)) return false;
            var directory = new FileInfo(path).Directory;
            string expected;
            if (string.Equals(directory?.Name, "worker", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(directory.Parent?.Name, "N", out _) &&
                string.Equals(directory.Parent.Parent?.Name, "UpdateStaging", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(directory.Parent.Parent.Parent?.Name, "KimNotes", StringComparison.OrdinalIgnoreCase))
                expected = "--apply-installed-update";
            else if (string.Equals(directory?.Name, "handoff", StringComparison.OrdinalIgnoreCase))
                expected = DesktopInstance.PrepareInstallArgument;
            else return false;

            // Merely running a normal desktop out of a folder named "worker" or "handoff"
            // must not exempt it. Its first argument selects the non-UI entry point.
            using (var entry = new ManagementObject("Win32_Process.Handle='" + processId + "'"))
            {
                string commandLine = entry.GetPropertyValue("CommandLine") as string;
                if (string.IsNullOrEmpty(commandLine)) return false;
                var args = CommandLineToArgvW(commandLine, out int count);
                if (args == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                try { return count >= 2 && Marshal.PtrToStringUni(Marshal.ReadIntPtr(args, IntPtr.Size)) == expected; }
                finally { LocalFree(args); }
            }
        }

        private static void TrySignalLegacyExit()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(LegacyExitSignal, out var signal))
                    using (signal) signal.Set();
            }
            catch (UnauthorizedAccessException error) { Program.LogError(error); }
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr value);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    }
}
