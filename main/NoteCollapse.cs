using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 对应 WPF NoteWindow.Collapse.cs：双击标题栏卷起/展开（33 DIP 高，带平滑动画、首行标题、向上智能展开）。
    /// </summary>
    public partial class note
    {
        private const int CollapsedLogicalHeight = CompactLayout.NoteCollapsedHeight;
        private const double RollDurationMs = 300;

        private readonly Stopwatch rollClock = new Stopwatch();
        private Timer rollTimer;
        private int expandedPixelHeight;
        private bool isCollapsed;
        private bool isRolling;
        private bool rollTargetCollapsed;
        private int rollFromHeight;
        private int rollToHeight;
        private int savedMinHeight;

        internal bool IsCollapsed => isCollapsed;
        internal bool IsRolling => isRolling;

        internal int ExpandedPixelHeight =>
            isCollapsed || isRolling
                ? Math.Max(ScalePx(CompactLayout.NoteMinHeight), expandedPixelHeight)
                : Math.Max(ScalePx(CompactLayout.NoteMinHeight), Height);

        private int ScalePx(int logical) => (int)Math.Round(logical * (layoutDpi > 0 ? layoutDpi : DeviceDpi) / 96f);

        private string CollapsedCaption() => EdgeDockTab.FirstLineCaption(NoteTitle());

        internal void ToggleCollapsed(bool animate = true) => SetCollapsed(!isCollapsed, animate);

        internal void SetCollapsed(bool collapse, bool animate = true)
        {
            if (IsDisposed || Disposing) return;
            if (isCollapsed == collapse && !isRolling) return;

            if (collapse)
            {
                if (!isCollapsed && !isRolling)
                    expandedPixelHeight = Math.Max(ScalePx(CompactLayout.NoteMinHeight), Height);

                HideMore();
                CloseSearch(focusEditor: false);
                if (formats != null && !formats.IsDisposed && formats.Visible) formats.Hide();

                isCollapsed = true;
                int collapsedH = ScalePx(CollapsedLogicalHeight);
                int currentH = Height;
                savedMinHeight = MinimumSize.Height;
                MinimumSize = new Size(MinimumSize.Width, collapsedH);

                chromeAnimationTimer.Stop();
                compact = false;
                chromeFade = 1f;
                ApplyChromeFade();
                if (toolbarPanel != null) toolbarPanel.Visible = false;
                if (bodyPanel != null) bodyPanel.Visible = false;
                SetSaveStatus(CollapsedCaption());
                SyncClickThroughEar();

                if (animate && Visible && SystemInformation.IsMenuAnimationEnabled)
                    StartRoll(collapse: true, fromH: currentH, toH: collapsedH);
                else
                    FinishCollapse();
                return;
            }

            isCollapsed = false;
            int targetH = Math.Max(ScalePx(CompactLayout.NoteMinHeight), expandedPixelHeight);
            var wa = Screen.FromControl(this).WorkingArea;
            targetH = Math.Min(targetH, wa.Height);
            int targetTop = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - targetH));
            if (targetTop != Top) Top = targetTop;

            MinimumSize = new Size(MinimumSize.Width, ScalePx(CompactLayout.NoteMinHeight));
            if (bodyPanel != null) bodyPanel.Visible = true;

            if (animate && Visible && SystemInformation.IsMenuAnimationEnabled)
                StartRoll(collapse: false, fromH: Height, toH: targetH);
            else
                FinishExpand(targetH);
        }

        internal void FinishRollAnimation()
        {
            if (!isRolling) return;
            if (rollTargetCollapsed) FinishCollapse();
            else FinishExpand(rollToHeight);
        }

        private void StartRoll(bool collapse, int fromH, int toH)
        {
            StopRollTimer();
            rollTargetCollapsed = collapse;
            rollFromHeight = fromH;
            rollToHeight = toH;
            isRolling = true;
            SyncClickThroughEar();

            if (rollTimer == null)
            {
                rollTimer = new Timer { Interval = 16 };
                rollTimer.Tick += (s, e) => StepRoll();
            }
            rollClock.Restart();
            rollTimer.Start();
        }

        private void StepRoll()
        {
            if (!isRolling || IsDisposed || Disposing)
            {
                StopRollTimer();
                return;
            }
            double progress = Math.Min(1.0, rollClock.Elapsed.TotalMilliseconds / RollDurationMs);
            double easeInOut = (1.0 - Math.Cos(Math.PI * progress)) / 2.0;
            double easeOut = 1.0 - Math.Pow(1.0 - progress, 3.0);
            double eased = 0.55 * easeInOut + 0.45 * easeOut;

            int h = (int)Math.Round(rollFromHeight + (rollToHeight - rollFromHeight) * eased);
            if (h != Height) Height = h;
            if (progress >= 1.0) FinishRollAnimation();
        }

        private void FinishCollapse()
        {
            StopRollTimer();
            isCollapsed = true;
            int collapsedH = ScalePx(CollapsedLogicalHeight);
            MinimumSize = new Size(MinimumSize.Width, collapsedH);
            Height = collapsedH;
            if (bodyPanel != null) bodyPanel.Visible = false;
            if (toolbarPanel != null) toolbarPanel.Visible = false;
            SetSaveStatus(CollapsedCaption());
            SyncClickThroughEar();
            MarkLayoutDirty();
        }

        private void FinishExpand(int targetH)
        {
            StopRollTimer();
            isCollapsed = false;
            MinimumSize = new Size(MinimumSize.Width, ScalePx(CompactLayout.NoteMinHeight));
            Height = Math.Max(ScalePx(CompactLayout.NoteMinHeight), targetH);
            if (bodyPanel != null) bodyPanel.Visible = true;
            UpdateToolbarVisibility();
            SetSaveStatus(lastSaveStatusText);
            SyncClickThroughEar();
            MarkLayoutDirty();
        }

        private void StopRollTimer()
        {
            isRolling = false;
            rollTimer?.Stop();
            rollClock.Reset();
        }
    }
}
