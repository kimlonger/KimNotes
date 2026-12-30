using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Settings;

namespace KimNotes.Windows.Capture
{
    internal sealed class CaptureTextResultWindow : FeatureWindow, ISoftwareSurfaceWindow
    {
        private readonly Func<string, CancellationToken, Task<bool>> copyText;
        private readonly Action<string> createNote;
        private readonly Action<string> appendNote;
        private readonly TextBlock statusLabel;
        private readonly Button translateButton;
        private readonly Border textBoxFrame;
        private readonly TextBox textBox;
        private readonly Button copyButton;
        private readonly Button appendButton;
        private readonly Button newNoteButton;
        private CancellationTokenSource activeRequest;
        private string originalText;
        private string translatedText;
        private bool showingTranslation;
        private bool updatingText;

        internal CaptureTextResultWindow(string title, string initialText, string statusHint,
            Func<string, CancellationToken, Task<bool>> copyText, Action<string> createNote,
            Action<string> appendNote, Window owner = null)
            : base(title, 388, 272, radius: 8, titleHeight: 31)
        {
            MemoryReclaimer.TrackWindow(this);
            this.copyText = copyText;
            this.createNote = createNote;
            this.appendNote = appendNote;
            MinWidth = 320;
            MinHeight = 200;
            ShowInTaskbar = false;
            Topmost = true;
            if (owner != null && owner.IsLoaded && owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            var layout = new DockPanel { Margin = new Thickness(14, 10, 14, 12) };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            translateButton = Button("翻译", ToggleOrTranslate);
            translateButton.Height = 26;
            translateButton.Padding = new Thickness(9, 0, 9, 0);
            translateButton.FontSize = 12;
            DockPanel.SetDock(translateButton, Dock.Right);
            header.Children.Add(translateButton);

            statusLabel = Text(statusHint ?? "识别完成，可直接编辑或写入便签", Muted);
            statusLabel.FontSize = 12;
            statusLabel.Margin = new Thickness(0, 0, 8, 0);
            statusLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(statusLabel);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            newNoteButton = Button("新建便签", WriteNewNote, primary: true);
            newNoteButton.Height = 30;
            appendButton = Button("追加到便签", AppendToActiveNote);
            appendButton.Height = 30;
            appendButton.Margin = new Thickness(0, 0, 8, 0);
            copyButton = Button("复制", CopyCurrentText);
            copyButton.Height = 30;
            copyButton.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(copyButton);
            actions.Children.Add(appendButton);
            actions.Children.Add(newNoteButton);
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);

            var borderStyle = new Style(typeof(Border));
            borderStyle.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Field)));
            borderStyle.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(DesktopCardTheme.Line)));
            var focused = new Trigger { Property = IsKeyboardFocusWithinProperty, Value = true };
            focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(DesktopCardTheme.Accent)));
            borderStyle.Triggers.Add(focused);

            textBox = new TextBox
            {
                Text = initialText ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(9, 7, 9, 7),
                FontSize = 13,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FocusVisualStyle = null
            };
            textBox.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            textBox.SetResourceReference(TextBox.CaretBrushProperty, DesktopCardTheme.Ink);
            textBox.TextChanged += (sender, args) =>
            {
                if (!updatingText)
                {
                    originalText = null;
                    translatedText = null;
                    showingTranslation = false;
                    translateButton.Content = "翻译";
                }
                RefreshActionStates();
            };

            textBoxFrame = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Style = borderStyle,
                Child = textBox
            };
            layout.Children.Add(textBoxFrame);

            Body.Content = layout;
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    Close();
                }
            };
            Loaded += (sender, args) => textBox.Focus();
            Closed += (sender, args) =>
            {
                activeRequest?.Cancel();
                activeRequest?.Dispose();
                activeRequest = null;
                Owner = null;
            };
            RefreshActionStates();
        }

        private void RefreshActionStates()
        {
            bool hasText = !string.IsNullOrWhiteSpace(textBox.Text);
            copyButton.IsEnabled = hasText && copyText != null;
            appendButton.IsEnabled = hasText && appendNote != null;
            newNoteButton.IsEnabled = hasText && createNote != null;
            translateButton.IsEnabled = activeRequest == null && hasText;
        }

        private async void CopyCurrentText()
        {
            string value = textBox.Text;
            if (copyText == null || string.IsNullOrWhiteSpace(value)) return;
            copyButton.IsEnabled = false;
            try
            {
                bool ok = await copyText(value, CancellationToken.None);
                if (IsLoaded) statusLabel.Text = ok ? "已复制到剪贴板" : "复制未完成，请重试";
            }
            catch (Exception error)
            {
                if (IsLoaded) statusLabel.Text = error.Message;
            }
            finally
            {
                if (IsLoaded) RefreshActionStates();
            }
        }

        private void AppendToActiveNote()
        {
            string value = textBox.Text;
            if (appendNote == null || string.IsNullOrWhiteSpace(value)) return;
            appendNote(value);
            Close();
        }

        private void WriteNewNote()
        {
            string value = textBox.Text;
            if (createNote == null || string.IsNullOrWhiteSpace(value)) return;
            createNote(value);
            Close();
        }

        private async void ToggleOrTranslate()
        {
            if (translatedText != null && originalText != null)
            {
                showingTranslation = !showingTranslation;
                updatingText = true;
                textBox.Text = showingTranslation ? translatedText : originalText;
                updatingText = false;
                translateButton.Content = showingTranslation ? "原文" : "译文";
                statusLabel.Text = showingTranslation ? "已切换为译文" : "已切换为原文";
                RefreshActionStates();
                return;
            }

            string source = textBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(source) || activeRequest != null) return;
            originalText = textBox.Text;
            activeRequest = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            translateButton.Content = "翻译中";
            statusLabel.Text = "正在翻译识别文字…";
            RefreshActionStates();
            try
            {
                string result = await new Translator().TranslateAsync(source, "auto", TranslationTarget(source), activeRequest.Token);
                if (!IsLoaded) return;
                if (string.IsNullOrWhiteSpace(result))
                {
                    statusLabel.Text = "未获取到翻译结果";
                    translateButton.Content = "翻译";
                    return;
                }
                translatedText = result;
                showingTranslation = true;
                updatingText = true;
                textBox.Text = result;
                updatingText = false;
                translateButton.Content = "原文";
                statusLabel.Text = "翻译完成，可继续编辑或写入便签";
            }
            catch (OperationCanceledException)
            {
                if (IsLoaded)
                {
                    statusLabel.Text = "翻译超时，请重试";
                    translateButton.Content = "翻译";
                }
            }
            catch (Exception error)
            {
                if (IsLoaded)
                {
                    statusLabel.Text = error.Message;
                    translateButton.Content = "翻译";
                }
            }
            finally
            {
                activeRequest?.Dispose();
                activeRequest = null;
                if (IsLoaded) RefreshActionStates();
            }
        }

        private static string TranslationTarget(string source)
        {
            bool hasLetters = false;
            foreach (char c in source)
            {
                if (c >= 0x3400 && c <= 0x9fff) return "en";
                if (char.IsLetter(c)) hasLetters = true;
            }
            return hasLetters ? "zh" : "en";
        }
    }
}
