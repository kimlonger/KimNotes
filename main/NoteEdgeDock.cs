using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class note
    {
        private const int MovingMessage = 0x0216, ExitSizeMoveMessage = 0x0232, CancelModeMessage = 0x001F;
        private const int EscapeKey = 0x1B, PhysicalKeyDown = 0x8000;
        private const int DwmTransitionsForceDisabled = 3, DwmCloak = 13;

        private EdgeDockTab edgeTab;
        private Rectangle? edgeDragStart;
        private int edgeDragSequence;
        private bool showingEdgeWithoutActivation;
        internal bool IsEdgeDocked => edgeTab != null;
        protected override bool ShowWithoutActivation => showingEdgeWithoutActivation || base.ShowWithoutActivation;

        private float DockScale => Math.Max(1f, DeviceDpi / 96f);
        private int EdgePx(int value) => (int)Math.Round(value * DockScale);

        private void TrackEdgeDrag()
        {
            if (!InitConfig.NoteEdgeDock) return;
            if (edgeDragStart.HasValue || !Visible || IsEdgeDocked || (MouseButtons & MouseButtons.Left) == 0) return;
            edgeDragSequence++;
            edgeDragStart = Bounds;
        }

        private void FinishEdgeDrag()
        {
            var start = edgeDragStart;
            edgeDragStart = null;
            if (!InitConfig.NoteEdgeDock) return;
            if (!start.HasValue || !Visible || IsEdgeDocked || start.Value.Location == Location ||
                (GetAsyncKeyState(EscapeKey) & PhysicalKeyDown) != 0) return;
            var cursor = Cursor.Position;
            var screen = Screen.AllScreens.FirstOrDefault(s => s.Bounds.Contains(cursor));
            if (screen == null) return;
            var side = EdgeDockTab.FindDockSide(cursor, screen.Bounds, screen.WorkingArea,
                Screen.AllScreens.Select(s => s.Bounds), EdgePx(18));
            if (!side.HasValue) return;

            int sequence = edgeDragSequence;
            var droppedLocation = Location;
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || Disposing || !Visible || IsMovingWindow || IsEdgeDocked ||
                    sequence != edgeDragSequence || Location != droppedLocation) return;
                DockNote(cursor, start.Value.Size);
            }));
        }

        private void DockNote(Point cursor, Size size)
        {
            string title = NoteTitle() ?? "小羊便签";
            var tab = EdgeDockTab.TryCreate(cursor, title, currentTheme, false, () => OpenEdgeTab(activate: true));
            if (tab == null) return;
            edgeTab = tab;
            Hide();
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            Bounds = tab.WindowBoundsBeside(size, EdgePx(7), leaveTabVisible: false);
            edgeTab.Show();
            SyncClickThroughEar();
        }

        internal void RestoreFromEdge(bool activate = false)
        {
            if (IsEdgeDocked) OpenEdgeTab(activate);
        }

        internal void ShowNoteWindow(bool activate = true)
        {
            if (IsEdgeDocked) OpenEdgeTab(activate);
            else ShowUndockedNote(activate);
        }

        private void OpenEdgeTab(bool activate)
        {
            if (!IsEdgeDocked) return;
            Bounds = edgeTab.WindowBoundsBeside(Size, EdgePx(7), leaveTabVisible: false);
            RevealNoteFromEdge(activate);
        }

        private void RevealNoteFromEdge(bool activate)
        {
            var window = Handle;
            bool transitionsDisabled = SetDwmFlag(window, DwmTransitionsForceDisabled, true);
            bool cloaked = SetDwmFlag(window, DwmCloak, true);
            try
            {
                unfocusedOutsideSince = null;
                if (activate)
                {
                    compact = false;
                    chromeAnimationTimer.Stop();
                    chromeFade = 1f;
                }
                RestoreThemeSurface();
                PerformLayout();
                ShowUndockedNote(false);
                RedrawCurrentFrame();
                if (cloaked && Visible) DwmFlush();
            }
            finally
            {
                if (IsHandleCreated && Handle == window)
                {
                    if (cloaked) SetDwmFlag(window, DwmCloak, false);
                    if (transitionsDisabled) SetDwmFlag(window, DwmTransitionsForceDisabled, false);
                }
            }
            RemoveEdgeTab();
            if (activate && Visible) Activate();
            SyncClickThroughEar();
        }

        private static bool SetDwmFlag(IntPtr window, int attribute, bool enabled)
        {
            int value = enabled ? 1 : 0;
            return DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)) >= 0;
        }

        private void RemoveEdgeTab()
        {
            var tab = edgeTab;
            edgeTab = null;
            tab?.Dispose();
        }

        private void ShowUndockedNote(bool activate)
        {
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            if (!Visible)
            {
                showingEdgeWithoutActivation = !activate;
                try { Show(); }
                finally { showingEdgeWithoutActivation = false; }
            }
            if (activate) Activate();
        }

        private void ResetEdgeForDisplayChange()
        {
            edgeDragStart = null;
            edgeDragSequence++;
            if (IsMovingWindow || interactingWithBounds) return;
            if (!IsEdgeDocked)
            {
                CardPlacement.Recover(this);
                CardPlacement.Recover(formats, Screen.FromControl(this).WorkingArea);
                return;
            }
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(EdgeDockTab.Clamp(Left, work.Left, work.Right - Width),
                EdgeDockTab.Clamp(Top, work.Top, work.Bottom - Height));
            RevealNoteFromEdge(false);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            edgeDragStart = null;
            RemoveEdgeTab();
            RemoveClickThroughEar();
            base.OnFormClosed(e);
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();
    }
}
