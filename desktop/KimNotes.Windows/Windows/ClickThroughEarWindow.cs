using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;

namespace KimNotes.Windows.Presentation
{
    internal sealed class ClickThroughEarWindow : Window, ISoftwareSurfaceWindow
    {
        internal const double EarWidth = 32;
        internal const double ProtrudeHeight = 16;
        internal const double EarHeight = 20;
        internal const double SidePadding = 3;
        internal const double TopPadding = 4;
        internal const double BottomPadding = 2;
        internal const double PinRightInset = 3;
        internal const double NoteRightInset = 12;
        internal const double RightInset = PinRightInset;
        internal const double WindowWidth = EarWidth + SidePadding * 2;
        internal const double WindowHeight = TopPadding + EarHeight + BottomPadding;
        internal const double TopAnchorOffset = TopPadding + ProtrudeHeight;
        internal const double BottomAnchorOffset = BottomPadding + (EarHeight - ProtrudeHeight);

        private static readonly Geometry EarL = Freeze(Geometry.Parse(
            "M 10.6,10.8 C 7.0,10.6 2.2,12.2 2.0,14.5 C 1.8,16.2 6.2,16.7 10.6,15.3 Z"));
        private static readonly Geometry EarR = Freeze(Geometry.Parse(
            "M 29.4,10.8 C 33.0,10.6 37.8,12.2 38.0,14.5 C 38.2,16.2 33.8,16.7 29.4,15.3 Z"));
        private static readonly Geometry FaceFill = Freeze(Geometry.Parse(
            "M 8.8,20 C 8.6,14.2 10.8,9.6 20.0,9.6 C 29.2,9.6 31.4,14.2 31.2,20 Z"));
        private static readonly Geometry FaceSideStroke = Freeze(Geometry.Parse(
            "M 8.8,20 C 8.6,14.6 10.3,11.4 11.4,10.6 M 31.2,20 C 31.4,14.6 29.7,11.4 28.6,10.6"));
        private static readonly Geometry WoolCloud = Freeze(Geometry.Parse(
            "M 9.2,12.0 C 6.6,10.8 6.8,6.8 9.8,5.6 C 10.6,2.8 14.4,1.9 16.6,3.6 C 18.2,1.2 21.8,1.2 23.4,3.6 C 25.6,1.9 29.4,2.8 30.2,5.6 C 33.2,6.8 33.4,10.8 30.8,12.0 C 28.6,13.1 26.1,12.5 24.6,11.3 C 22.6,12.6 17.4,12.6 15.4,11.3 C 13.9,12.5 11.4,13.1 9.2,12.0 Z"));
        private static readonly Geometry TopPawL = Freeze(Geometry.Parse(
            "M 9.4,20.1 C 9.2,18.5 10.2,18.0 11.7,18.0 C 13.2,18.0 14.0,18.7 14.0,20.1 C 14.0,21.4 13.1,22.4 11.7,22.4 C 10.3,22.4 9.6,21.4 9.4,20.1 Z"));
        private static readonly Geometry TopPawR = Freeze(Geometry.Parse(
            "M 26.0,20.1 C 26.0,18.7 26.8,18.0 28.3,18.0 C 29.8,18.0 30.8,18.5 30.6,20.1 C 30.4,21.4 29.7,22.4 28.3,22.4 C 26.9,22.4 26.0,21.4 26.0,20.1 Z"));
        private static readonly Geometry HoldPawL = Freeze(Geometry.Parse(
            "M 6.0,5.9 C 5.8,4.2 6.8,3.0 8.3,3.0 C 9.8,3.0 10.6,4.2 10.6,5.9 C 10.6,7.6 9.6,8.5 8.3,8.5 C 7.0,8.5 6.2,7.6 6.0,5.9 Z"));
        private static readonly Geometry HoldPawR = Freeze(Geometry.Parse(
            "M 29.4,5.9 C 29.4,4.2 30.2,3.0 31.7,3.0 C 33.2,3.0 34.2,4.2 34.0,5.9 C 33.8,7.6 33.0,8.5 31.7,8.5 C 30.4,8.5 29.4,7.6 29.4,5.9 Z"));
        private static readonly Geometry SmileArc = Freeze(Geometry.Parse("M 18.6,16.5 Q 20.0,18.1 21.4,16.5"));
        private static readonly Geometry ClosedEyeL = Freeze(Geometry.Parse("M 13.7,15.8 Q 15.3,13.9 16.9,15.8"));
        private static readonly Geometry ClosedEyeR = Freeze(Geometry.Parse("M 23.1,15.8 Q 24.7,13.9 26.3,15.8"));
        private static readonly Geometry MiniNoteSquiggle = Freeze(Geometry.Parse("M 1.2,2.2 L 2.5,1.2 L 3.4,2.8 L 4.5,1.7"));

