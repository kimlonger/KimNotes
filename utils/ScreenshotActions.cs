using System;
using System.Drawing;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public static partial class ScreenshotHelper
    {
        private static void ShowScreenshotToolbar(Form form)
        {
            var state = form.Tag as ScreenshotState;
            if (state == null || state.SuppressHistory || state.IsAnnotating || form.IsDisposed) return;
            if (state.InlineToolbar != null) { state.InlineToolbar.Visible = true; return; }
            if (state.Toolbar == null || state.Toolbar.IsDisposed)
                state.Toolbar = new ScreenshotToolbarForm(action => RunScreenshotAction(form, action));
            state.Toolbar.Tools.Buttons["undo"].Enabled = state.CanUndo;
            state.Toolbar.Follow(form);
            if (!state.Toolbar.Visible) state.Toolbar.Show(form);
        }

        private static bool HandleCaptureKey(Form form, Keys keys)
        {
            if (!(form.Tag is ScreenshotState state) || form.IsDisposed) return false;
            if (state.IsColorPicking && keys == Keys.Escape) { EndColorPick(form); return true; }
            if (form.ActiveControl is TransparentInputBox) return false;

            if (keys == (Keys.Control | Keys.Z))
            {
                if (state.IsAnnotating) state.SelectAnnotationTool?.Invoke("undo");
                else if (state.CanUndo) UndoCommittedAnnotation(form);
                else return false;
            }
            else if (keys == (Keys.Control | Keys.C))
            {
                RunScreenshotAction(form, state.InlineToolbar != null ? "copy-close" : "copy");
            }
            else if (keys == (Keys.Control | Keys.S))
            {
                RunScreenshotAction(form, "save");
            }
            else if (keys == Keys.Enter && (state.InlineToolbar != null || state.IsAnnotating))
            {
                RunScreenshotAction(form, state.InlineToolbar != null && !state.IsAnnotating ? "copy-close" : "check");
            }
            else return false;

            return true;
        }

        private static void CopyImageSafely(Image image)
        {
            if (image == null) return;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using (var copy = new Bitmap(image))
                    {
                        var data = new DataObject();
                        data.SetImage(copy);
                        Clipboard.SetDataObject(data, true, 5, 25);
                        return;
                    }
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    if (attempt == 19) throw;
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(40);
                }
            }
        }

        private static void RunScreenshotAction(Form form, string action)
        {
            var state = form.Tag as ScreenshotState;
            if (state == null || form.IsDisposed) return;
            try
            {
                if (state.IsColorPicking)
                {
                    EndColorPick(form);
                    if (action == "eyedropper") return;
                }

                if (action == "rect" || action == "arrow" || action == "pen" || action == "mosaic" || action == "text")
                {
                    form.Activate();
                    if (!state.IsAnnotating) AnnotateImages(GetCurrentImage(form), form);
                    state.SelectAnnotationTool?.Invoke(action);
                    return;
                }

                if (action == "undo")
                {
                    if (state.IsAnnotating) state.SelectAnnotationTool?.Invoke("undo");
                    else UndoCommittedAnnotation(form);
                    return;
                }

                if (action == "close")
                {
                    state.CleanupAnnotation?.Invoke();
                    form.Close();
                    return;
                }

                state.FinishAnnotation?.Invoke();

                switch (action)
                {
                    case "copy":
                        CopyImageSafely(GetCurrentImage(form));
                        if (state.InlineToolbar != null)
                        {
                            state.FinishOverlayWithoutPin?.Invoke();
                            return;
                        }
                        FloatingNotice.ShowNotice("已复制到剪贴板", form);
                        break;

                    case "copy-close":
                        CopyImageSafely(GetCurrentImage(form));
                        state.FinishOverlayWithoutPin?.Invoke();
                        break;

                    case "check":
                        CopyImageSafely(GetCurrentImage(form));
                        var picture = GetPictureBox(form);
                        if (picture != null) picture.Cursor = Cursors.Default;
                        state.Toolbar?.Hide();
                        if (state.InlineToolbar != null) state.InlineToolbar.Visible = false;
                        form.TopMost = true;
                        state.CompleteCapture?.Invoke();
                        form.Activate();
                        break;

                    case "save":
                        SaveWithDialog(GetCurrentImage(form));
                        if (state.InlineToolbar != null)
                            state.FinishOverlayWithoutPin?.Invoke();
                        break;

                    case "notes":
                        InsertIntoLatestNote(GetCurrentImage(form));
                        if (state.InlineToolbar != null) state.FinishOverlayWithoutPin?.Invoke();
                        else form.Close();
                        break;

                    case "ocr":
                        using (var copy = LocalOcr.Snapshot(GetCurrentImage(form)))
                        {
                            if (state.InlineToolbar != null) state.FinishOverlayWithoutPin?.Invoke();
                            ScanOCR(copy);
                        }
                        break;

                    case "eyedropper":
                        StartColorPick(form);
                        break;
                }
            }
            catch (Exception e)
            {
                Program.LogError(e);
                ThemedDialog.ShowInfo("截图操作未完成", e.Message, form);
            }
            finally
            {
                if (!form.IsDisposed && form.Visible && state.InlineToolbar != null && !form.ContainsFocus)
                    form.Activate();
            }
        }
    }
}
