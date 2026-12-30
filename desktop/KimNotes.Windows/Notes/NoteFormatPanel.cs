using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal sealed class NoteFormatPanel : WindowFrame
    {
        private readonly NoteEditor editor;
        private readonly NoteTheme theme;
        private readonly Brush selectedFill;
        private readonly Style choiceStyle;
        private readonly StackPanel layout = new StackPanel();
        private readonly Border page = new Border { Margin = new Thickness(9, 6, 9, 8) };
        private readonly TextBlock sizeLabel = new TextBlock { Width = 26, TextAlignment = TextAlignment.Center };
        private readonly Dictionary<string, Button> swatches = new Dictionary<string, Button>();
        private readonly Dictionary<NoteListStyle, Button> listButtons = new Dictionary<NoteListStyle, Button>();
        private readonly ToggleButton listSwitch;
        internal ToggleButton KeepFormatSwitch { get; }
        private Button smaller, larger, bold, custom;
        private TextBlock themeGlyph;
        private readonly Border palette = new Border { Width = 21, Height = 21,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = NoteColorPicker.PaletteIcon() };
        private string selectedInk;
        private SolidColorBrush previewInk;
        internal Thumb DragHandle { get; } = new Thumb { Cursor = Cursors.Arrow, Focusable = false };

        internal NoteFormatPanel(NoteEditor editor, NoteTheme theme, Action<string, string> edit, Action<NoteListStyle?> list, Action close)
        {
            this.editor = editor;
            this.theme = theme;
            Unloaded += (s, e) => editor.SetColorView(false);
            choiceStyle = (Style)editor.FindResource("NoteFormatChoice");
            selectedFill = NoteThemeBrushes.Accent(theme).Clone();
            selectedFill.Opacity = NoteThemeBrushes.IsDark(theme) ? .22 : .15;
            selectedFill.Freeze();
            Width = 218;
            Background = NoteThemeBrushes.Surface(theme);
            BorderBrush = DesktopCardTheme.WindowEdgeFor(theme);
            CornerRadius = new CornerRadius(9);
            UseLayoutRounding = true;
            TextElement.SetFontFamily(this, new FontFamily("Microsoft YaHei UI"));
            TextElement.SetFontSize(this, 12);
            TextElement.SetForeground(this, NoteThemeBrushes.Text(theme));
            KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            AutomationProperties.SetName(this, "文本格式");
            page.Child = layout;
            Child = new StackPanel { Children = { BuildHeader(close), page } };
            BuildText(edit);
            Rule();
            listSwitch = AddSwitch("项目符号");
            listSwitch.Click += (sender, args) => list(listSwitch.IsChecked == true ? null : NoteListStyle.None);
            BuildLists(list);
            Rule();
            KeepFormatSwitch = AddSwitch("换行沿用格式");
            const string hint = "开启后，回车沿用上一行的字号、颜色、加粗等文字格式。\n关闭后，回车恢复普通正文样式（列表仍会继续）。";
            AutomationProperties.SetHelpText(KeepFormatSwitch, hint);
            ToolTipService.SetToolTip(KeepFormatSwitch.Parent, Tip(hint));
            Refresh();
        }

        private RoundedToolTip Tip(string text) => new RoundedToolTip
        {
            Content = text, Background = Background, Foreground = NoteThemeBrushes.Text(theme), BorderBrush = BorderBrush
        };

        private Button Choice(string label, object content, Action run)
        {
            var button = new Button
            {
                Style = choiceStyle, Content = content, Height = 27, Margin = new Thickness(1),
                Foreground = NoteThemeBrushes.Text(theme), FontSize = 12
            };
            AutomationProperties.SetName(button, label);
            if (content is FrameworkElement)
            {
                button.ToolTip = Tip(label);
                ToolTipService.SetInitialShowDelay(button, 160);
            }
            button.Click += (sender, args) => run();
            return button;
        }

        private void Highlight(Button button, bool active, Brush idle = null)
        {
            var fill = active ? selectedFill : idle ?? Brushes.Transparent;
            if (button.Background == fill) return;
            button.Background = fill;
            button.Foreground = active ? NoteThemeBrushes.Accent(theme) : NoteThemeBrushes.Text(theme);
        }

        private Border BuildHeader(Action close)
        {
            var bars = NoteThemeBrushes.NoteBars(theme);
            DragHandle.Template = (ControlTemplate)editor.FindResource("NoteFormatGrip");
            DragHandle.Foreground = NoteThemeBrushes.ChromeText(theme);
            AutomationProperties.SetName(DragHandle, "拖动文本格式面板");
            var dismiss = TitleBarButtons.CreateClose(close);
            dismiss.Cursor = Cursors.Arrow;
            dismiss.Resources["NoteToolHoverBrush"] = Brushes.Transparent;
            dismiss.Foreground = NoteThemeBrushes.Icon(theme);
            dismiss.Margin = new Thickness(0, 0, 4, 0);
            AutomationProperties.SetName(dismiss, "关闭文本格式面板");
            DockPanel.SetDock(dismiss, Dock.Right);
            return new Border
            {
                Background = bars.Title, BorderBrush = bars.TitleRule, BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(8, 8, 0, 0), Height = 31,
                Child = new DockPanel { Children = { dismiss, DragHandle } }
            };
        }

        private void AddRow(string title, FrameworkElement control)
        {
            control.HorizontalAlignment = HorizontalAlignment.Right;
            var label = new TextBlock
            {
                Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0)
            };
            layout.Children.Add(new UniformGrid { Rows = 1, Height = 28, Children = { label, control } });
        }

        private void BuildText(Action<string, string> edit)
        {
            void Apply(string action, string value = null)
            {
                edit(action, value);
                Refresh();
            }
            smaller = Choice("减小字号", "−", () => Apply("step", "-1"));
            larger = Choice("增大字号", "+", () => Apply("step", "1"));
            smaller.Width = larger.Width = 24;
            smaller.Height = larger.Height = 26;
            smaller.FontSize = larger.FontSize = 16;
            sizeLabel.VerticalAlignment = VerticalAlignment.Center;
            AddRow("字体大小", new StackPanel { Orientation = Orientation.Horizontal, Children = { smaller, sizeLabel, larger } });
            Rule();

            var colors = new UniformGrid { Rows = 1 };
            foreach (var option in NoteFormatting.InkChoices)
            {
                var (key, name) = option;
                var tile = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4) };
                if (key == "theme")
                {
                    themeGlyph = new TextBlock { Text = "A", FontWeight = FontWeights.Bold, Foreground = editor.Foreground,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    tile.Child = themeGlyph;
                }
                else tile.Background = NoteFormatting.EmphasisInk(key, theme);
                var button = Choice(key == "theme" ? "正文颜色" : name, tile, () => Apply("color", key));
                swatches.Add(key, button);
                colors.Children.Add(button);
            }
            custom = Choice("自选颜色", palette, () =>
            {
                var current = editor.Selection.GetPropertyValue(TextElement.ForegroundProperty) as SolidColorBrush ??
                    (SolidColorBrush)editor.Foreground;
                void Back()
                {
                    PreviewColor(null);
                    editor.SetColorView(false);
                    page.Child = layout;
                    custom.Focus();
                }
                var picker = new NoteColorPicker(theme, current.Color, value => { Back(); Apply("color", value); }, Back);
                picker.PreviewChanged += ink =>
                {
                    editor.SetColorView(ink != null);
                    PreviewColor(ink);
                };
                picker.Unloaded += (s, e) => PreviewColor(null);
                editor.SetColorView(true);
                page.Child = picker;
            });
            colors.Children.Add(custom);
            layout.Children.Add(colors);

            Button TextAction(string label, string action)
            {
                var button = Choice(label, label, () => Apply(action));
                button.Height = 24;
                button.Margin = new Thickness(3, 0, 3, 0);
                button.Background = NoteThemeBrushes.ToolStates(theme).Hover;
                button.BorderBrush = NoteThemeBrushes.Divider(theme);
                return button;
            }
            bold = TextAction("加粗", "bold");
            bold.FontWeight = FontWeights.Bold;
            layout.Children.Add(new UniformGrid { Rows = 1, Margin = new Thickness(1, 5, 1, 1),
                Children = { bold, TextAction("清除文字格式", "clear") } });
        }

        // Render a foreground override at document offsets. Touching the runs themselves
        // would create undo entries and allow autosave to persist an unconfirmed color.
        private void PreviewColor(SolidColorBrush ink)
        {
            var range = editor.Selection;
            if (ink == null || range.IsEmpty)
            {
                if (previewInk == null) return;
                previewInk = null;
                NoteFormatting.SetInkPreview(editor, null);
                return;
            }
            previewInk = ink;
            int start = editor.Document.ContentStart.GetOffsetToPosition(range.Start);
            NoteFormatting.SetInkPreview(editor, new TextEffect(null, ink, null, start, range.Start.GetOffsetToPosition(range.End)));
        }

        private void Refresh() => Refresh(editor.Selection, NoteChecklist.SelectedStyle(editor));

        internal void Refresh(TextRange target, NoteListStyle? listStyle)
        {
            if (themeGlyph != null && !ReferenceEquals(themeGlyph.Foreground, editor.Foreground))
                themeGlyph.Foreground = editor.Foreground;
            if (previewInk != null) PreviewColor(previewInk);
            int? currentSize = NoteFormatting.SelectedSize(target);
            sizeLabel.Text = currentSize?.ToString(CultureInfo.InvariantCulture) ?? "—";
            smaller.IsEnabled = !currentSize.HasValue || currentSize > NoteFormatting.MinimumBodySize;
            larger.IsEnabled = !currentSize.HasValue || currentSize < NoteFormatting.MaximumBodySize;
            var weight = target.GetPropertyValue(TextElement.FontWeightProperty);
            Highlight(bold, FontWeights.Bold.Equals(weight), NoteThemeBrushes.ToolStates(theme).Hover);
            foreach (var item in listButtons) Highlight(item.Value, listStyle == item.Key);
            // Mixed selections have markers to remove, but no single style to highlight.
            listSwitch.IsChecked = listStyle != NoteListStyle.None;
            string ink = NoteFormatting.SelectedColor(target, editor);
            if (ink == selectedInk) return;
            selectedInk = ink;
            palette.BorderBrush = NoteFormatting.TryCustomInk(ink, out _) ? NoteThemeBrushes.Accent(theme) : Brushes.Transparent;
            foreach (var entry in swatches)
            {
                var button = entry.Value;
                bool active = entry.Key == ink;
                if (entry.Key == "theme") Highlight(button, active);
                else ((Border)button.Content).Child = !active ? null : new TextBlock
                {
                    Text = "✓", FontSize = 11, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI Symbol"),
                    Foreground = entry.Key != "black" && NoteThemeBrushes.IsDark(theme) ? Background : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
            }
        }

        private void Rule() => layout.Children.Add(new Border { Background = NoteThemeBrushes.Divider(theme),
            Height = 1, Margin = new Thickness(4, 5, 4, 5), Opacity = .65 });

        private ToggleButton AddSwitch(string label)
        {
            var toggle = new ToggleButton
            {
                Template = (ControlTemplate)editor.FindResource("NoteFormatSwitch"),
                Background = NoteThemeBrushes.Accent(theme), Foreground = Background,
                BorderBrush = NoteThemeBrushes.Icon(theme), Cursor = Cursors.Hand, FocusVisualStyle = null
            };
            AutomationProperties.SetName(toggle, label);
            AddRow(label, toggle);
            return toggle;
        }

        private void BuildLists(Action<NoteListStyle?> apply)
        {
            var symbols = new UniformGrid { Rows = 1, Margin = new Thickness(0, 2, 0, 0) };
            void Add(NoteListStyle style, string name, params string[] markers)
            {
                var sample = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 31 };
                foreach (string marker in markers)
                {
                    var row = new DockPanel { Height = 14 };
                    // Left-align the glyphs. A full-width ideographic comma already includes trailing space.
                    row.Children.Add(new TextBlock { Text = marker,
                        Margin = new Thickness(0, 0, style == NoteListStyle.Comma ? 0 : 3, 0),
                        FontSize = marker == "•" ? 12 : style == NoteListStyle.Comma ? 9 : 10,
                        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Segoe UI Symbol"),
                        VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(new Border { Background = NoteThemeBrushes.Icon(theme), Height = 1,
                        VerticalAlignment = VerticalAlignment.Center, Opacity = .85,
                        Margin = new Thickness(0, 0, sample.Children.Count == 2 ? 4 : 0, 0) });
                    sample.Children.Add(row);
                }
                var button = Choice(name, sample, () => apply(style));
                button.Height = 50;
                listButtons.Add(style, button);
                symbols.Children.Add(button);
            }
            Add(NoteListStyle.Bullet, "圆点", "•", "•", "•");
            Add(NoteListStyle.Number, "编号", "1.", "2.", "3.");
            Add(NoteListStyle.Comma, "中文编号", "一、", "二、", "三、");
            Add(NoteListStyle.Parentheses, "括号编号", "(1)", "(2)", "(3)");
            Add(NoteListStyle.Checklist, "勾选清单", "☐", "☐", "☐");
            layout.Children.Add(symbols);
        }
    }
}
