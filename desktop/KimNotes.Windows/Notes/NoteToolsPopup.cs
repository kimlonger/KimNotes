using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using KimNotes.Windows.Presentation;
using ShapePath = System.Windows.Shapes.Path;

namespace KimNotes.Windows.Notes
{
    // One entry per desktop tool. Add new tools to NoteToolsPopup.DefaultTools; the card grid grows on its own.
    internal sealed class NoteToolEntry
    {
        internal NoteToolEntry(string title, string hint, string icon, Color light, Color deep, Action open)
        {
            Title = title;
            Hint = hint;
            Icon = icon;
            Light = light;
            Deep = deep;
            Open = open;
        }

        internal string Title { get; }
        internal string Hint { get; }
        internal string Icon { get; }
        // Each tool has its own color so it can be recognized at a glance.
        internal Color Light { get; }
        internal Color Deep { get; }
        internal Action Open { get; }
    }

    internal sealed class NoteToolsPopup : Popup
    {
        internal const int MaxColumns = 3;
        internal const double TileWidth = 56;
        internal const double TileHeight = 60;
        internal const double TileGap = 2;
        internal const double CardPadding = 6;
        private static readonly DropShadowEffect CardShadow = CreateCardShadow();

        private static DropShadowEffect CreateCardShadow()
        {
            var effect = new DropShadowEffect
            {
                Color = Color.FromRgb(16, 24, 40), Opacity = 0.16, BlurRadius = 16,
                ShadowDepth = 4, Direction = 270, RenderingBias = RenderingBias.Quality
            };
            effect.Freeze();
            return effect;
        }
        private const double BadgeSize = 30;
        private const double PointerWidth = 12;
        private const double PointerHeight = 6;
        private const double ShadowSide = 12;
        private const double ShadowTop = 7;
        private const double ShadowBottom = 14;
        private const double PointerInset = 12;
        private const double AnchorGap = -2;

        internal const string SummaryIcon =
            "M14,2.5 H7 A2,2 0 0 0 5,4.5 V19.5 A2,2 0 0 0 7,21.5 H17 A2,2 0 0 0 19,19.5 V7.5 Z M14,2.5 V7.5 H19 M8.5,12.5 H15.5 M8.5,16.5 H13";
        internal const string TransferIcon =
            "M4.5,8 H19.5 M16,4.5 L19.5,8 L16,11.5 M19.5,16 H4.5 M8,12.5 L4.5,16 L8,19.5";

        internal static readonly Color SummaryLight = Color.FromRgb(0x7C, 0x9B, 0xFF);
        internal static readonly Color SummaryDeep = Color.FromRgb(0x4A, 0x62, 0xE8);
        internal static readonly Color TransferLight = Color.FromRgb(0x4F, 0xD6, 0xBE);
        internal static readonly Color TransferDeep = Color.FromRgb(0x17, 0xA3, 0x8C);

        private readonly double cardWidth;

        internal Button WorkSummary { get; }
        internal Button FileTransfer { get; }
        internal IReadOnlyList<Button> Tiles { get; }

        internal NoteToolsPopup(FrameworkElement anchor, Action openTransfer, Action openSummary = null)
            : this(anchor, DefaultTools(openTransfer, openSummary)) { }

        internal static IReadOnlyList<NoteToolEntry> DefaultTools(Action openTransfer, Action openSummary)
        {
            var tools = new List<NoteToolEntry>();
            if (openSummary != null)
                tools.Add(new NoteToolEntry("工作总结", "日报 · 周报 · 月报", SummaryIcon, SummaryLight, SummaryDeep, openSummary));
            tools.Add(new NoteToolEntry("文件互传", "取件码收发文件", TransferIcon, TransferLight, TransferDeep, openTransfer));
            return tools;
        }

