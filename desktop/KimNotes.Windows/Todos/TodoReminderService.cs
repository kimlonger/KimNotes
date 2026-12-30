using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Settings;
using Microsoft.Win32;

namespace KimNotes.Windows.Todos
{
    internal sealed class TodoReminderService : IDisposable
    {
        private readonly Action<int> showTodo;
        private readonly Func<bool> isSuppressed;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private const double Inset = 12, Gap = 8;
        private readonly List<ReminderWindow> popups = new List<ReminderWindow>();
        private readonly DispatcherTimer timer;
        private MemoryStream soundData;
        private SoundPlayer player;
        private bool started, checking, disposed;
        private bool waitingForSpace;
        private int queued;

        internal TodoReminderService(Action<int> showTodo, Func<bool> isSuppressed = null)
        {
            this.showTodo = showTodo ?? throw new ArgumentNullException(nameof(showTodo));
            this.isSuppressed = isSuppressed;
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += (sender, args) => Check();
        }

        internal void ResumeFromSuppression()
        {
            if (started && !disposed) QueueCheck();
        }

        internal void Start()
        {
            if (started || disposed) return;
            started = true;
            TodoStore.Changed += AfterStoreChange;
            SystemEvents.PowerModeChanged += OnPowerMode;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            timer.Start();
            QueueCheck();
        }

        private void OnPowerMode(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Resume) QueueCheck();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
        {
            if (args.Reason == SessionSwitchReason.SessionUnlock) QueueCheck();
        }

        private void AfterStoreChange()
        {
            if (dispatcher.CheckAccess())
            {
                CloseOtherScopeReminders();
                if (checking) return;
            }
            QueueCheck();
        }

        private void CloseOtherScopeReminders()
        {
            foreach (var popup in popups.Where(window => !window.AppliesToCurrentScope).ToArray())
                popup.Close();
        }