        private static readonly TranslateTransform BottomHoldHeadShift = FreezeTransform(new TranslateTransform(0, 5.0));
        private static readonly TranslateTransform TopPawShadowShift = FreezeTransform(new TranslateTransform(0, 1.0));
        private static readonly TranslateTransform HoldPawShadowShift = FreezeTransform(new TranslateTransform(0, -0.9));
        private static readonly RotateTransform MiniNoteRotate = FreezeTransform(new RotateTransform(24));

        private static readonly Brush HitTargetBrush = FreezeBrush(Color.FromArgb(1, 0, 0, 0));
        private static readonly Brush PawShadowBrush = FreezeBrush(Color.FromArgb(68, 12, 18, 28));
        private static readonly Brush MiniNoteFill = FreezeBrush(Color.FromRgb(254, 227, 122));
        private static readonly Brush BlushBrush = FreezeBrush(Color.FromRgb(255, 178, 162));

        private static readonly Brush LightWoolRest = FreezeBrush(Color.FromRgb(249, 242, 226));
        private static readonly Brush LightWoolHover = FreezeBrush(Color.FromRgb(255, 249, 238));
        private static readonly Brush DarkWoolRest = FreezeBrush(Color.FromRgb(43, 53, 71));
        private static readonly Brush DarkWoolHover = FreezeBrush(Color.FromRgb(53, 65, 86));

        private static readonly Brush LightOutlineRest = FreezeBrush(Color.FromRgb(77, 55, 39));
        private static readonly Brush DarkOutlineRest = FreezeBrush(Color.FromRgb(122, 136, 162));
        private static readonly Brush LightEyeRest = FreezeBrush(Color.FromRgb(70, 48, 33));
        private static readonly Brush DarkEyeRest = FreezeBrush(Color.FromRgb(34, 42, 57));

        private static readonly Brush LightFaceRest = Brushes.White;
        private static readonly Brush DarkFaceRest = FreezeBrush(Color.FromRgb(221, 230, 242));
        private static readonly Brush DarkFaceHover = FreezeBrush(Color.FromRgb(233, 240, 250));
        private static readonly Brush LightFaceActive = FreezeBrush(Color.FromRgb(255, 254, 250));
        private static readonly Brush DarkFaceActive = FreezeBrush(Color.FromRgb(244, 248, 255));

        private static readonly Brush LightPawFill = FreezeBrush(Color.FromRgb(250, 244, 230));
        private static readonly Brush DarkPawFill = FreezeBrush(Color.FromRgb(229, 236, 246));
        private static readonly Brush ActivePawFill = FreezeBrush(Color.FromRgb(255, 252, 244));

        private readonly Action onToggle;
        private readonly double rightInset;
        private readonly Viewbox earHost;
        private readonly Canvas innerCanvas;
        private readonly Rectangle hitTarget;
        private readonly Canvas headCanvas;
        private readonly DropShadowEffect shadowEffect;
        private readonly Path[] shadowPaths;
        private readonly Canvas hoverGlowGroup;
        private readonly Path[] hoverGlowPaths;
        private readonly Path earLeftPath;
        private readonly Path earRightPath;
        private readonly Path faceFillPath;
        private readonly Path faceSideStrokePath;
        private readonly Ellipse cheekLeft;
        private readonly Ellipse cheekRight;
        private readonly Ellipse openEyeLeft;
        private readonly Ellipse openEyeRight;
        private readonly Path closedEyeLeft;
        private readonly Path closedEyeRight;
        private readonly Path smilePath;
        private readonly Path woolPath;
        private readonly Border miniNoteBorder;
        private readonly Path miniNoteSquiggle;
        private readonly Path pawLeftShadow;
        private readonly Path pawRightShadow;
        private readonly Path pawLeftPath;
        private readonly Path pawRightPath;
        private readonly RoundedToolTip toolTip;

