using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KimNotes.Windows.Settings;

namespace KimNotes.Windows.Presentation
{
    internal sealed class DesktopDialog : CardWindow, ISoftwareSurfaceWindow
    {
        private bool? decision;

        private DesktopDialog(string title, FrameworkElement content, string confirmLabel, bool destructive,
            string alternateLabel = null, bool useNoteFrame = false) : base(title, useNoteFrame)
        {
            Width = 376;
            MinHeight = 0;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;

            var layout = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            layout.Children.Add(content);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var confirm = FeatureWindow.Button(confirmLabel ?? "确定", Accept, primary: !destructive);
            confirm.MinWidth = 76;
            Button initialFocus = confirm;
            if (confirmLabel != null)
            {
                var cancel = FeatureWindow.Button(alternateLabel ?? "取消", () =>
                {
                    decision = false;
                    Close();
                });
                cancel.MinWidth = 76;
                cancel.Margin = new Thickness(0, 0, 8, 0);
                buttons.Children.Add(cancel);
                initialFocus = cancel;
            }
            if (destructive)
            {
                confirm.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.DangerTint);
                confirm.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Danger);
                confirm.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.Danger);
            }
            buttons.Children.Add(confirm);
            layout.Children.Add(buttons);
            Body.Children.Add(layout);

            initialFocus.IsDefault = true;
            Loaded += (sender, args) => initialFocus.Focus();
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                Close();
            };
        }

        internal static void Show(string title, string message, Window owner = null)
        {
            var dispatcher = owner?.Dispatcher ?? Application.Current?.Dispatcher;
            if (!CanPresent(dispatcher)) return;

            Action show = () =>
            {
                if (CanPresent(dispatcher)) new DesktopDialog(title, MessageContent(message), null, false).Present(owner);
            };
            if (dispatcher.CheckAccess()) show();
            else dispatcher.BeginInvoke(show);
        }

        internal static bool Confirm(Window owner, string title, string message, string confirmLabel, bool destructive = false)
        {
            var dispatcher = owner?.Dispatcher ?? Application.Current?.Dispatcher;
            if (!CanPresent(dispatcher)) return false;

            Func<bool> show = () => CanPresent(dispatcher) &&
                new DesktopDialog(title, MessageContent(message), confirmLabel, destructive,
                    useNoteFrame: owner?.Content is WindowFrame { UsesNoteFrame: true }).Present(owner) == true;
            try { return dispatcher.CheckAccess() ? show() : dispatcher.Invoke(show); }
            catch (OperationCanceledException) when (!CanPresent(dispatcher)) { return false; }
        }

        internal static bool? Choose(Window owner, string title, FrameworkElement content, string confirmLabel, string alternateLabel)
        {
            if (!CanPresent(owner.Dispatcher)) return null;
            return new DesktopDialog(title, content, confirmLabel, false, alternateLabel) { Width = 368 }.Present(owner);
        }

        private static ScrollViewer MessageContent(string message) => new ScrollViewer
        {
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 22 },
            MaxHeight = 210,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        private bool? Present(Window requestedOwner)
        {
            var owner = requestedOwner ?? Application.Current?.Windows.OfType<Window>()
                .FirstOrDefault(window => window.IsActive && !(window is DesktopDialog));
            bool blockOwner = owner != null && owner.IsLoaded && owner.IsVisible && owner.IsEnabled &&
                owner.WindowState != WindowState.Minimized;
            if (blockOwner)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            // A private frame keeps only the source window blocked. Other cards stay interactive.
            var frame = new DispatcherFrame();
            Closed += (sender, args) => frame.Continue = false;
            try
            {
                if (blockOwner) owner.SetCurrentValue(IsEnabledProperty, false);
                base.Show();
                if (IsVisible) Dispatcher.PushFrame(frame);
                return decision;
            }
            finally
            {
                if (blockOwner) owner.SetCurrentValue(IsEnabledProperty, true);
                if (IsVisible && CanPresent(Dispatcher)) Close();
            }
        }

        private void Accept()
        {
            decision = true;
            Close();
        }

        private static bool CanPresent(Dispatcher dispatcher) => dispatcher != null &&
            !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished;
    }
}
