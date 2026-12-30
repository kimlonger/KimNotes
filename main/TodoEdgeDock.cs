using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class TodoListForm
    {
        private const int WmMoving = 0x0216, WmExitSizeMove = 0x0232, WmCancelMode = 0x001F;
        private const int EscKey = 0x1B, KeyDownMask = 0x8000;
        private const int DwmTransitionsDisable = 3, DwmCloak = 13;

        private EdgeDockTab edgeTab;
        private Rectangle? edgeDragStart;
        private int edgeDragSequence;
        private bool edgeHoverPreview;
        private bool showingWithoutActivation;
        private Timer hoverCollapseTimer;
        private bool isMovingWindow;

        internal bool IsEdgeDocked => edgeTab != null;
        protected override bool ShowWithoutActivation => showingWithoutActivation || base.ShowWithoutActivation;

        private void InitEdgeDock()
        {
            hoverCollapseTimer = new Timer { Interval = 180 };
            hoverCollapseTimer.Tick += (s, e) => CheckHoverCollapse();
        }

        private void DisposeEdgeDock()
        {
            hoverCollapseTimer?.Stop();
            hoverCollapseTimer?.Dispose();
            hoverCollapseTimer = null;
            RemoveEdgeTab();
        }

        private void TrackEdgeDrag()
        {
            if (!InitConfig.TodoEdgeDock) return;
            if (edgeDragStart.HasValue || !Visible || IsEdgeDocked || (MouseButtons & MouseButtons.Left) == 0) return;
            edgeDragSequence++;
            edgeDragStart = Bounds;
        }

        private void FinishEdgeDrag()
        {
            var start = edgeDragStart;
            edgeDragStart = null;
            if (!InitConfig.TodoEdgeDock) return;
            if (!start.HasValue || !Visible || IsEdgeDocked || start.Value.Location == Location ||
                (GetAsyncKeyState(EscKey) & KeyDownMask) != 0) return;

            var cursor = Cursor.Position;
            var screen = Screen.AllScreens.FirstOrDefault(sc => sc.Bounds.Contains(cursor));
            if (screen == null) return;
            var side = EdgeDockTab.FindDockSide(cursor, screen.Bounds, screen.WorkingArea,
                Screen.AllScreens.Select(sc => sc.Bounds), Dpi(18));
            if (!side.HasValue) return;

            int sequence = edgeDragSequence;
            var droppedLocation = Location;
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || Disposing || !Visible || isMovingWindow || IsEdgeDocked ||
                    sequence != edgeDragSequence || Location != droppedLocation) return;
                DockTodo(cursor, start.Value.Size);
            }));
        }

        private void DockTodo(Point cursor, Size size)
        {
            var tab = EdgeDockTab.TryCreate(cursor, "待办", th, false,
                () => RestoreFromEdge(activate: true),
                OnTabHoverEnter,
                OnTabHoverLeave);
            if (tab == null) return;
            edgeTab = tab;
            edgeHoverPreview = false;
            Hide();
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            Bounds = tab.WindowBoundsBeside(size, Dpi(7), leaveTabVisible: true);
            edgeTab.Show();
        }

        private void OnTabHoverEnter()
        {
            if (!IsEdgeDocked || IsDisposed || resourcesDisposed) return;
            hoverCollapseTimer?.Stop();
            if (Visible && edgeHoverPreview) return;

            edgeHoverPreview = true;
            Bounds = edgeTab.WindowBoundsBeside(Size, Dpi(7), leaveTabVisible: true);
            RevealEdgeWindow(activate: false);
            hoverCollapseTimer?.Start();
        }

        private void OnTabHoverLeave()
        {
            if (!IsEdgeDocked || !edgeHoverPreview) return;
            hoverCollapseTimer?.Start();
        }

        private DateTime? outsideSince;

        private void CheckHoverCollapse()
        {
            if (!IsEdgeDocked || !edgeHoverPreview || IsDisposed || !Visible)
            {
                outsideSince = null;
                hoverCollapseTimer?.Stop();
                return;
            }
            if (ContainsFocus || isMovingWindow || searchBox.Input.Focused)
            {
                outsideSince = null;
                return;
            }

            Point cursor = Cursor.Position;
            bool insideWindow = Bounds.Contains(cursor);
            bool insideTab = edgeTab != null && !edgeTab.IsDisposed && edgeTab.Bounds.Contains(cursor);
            if (insideWindow || insideTab)
            {
                outsideSince = null;
                return;
            }

            if (!outsideSince.HasValue)
            {
                outsideSince = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - outsideSince.Value).TotalMilliseconds >= 350)
            {
                outsideSince = null;
                edgeHoverPreview = false;
                hoverCollapseTimer?.Stop();
                Hide();
            }
        }

        internal void RestoreFromEdge(bool activate = false)
        {
            if (!IsEdgeDocked || IsDisposed) return;
            hoverCollapseTimer?.Stop();
            outsideSince = null;
            edgeHoverPreview = false;
            Bounds = edgeTab.WindowBoundsBeside(Size, Dpi(7), leaveTabVisible: false);
            RevealEdgeWindow(activate);
            RemoveEdgeTab();
        }

        private void RevealEdgeWindow(bool activate)
        {
            var window = Handle;
            bool transitionsDisabled = SetDwmAttr(window, DwmTransitionsDisable, true);
            bool cloaked = SetDwmAttr(window, DwmCloak, true);
            try
            {
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                if (!Visible)
                {
                    showingWithoutActivation = !activate;
                    try { Show(); }
                    finally { showingWithoutActivation = false; }
                }
                if (cloaked && Visible) DwmFlush();
            }
            finally
            {
                if (IsHandleCreated && Handle == window)
                {
                    if (cloaked) SetDwmAttr(window, DwmCloak, false);
                    if (transitionsDisabled) SetDwmAttr(window, DwmTransitionsDisable, false);
                }
            }
            if (activate && Visible) Activate();
        }

        private void RemoveEdgeTab()
        {
            var tab = edgeTab;
            edgeTab = null;
            tab?.Dispose();
        }

        private void UpdateEdgeTheme()
        {
            if (edgeTab != null && !edgeTab.IsDisposed)
                edgeTab.ApplyPalette(th);
        }

        private static bool SetDwmAttr(IntPtr window, int attribute, bool enabled)
        {
            int value = enabled ? 1 : 0;
            return DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)) >= 0;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();
    }
}
