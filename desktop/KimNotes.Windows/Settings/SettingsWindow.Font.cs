using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class SettingsWindow
    {
        private static readonly FontFamily ChecklistGlyphs = new FontFamily("Segoe UI Symbol");
        private UniformGrid fontSizes;
        private readonly TextBox sizeInput = new TextBox { Text = InitConfig.DefaultEditorFontSizeValue };
        private Button decreaseSize, increaseSize;
        private readonly TextBlock bodySample = Text("");
        private readonly Run firstMarker = new Run();
        private readonly Run secondMarker = new Run();
        private readonly Run firstSample = new Run("整理本周计划");
        private readonly Run markedSample = new Run("周五前交初稿");
        private readonly UniformGrid bodyColors = new UniformGrid { Rows = 1, HorizontalAlignment = HorizontalAlignment.Left };
        private CheckBox markBold;
        private readonly LineBreak sampleBreak = new LineBreak();
        private OpacitySlider opacitySlider;
        private TextBlock opacityValueText;
        private StackPanel noteSizeMode;
        private Border previewPaperFill;
        private Border previewBackdrop;
        private bool lastPreviewDark;
        private int backgroundOpacity = InitConfig.DefaultNoteBackgroundOpacity;
        private static readonly Brush LightCheckerboardBrush = CreateCheckerboardBrush(
            Color.FromRgb(233, 239, 246), Color.FromRgb(249, 251, 253));
        private static readonly Brush DarkCheckerboardBrush = CreateCheckerboardBrush(
            Color.FromRgb(37, 49, 68), Color.FromRgb(27, 36, 52));

        private static string SizeHint => $"请输入 {NoteFormatting.MinimumBodySize}–{NoteFormatting.MaximumBodySize} 的整数";

        private FrameworkElement BuildFontSizeControl()
        {
            void Step(int delta)
            {
                int next = System.Math.Max(NoteFormatting.MinimumBodySize,
                    System.Math.Min(NoteFormatting.MaximumBodySize, (int)bodySample.FontSize + delta));
                sizeInput.Text = next.ToString(CultureInfo.InvariantCulture);
            }

            Button StepButton(string symbol, string label, int delta)
            {
                var button = Button(symbol, () => Step(delta));
                button.Width = 28;
                button.Height = 31;
                button.Padding = new Thickness(0);
                button.FontSize = 16;
                AutomationProperties.SetName(button, label);
                button.ToolTip = SettingTip(label);
                return button;
            }

            fontSizes.Margin = new Thickness(2, 0, 10, 0);
            sizeInput.Width = 46;
            sizeInput.Height = 31;
            sizeInput.FontSize = 13;
            sizeInput.Margin = new Thickness(2, 0, 2, 0);
            sizeInput.Style = (Style)Resources["Settings.FontSizeInput"];
            sizeInput.ToolTip = SettingTip(SizeHint);
            AutomationProperties.SetName(sizeInput, "正文字号");
            AutomationProperties.SetHelpText(sizeInput, SizeHint);
            sizeInput.GotKeyboardFocus += (sender, args) => sizeInput.SelectAll();
            sizeInput.PreviewKeyDown += (sender, args) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || (args.Key != Key.Up && args.Key != Key.Down)) return;
                Step(args.Key == Key.Up ? 1 : -1);
                args.Handled = true;
            };
            sizeInput.TextChanged += (sender, args) => UpdateSizeInput();
            decreaseSize = StepButton("−", "减小正文字号", -1);
            increaseSize = StepButton("+", "增大正文字号", 1);
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { fontSizes, decreaseSize, sizeInput, increaseSize }
            };
        }

        private void UpdateSizeInput()
        {
            NoteFormatting.TryBodySize(sizeInput.Text, out int size);
            foreach (RadioButton preset in fontSizes.Children)
                preset.IsChecked = Equals(preset.Tag, size.ToString(CultureInfo.InvariantCulture));
            UpdateStylePreview();
            decreaseSize.IsEnabled = bodySample.FontSize > NoteFormatting.MinimumBodySize;
            increaseSize.IsEnabled = bodySample.FontSize < NoteFormatting.MaximumBodySize;
            DraftChanged();
        }

        private string FontSizeSetting()
        {
            if (!NoteFormatting.TryBodySize(sizeInput.Text, out int size))
                return NoteFormatting.CustomSizePrefix + sizeInput.Text;
            string number = size.ToString(CultureInfo.InvariantCulture);
            return NoteFormatting.BodyFontSizes.Contains(size) ? number : NoteFormatting.CustomSizePrefix + number;
        }

        private Border BuildStylePreview()
        {
            bodySample.FontFamily = NoteFormatting.BodyFontFamily;
            TextOptions.SetTextFormattingMode(bodySample, TextFormattingMode.Ideal);
            bodySample.VerticalAlignment = VerticalAlignment.Center;
            bodySample.Inlines.Add(firstMarker);
            bodySample.Inlines.Add(firstSample);
            bodySample.Inlines.Add(sampleBreak);
            bodySample.Inlines.Add(secondMarker);
            bodySample.Inlines.Add(markedSample);
            bodySample.TextTrimming = TextTrimming.CharacterEllipsis;
            previewBackdrop = new Border
            {
                CornerRadius = new CornerRadius(7),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            previewPaperFill = new Border
            {
                CornerRadius = new CornerRadius(7),
                IsHitTestVisible = false
            };
            previewPaperFill.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
            var textHost = new Border
            {
                Padding = new Thickness(12, 0, 12, 0),
                Height = 80,
                Background = Brushes.Transparent,
                Child = bodySample
            };
            var layers = new Grid { Children = { previewBackdrop, previewPaperFill, textHost } };
            var paper = new Border
            {
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Height = 80, ClipToBounds = true, Child = layers
            };
            paper.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return paper;
        }

        private FrameworkElement BuildOpacityControl()
        {
            opacitySlider = new OpacitySlider { Width = 176 };
            opacitySlider.UseSettingsTheme();
            AutomationProperties.SetName(opacitySlider, "背景透明度");
            opacitySlider.ValueChanged += value =>
            {
                backgroundOpacity = value;
                opacityValueText.Text = value.ToString(CultureInfo.InvariantCulture) + "%";
                UpdateStylePreview();
                DraftChanged();
            };
            opacityValueText = Text(InitConfig.DefaultNoteBackgroundOpacityValue + "%", Muted);
            opacityValueText.Width = 42;
            opacityValueText.FontSize = 13;
            opacityValueText.Margin = new Thickness(10, 0, 0, 0);
            opacityValueText.VerticalAlignment = VerticalAlignment.Center;
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { opacitySlider, opacityValueText }
            };
        }

        private void LoadBackgroundOpacity(string raw)
        {
            backgroundOpacity = InitConfig.ParseNoteBackgroundOpacity(raw);
            opacitySlider?.SetValueSilent(backgroundOpacity);
            if (opacityValueText != null)
                opacityValueText.Text = backgroundOpacity.ToString(CultureInfo.InvariantCulture) + "%";
        }

        private FrameworkElement BuildNoteSizeControl()
        {
            noteSizeMode = new StackPanel { Orientation = Orientation.Horizontal };
            FormatChoices(noteSizeMode, "窗口大小", "Settings.Segment",
                (bool.FalseString, "默认"),
                (bool.TrueString, "沿用上次"));
            foreach (RadioButton option in noteSizeMode.Children)
            {
                option.GroupName = "NoteSizeMode";
                option.Padding = new Thickness(8, 0, 8, 0);
                option.Margin = new Thickness(0, 0, 4, 0);
                option.ToolTip = SettingTip(Equals(option.Tag, bool.TrueString)
                    ? "新建便签记住最近调整的宽高"
                    : "新建便签使用默认宽高");
            }
            var hint = Text("记住最近调整的宽高", Muted);
            hint.FontSize = 12;
            hint.Margin = new Thickness(10, 0, 0, 0);
            hint.VerticalAlignment = VerticalAlignment.Center;
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { noteSizeMode, hint }
            };
        }

        private static Brush CreateCheckerboardBrush(Color even, Color odd)
        {
            const double cell = 7;
            var group = new DrawingGroup();
            var evenBrush = new SolidColorBrush(even);
            var oddBrush = new SolidColorBrush(odd);
            evenBrush.Freeze();
            oddBrush.Freeze();
            group.Children.Add(new GeometryDrawing(evenBrush, null, new RectangleGeometry(new Rect(0, 0, cell * 2, cell * 2))));
            group.Children.Add(new GeometryDrawing(oddBrush, null, new RectangleGeometry(new Rect(cell, 0, cell, cell))));
            group.Children.Add(new GeometryDrawing(oddBrush, null, new RectangleGeometry(new Rect(0, cell, cell, cell))));
            group.Freeze();
            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, cell * 2, cell * 2),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }

        private void UpdateStylePreview()
        {
            if (NoteFormatting.TryBodySize(sizeInput.Text, out int size))
            {
                bodySample.FontSize = size;
                bodySample.LineHeight = NoteFormatting.BodyLineHeight(size);
            }
            // Keep an actual-size preview without pushing the controls down at large sizes.
            bool compact = bodySample.FontSize > 26;
            if (compact && sampleBreak.Parent != null) bodySample.Inlines.Remove(sampleBreak);
            if (!compact && sampleBreak.Parent == null) bodySample.Inlines.InsertBefore(secondMarker, sampleBreak);
            firstSample.Text = compact ? "计划  " : "整理本周计划";
            markedSample.Text = compact ? "交稿" : "周五前交初稿";
            string style = ChoiceValue(listStyle, "bullet");
            bool checklist = style == "checklist";
            (firstMarker.Text, secondMarker.Text) = style switch
            {
                "number" => ("1. ", "2. "),
                "comma" => ("一、 ", "二、 "),
                "parentheses" => ("(1) ", "(2) "),
                "checklist" => ("☑ ", "☐ "),
                _ => ("• ", "• ")
            };
            if (compact) secondMarker.Text = "";
            if (checklist) firstMarker.FontFamily = secondMarker.FontFamily = ChecklistGlyphs;
            else
            {
                firstMarker.ClearValue(TextElement.FontFamilyProperty);
                secondMarker.ClearValue(TextElement.FontFamilyProperty);
            }
            string bodyInk = ChoiceValue(bodyColors, "theme");
            if (NoteFormatting.TryCustomInk(bodyInk, out var text)) bodySample.Foreground = text;
            else bodySample.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.BodyInk(bodyInk));
            if (checklist) firstMarker.SetResourceReference(TextElement.ForegroundProperty, DesktopCardTheme.SettingsAccent);
            else firstMarker.ClearValue(TextElement.ForegroundProperty);
            string color = ChoiceValue(colorStrip, "theme");
            markedSample.FontWeight = markBold.IsChecked == true ? FontWeights.Bold : FontWeights.Normal;
            if (color == "theme") markedSample.ClearValue(TextElement.ForegroundProperty);
            else if (NoteFormatting.TryCustomInk(color, out var mark)) markedSample.Foreground = mark;
            else markedSample.SetResourceReference(TextElement.ForegroundProperty, DesktopCardTheme.EditorInk(color));

            bool dark = NoteThemeBrushes.IsDark(DesktopCardTheme.Current);
            if (previewBackdrop != null)
            {
                bool translucent = backgroundOpacity < InitConfig.MaxNoteBackgroundOpacity;
                previewBackdrop.Visibility = translucent ? Visibility.Visible : Visibility.Collapsed;
                if (translucent && (previewBackdrop.Background == null || lastPreviewDark != dark))
                {
                    lastPreviewDark = dark;
                    previewBackdrop.Background = dark ? DarkCheckerboardBrush : LightCheckerboardBrush;
                }
            }
            if (previewPaperFill != null) previewPaperFill.Opacity = backgroundOpacity / 100.0;
        }

        private StackPanel InkRow(Panel choices, string title)
        {
            var button = new Button
            {
                Style = (Style)Resources["Settings.Palette"], DataContext = choices,
                Content = NoteColorPicker.PaletteIcon(), ToolTip = SettingTip(title)
            };
            AutomationProperties.SetName(button, title);
            button.Click += (sender, args) =>
            {
                var theme = DesktopCardTheme.Current;
                var popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Top,
                    AllowsTransparency = true, StaysOpen = false, VerticalOffset = -4 };
                var ink = choices == bodyColors ? bodySample.Foreground : markedSample.Foreground;
                var initial = (ink as SolidColorBrush)?.Color ?? Colors.Black;
                void Close() { popup.IsOpen = false; if (IsVisible) button.Focus(); }
                void DismissPopup(object s, System.EventArgs e) => popup.IsOpen = false;
                LocationChanged += DismissPopup;
                SizeChanged += DismissPopup;
                Deactivated += DismissPopup;
                Closed += DismissPopup;
                var picker = new NoteColorPicker(theme, initial, value => { PickInk(choices, value); Close(); }, Close);
                picker.PreviewChanged += brush =>
                {
                    if (brush == null) UpdateStylePreview();
                    else if (choices == bodyColors) bodySample.Foreground = brush;
                    else markedSample.Foreground = brush;
                };
                popup.Closed += (s, e) =>
                {
                    LocationChanged -= DismissPopup;
                    SizeChanged -= DismissPopup;
                    Deactivated -= DismissPopup;
                    Closed -= DismissPopup;
                    popup.Child = null;
                    popup.PlacementTarget = null;
                    UpdateStylePreview();
                    MemoryReclaimer.SurfacesReleased();
                };
                popup.Child = new WindowFrame { Width = 218, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 8, 9, 8),
                    Background = NoteThemeBrushes.Surface(theme), BorderBrush = DesktopCardTheme.WindowEdgeFor(theme),
                    UseLayoutRounding = true, Child = picker };
                popup.IsOpen = true;
                picker.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            };
            choices.AddHandler(RadioButton.CheckedEvent, new RoutedEventHandler((s, e) => choices.Tag = null));
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { choices, button } };
        }

        private void PickInk(Panel choices, string key)
        {
            bool legacy = key == "orange" || (key == "gray" && choices == bodyColors);
            if (NoteFormatting.TryCustomInk(key, out _) || legacy)
            {
                foreach (RadioButton option in choices.Children) option.IsChecked = false;
                choices.Tag = key;
            }
            else PickChoice(choices, key);
            UpdateStylePreview();
            DraftChanged();
        }

        private RadioButton InkSwatch(string key, string name, string resource)
        {
            var option = new RadioButton { Tag = key, Style = (Style)Resources["Settings.Swatch"] };
            if (key == "theme")
            {
                option.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.SettingsInput);
                option.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.SettingsAccent);
                option.Content = "A";
                option.FontSize = 11.5;
                option.FontWeight = FontWeights.SemiBold;
            }
            else if (resource != null) option.SetResourceReference(Control.BackgroundProperty, resource);
            option.ToolTip = SettingTip(name);
            AutomationProperties.SetName(option, name);
            option.Checked += FormatChoiceChanged;
            return option;
        }

        private void FormatChoiceChanged(object sender, RoutedEventArgs args)
        {
            if (sender is RadioButton preset && preset.Parent == fontSizes && preset.IsChecked == true)
                sizeInput.Text = (string)preset.Tag;
            UpdateStylePreview();
            DraftChanged();
        }

        private void LoadBodyFont(string savedSize, string savedColor)
        {
            sizeInput.Text = NoteFormatting.BodyFontSize(savedSize).ToString(CultureInfo.InvariantCulture);
            UpdateSizeInput();
            PickInk(bodyColors, savedColor);
        }
    }
}
