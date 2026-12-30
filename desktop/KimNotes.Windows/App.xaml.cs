using System;
using System.Linq;
using System.Windows;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Runtime;

namespace KimNotes.Windows
{
    public partial class App : Application
    {
        private DesktopRuntime runtime;
        private DesktopInstance instance;

        protected override void OnStartup(StartupEventArgs e)
        {
            MemoryReclaimer.ConfigureRendering(e.Args);
            base.OnStartup(e);
            if (e.Args.Length > 0 && string.Equals(e.Args[0], DesktopInstance.PrepareInstallArgument, StringComparison.Ordinal))
            {
                Shutdown(e.Args.Length == 2 && DesktopInstance.TryCloseForInstall(e.Args[1]) ? 0 : 1);
                return;
            }
            if (InstalledUpdate.TryRun(e.Args, out int updateExitCode))
            {
                Shutdown(updateExitCode);
                return;
            }
            string trialId = InstalledUpdate.TrialId(e.Args);
            DispatcherUnhandledException += (sender, error) =>
            {
                Program.LogError(error.Exception);
                error.Handled = true;
                DesktopDialog.Show("小羊便签发生错误", error.Exception.Message);
            };
            try
            {
                bool manualLaunch = !e.Args.Contains(DesktopInstance.StartupArgument, StringComparer.OrdinalIgnoreCase);
                instance = new DesktopInstance(Dispatcher, manualLaunch && trialId == null);
                if (!instance.IsPrimary)
                {
                    if (instance.StartupMessage != null) DesktopDialog.Show("无法切换到此版本", instance.StartupMessage);
                    Shutdown();
                    return;
                }
                if (!NotesProcess.CloseLegacyVersions(manualLaunch && trialId == null))
                {
                    if (manualLaunch && trialId == null)
                        DesktopDialog.Show("无法切换到此版本", DesktopInstance.SaveBeforeSwitchMessage);
                    Shutdown(manualLaunch ? 1 : 0);
                    return;
                }
                runtime = new DesktopRuntime(this);
                instance.ActivateRequested += runtime.RecallFromLaunch;
                instance.ReplaceRequested += runtime.Replace;
                runtime.Start(manualLaunch);
                if (trialId != null && !InstalledUpdate.ConfirmStartup(trialId))
                {
                    Shutdown(1);
                    return;
                }
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(InstalledUpdate.CleanPreviousInstallations));
            }
            catch (Exception error)
            {
                Program.LogError(error);
                if (trialId == null) DesktopDialog.Show("无法启动小羊便签", error.Message);
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { runtime?.Dispose(); }
            finally { instance?.Dispose(); }
            base.OnExit(e);
        }
    }
}