        internal NoteToolsPopup(FrameworkElement anchor, IReadOnlyList<NoteToolEntry> tools)
        {
            PlacementTarget = anchor;
            Placement = PlacementMode.Custom;
            CustomPopupPlacementCallback = PlaceByAnchor;
            AllowsTransparency = true;
            StaysOpen = true;

            int count = Math.Max(1, tools.Count);
            int columns = Math.Min(MaxColumns, count);
            int rows = (count + columns - 1) / columns;
            cardWidth = CardPadding * 2 + columns * TileWidth + (columns - 1) * TileGap;
            double cardHeight = CardPadding * 2 + rows * TileHeight + (rows - 1) * TileGap;

            var grid = new Grid();
            for (int c = 0; c < columns; c++)
            {
                if (c > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TileGap) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TileWidth) });
            }
            for (int r = 0; r < rows; r++)
            {
                if (r > 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileGap) });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileHeight) });
            }
            KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Cycle);

            var tiles = new List<Button>(tools.Count);
            for (int i = 0; i < tools.Count; i++)
            {
                var tile = CreateTile(tools[i]);
                Grid.SetColumn(tile, (i % columns) * 2);
                Grid.SetRow(tile, (i / columns) * 2);
                grid.Children.Add(tile);
                tiles.Add(tile);
            }
            Tiles = tiles;
            WorkSummary = tiles.FirstOrDefault(t => AutomationProperties.GetName(t) == "工作总结");
            FileTransfer = tiles.FirstOrDefault(t => AutomationProperties.GetName(t) == "文件互传");

            // Keep the shadow on a separate borderless sibling surface so both text and the card edge stay crisp.
            var shadow = new Border
            {
                Width = cardWidth, Height = cardHeight,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(ShadowSide, ShadowTop, ShadowSide, ShadowBottom),
                Effect = CardShadow,
                IsHitTestVisible = false
            };
            shadow.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Surface);

            var chrome = new WindowFrame
            {
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1)
            };
            chrome.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Surface);
            chrome.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.NoteEdge);

            var content = new Border { Padding = new Thickness(CardPadding), Child = grid };
            var surface = new WindowFrame
            {
                Width = cardWidth, Height = cardHeight,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(11), Padding = new Thickness(0),
                Margin = new Thickness(ShadowSide, ShadowTop, ShadowSide, ShadowBottom),
                Child = new Grid { Children = { chrome, content } }
            };
            AutomationProperties.SetName(surface, "桌面工具");

            var pointer = CreatePointer(cardWidth);
            var panel = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true };
            DesktopCardTheme.UseOn(panel);
            panel.Children.Add(shadow);
            panel.Children.Add(surface);
            panel.Children.Add(pointer);
            Child = panel;

            Opened += (sender, args) =>
            {
                foreach (var tile in tiles) ApplyTileState(tile, false, false, false);
                if (PresentationSource.FromVisual(panel) == null || PresentationSource.FromVisual(anchor) == null) return;
                var center = panel.PointFromScreen(anchor.PointToScreen(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2)));
                bool below = center.Y <= panel.ActualHeight / 2;
                pointer.VerticalAlignment = below ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                pointer.RenderTransform = below ? Transform.Identity : new ScaleTransform(1, -1);
                double minLeft = ShadowSide + PointerInset;
                double maxLeft = ShadowSide + cardWidth - PointerInset - PointerWidth;
                double left = Math.Max(minLeft, Math.Min(maxLeft, center.X - PointerWidth / 2));
                pointer.Margin = below
                    ? new Thickness(left, ShadowTop - PointerHeight + 1, 0, 0)
                    : new Thickness(left, 0, 0, ShadowBottom - PointerHeight + 1);
            };
        }

        private static CustomPopupPlacement[] PlaceByAnchor(Size popup, Size anchor, Point offset)
        {
            double x = (anchor.Width - popup.Width) / 2 + offset.X;
            return new[]
            {
                new CustomPopupPlacement(new Point(x, anchor.Height + AnchorGap + offset.Y), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, -popup.Height - AnchorGap + offset.Y), PopupPrimaryAxis.Horizontal)
            };
        }

        private static ShapePath CreatePointer(double cardWidth)
        {
            var pointer = new ShapePath
            {
                // Rounded shoulders with an open base that overlaps the card border by 1px to hide the seam.
                Data = Geometry.Parse("M0,6 C2.2,6 4.2,1.3 6,0.5 C7.8,1.3 9.8,6 12,6"),
                Width = PointerWidth, Height = PointerHeight, StrokeThickness = 1,
                Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, RenderTransformOrigin = new Point(0.5, 0.5),
                Margin = new Thickness(ShadowSide + (cardWidth - PointerWidth) / 2, ShadowTop - PointerHeight + 1, 0, 0),
                IsHitTestVisible = false
            };
            pointer.SetResourceReference(ShapePath.FillProperty, DesktopCardTheme.Surface);
            pointer.SetResourceReference(ShapePath.StrokeProperty, DesktopCardTheme.NoteEdge);
            return pointer;
        }

        private sealed class TileParts
        {
            internal Border Backdrop;
            internal ScaleTransform BadgeScale;
            internal DropShadowEffect Glow;
            internal TextBlock Label;
        }

        private static Brush Frozen(Brush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static Button CreateTile(NoteToolEntry tool)
        {
            // A rounded square with a soft diagonal gradient, a glass highlight and a matching glow.
            var gradient = Frozen(new LinearGradientBrush(tool.Light, tool.Deep, new Point(0, 0), new Point(1, 1)));
            var gloss = Frozen(new LinearGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255),
                new Point(0.5, 0), new Point(0.5, 0.6)));
            var glow = new DropShadowEffect
            {
                Color = tool.Deep, Opacity = 0.28, BlurRadius = 8, ShadowDepth = 2, Direction = 270,
                RenderingBias = RenderingBias.Quality
            };
            var glowLayer = new Border { CornerRadius = new CornerRadius(9), Background = gradient, Effect = glow };
            var fill = new Border { CornerRadius = new CornerRadius(9), Background = gradient };
            var shine = new Border
            {
                CornerRadius = new CornerRadius(9), Background = gloss,
                BorderThickness = new Thickness(1),
                BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)))
            };
            var symbol = new ShapePath
            {
                Data = Geometry.Parse(tool.Icon),
                Width = 15, Height = 15, Stretch = Stretch.Uniform,
                Stroke = Brushes.White, StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var badgeScale = new ScaleTransform(1, 1);
            var badge = new Grid
            {
                Width = BadgeSize, Height = BadgeSize, HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = badgeScale,
                Children = { glowLayer, fill, shine, symbol }
            };

            var label = new TextBlock
            {
                Text = tool.Title, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 5, 0, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);

            var backdrop = new Border
            {
                CornerRadius = new CornerRadius(8), Background = Brushes.Transparent,
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                    Children = { badge, label }
                }
            };

            var button = new Button
            {
                Content = backdrop, Cursor = Cursors.Hand, FocusVisualStyle = null,
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
                Tag = new TileParts { Backdrop = backdrop, BadgeScale = badgeScale, Glow = glow, Label = label }
            };
            AutomationProperties.SetName(button, tool.Title);
            if (!string.IsNullOrEmpty(tool.Hint))
                AutomationProperties.SetHelpText(button, tool.Hint);

            void Update() => ApplyTileState(button, button.IsMouseOver || button.IsKeyboardFocused, button.IsPressed, true);
            button.MouseEnter += (sender, args) => Update();
            button.MouseLeave += (sender, args) => Update();
            button.IsKeyboardFocusedChanged += (sender, args) => Update();
            button.PreviewMouseLeftButtonDown += (sender, args) => Update();
            button.PreviewMouseLeftButtonUp += (sender, args) => Update();
            if (tool.Open != null) button.Click += (sender, args) => tool.Open();
            return button;
        }

        internal static void ApplyTileState(Button tile, bool active, bool pressed, bool animate)
        {
            if (!(tile.Tag is TileParts parts)) return;
            if (pressed) parts.Backdrop.SetResourceReference(Border.BackgroundProperty, "NoteToolPressedBrush");
            else if (active) parts.Backdrop.SetResourceReference(Border.BackgroundProperty, "NoteToolHoverBrush");
            else parts.Backdrop.Background = Brushes.Transparent;

            double scale = pressed ? 0.94 : active ? 1.06 : 1;
            double glow = active && !pressed ? 0.45 : 0.28;
            double blur = active && !pressed ? 11 : 8;
            if (!animate || !SystemParameters.ClientAreaAnimation)
            {
                parts.BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                parts.BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                parts.BadgeScale.ScaleX = parts.BadgeScale.ScaleY = scale;
                parts.Glow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
                parts.Glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
                parts.Glow.Opacity = glow;
                parts.Glow.BlurRadius = blur;
                return;
            }
            var duration = TimeSpan.FromMilliseconds(pressed ? 70 : 150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            parts.BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, duration) { EasingFunction = ease });
            parts.BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, duration) { EasingFunction = ease });
            parts.Glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(glow, duration) { EasingFunction = ease });
            parts.Glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(blur, duration) { EasingFunction = ease });
        }
    }
}
