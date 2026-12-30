using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using ShapePath = System.Windows.Shapes.Path;

namespace KimNotes.Windows.Summary
{
    internal static class WorkSummaryControls
    {
        internal const double InnerRadius = WindowFrame.NoteRadius - 1;
        internal const double PopupGap = 4;
        internal static readonly Thickness PopupPadding = new Thickness(14, 10, 14, 16);

        // Keep the shadow on the frame only, so text and editors stay sharp.
        internal sealed class SummarySurface : Grid
        {
            private readonly Border content = new Border();

            internal SummarySurface(string fill = DesktopCardTheme.SettingsPopup, double inset = 1)
            {
                content.Margin = new Thickness(inset);
                var frame = new Border
                {
                    CornerRadius = new CornerRadius(WindowFrame.NoteRadius),
                    Effect = SystemParameters.HighContrast ? null : NoteShadow.CreateEffect()
                };
                frame.SetResourceReference(Border.BackgroundProperty, fill);
                Children.Add(frame);
                Children.Add(content);
                Children.Add(WindowFrame.NoteOutline());
            }

            internal UIElement Child { set => content.Child = value; }
            internal Thickness Padding { set => content.Padding = value; }
        }

        internal static Border PopupHost(UIElement child, double width = double.NaN)
        {
            var host = new Border
            {
                Padding = PopupPadding,
                Child = new SummarySurface { Width = width, Padding = new Thickness(4), Child = child }
            };
            DesktopCardTheme.UseOn(host);
            return host;
        }

        internal const string IconSun = "M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 M12,3 V5 M12,19 V21 M3,12 H5 M19,12 H21 M5.6,5.6 L7,7 M17,17 L18.4,18.4 M5.6,18.4 L7,17 M17,7 L18.4,5.6";
        internal const string IconWeek = "M5.5,5 H18.5 A2,2 0 0 1 20.5,7 V18 A2,2 0 0 1 18.5,20 H5.5 A2,2 0 0 1 3.5,18 V7 A2,2 0 0 1 5.5,5 Z M3.5,10 H20.5 M8,3 V7 M16,3 V7 M7.5,14.5 H16.5";
        internal const string IconMonth = "M5.5,5 H18.5 A2,2 0 0 1 20.5,7 V18 A2,2 0 0 1 18.5,20 H5.5 A2,2 0 0 1 3.5,18 V7 A2,2 0 0 1 5.5,5 Z M3.5,10 H20.5 M8,3 V7 M16,3 V7 M8,14 H9 M12,14 H13 M16,14 H17 M8,17 H9 M12,17 H13";
        internal const string IconCustom = "M5.5,5 H18.5 A2,2 0 0 1 20.5,7 V18 A2,2 0 0 1 18.5,20 H5.5 A2,2 0 0 1 3.5,18 V7 A2,2 0 0 1 5.5,5 Z M3.5,10 H20.5 M8,3 V7 M16,3 V7 M8,15 H16 M14,13 L16,15 L14,17";
        internal const string IconHistory = "M4,5 V11 H10 M4,11 A8,8 0 1 1 5,17 M12,8 V12 L15,14";
        internal const string IconTemplate = "M5.5,4 H18.5 A2,2 0 0 1 20.5,6 V18 A2,2 0 0 1 18.5,20 H5.5 A2,2 0 0 1 3.5,18 V6 A2,2 0 0 1 5.5,4 Z M3.5,9 H20.5 M9,9 V20";
        internal const string IconLeft = "M15,18 L9,12 L15,6";
        internal const string IconRight = "M9,18 L15,12 L9,6";
        internal const string IconDown = "M6,9 L12,15 L18,9";
        internal const string IconUp = "M6,15 L12,9 L18,15";
        internal const string IconPen = "M12,20 H21 M16.5,3.5 A2.1,2.1 0 0 1 19.5,6.5 L7,19 L3,20 L4,16 Z";
        internal const string IconPlus = "M12,5 V19 M5,12 H19";
        internal const string IconClose = "M7,7 L17,17 M17,7 L7,17";
        internal const string IconInfo = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,11 V16 M12,8 H12.1";
        internal const string IconCalendar = "M5.5,5 H18.5 A2,2 0 0 1 20.5,7 V18 A2,2 0 0 1 18.5,20 H5.5 A2,2 0 0 1 3.5,18 V7 A2,2 0 0 1 5.5,5 Z M3.5,10 H20.5 M8,3 V6.5 M16,3 V6.5";

