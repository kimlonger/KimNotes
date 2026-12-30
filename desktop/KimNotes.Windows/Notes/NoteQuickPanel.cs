using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal sealed class NoteQuickPanel : WindowFrame
    {
        private const double PanelWidth = 178;
        private const int PaletteColumns = 5;
        private const double SwatchCell = 28;
        private const double RowHeight = 30;
        private const string RowHover = "NoteQuickPanel.RowHover";
        private const string RowInk = "NoteQuickPanel.RowInk";
        private const string RowMuted = "NoteQuickPanel.RowMuted";
        private const string RuleInk = "NoteQuickPanel.RuleInk";
        private static readonly Style RowStyle = CreateRowStyle();
        private static readonly ControlTemplate ButtonTemplate = CreateButtonTemplate();
        private static readonly ControlTemplate ValueButtonTemplate = CreateValueButtonTemplate();
        private static readonly ControlTemplate ClassicSwatchTemplate = CreateSwatchTemplate(10);
        private static readonly ControlTemplate ArtworkSwatchTemplate = CreateSwatchTemplate(5);
        private static readonly Geometry NoteListIcon = Geometry.Parse("M5,4 H19 V20 H5 Z M8.5,8 H15.5 M8.5,12 H15.5 M8.5,16 H13");
        private static readonly Geometry SettingsIcon = CreateGear();

        private readonly Dictionary<int, Button> swatches = new Dictionary<int, Button>();
        private readonly OpacitySlider opacitySlider;
        private readonly Button opacityValueButton;
        private readonly Path[] icons;
        private Brush currentAccent;
        private Brush currentText;
        private Brush currentDivider;
        private Button selectedSwatch;
        private bool isCustomOpacity;
        private int displayedDefaultOpacity;

        internal NoteQuickPanel(Action<int> selectTheme, Action<int> previewOpacity, Action<int> commitOpacity,
            Action resetOpacity, Action showNotes, Action showSettings)
        {
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Width = PanelWidth;
            Padding = new Thickness(6);
            CornerRadius = new CornerRadius(12);
            AutomationProperties.SetName(this, "便签菜单");
            Resources[RowHover] = Paint(242, 246, 251);
            Resources[RowInk] = Paint(43, 47, 54);
            Resources[RowMuted] = Paint(90, 100, 112);
            Resources[RuleInk] = Paint(227, 232, 239);
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);

            var content = new StackPanel();
            var palette = new UniformGrid
            {
                Name = "ColorPalette", Columns = PaletteColumns, Margin = new Thickness(2, 0, 2, 0)
            };
            foreach (int id in NoteThemeBrushes.SelectableThemeIds)
            {
                var theme = NoteTheme.All[id];
                var title = NoteThemeBrushes.Name(theme);
                var swatch = new Button
                {
                    Template = NoteThemeBrushes.HasArtwork(theme) ? ArtworkSwatchTemplate : ClassicSwatchTemplate,
                    Cursor = Cursors.Hand, Background = NoteThemeBrushes.Swatch(theme),
                    Foreground = NoteThemeBrushes.CardColors(theme).Text,
                    Height = SwatchCell, FocusVisualStyle = null,
                    ToolTip = new RoundedToolTip
                    {
                        Content = title, Placement = PlacementMode.Top, VerticalOffset = -3
                    }
                };
                ToolTipService.SetInitialShowDelay(swatch, 160);
                AutomationProperties.SetName(swatch, title);
                swatch.Click += (sender, args) => selectTheme(theme.Id);
                swatches.Add(theme.Id, swatch);
                palette.Children.Add(swatch);
            }
            content.Children.Add(palette);
            var rule = new Border { Height = 1, Margin = new Thickness(4), IsHitTestVisible = false };
            rule.SetResourceReference(BackgroundProperty, RuleInk);
            content.Children.Add(rule);

            var opacityHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            opacityValueButton = new Button
            {
                Template = ValueButtonTemplate,
                Content = InitConfig.DefaultNoteBackgroundOpacityValue + "%",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                Background = Brushes.Transparent,
                Padding = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null,
                Focusable = false,
                Cursor = Cursors.Arrow
            };
            opacityValueButton.SetResourceReference(Control.ForegroundProperty, RowMuted);
            opacityValueButton.Click += (sender, args) => { if (isCustomOpacity) resetOpacity?.Invoke(); };
            DockPanel.SetDock(opacityValueButton, Dock.Right);
            opacityHeader.Children.Add(opacityValueButton);

            var opacityLabel = new TextBlock
            {
                Text = "背景透明度",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            opacityLabel.SetResourceReference(TextBlock.ForegroundProperty, RowMuted);
            opacityHeader.Children.Add(opacityLabel);

            opacitySlider = new OpacitySlider();
            AutomationProperties.SetName(opacitySlider, "背景透明度");
            opacitySlider.ValueChanged += value => previewOpacity?.Invoke(value);
            opacitySlider.ValueCommitted += value => commitOpacity?.Invoke(value);

            var opacitySection = new StackPanel
            {
                Name = "OpacitySection",
                Margin = new Thickness(10, 4, 10, 5),
                Children = { opacityHeader, opacitySlider }
            };
            content.Children.Add(opacitySection);

            var opacityRule = new Border { Height = 1, Margin = new Thickness(4), IsHitTestVisible = false };
            opacityRule.SetResourceReference(BackgroundProperty, RuleInk);
            content.Children.Add(opacityRule);

            var actionRows = new StackPanel();
            var actions = new[]
            {
                (Label: "列表", Run: showNotes, Icon: NoteListIcon),
                (Label: "设置", Run: showSettings, Icon: SettingsIcon)
            };
            icons = new Path[actions.Length];
            for (int index = 0; index < actions.Length; index++)
            {
                var action = actions[index];
                var row = new Grid { Margin = new Thickness(10, 0, 10, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var icon = new Path
                {
                    Data = action.Icon, StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
                };
                icons[index] = icon;
                var viewBox = new Viewbox
                {
                    Width = 18, Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Child = new Canvas { Width = 24, Height = 24, Children = { icon } }
                };
                row.Children.Add(viewBox);
                var label = new TextBlock { Text = action.Label, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                var button = new Button
                {
                    Style = RowStyle, Template = ButtonTemplate, Height = RowHeight, Content = row,
                    Margin = index < actions.Length - 1 ? new Thickness(0, 0, 0, 2) : new Thickness(0)
                };
                AutomationProperties.SetName(button, action.Label);
                button.Click += (sender, args) => action.Run();
                actionRows.Children.Add(button);
            }
            content.Children.Add(actionRows);

            Child = content;
        }

        internal void FocusCurrentSwatch() => selectedSwatch?.Focus();

        internal void ApplyTheme(int themeId)
        {
            var theme = NoteTheme.All[NoteThemeBrushes.DisplayThemeId(themeId)];
            if (selectedSwatch == swatches[theme.Id]) return;
            Background = NoteThemeBrushes.Surface(theme);
            BorderBrush = DesktopCardTheme.WindowEdgeFor(theme);
            Resources[RowHover] = NoteThemeBrushes.HasArtwork(theme) ? NoteThemeBrushes.Chrome(theme) : NoteThemeBrushes.SelectedBody(theme);
            var colors = NoteThemeBrushes.CardColors(theme);
            currentAccent = colors.Accent;
            currentText = colors.Text;
            currentDivider = colors.Divider;
            Resources[RowInk] = colors.Text;
            Resources[RowMuted] = colors.Icon;
            Resources[RuleInk] = colors.Divider;
            opacitySlider.ApplyBrushes(colors.Accent, colors.Divider, Background);
            if (isCustomOpacity)
            {
                opacityValueButton.Foreground = colors.Accent;
                if (opacityValueButton.ToolTip is ToolTip valueTip)
                {
                    valueTip.Background = Background;
                    valueTip.Foreground = colors.Text;
                    valueTip.BorderBrush = colors.Divider;
                }
            }
            else opacityValueButton.SetResourceReference(Control.ForegroundProperty, RowMuted);
            selectedSwatch = swatches[theme.Id];
            foreach (var swatch in swatches.Values)
            {
                bool selected = swatch == selectedSwatch;
                swatch.Tag = selected;
                AutomationProperties.SetItemStatus(swatch, selected ? "当前主题" : string.Empty);
                var tip = (ToolTip)swatch.ToolTip;
                tip.Background = Background;
                tip.Foreground = colors.Text;
                tip.BorderBrush = colors.Divider;
            }
            foreach (var icon in icons) icon.Stroke = colors.Icon;
        }

        internal void UpdateOpacity(int effectiveOpacity, int defaultOpacity, bool isCustom)
        {
            opacitySlider.SetValueSilent(effectiveOpacity);
            string label = effectiveOpacity.ToString(CultureInfo.InvariantCulture) + "%";
            opacityValueButton.Content = label;
            AutomationProperties.SetName(opacityValueButton,
                isCustom ? $"背景透明度 {label}，点击恢复默认" : $"背景透明度 {label}");
            if (isCustomOpacity == isCustom && displayedDefaultOpacity == defaultOpacity) return;
            isCustomOpacity = isCustom;
            displayedDefaultOpacity = defaultOpacity;
            opacityValueButton.Focusable = isCustom;
            opacityValueButton.Tag = isCustom;
            opacityValueButton.Cursor = isCustom ? Cursors.Hand : Cursors.Arrow;
            opacityValueButton.FontWeight = isCustom ? FontWeights.SemiBold : FontWeights.Normal;
            if (isCustom)
            {
                if (currentAccent != null) opacityValueButton.Foreground = currentAccent;
                opacityValueButton.ToolTip = new RoundedToolTip
                {
                    Content = $"点击恢复默认（{defaultOpacity}%）",
                    Placement = PlacementMode.Top,
                    VerticalOffset = -3,
                    Background = Background,
                    Foreground = currentText ?? (Brush)Resources[RowInk],
                    BorderBrush = currentDivider ?? (Brush)Resources[RuleInk]
                };
                ToolTipService.SetInitialShowDelay(opacityValueButton, 160);
            }
            else
            {
                opacityValueButton.SetResourceReference(Control.ForegroundProperty, RowMuted);
                opacityValueButton.ToolTip = null;
            }
        }

        private static Geometry CreateGear()
        {
            Point Tooth(int index)
            {
                double angle = index * Math.PI / 16;
                double radius = index % 4 < 2 ? 8 : 6.4;
                return new Point(12 + Math.Cos(angle) * radius, 12 + Math.Sin(angle) * radius);
            }
            var outline = new StreamGeometry();
            using (var context = outline.Open())
            {
                context.BeginFigure(Tooth(0), false, true);
                for (int index = 1; index < 32; index++) context.LineTo(Tooth(index), true, false);
            }
            var gear = new GeometryGroup { Children = { outline, new EllipseGeometry(new Point(12, 12), 3, 3) } };
            gear.Freeze();
            return gear;
        }

        private static Style CreateRowStyle() => new Style(typeof(Button))
        {
            Setters =
            {
                new Setter(Control.BackgroundProperty, Brushes.Transparent), new Setter(Control.ForegroundProperty, new DynamicResourceExtension(RowInk)),
                new Setter(Control.FontFamilyProperty, new FontFamily("Microsoft YaHei UI")), new Setter(Control.FontSizeProperty, 13d),
                new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch), new Setter(CursorProperty, Cursors.Hand),
                new Setter(FocusVisualStyleProperty, null)
            },
            Triggers =
            {
                new Trigger { Property = IsMouseOverProperty, Value = true,
                    Setters = { new Setter(Control.BackgroundProperty, new DynamicResourceExtension(RowHover)) } },
                new Trigger { Property = IsKeyboardFocusedProperty, Value = true,
                    Setters = { new Setter(Control.BackgroundProperty, new DynamicResourceExtension(RowHover)) } }
            }
        };

        private static ControlTemplate CreateButtonTemplate()
        {
            var surface = new FrameworkElementFactory(typeof(Border), "Surface");
            surface.SetValue(CornerRadiusProperty, new CornerRadius(6));
            surface.SetValue(BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            surface.AppendChild(presenter);
            return new ControlTemplate(typeof(Button)) { VisualTree = surface };
        }

        private static ControlTemplate CreateValueButtonTemplate()
        {
            var surface = new FrameworkElementFactory(typeof(Border), "ValueSurface");
            surface.SetValue(CornerRadiusProperty, new CornerRadius(4));
            surface.SetValue(BackgroundProperty, Brushes.Transparent);
            surface.SetValue(PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            surface.AppendChild(presenter);
            return new ControlTemplate(typeof(Button))
            {
                VisualTree = surface,
                Triggers =
                {
                    new MultiTrigger
                    {
                        Conditions =
                        {
                            new Condition { Property = IsMouseOverProperty, Value = true },
                            new Condition { Property = TagProperty, Value = true }
                        },
                        Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension(RowHover), "ValueSurface") }
                    },
                    new MultiTrigger
                    {
                        Conditions =
                        {
                            new Condition { Property = IsKeyboardFocusedProperty, Value = true },
                            new Condition { Property = TagProperty, Value = true }
                        },
                        Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension(RowHover), "ValueSurface") }
                    }
                }
            };
        }

        private static ControlTemplate CreateSwatchTemplate(double radius)
        {
            const double outerSize = 26;
            const double fillSize = 20;
            const double inset = (outerSize - fillSize) / 2;
            var target = new FrameworkElementFactory(typeof(Grid));
            target.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

            // Keep the check centered in the swatch at fractional display scales.
            var face = new FrameworkElementFactory(typeof(Canvas), "SwatchFace");
            face.SetValue(WidthProperty, outerSize);
            face.SetValue(HeightProperty, outerSize);
            face.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            face.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            face.SetValue(UseLayoutRoundingProperty, false);
            face.SetValue(SnapsToDevicePixelsProperty, false);
            face.SetValue(IsHitTestVisibleProperty, false);
            target.AppendChild(face);

            var hover = new FrameworkElementFactory(typeof(Border), "HoverSurface");
            hover.SetValue(WidthProperty, outerSize);
            hover.SetValue(HeightProperty, outerSize);
            hover.SetValue(CornerRadiusProperty, new CornerRadius(6));
            face.AppendChild(hover);

            var fill = new FrameworkElementFactory(typeof(Border), "SwatchFill");
            fill.SetValue(WidthProperty, fillSize);
            fill.SetValue(HeightProperty, fillSize);
            fill.SetValue(Canvas.LeftProperty, inset);
            fill.SetValue(Canvas.TopProperty, inset);
            fill.SetValue(CornerRadiusProperty, new CornerRadius(radius));
            fill.SetValue(BorderThicknessProperty, new Thickness(1));
            fill.SetValue(BorderBrushProperty, new DynamicResourceExtension(RuleInk));
            fill.SetValue(BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fill.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
            face.AppendChild(fill);

            var mark = new FrameworkElementFactory(typeof(Path), "SelectionMark");
            mark.SetValue(WidthProperty, outerSize);
            mark.SetValue(HeightProperty, outerSize);
            mark.SetValue(Path.DataProperty, Geometry.Parse("M8,13 L11.5,16.25 L18,9.75"));
            mark.SetValue(Shape.StrokeProperty, new TemplateBindingExtension(Control.ForegroundProperty));
            mark.SetValue(Shape.StrokeThicknessProperty, 1.8d);
            mark.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
            mark.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
            mark.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
            mark.SetValue(VisibilityProperty, Visibility.Hidden);
            face.AppendChild(mark);

            return new ControlTemplate(typeof(Button))
            {
                VisualTree = target,
                Triggers =
                {
                    new Trigger { Property = IsMouseOverProperty, Value = true,
                        Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension(RowHover), "HoverSurface") } },
                    new Trigger { Property = IsKeyboardFocusedProperty, Value = true,
                        Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension(RowHover), "HoverSurface") } },
                    new Trigger { Property = TagProperty, Value = true,
                        Setters = { new Setter(VisibilityProperty, Visibility.Visible, "SelectionMark") } }
                }
            };
        }

        private static Brush Paint(byte r, byte g, byte b, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