        private void QueueCheck()
        {
            if (dispatcher.HasShutdownStarted || Interlocked.Exchange(ref queued, 1) != 0) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref queued, 0);
                Check();
            }), DispatcherPriority.Background);
        }

        private void Check()
        {
            if (!started || checking || disposed || isSuppressed?.Invoke() == true) return;
            checking = true;
            waitingForSpace = false;
            try
            {
                CloseOtherScopeReminders();
                var due = TodoStore.TakeDue();
                // TakeDue can advance recurring tasks. Reclaim obsolete slots before
                // delivering the new occurrences, even when none are currently due.
                for (int i = popups.Count - 1; i >= 0; i--)
                {
                    var popup = popups[i];
                    var current = popup.CurrentOccurrence();
                    if (current == null) popup.Close();
                    // Editing a repeat rule can reset delivery for an unchanged time.
                    else if (due.Remove(current)) TodoStore.MarkReminded(new[] { current });
                }
                if (due.Count == 0) return;
                bool soundEnabled = InitConfig.GetConfigValue("remindMode") == "1";
                bool popupEnabled = InitConfig.UsesReminderPopup(InitConfig.GetConfigValue(InitConfig.ReminderPopupKey), soundEnabled);
                if (popupEnabled) ShowReminders(due, soundEnabled);
                else if (soundEnabled && TryDeliver(PlaySound)) TodoStore.MarkReminded(due);
            }
            catch (Exception error)
            {
                Trace.TraceWarning("Todo reminder: " + error.GetType().Name);
            }
            finally
            {
                checking = false;
                // A closed reminder queues an immediate check. Avoid polling a
                // full stack every second while an older reminder is still open.
                try { timer.Interval = waitingForSpace ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(TodoStore.NextCheckInterval(DateTime.Now)); }
                catch (Exception error)
                {
                    Trace.TraceWarning("Todo reminder schedule: " + error.GetType().Name);
                    timer.Interval = TimeSpan.FromSeconds(30);
                }
            }
        }

        private static bool TryDeliver(Action deliver)
        {
            try { deliver(); return true; }
            catch (Exception error)
            {
                Trace.TraceWarning("Todo reminder delivery: " + error.GetType().Name);
                return false;
            }
        }

        private void ShowReminders(IReadOnlyList<TodoItem> due, bool soundEnabled)
        {
            // Overflow stays in the store as not yet delivered, even across a restart.
            // A free slot triggers an immediate check of the current due items.
            var area = SystemParameters.WorkArea;
            var shown = new List<TodoItem>();
            int attempted = 0;
            double limit = Math.Max(ReminderWindow.MinimumHeight, (area.Height - 2 * Inset - Gap) / 2);
            foreach (var item in due)
            {
                double room = area.Height - 2 * Inset - popups.Sum(p => p.ActualHeight + Gap);
                if (popups.Count >= 3 || room < ReminderWindow.MinimumHeight)
                {
                    waitingForSpace = true;
                    break;
                }
                attempted++;
                if (TryDeliver(() => ShowPopup(item, Math.Min(room, limit)))) shown.Add(item);
            }
            if (attempted == 0) return;
            bool sounded = soundEnabled && TryDeliver(PlaySound);
            if (sounded) TodoStore.MarkReminded(due.Take(attempted));
            else if (shown.Count > 0) TodoStore.MarkReminded(shown);
        }

        private void ShowPopup(TodoItem item, double limit)
        {
            var popup = new ReminderWindow(item, showTodo);
            popup.MaxHeight = Math.Min(popup.MaxHeight, Math.Floor(limit));
            popups.Add(popup);
            popup.Loaded += (sender, args) => PositionPopups();
            popup.Closed += (sender, args) =>
            {
                if (!popups.Remove(popup) || disposed) return;
                PositionPopups();
                if (started && !checking) QueueCheck();
            };
            try { popup.Show(); }
            catch
            {
                popups.Remove(popup);
                throw;
            }
        }

        private void PositionPopups()
        {
            var area = SystemParameters.WorkArea;
            double bottom = area.Bottom - Inset;
            foreach (var popup in popups)
            {
                popup.Left = Math.Max(area.Left, area.Right - popup.ActualWidth - Inset);
                popup.Top = Math.Max(area.Top, bottom - popup.ActualHeight);
                bottom = popup.Top - Gap;
            }
        }

        private void PlaySound()
        {
            try
            {
                if (player == null)
                {
                    using (var source = typeof(TodoReminderService).Assembly.GetManifestResourceStream("KimNotes.remind.wav"))
                    {
                        if (source == null) { SystemSounds.Exclamation.Play(); return; }
                        var stream = new MemoryStream();
                        try
                        {
                            source.CopyTo(stream);
                            stream.Position = 0;
                            player = new SoundPlayer(stream);
                            soundData = stream;
                        }
                        catch
                        {
                            stream.Dispose();
                            throw;
                        }
                    }
                }
                player.Play();
            }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is TimeoutException)
            {
                SystemSounds.Exclamation.Play();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            if (started)
            {
                TodoStore.Changed -= AfterStoreChange;
                SystemEvents.PowerModeChanged -= OnPowerMode;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
            }
            foreach (var popup in popups.ToArray()) popup.Close();
            popups.Clear();
            player?.Dispose();
            soundData?.Dispose();
        }

        private sealed class ReminderWindow : FeatureWindow
        {
            internal const double MinimumHeight = 120;
            private readonly long scopeAtOpen = TodoStore.CurrentScopeVersion();
            private readonly (int Id, DateTime Created, DateTime? Due) occurrence;

            internal bool AppliesToCurrentScope => scopeAtOpen == TodoStore.CurrentScopeVersion();

            internal ReminderWindow(TodoItem item, Action<int> showTodo)
                : base("待办提醒", 336, 176)
            {
                occurrence = (item.Id, item.Created, item.Due);
                // Leave room for one line of text and both actions when manually resized.
                MinHeight = MinimumHeight;
                MaxHeight = 448;
                SizeToContent = SizeToContent.Height;
                ShowActivated = false;
                ShowInTaskbar = false;
                Topmost = true;
                WindowStartupLocation = WindowStartupLocation.Manual;
                var layout = new DockPanel { Margin = new Thickness(13) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
                DockPanel.SetDock(buttons, Dock.Bottom);
                layout.Children.Add(buttons);
                buttons.Children.Add(Button("完成", () =>
                {
                    var current = CurrentOccurrence();
                    if (current != null && !TodoStore.SetDone(current, true)) return;
                    Close();
                }));
                var view = Button("查看", () =>
                {
                    Close();
                    var current = FindTask();
                    if (current != null) showTodo(current.Id);
                }, true);
                view.Margin = new Thickness(6, 0, 0, 0);
                buttons.Children.Add(view);
                var description = Text(item.Text);
                description.TextWrapping = TextWrapping.Wrap;
                description.FontSize = 13.5;
                var scroll = Scroll(description);
                scroll.MaxHeight = 337;
                layout.Children.Add(scroll);
                Body.Content = layout;
            }

            internal TodoItem CurrentOccurrence()
            {
                var current = FindTask();
                return current != null && !current.Done && !current.LocalRecovery &&
                    TodoStore.SameTime(current.Due, occurrence.Due) ? current : null;
            }

            private TodoItem FindTask()
            {
                if (!AppliesToCurrentScope) return null;
                var item = TodoStore.Find(occurrence.Id);
                return item != null && TodoStore.SameTime(item.Created, occurrence.Created) ? item : null;
            }
        }
    }
}
