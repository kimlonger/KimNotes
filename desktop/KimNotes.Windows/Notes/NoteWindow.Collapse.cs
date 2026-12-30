using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using DrawingRect = System.Drawing.Rectangle;
using WinForms = System.Windows.Forms;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        internal const double DefaultMinHeight = 100;
        internal const double CollapsedHeight = 33;
        private const double RollDurationMs = 340;

        private readonly Stopwatch rollClock = new Stopwatch();
        private double expandedHeight = 330;
        private string saveStatusText = "";
        private bool rollAnimating;
        private bool rollTargetCollapsed;
        private double rollFromHeight;
        private double rollToHeight;

        internal bool IsCollapsed { get; private set; }
        internal bool IsRolling => rollAnimating;
        internal double ExpandedHeight => IsCollapsed || rollAnimating
            ? Math.Max(DefaultMinHeight, expandedHeight)
            : Math.Max(DefaultMinHeight, ActualHeight > 0 ? ActualHeight : Height);

        internal void SetSaveStatus(string value)
        {
            saveStatusText = value ?? "";
            SaveStatus.Text = IsCollapsed ? CollapsedCaption() : saveStatusText;
        }

        internal void RefreshCollapsedCaption()
        {
            if (IsCollapsed) SaveStatus.Text = CollapsedCaption();
        }

        private string CollapsedCaption() =>
            NoteEdgeTab.FirstLineCaption(NoteChecklist.FirstLineText(Editor.Document));

        internal void ToggleCollapsed(bool animate = true) => SetCollapsed(!IsCollapsed, animate);

        internal void SetCollapsed(bool collapse, bool animate = true)
        {
            if (isClosed) return;
            if (IsCollapsed == collapse && !rollAnimating) return;

            double currentVisualHeight = rollAnimating && !double.IsNaN(NoteFrame.Height)
                ? NoteFrame.Height
                : IsCollapsed ? CollapsedHeight : Math.Max(DefaultMinHeight, ActualHeight > 0 ? ActualHeight : Height);

            if (collapse)
            {
                if (!IsCollapsed && !rollAnimating)
                    expandedHeight = Math.Max(DefaultMinHeight, currentVisualHeight);

                HideMorePanel();
                CloseToolsPopup();
                CloseFormatPanel();
                DismissImageResize();
                CloseSearch();

                IsCollapsed = true;
                SaveStatus.Text = CollapsedCaption();
                ApplyCollapsedChrome();

                if (animate && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation)
                {
                    StartRollAnimation(collapse: true, fromHeight: currentVisualHeight, toHeight: CollapsedHeight,
                        upward: false, bodyHeight: Math.Max(40, expandedHeight - CollapsedHeight));
                }
                else
                {
                    FinishCollapseState();
                }
                return;
            }

            IsCollapsed = false;
            var handle = new WindowInteropHelper(this).Handle;
            using var scope = new PhysicalDpiScope(handle);
            var (targetTop, targetHeight, current) = ExpandedPlacement();
            bool growsUpward = targetTop < current.Top;
            double bodyHeight = Math.Max(40, targetHeight - CollapsedHeight);

            BodyRow.Height = new GridLength(1, GridUnitType.Star);
            EditorHost.Visibility = Visibility.Visible;
            TitleChrome.CornerRadius = new CornerRadius(10, 10, 0, 0);
            TitleRule.Height = 1;

            // On the DPI transition itself WPF Left/Top can still describe the
            // previous monitor. Setting Top would also apply that stale Left.
            if (targetTop != current.Top)
                NotePlacement.SetWindowPos(handle, IntPtr.Zero, current.Left, targetTop, 0, 0, 0x15);

            if (animate && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation)
            {
                StartRollAnimation(collapse: false, fromHeight: currentVisualHeight, toHeight: targetHeight,
                    upward: growsUpward, bodyHeight: bodyHeight);
            }
            else FinishExpandState(targetHeight);
        }

        internal void FinishRollAnimation()
        {
            if (!rollAnimating) return;
            if (rollTargetCollapsed) FinishCollapseState();
            else FinishExpandState(rollToHeight);
        }

        private (int Top, double Height, DrawingRect Current) ExpandedPlacement()
        {
            double desiredHeight = Math.Max(DefaultMinHeight, expandedHeight);
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || !IsLoaded || !NotePlacement.GetWindowRect(handle, out var rect))
                return (0, desiredHeight, DrawingRect.Empty);

            var current = DrawingRect.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var work = WinForms.Screen.FromRectangle(current).WorkingArea;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            double height = Math.Min(desiredHeight, Math.Max(DefaultMinHeight, work.Height / scale));
            int top = Math.Max(work.Top, Math.Min(current.Top, work.Bottom - (int)Math.Round(height * scale)));
            return (top, height, current);
        }

        private void StartRollAnimation(bool collapse, double fromHeight, double toHeight,
            bool upward, double bodyHeight)
        {
            StopRollRendering();
            rollTargetCollapsed = collapse;
            rollFromHeight = fromHeight;
            rollToHeight = toHeight;
            rollAnimating = true;
            SyncClickThroughEar();

            NoteFrame.Shadow?.SetResizing(true);
            ToolsRow.Height = new GridLength(0);
            ToolsChrome.Visibility = Visibility.Collapsed;

            // Pin EditorHost height so the text stays still while the card edge glides over it.
            EditorHost.VerticalAlignment = VerticalAlignment.Top;
            EditorHost.Height = bodyHeight;
            EditorHost.Opacity = collapse ? 1 : 0;

            NoteFrame.VerticalAlignment = upward ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            NoteFrame.Height = fromHeight;

            bool dark = NoteThemeBrushes.IsDark(NoteTheme.All.Count > themeId && themeId >= 0 ? NoteTheme.All[themeId] : NoteTheme.Current());
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                    new GradientStop(Color.FromArgb(dark ? (byte)36 : (byte)22, 8, 13, 23), 0.76),
                    new GradientStop(Color.FromArgb(dark ? (byte)54 : (byte)36, 8, 13, 23), 0.92),
                    new GradientStop(Color.FromArgb(dark ? (byte)30 : (byte)18, 255, 255, 255), 1.0)
                }
            };
            brush.Freeze();
            RollCurtainEdge.Background = brush;
            RollCurtainEdge.Opacity = 0;
            RollCurtainEdge.Visibility = Visibility.Visible;

            if (!collapse)
            {
                MinHeight = DefaultMinHeight;
                Height = toHeight;
            }

            rollClock.Restart();
            CompositionTarget.Rendering += StepRollAnimation;
        }

        private void StepRollAnimation(object sender, EventArgs args)
        {
            if (!rollAnimating || isClosed)
            {
                StopRollRendering();
                return;
            }
            double progress = Math.Min(1.0, rollClock.Elapsed.TotalMilliseconds / RollDurationMs);
            double easeInOut = (1.0 - Math.Cos(Math.PI * progress)) / 2.0;
            double easeOut = 1.0 - Math.Pow(1.0 - progress, 3);
            double eased = 0.55 * easeInOut + 0.45 * easeOut;

            NoteFrame.Height = rollFromHeight + (rollToHeight - rollFromHeight) * eased;
            EditorHost.Opacity = rollTargetCollapsed
                ? (progress < 0.78 ? 1.0 : Math.Max(0, (1.0 - progress) / 0.22))
                : (progress > 0.22 ? 1.0 : Math.Min(1.0, progress / 0.22));
            RollCurtainEdge.Opacity = Math.Sin(Math.PI * progress);

            if (progress >= 1.0) FinishRollAnimation();
        }

        private void ClearRollVisuals()
        {
            RollCurtainEdge.Visibility = Visibility.Collapsed;
            RollCurtainEdge.Background = null;
            RollCurtainEdge.Opacity = 1;
            EditorHost.ClearValue(HeightProperty);
            EditorHost.ClearValue(VerticalAlignmentProperty);
            EditorHost.Opacity = 1;
            NoteFrame.ClearValue(HeightProperty);
            NoteFrame.ClearValue(VerticalAlignmentProperty);
        }

        private void FinishCollapseState()
        {
            StopRollRendering();
            ClearRollVisuals();
            BodyRow.Height = new GridLength(0);
            ToolsRow.Height = new GridLength(0);
            EditorHost.Visibility = Visibility.Collapsed;
            TitleChrome.CornerRadius = new CornerRadius(10);
            TitleRule.Height = 0;
            ApplyCollapsedChrome();
            MinHeight = CollapsedHeight;
            Height = CollapsedHeight;
            NoteFrame.Shadow?.SetResizing(false);
            SyncClickThroughEar();
        }

        private void FinishExpandState(double targetHeight)
        {
            StopRollRendering();
            ClearRollVisuals();
            IsCollapsed = false;
            BodyRow.Height = new GridLength(1, GridUnitType.Star);
            ToolsRow.Height = toolsFit ? toolsRowHeight : new GridLength(0);
            EditorHost.Visibility = Visibility.Visible;
            TitleChrome.CornerRadius = new CornerRadius(10, 10, 0, 0);
            TitleRule.Height = 1;
            MinHeight = DefaultMinHeight;
            Height = Math.Max(DefaultMinHeight, targetHeight);
            double extra = Math.Min(2, Math.Max(0, (Height - MinHeight) / 2));
            var margin = new Thickness(10, 10 + extra, 10, 4 + extra);
            if (Editor.Margin != margin) Editor.Margin = margin;
            SaveStatus.Text = saveStatusText;
            SetChromeVisible(IsActive);
            NoteFrame.Shadow?.SetResizing(false);
            SyncClickThroughEar();
        }

        private void ApplyCollapsedChrome()
        {
            ++chromeTransition;
            chromeVisible = true;
            TitleLayer.BeginAnimation(OpacityProperty, null);
            TitleLayer.Opacity = 1;
            TitleChrome.Visibility = Visibility.Visible;
            TitleChrome.IsHitTestVisible = true;
            TitleRule.Height = 0;
            ToolsChrome.Visibility = Visibility.Collapsed;
        }

        private void StopRollRendering()
        {
            if (rollAnimating)
            {
                rollAnimating = false;
                CompositionTarget.Rendering -= StepRollAnimation;
            }
            rollClock.Reset();
        }
    }
}
