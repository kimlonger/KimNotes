using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Runtime;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;

namespace KimNotes.Windows.Capture
{
    internal sealed partial class PinnedImageWindow : Window
    {
        private const double TextBoxLinePadding = 2;
        private const double TextLeftInset = 6 + TextBoxLinePadding;
        private const double TextTopInset = 5;
        private const double TextCaretRoom = 2;
        private const string TextHelp = "Enter 完成，Shift+Enter 换行，Esc 取消，Ctrl+滚轮调整字号";
        private readonly Action<PinnedImageWindow, CaptureTool> use;
        private readonly Grid imagePanel;
        private readonly Image bitmapView;
        private readonly AnnotationSurface preview;
        private readonly Dictionary<CaptureTool, CaptureAnnotationStyle> annotationStyles =
            new Dictionary<CaptureTool, CaptureAnnotationStyle>();
        private FloatingCaptureToolbar toolbar;
        private CaptureAnnotationPalette palette;
        private bool toolbarRequested;
        private CaptureToolbar selectionToolbar;
        private bool toolbarClipActive;
        private CaptureColorPicker picker;
        private DispatcherOperation pickerFrame;
        private Point pickerPoint;
        private CaptureAnnotationDocument document;
        private TextBox typing;
        private bool composingText;
        private CaptureTool? editing;
        private bool drawing;
        private Pen gesturePen;
        private bool fillGesture;
        private List<Point> brushPoints;
        private bool moving;
        private bool ready;
        private bool refreshingSize;
        private DrawingRect positionedBounds;
        private DpiScale positionedDpi;
        private HwndSource host;
        private DrawingPoint dragStart;
        private DrawingPoint dragAnchor;
        private DrawingPoint dragCursor;
        private Point origin;
        private Point textAnchor;
        private double zoom = 1;
        private double displayedZoom = 1;
        private double pinOpacity = 1;
        private MenuItem resetOpacityMenuItem;
        private ClickThroughEarWindow clickThroughEar;