        private HwndSource source;
        private IReadOnlyList<CaptureDisplay> displays;
        private DrawingRect positioned, attachedBounds;
        private NoteTheme overrideTheme;
        private bool isActive;
        private bool isHover;
        private bool themeSubscribed;
        private bool closed;

        internal ClickThroughEarWindow(Action onToggle, double rightInset = PinRightInset)
        {
            this.onToggle = onToggle;
            this.rightInset = rightInset;
            MemoryReclaimer.TrackWindow(this);
            DesktopCardTheme.UseOn(this);

            Title = "鼠标穿透";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Width = WindowWidth;
            Height = WindowHeight;

            shadowEffect = new DropShadowEffect
            {
                Color = Color.FromRgb(16, 22, 32),
                BlurRadius = 4.5,
                ShadowDepth = 0.8,
                Direction = 90,
                Opacity = 0.16,
                RenderingBias = RenderingBias.Performance
            };
            var shadowGroup = new Canvas
            {
                Width = 40,
                Height = 25,
                IsHitTestVisible = false,
                Effect = shadowEffect
            };
            var shadowGeos = new[] { EarL, EarR, FaceFill, WoolCloud };
            shadowPaths = new Path[shadowGeos.Length];
            for (int i = 0; i < shadowGeos.Length; i++)
            {
                var sp = new Path { Data = shadowGeos[i], IsHitTestVisible = false };
                shadowPaths[i] = sp;
                shadowGroup.Children.Add(sp);
            }

            hoverGlowGroup = new Canvas
            {
                Width = 40,
                Height = 25,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            var glowGeos = new[] { EarL, EarR, WoolCloud };
            hoverGlowPaths = new Path[glowGeos.Length];
            for (int i = 0; i < glowGeos.Length; i++)
            {
                var gp = new Path
                {
                    Data = glowGeos[i],
                    StrokeThickness = 3.2,
                    Opacity = 0.28,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false
                };
                hoverGlowPaths[i] = gp;
                hoverGlowGroup.Children.Add(gp);
            }

            earLeftPath = new Path { Data = EarL, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
            earRightPath = new Path { Data = EarR, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
            faceFillPath = new Path { Data = FaceFill, IsHitTestVisible = false };
            faceSideStrokePath = new Path
            {
                Data = FaceSideStroke,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };

            cheekLeft = new Ellipse { Width = 3.2, Height = 1.7, Fill = BlushBrush, IsHitTestVisible = false };
            Canvas.SetLeft(cheekLeft, 12.0);
            Canvas.SetTop(cheekLeft, 16.2);
            cheekRight = new Ellipse { Width = 3.2, Height = 1.7, Fill = BlushBrush, IsHitTestVisible = false };
            Canvas.SetLeft(cheekRight, 24.6);
            Canvas.SetTop(cheekRight, 16.2);

            openEyeLeft = new Ellipse { Width = 2.6, Height = 2.8, IsHitTestVisible = false };
            Canvas.SetLeft(openEyeLeft, 14.0);
            Canvas.SetTop(openEyeLeft, 13.8);
            openEyeRight = new Ellipse { Width = 2.6, Height = 2.8, IsHitTestVisible = false };
            Canvas.SetLeft(openEyeRight, 23.4);
            Canvas.SetTop(openEyeRight, 13.8);

            closedEyeLeft = new Path
            {
                Data = ClosedEyeL,
                StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            closedEyeRight = new Path
            {
                Data = ClosedEyeR,
                StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };

            smilePath = new Path
            {
                Data = SmileArc,
                StrokeThickness = 1.15,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            woolPath = new Path
            {
                Data = WoolCloud,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };

            miniNoteSquiggle = new Path
            {
                Data = MiniNoteSquiggle,
                StrokeThickness = 0.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            miniNoteBorder = new Border
            {
                Width = 6.2,
                Height = 5.8,
                CornerRadius = new CornerRadius(1.0),
                Background = MiniNoteFill,
                BorderThickness = new Thickness(1.05),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = MiniNoteRotate,
                IsHitTestVisible = false,
                Child = miniNoteSquiggle
            };
            Canvas.SetLeft(miniNoteBorder, 25.0);
            Canvas.SetTop(miniNoteBorder, 1.8);

            headCanvas = new Canvas { Width = 40, Height = 25, IsHitTestVisible = false };
            headCanvas.Children.Add(shadowGroup);
            headCanvas.Children.Add(hoverGlowGroup);
            headCanvas.Children.Add(earLeftPath);
            headCanvas.Children.Add(earRightPath);
            headCanvas.Children.Add(faceFillPath);
            headCanvas.Children.Add(faceSideStrokePath);
            headCanvas.Children.Add(cheekLeft);
            headCanvas.Children.Add(cheekRight);
            headCanvas.Children.Add(openEyeLeft);
            headCanvas.Children.Add(openEyeRight);
            headCanvas.Children.Add(closedEyeLeft);
            headCanvas.Children.Add(closedEyeRight);
            headCanvas.Children.Add(smilePath);
            headCanvas.Children.Add(woolPath);
            headCanvas.Children.Add(miniNoteBorder);

            pawLeftShadow = new Path
            {
                Data = TopPawL,
                Fill = PawShadowBrush,
                RenderTransform = TopPawShadowShift,
                IsHitTestVisible = false
            };
            pawRightShadow = new Path
            {
                Data = TopPawR,
                Fill = PawShadowBrush,
                RenderTransform = TopPawShadowShift,
                IsHitTestVisible = false
            };
            pawLeftPath = new Path
            {
                Data = TopPawL,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            pawRightPath = new Path
            {
                Data = TopPawR,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };

            hitTarget = new Rectangle
            {
                Width = 40,
                Height = 23,
                Fill = HitTargetBrush
            };
            Canvas.SetTop(hitTarget, 0);

            innerCanvas = new Canvas
            {
                Width = 40,
                Height = 25
            };
            innerCanvas.Children.Add(hitTarget);
            innerCanvas.Children.Add(headCanvas);
            innerCanvas.Children.Add(pawLeftShadow);
            innerCanvas.Children.Add(pawRightShadow);
            innerCanvas.Children.Add(pawLeftPath);
            innerCanvas.Children.Add(pawRightPath);

            toolTip = new RoundedToolTip
            {
                Placement = PlacementMode.Top,
                VerticalOffset = -4
            };
            toolTip.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.Surface);
            toolTip.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.Line);
            toolTip.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);

            earHost = new Viewbox
            {
                Width = EarWidth,
                Height = EarHeight,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(SidePadding, TopPadding, SidePadding, BottomPadding),
                Cursor = Cursors.Hand,
                Child = innerCanvas,
                ToolTip = toolTip
            };
            earHost.MouseEnter += (sender, args) =>
            {
                isHover = true;
                ApplyVisualState();
            };
            earHost.MouseLeave += (sender, args) =>
            {
                isHover = false;
                ApplyVisualState();
            };
            earHost.MouseLeftButtonUp += (sender, args) =>
            {
                args.Handled = true;
                this.onToggle?.Invoke();
            };

            // The native bounds follow the destination's pixels. Scale the
            // drawing and its hit target together, including the edge padding.
            Content = new Viewbox
            {
                Stretch = Stretch.Fill,
                Child = new Grid
                {
                    Width = WindowWidth,
                    Height = WindowHeight,
                    Background = Brushes.Transparent,
                    Children = { earHost }
                }
            };

            UpdateState(false, null);
        }

        internal bool IsActiveState => isActive;
        internal bool IsFlipped { get; private set; }
        internal string ToolTipText => toolTip.Content as string;

        internal void ApplyNoteTheme(NoteTheme theme)
        {
            overrideTheme = theme == null ? null : NoteTheme.All[NoteThemeBrushes.DisplayThemeId(theme.Id)];
            if (overrideTheme != null)
            {
                toolTip.Background = NoteThemeBrushes.Surface(overrideTheme);
                toolTip.BorderBrush = NoteThemeBrushes.Divider(overrideTheme);
                toolTip.Foreground = NoteThemeBrushes.ChromeText(overrideTheme);
            }
            else
            {
                toolTip.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.Surface);
                toolTip.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.Line);
                toolTip.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            }
            ApplyVisualState();
        }

        internal void HideTemporarily()
        {
            if (!closed && IsVisible) Hide();
        }

        internal void UpdateState(bool active, string shortcut)
        {
            isActive = active;
            string prefix = active ? "点击关闭鼠标穿透" : "点击开启鼠标穿透";
            toolTip.Content = string.IsNullOrEmpty(shortcut)
                ? prefix
                : $"{prefix}（{shortcut}）";
            ApplyVisualState();
        }

        internal void Follow(Window owner, DrawingRect image)
        {
            if (closed) return;
            bool targetTopmost = owner == null || owner.Topmost;
            if (IsVisible && Topmost != targetTopmost) Topmost = targetTopmost;
            if (Owner == null && owner != null && owner.IsLoaded && owner.IsVisible &&
                new WindowInteropHelper(owner).Handle != IntPtr.Zero)
            {
                try { Owner = owner; }
                catch (InvalidOperationException) { }
            }
            attachedBounds = image;
            if (!IsVisible || displays == null)
            {
                try { displays = CaptureScreen.GetDisplays(); }
                catch (InvalidOperationException) { return; } // No active display during a mode change.
            }
            // The toggle reaches a neighbouring display well before the centre
            // of a wide note does. Follow the top-right attachment point.
            var ownerScale = VisualTreeHelper.GetDpi(owner ?? this).DpiScaleX;
            var anchor = new DrawingPoint(image.Right - (int)Math.Round((rightInset + EarWidth / 2) * ownerScale), image.Top);
            var workArea = CaptureScreen.DisplayNear(anchor, displays).WorkArea;
            if (source == null)
            {
                CaptureScreen.Position(this, new DrawingRect(workArea.Left, workArea.Top, 1, 1));
                source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                source.AddHook(HandleMessage);
                // WPF's automatic DPI resize activates this owned HWND, which
                // takes focus from the editor and fades its title bar. The
                // explicit moves below always preserve activation.
                source.DpiChanged += (sender, args) => args.Handled = true;
            }

            PositionEar(image, workArea, NotePlacement.DpiAt(workArea.Location, owner ?? this), targetTopmost);
        }

        private void PositionEar(DrawingRect image, DrawingRect workArea, DpiScale dpi, bool targetTopmost)
        {
            var bounds = Place(image, workArea, dpi.DpiScaleX, dpi.DpiScaleY, rightInset, displays, out bool flip);
            SetFlipped(flip);
            if (!IsVisible)
            {
                if (Topmost != targetTopmost) Topmost = targetTopmost;
                var scale = VisualTreeHelper.GetDpi(this);
                Width = bounds.Width / scale.DpiScaleX;
                Height = bounds.Height / scale.DpiScaleY;
                CaptureScreen.Position(this, bounds);
                Show();
            }
            else if (bounds == positioned) return;
            else if (bounds.Size != positioned.Size) CaptureScreen.Position(this, bounds);
            else if (!CaptureScreen.Move(source.Handle, bounds.Location)) return;
            positioned = bounds;
        }

        internal void CloseWithOwner()
        {
            if (!closed) Close();
        }

        internal static DrawingRect Place(DrawingRect image, DrawingRect workArea, double scaleX, double scaleY, out bool flipped) =>
            Place(image, workArea, scaleX, scaleY, PinRightInset, out flipped);

        internal static DrawingRect Place(DrawingRect image, DrawingRect workArea, double scaleX, double scaleY,
            double rightInset, out bool flipped) =>
            Place(image, workArea, scaleX, scaleY, rightInset, null, out flipped);

        private static DrawingRect Place(DrawingRect image, DrawingRect workArea, double scaleX, double scaleY,
            double rightInset, IReadOnlyList<CaptureDisplay> displays, out bool flipped)
        {
            int winW = Math.Max(1, (int)Math.Round(WindowWidth * scaleX));
            int winH = Math.Max(1, (int)Math.Round(WindowHeight * scaleY));
            int earW = Math.Max(1, (int)Math.Round(EarWidth * scaleX));
            int protrudeH = Math.Max(1, (int)Math.Round(ProtrudeHeight * scaleY));
            int topAnchor = (int)Math.Round(TopAnchorOffset * scaleY);
            int bottomAnchor = (int)Math.Round(BottomAnchorOffset * scaleY);
            int sidePad = (int)Math.Round(SidePadding * scaleX);
            int inset = (int)Math.Round(rightInset * scaleX);
            int desiredLeft = image.Right - inset - earW - sidePad;
            int left = Math.Max(workArea.Left, Math.Min(desiredLeft, Math.Max(workArea.Left, workArea.Right - winW)));

            bool fitsAbove = image.Top - protrudeH >= workArea.Top;
            bool fitsBelow = image.Bottom + protrudeH <= workArea.Bottom;
            int top;
            if (fitsAbove)
            {
                flipped = false;
                top = image.Top - topAnchor;
            }
            else if (fitsBelow)
            {
                flipped = true;
                top = image.Bottom - bottomAnchor;
            }
            else
            {
                flipped = false;
                top = workArea.Top;
            }
            // Straddle a shared edge only when the entire overhang is visible.
            // A gap, an outer edge or a taskbar still requires clamping.
            if (left != desiredLeft && displays != null && displays.Count > 1)
            {
                var overhang = desiredLeft < left
                    ? DrawingRect.FromLTRB(desiredLeft, top, left, top + winH)
                    : DrawingRect.FromLTRB(left + winW, top, desiredLeft + winW, top + winH);
                foreach (var display in displays)
                    if (display.WorkArea.Contains(overhang)) { left = desiredLeft; break; }
            }
            return new DrawingRect(left, top, winW, winH);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (!themeSubscribed)
            {
                DesktopCardTheme.Changed += OnThemeChanged;
                themeSubscribed = true;
            }
            ApplyVisualState();
        }

        protected override void OnClosed(EventArgs e)
        {
            closed = true;
            if (themeSubscribed)
            {
                DesktopCardTheme.Changed -= OnThemeChanged;
                themeSubscribed = false;
            }
            if (source != null && !source.IsDisposed) source.RemoveHook(HandleMessage);
            base.OnClosed(e);
        }

        private void OnThemeChanged()
        {
            if (closed || overrideTheme != null) return;
            if (Dispatcher.CheckAccess()) ApplyVisualState();
            else Dispatcher.BeginInvoke(new Action(ApplyVisualState));
        }

        private void SetFlipped(bool flip)
        {
            if (IsFlipped == flip) return;
            IsFlipped = flip;
            if (flip)
            {
                earHost.Margin = new Thickness(SidePadding, BottomPadding, SidePadding, TopPadding);
                Canvas.SetTop(hitTarget, 2);
                headCanvas.RenderTransform = BottomHoldHeadShift;
                shadowEffect.Direction = 270;
                pawLeftShadow.Data = HoldPawL;
                pawRightShadow.Data = HoldPawR;
                pawLeftShadow.RenderTransform = HoldPawShadowShift;
                pawRightShadow.RenderTransform = HoldPawShadowShift;
                pawLeftPath.Data = HoldPawL;
                pawRightPath.Data = HoldPawR;
                toolTip.Placement = PlacementMode.Bottom;
                toolTip.VerticalOffset = 4;
            }
            else
            {
                earHost.Margin = new Thickness(SidePadding, TopPadding, SidePadding, BottomPadding);
                Canvas.SetTop(hitTarget, 0);
                headCanvas.RenderTransform = Transform.Identity;
                shadowEffect.Direction = 90;
                pawLeftShadow.Data = TopPawL;
                pawRightShadow.Data = TopPawR;
                pawLeftShadow.RenderTransform = TopPawShadowShift;
                pawRightShadow.RenderTransform = TopPawShadowShift;
                pawLeftPath.Data = TopPawL;
                pawRightPath.Data = TopPawR;
                toolTip.Placement = PlacementMode.Top;
                toolTip.VerticalOffset = -4;
            }
        }

        private void ApplyVisualState()
        {
            var theme = overrideTheme ?? DesktopCardTheme.Current;
            bool dark = NoteThemeBrushes.IsDark(theme);
            Color accentColor = (NoteThemeBrushes.Accent(theme) as SolidColorBrush)?.Color
                ?? (dark ? Color.FromRgb(91, 155, 255) : Color.FromRgb(45, 122, 87));
            var accentBrush = FreezeBrush(accentColor);

            Brush woolBrush;
            Brush outlineBrush;
            Brush faceBrush;
            Brush eyeBrush;
            Brush pawFillBrush;
            Brush pawStrokeBrush;
            double strokeWidth;

            if (isActive)
            {
                Color activeColor = isHover
                    ? Color.FromRgb((byte)(accentColor.R * 0.84), (byte)(accentColor.G * 0.84), (byte)(accentColor.B * 0.84))
                    : accentColor;

                woolBrush = FreezeBrush(activeColor);
                outlineBrush = woolBrush;
                pawFillBrush = ActivePawFill;
                pawStrokeBrush = outlineBrush;
                faceBrush = dark ? DarkFaceActive : LightFaceActive;
                eyeBrush = woolBrush;
                strokeWidth = 1.25;

                openEyeLeft.Visibility = Visibility.Collapsed;
                openEyeRight.Visibility = Visibility.Collapsed;
                closedEyeLeft.Visibility = Visibility.Visible;
                closedEyeRight.Visibility = Visibility.Visible;
                cheekLeft.Opacity = 0.85;
                cheekRight.Opacity = 0.85;
                shadowEffect.Opacity = isHover ? 0.24 : 0.16;

                foreach (var gp in hoverGlowPaths) gp.Stroke = accentBrush;
                hoverGlowGroup.Visibility = isHover ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                woolBrush = isHover
                    ? (dark ? DarkWoolHover : LightWoolHover)
                    : (dark ? DarkWoolRest : LightWoolRest);
                outlineBrush = isHover
                    ? accentBrush
                    : (dark ? DarkOutlineRest : LightOutlineRest);
                pawFillBrush = dark ? DarkPawFill : LightPawFill;
                pawStrokeBrush = outlineBrush;
                faceBrush = dark ? (isHover ? DarkFaceHover : DarkFaceRest) : LightFaceRest;
                eyeBrush = dark ? DarkEyeRest : LightEyeRest;
                strokeWidth = isHover ? 1.45 : 1.25;

                openEyeLeft.Visibility = Visibility.Visible;
                openEyeRight.Visibility = Visibility.Visible;
                closedEyeLeft.Visibility = Visibility.Collapsed;
                closedEyeRight.Visibility = Visibility.Collapsed;
                cheekLeft.Opacity = 0.72;
                cheekRight.Opacity = 0.72;
                shadowEffect.Opacity = isHover ? 0.24 : 0.16;
                hoverGlowGroup.Visibility = Visibility.Collapsed;
            }

            foreach (var sp in shadowPaths) sp.Fill = woolBrush;

            earLeftPath.Fill = woolBrush;
            earRightPath.Fill = woolBrush;
            earLeftPath.Stroke = outlineBrush;
            earRightPath.Stroke = outlineBrush;
            earLeftPath.StrokeThickness = strokeWidth;
            earRightPath.StrokeThickness = strokeWidth;

            faceFillPath.Fill = faceBrush;
            faceSideStrokePath.Stroke = outlineBrush;
            faceSideStrokePath.StrokeThickness = strokeWidth;

            openEyeLeft.Fill = eyeBrush;
            openEyeRight.Fill = eyeBrush;
            closedEyeLeft.Stroke = eyeBrush;
            closedEyeRight.Stroke = eyeBrush;
            smilePath.Stroke = eyeBrush;

            woolPath.Fill = woolBrush;
            woolPath.Stroke = outlineBrush;
            woolPath.StrokeThickness = strokeWidth;

            miniNoteBorder.BorderBrush = outlineBrush;
            miniNoteSquiggle.Stroke = outlineBrush;

            pawLeftPath.Fill = pawFillBrush;
            pawRightPath.Fill = pawFillBrush;
            pawLeftPath.Stroke = pawStrokeBrush;
            pawRightPath.Stroke = pawStrokeBrush;
            pawLeftPath.StrokeThickness = strokeWidth;
            pawRightPath.StrokeThickness = strokeWidth;
        }

        private IntPtr HandleMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int displayChange = 0x007E, settingChange = 0x001A, setWorkArea = 0x002F;
            if (message == displayChange || (message == settingChange && wParam.ToInt64() == setWorkArea))
            {
                // Windows may also have moved this HWND. Recheck after the owner
                // receives the broadcast, even if the note itself did not move.
                positioned = DrawingRect.Empty;
                if (displays != null)
                {
                    displays = null;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!closed && IsVisible && displays == null) Follow(Owner, attachedBounds);
                    }));
                }
            }
            if (message == 0x0021) // WM_MOUSEACTIVATE
            {
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE
            }
            if (message == 0x02E4) // WM_GETDPISCALEDSIZE
            {
                handled = true;
                return new IntPtr(1);
            }
            return IntPtr.Zero;
        }

        private static Geometry Freeze(Geometry geometry)
        {
            geometry.Freeze();
            return geometry;
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static T FreezeTransform<T>(T transform) where T : Transform
        {
            transform.Freeze();
            return transform;
        }
    }
}
