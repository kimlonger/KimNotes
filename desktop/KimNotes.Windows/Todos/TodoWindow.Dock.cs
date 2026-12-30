using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;

namespace KimNotes.Windows.Todos
{
    internal sealed partial class TodoWindow
    {
        private readonly DispatcherTimer dockHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        private WindowTitleDrag titleDrag;
        private NoteEdgeTab edgeTab;
        private bool hoverArmed;
        private bool? topmostBeforePreview;

        private void ConnectEdgeDock()
        {
            titleDrag = new WindowTitleDrag(this, (cursor, travel) => DockAtEdge(cursor, travel));
            dockHideTimer.Tick += (sender, args) => HideDockedPreview();
            MouseEnter += (sender, args) => dockHideTimer.Stop();
            MouseLeave += (sender, args) => ScheduleDockHide();
            Activated += (sender, args) =>
            {
                if (topmostBeforePreview.HasValue) CloseEdgeTab();
            };
            Closed += (sender, args) => CloseEdgeTab();
        }

        protected override void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
        {
            if (!args.Handled) titleDrag.Begin((UIElement)sender, args);
        }

        internal bool DockAtEdge(DrawingPoint cursor, DrawingPoint travel)
        {
            if (!InitConfig.TodoEdgeDockEnabled || !IsVisible || edgeTab != null || WindowState != WindowState.Normal) return false;
            var tab = NoteEdgeTab.TryCreate(this, cursor, travel, Title, Reveal, DesktopCardTheme.Current, "展开待办清单");
            if (tab == null) return false;

            edgeTab = tab;
            tab.FollowCardTheme();
            // A tab created under the pointer should stay collapsed until the pointer returns.
            hoverArmed = !tab.PixelBounds.Contains(cursor);
            tab.MouseEnter += (sender, args) => PreviewDocked();
            tab.MouseLeave += (sender, args) =>
            {
                hoverArmed = true;
                ScheduleDockHide();
            };
            tab.LocationChanged += (sender, args) =>
            {
                if (topmostBeforePreview.HasValue) tab.MoveNoteBeside(this, leaveTabVisible: true);
            };
            tab.Closed += (sender, args) =>
            {
                if (edgeTab != tab) return;
                edgeTab = null;
                dockHideTimer.Stop();
                EndPreview();
            };
            tab.Show();
            Hide();
            return true;
        }

        internal void Reveal()
        {
            RestoreFromEdge();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!IsVisible) Show();
            Activate();
        }

        internal void RestoreFromEdge()
        {
            if (edgeTab == null) return;
            edgeTab.ShowWindowBeside(this);
            CloseEdgeTab();
        }

        private void PreviewDocked()
        {
            dockHideTimer.Stop();
            if (edgeTab == null || !hoverArmed || IsVisible) return;
            topmostBeforePreview = Topmost;
            Topmost = true;
            edgeTab.ShowWindowBeside(this, leaveTabVisible: true);
        }

        private void ScheduleDockHide()
        {
            if (edgeTab == null || !IsVisible) return;
            dockHideTimer.Stop();
            dockHideTimer.Start();
        }

        internal void CollapseHoverPreview()
        {
            dockHideTimer.Stop();
            if (!topmostBeforePreview.HasValue || !IsVisible) return;
            Hide();
            EndPreview();
        }

        private void HideDockedPreview()
        {
            dockHideTimer.Stop();
            if (edgeTab == null || !IsVisible || IsMouseOver || edgeTab.IsMouseOver || IsActive) return;
            Hide();
            EndPreview();
        }

        private void CloseEdgeTab()
        {
            dockHideTimer.Stop();
            var tab = edgeTab;
            edgeTab = null;
            tab?.Close();
            EndPreview();
        }

        private void EndPreview()
        {
            if (!topmostBeforePreview.HasValue) return;
            bool wasTopmost = topmostBeforePreview.Value;
            topmostBeforePreview = null;
            Topmost = wasTopmost;
        }
    }
}
