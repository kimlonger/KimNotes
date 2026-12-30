using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Capture
{
    internal enum CaptureTool
    {
        Edit, Rectangle, Arrow, Mosaic, Text, Ocr, PickColor, Insert, Undo, Save, Copy, Cancel, Pin,
        SaveDefault, Previous, Next, Destroy, Translate, Pen, Confirm
    }

    internal sealed class CaptureToolbar : WindowFrame
    {
        internal const string SaveImageLabel = "保存图片";
        internal static readonly Brush Outline = Paint(210, 218, 227);
        internal static readonly Brush Divider = Paint(231, 235, 240);
        internal static readonly Brush Icon = Paint(85, 96, 107);
        internal static readonly Brush Accent = Paint(74, 127, 193);
        private static readonly Brush Highlight = Paint(232, 240, 249);
        private static readonly Brush Pressed = Paint(203, 216, 232);
        private static readonly Brush HoverOutline = Paint(168, 196, 230);
        private static readonly Brush CancelIcon = Paint(218, 85, 91);
        private static readonly Brush PinIcon = Paint(25, 171, 120);
        private static readonly Binding SharedButtonInk = new Binding(nameof(Control.Foreground))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        };
        private static readonly Geometry RectGlyph = FrozenGeometry("M4,5 H20 V19 H4 Z");
        private static readonly Geometry ArrowGlyph = FrozenGeometry("M5,19 L19,5 M10,5 H19 V14");
        private static readonly Geometry PenGlyph = FrozenGeometry("M4,20 L5.5,15 L16,4.5 C17,3.5 18,3.5 19,4.5 L19.5,5 C20.5,6 20.5,7 19.5,8 L9,18.5 Z M14.5,6 L18,9.5");
        private static readonly Geometry TextGlyph = FrozenGeometry("M4,7 V5 H20 V7 M12,5 V19 M8.5,19 H15.5");
        private static readonly Geometry OcrGlyph = FrozenGeometry("M4,9 V4 H9 M15,4 H20 V9 M4,15 V20 H9 M15,20 H20 V15 M8,9 H16 M12,9 V16");
        private static readonly Geometry PickColorGlyph = FrozenGeometry("M14,7 L17.8,3.2 A2.1,2.1 0 0 1 20.8,6.2 L17,10 M12,5 L19,12 M13.5,6.5 L4,16 V19 L3,21 L5,20 H8 L17.5,10.5 M7.5,12.5 H14.5");
        private static readonly Geometry InsertGlyph = FrozenGeometry("M5,4 H19 V20 H5 Z M8.5,8 H15.5 M8.5,12 H15.5 M8.5,16 H13");
        private static readonly Geometry UndoGlyph = FrozenGeometry("M9,5 L4,10 L9,15 M4,10 H13 C22,10 22,19 13,19 H9");
        private static readonly Geometry SaveGlyph = FrozenGeometry("M5,12 V20 H19 V12 M12,4 V15 M8,11 L12,15 L16,11");
        private static readonly Geometry CopyGlyph = FrozenGeometry("M8,8 H20 V20 H8 Z M15,5 H5 V15");
        private static readonly Geometry CancelGlyph = FrozenGeometry("M6,6 L18,18 M18,6 L6,18");
        private static readonly Geometry PinGlyph = FrozenGeometry("M4,12 L10,18 L20,6");
        private static readonly Geometry[] MosaicTones = BuildMosaicTones();
        internal static ControlTemplate ButtonChrome { get; } = BuildToolTemplate(false);
        private static readonly ControlTemplate CommandChrome = BuildToolTemplate(true);
        private static readonly Style ToolButton = CommandStyle(Icon);
        private static readonly Style CancelButton = CommandStyle(CancelIcon);
        private static readonly Style PinButton = CommandStyle(PinIcon);

        private readonly Button undo;
        private readonly Dictionary<CaptureTool, Button> actions = new Dictionary<CaptureTool, Button>();
        private Button selected;

        internal CaptureToolbar(Action<CaptureTool> use, bool canUndo = true)
        {
            DesktopCardTheme.UseOn(this);
            Background = Brushes.White;
            BorderBrush = DesktopCardTheme.LightWindowEdge;
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(5);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            Child = buttons;

            Path OutlineGlyph(Geometry geometry)
            {
                var glyph = new Path
                {
                    Data = geometry,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false
                };
                glyph.SetBinding(Shape.StrokeProperty, SharedButtonInk);
                return glyph;
            }

            Button Add(CaptureTool tool, string label, Geometry geometry = null)
            {
                var glyphGrid = new Canvas { Width = 24, Height = 24 };
                if (tool == CaptureTool.Mosaic) AddMosaicPixels(glyphGrid);
                else glyphGrid.Children.Add(OutlineGlyph(geometry));
                var glyphView = new Viewbox { Width = 18, Height = 18, Child = glyphGrid, IsHitTestVisible = false };
                var button = new Button
                {
                    Width = 24,
                    Height = 24,
                    Content = glyphView,
                    Style = tool == CaptureTool.Cancel ? CancelButton : tool == CaptureTool.Pin ? PinButton : ToolButton,
                    Margin = new Thickness(0, 0, tool == CaptureTool.Pin ? 0 : 1, 0),
                    FocusVisualStyle = null,
                    Cursor = Cursors.Hand,
                    ToolTip = label,
                    Focusable = true
                };
                AutomationProperties.SetName(button, label);
                button.Click += (sender, args) => use(tool);
                buttons.Children.Add(button);
                actions.Add(tool, button);
                return button;
            }

            void Separate()
            {
                var cell = new Grid { Width = 8, Height = 24, IsHitTestVisible = false };
                cell.Children.Add(new Border
                {
                    Width = 1, Height = 14, Background = Divider,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
                buttons.Children.Add(cell);
            }

            Add(CaptureTool.Rectangle, "矩形标注", RectGlyph);
            Add(CaptureTool.Arrow, "箭头标注", ArrowGlyph);
            Add(CaptureTool.Pen, "画笔标注", PenGlyph);
            Add(CaptureTool.Text, "文字标注", TextGlyph);
            Add(CaptureTool.Mosaic, "马赛克");
            Separate();
            Add(CaptureTool.Ocr, "文字识别", OcrGlyph);
            Add(CaptureTool.PickColor, "取色", PickColorGlyph);
            Add(CaptureTool.Insert, "插入最近打开的便签", InsertGlyph);
            undo = Add(CaptureTool.Undo, "撤销标注 (Ctrl+Z)", UndoGlyph);
            undo.IsEnabled = canUndo;
            Add(CaptureTool.Save, SaveImageLabel, SaveGlyph);
            Add(CaptureTool.Copy, "复制图片", CopyGlyph);
            Separate();
            Add(CaptureTool.Cancel, "取消 / 关闭", CancelGlyph);
            Add(CaptureTool.Pin, "复制并贴图", PinGlyph);
        }

        private static Geometry FrozenGeometry(string path)
        {
            var geometry = Geometry.Parse(path);
            geometry.Freeze();
            return geometry;
        }

        private static Geometry[] BuildMosaicTones()
        {
            int[] tones = { 3, 1, 2, 1, 1, 2, 1, 3, 3, 1, 3, 2, 2, 3, 1, 3 };
            var layers = new Geometry[3];
            for (int tone = 1; tone <= 3; tone++)
            {
                var cells = new GeometryGroup();
                for (int i = 0; i < tones.Length; i++)
                    if (tones[i] == tone)
                        cells.Children.Add(new RectangleGeometry(new Rect(4 + i % 4 * 4, 4 + i / 4 * 4, 4, 4)));
                cells.Freeze();
                layers[tone - 1] = cells;
            }
            return layers;
        }

        private static void AddMosaicPixels(Canvas canvas)
        {
            // Draw each tone as one shape so all blocks follow the selected button's ink.
            for (int tone = 1; tone <= 3; tone++)
            {
                var layer = new Path { Data = MosaicTones[tone - 1], Opacity = tone == 1 ? .24 : tone == 2 ? .58 : 1 };
                RenderOptions.SetEdgeMode(layer, EdgeMode.Aliased);
                layer.SetBinding(Shape.FillProperty, SharedButtonInk);
                canvas.Children.Add(layer);
            }
        }

        internal bool CanUndo
        {
            set { undo.IsEnabled = value; }
        }

        internal Button GetToolButton(CaptureTool tool) => actions.TryGetValue(tool, out var button) ? button : null;

        internal void Select(CaptureTool? tool)
        {
            var next = tool.HasValue ? GetToolButton(tool.Value) : null;
            if (selected == next) return;
            if (selected != null) SetSelection(selected, false);
            selected = next;
            if (selected != null) SetSelection(selected, true);
        }

        private static void SetSelection(Button button, bool value)
        {
            button.Tag = value;
            AutomationProperties.SetItemStatus(button, value ? "已选中" : "未选中");
        }

        private static Style CommandStyle(Brush ink)
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.ForegroundProperty, ink));
            style.Setters.Add(new Setter(Control.TemplateProperty, CommandChrome));
            return style;
        }

        private static ControlTemplate BuildToolTemplate(bool command)
        {
            var surface = new FrameworkElementFactory(typeof(Border), "Surface");
            surface.SetValue(BackgroundProperty, Brushes.Transparent);
            surface.SetValue(BorderBrushProperty, Brushes.Transparent);
            surface.SetValue(BorderThicknessProperty, new Thickness(1));
            surface.SetValue(CornerRadiusProperty, new CornerRadius(5));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            surface.AppendChild(content);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = surface };
            void HighlightFor(DependencyProperty property, Brush fill)
            {
                var trigger = new Trigger { Property = property, Value = true };
                if (command)
                {
                    trigger.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Accent), "Surface"));
                    trigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(DesktopCardTheme.PrimaryInk)));
                    if (property == Button.IsPressedProperty) trigger.Setters.Add(new Setter(OpacityProperty, 0.8, "Surface"));
                }
                else
                {
                    trigger.Setters.Add(new Setter(BackgroundProperty, fill, "Surface"));
                    trigger.Setters.Add(new Setter(BorderBrushProperty, HoverOutline, "Surface"));
                }
                template.Triggers.Add(trigger);
            }
            HighlightFor(Button.IsMouseOverProperty, Highlight);
            HighlightFor(Button.IsKeyboardFocusedProperty, Highlight);
            HighlightFor(TagProperty, Highlight);
            HighlightFor(Button.IsPressedProperty, Pressed);

            var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent, "Surface"));
            if (command) disabled.Setters.Add(new Setter(Control.ForegroundProperty, Icon));
            disabled.Setters.Add(new Setter(OpacityProperty, 0.4, "Surface"));
            template.Triggers.Add(disabled);
            return template;
        }

        internal static Brush Paint(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