        internal PinnedImageWindow(BitmapSource image, bool incognito, bool previewOnly, Action<PinnedImageWindow, CaptureTool> use)
        {
            MemoryReclaimer.TrackWindow(this);
            this.use = use;
            Incognito = incognito;
            PreviewOnly = previewOnly;
            Title = previewOnly ? "图片预览" : "贴图";
            WindowStyle = WindowStyle.None;
            // The owner can go fully transparent while the zoom preview presents it.
            AllowsTransparency = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            Width = 30;
            Height = 30;
            Background = Brushes.Transparent;
            UseLayoutRounding = true;
            var body = new Grid { ClipToBounds = true };
            Content = body;
            imagePanel = new Grid
            {
                Background = new SolidColorBrush(Color.FromRgb(234, 240, 247)),
                ClipToBounds = true,
                Focusable = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            body.Children.Add(imagePanel);
            bitmapView = new Image { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(bitmapView, BitmapScalingMode.NearestNeighbor);
            imagePanel.Children.Add(bitmapView);
            preview = new AnnotationSurface { IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.NearestNeighbor);
            imagePanel.Children.Add(preview);
            imagePanel.Children.Add(new ImageFrame { IsHitTestVisible = false });
            zoomIdle.Tick += (sender, args) =>
            {
                if (zoomSurface == null || !IsVisible || handoffState == HandoffState.None) FinishZoom(true);
            };

            imagePanel.MouseLeftButtonDown += BeginGesture;
            imagePanel.MouseMove += MoveGesture;
            imagePanel.MouseLeave += (sender, args) =>
            {
                if (editing == CaptureTool.PickColor && picker != null && !picker.Locked) HidePicker();
            };
            imagePanel.MouseLeftButtonUp += EndGesture;
            imagePanel.LostMouseCapture += (sender, args) =>
            {
                if (moving) FinishMove();
                if (drawing) ClearGesture();
            };
            imagePanel.ContextMenu = BuildMenu();
            imagePanel.PreviewMouseRightButtonDown += (sender, args) =>
            {
                FinishZoom(false);
                if (!editing.HasValue && selectionToolbar == null) return;
                args.Handled = true;
                if (!editing.HasValue) { InvokeTool(CaptureTool.Cancel); return; }
                if (CommitText()) EndMode();
            };
            MouseWheel += OnZoom;
            PreviewKeyDown += OnViewerKey;
            IsVisibleChanged += (sender, args) =>
            {
                if (IsVisible && ShouldShowClickThroughEar) SyncClickThroughEar();
            };
            Closed += (sender, args) =>
            {
                ready = false;
                moving = false;
                drawing = false;
                editing = null;
                bool wasClickThrough = IsClickThrough;
                IsClickThrough = false;
                if (wasClickThrough) ClickThroughChanged?.Invoke(this, false);
                ClickThroughChanged = null;
                CloseClickThroughEar();
                StopZoom();
                pickerFrame?.Abort();
                pickerFrame = null;
                palette?.Close();
                palette = null;
                toolbar?.CloseWithOwner();
                toolbar = null;
                selectionToolbar = null;
                picker = null;
                bitmapView.Source = null;
                preview.SetDocument(null);
                long releasedPixels = document?.TotalPixels ?? 0;
                document = null;
                if (host != null)
                {
                    host.DpiChanged -= KeepRenderScale;
                    if (!host.IsDisposed) host.RemoveHook(OnWindowMessage);
                }
                if (releasedPixels >= 512 * 512) MemoryReclaimer.ImagesReleased(releasedPixels);
            };
            Replace(image, null);
        }

        internal bool Incognito { get; private set; }
        internal bool PreviewOnly { get; }
        internal bool HistorySuppressed { get; private set; }
        internal double PinOpacity => pinOpacity;
        internal bool IsClickThrough { get; private set; }
        internal bool ShouldShowClickThroughEar => ready && !PreviewOnly && !IsCaptureEditor && (pinOpacity < 0.999 || IsClickThrough);
        internal ClickThroughEarWindow ClickThroughEar => clickThroughEar;
        internal Action<PinnedImageWindow, bool> ClickThroughChanged { private get; set; }
        private bool isCaptureEditor;
        internal bool IsCaptureEditor
        {
            get => isCaptureEditor;
            set
            {
                if (isCaptureEditor == value) return;
                isCaptureEditor = value;
                Title = value ? "截图标注" : "贴图";
                SyncClickThroughEar();
                if (!value) MemoryReclaimer.NotifyRestStateChanged();
            }
        }
        internal string HistoryId { get; set; }
        internal bool HistoryChanged { get; set; }
        internal bool BusyEditing => editing.HasValue || drawing || typing != null;
        internal Func<string, Task<bool>> CopyColor { private get; set; }
        private CaptureToolbar ActiveToolbar => selectionToolbar ?? toolbar?.Tools;

        internal void Open(DrawingPoint anchor)
        {
            var display = CaptureScreen.DisplayNear(anchor, CaptureScreen.GetDisplays()).WorkArea;
            var initial = new DrawingRect(
                Math.Max(display.Left, Math.Min(anchor.X, display.Right - 30)),
                Math.Max(display.Top, Math.Min(anchor.Y, display.Bottom - 30)), 30, 30);
            PrepareHost(initial);
            ResizeFor(anchor, display);
            ShowAndFocus();
        }

        internal void OpenInSelection(DrawingRect bounds, CaptureToolbar sharedToolbar, DrawingRect toolbarBounds, IntPtr owner)
        {
            selectionToolbar = sharedToolbar ?? throw new ArgumentNullException(nameof(sharedToolbar));
            new WindowInteropHelper(this).Owner = owner;
            PrepareHost(new DrawingRect(bounds.Left, bounds.Top, 1, 1));

            var transform = host.CompositionTarget.TransformToDevice;
            positionedDpi = new DpiScale(transform.M11, transform.M22);
            positionedBounds = bounds;
            ApplyImageSize(bounds.Size, positionedDpi);
            Width = bounds.Width / positionedDpi.DpiScaleX;
            Height = bounds.Height / positionedDpi.DpiScaleY;
            CaptureScreen.Position(this, bounds);
            LeaveToolbarVisible(bounds, toolbarBounds);
            ShowAndFocus();
        }

        internal void DetachSelectionToolbar()
        {
            if (selectionToolbar == null && !toolbarClipActive) return;
            palette?.Hide();
            palette?.Detach();
            selectionToolbar = null;
            if (host == null || host.IsDisposed)
            {
                toolbarClipActive = false;
                return;
            }
            new WindowInteropHelper(this).Owner = IntPtr.Zero;
            if (toolbarClipActive)
            {
                if (SetWindowRgn(host.Handle, IntPtr.Zero, true) == 0)
                    throw new InvalidOperationException("无法恢复贴图的完整边框。");
                toolbarClipActive = false;
            }
        }

        private void PrepareHost(DrawingRect initial)
        {
            CaptureScreen.Position(this, initial);
            host = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            host.DpiChanged += KeepRenderScale;
            host.AddHook(OnWindowMessage);
            ready = true;
        }

        private void ShowAndFocus()
        {
            imagePanel.ClearValue(WidthProperty);
            imagePanel.ClearValue(HeightProperty);
            Show();
            Activate();
            imagePanel.Focus();
            FollowToolbar();
            SyncClickThroughEar();
        }

        private void LeaveToolbarVisible(DrawingRect bounds, DrawingRect toolbarBounds)
        {
            var overlap = LocalToolbarOverlap(bounds, toolbarBounds);
            if (overlap.IsEmpty) return;

            var region = CreateRectRgn(0, 0, bounds.Width, bounds.Height);
            var toolbarRegion = CreateRectRgn(overlap.Left, overlap.Top, overlap.Right, overlap.Bottom);
            try
            {
                const int RegionDifference = 4;
                if (region == IntPtr.Zero || toolbarRegion == IntPtr.Zero ||
                    CombineRgn(region, region, toolbarRegion, RegionDifference) == 0 ||
                    SetWindowRgn(host.Handle, region, false) == 0)
                    throw new InvalidOperationException("无法为截图标注保留工具栏空间。");
                region = IntPtr.Zero; // Windows owns the installed region.
                toolbarClipActive = true;
            }
            finally
            {
                if (region != IntPtr.Zero) DeleteObject(region);
                if (toolbarRegion != IntPtr.Zero) DeleteObject(toolbarRegion);
            }
        }

        private static DrawingRect LocalToolbarOverlap(DrawingRect bounds, DrawingRect toolbarBounds)
        {
            var overlap = DrawingRect.Intersect(bounds, toolbarBounds);
            if (overlap.Width <= 0 || overlap.Height <= 0) return DrawingRect.Empty;
            overlap.Offset(-bounds.Left, -bounds.Top);
            return overlap;
        }

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        private static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int combineMode);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);

        private static void KeepRenderScale(object sender, HwndDpiChangedEventArgs args)
        {
            // The bitmap and its HWND share the chosen physical size throughout a move.
            args.Handled = true;
        }

        private IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int GetDpiScaledSize = 0x02E4, MouseWheelMessage = 0x020A;
            // Use the wheel message's physical screen point. The pointer need
            // not move between ticks when the preview takes over hit testing.
            if (message == MouseWheelMessage && CanZoom)
            {
                int delta = unchecked((short)(wParam.ToInt64() >> 16));
                if ((wParam.ToInt64() & 0x0008) != 0)
                {
                    if (delta != 0) AdjustPinOpacity(delta);
                    handled = true;
                    return IntPtr.Zero;
                }
                var point = new DrawingPoint(unchecked((short)lParam.ToInt64()), unchecked((short)(lParam.ToInt64() >> 16)));
                if (delta != 0 && (moving || positionedBounds.Contains(point)))
                {
                    WheelAt(delta, point);
                    handled = true;
                }
                return IntPtr.Zero;
            }
            if (message != GetDpiScaledSize) return IntPtr.Zero;
            // Windows initializes the pending size to the current physical size.
            handled = true;
            return new IntPtr(1);
        }