        internal static Viewbox Vector(string pathData, double size, string strokeKey, double thickness = 1.75)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            var shape = new ShapePath
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            shape.SetResourceReference(ShapePath.StrokeProperty, strokeKey);
            canvas.Children.Add(shape);
            return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
        }

        internal static Border GroupCard(UIElement child = null)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                Child = child
            };
            card.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
            card.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return card;
        }

        internal static void AddRowWithDivider(StackPanel host, UIElement row, double leftInset = 0)
        {
            if (host.Children.Count > 0)
            {
                var line = new Border
                {
                    Height = 1,
                    Margin = new Thickness(leftInset, 0, 0, 0),
                    IsHitTestVisible = false
                };
                line.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
                host.Children.Add(line);
            }
            host.Children.Add(row);
        }

        internal static TextBlock Label(string text, double size = 13, bool bold = false, string colorKey = null)
        {
            var tb = new TextBlock
            {
                Text = text ?? "",
                FontSize = size,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, colorKey ?? DesktopCardTheme.Ink);
            return tb;
        }

        internal static Border Dot(string colorKey, double size = 6)
        {
            var dot = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            dot.SetResourceReference(Border.BackgroundProperty, colorKey);
            return dot;
        }

        private static readonly Geometry SpinnerGeometry = CreateFrozenGeometry("M12,3 A9,9 0 1 1 3,12");
        private static readonly ControlTemplate RawButtonTemplate = CreateRawButtonTemplate();

        private static Geometry CreateFrozenGeometry(string data)
        {
            var g = Geometry.Parse(data);
            g.Freeze();
            return g;
        }

        private static ControlTemplate CreateRawButtonTemplate() =>
            new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };

        internal static FrameworkElement Spinner(double size = 12)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            var ring = new ShapePath
            {
                Data = SpinnerGeometry,
                StrokeThickness = 2.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            ring.SetResourceReference(ShapePath.StrokeProperty, DesktopCardTheme.SettingsAccent);
            canvas.Children.Add(ring);
            var rotate = new RotateTransform(0, 12, 12);
            canvas.RenderTransform = rotate;
            var host = new Viewbox
            {
                Width = size, Height = size, Child = canvas, Tag = "spinner",
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            };
            host.Loaded += (s, e) => rotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever });
            host.Unloaded += (s, e) => rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            return host;
        }

        internal static Border Badge(string text, string tone)
        {
            string fg = DesktopCardTheme.SettingsMuted, bg = DesktopCardTheme.SettingsInput;
            switch (tone)
            {
                case "done":
                    fg = DesktopCardTheme.SettingsOk; bg = DesktopCardTheme.SettingsOkTint; break;
                case "active":
                case "dim":
                case "img":
                    fg = DesktopCardTheme.SettingsAccent; bg = DesktopCardTheme.SettingsSelected; break;
                case "overdue":
                case "danger":
                    fg = DesktopCardTheme.Danger; bg = DesktopCardTheme.DangerTint; break;
                case "edited":
                case "warn":
                    fg = DesktopCardTheme.Caution; bg = DesktopCardTheme.CautionTint; break;
            }
            var tb = Label(text, 11.5, false, fg);
            tb.FontWeight = FontWeights.Medium;
            var pill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = tb
            };
            pill.SetResourceReference(Border.BackgroundProperty, bg);
            return pill;
        }

        internal static Button ChromeLessButton(UIElement content, Action onClick, Thickness padding, double radius = 6, string hoverBgKey = null, CornerRadius? cornerRadius = null)
        {
            var border = new Border
            {
                CornerRadius = cornerRadius ?? new CornerRadius(radius),
                Padding = padding,
                Background = Brushes.Transparent,
                Child = content
            };
            var btn = RawButton(border, onClick);
            void Sync()
            {
                if (!btn.IsEnabled)
                {
                    border.Background = Brushes.Transparent;
                    btn.Opacity = 0.35;
                    return;
                }
                btn.Opacity = 1.0;
                if (btn.IsMouseOver || btn.IsKeyboardFocused)
                    border.SetResourceReference(Border.BackgroundProperty, hoverBgKey ?? DesktopCardTheme.SettingsHover);
                else
                    border.Background = Brushes.Transparent;
            }
            btn.MouseEnter += (s, e) => Sync();
            btn.MouseLeave += (s, e) => Sync();
            btn.IsKeyboardFocusedChanged += (s, e) => Sync();
            btn.IsEnabledChanged += (s, e) => Sync();
            Sync();
            return btn;
        }

        internal static Button IconButton(string pathData, string tooltip, Action onClick, bool enabled = true, double boxSize = 24, double iconSize = 14)
        {
            var icon = Vector(pathData, iconSize, DesktopCardTheme.SettingsMuted, 1.8);
            var btn = ChromeLessButton(icon, onClick, new Thickness(0), 6);
            btn.Width = boxSize;
            btn.Height = boxSize;
            btn.IsEnabled = enabled;
            if (!string.IsNullOrEmpty(tooltip)) btn.ToolTip = tooltip;
            AutomationProperties.SetName(btn, tooltip ?? "");
            return btn;
        }

        internal static Button ActionButton(string text, Action onClick, string kind = "normal", bool enabled = true, bool small = false, string leadingIcon = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            string fgKey = kind == "primary" ? DesktopCardTheme.PrimaryInk
                         : kind == "danger" ? DesktopCardTheme.Danger
                         : DesktopCardTheme.Ink;
            if (!enabled && kind == "primary") fgKey = DesktopCardTheme.SettingsMuted;

            if (!string.IsNullOrEmpty(leadingIcon))
            {
                var ic = Vector(leadingIcon, 12, fgKey, 2.0);
                ic.Margin = new Thickness(0, 0, 5, 0);
                row.Children.Add(ic);
            }
            var lbl = Label(text, 12.5, false, fgKey);
            row.Children.Add(lbl);

            var face = new Border
            {
                Height = small ? 26 : 28,
                MinWidth = small ? 0 : (kind == "primary" ? 84 : 68),
                Padding = new Thickness(small ? 10 : 12, 0, small ? 10 : 12, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(kind == "primary" ? 0 : 1),
                Child = row
            };

            var btn = RawButton(face, onClick);
            btn.IsEnabled = enabled;
            AutomationProperties.SetName(btn, text);

            void Sync()
            {
                if (!btn.IsEnabled)
                {
                    face.SetResourceReference(Border.BackgroundProperty, kind == "primary" ? DesktopCardTheme.SettingsSelected : DesktopCardTheme.SettingsInput);
                    face.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                    btn.Opacity = 0.6;
                    return;
                }
                btn.Opacity = 1.0;
                if (kind == "primary")
                {
                    face.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsAccent);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.PrimaryInk);
                    face.Opacity = btn.IsMouseOver ? 0.91 : 1.0;
                }
                else
                {
                    face.Opacity = 1.0;
                    face.SetResourceReference(Border.BackgroundProperty, btn.IsMouseOver ? DesktopCardTheme.SettingsHover : DesktopCardTheme.SettingsInput);
                    face.SetResourceReference(Border.BorderBrushProperty, btn.IsKeyboardFocused ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsLine);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, kind == "danger" ? DesktopCardTheme.Danger : DesktopCardTheme.Ink);
                }
            }
            btn.MouseEnter += (s, e) => Sync();
            btn.MouseLeave += (s, e) => Sync();
            btn.IsKeyboardFocusedChanged += (s, e) => Sync();
            btn.IsEnabledChanged += (s, e) => Sync();
            Sync();
            return btn;
        }

        internal static Button LinkChip(string text, Action onClick, string style = "accent")
        {
            string fg = style == "done" ? DesktopCardTheme.SettingsOk
                      : style == "subtle" ? DesktopCardTheme.SettingsMuted
                      : DesktopCardTheme.SettingsAccent;
            var lbl = Label(text, 11.5, style == "done", fg);
            var border = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = style == "pill" ? new Thickness(7, 2, 7, 2) : new Thickness(6, 2.5, 6, 2.5),
                Child = lbl
            };
            var btn = RawButton(border, onClick);
            AutomationProperties.SetName(btn, text);

            void Sync()
            {
                if (style == "done")
                {
                    border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsOkTint);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsOk);
                }
                else if (style == "pill")
                {
                    border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSelected);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsAccent);
                }
                else if (style == "subtle")
                {
                    if (btn.IsMouseOver)
                    {
                        border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsHover);
                        lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsAccent);
                    }
                    else
                    {
                        border.Background = Brushes.Transparent;
                        lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                    }
                }
                else
                {
                    if (btn.IsMouseOver)
                        border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSelected);
                    else
                        border.Background = Brushes.Transparent;
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsAccent);
                }
            }
            btn.MouseEnter += (s, e) => Sync();
            btn.MouseLeave += (s, e) => Sync();
            Sync();
            return btn;
        }

        internal static Border CountBadge(TextBlock count)
        {
            count.HorizontalAlignment = HorizontalAlignment.Center;
            count.VerticalAlignment = VerticalAlignment.Center;
            return new Border { Child = count, Style = (Style)DesktopCardTheme.SettingsStyles["Settings.CountBadge"] };
        }

        internal static Panel ChoiceTabs(IEnumerable<(string Value, string Text)> options, string activeValue,
            Action<string> onSelect, bool compact = false)
        {
            Panel bar = compact
                ? (Panel)new UniformGrid { Rows = 1 }
                : new StackPanel { Orientation = Orientation.Horizontal };
            bar.VerticalAlignment = VerticalAlignment.Center;
            KeyboardNavigation.SetDirectionalNavigation(bar, KeyboardNavigationMode.Cycle);
            foreach (var opt in options)
            {
                var tab = new RadioButton
                {
                    Style = (Style)DesktopCardTheme.SettingsStyles["Settings.Tab"],
                    Content = opt.Text, IsChecked = opt.Value == activeValue
                };
                if (compact)
                {
                    tab.Height = 28;
                    tab.FontSize = 12;
                    tab.Padding = new Thickness(9, 0, 9, 0);
                }
                AutomationProperties.SetName(tab, opt.Text);
                KeyboardNavigation.SetAcceptsReturn(tab, true);
                tab.Checked += (s, e) => onSelect(opt.Value);
                bar.Children.Add(tab);
            }
            return bar;
        }

        internal static (Grid Content, TextBox Input) TextInputContent(string value, string placeholder, bool multiline)
        {
            var grid = new Grid();
            var hint = new TextBlock
            {
                Text = placeholder ?? "",
                FontSize = 13,
                Margin = multiline ? new Thickness(14, 11, 14, 11) : new Thickness(9, 0, 9, 0),
                VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                IsHitTestVisible = false,
                Opacity = 0.78,
                Visibility = string.IsNullOrEmpty(value) ? Visibility.Visible : Visibility.Collapsed
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);

            var tb = new TextBox
            {
                Text = value ?? "",
                FontSize = 13,
                UndoLimit = multiline ? 24 : 16,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = multiline ? new Thickness(12, 10, 12, 10) : new Thickness(7, 0, 7, 0),
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center
            };
            tb.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            tb.SetResourceReference(TextBoxBase.CaretBrushProperty, DesktopCardTheme.Ink);
            tb.TextChanged += (s, e) => hint.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;

            grid.Children.Add(hint);
            grid.Children.Add(tb);
            return (grid, tb);
        }

        internal static (Border Container, TextBox Input) InputBox(string value, string placeholder, bool multiline = false, double height = 28)
        {
            var (grid, tb) = TextInputContent(value, placeholder, multiline);
            var frame = new Border
            {
                CornerRadius = new CornerRadius(multiline ? 10 : 6),
                BorderThickness = new Thickness(1),
                Child = grid
            };
            if (multiline) frame.MinHeight = height;
            else frame.Height = height;

            frame.SetResourceReference(Border.BackgroundProperty, multiline ? DesktopCardTheme.SettingsGroup : DesktopCardTheme.SettingsInput);
            frame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            tb.GotKeyboardFocus += (s, e) => frame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
            tb.LostKeyboardFocus += (s, e) => frame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            return (frame, tb);
        }

        internal static FrameworkElement DatePickerButton(DateTime current, Action<DateTime> onSelected,
            DateTime? minDate = null, DateTime? maxDate = null)
        {
            var row = new DockPanel();
            var icon = Vector(IconCalendar, 13, DesktopCardTheme.SettingsMuted);
            DockPanel.SetDock(icon, Dock.Right);
            row.Children.Add(icon);
            var lbl = Label(current.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), 12.5);
            row.Children.Add(lbl);

            var face = new Border
            {
                Width = 118,
                Height = 26,
                Padding = new Thickness(9, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Child = row
            };
            face.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
            face.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            Popup popup = null;
            var btn = RawButton(face, () =>
            {
                if (popup != null && popup.IsOpen) { popup.IsOpen = false; return; }
                var cal = new System.Windows.Controls.Calendar
                {
                    DisplayDateStart = minDate,
                    DisplayDateEnd = maxDate,
                    SelectedDate = current.Date,
                    DisplayDate = current.Date,
                    SelectionMode = CalendarSelectionMode.SingleDate
                };
                cal.BorderThickness = new Thickness(0);
                var currentPopup = new Popup
                {
                    PlacementTarget = face,
                    Placement = PlacementMode.Bottom,
                    VerticalOffset = PopupGap - PopupPadding.Top,
                    HorizontalOffset = -PopupPadding.Left,
                    StaysOpen = false,
                    AllowsTransparency = true,
                    Child = PopupHost(cal)
                };
                popup = currentPopup;
                var ownerWindow = Window.GetWindow(face);
                void DismissPopup(object s, EventArgs e) => currentPopup.IsOpen = false;
                void DismissOnUnload(object s, RoutedEventArgs e) => currentPopup.IsOpen = false;
                if (ownerWindow != null)
                {
                    ownerWindow.LocationChanged += DismissPopup;
                    ownerWindow.SizeChanged += DismissPopup;
                    ownerWindow.Deactivated += DismissPopup;
                    ownerWindow.Closed += DismissPopup;
                }
                face.Unloaded += DismissOnUnload;
                currentPopup.Closed += (s, e) =>
                {
                    if (ownerWindow != null)
                    {
                        ownerWindow.LocationChanged -= DismissPopup;
                        ownerWindow.SizeChanged -= DismissPopup;
                        ownerWindow.Deactivated -= DismissPopup;
                        ownerWindow.Closed -= DismissPopup;
                    }
                    face.Unloaded -= DismissOnUnload;
                    if (popup == currentPopup) popup = null;
                    currentPopup.Child = null;
                    currentPopup.PlacementTarget = null;
                    MemoryReclaimer.SurfacesReleased();
                };
                cal.SelectedDatesChanged += (s, e) =>
                {
                    if (cal.SelectedDate.HasValue)
                    {
                        currentPopup.IsOpen = false;
                        Mouse.Capture(null);
                        onSelected(cal.SelectedDate.Value.Date);
                    }
                };
                currentPopup.IsOpen = true;
            });
            btn.ToolTip = $"最多 {SummaryDimensions.MaxCustomSpanDays} 天（含起止日）";
            btn.MouseEnter += (s, e) => face.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
            btn.MouseLeave += (s, e) => face.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return btn;
        }

        internal static StackPanel FormatPreview(IEnumerable<SummaryTemplateSection> sections)
        {
            var root = new StackPanel();
            var valid = (sections ?? Enumerable.Empty<SummaryTemplateSection>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Heading))
                .ToList();
            if (valid.Count == 0)
            {
                root.Children.Add(Label("请添加至少一个模块", 12.5, false, DesktopCardTheme.SettingsMuted));
                return root;
            }
            for (int idx = 0; idx < valid.Count; idx++)
            {
                var sec = valid[idx];
                var block = new StackPanel { Margin = new Thickness(0, idx == 0 ? 0 : 10, 0, 0) };
                block.Children.Add(Label("【" + sec.Heading.Trim() + "】", 13.5, true));

                var tipRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 3) };
                var kindBadge = new Border
                {
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(5, 0.5, 5, 0.5),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Label(SummaryFormats.Label(sec.Format), 11, false, DesktopCardTheme.SettingsMuted)
                };
                kindBadge.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
                kindBadge.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                tipRow.Children.Add(kindBadge);

                string tipText = string.IsNullOrWhiteSpace(sec.Tip) ? "按该模块整理对应内容" : sec.Tip.Trim();
                var tipLbl = Label(tipText, 12, false, DesktopCardTheme.SettingsMuted);
                tipLbl.TextTrimming = TextTrimming.CharacterEllipsis;
                tipRow.Children.Add(tipLbl);
                block.Children.Add(tipRow);

                var samples = sec.Examples != null && sec.Examples.Count > 0
                    ? sec.Examples
                    : DefaultSampleLines(sec);

                for (int i = 0; i < samples.Count; i++)
                {
                    string prefix = sec.Format == SummaryFormats.Numbered ? (i + 1) + ". "
                                  : sec.Format == SummaryFormats.Bullet ? "• " : "";
                    var ex = Label(prefix + samples[i], 12.5);
                    ex.Opacity = 0.88;
                    ex.TextWrapping = TextWrapping.Wrap;
                    ex.Margin = new Thickness(2, 1, 0, 1);
                    block.Children.Add(ex);
                }
                root.Children.Add(block);
            }
            return root;
        }

        private static readonly Regex HeadingLineRegex = new Regex(@"^【([^】]+)】\s*(.*)$", RegexOptions.Compiled);
        private static readonly Regex NumberedLineRegex = new Regex(@"^(\d+[.、\)])\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex BulletLineRegex = new Regex(@"^[•\-*·]\s+(.*)$", RegexOptions.Compiled);

        internal static Border CreateBottomFadeOverlay(string surfaceKey, double height = 28, CornerRadius? bottomRadius = null, double bottomPad = 0)
        {
            double totalHeight = height + bottomPad;
            double solidAt = totalHeight > 0 ? Math.Min(1.0, height / totalHeight) : 1.0;
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(145, 0, 0, 0), solidAt * 0.55));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), solidAt));
            if (solidAt < 0.999)
                mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 1.0));

            var fade = new Border
            {
                Height = totalHeight,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                CornerRadius = bottomRadius ?? new CornerRadius(0),
                Visibility = Visibility.Collapsed,
                OpacityMask = mask
            };
            fade.SetResourceReference(Border.BackgroundProperty, surfaceKey ?? DesktopCardTheme.SettingsSurface);
            return fade;
        }

        internal static Grid AttachBottomFade(ScrollViewer scroll, string surfaceKey, double height = 28, CornerRadius? bottomRadius = null, Action<Border> onCreated = null)
        {
            var host = new Grid();
            double padBottom = scroll.Padding.Bottom;
            var fade = CreateBottomFadeOverlay(surfaceKey, height, bottomRadius, padBottom);
            onCreated?.Invoke(fade);

            void Update()
            {
                double scrollable = scroll.ScrollableHeight;
                if (scrollable <= 1.5 && scroll.ExtentHeight > scroll.ViewportHeight + 1.5)
                    scrollable = scroll.ExtentHeight - scroll.ViewportHeight;
                fade.Visibility = (scrollable > 1.5 && scroll.VerticalOffset < scrollable - 1.5)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            scroll.ScrollChanged += (s, e) => Update();
            scroll.SizeChanged += (s, e) => Update();
            scroll.Loaded += (s, e) => Update();

            host.Children.Add(scroll);
            host.Children.Add(fade);
            return host;
        }

        internal static StackPanel FormatSummaryDocument(string content)
        {
            var root = new StackPanel();
            string normalized = (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (string.IsNullOrEmpty(normalized))
            {
                root.Children.Add(Label("暂无生成内容", 12.5, false, DesktopCardTheme.SettingsMuted));
                return root;
            }

            string[] lines = normalized.Split('\n');
            bool anyBlock = false;
            bool pendingGap = false;

            foreach (string rawLine in lines)
            {
                string line = (rawLine ?? "").Trim();
                if (line.Length == 0)
                {
                    if (anyBlock) pendingGap = true;
                    continue;
                }

                var hMatch = HeadingLineRegex.Match(line);
                if (hMatch.Success)
                {
                    var heading = new TextBlock
                    {
                        Text = "【" + hMatch.Groups[1].Value.Trim() + "】",
                        FontSize = 13.5,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, anyBlock ? 14 : 0, 0, 5)
                    };
                    heading.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);
                    root.Children.Add(heading);
                    anyBlock = true;
                    pendingGap = false;

                    string tail = hMatch.Groups[2].Value.Trim();
                    if (tail.Length > 0)
                        root.Children.Add(SummaryParagraph(tail, 2));
                    continue;
                }

                double topGap = pendingGap ? 6 : 2;
                pendingGap = false;

                var nMatch = NumberedLineRegex.Match(line);
                if (nMatch.Success)
                {
                    var row = new Grid { Margin = new Thickness(2, topGap, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var idx = new TextBlock
                    {
                        Text = nMatch.Groups[1].Value,
                        FontSize = 12.5,
                        LineHeight = 21,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    idx.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                    row.Children.Add(idx);

                    var body = SummaryParagraph(nMatch.Groups[2].Value.Trim(), 0);
                    Grid.SetColumn(body, 1);
                    row.Children.Add(body);
                    root.Children.Add(row);
                    anyBlock = true;
                    continue;
                }

                var bMatch = BulletLineRegex.Match(line);
                if (bMatch.Success)
                {
                    var row = new Grid { Margin = new Thickness(2, topGap, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var dot = new TextBlock
                    {
                        Text = "•",
                        FontSize = 12.5,
                        LineHeight = 21,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    dot.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsAccent);
                    row.Children.Add(dot);

                    var body = SummaryParagraph(bMatch.Groups[1].Value.Trim(), 0);
                    Grid.SetColumn(body, 1);
                    row.Children.Add(body);
                    root.Children.Add(row);
                    anyBlock = true;
                    continue;
                }

                root.Children.Add(SummaryParagraph(line, topGap));
                anyBlock = true;
            }
            return root;
        }

        private static TextBlock SummaryParagraph(string text, double topMargin)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, topMargin, 0, topMargin > 0 ? 2 : 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);
            return tb;
        }

        private static List<string> DefaultSampleLines(SummaryTemplateSection sec)
        {
            string h = (sec.Heading ?? "事项").Trim();
            if (sec.Format == SummaryFormats.Paragraph)
                return new List<string> { $"围绕「{h}」输出一段连贯总结描述。" };
            return new List<string> { $"{h}示例条目一", $"{h}示例条目二" };
        }

        internal static Button RawButton(UIElement visualChild, Action onClick)
        {
            var btn = new Button
            {
                Content = visualChild,
                Template = RawButtonTemplate,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            if (onClick != null) btn.Click += (s, e) => onClick();
            return btn;
        }
    }
}
