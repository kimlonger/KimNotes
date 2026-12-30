using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Todos;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        private void CaptureClick(object sender, RoutedEventArgs e)
        {
            if (workspace == null) return;
            ApplyCardTheme();
            workspace.Capture();
        }

        private void TranslateClick(object sender, RoutedEventArgs e) => TranslateSelection();

        private bool CanTranslate(string source) =>
            TranslateButton.IsEnabled && !Editor.IsReadOnly && !string.IsNullOrWhiteSpace(source);

        private static string TranslationTarget(string source)
        {
            // Numbers have no language signal. Send them unchanged with English as the target.
            bool hasLetters = false;
            foreach (char c in source)
            {
                if (c >= 0x3400 && c <= 0x9fff) return "en";
                if (char.IsLetter(c)) hasLetters = true;
            }
            return hasLetters ? "zh" : "en";
        }

        private async void TranslateSelection()
        {
            var source = Editor.Selection.Text;
            if (!CanTranslate(source))
            {
                SetSaveStatus("请选中文字");
                return;
            }
            var end = Editor.Selection.End;
            TranslateButton.IsEnabled = false;
            SetSaveStatus("翻译中");
            try
            {
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    string translation = await new Translator().TranslateAsync(source, "auto", TranslationTarget(source), timeout.Token);
                    if (!IsLoaded) return;
                    if (string.IsNullOrWhiteSpace(translation)) { SetSaveStatus("翻译失败"); return; }
                    if (Editor.IsReadOnly || !Editor.Selection.End.IsInSameDocument(end) ||
                        Editor.Selection.Text != source || Editor.Selection.End.CompareTo(end) != 0)
                    { SetSaveStatus("选区已变化"); return; }
                    InsertTranslation(end, translation);
                }
            }
            catch (OperationCanceledException) { if (IsLoaded) SetSaveStatus("翻译超时"); }
            catch (System.Net.Http.HttpRequestException error) { Program.LogError(error); if (IsLoaded) SetSaveStatus("网络异常"); }
            catch (Exception error) { Program.LogError(error); if (IsLoaded) SetSaveStatus("翻译失败"); }
            finally { TranslateButton.IsEnabled = true; }
        }

        private void InsertTranslation(TextPointer end, string translation)
        {
            var insertion = end.GetInsertionPosition(LogicalDirection.Backward);
            var lines = translation.Trim().Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            Editor.BeginChange();
            try
            {
                foreach (var line in lines)
                {
                    insertion = insertion.InsertLineBreak().GetPositionAtOffset(0, LogicalDirection.Forward);
                    if (line.Length != 0) insertion.InsertTextInRun(line);
                }
                Editor.Selection.Select(insertion, insertion);
            }
            finally { Editor.EndChange(); }
        }

        private void TodoClick(object sender, RoutedEventArgs e)
        {
            if (workspace == null) return;
            ApplyCardTheme();
            string content = GetTodoSelection();
            if (content == null)
            {
                workspace.ShowTodos();
                return;
            }
            var editor = new TodoEditor(content);
            editor.Confirmed += (sender, args) =>
            {
                if (!discarding && !SaveCurrentNoteSafe())
                {
                    args.Cancel = true;
                    return;
                }
                var task = TodoStore.AddDetailed(editor.TodoText, editor.Due, editor.Repeat,
                    editor.Priority, false, discarding ? null : path, content.Trim());
                ApplyCardTheme();
                workspace.OnTodoCreated(task);
            };
            editor.ShowBeside(this);
        }

        private string GetTodoSelection()
        {
            if (Editor.Selection.IsEmpty) return null;
            string text = Editor.Selection.Text;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static void OpenNoteLink(object sender, RequestNavigateEventArgs e)
        {
            if (!e.Uri.IsAbsoluteUri || (e.Uri.Scheme != "https" && e.Uri.Scheme != "http")) return;
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception error) { Program.LogError(error); }
        }

        private void EditorImageClick(object sender, MouseButtonEventArgs args)
        {
            if (imageResize != null && args.OriginalSource is Visual source &&
                (source == imageResize || imageResize.IsAncestorOf(source))) return;
            if (args.ClickCount == 1 && NoteChecklist.TryToggleAt(Editor, args.GetPosition(Editor)))
            {
                args.Handled = true;
                return;
            }
            if (args.OriginalSource is Image image && SelectImage(image))
            {
                args.Handled = true;
                if (args.ClickCount == 2 && workspace != null && NoteBitmap.GetPreviewSource(image) is BitmapSource bitmap)
                {
                    var screen = image.PointToScreen(new Point(image.ActualWidth / 2, image.ActualHeight / 2));
                    workspace.PreviewImage(bitmap, new System.Drawing.Point((int)Math.Round(screen.X), (int)Math.Round(screen.Y)));
                }
            }
            else DismissImageResize();
        }

        private void PrepareImageMenu(object sender, MouseButtonEventArgs args)
        {
            args.Handled = true;
            if (args.OriginalSource is Image image && SelectImage(image)) return;
            if (Editor.Selection.IsEmpty || selectedImage != null)
            {
                var point = Editor.GetPositionFromPoint(args.GetPosition(Editor), true) ?? Editor.CaretPosition;
                DismissImageResize();
                Editor.Selection.Select(point, point);
            }
            PrepareEditorMenu(PlacementMode.MousePoint);
        }

        private TextElement ImageContainer(Image image)
        {
            if (image?.Parent is TextElement element && (element is InlineUIContainer || element is BlockUIContainer) &&
                element.ElementStart.IsInSameDocument(Editor.Document.ContentStart)) return element;
            return null;
        }

        private bool SelectImage(Image image)
        {
            var container = ImageContainer(image);
            if (container == null || !(image.Source is BitmapSource source)) return false;
            NoteBitmap.Attach(Editor.Document, image, source);
            Editor.Focus();
            DismissImageResize();
            Editor.Selection.Select(container.ElementStart, container.ElementEnd);
            selectedImage = image;
            imageResize = NoteImageAdorner.ShowOn(image, width => ResizeImageTo(image, width));
            return true;
        }

        private void DeleteSelectedImage(object sender, KeyEventArgs args)
        {
            if (selectedImage != null && args.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                args.Handled = DeleteImage(selectedImage);
                return;
            }
            if (args.Key != Key.Apps && (args.Key != Key.F10 || Keyboard.Modifiers != ModifierKeys.Shift)) return;
            if (CanOpenEditorMenu()) PrepareEditorMenu(PlacementMode.Bottom).IsOpen = true;
            args.Handled = true;
        }

        private bool DeleteImage(Image image)
        {
            var container = ImageContainer(image);
            if (container == null) return false;
            if (selectedImage == image) DismissImageResize();
            new TextRange(container.ElementStart, container.ElementEnd).Text = "";
            MarkEdited();
            return true;
        }

        private void ExecuteImageClipboardCommand(object sender, ExecutedRoutedEventArgs args)
        {
            if (args.Command == ApplicationCommands.Paste)
            {
                try { args.Handled = !Editor.IsReadOnly && TryInsertImageFiles(Clipboard.GetDataObject()); }
                catch (ExternalException error)
                {
                    args.Handled = true;
                    ReportClipboardUnavailable(error);
                }
                return;
            }
            if (args.Command != ApplicationCommands.Copy && args.Command != ApplicationCommands.Cut && args.Command != EditingCommands.Delete) return;
            var image = selectedImage;
            if (ImageContainer(image) == null) return;
            args.Handled = true;
            if (args.Command == EditingCommands.Delete) DeleteImage(image);
            else if (args.Command == ApplicationCommands.Cut) CutImage(image);
            else CopyImage(image);
        }

        private void CanExecuteImageFilePaste(object sender, CanExecuteRoutedEventArgs args)
        {
            if (args.Command != ApplicationCommands.Paste || Editor.IsReadOnly) return;
            try
            {
                // RichTextBox does not recognize Explorer's clipboard file list.
                if (!HasImageFiles(Clipboard.GetDataObject())) return;
                args.CanExecute = true;
                args.Handled = true;
            }
            catch (ExternalException) { }
        }

        private bool CutImage(Image image) => CopyImage(image) && DeleteImage(image);

        private bool CopyImage(Image image)
        {
            if (ImageContainer(image) == null || !(NoteBitmap.GetFullResolutionSource(image) is BitmapSource bitmap)) return false;
            try
            {
                bool decodedTemp = !ReferenceEquals(bitmap, image.Source);
                Clipboard.SetImage(bitmap);
                if (decodedTemp) MemoryReclaimer.ImagesReleased((long)bitmap.PixelWidth * bitmap.PixelHeight);
                return true;
            }
            catch (ExternalException error)
            {
                ReportClipboardUnavailable(error);
                return false;
            }
        }

        private void ReportClipboardUnavailable(ExternalException error)
        {
            Program.LogError(error);
            SetSaveStatus("剪贴板忙，请重试");
        }

        private void ResizeImage(Image image, double factor)
        {
            double width = double.IsNaN(image.Width) ? image.ActualWidth : image.Width;
            ResizeImageTo(image, width * factor);
        }

        private void ResizeImageTo(Image image, double width)
        {
            double clamped = Math.Max(24, Math.Min(Editor.ActualWidth - 12, width));
            if (image.Width == clamped && double.IsNaN(image.Height)) return;
            image.Width = clamped;
            image.Height = double.NaN;
            MarkEdited();
        }

        private Image selectedImage;
        private NoteImageAdorner imageResize;

        private void DismissImageResize()
        {
            imageResize?.Dismiss();
            imageResize = null;
            selectedImage = null;
        }

        private void PasteImage(object sender, DataObjectPastingEventArgs e)
        {
            BitmapSource bitmap;
            try
            {
                if (TryInsertImageFiles(e.DataObject))
                {
                    e.CancelCommand();
                    return;
                }
                if (e.DataObject.GetDataPresent(DataFormats.Rtf)) return;
                bitmap = e.DataObject.GetData(DataFormats.Bitmap) as BitmapSource;
            }
            catch (ExternalException error)
            {
                e.CancelCommand();
                ReportClipboardUnavailable(error);
                return;
            }
            if (bitmap == null) return;
            e.CancelCommand();
            PasteBitmaps(new[] { bitmap }, null);
        }

        private void PasteBitmaps(IReadOnlyList<BitmapSource> bitmaps, TextPointer dropPosition)
        {
            if (bitmaps.Count == 0) return;
            var selection = Editor.Selection;
            bool replace = dropPosition == null && !selection.IsEmpty;
            var start = replace ? selection.Start.GetPositionAtOffset(0, LogicalDirection.Backward) : null;
            var end = (dropPosition ?? selection.End).GetPositionAtOffset(0, LogicalDirection.Backward);
            var replacedImage = replace ? selectedImage : null;
            var inserted = new List<InlineUIContainer>(bitmaps.Count);
            Editor.BeginChange();
            try
            {
                var placement = end.GetInsertionPosition(LogicalDirection.Forward);
                if (placement == null) return;
                // Leave the original range alone until the new bitmaps have been inserted.
                inserted.Add(InsertBitmap(bitmaps[0], placement));
                for (int i = 1; i < bitmaps.Count; i++)
                    inserted.Add(InsertBitmap(bitmaps[i], Editor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward)));
                if (replacedImage != null)
                {
                    if (!DeleteImage(replacedImage)) throw new InvalidOperationException("原图已变化，未执行替换。");
                }
                else if (replace)
                {
                    var replacementStart = inserted[0].ElementStart;
                    new TextRange(start, end.CompareTo(replacementStart) < 0 ? end : replacementStart).Text = "";
                }
            }
            catch
            {
                for (int i = inserted.Count - 1; i >= 0; i--)
                    if (inserted[i].Parent != null)
                        new TextRange(inserted[i].ElementStart, inserted[i].ElementEnd).Text = "";
                throw;
            }
            finally { Editor.EndChange(); }
        }

        private InlineUIContainer InsertBitmap(BitmapSource source, TextPointer placement)
        {
            var image = new Image
            {
                Width = Math.Min(Math.Max(80, Editor.ActualWidth - 16), NoteBitmap.NaturalDipWidth(source)),
                Stretch = Stretch.Uniform
            };
            var inline = new InlineUIContainer(image, placement);
            NoteBitmap.Attach(Editor.Document, image, source);
            Editor.CaretPosition = inline.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
            MarkEdited();
            return inline;
        }

        private void UpdateImageDragEffect(object sender, DragEventArgs e) => SetImageDropEffect(e);

        private bool SetImageDropEffect(DragEventArgs e)
        {
            if (!HasImageFiles(e.Data)) return false;
            e.Effects = !Editor.IsReadOnly && (e.AllowedEffects & DragDropEffects.Copy) != 0
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            return e.Effects == DragDropEffects.Copy;
        }

        private void DropImages(object sender, DragEventArgs e)
        {
            if (!SetImageDropEffect(e)) return;
            var position = Editor.GetPositionFromPoint(e.GetPosition(Editor), true) ?? Editor.CaretPosition;
            TryInsertImageFiles(e.Data, position);
            Editor.Focus();
        }
    }
}