        private static void ReleaseLargeImage(BitmapSource image)
        {
            if (image == null) return;
            long pixels = (long)image.PixelWidth * image.PixelHeight;
            if (pixels >= 512 * 512) MemoryReclaimer.ImagesReleased(pixels);
        }

        internal void Replace(BitmapSource image, string id)
        {
            StopZoom();
            EndMode();
            IsCaptureEditor = false;
            var previousDoc = document;
            long previousPixels = previousDoc != null && !ReferenceEquals(previousDoc.Source, image)
                ? previousDoc.TotalPixels : 0;
            document = new CaptureAnnotationDocument(image);
            bitmapView.Source = document.Source;
            preview.SetDocument(document);
            if (previousPixels >= 512 * 512) MemoryReclaimer.ImagesReleased(previousPixels);
            HistoryId = id;
            HistoryChanged = id == null;
            zoom = 1;
            dragWheelDelta = 0;
            RefreshAnnotations();
            if (ready) ResizeFor(CurrentAnchor());
        }

        internal void CommitPendingAnnotation() => CommitText();

        internal BitmapSource ImageForAction()
        {
            CommitText();
            return document.Render();
        }

        internal bool TryApplyTranslation(BitmapSource original, BitmapSource translated)
        {
            if (!IsVisible || drawing || typing != null || translated == null ||
                translated.PixelWidth != document.Source.PixelWidth || translated.PixelHeight != document.Source.PixelHeight ||
                !ReferenceEquals(document.Render(), original))
                return false;
            document.AddReplacement(translated);
            HistoryChanged = true;
            RefreshAnnotations();
            return true;
        }

        internal void SuppressHistory()
        {
            HistorySuppressed = true;
            EndMode();
        }

        internal void MoveToPrivateHistory()
        {
            if (Incognito || PreviewOnly) return;
            Incognito = true;
            HistoryId = null;
            HistoryChanged = true;
        }

        internal void InvokeTool(CaptureTool tool)
        {
            FinishZoom(false);
            if (tool != CaptureTool.Cancel && !CommitText()) return;
            switch (tool)
            {
                case CaptureTool.Edit: SetToolbar(true); break;
                case CaptureTool.Rectangle:
                case CaptureTool.Arrow:
                case CaptureTool.Mosaic:
                case CaptureTool.Text:
                case CaptureTool.Pen:
                case CaptureTool.PickColor:
                    if (tool == CaptureTool.PickColor && editing == tool)
                    {
                        EndMode();
                        break;
                    }
                    var hasOptions = CaptureAnnotationOptions.Supports(tool);
                    EndMode(hidePalette: !hasOptions);
                    SetToolbar(true);
                    editing = tool;
                    ActiveToolbar.Select(tool);
                    imagePanel.Cursor = tool == CaptureTool.Text ? Cursors.IBeam : Cursors.Cross;
                    if (tool == CaptureTool.PickColor && picker == null)
                        picker = new CaptureColorPicker(CopyColor, HidePicker, () => EndMode());
                    if (selectionToolbar != null || tool == CaptureTool.PickColor) FocusImage();
                    if ((hasOptions || tool == CaptureTool.PickColor) && ready && IsVisible)
                    {
                        if (palette == null) palette = new CaptureAnnotationPalette(this, ApplyAnnotationStyle);
                        if (tool == CaptureTool.PickColor)
                        {
                            palette.BeginPicking(ActiveToolbar, picker);
                            if (imagePanel.IsMouseOver) TrackPicker(Mouse.GetPosition(imagePanel));
                        }
                        else palette.Present(ActiveToolbar, tool, AnnotationStyle(tool));
                    }
                    break;
                case CaptureTool.Undo:
                    if (!document.CanUndo) break;
                    document.Undo();
                    HistoryChanged = true;
                    RefreshAnnotations();
                    break;
                case CaptureTool.Cancel:
                    if (typing != null || editing.HasValue) EndMode();
                    else Close();
                    break;
                case CaptureTool.Pin:
                    EndMode();
                    SetToolbar(false);
                    use(this, tool);
                    break;
                default:
                    use(this, tool);
                    break;
            }
            // The selection toolbar lives in another HWND. Return shortcuts to the image
            // even when Save was cancelled or there was nothing left to undo.
            if (selectionToolbar != null && (tool == CaptureTool.Undo || tool == CaptureTool.Save || tool == CaptureTool.Copy))
                FocusImage();
        }

        private void FocusImage()
        {
            if (!ready || !IsVisible || typing != null) return;
            Activate();
            imagePanel.Focus();
        }

