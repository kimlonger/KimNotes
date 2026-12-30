using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.Windows.Runtime;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        private Popup formatPopup;
        private bool formatMovePending;
        private MenuItem copyMenuItem;
        private MenuItem pasteMenuItem;
        private MenuItem cutMenuItem;
        private MenuItem translateMenuItem;
        private double textPanelTop;
        private bool keepLineFormat;
        private NoteListStyle? recentListStyle;
        private string appliedDefaultListStyle;

        private void ConnectFormattingPanel()
        {
            // Keep the panel and its position when the note is minimized or docked.
            void SyncVisibility()
            {
                if (formatPopup == null) return;
                formatPopup.IsOpen = IsVisible && WindowState != WindowState.Minimized;
                // A docked note can be resized on another monitor before it is shown.
                if (!formatPopup.IsOpen && formatPopup.Placement == PlacementMode.Custom)
                    formatPopup.PlacementRectangle = Rect.Empty;
            }
            StateChanged += (sender, args) => SyncVisibility();
            IsVisibleChanged += (sender, args) => SyncVisibility();
            Closed += (sender, args) => CloseFormatPanel();
        }

        private void FollowFormatPanel(object sender, EventArgs args)
        {
            if (formatMovePending || formatPopup is not { IsOpen: true, Placement: PlacementMode.Custom }) return;
            formatMovePending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                formatMovePending = false;
                if (formatPopup is not { IsOpen: true, Placement: PlacementMode.Custom } ||
                    !IsVisible || WindowState == WindowState.Minimized || !NoteFrame.IsLoaded) return;

                // WPF keeps an open Popup's visual tree at its original DPI even
                // after repositioning its HWND. Reattach the same controls only
                // when crossing between scales. A detached panel stays put.
                var anchor = FormatAnchor.PointToScreen(new Point());
                var display = new System.Drawing.Point((int)anchor.X, (int)anchor.Y);
                if (formatPopup.Child is Visual panel &&
                    !VisualTreeHelper.GetDpi(panel).Equals(NotePlacement.DpiAt(display, NoteFrame)))
                {
                    formatPopup.IsOpen = false;
                    formatPopup.PlacementRectangle = Rect.Empty;
                    formatPopup.IsOpen = true;
                    return;
                }

                // Both rectangles mean the same target. Toggle to reposition
                // without recreating the popup on ordinary moves or resizes.
                formatPopup.PlacementRectangle = formatPopup.PlacementRectangle.IsEmpty
                    ? new Rect(FormatAnchor.RenderSize) : Rect.Empty;
            }));
        }

        private bool CanOpenEditorMenu() => !Editor.IsReadOnly && ImageContainer(selectedImage) == null;

        private ContextMenu CreateEditorMenu()
        {
            // Allow normal editing commands to route to the editor, independently of this menu.
            Editor.ContextMenuOpening += (sender, args) => { if (!CanOpenEditorMenu()) args.Handled = true; };
            void RunEditorCommand(RoutedUICommand command)
            {
                Editor.Focus();
                try { if (command.CanExecute(null, Editor)) command.Execute(null, Editor); }
                catch (ExternalException error) { ReportClipboardUnavailable(error); }
            }
            void Open() => Dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(() => { if (IsActive) OpenFormatPanel(true); }));
            var menu = DesktopTrayMenu.CreateGrouped(
                new (string, Action)[]
                {
                    ("复制", () => RunEditorCommand(ApplicationCommands.Copy)),
                    ("粘贴", () => RunEditorCommand(ApplicationCommands.Paste)),
                    ("剪切", () => RunEditorCommand(ApplicationCommands.Cut))
                },
                new (string, Action)[]
                {
                    ("文本格式", Open),
                    ("选中翻译", TranslateSelection)
                });
            copyMenuItem = (MenuItem)menu.Items[0];
            pasteMenuItem = (MenuItem)menu.Items[1];
            cutMenuItem = (MenuItem)menu.Items[2];
            translateMenuItem = (MenuItem)menu.Items[5];
            AutomationProperties.SetName(menu, "正文菜单");
            menu.Opened += (sender, args) => { if (workspace != null) ApplyCardTheme(); };
            return menu;
        }

        private ContextMenu PrepareEditorMenu(PlacementMode placement)
        {
            var menu = Editor.ContextMenu;
            copyMenuItem.IsEnabled = ApplicationCommands.Copy.CanExecute(null, Editor);
            try { pasteMenuItem.IsEnabled = ApplicationCommands.Paste.CanExecute(null, Editor); }
            catch (ExternalException) { pasteMenuItem.IsEnabled = false; }
            cutMenuItem.IsEnabled = ApplicationCommands.Cut.CanExecute(null, Editor);
            translateMenuItem.IsEnabled = CanTranslate(Editor.Selection.Text);
            var caret = Editor.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
            textPanelTop = placement == PlacementMode.MousePoint ? Mouse.GetPosition(NoteFrame).Y
                : caret.IsEmpty ? 0 : Editor.TranslatePoint(caret.TopLeft, NoteFrame).Y;
            menu.PlacementTarget = NoteFrame;
            menu.Placement = PlacementMode.Custom;
            menu.CustomPopupPlacementCallback = (size, note, offset) => PlaceBesideNote(size, note, textPanelTop);
            return menu;
        }

        private static Rect RelativeWorkArea(FrameworkElement anchor, Size size)
        {
            // WPF popup placement uses screen pixels, whereas Thumb reports movement in DIPs.
            var start = anchor.PointToScreen(new Point());
            var end = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
            var bounds = new System.Drawing.Rectangle((int)start.X, (int)start.Y,
                Math.Max(1, (int)Math.Round(end.X - start.X)), Math.Max(1, (int)Math.Round(end.Y - start.Y)));
            var screen = System.Windows.Forms.Screen.FromRectangle(bounds).WorkingArea;
            return new Rect((screen.Left - start.X) * size.Width / bounds.Width,
                (screen.Top - start.Y) * size.Height / bounds.Height,
                screen.Width * size.Width / bounds.Width, screen.Height * size.Height / bounds.Height);
        }

        private CustomPopupPlacement[] PlaceBesideNote(Size panel, Size note, double top)
        {
            double scale = note.Height / Math.Max(1, NoteFrame.ActualHeight);
            var point = FormatPanelPosition(panel, note, RelativeWorkArea(NoteFrame, note), top * scale, 6 * scale);
            return new[] { new CustomPopupPlacement(point, PopupPrimaryAxis.Vertical) };
        }

        private CustomPopupPlacement[] PlaceFormatPanel(Size panel, Size target, Point offset)
        {
            var origin = NoteFrame.PointToScreen(new Point());
            var anchor = FormatAnchor.PointToScreen(new Point());
            var end = NoteFrame.PointToScreen(new Point(NoteFrame.ActualWidth, NoteFrame.ActualHeight));
            var note = new Size(end.X - origin.X, end.Y - origin.Y);
            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)anchor.X, (int)anchor.Y)).WorkingArea;
            var area = new Rect(work.Left - origin.X, work.Top - origin.Y, work.Width, work.Height);
            var point = FormatPanelPosition(panel, note, area, 0, 6 * VisualTreeHelper.GetDpi(NoteFrame).DpiScaleX);
            return new[] { new CustomPopupPlacement(point + (origin - anchor), PopupPrimaryAxis.Vertical) };
        }

        private static Point FormatPanelPosition(Size panel, Size note, Rect work, double top, double gap)
        {
            double right = note.Width + gap, left = -gap - panel.Width;
            double x = right + panel.Width <= work.Right ? right :
                left >= work.Left ? left : work.Right - note.Width >= -work.Left ? right : left;
            return ClampPanel(panel, work, x, top);
        }

        private static Point ClampPanel(Size panel, Rect work, double x, double y) =>
            new Point(Math.Max(work.Left, Math.Min(x, work.Right - panel.Width)),
                Math.Max(work.Top, Math.Min(y, work.Bottom - panel.Height)));

        private void ShowFormatChoices(object sender, MouseButtonEventArgs args)
        {
            args.Handled = true;
            OpenFormatPanel(false);
        }

        private NoteFormatPanel CreateFormatPanel()
        {
            var document = Editor.Document;
            var theme = NoteTheme.All[themeId];
            bool CanEdit() => Editor.Document == document && CanOpenEditorMenu() && !replacingDocument && !composing;
            void Edit(string action, string value)
            {
                if (!CanEdit()) return;
                typingEnd = NoteFormatting.FormatText(Editor, theme, action, value);
                Editor.SetColorView(action == "color");
                typingStyle = typingEnd?.Parent is Run run && run.NextInline != null
                    ? new NoteFormatting.TypingStyle(run) : null;
                RefreshFormattingSelection();
            }
            void List(NoteListStyle? style)
            {
                if (!CanEdit()) return;
                ApplyList(style);
            }
            var panel = new NoteFormatPanel(Editor, theme, Edit, List, () =>
            {
                CloseFormatPanel();
                Editor.Focus();
            });
            panel.KeepFormatSwitch.IsChecked = keepLineFormat;
            panel.KeepFormatSwitch.Click += (sender, args) =>
            {
                keepLineFormat = panel.KeepFormatSwitch.IsChecked == true;
                Editor.Focus();
            };
            return panel;
        }

        private void OpenFormatPanel(bool fromMenu)
        {
            if (!IsVisible || Editor.IsReadOnly || selectedImage != null || composing) return;
            HideMorePanel();
            CloseToolsPopup();
            Editor.Focus();
            if (formatPopup == null)
            {
                formatPopup = new Popup
                {
                    StaysOpen = true, AllowsTransparency = true,
                    PlacementTarget = FormatAnchor, Placement = PlacementMode.Custom,
                    CustomPopupPlacementCallback = PlaceFormatPanel
                };
                formatPopup.Closed += (sender, args) =>
                {
                    if (!((Popup)sender).IsOpen) Presentation.MemoryReclaimer.SurfacesReleased();
                };
                SetFormatContent(formatPopup);
                LocationChanged += FollowFormatPanel;
                SizeChanged += FollowFormatPanel;
                DpiChanged += FollowFormatPanel;
            }
            formatPopup.IsOpen = true;
            if (fromMenu && !Editor.IsMouseOver)
                formatPopup.Child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        private void SetFormatContent(Popup popup)
        {
            var panel = CreateFormatPanel();
            popup.Child = panel;
            panel.DragHandle.DragDelta += (sender, args) =>
            {
                if (!popup.IsOpen) return;
                var size = panel.RenderSize;
                var move = ClampPanel(size, RelativeWorkArea(panel, size), args.HorizontalChange, args.VerticalChange);
                // After dragging, anchor to the visible panel. The note can move or resize independently.
                var target = panel.PointToScreen(move);
                var dpi = VisualTreeHelper.GetDpi(panel);
                popup.Placement = PlacementMode.Absolute;
                popup.HorizontalOffset = target.X / dpi.DpiScaleX;
                popup.VerticalOffset = target.Y / dpi.DpiScaleY;
            };
            panel.KeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                Editor.Focus();
            };
        }

        private void CloseFormatPanel()
        {
            if (formatPopup == null) return;
            LocationChanged -= FollowFormatPanel;
            SizeChanged -= FollowFormatPanel;
            DpiChanged -= FollowFormatPanel;
            var popup = formatPopup;
            formatPopup = null;
            popup.IsOpen = false;
            popup.Child = null;
            popup.PlacementTarget = null;
        }
    }
}
