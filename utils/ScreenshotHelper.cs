using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public static partial class ScreenshotHelper
    {
        private static int captureInProgress;
        private static readonly Color OuterBorderColor = Color.FromArgb(0x9A, 0x26, 0x30, 0x3E);
        private static readonly Color InnerBorderColor = Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF);
        private static readonly Color MosaicPreviewFill = Color.FromArgb(0x74, 0x7E, 0x89, 0x95);
        private static readonly Color MosaicPreviewBorder = Color.FromArgb(0xDE, 0x42, 0x4A);

        private sealed class Annotation : IDisposable
        {
            private readonly Action<Graphics> draw;
            public IDisposable Resource { get; private set; }

            public Annotation(Action<Graphics> draw, IDisposable resource = null)
            {
                this.draw = draw;
                Resource = resource;
            }

            public void Draw(Graphics graphics) => draw(graphics);

            public void Dispose()
            {
                Resource?.Dispose();
                Resource = null;
            }
        }

        private sealed class ScreenshotState : IDisposable
        {
            public Action CleanupAnnotation { get; set; }
            public string ImagePath { get; set; }
            public bool Incognito { get; set; }
            public Size OriginalSize { get; set; }
            public string HistoryId { get; set; }
            public bool SuppressHistory { get; set; }
            public bool AutoMenu { get; set; }
            public Action FinishAnnotation { get; set; }
            public Action<string> SelectAnnotationTool { get; set; }
            public ScreenshotToolbarForm Toolbar { get; set; }
            public ScreenshotToolbarPanel InlineToolbar { get; set; }
            public CaptureAnnotationPalette Palette { get; set; }
            public Action CompleteCapture { get; set; }
            public Action FinishOverlayWithoutPin { get; set; }
            public bool HistoryDirty { get; set; } = true;
            public System.Threading.Tasks.Task<bool> PendingHistory;
            public float Scale { get; set; } = 1.0f;
            public float MinScale { get; set; } = 0.1f;
            public float MaxScale { get; set; } = 4.0f;
            public Point? ZoomPivot;
            public PointF ZoomOrigin;
            public Rectangle LastZoomBounds;
            public bool IsColorPicking { get; set; }
            public ColorLensWindow Lens { get; set; }
            public bool SuppressPickerMenu { get; set; }
            public bool IsAnnotating { get; set; }
            public bool ApplyingScale { get; set; }
            public ToolTip PickerToolTip { get; } = new ToolTip();

            public Bitmap BaseImage { get; set; }
            public List<Annotation> CommittedAnnotations { get; } = new List<Annotation>();
            public bool CanUndo => IsAnnotating || CommittedAnnotations.Count > 0;

            public int PinOpacity { get; set; } = 100;
            public bool IsClickThrough { get; set; }
            public ClickThroughEarForm Ear { get; set; }

            public ScreenshotState(Size originalSize)
            {
                OriginalSize = originalSize;
            }

            public void Dispose()
            {
                CleanupAnnotation?.Invoke();
                CleanupAnnotation = null;
                Palette?.Dispose();
                Palette = null;
                Toolbar?.Dispose();
                Toolbar = null;
                InlineToolbar = null;
                CompleteCapture = null;
                FinishOverlayWithoutPin = null;
                Lens?.Dispose();
                Lens = null;
                Ear?.Dispose();
                Ear = null;
                BaseImage?.Dispose();
                BaseImage = null;
                foreach (var a in CommittedAnnotations) a.Dispose();
                CommittedAnnotations.Clear();
                PickerToolTip.Dispose();
            }
        }

        private sealed class ScreenshotForm : Form
        {
            internal ScreenshotForm()
            {
                DoubleBuffered = true;
                BackColor = Color.White;
                SetStyle(ControlStyles.ResizeRedraw, true);
            }

            protected override void OnDpiChanged(DpiChangedEventArgs e)
            {
                e.Cancel = true;
                base.OnDpiChanged(e);
                if (Tag is ScreenshotState state && !state.IsAnnotating)
                {
                    var picture = GetPictureBox(this);
                    if (picture != null) ApplyScale(this, picture, state);
                }
                (Tag as ScreenshotState)?.Toolbar?.Follow(this);
                if (Tag is ScreenshotState st) SyncPinEar(this, st);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x02e4 && m.LParam != IntPtr.Zero) // WM_GETDPISCALEDSIZE
                {
                    Marshal.WriteInt32(m.LParam, 0, Width);
                    Marshal.WriteInt32(m.LParam, 4, Height);
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
            }

            protected override bool ProcessCmdKey(ref Message message, Keys keys)
                => HandleCaptureKey(this, keys) || base.ProcessCmdKey(ref message, keys);

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var picture = Controls.OfType<ScaledPictureBox>().FirstOrDefault();
                if (picture?.Image == null) { base.OnPaintBackground(e); return; }
                if (picture.Zooming && picture.Visible && picture.Bounds.Contains(e.ClipRectangle)) return;
                e.Graphics.Clear(BackColor);
                DrawScreenshotImage(e.Graphics, picture.Image, picture.Bounds);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    (Tag as ScreenshotState)?.Dispose();
                    Tag = null;
                    ContextMenuStrip?.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class ScaledPictureBox : PictureBox
        {
            private float _scale = 1.0f;
            private Timer settle;

            internal void WheelFrame()
            {
                if (settle == null)
                {
                    settle = new Timer { Interval = 95 };
                    settle.Tick += (s, e) => { settle.Stop(); Invalidate(); };
                }
                settle.Stop();
                settle.Start();
            }

            internal bool Zooming => settle?.Enabled == true;
            internal void EndWheel() => settle?.Stop();

            internal ScaledPictureBox()
            {
                SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            }

            protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
            {
                if (Image != null)
                {
                    width = Math.Max(1, (int)Math.Round(Image.Width * _scale));
                    height = Math.Max(1, (int)Math.Round(Image.Height * _scale));
                }
                base.SetBoundsCore(x, y, width, height, specified);
            }

            public float ScaleFactor => _scale;

            public void SetScale(float scale)
            {
                _scale = Math.Max(0.01f, scale);
                UpdateScaledSize();
                Invalidate();
            }

            public void UpdateScaledSize()
            {
                if (Image == null) return;
                Size = new Size(
                    Math.Max(1, (int)Math.Round(Image.Width * _scale)),
                    Math.Max(1, (int)Math.Round(Image.Height * _scale)));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { settle?.Dispose(); settle = null; var image = Image; Image = null; image?.Dispose(); }
                base.Dispose(disposing);
            }

            protected override void OnPaint(PaintEventArgs pe)
            {
                if (Image == null) { base.OnPaint(pe); return; }
                DrawScreenshotImage(pe.Graphics, Image, ClientRectangle, Zooming);
                DrawScreenshotBorder(pe.Graphics, Width, Height);
            }
        }

        private static void DrawScreenshotImage(Graphics graphics, Image image, Rectangle bounds, bool moving = false)
        {
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.InterpolationMode = moving || (bounds.Width >= image.Width && bounds.Height >= image.Height)
                ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            if (bounds.Size == image.Size || moving)
            {
                graphics.DrawImage(image, bounds, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                return;
            }
            using (var attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(image, bounds, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        /// <summary>
        /// 双层 1px 边框（对应 WPF PinWindow：外 #9A26303E + 内 #6EFFFFFF）。
        /// </summary>
        private static void DrawScreenshotBorder(Graphics g, int w, int h)
        {
            if (w < 4 || h < 4) return;
            using (var outer = new Pen(OuterBorderColor, 1f))
            using (var inner = new Pen(InnerBorderColor, 1f))
            {
                g.DrawRectangle(outer, 0, 0, w - 1, h - 1);
                g.DrawRectangle(inner, 1, 1, w - 3, h - 3);
            }
        }

        public static Form CaptureInteractive(string path, bool flag)
        {
            if (System.Threading.Interlocked.Exchange(ref captureInProgress, 1) != 0) return null;
            try
            {
                using (var overlay = new ScreenOverlay()) return RunCaptureSession(overlay, path, flag);
            }
            finally { System.Threading.Interlocked.Exchange(ref captureInProgress, 0); }
        }

        private static Form RunCaptureSession(ScreenOverlay overlay, string path, bool incognito)
        {
            Form viewer = null;
            bool completed = false;
            bool closingOverlay = false;

            void CloseOverlayNoPin()
            {
                if (closingOverlay) return;
                closingOverlay = true;
                overlay.ActionRequested = null;
                overlay.EditorCommand = null;
                if (viewer != null && !viewer.IsDisposed)
                {
                    var st = viewer.Tag as ScreenshotState;
                    if (st != null)
                    {
                        st.SuppressHistory = true;
                        st.InlineToolbar = null;
                    }
                    viewer.Owner = null;
                    viewer.Close();
                    viewer.Dispose();
                    viewer = null;
                }
                overlay.FinishCapture(false);
            }

            overlay.ActionRequested = action =>
            {
                if (completed || closingOverlay || overlay.IsDisposed || overlay.Disposing) return;
                if (action == "close" && viewer == null) { overlay.FinishCapture(false); return; }
                if (overlay.SelectedAreaLocal.Width <= 0 || overlay.SelectedAreaLocal.Height <= 0) return;
                try
                {
                    if (viewer == null)
                    {
                        var area = overlay.SelectedArea;
                        viewer = CreateScreenshotForm(CropFromSnapshot(overlay.ScreenSnapshot, overlay.SelectedAreaLocal), area);
                        var state = (ScreenshotState)viewer.Tag;
                        state.ImagePath = path;
                        state.Incognito = incognito;
                        state.AutoMenu = false; // Pin 窗默认不主动弹工具栏
                        state.InlineToolbar = overlay.SelectionTools;
                        state.FinishOverlayWithoutPin = CloseOverlayNoPin;
                        state.CompleteCapture = () =>
                        {
                            if (completed) return;
                            completed = true;
                            viewer.Owner = null;
                            overlay.ActionRequested = null;
                            state.InlineToolbar = null;
                            state.CompleteCapture = null;
                            state.FinishOverlayWithoutPin = null;
                            overlay.EditorCommand = null;
                            StartScreenshotHistory(viewer);
                            var region = viewer.Region;
                            viewer.Region = null;
                            region?.Dispose();
                            overlay.FinishCapture(true);
                        };
                        viewer.FormClosed += (s, e) =>
                        {
                            if (!completed && !closingOverlay && !overlay.IsDisposed)
                            {
                                closingOverlay = true;
                                overlay.FinishCapture(false);
                            }
                        };
                        overlay.EditorCommand = keys => HandleCaptureKey(viewer, keys);
                        viewer.Location = area.Location;
                        overlay.IsEditingSelection = true;
                        viewer.Owner = overlay;
                        viewer.Show();
                        var toolbarRect = viewer.RectangleToClient(overlay.RectangleToScreen(overlay.SelectionTools.Bounds));
                        if (viewer.ClientRectangle.IntersectsWith(toolbarRect))
                        {
                            var region = new Region(viewer.ClientRectangle);
                            region.Exclude(toolbarRect);
                            viewer.Region = region;
                        }
                    }

                    var current = (ScreenshotState)viewer.Tag;
                    if (action == "toolbar")
                    {
                        current.CompleteCapture?.Invoke();
                        ShowScreenshotToolbar(viewer);
                    }
                    else
                    {
                        RunScreenshotAction(viewer, action);
                    }
                }
                catch (Exception e)
                {
                    Program.LogError(e);
                    if (!overlay.IsDisposed && !overlay.Disposing)
                        ThemedDialog.ShowInfo("截图操作未完成", e.Message, overlay);
                }
            };

            overlay.FormClosing += (s, e) =>
            {
                if (!completed && !closingOverlay && viewer != null && !viewer.IsDisposed)
                {
                    closingOverlay = true;
                    viewer.Close();
                    if (!viewer.IsDisposed) { e.Cancel = true; closingOverlay = false; }
                }
            };

            try
            {
                var result = overlay.ShowDialog();
                return result == DialogResult.OK && viewer != null && !viewer.IsDisposed ? viewer : null;
            }
            finally { overlay.ActionRequested = null; overlay.EditorCommand = null; }
        }

        private static Bitmap CropFromSnapshot(Bitmap fullscreenSnapshot, Rectangle localArea)
        {
            Rectangle bounds = new Rectangle(0, 0, fullscreenSnapshot.Width, fullscreenSnapshot.Height);
            Rectangle crop = Rectangle.Intersect(localArea, bounds);
            if (crop.Width <= 0 || crop.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(localArea), "截图区域不在屏幕快照内。");
            return fullscreenSnapshot.Clone(crop, PixelFormat.Format32bppArgb);
        }

        private static Form CreateScreenshotForm(Bitmap screenshot, Rectangle area)
        {
            var form = BuildBaseForm(area);
            var screen = Screen.FromRectangle(area);
            form.Location = new Point(
                area.X - screen.Bounds.X + screen.Bounds.Left,
                area.Y - screen.Bounds.Y + screen.Bounds.Top
            );
            var contextMenu = BuildContextMenu(form);
            var pb = BuildPictureBox(screenshot, contextMenu);
            form.Controls.Add(pb);
            form.ContextMenuStrip = contextMenu;

            var state = new ScreenshotState(screenshot.Size);
            state.BaseImage = (Bitmap)screenshot.Clone();
            form.Tag = state;
            ApplyScale(form, pb, state);
            ClampToScreen(form);

            BindEvents(form, pb);
            form.Activated += (s, e) => SelectViewer(form);
            pb.GotFocus += (s, e) => SelectViewer(form);
            form.Shown += (s, e) => { if (state.InlineToolbar == null) StartScreenshotHistory(form); SyncPinEar(form, state); };
            form.FormClosing += (s, e) =>
            {
                if (state.InlineToolbar != null) { state.CleanupAnnotation?.Invoke(); return; }
                state.FinishAnnotation?.Invoke();
                state.Ear?.HideTemporarily();
                if (!RememberScreenshot(form))
                {
                    e.Cancel = !ThemedDialog.Confirm(form, "贴图尚未保存",
                        "贴图记录暂时无法保存。仍要关闭吗？关闭后无法唤回尚未保存的图片或修改。",
                        confirmLabel: "仍要关闭", destructive: true);
                }
            };
            form.LocationChanged += (s, e) =>
            {
                if (state.ApplyingScale) return;
                if (state.IsColorPicking) EndColorPick(form);
                if (state.Toolbar?.Visible == true) state.Toolbar.Follow(form);
                SyncPinEar(form, state);
            };
            form.SizeChanged += (s, e) => SyncPinEar(form, state);
            form.VisibleChanged += (s, e) => SyncPinEar(form, state);
            return form;
        }

        private static Form BuildBaseForm(Rectangle area)
        {
            return new ScreenshotForm
            {
                AutoScaleMode = AutoScaleMode.None,
                FormBorderStyle = FormBorderStyle.None,
                TopMost = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = area.Location,
                ClientSize = new Size(area.Width, area.Height),
                Padding = Padding.Empty,
                KeyPreview = true
            };
        }

        private static ContextMenuStrip BuildContextMenu(Form hostForm)
        {
            var menu = new ThemedMenu();
            var mnuToolbar = new ThemedMenuEntry("工具栏");
            mnuToolbar.Click += (s, e) => ShowScreenshotToolbar(hostForm);

            var mnuInsert = new ThemedMenuEntry("插入便签") { IconId = "notes" };
            mnuInsert.Click += (s, e) =>
            {
                var image = GetCurrentImage(hostForm);
                if (image == null) return;
                InsertIntoLatestNote(image);
                hostForm.Close();
            };

            var mnuCopy = new ThemedMenuEntry("复制") { IconId = "copy" };
            mnuCopy.Click += (s, e) => { try { Clipboard.SetImage(GetCurrentImage(hostForm)); } catch { } };

            var mnuSave = new ThemedMenuEntry("保存图片") { IconId = "save" };
            mnuSave.Click += (s, e) => SaveWithDialog(GetCurrentImage(hostForm));

            var mnuOcr = new ThemedMenuEntry("文字识别") { IconId = "ocr" };
            mnuOcr.Click += (s, e) => { using (var snap = LocalOcr.Snapshot(GetCurrentImage(hostForm))) ScanOCR(snap); };

            var mnuResetSize = new ThemedMenuEntry("重置大小");
            mnuResetSize.Click += (s, e) => ResetZoom(hostForm);

            var mnuResetOpacity = new ThemedMenuEntry("重置透明度");
            mnuResetOpacity.Click += (s, e) => ResetPinOpacity(hostForm);

            var mnuClickThrough = new ThemedMenuEntry("鼠标穿透");
            mnuClickThrough.Click += (s, e) => TogglePinClickThrough(hostForm);

            var mnuPrev = new ThemedMenuEntry("上一张贴图") { ShortcutKeyDisplayString = "←" };
            mnuPrev.Click += (s, e) => NavigateWindow(hostForm, 1);

            var mnuNext = new ThemedMenuEntry("下一张贴图") { ShortcutKeyDisplayString = "→" };
            mnuNext.Click += (s, e) => NavigateWindow(hostForm, -1);

            var mnuClose = new ThemedMenuEntry("关闭贴图");
            mnuClose.Click += (s, e) => hostForm.Close();

            var mnuDestroy = new ThemedMenuEntry("销毁贴图") { IconId = "trash", Danger = true };
            mnuDestroy.Click += (s, e) => DestroyScreenshot(hostForm);

            var sep1 = new ToolStripSeparator();
            var sep2 = new ToolStripSeparator();
            var sep3 = new ToolStripSeparator();
            var sep4 = new ToolStripSeparator();

            menu.Items.AddRange(new ToolStripItem[]
            {
                mnuToolbar, sep1, mnuInsert, mnuCopy, mnuSave, mnuOcr,
                sep2, mnuResetSize, mnuResetOpacity, mnuClickThrough,
                sep3, mnuPrev, mnuNext,
                sep4, mnuClose, mnuDestroy
            });

            menu.Opening += (s, e) =>
            {
                var pb = GetPictureBox(hostForm);
                var state = hostForm.Tag as ScreenshotState;
                if (pb?.ContextMenuStrip == null || state == null || state.IsColorPicking || state.SuppressPickerMenu)
                {
                    if (state != null) state.SuppressPickerMenu = false;
                    e.Cancel = true;
                    return;
                }

                bool previewOnly = state.SuppressHistory;
                mnuToolbar.Visible = sep1.Visible = mnuInsert.Visible = !previewOnly;
                mnuClickThrough.Visible = sep3.Visible = mnuPrev.Visible = mnuNext.Visible = mnuDestroy.Visible = !previewOnly;
                mnuClose.Text = previewOnly ? "关闭" : "关闭贴图";

                mnuResetOpacity.Enabled = state.PinOpacity < 100;
                mnuClickThrough.Checked = state.IsClickThrough;

                if (!previewOnly)
                {
                    var entries = ScreenshotArchive.List(state.Incognito);
                    int index = Array.IndexOf(entries, state.HistoryId);
                    mnuPrev.Enabled = index >= 0 && index < entries.Length - 1;
                    mnuNext.Enabled = index > 0;
                }
            };
            return menu;
        }

        private static void SyncPinEar(Form form, ScreenshotState state)
        {
            if (form == null || form.IsDisposed || state == null) return;
            bool needed = form.Visible && state.InlineToolbar == null && (state.PinOpacity < 100 || state.IsClickThrough);
            if (!needed)
            {
                state.Ear?.HideTemporarily();
                return;
            }
            if (state.Ear == null || state.Ear.IsDisposed)
                state.Ear = new ClickThroughEarForm(() => TogglePinClickThrough(form), ClickThroughEarForm.PinRightInset);
            string shortcut = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
            state.Ear.ApplyNoteTheme(NoteTheme.Current());
            state.Ear.UpdateState(state.IsClickThrough, shortcut);
            state.Ear.Follow(form, form.Bounds);
        }

        internal static bool SetPinClickThrough(Form form, bool enabled)
        {
            if (form == null || form.IsDisposed || !(form.Tag is ScreenshotState state)) return false;
            if (state.InlineToolbar != null) return false;
            if (!WindowClickThrough.Set(form, enabled)) return false;
            state.IsClickThrough = enabled;
            if (enabled)
            {
                state.Toolbar?.Hide();
                EndColorPick(form);
            }
            SyncPinEar(form, state);
            return true;
        }

        private static void TogglePinClickThrough(Form form)
        {
            if (form == null || form.IsDisposed || !(form.Tag is ScreenshotState state)) return;
            bool target = !state.IsClickThrough;
            if (SetPinClickThrough(form, target))
            {
                if (target)
                {
                    string shortcut = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
                    string hint = string.IsNullOrEmpty(shortcut)
                        ? "贴图已开启鼠标穿透，点击右上角小羊恢复"
                        : $"贴图已开启鼠标穿透，点击右上角小羊或按 {shortcut} 恢复";
                    FloatingNotice.ShowNotice(hint, form);
                }
                else
                {
                    FloatingNotice.ShowNotice("已恢复鼠标交互", form);
                }
            }
        }

        internal static bool ClearAllClickThrough()
        {
            bool any = false;
            foreach (var form in Application.OpenForms.OfType<ScreenshotForm>().ToArray())
            {
                if (!form.IsDisposed && form.Tag is ScreenshotState st && st.IsClickThrough)
                {
                    if (SetPinClickThrough(form, false)) any = true;
                }
            }
            return any;
        }

        internal static bool TryEnableClickThrough(Form active)
        {
            if (active is ScreenshotForm && active.Tag is ScreenshotState st && st.InlineToolbar == null)
            {
                if (SetPinClickThrough(active, true))
                {
                    string shortcut = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
                    string hint = string.IsNullOrEmpty(shortcut)
                        ? "贴图已开启鼠标穿透，点击右上角小羊恢复"
                        : $"贴图已开启鼠标穿透，点击右上角小羊或按 {shortcut} 恢复";
                    FloatingNotice.ShowNotice(hint, active);
                    return true;
                }
            }
            return false;
        }

        private static void ResetPinOpacity(Form form)
        {
            if (!(form.Tag is ScreenshotState state) || form.IsDisposed) return;
            state.PinOpacity = 100;
            form.Opacity = 1.0;
            SyncPinEar(form, state);
        }

        internal static note InsertIntoLatestNote(Image image)
        {
            var destination = Application.OpenForms.OfType<note>()
                .Where(n => !n.IsDisposed && n.Visible)
                .OrderByDescending(n => n.OpenedOrder)
                .FirstOrDefault() ?? Program.AppContext.AddNewForm();
            destination.ShowNoteWindow(true);
            destination.AppendImage(image);
            return destination;
        }

        private static Bitmap GetCurrentImage(Form hostForm) => GetPictureBox(hostForm)?.Image as Bitmap;
        private static ScaledPictureBox GetPictureBox(Form form) => form.Controls.OfType<ScaledPictureBox>().FirstOrDefault();

        private static void UndoCommittedAnnotation(Form hostForm)
        {
            var pb = GetPictureBox(hostForm);
            var state = hostForm.Tag as ScreenshotState;
            if (pb == null || state == null || state.CommittedAnnotations.Count == 0 || state.BaseImage == null) return;

            int last = state.CommittedAnnotations.Count - 1;
            state.CommittedAnnotations[last].Dispose();
            state.CommittedAnnotations.RemoveAt(last);

            var rebuilt = new Bitmap(state.BaseImage);
            using (var canvas = Graphics.FromImage(rebuilt))
                foreach (var a in state.CommittedAnnotations) a.Draw(canvas);
            var oldImg = pb.Image;
            pb.Image = rebuilt;
            oldImg?.Dispose();
            state.HistoryDirty = true;
            pb.Invalidate();

            var toolsPanel = state.InlineToolbar ?? state.Toolbar?.Tools;
            if (toolsPanel != null && !toolsPanel.IsDisposed)
                toolsPanel.Buttons["undo"].Enabled = state.CanUndo;
        }

        private static void AnnotateImages(Bitmap screenshot, Form hostForm)
        {
            var pb = GetPictureBox(hostForm);
            var state = hostForm.Tag as ScreenshotState;
            if (pb == null || state == null || state.IsAnnotating || screenshot == null) return;

            if (state.BaseImage == null) state.BaseImage = (Bitmap)screenshot.Clone();

            float originalScale = state.Scale;
            Point originalFormLocation = hostForm.Location;
            EndColorPick(hostForm);
            state.IsAnnotating = true;
            pb.Cursor = Cursors.Default;

            var annotations = new List<Annotation>(state.CommittedAnnotations);
            state.CommittedAnnotations.Clear();
            int sessionStartCount = annotations.Count;

            var currentMode = AnnotationMode.None;
            Point? rectStart = null;
            Rectangle currentRect = Rectangle.Empty;
            var stroke = new List<Point>();
            TransparentInputBox activeInputBox = null;

            float S = UiDpi.FactorFor(hostForm.Handle);
            var toolbarWindow = state.Toolbar;
            if (state.InlineToolbar == null && (toolbarWindow == null || toolbarWindow.IsDisposed))
            {
                toolbarWindow = new ScreenshotToolbarForm(action => RunScreenshotAction(hostForm, action));
                state.Toolbar = toolbarWindow;
            }
            var toolsPanel = state.InlineToolbar ?? toolbarWindow.Tools;
            var tools = toolsPanel.Buttons;
            var drawTools = new[] { tools["rect"], tools["arrow"], tools["pen"], tools["text"], tools["mosaic"] };
            var modes = new[] { AnnotationMode.Rectangle, AnnotationMode.Arrow, AnnotationMode.Pen, AnnotationMode.Text, AnnotationMode.Mosaic };
            toolsPanel.SetHint("check", "保存标注、复制并贴图");

            if (state.Palette == null || state.Palette.IsDisposed)
                state.Palette = new CaptureAnnotationPalette();

            var originalMenu = pb.ContextMenuStrip;
            pb.ContextMenuStrip = null;

            var workingArea = Screen.FromControl(hostForm).WorkingArea;
            if (state.InlineToolbar == null) toolsPanel.Arrange(S, workingArea.Width - 8);
            int stripHeight = toolsPanel.Height + (int)(8 * S);
            state.Scale = state.InlineToolbar != null ? originalScale : Math.Max(0.01f, Math.Min(originalScale, Math.Min((workingArea.Width - 16f) / state.BaseImage.Width,
                (workingArea.Height - stripHeight - 16f) / state.BaseImage.Height)));
            pb.SetScale(state.Scale);
            float annotationScale = pb.ScaleFactor;

            Color originalBackColor = hostForm.BackColor;
            hostForm.SuspendLayout();
            hostForm.BackColor = Color.White;
            pb.Location = Point.Empty;
            hostForm.ClientSize = new Size(pb.Width, pb.Height);
            hostForm.ResumeLayout();
            pb.Invalidate();
            if (state.InlineToolbar == null) ClampToScreen(hostForm);

            var annotationLayer = new PictureBox
            {
                Size = pb.Size,
                Location = pb.Location,
                BackColor = Color.Transparent,
                Dock = DockStyle.None
            };

            CaptureAnnotationTool ToPaletteTool(AnnotationMode m)
            {
                switch (m)
                {
                    case AnnotationMode.Rectangle: return CaptureAnnotationTool.Rect;
                    case AnnotationMode.Arrow: return CaptureAnnotationTool.Arrow;
                    case AnnotationMode.Pen: return CaptureAnnotationTool.Pen;
                    case AnnotationMode.Text: return CaptureAnnotationTool.Text;
                    case AnnotationMode.Mosaic: return CaptureAnnotationTool.Mosaic;
                    default: return CaptureAnnotationTool.None;
                }
            }

            void SyncActiveTextStyles()
            {
                if (activeInputBox == null || activeInputBox.IsDisposed) return;
                activeInputBox.TextColor = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Text);
                activeInputBox.FontSizeDip = CaptureAnnotationPalette.CurrentTextSize();
            }
            Action paletteChanged = SyncActiveTextStyles;
            state.Palette.Changed += paletteChanged;

            Action<int, AnnotationMode> PickTool = (idx, mode) =>
            {
                if (activeInputBox != null) SaveAnnotation(activeInputBox);
                rectStart = null;
                currentRect = Rectangle.Empty;
                stroke.Clear();
                annotationLayer.Capture = false;
                currentMode = mode;
                annotationLayer.Cursor = mode == AnnotationMode.Text ? Cursors.IBeam : Cursors.Cross;
                annotationLayer.Invalidate();
                for (int i = 0; i < drawTools.Length; i++) drawTools[i].Selected = i == idx;
                pb.ContextMenuStrip = null;
                Control anchor = (Control)state.InlineToolbar ?? toolbarWindow;
                state.Palette?.ShowForTool(hostForm, anchor, ToPaletteTool(mode));
            };

            Action undoLast = () =>
            {
                if (rectStart.HasValue)
                {
                    rectStart = null;
                    currentRect = Rectangle.Empty;
                    annotationLayer.Capture = false;
                    stroke.Clear();
                    annotationLayer.Invalidate();
                    return;
                }
                if (activeInputBox != null)
                {
                    var input = activeInputBox;
                    activeInputBox = null;
                    input.Dispose();
                    return;
                }
                if (annotations.Count == 0) return;
                annotations[annotations.Count - 1].Dispose();
                annotations.RemoveAt(annotations.Count - 1);
                tools["undo"].Enabled = annotations.Count > 0;
                annotationLayer.Invalidate();
            };

            state.SelectAnnotationTool = id =>
            {
                if (id == "undo") { undoLast(); return; }
                int index = Array.FindIndex(drawTools, button => button.IconId == id);
                if (index >= 0) PickTool(index, modes[index]);
            };
            tools["undo"].Enabled = true;

            KeyEventHandler annotationKeys = null;
            bool cleaned = false;
            Action cleanup = () =>
            {
                if (cleaned) return;
                cleaned = true;
                hostForm.KeyDown -= annotationKeys;
                if (state.Palette != null)
                {
                    state.Palette.Changed -= paletteChanged;
                    state.Palette.Hide();
                }
                var input = activeInputBox;
                activeInputBox = null;
                input?.Dispose();
                annotationLayer.Dispose();
                foreach (var button in drawTools) button.Selected = false;
                tools["undo"].Enabled = state.CanUndo;
                toolsPanel.SetHint("check", "复制并贴图");
                stroke.Clear();
                state.CleanupAnnotation = null;
                state.FinishAnnotation = null;
                state.SelectAnnotationTool = null;
                state.IsAnnotating = false;
            };

            state.CleanupAnnotation = () =>
            {
                foreach (var a in annotations) a.Dispose();
                annotations.Clear();
                cleanup();
            };

            Action finishAnnotation = () =>
            {
                if (cleaned) return;
                if (activeInputBox != null)
                {
                    SaveAnnotation(activeInputBox);
                    activeInputBox = null;
                }

                bool countChanged = annotations.Count != sessionStartCount || annotations.Count > 0;
                state.CommittedAnnotations.Clear();
                state.CommittedAnnotations.AddRange(annotations);
                annotations.Clear();

                if (countChanged && state.BaseImage != null)
                {
                    var result = new Bitmap(state.BaseImage);
                    try
                    {
                        using (var canvas = Graphics.FromImage(result))
                            foreach (var action in state.CommittedAnnotations) action.Draw(canvas);
                    }
                    catch { result.Dispose(); throw; }
                    var prevImg = pb.Image;
                    pb.Image = result;
                    prevImg?.Dispose();
                    state.HistoryDirty = true;
                }
                pb.Invalidate();
                cleanup();
                hostForm.BackColor = originalBackColor;

                state.Scale = originalScale;
                if (pb.ScaleFactor != originalScale) ApplyScale(hostForm, pb, state);
                if (hostForm.Location != originalFormLocation) hostForm.Location = originalFormLocation;

                pb.ContextMenuStrip = originalMenu;
                if (state.InlineToolbar == null) ClampToScreen(hostForm);
                ShowScreenshotToolbar(hostForm);
            };

            state.FinishAnnotation = finishAnnotation;
            if (toolbarWindow != null)
            {
                toolbarWindow.Follow(hostForm);
                if (!toolbarWindow.Visible) toolbarWindow.Show(hostForm);
            }

            annotationKeys = (s, e) =>
            {
                if (!state.IsAnnotating) return;
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    finishAnnotation();
                    return;
                }
                if (e.Control && e.KeyCode == Keys.Z)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    undoLast();
                }
            };
            hostForm.KeyDown += annotationKeys;

            annotationLayer.Paint += (s, e) =>
            {
                var baseImage = state.BaseImage;
                if (baseImage == null) return;
                e.Graphics.DrawImage(baseImage, annotationLayer.ClientRectangle);
                var savedTransform = e.Graphics.Save();
                e.Graphics.ScaleTransform(annotationScale, annotationScale);
                foreach (var action in annotations) action.Draw(e.Graphics);

                if (currentMode == AnnotationMode.Rectangle && currentRect != Rectangle.Empty)
                {
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Rect);
                    float w = CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Rect) * S / annotationScale;
                    if (CaptureAnnotationPalette.CurrentRectFilled())
                    {
                        using (var br = new SolidBrush(col)) e.Graphics.FillRectangle(br, currentRect);
                    }
                    else
                    {
                        using (var p = new Pen(col, w) { LineJoin = LineJoin.Miter }) e.Graphics.DrawRectangle(p, currentRect);
                    }
                }
                else if (currentMode == AnnotationMode.Arrow && currentRect != Rectangle.Empty)
                {
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Arrow);
                    float w = CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Arrow);
                    DrawArrow(e.Graphics, currentRect.Location, new Point(currentRect.Right, currentRect.Bottom), (w / 2.5f) * S / annotationScale, col);
                }
                else if (currentMode == AnnotationMode.Pen && stroke.Count > 0)
                {
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Pen);
                    float w = CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Pen) * S / annotationScale;
                    DrawStroke(e.Graphics, stroke.ToArray(), col, w);
                }
                else if (currentMode == AnnotationMode.Mosaic && currentRect.Width > 5 && currentRect.Height > 5)
                {
                    using (var fill = new SolidBrush(MosaicPreviewFill))
                    using (var border = new Pen(MosaicPreviewBorder, Math.Max(1.2f, 1.5f * S / annotationScale)))
                    {
                        e.Graphics.FillRectangle(fill, currentRect);
                        e.Graphics.DrawRectangle(border, currentRect);
                    }
                }
                e.Graphics.Restore(savedTransform);
                DrawScreenshotBorder(e.Graphics, annotationLayer.Width, annotationLayer.Height);
            };

            annotationLayer.MouseDown += (s, e) =>
            {
                if (activeInputBox != null && (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left))
                {
                    SaveAnnotation(activeInputBox);
                    if (e.Button == MouseButtons.Right) return;
                }
                if (e.Button != MouseButtons.Left) return;
                if (currentMode != AnnotationMode.None && currentMode != AnnotationMode.Text)
                {
                    rectStart = ToImagePoint(e.Location);
                    if (currentMode == AnnotationMode.Pen)
                    {
                        stroke.Clear();
                        stroke.Add(rectStart.Value);
                    }
                }
                else if (currentMode == AnnotationMode.Text)
                {
                    int x = Math.Max(0, e.X - 10);
                    int y = Math.Max(0, e.Y - 10);
                    var input = new TransparentInputBox
                    {
                        Location = new Point(x, y),
                        TextColor = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Text),
                        FontSizeDip = CaptureAnnotationPalette.CurrentTextSize(),
                        MaxBoxWidth = Math.Max(80, annotationLayer.Width - x - 8)
                    };
                    activeInputBox = input;
                    input.FontSizeChanged += sz =>
                    {
                        CaptureAnnotationPalette.SetTextSize((int)Math.Round(sz));
                        if (state.Palette != null && state.Palette.Visible) state.Palette.Invalidate();
                    };
                    input.ConfirmRequested += () => SaveAnnotation(input);
                    input.CancelRequested += () =>
                    {
                        if (ReferenceEquals(activeInputBox, input)) activeInputBox = null;
                        if (!annotationLayer.IsDisposed) annotationLayer.Controls.Remove(input);
                        input.Dispose();
                    };
                    input.LostFocus += (_, __) =>
                    {
                        if (ReferenceEquals(activeInputBox, input) && !string.IsNullOrEmpty(input.GetText()))
                            SaveAnnotation(input);
                    };
                    annotationLayer.Controls.Add(input);
                    hostForm.Activate();
                    if (!input.IsDisposed) input.Focus();
                }
                if (rectStart.HasValue) annotationLayer.Capture = true;
            };

            Point ToImagePoint(Point point) => new Point(
                Math.Max(0, Math.Min(state.BaseImage.Width, (int)Math.Round(point.X / annotationScale))),
                Math.Max(0, Math.Min(state.BaseImage.Height, (int)Math.Round(point.Y / annotationScale))));

            void UpdateDrag(Point point)
            {
                if (!rectStart.HasValue) return;
                var start = rectStart.Value;
                if (currentMode == AnnotationMode.Pen && stroke.Count > 0 && stroke[stroke.Count - 1] != point)
                    stroke.Add(point);
                currentRect = currentMode == AnnotationMode.Arrow
                    ? new Rectangle(start.X, start.Y, point.X - start.X, point.Y - start.Y)
                    : Rectangle.FromLTRB(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y), Math.Max(start.X, point.X), Math.Max(start.Y, point.Y));
                annotationLayer.Invalidate();
            }

            annotationLayer.MouseMove += (s, e) => { if (e.Button == MouseButtons.Left) UpdateDrag(ToImagePoint(e.Location)); };

            annotationLayer.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Left || !rectStart.HasValue) return;
                var end = ToImagePoint(e.Location);
                UpdateDrag(end);
                var start = rectStart.Value;
                var finalRect = currentRect;
                rectStart = null;
                annotationLayer.Capture = false;

                if (currentMode == AnnotationMode.Rectangle && finalRect.Width > 2 && finalRect.Height > 2)
                {
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Rect);
                    float w = CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Rect) * S / annotationScale;
                    bool filled = CaptureAnnotationPalette.CurrentRectFilled();
                    annotations.Add(new Annotation(g =>
                    {
                        if (filled) { using (var br = new SolidBrush(col)) g.FillRectangle(br, finalRect); }
                        else { using (var pen = new Pen(col, w) { LineJoin = LineJoin.Miter }) g.DrawRectangle(pen, finalRect); }
                    }));
                }
                else if (currentMode == AnnotationMode.Arrow && (Math.Abs(end.X - start.X) > 2 || Math.Abs(end.Y - start.Y) > 2))
                {
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Arrow);
                    float wScale = (CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Arrow) / 2.5f) * S / annotationScale;
                    annotations.Add(new Annotation(g => DrawArrow(g, start, end, wScale, col)));
                }
                else if (currentMode == AnnotationMode.Pen && stroke.Count > 0)
                {
                    var points = stroke.ToArray();
                    Color col = CaptureAnnotationPalette.CurrentColor(CaptureAnnotationTool.Pen);
                    float w = CaptureAnnotationPalette.CurrentWidth(CaptureAnnotationTool.Pen) * S / annotationScale;
                    annotations.Add(new Annotation(g => DrawStroke(g, points, col, w)));
                }
                else if (currentMode == AnnotationMode.Mosaic && finalRect.Width > 5 && finalRect.Height > 5)
                {
                    var patch = state.BaseImage.Clone(finalRect, PixelFormat.Format32bppArgb);
                    try
                    {
                        using (var canvas = Graphics.FromImage(patch))
                        {
                            canvas.TranslateTransform(-finalRect.Left, -finalRect.Top);
                            foreach (var action in annotations) action.Draw(canvas);
                        }
                        ApplyMosaicEffect(patch, 12);
                        annotations.Add(new Annotation(g => g.DrawImage(patch, finalRect, new Rectangle(Point.Empty, patch.Size), GraphicsUnit.Pixel), patch));
                    }
                    catch { patch.Dispose(); throw; }
                }

                tools["undo"].Enabled = annotations.Count > 0;
                currentRect = Rectangle.Empty;
                stroke.Clear();
                annotationLayer.Invalidate();
            };

            annotationLayer.MouseCaptureChanged += (s, e) =>
            {
                if (!rectStart.HasValue || annotationLayer.Capture || annotationLayer.IsDisposed) return;
                rectStart = null;
                stroke.Clear();
                currentRect = Rectangle.Empty;
                annotationLayer.Invalidate();
            };

            void SaveAnnotation(TransparentInputBox inputBox)
            {
                if (inputBox == null || inputBox.IsDisposed) return;
                if (ReferenceEquals(activeInputBox, inputBox)) activeInputBox = null;
                var text = inputBox.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    var pos = inputBox.Location;
                    var font = inputBox.CreateActiveFont((inputBox.IsHandleCreated ? inputBox.DeviceDpi / 96f : S) * inputBox._scale / annotationScale);
                    var bounds = new RectangleF((pos.X + 4f) / annotationScale, (pos.Y + 2f) / annotationScale,
                        Math.Max(20f, inputBox.Width / annotationScale), Math.Max(16f, inputBox.Height / annotationScale));
                    var color = inputBox.ForeColor;
                    annotations.Add(new Annotation(g => TransparentInputBox.DrawWrappedText(g, text, font, color, bounds), font));
                    tools["undo"].Enabled = annotations.Count > 0;
                    annotationLayer.Invalidate();
                }
                if (!annotationLayer.IsDisposed) annotationLayer.Controls.Remove(inputBox);
                inputBox.Dispose();
            }

            hostForm.Controls.Add(annotationLayer);
            annotationLayer.BringToFront();
            annotationLayer.Invalidate();
        }

        private static void DrawStroke(Graphics g, Point[] points, Color color, float width)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (points.Length == 1)
            {
                using (var brush = new SolidBrush(color))
                    g.FillEllipse(brush, points[0].X - width / 2f, points[0].Y - width / 2f, width, width);
            }
            else if (points.Length == 2)
            {
                using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLine(pen, points[0], points[1]);
            }
            else
            {
                using (var path = new GraphicsPath())
                using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    PointF prevMid = points[0];
                    path.StartFigure();
                    for (int i = 1; i < points.Length - 1; i++)
                    {
                        var mid = new PointF((points[i].X + points[i + 1].X) / 2f, (points[i].Y + points[i + 1].Y) / 2f);
                        var c1 = new PointF(prevMid.X + (points[i].X - prevMid.X) * (2f / 3f), prevMid.Y + (points[i].Y - prevMid.Y) * (2f / 3f));
                        var c2 = new PointF(mid.X + (points[i].X - mid.X) * (2f / 3f), mid.Y + (points[i].Y - mid.Y) * (2f / 3f));
                        path.AddBezier(prevMid, c1, c2, mid);
                        prevMid = mid;
                    }
                    path.AddLine(prevMid, points[points.Length - 1]);
                    g.DrawPath(pen, path);
                }
            }
            g.SmoothingMode = old;
        }

        private static void DrawArrow(Graphics g, Point start, Point end, float s, Color color)
        {
            float dx = end.X - start.X, dy = end.Y - start.Y;
            float length = (float)Math.Sqrt(dx * dx + dy * dy);
            if (length < 1) return;
            float width = Math.Min(length / 8f, 2f * s * Math.Min(4f, 1.5f + length / (160f * Math.Max(0.4f, s))));
            float neck = length - 3.5f * width;
            float tail = Math.Min(.6f * s, width * .06f);
            var save = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(start.X, start.Y);
            g.RotateTransform((float)(Math.Atan2(dy, dx) * 180 / Math.PI));
            using (var brush = new SolidBrush(color))
                g.FillPolygon(brush, new[] {
                    new PointF(0, -tail), new PointF(neck, -width / 2), new PointF(neck, -1.5f * width),
                    new PointF(length, 0), new PointF(neck, 1.5f * width), new PointF(neck, width / 2), new PointF(0, tail) });
            g.Restore(save);
        }

        enum AnnotationMode { None, Rectangle, Text, Arrow, Pen, Mosaic }

        private static ScaledPictureBox BuildPictureBox(Bitmap screenshot, ContextMenuStrip menu)
        {
            var pb = new ScaledPictureBox
            {
                Image = screenshot,
                BackColor = Color.White,
                SizeMode = PictureBoxSizeMode.Normal,
                Location = Point.Empty,
                Margin = Padding.Empty,
                ContextMenuStrip = menu
            };
            pb.SetScale(1.0f);
            return pb;
        }

        private static void BindEvents(Form form, ScaledPictureBox pb)
        {
            var state = form.Tag as ScreenshotState;
            if (state == null) return;
            bool isSyncing = false;

            void SyncLayout()
            {
                if (isSyncing || form.IsDisposed || form.Disposing || pb.IsDisposed) return;
                isSyncing = true;
                try { ApplyScale(form, pb, state); ClampToScreen(form); }
                finally { isSyncing = false; }
            }

            pb.DoubleClick += (s, e) =>
            {
                if (state.IsAnnotating || state.IsColorPicking) return;
                if (state.CompleteCapture != null) { state.CompleteCapture(); ShowScreenshotToolbar(form); return; }
                var img = GetCurrentImage(form);
                if (state.Incognito) form.Close();
                else if (img != null) SaveAndClose(form, img);
            };

            pb.MouseDown += (s, e) =>
            {
                SelectViewer(form);
                state.SuppressPickerMenu = false;
                if (state.IsColorPicking)
                {
                    if (e.Button == MouseButtons.Left && e.Clicks == 1) ShowColorAt(form, pb, state, e.Location, true);
                    else if (e.Button == MouseButtons.Right) { EndColorPick(form); state.SuppressPickerMenu = true; }
                    return;
                }
                if (e.Button == MouseButtons.Left && e.Clicks == 1 && state.InlineToolbar == null)
                    StartFormDrag(form);
            };

            pb.MouseMove += (s, e) =>
            {
                if (state.IsColorPicking) ShowColorAt(form, pb, state, e.Location, false);
            };

            pb.MouseLeave += (s, e) =>
            {
                if (state.Lens != null && !state.Lens.Locked) state.Lens.Hide();
            };

            void HandleWheel(MouseEventArgs e)
            {
                if (e is HandledMouseEventArgs handled)
                {
                    if (handled.Handled) return;
                    handled.Handled = true;
                }
                if (e.Delta == 0) return;
                SelectViewer(form);
                if (state.IsAnnotating || state.InlineToolbar != null || state.IsColorPicking) return;

                // Ctrl+Wheel adjusts Pin opacity (20%-100% +/-5%) + shows/updates Sheep Ear
                if ((Control.ModifierKeys & Keys.Control) != 0)
                {
                    int step = e.Delta > 0 ? 5 : -5;
                    int nextOpacity = Math.Max(20, Math.Min(100, state.PinOpacity + step));
                    if (nextOpacity != state.PinOpacity)
                    {
                        state.PinOpacity = nextOpacity;
                        form.Opacity = nextOpacity / 100.0;
                        SyncPinEar(form, state);
                    }
                    return;
                }

                var cursor = pb.PointToScreen(e.Location);
                var work = Screen.FromPoint(cursor).WorkingArea;
                var source = pb.Image.Size;
                float fit = Math.Min((float)work.Width / source.Width, (float)work.Height / source.Height);
                float next = (float)(state.Scale * Math.Pow(1.1, e.Delta / 120d));
                float max = Math.Min(state.MaxScale, Math.Max(state.Scale, fit));
                next = Math.Min(max, Math.Max(Math.Min(state.MinScale, fit), next));
                if (Math.Abs(next - state.Scale) < .00001f) return;

                if (!state.ZoomPivot.HasValue || form.Bounds != state.LastZoomBounds ||
                    Math.Abs(cursor.X - state.ZoomPivot.Value.X) > 2 || Math.Abs(cursor.Y - state.ZoomPivot.Value.Y) > 2)
                {
                    state.ZoomPivot = cursor;
                    state.ZoomOrigin = new PointF(e.X / (float)pb.Width, e.Y / (float)pb.Height);
                }
                state.Scale = next;
                pb.WheelFrame();
                LayoutPin(form, pb, state, work);
                state.LastZoomBounds = form.Bounds;
            }

            pb.MouseWheel += (s, e) => HandleWheel(e);
            form.MouseWheel += (s, e) => HandleWheel(e);
            form.KeyDown += (s, e) =>
            {
                if (!state.IsAnnotating && state.InlineToolbar == null && !state.IsColorPicking && !state.SuppressHistory &&
                    (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right))
                {
                    NavigateWindow(form, e.KeyCode == Keys.Left ? 1 : -1);
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Escape)
                {
                    if (state.IsAnnotating) return;
                    if (state.IsColorPicking) { EndColorPick(form); e.Handled = e.SuppressKeyPress = true; return; }
                    form.Close();
                }
            };
            form.Shown += (s, e) => SyncLayout();
            form.ClientSizeChanged += (s, e) =>
            {
                if (isSyncing || state.ApplyingScale || state.IsAnnotating) return;
                if (form.ClientSize != pb.Size) SyncLayout();
            };
            form.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && state.InlineToolbar == null) StartFormDrag(form);
            };
        }

        private static void StartFormDrag(Form form)
        {
            Win32ApiHelper.ReleaseCapture();
            Win32ApiHelper.SendMessage(form.Handle, Win32ApiHelper.WM_NCLBUTTONDOWN, Win32ApiHelper.HT_CAPTION, 0);
        }

        private static void SaveAndClose(Form form, Bitmap screenshot)
        {
            try { SaveToDefaultPath(screenshot, ((ScreenshotState)form.Tag).ImagePath); }
            catch (Exception ex) { ThemedDialog.ShowInfo("自动保存失败", ex.Message, form); return; }
            form.Close();
        }

        private static void SaveToDefaultPath(Bitmap screenshot, string imagePath)
        {
            Directory.CreateDirectory(imagePath);
            string fileName = DateTime.Now.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N") + ".png";
            Storage.Write(Path.Combine(imagePath, fileName), temp => screenshot.Save(temp, ImageFormat.Png));
        }

        internal static void SaveWithDialog(Bitmap screenshot)
        {
            using (var dialog = new SaveFileDialog { Filter = "PNG 图片|*.png|JPEG 图片|*.jpg", Title = "保存图片" })
            {
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    try { ExportImage(screenshot, dialog.FileName); }
                    catch (Exception ex) { ThemedDialog.ShowInfo("保存失败", ex.Message); }
                }
            }
        }

        internal static void ExportImage(Bitmap screenshot, string path)
        {
            string extension = Path.GetExtension(path);
            var format = string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png;
            Storage.Write(path, temp => screenshot.Save(temp, format));
        }

        private static bool readingText;

        private static async void ScanOCR(Bitmap screenshot)
        {
            if (readingText || screenshot == null) return;
            readingText = true;
            try
            {
                string result;
                using (var cancel = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(45)))
                using (var input = LocalOcr.Snapshot(screenshot))
                using (var wait = new CaptureTextWaitCard(() => cancel.Cancel()))
                {
                    wait.Show();
                    result = await System.Threading.Tasks.Task.Run(() => LocalOcr.ReadAsync(input, cancel.Token));
                    if (!wait.IsDisposed) wait.Close();
                    if (cancel.IsCancellationRequested) return;
                }

                if (string.IsNullOrWhiteSpace(result))
                {
                    FloatingNotice.ShowNotice("图片中未识别到文字。");
                    return;
                }

                try { Clipboard.SetText(result); }
                catch (System.Runtime.InteropServices.ExternalException) { }

                var resultWindow = new OcrResultWindow(result);
                resultWindow.Show();
                resultWindow.Activate();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                Program.LogError(error);
                ThemedDialog.ShowInfo("文字识别", "本机文字识别不可用。请检查 Windows 是否已安装对应语言的文字识别包。");
            }
            finally { readingText = false; }
        }

        private static void ApplyScale(Form form, ScaledPictureBox pb, ScreenshotState state)
        {
            state.ZoomPivot = null;
            pb.EndWheel();
            LayoutPin(form, pb, state, Rectangle.Empty);
        }

        private static void LayoutPin(Form form, ScaledPictureBox pb, ScreenshotState state, Rectangle work)
        {
            if (state.ApplyingScale || form.IsDisposed || pb.IsDisposed) return;
            state.ApplyingScale = true;
            form.SuspendLayout();
            try
            {
                var size = new Size(Math.Max(1, (int)Math.Round(pb.Image.Width * state.Scale)),
                    Math.Max(1, (int)Math.Round(pb.Image.Height * state.Scale)));
                var bounds = new Rectangle(form.Location, size);
                if (state.ZoomPivot.HasValue)
                {
                    var pivot = state.ZoomPivot.Value;
                    bounds.X = pivot.X - (int)Math.Round(size.Width * state.ZoomOrigin.X);
                    bounds.Y = pivot.Y - (int)Math.Round(size.Height * state.ZoomOrigin.Y);
                    bounds.X = Math.Max(work.Left, Math.Min(bounds.X, work.Right - size.Width));
                    bounds.Y = Math.Max(work.Top, Math.Min(bounds.Y, work.Bottom - size.Height));
                }
                if (form.Visible && form.IsHandleCreated)
                {
                    const uint flags = 0x0004 | 0x0010 | 0x0100;
                    if (!SetWindowPos(form.Handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags))
                        form.Bounds = bounds;
                }
                else form.Bounds = bounds;
                pb.Location = Point.Empty;
                pb.SetScale(state.Scale);
            }
            finally { form.ResumeLayout(false); state.ApplyingScale = false; }
            if (form.Visible && form.IsHandleCreated)
            {
                pb.Invalidate();
                pb.Update();
                if (state.Toolbar?.Visible == true) state.Toolbar.Follow(form);
                SyncPinEar(form, state);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private static void ResetZoom(Form form)
        {
            var pb = GetPictureBox(form);
            var state = form.Tag as ScreenshotState;
            if (pb == null || state == null) return;
            EndColorPick(form);
            state.Scale = 1.0f;
            ApplyScale(form, pb, state);
            ClampToScreen(form);
        }

        private static void StartColorPick(Form form)
        {
            var pb = GetPictureBox(form);
            var state = form.Tag as ScreenshotState;
            if (pb == null || state == null || state.IsAnnotating) return;

            EndColorPick(form);
            state.IsColorPicking = true;
            state.PickerToolTip.Active = false;
            state.Lens = new ColorLensWindow(() => EndColorPick(form));
            var tools = state.InlineToolbar ?? state.Toolbar?.Tools;
            if (tools != null) tools.Buttons["eyedropper"].Selected = true;
            pb.Cursor = Cursors.Cross;
            form.Activate();
        }

        private static void EndColorPick(Form form)
        {
            if (!(form.Tag is ScreenshotState state) || !state.IsColorPicking) return;
            state.IsColorPicking = false;
            state.Lens?.Dispose();
            state.Lens = null;
            state.PickerToolTip.Active = true;
            var tools = state.InlineToolbar ?? state.Toolbar?.Tools;
            if (tools != null && !tools.IsDisposed) tools.Buttons["eyedropper"].Selected = false;
            var pb = GetPictureBox(form);
            if (pb != null) pb.Cursor = Cursors.Default;
        }

        private static void ShowColorAt(Form form, ScaledPictureBox pb, ScreenshotState state, Point location, bool locked)
        {
            if (!(pb.Image is Bitmap bmp) || !pb.ClientRectangle.Contains(location)) return;
            var point = CaptureLens.SourcePixel(location, pb.ClientSize, bmp.Size);
            Rectangle obstacle = Rectangle.Empty;
            if (state.InlineToolbar != null && state.InlineToolbar.Visible)
                obstacle = state.InlineToolbar.RectangleToScreen(state.InlineToolbar.ClientRectangle);
            else if (state.Toolbar != null && state.Toolbar.Visible)
                obstacle = state.Toolbar.Bounds;
            state.Lens?.Follow(form, bmp, point, pb.PointToScreen(location), locked, obstacle);
        }

        private static void ClampToScreen(Form form)
        {
            var screen = Screen.FromRectangle(new Rectangle(form.Location, form.Size));
            var bounds = screen.WorkingArea;
            int x = form.Width >= bounds.Width ? bounds.Left : Math.Min(Math.Max(form.Left, bounds.Left), bounds.Right - form.Width);
            int y = form.Height >= bounds.Height ? bounds.Top : Math.Min(Math.Max(form.Top, bounds.Top), bounds.Bottom - form.Height);
            form.Location = new Point(x, y);
        }

        private static void ApplyMosaicEffect(Bitmap bitmap, int blockSize)
        {
            if (blockSize <= 1) return;
            if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
            {
                using (var normalized = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppArgb))
                {
                    using (var graphics = Graphics.FromImage(normalized)) graphics.DrawImageUnscaled(bitmap, Point.Empty);
                    ApplyMosaicEffect(normalized, blockSize);
                    using (var graphics = Graphics.FromImage(bitmap)) graphics.DrawImageUnscaled(normalized, Point.Empty);
                }
                return;
            }
            var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = checked(bitmap.Width * 4);
                int rows = Math.Min(bitmap.Height, blockSize);
                var pixels = new byte[checked(rowBytes * rows)];
                for (int y = 0; y < bitmap.Height; y += rows)
                {
                    int h = Math.Min(rows, bitmap.Height - y);
                    for (int i = 0; i < h; i++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, (y + i) * data.Stride), pixels, i * rowBytes, rowBytes);
                    for (int x = 0; x < bitmap.Width; x += blockSize)
                    {
                        int w = Math.Min(blockSize, bitmap.Width - x);
                        long b = 0, g = 0, r = 0, a = 0;
                        for (int row = 0; row < h; row++)
                        for (int j = row * rowBytes + x * 4, limit = j + w * 4; j < limit; j += 4)
                        {
                            b += pixels[j]; g += pixels[j + 1]; r += pixels[j + 2]; a += pixels[j + 3];
                        }
                        int n = w * h;
                        for (int row = 0; row < h; row++)
                        for (int j = row * rowBytes + x * 4, limit = j + w * 4; j < limit; j += 4)
                        {
                            pixels[j] = (byte)(b / n); pixels[j + 1] = (byte)(g / n);
                            pixels[j + 2] = (byte)(r / n); pixels[j + 3] = (byte)(a / n);
                        }
                    }
                    for (int i = 0; i < h; i++)
                        Marshal.Copy(pixels, i * rowBytes, IntPtr.Add(data.Scan0, (y + i) * data.Stride), rowBytes);
                }
            }
            finally { bitmap.UnlockBits(data); }
        }
    }
}