        private ContextMenu BuildMenu()
        {
            var commands = new List<(string Label, Action Run)>();
            if (!PreviewOnly)
            {
                commands.Add(("工具栏", () => InvokeTool(CaptureTool.Edit)));
                commands.Add(("插入便签", () => InvokeTool(CaptureTool.Insert)));
            }
            commands.Add(("复制", () => InvokeTool(CaptureTool.Copy)));
            commands.Add((CaptureToolbar.SaveImageLabel, () => InvokeTool(CaptureTool.Save)));
            if (!PreviewOnly) commands.Add(("文字识别", () => InvokeTool(CaptureTool.Ocr)));
            commands.Add(("重置大小", () =>
            {
                StopZoom();
                zoom = 1;
                dragWheelDelta = 0;
                ResizeFor(CurrentAnchor());
            }));
            int resetOpacityIndex = -1;
            if (!PreviewOnly)
            {
                resetOpacityIndex = commands.Count;
                commands.Add(("重置透明度", ResetPinOpacity));
                commands.Add(("鼠标穿透", () => SetClickThrough(true)));
            }
            var history = PreviewOnly ? Array.Empty<(string Label, Action Run)>() : new (string Label, Action Run)[]
            {
                ("上一个贴图", () => InvokeTool(CaptureTool.Previous)),
                ("下一个贴图", () => InvokeTool(CaptureTool.Next))
            };
            var closing = new List<(string Label, Action Run)> { (PreviewOnly ? "关闭预览" : "关闭贴图", Close) };
            if (!PreviewOnly) closing.Add(("销毁贴图", () => InvokeTool(CaptureTool.Destroy)));
            var menu = DesktopTrayMenu.CreateGrouped(commands.ToArray(), history, closing.ToArray());
            if (resetOpacityIndex >= 0 && resetOpacityIndex < menu.Items.Count)
                resetOpacityMenuItem = menu.Items[resetOpacityIndex] as MenuItem;
            if (!PreviewOnly)
                menu.Opened += (sender, args) =>
                {
                    ((MenuItem)menu.Items[0]).FontWeight = toolbarRequested ? FontWeights.SemiBold : FontWeights.Normal;
                    if (resetOpacityMenuItem != null) resetOpacityMenuItem.IsEnabled = pinOpacity < 0.999;
                };
            return menu;
        }

        private void SetToolbar(bool visible)
        {
            if (selectionToolbar != null) return;
            toolbarRequested = visible;
            if (!visible)
            {
                if (toolbar?.IsVisible == true) toolbar.Hide();
                return;
            }
            if (toolbar == null) toolbar = new FloatingCaptureToolbar(InvokeTool, document.CanUndo);
            FollowToolbar();
        }

        private void FollowToolbar()
        {
            if (toolbarRequested && ready && IsVisible) toolbar.Follow(this, positionedBounds);
            if (clickThroughEar != null && ready && IsVisible) clickThroughEar.Follow(this, positionedBounds);
            palette?.Follow();
        }

        private CaptureAnnotationStyle AnnotationStyle(CaptureTool tool) =>
            annotationStyles.TryGetValue(tool, out var style) ? style : CaptureAnnotationStyle.Default;

        private void ApplyAnnotationStyle(CaptureAnnotationStyle style)
        {
            if (!editing.HasValue || !CaptureAnnotationOptions.Supports(editing.Value)) return;
            annotationStyles[editing.Value] = style;
            if (editing != CaptureTool.Text || typing == null) return;
            ApplyTextStyle(typing, style);
            ResizeTextEditor();
        }

        private static void ApplyTextStyle(TextBox field, CaptureAnnotationStyle style)
        {
            field.CaretBrush = field.Foreground = CaptureAnnotationDocument.CreateInk(style.Color);
            field.FontSize = style.FontSize;
        }

        private void RefreshAnnotations()
        {
            if (editing == CaptureTool.PickColor) HidePicker();
            preview.InvalidateVisual();
            if (ActiveToolbar != null) ActiveToolbar.CanUndo = document.CanUndo;
        }

        private void TrackPicker(Point local)
        {
            if (picker.Locked) return;
            pickerPoint = local;
            if (pickerFrame == null)
                pickerFrame = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => ShowPicker(pickerPoint, false)));
        }

        private void ShowPicker(Point local, bool pick)
        {
            if (pick) pickerFrame?.Abort();
            pickerFrame = null;
            if (!ready || !IsVisible || editing != CaptureTool.PickColor) return;
            var cursor = imagePanel.PointToScreen(local);
            picker.Update(document.ColorSource, ToSource(local), pick);
            palette.FollowPointer(new DrawingPoint((int)Math.Round(cursor.X), (int)Math.Round(cursor.Y)));
        }

        private void HidePicker()
        {
            pickerFrame?.Abort();
            pickerFrame = null;
            picker.Reset();
            palette?.Hide();
        }

        private void BeginGesture(object sender, MouseButtonEventArgs args)
        {
            FinishZoom(false);
            if (typing != null)
            {
                if (typing.IsMouseOver) return;
                if (!CommitText()) { args.Handled = true; return; }
            }
            if (!editing.HasValue)
            {
                if (selectionToolbar != null) return;
                if (args.ClickCount == 2)
                {
                    if (PreviewOnly || Incognito) Close();
                    else InvokeTool(CaptureTool.SaveDefault);
                }
                else BeginMove();
                args.Handled = true;
                return;
            }

            imagePanel.Focus();
            var local = args.GetPosition(imagePanel);
            if (editing == CaptureTool.PickColor)
                ShowPicker(local, true);
            else if (editing == CaptureTool.Text)
                BeginText(local);
            else
            {
                if (imagePanel.CaptureMouse()) BeginDrawing(editing.Value, ToSource(local));
            }
            args.Handled = true;
        }

        private void BeginDrawing(CaptureTool tool, Point point)
        {
            origin = point;
            drawing = true;
            var style = AnnotationStyle(tool);
            gesturePen = CaptureAnnotationDocument.CreatePen(style.Color, style.StrokeWidth);
            fillGesture = style.Filled;
            if (tool == CaptureTool.Pen)
            {
                brushPoints = new List<Point> { point };
                preview.SetStroke(brushPoints, gesturePen);
            }
            else preview.Set(tool, origin, point, gesturePen, fillGesture);
        }

        private void MoveGesture(object sender, MouseEventArgs args)
        {
            if (moving)
            {
                MoveWithCursor();
                if (args.LeftButton != MouseButtonState.Pressed) FinishMove();
                args.Handled = true;
                return;
            }
            if (!editing.HasValue) return;
            if (drawing && args.LeftButton == MouseButtonState.Pressed)
                UpdateDrawing(editing.Value, ToSource(args.GetPosition(imagePanel)));
            else if (editing == CaptureTool.PickColor)
                TrackPicker(args.GetPosition(imagePanel));
        }

        private void UpdateDrawing(CaptureTool tool, Point point)
        {
            if (brushPoints == null) preview.Set(tool, origin, point, gesturePen, fillGesture);
            else if (AppendBrushPoint(point)) preview.SetStroke(brushPoints, gesturePen);
        }

        private bool AppendBrushPoint(Point point)
        {
            if ((point - brushPoints[brushPoints.Count - 1]).LengthSquared < 0.25) return false;
            brushPoints.Add(point);
            return true;
        }

        private void EndGesture(object sender, MouseButtonEventArgs args)
        {
            if (moving)
            {
                MoveWithCursor();
                FinishMove();
                args.Handled = true;
                return;
            }
            if (!drawing || !editing.HasValue) return;
            FinishDrawing(editing.Value, ToSource(args.GetPosition(imagePanel)));
            args.Handled = true;
        }

        private void FinishDrawing(CaptureTool tool, Point point)
        {
            var points = brushPoints;
            var pen = gesturePen;
            var filled = fillGesture;
            if (points != null) AppendBrushPoint(point);
            ClearGesture();
            if (imagePanel.IsMouseCaptured) imagePanel.ReleaseMouseCapture();
            if (points != null) document.AddStroke(points, pen);
            else if (!document.Add(tool, origin, point, pen, filled)) return;
            HistoryChanged = true;
            RefreshAnnotations();
        }

        private void ClearGesture()
        {
            drawing = false;
            brushPoints = null;
            gesturePen = null;
            fillGesture = false;
            preview.Clear();
        }

        private void BeginMove()
        {
            if (!ready) return;
            dragStart = dragCursor = CaptureScreen.Cursor;
            dragAnchor = CurrentAnchor();
            if (!imagePanel.CaptureMouse()) return;
            moving = true;
        }

        private void MoveWithCursor()
        {
            dragCursor = CaptureScreen.Cursor;
            var position = DragTarget(dragAnchor, dragStart, dragCursor);
            if (position != positionedBounds.Location)
            {
                if (zoomSurface != null && !zoomIdle.IsEnabled) StopZoom();
                if (CaptureScreen.Move(host.Handle, position))
                {
                    zoomOrigin = DrawingRect.Empty;
                    positionedBounds.Location = position;
                    ownerBounds = positionedBounds;
                    FollowToolbar();
                }
            }
        }

        private void FinishMove()
        {
            moving = false;
            if (imagePanel.IsMouseCaptured) imagePanel.ReleaseMouseCapture();
            if (!ready || !IsVisible) return;
            if (dragStart != dragCursor)
            {
                var displays = CaptureScreen.GetDisplays();
                var origin = CaptureScreen.DisplayNear(dragStart, displays);
                var destination = CaptureScreen.DisplayNear(dragCursor, displays);
                if (origin != destination) ResizeFor(CurrentAnchor(), destination.WorkArea, preserveDisplayedScale: true);
            }
            if (dragWheelDelta != 0) QueueZoom(dragWheelDelta, dragCursor);
            dragWheelDelta = 0;
        }

        private static DrawingPoint DragTarget(DrawingPoint anchor, DrawingPoint start, DrawingPoint cursor) =>
            new DrawingPoint(anchor.X + cursor.X - start.X, anchor.Y + cursor.Y - start.Y);

        private Point ToSource(Point window)
        {
            double x = window.X * document.Source.PixelWidth / Math.Max(1, imagePanel.ActualWidth);
            double y = window.Y * document.Source.PixelHeight / Math.Max(1, imagePanel.ActualHeight);
            return new Point(Math.Max(0, Math.Min(x, document.Source.PixelWidth)),
                Math.Max(0, Math.Min(y, document.Source.PixelHeight)));
        }

        private void BeginText(Point local)
        {
            if (imagePanel.ActualWidth <= 2 * TextLeftInset || imagePanel.ActualHeight <= 2 * TextTopInset) return;
            textAnchor = local;
            var style = AnnotationStyle(CaptureTool.Text);
            var field = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                FontFamily = CaptureAnnotationDocument.TextFont,
                Background = Brushes.Transparent,
                Padding = new Thickness(TextLeftInset - TextBoxLinePadding, TextTopInset,
                    TextLeftInset - TextBoxLinePadding, TextTopInset),
                Template = TextEditorTemplate,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = TextHelp
            };
            ApplyTextStyle(field, style);
            System.Windows.Automation.AutomationProperties.SetName(field, "截图文字标注");
            System.Windows.Automation.AutomationProperties.SetHelpText(field, TextHelp);
            TextOptions.SetTextFormattingMode(field, TextFormattingMode.Ideal);
            field.PreviewMouseWheel += (sender, args) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                AdjustTextSize(args.Delta);
                args.Handled = true;
            };
            field.PreviewKeyDown += (sender, args) => args.Handled = HandleTextKey(args.Key, Keyboard.Modifiers);
            TextCompositionManager.AddPreviewTextInputStartHandler(field, (sender, args) => ChangeTextComposition(field, true));
            TextCompositionManager.AddPreviewTextInputUpdateHandler(field, (sender, args) => ChangeTextComposition(field, true));
            TextCompositionManager.AddPreviewTextInputHandler(field, (sender, args) => ChangeTextComposition(field, false));
            field.LostKeyboardFocus += (sender, args) => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!field.IsKeyboardFocusWithin) ChangeTextComposition(field, false);
            }));
            field.TextChanged += (sender, args) => ResizeTextEditor();
            typing = field;
            ResizeTextEditor();
            imagePanel.Children.Add(field);
            field.Focus();
        }

        private void AdjustTextSize(int wheelDelta)
        {
            if (typing == null || wheelDelta == 0) return;
            var current = AnnotationStyle(CaptureTool.Text);
            double size = Math.Max(8, Math.Min(72, current.FontSize + Math.Sign(wheelDelta) * 2));
            if (size == current.FontSize) return;
            var style = new CaptureAnnotationStyle(current.Color, current.StrokeWidth, size, current.Filled);
            ApplyAnnotationStyle(style);
            palette?.SetTextStyle(style);
        }

        private bool HandleTextKey(Key key, ModifierKeys modifiers)
        {
            if (typing == null || composingText || key == Key.ImeProcessed) return false;
            if (key == Key.Escape)
            {
                RemoveText();
                imagePanel.Focus();
                return true;
            }
            if (key != Key.Enter) return false;

            if (modifiers == ModifierKeys.Shift)
            {
                int start = typing.SelectionStart;
                typing.SelectedText = Environment.NewLine;
                typing.Select(start + Environment.NewLine.Length, 0);
                return true;
            }
            if (modifiers != ModifierKeys.None && modifiers != ModifierKeys.Control) return false;
            if (CommitText()) imagePanel.Focus();
            return true;
        }

        private void ChangeTextComposition(TextBox field, bool active)
        {
            if (typing == field) composingText = active;
        }

        private void ResizeTextEditor()
        {
            if (typing == null) return;
            var viewport = imagePanel.RenderSize;
            double available = Math.Max(1, viewport.Width - 2 * TextLeftInset);
            var text = CaptureAnnotationDocument.MeasureText(typing.Text, typing.FontSize, available);
            double width = Math.Max(22, Math.Ceiling(text.Width) + 2 * TextLeftInset + TextCaretRoom);
            double height = Math.Ceiling(text.Height) + 2 * TextTopInset;
            var bounds = TextEditorBounds(textAnchor, viewport, new Size(width, height));
            typing.Width = bounds.Width;
            typing.Height = bounds.Height;
            typing.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
        }

        private static Rect TextEditorBounds(Point anchor, Size viewport, Size desired)
        {
            double width = Math.Min(viewport.Width, desired.Width);
            double height = Math.Min(viewport.Height, desired.Height);
            double left = Math.Max(0, Math.Min(anchor.X - TextLeftInset, viewport.Width - width));
            double top = Math.Max(0, Math.Min(anchor.Y - TextTopInset, viewport.Height - height));
            return new Rect(left, top, width, height);
        }

        private bool CommitText()
        {
            if (typing == null) return true;
            if (composingText) return false;
            var text = typing.Text;
            double fontSize = typing.FontSize;
            var foreground = typing.Foreground;
            var at = ToSource(new Point(typing.Margin.Left + TextLeftInset, typing.Margin.Top + TextTopInset));
            var xScale = document.Source.PixelWidth / Math.Max(1, imagePanel.ActualWidth);
            double width = Math.Max(1, (typing.Width - 2 * TextLeftInset) * xScale);
            RemoveText();
            if (string.IsNullOrWhiteSpace(text)) return true;
            document.AddText(at, text, fontSize * xScale, width, foreground);
            HistoryChanged = true;
            RefreshAnnotations();
            return true;
        }

        private static readonly ControlTemplate TextEditorTemplate = CreateTextEditorTemplate();

        private static ControlTemplate CreateTextEditorTemplate()
        {
            var root = new FrameworkElementFactory(typeof(Grid));
            var input = new FrameworkElementFactory(typeof(Border));
            input.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            input.AppendChild(new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost"));
            root.AppendChild(input);
            root.AppendChild(new FrameworkElementFactory(typeof(CaptureTextOutline)));
            return new ControlTemplate(typeof(TextBox)) { VisualTree = root };
        }

        private void RemoveText()
        {
            if (typing == null) return;
            var field = typing;
            typing = null;
            composingText = false;
            imagePanel.Children.Remove(field);
        }

        private void EndMode(bool hidePalette = true)
        {
            bool wasBusy = BusyEditing;
            if (editing == CaptureTool.PickColor) HidePicker();
            RemoveText();
            editing = null;
            ActiveToolbar?.Select(null);
            if (hidePalette)
            {
                palette?.Hide();
                palette?.Detach();
            }
            ClearGesture();
            if (imagePanel.IsMouseCaptured) imagePanel.ReleaseMouseCapture();
            imagePanel.Cursor = Cursors.Arrow;
            if (wasBusy) MemoryReclaimer.NotifyRestStateChanged();
        }

        private bool CanZoom => ready && selectionToolbar == null && !BusyEditing;

        private void WheelAt(int delta, DrawingPoint pivot)
        {
            MemoryReclaimer.MarkZoomInput();
            if (moving) dragWheelDelta += delta;
            else QueueZoom(delta, pivot);
        }

        private void OnZoom(object sender, MouseWheelEventArgs args)
        {
            if (!CanZoom || args.Delta == 0) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                AdjustPinOpacity(args.Delta);
                args.Handled = true;
                return;
            }
            var target = (UIElement)sender;
            var pivot = target.PointToScreen(args.GetPosition(target));
            WheelAt(args.Delta, new DrawingPoint((int)Math.Round(pivot.X), (int)Math.Round(pivot.Y)));
            args.Handled = true;
        }

        internal void AdjustPinOpacity(int delta)
        {
            if (delta == 0) return;
            SetPinOpacity(pinOpacity + Math.Sign(delta) * 0.05);
        }

        internal void ResetPinOpacity() => SetPinOpacity(1.0);

        internal void SetPinOpacity(double value)
        {
            double clamped = Math.Max(0.20, Math.Min(1.0, Math.Round(value * 20) / 20.0));
            if (Math.Abs(pinOpacity - clamped) < 0.001) return;
            pinOpacity = clamped;
            Opacity = clamped;
            if (zoomSurface?.RootVisual is ZoomView activeZoom) activeZoom.Opacity = clamped;
            if (previousSurface?.RootVisual is ZoomView previousZoom) previousZoom.Opacity = clamped;
            SyncClickThroughEar();
        }

        internal bool SetClickThrough(bool enabled)
        {
            if (enabled && (!ready || IsCaptureEditor || PreviewOnly)) return false;
            if (IsClickThrough == enabled) return true;
            if (enabled)
            {
                StopZoom();
                EndMode();
                SetToolbar(false);
                if (imagePanel.ContextMenu != null) imagePanel.ContextMenu.IsOpen = false;
            }
            if (!WindowClickThrough.Set(this, enabled)) return false;
            IsClickThrough = enabled;
            SyncClickThroughEar();
            ClickThroughChanged?.Invoke(this, enabled);
            return true;
        }

        internal void RefreshClickThroughEar()
        {
            if (!ready || !IsVisible)
            {
                clickThroughEar?.UpdateState(IsClickThrough, ClickThroughShortcutText());
                return;
            }
            SyncClickThroughEar();
        }

        private static string ClickThroughShortcutText() =>
            GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));

        private void ToggleClickThroughFromEar()
        {
            bool next = !IsClickThrough;
            if (!SetClickThrough(next)) return;
            if (!next && IsVisible) Activate();
        }

        private void SyncClickThroughEar()
        {
            if (!ShouldShowClickThroughEar)
            {
                CloseClickThroughEar();
                return;
            }
            if (!IsVisible)
            {
                clickThroughEar?.UpdateState(IsClickThrough, ClickThroughShortcutText());
                return;
            }
            if (clickThroughEar == null)
                clickThroughEar = new ClickThroughEarWindow(ToggleClickThroughFromEar);
            clickThroughEar.UpdateState(IsClickThrough, ClickThroughShortcutText());
            clickThroughEar.Follow(this, positionedBounds);
        }

        private void CloseClickThroughEar()
        {
            var ear = clickThroughEar;
            clickThroughEar = null;
            ear?.CloseWithOwner();
        }

        internal void StopZoomForHide() => StopZoom();

        private static double WheelZoom(double scale, int delta) =>
            Math.Max(0.15, Math.Min(4, scale * Math.Pow(1.1, delta / 120d)));

        private void OnViewerKey(object sender, KeyEventArgs args)
        {
            if (typing != null) return;
            if (IsCaptureEditor && !drawing && args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
                !(args.OriginalSource is Button))
            {
                args.Handled = true;
                InvokeTool(CaptureTool.Confirm);
                return;
            }
            if (args.Key == Key.Escape || (selectionToolbar == null && !BusyEditing && !PreviewOnly && (args.Key == Key.Left || args.Key == Key.Right)) ||
                ((args.Key == Key.C || args.Key == Key.Z) && Keyboard.Modifiers == ModifierKeys.Control))
            {
                args.Handled = true;
                if (args.Key == Key.Escape) InvokeTool(CaptureTool.Cancel);
                else if (args.Key == Key.Left) InvokeTool(CaptureTool.Previous);
                else if (args.Key == Key.Right) InvokeTool(CaptureTool.Next);
                else InvokeTool(args.Key == Key.Z ? CaptureTool.Undo : CaptureTool.Copy);
            }
        }

        private DrawingPoint CurrentAnchor()
        {
            var origin = PointToScreen(new Point());
            return new DrawingPoint((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
        }

        private void ResizeFor(DrawingPoint anchor, DrawingRect? workArea = null, bool preserveDisplayedScale = false)
        {
            if (!ready || refreshingSize) return;
            zoomOrigin = DrawingRect.Empty;
            refreshingSize = true;
            try
            {
                var display = workArea ?? CaptureScreen.DisplayNear(anchor, CaptureScreen.GetDisplays()).WorkArea;
                var transform = host.CompositionTarget.TransformToDevice;
                var dpi = new DpiScale(transform.M11, transform.M22);
                var source = new DrawingSize(document.Source.PixelWidth, document.Source.PixelHeight);
                var fit = FitZoom(display, source);
                if (preserveDisplayedScale) zoom = Math.Min(displayedZoom, fit);
                displayedZoom = Math.Min(zoom, fit);
                var bounds = ScaledBounds(display, anchor, source, zoom);
                UpdateScalingMode(bounds.Size, source);

                // Keep the cached WPF startup size in sync while the HWND is still hidden.
                if (!IsVisible)
                {
                    ApplyImageSize(bounds.Size, dpi);
                    Width = bounds.Width / dpi.DpiScaleX;
                    Height = bounds.Height / dpi.DpiScaleY;
                }
                else if (bounds == positionedBounds && anchor == bounds.Location &&
                    Math.Abs(ActualWidth * dpi.DpiScaleX - bounds.Width) < 1 &&
                    Math.Abs(ActualHeight * dpi.DpiScaleY - bounds.Height) < 1 &&
                    dpi.DpiScaleX == positionedDpi.DpiScaleX && dpi.DpiScaleY == positionedDpi.DpiScaleY)
                {
                    FollowToolbar();
                    return;
                }

                // Apply both axes and position in one native operation. WM_SIZE updates WPF's size.
                CaptureScreen.Position(this, bounds);
                positionedBounds = bounds;
                ownerBounds = bounds;
                positionedDpi = dpi;
                FollowToolbar();
            }
            finally { refreshingSize = false; }
        }

        private void ApplyImageSize(DrawingSize physical, DpiScale dpi)
        {
            imagePanel.Width = physical.Width / dpi.DpiScaleX;
            imagePanel.Height = physical.Height / dpi.DpiScaleY;
            if (document != null) UpdateScalingMode(physical, new DrawingSize(document.Source.PixelWidth, document.Source.PixelHeight));
        }

        private void UpdateScalingMode(DrawingSize physical, DrawingSize source)
        {
            var mode = ScalingModeFor(physical, source);
            if (RenderOptions.GetBitmapScalingMode(bitmapView) != mode)
                RenderOptions.SetBitmapScalingMode(bitmapView, mode);
            if (RenderOptions.GetBitmapScalingMode(preview) != mode)
                RenderOptions.SetBitmapScalingMode(preview, mode);
        }

        private static BitmapScalingMode ScalingModeFor(DrawingSize physical, DrawingSize source) =>
            physical.Width == source.Width && physical.Height == source.Height
                ? BitmapScalingMode.NearestNeighbor
                : BitmapScalingMode.Fant;

        private static DrawingRect ScaledBounds(DrawingRect display, DrawingPoint anchor, DrawingSize source, double zoom)
        {
            double scale = Math.Min(zoom, FitZoom(display, source));
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            int left = Math.Max(display.Left, Math.Min(anchor.X, display.Right - width));
            int top = Math.Max(display.Top, Math.Min(anchor.Y, display.Bottom - height));
            return new DrawingRect(left, top, width, height);
        }

        private static DrawingRect ZoomBounds(DrawingRect display, DrawingRect current, DrawingPoint cursor, DrawingSize source, double zoom)
        {
            double scale = Math.Min(zoom, FitZoom(display, source));
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            double pivotX, pivotY, ratioX, ratioY;
            if (current.Width > 0 && current.Height > 0 && current.Contains(cursor))
            {
                pivotX = cursor.X;
                pivotY = cursor.Y;
                ratioX = (cursor.X - current.Left) / (double)current.Width;
                ratioY = (cursor.Y - current.Top) / (double)current.Height;
            }
            else
            {
                pivotX = current.Left + current.Width * 0.5;
                pivotY = current.Top + current.Height * 0.5;
                ratioX = 0.5;
                ratioY = 0.5;
            }
            int left = Math.Max(display.Left, Math.Min((int)Math.Round(pivotX - ratioX * width), display.Right - width));
            int top = Math.Max(display.Top, Math.Min((int)Math.Round(pivotY - ratioY * height), display.Bottom - height));
            return new DrawingRect(left, top, width, height);
        }

        private static double FitZoom(DrawingRect display, DrawingSize source) =>
            Math.Min(display.Width / (double)source.Width, display.Height / (double)source.Height);

        // Start from the visible size so extra scrolling at the monitor's limit cannot build up.
        private static double FittedWheelZoom(double scale, int delta, double fit) =>
            Math.Min(fit, WheelZoom(Math.Min(scale, fit), delta));

        private sealed class ImageFrame : FrameworkElement
        {
            private static readonly Brush Outside = FrameBrush(Color.FromArgb(154, 38, 48, 62));
            private static readonly Brush Inside = FrameBrush(Color.FromArgb(110, 255, 255, 255));

            protected override void OnRender(DrawingContext drawing)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                Draw(drawing, new Rect(RenderSize), 1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
            }

            internal static void Draw(DrawingContext drawing, Rect frame, double pixelX, double pixelY)
            {
                double x = Math.Min(pixelX, frame.Width / 2);
                double y = Math.Min(pixelY, frame.Height / 2);
                if (x <= 0 || y <= 0) return;
                DrawFrame(drawing, Outside, frame, x, y);
                if (frame.Width < 4 * x || frame.Height < 4 * y) return;
                frame.Inflate(-x, -y);
                DrawFrame(drawing, Inside, frame, x, y);
            }

            private static void DrawFrame(DrawingContext drawing, Brush brush, Rect frame, double x, double y)
            {
                drawing.DrawRectangle(brush, null, new Rect(frame.Left, frame.Top, frame.Width, y));
                drawing.DrawRectangle(brush, null, new Rect(frame.Left, frame.Bottom - y, frame.Width, y));
                drawing.DrawRectangle(brush, null, new Rect(frame.Left, frame.Top + y, x, frame.Height - 2 * y));
                drawing.DrawRectangle(brush, null, new Rect(frame.Right - x, frame.Top + y, x, frame.Height - 2 * y));
            }

            private static Brush FrameBrush(Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }

        private sealed class AnnotationSurface : FrameworkElement
        {
            private CaptureAnnotationDocument document;
            private CaptureTool action;
            private Point start;
            private Point end;
            private Pen pen;
            private bool filled;
            private IReadOnlyList<Point> stroke;
            private bool drawingGesture;

            internal void SetDocument(CaptureAnnotationDocument value)
            {
                document = value;
                stroke = null;
                drawingGesture = false;
                InvalidateVisual();
            }

            internal void Set(CaptureTool tool, Point origin, Point current, Pen outline, bool fill)
            {
                if (drawingGesture && stroke == null && action == tool && start == origin && end == current &&
                    pen == outline && filled == fill) return;
                action = tool;
                start = origin;
                end = current;
                pen = outline;
                filled = fill;
                stroke = null;
                drawingGesture = true;
                InvalidateVisual();
            }

            internal void SetStroke(IReadOnlyList<Point> points, Pen outline)
            {
                stroke = points;
                pen = outline;
                drawingGesture = true;
                InvalidateVisual();
            }

            internal void Clear()
            {
                if (!drawingGesture) return;
                drawingGesture = false;
                stroke = null;
                pen = null;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawing)
            {
                if (document == null || (!drawingGesture && !document.CanUndo)) return;
                var bounds = document.Bounds;
                drawing.PushTransform(new ScaleTransform(ActualWidth / bounds.Width, ActualHeight / bounds.Height));
                document.DrawMarks(drawing);
                if (stroke != null) CaptureAnnotationDocument.DrawStroke(drawing, stroke, pen);
                else if (drawingGesture) CaptureAnnotationDocument.DrawGesture(drawing, action, start, end, pen, filled);
                drawing.Pop();
            }
        }
    }
}
