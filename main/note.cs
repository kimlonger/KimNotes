using KimNotes.utils;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes
{
    public partial class note : AppWindow
    {
        protected override int CornerRadius => 11;

        private sealed class DocumentRichTextBox : RichTextBox
        {
            private bool changingDpi;
            internal bool ImeComposing { get; private set; }
            internal event EventHandler ImeCompositionEnded;

            [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr window);
            [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(IntPtr window, IntPtr context);
            [DllImport("imm32.dll")] private static extern bool ImmNotifyIME(IntPtr context, uint action, uint index, uint value);

            internal void CompleteImeComposition()
            {
                if (!ImeComposing || !IsHandleCreated) return;
                var context = ImmGetContext(Handle);
                if (context == IntPtr.Zero) return;
                try { ImmNotifyIME(context, 0x0015, 0x0001, 0); }
                finally { ImmReleaseContext(Handle, context); }
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (!ImeComposing && keyData == (Keys.Control | Keys.C) && NoteImages.CopySelection(this)) return true;
                if (!ImeComposing && keyData == (Keys.Control | Keys.X) && NoteImages.CutSelection(this)) return true;
                return base.ProcessCmdKey(ref msg, keyData);
            }

            public override Font Font
            {
                get => base.Font;
                set { if (!changingDpi) base.Font = value; }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x010D) ImeComposing = true;
                bool endingComposition = m.Msg == 0x010E;
                bool dpiMessage = m.Msg == 0x02E2;
                if (dpiMessage) changingDpi = true;
                try { base.WndProc(ref m); }
                finally
                {
                    if (dpiMessage) changingDpi = false;
                    if (endingComposition)
                    {
                        ImeComposing = false;
                        ImeCompositionEnded?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                ImeComposing = false;
                base.OnHandleDestroyed(e);
            }
        }

        private const int EM_LINESCROLL = 0x00B6;
        private const int EM_SETBKGNDCOLOR = 0x0443;

        [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct CharacterFormat
        {
            internal uint Size, Mask, Effects;
            internal int Height, Offset, Color;
            internal byte CharSet, Pitch;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Face;
        }
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr FormatMessage(IntPtr window, int message, IntPtr flags, ref CharacterFormat value);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hwnd, IntPtr updateRect, IntPtr updateRegion, uint flags);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private Color formColor = Color.FromArgb(237, 245, 234);
        private Color richTextBoxColor = Color.FromArgb(237, 245, 234);
        private Color toolbarColor = Color.FromArgb(237, 245, 234);
        private Color toolbarLineColor = Color.FromArgb(201, 221, 196);
        private NoteTheme currentTheme;
        internal NoteTheme Palette => currentTheme ?? NoteTheme.Current();
        private readonly ToolTip toolTip;
        private readonly Timer autoSaveTimer;
        private bool hasUnsavedChanges;
        private bool suppressTextChangedTracking;
        private NoteMetadata openingLayout;
        private string initialDocument;
        private DateTime initialDocumentStamp;
        private string localHistoryKey;

        private readonly int ownerThreadId = Environment.CurrentManagedThreadId;
        private string currentFileName;
        private static long nextUseOrder;
        private long activatedOrder;
        internal long OpenedOrder { get; } = System.Threading.Interlocked.Increment(ref nextUseOrder);
        internal long LastUsedOrder => activatedOrder == 0 ? OpenedOrder : activatedOrder;

        internal bool IsClickThrough => WindowClickThrough.IsEnabled(this);
        internal int EffectiveOpacity => windowOpacity ?? InitConfig.NoteBackgroundOpacity;
        private int? windowOpacity;
        private bool? topmostBeforeClickThrough;
        private ClickThroughEarForm clickThroughEar;
        private NoteQuickPanel quickPanel;
        private bool moreOpen;

        private readonly Timer idleTimer = new Timer { Interval = 5000 };
        private readonly Timer chromeAnimationTimer = new Timer { Interval = 16 };
        private DateTime? unfocusedOutsideSince;
        private DateTime chromeAnimationStarted;
        private float chromeAnimationFrom, chromeAnimationTarget = 1f;
        private double chromeAnimationMs = 140d;
        private BarFadeOverlay titleOverlay, toolsOverlay;
        private bool compact;
        private bool deleted;
        private bool metadataDirty;
        private bool previewThemeDirty;
        private bool saveErrorShown;
        private bool shutdownHandlersRemoved;
        private bool dpiLayoutQueued;
        private bool changingWindowDpi;
        private int pendingLayoutDpi, layoutDpi;
        internal string FilePath => string.IsNullOrEmpty(currentFileName) ? null : Path.GetFullPath(Path.Combine(notePath, currentFileName));
        internal bool IsImeComposing => richTextBox1 is DocumentRichTextBox editor && editor.ImeComposing;

        private bool trace = Storage.Incognito;
        private string notePath = InitConfig.GetConfigValue("notesPath");

        protected override void PrepareInitialFrame()
        {
            var savedMarks = openingLayout?.Marks;
            restoringBounds = true;
            try
            {
                if (!RestoreNoteLayout(openingLayout))
                {
                    ReconcileDpiLayout(DeviceDpi);
                    FitWidthToToolbar();
                    ApplyNewNoteSize();
                    expandedPixelHeight = Height;
                }
            }
            finally { openingLayout = null; restoringBounds = false; experienceReady = true; }

            var path = initialDocument;
            initialDocument = null;
            if (path != null && File.GetLastWriteTimeUtc(path) == initialDocumentStamp && File.Exists(path))
            {
                suppressTextChangedTracking = true;
                try
                {
                    using (var stream = File.OpenRead(path)) richTextBox1.LoadFile(stream, RichTextBoxStreamType.RichText);
                    RestoreEmphasis(savedMarks);
                    richTextBox1.Modified = false;
                    hasUnsavedChanges = false;
                }
                catch (IOException error) { Program.LogError(error); }
                catch (UnauthorizedAccessException error) { Program.LogError(error); }
                finally { suppressTextChangedTracking = false; }
            }
            DesktopSession.Remember();
            SyncClickThroughEar();
            base.PrepareInitialFrame();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        public note(string fileName = null, bool restoreLatest = false)
        {
            InitializeComponent();
            DoubleBuffered = true;
            Text = "小羊便签";
            richTextBox1.Font = new Font("Calibri", 10.5f);
            this.KeyPreview = true;

            if (!string.IsNullOrEmpty(fileName)) openingLayout = Storage.Metadata(Path.Combine(notePath, fileName));
            SetFormPosition(openingLayout);
            this.BackColor = formColor;

            toolTip = new ToolTip
            {
                InitialDelay = 500,
                ReshowDelay = 500,
                ShowAlways = true
            };

            SetUpRichTextBox();
            BuildChrome();
            BuildToolbar();
            SetFormPosition(openingLayout);
            ApplyTheme(NoteTheme.Current());

            richTextBox1.SelectionChanged += (s2, e2) => UpdateFormatButtons();
            UpdateFormatButtons();
            if (button7 != null) button7.Selected = this.TopMost;

            this.KeyDown += (s2, e2) =>
            {
                if (e2.KeyCode == Keys.Escape)
                {
                    if (IsMoreOpen) { HideMore(); e2.Handled = true; }
                    else if (IsSearchOpen) { CloseSearch(focusEditor: true); e2.Handled = true; }
                }
            };
            richTextBox1.MouseClick += (s2, e2) => HideMore();
            bodyPanel.MouseClick += (s2, e2) => HideMore();
            toolbarPanel.MouseClick += (s2, e2) => HideMore();

            toolTip.SetToolTip(markButton, "标注重点（右键打开格式面板）");
            toolTip.SetToolTip(button4, "删除线");
            toolTip.SetToolTip(button2, "项目符号（右键打开格式面板）");
            toolTip.SetToolTip(todoButton, "待办清单（选中文字可新增待办）");
            toolTip.SetToolTip(button8, "截屏");
            toolTip.SetToolTip(moreBtn, "便签菜单");
            toolTip.SetToolTip(button6, "新建便签");
            toolTip.SetToolTip(button7, "置顶便签");
            toolTip.SetToolTip(closeBtn, "关闭便签");

            if (restoreLatest && string.IsNullOrEmpty(fileName))
            {
                if (!trace) LoadLatestFileContent();
            }
            else if (!string.IsNullOrEmpty(fileName))
            {
                LoadFileContent(fileName);
                currentFileName = fileName;
            }

            if (FilePath != null)
            {
                if (openingLayout == null) openingLayout = Storage.Metadata(FilePath);
                ApplyTheme(NoteTheme.Resolve(openingLayout.ThemeId));
            }
            InitializeWriting(openingLayout);

            int? storedOpacity = openingLayout?.BackgroundOpacity ?? openingLayout?.WindowOpacity;
            if (storedOpacity.HasValue && storedOpacity.Value >= WindowOpacityControl.Minimum && storedOpacity.Value <= 100)
                windowOpacity = storedOpacity.Value == InitConfig.NoteBackgroundOpacity ? (int?)null : storedOpacity.Value;
            else
                windowOpacity = null;

            PreviewOpacity(EffectiveOpacity);
            HookInteraction(this);

            titleOverlay = new BarFadeOverlay(chromePanel, Touch, DrawChromeFadeSurface);
            toolsOverlay = new BarFadeOverlay(toolbarPanel, Touch, DrawToolsFadeSurface);
            SetupExperience();

            chromeAnimationTimer.Tick += (s, e) => AdvanceChromeAnimation(DateTime.UtcNow);
            Activated += (s, e) =>
            {
                if (IsDisposed || Disposing || shutdownHandlersRemoved) return;
                CancelCompactDelay();
                if (!IsClickThrough) TransitionChrome(true);
                RestoreThemeSurface();
            };
            Deactivate += (s, e) =>
            {
                if (IsDisposed || Disposing || shutdownHandlersRemoved) return;
                SaveCurrentNoteSafe();
                if (!IsMoreOpen && !isCollapsed) TransitionChrome(false);
            };
            VisibleChanged += (s, e) =>
            {
                if (!Visible) CancelCompactDelay();
                SyncClickThroughEar();
            };
            idleTimer.Tick += (s, e) =>
            {
                idleTimer.Stop();
                UpdateCompactState(DateTime.UtcNow, ContainsFocus, Bounds.Contains(Cursor.Position));
            };

            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            Application.ApplicationExit += OnApplicationExit;

            autoSaveTimer = new Timer();
            autoSaveTimer.Interval = 500;
            autoSaveTimer.Tick += (s, e) => AutoSaveTick(DateTime.UtcNow);
            ScheduleSave();
            QueueDpiLayout(DeviceDpi);
        }

        private bool IsMoreOpen => moreOpen || (quickPanel != null && !quickPanel.IsDisposed && quickPanel.Visible);

        protected override void OnActivated(EventArgs e)
        {
            activatedOrder = System.Threading.Interlocked.Increment(ref nextUseOrder);
            base.OnActivated(e);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            pendingLayoutDpi = e.DeviceDpiNew;
            if (changingWindowDpi) return;
            QueueDpiLayout(e.DeviceDpiNew);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (IsMovingWindow || changingWindowDpi || !IsHandleCreated || toolsOverlay == null) return;
            int dpi = (int)Math.Round(UiDpi.FactorFor(Handle) * 96f);
            if (dpi != layoutDpi) QueueDpiLayout(dpi);
        }

        private void QueueDpiLayout(int dpi)
        {
            if (IsMovingWindow || IsDisposed || Disposing || !IsHandleCreated || toolsOverlay == null) return;
            pendingLayoutDpi = dpi;
            if (dpiLayoutQueued) return;
            dpiLayoutQueued = true;
            BeginInvoke((Action)(() =>
            {
                dpiLayoutQueued = false;
                if (!IsMovingWindow && !IsDisposed && !Disposing && layoutDpi != pendingLayoutDpi) ReconcileDpiLayout(pendingLayoutDpi);
            }));
        }

        private void ReconcileDpiLayout(int dpi)
        {
            if (toolbarPanel == null || bodyPanel == null || IsDisposed) return;
            layoutDpi = dpi > 0 ? dpi : 96;
            float scale = layoutDpi / 96f;
            Func<int, int> px = value => (int)Math.Round(value * scale);

            SuspendLayout();
            try
            {
                Padding = new Padding(px(CompactLayout.NoteFramePadding));
                chromePanel.Height = px(FormChrome.NoteHeaderHeight);
                toolbarPanel.Height = px(ToolbarHeight);
                bodyPanel.Padding = new Padding(px(5), px(5), px(5), 0);
                captionIcon.Size = new Size(px(FormChrome.NoteHeaderLogoSize), px(FormChrome.NoteHeaderLogoSize));
                button6.Size = button7.Size = moreBtn.Size = closeBtn.Size = new Size(px(FormChrome.NoteHeaderButtonSize), px(FormChrome.NoteHeaderButtonSize));
                foreach (var button in toolbarPanel.Controls.OfType<ToolIconButton>())
                {
                    button.Size = new Size(px(CompactLayout.NoteToolSize), px(CompactLayout.NoteToolSize));
                    button.Margin = new Padding(px(1));
                }
                int minH = isCollapsed ? px(CompactLayout.NoteCollapsedHeight) : px(CompactLayout.NoteMinHeight);
                MinimumSize = new Size(px(CompactLayout.NoteMinWidth), minH);
            }
            finally { ResumeLayout(true); }

            LayoutChrome(scale);
            RelayoutToolbar();
            UpdateToolbarVisibility();
            if (changingWindowDpi)
            {
                titleOverlay?.InvalidateFrame();
                toolsOverlay?.InvalidateFrame();
                ApplyChromeFade();
            }
            else RestoreThemeSurface();
            SyncClickThroughEar();
        }

        private void HookInteraction(Control control)
        {
            control.MouseEnter += (s, e) => CancelCompactDelay();
            control.MouseLeave += (s, e) => ScheduleCompact();
            control.MouseDown += (s, e) => Touch();
            foreach (Control child in control.Controls) HookInteraction(child);
        }

        private void CancelCompactDelay()
        {
            unfocusedOutsideSince = null;
            idleTimer.Stop();
        }

        private void ScheduleCompact()
        {
            if (shutdownHandlersRemoved || !Visible || compact || isCollapsed || ContainsFocus || Bounds.Contains(Cursor.Position)) return;
            var now = DateTime.UtcNow;
            if (!unfocusedOutsideSince.HasValue) unfocusedOutsideSince = now;
            idleTimer.Interval = (int)Math.Max(15, Math.Min(5000, 5000 - (now - unfocusedOutsideSince.Value).TotalMilliseconds));
            idleTimer.Start();
        }

        private void UpdateCompactState(DateTime now, bool focused, bool mouseInside)
        {
            if (focused || mouseInside || isCollapsed)
            {
                unfocusedOutsideSince = null;
                return;
            }
            if (!unfocusedOutsideSince.HasValue) unfocusedOutsideSince = now;
            if (!IsMoreOpen && now - unfocusedOutsideSince.Value >= TimeSpan.FromSeconds(5)) TransitionChrome(false);
        }

        private void Touch()
        {
            CancelCompactDelay();
            if (!IsClickThrough) TransitionChrome(true);
        }

        private void TransitionChrome(bool visible)
        {
            if (IsDisposed || Disposing || shutdownHandlersRemoved) return;
            if (isCollapsed && !visible) return;
            if (compact == !visible && chromeAnimationTarget == (visible ? 1f : 0f)) return;
            compact = !visible;
            if (!visible) HideMore();
            chromeAnimationFrom = chromeFade;
            chromeAnimationTarget = visible ? 1f : 0f;
            chromeAnimationMs = visible ? 140d : 110d;
            chromeAnimationStarted = DateTime.UtcNow;
            chromeAnimationTimer.Start();
        }

        private void SetChromeImmediate(bool visible)
        {
            if (IsDisposed || Disposing || shutdownHandlersRemoved) return;
            chromeAnimationTimer.Stop();
            compact = !visible;
            chromeFade = visible ? 1f : 0f;
            ApplyChromeFade();
        }

        private void AdvanceChromeAnimation(DateTime now)
        {
            if (IsDisposed || Disposing || shutdownHandlersRemoved)
            {
                chromeAnimationTimer?.Stop();
                return;
            }
            double duration = Math.Max(16d, chromeAnimationMs * Math.Abs(chromeAnimationTarget - chromeAnimationFrom));
            float progress = (float)Math.Max(0d, Math.Min(1d, (now - chromeAnimationStarted).TotalMilliseconds / duration));
            float eased = chromeAnimationTarget >= chromeAnimationFrom
                ? 1f - (1f - progress) * (1f - progress)
                : progress * progress;
            chromeFade = chromeAnimationFrom + (chromeAnimationTarget - chromeAnimationFrom) * eased;
            ApplyChromeFade();
            if (progress >= 1f) chromeAnimationTimer.Stop();
        }

        private void RestoreThemeSurface()
        {
            if (currentTheme == null || IsDisposed) return;
            BackColor = currentTheme.Body;
            bodyPanel.BackColor = currentTheme.Body;
            richTextBox1.BackColor = currentTheme.Body;
            if (richTextBox1.IsHandleCreated)
                SendMessage(richTextBox1.Handle, EM_SETBKGNDCOLOR, IntPtr.Zero,
                    (IntPtr)ColorTranslator.ToWin32(currentTheme.Body));

            Color chromeColor = EffectiveChromeColor();
            Color toolsColor = EffectiveToolsColor();
            toolbarPanel.BackColor = toolsColor;
            chromePanel.BackColor = chromeColor;
            if (captionIcon != null)
            {
                captionIcon.BackColor = Color.Transparent;
                var prev = captionIcon.Image;
                captionIcon.Image = TitleLogo.CreateUnowned(currentTheme, Math.Max(16, captionIcon.Width));
                prev?.Dispose();
            }
            if (saveStatus != null) SetSaveStatus(lastSaveStatusText);
            ApplyButtonTheme(this, currentTheme);
            ApplySearchBarTheme();
            titleOverlay?.InvalidateFrame();
            toolsOverlay?.InvalidateFrame();
            ApplyChromeFade();
            Invalidate(true);
        }

        private Color EffectiveChromeColor()
        {
            if (currentTheme == null) return formColor;
            if (EffectiveOpacity < 100 && !currentTheme.IsArtwork)
                return DesktopPalette.Over(currentTheme.Body, DesktopPalette.TranslucentTitleBar(currentTheme));
            return currentTheme.Chrome;
        }

        private Color EffectiveToolsColor() => currentTheme?.Body ?? toolbarColor;

        private void QueueThemeRestore()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) RestoreThemeSurface(); })); }
            catch (InvalidOperationException) { }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) QueueThemeRestore();
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            QueueThemeRestore();
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    ResetEdgeForDisplayChange();
                    SyncClickThroughEar();
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock) QueueThemeRestore();
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            QueueThemeRestore();
        }

        private sealed class BarFadeOverlay : Control
        {
            private readonly Panel bar;
            private readonly Action<Graphics, Rectangle> drawBackground;
            private Bitmap frame;
            private float amount = 1f;

            public BarFadeOverlay(Panel bar, Action reveal, Action<Graphics, Rectangle> drawBackground = null)
            {
                this.bar = bar;
                this.drawBackground = drawBackground;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                SetStyle(ControlStyles.ResizeRedraw, true);
                BackColor = bar.BackColor;
                Dock = DockStyle.Fill;
                Visible = false;
                MouseDown += (s, e) => reveal();
                bar.Controls.Add(this);
                BringToFront();
            }

            public void InvalidateFrame()
            {
                frame?.Dispose();
                frame = null;
            }

            public void SetAmount(float value, Color background)
            {
                if (IsDisposed || Disposing || bar == null || bar.IsDisposed || bar.Disposing) return;
                amount = value;
                BackColor = background;
                if (Bounds != bar.ClientRectangle) Bounds = bar.ClientRectangle;
                if (value >= 1f)
                {
                    Visible = false;
                    foreach (Control child in bar.Controls) if (child != this) child.Visible = true;
                    InvalidateFrame();
                    return;
                }
                if (bar.Width <= 0 || bar.Height <= 0) return;
                if (value <= 0f)
                {
                    InvalidateFrame();
                    foreach (Control child in bar.Controls) if (child != this) child.Visible = false;
                    Visible = true;
                    BringToFront();
                    Invalidate();
                    return;
                }
                if (frame == null || frame.Size != bar.ClientSize)
                {
                    InvalidateFrame();
                    Visible = false;
                    foreach (Control child in bar.Controls) if (child != this) child.Visible = true;
                    frame = new Bitmap(bar.ClientSize.Width, bar.ClientSize.Height);
                    bar.DrawToBitmap(frame, new Rectangle(Point.Empty, frame.Size));
                    foreach (Control child in bar.Controls) if (child != this) child.Visible = false;
                }
                Visible = true;
                BringToFront();
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (frame == null || amount <= 0f) return;
                using (var attributes = new System.Drawing.Imaging.ImageAttributes())
                {
                    var matrix = new System.Drawing.Imaging.ColorMatrix { Matrix33 = amount };
                    attributes.SetColorMatrix(matrix);
                    e.Graphics.DrawImage(frame, ClientRectangle, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, attributes);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) InvalidateFrame();
                base.Dispose(disposing);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                if (drawBackground != null) drawBackground(e.Graphics, ClientRectangle);
                else e.Graphics.Clear(BackColor);
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                InvalidateFrame();
                base.OnSizeChanged(e);
                Invalidate();
            }
        }

        internal void DiscardAndClose()
        {
            deleted = true;
            Close();
        }

        private void SetFormPosition(NoteMetadata saved)
        {
            if (saved?.Bounds != null)
            {
                var bounds = saved.Bounds.Value;
                var target = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == saved.Monitor) ?? Screen.FromRectangle(bounds);
                StartPosition = FormStartPosition.Manual;
                Location = CardPlacement.StayInside(new Rectangle(bounds.Location, Size), target.WorkingArea).Location;
                return;
            }
            var opened = Application.OpenForms.OfType<note>().Where(n => n != this && n.Visible && !n.IsDisposed).ToArray();
            var anchor = Form.ActiveForm as note;
            if (anchor == this || anchor == null || !anchor.Visible) anchor = opened.OrderByDescending(n => n.OpenedOrder).FirstOrDefault();
            var screen = anchor != null ? Screen.FromControl(anchor) : Screen.FromPoint(Cursor.Position);
            var area = screen.WorkingArea;
            int margin = (int)Math.Round(12 * UiDpi.FactorForScreen(screen));
            int step = Math.Max(20, (int)Math.Round(28 * UiDpi.FactorForScreen(screen)));
            int left = area.Left + margin, top = area.Top + margin;
            int right = Math.Max(left, area.Right - Width - margin), bottom = Math.Max(top, area.Bottom - Height - margin);
            var point = anchor != null ? new Point(anchor.Left + step, anchor.Top + step) : new Point(area.Left + area.Width * 3 / 4, area.Top + area.Height / 8);
            for (int attempt = 0; attempt < opened.Length + 8; attempt++)
            {
                if (point.X > right || point.X < left) point.X = left;
                if (point.Y > bottom || point.Y < top) point.Y = top;
                if (!opened.Any(n => Math.Abs(n.Left - point.X) < step / 2 && Math.Abs(n.Top - point.Y) < step / 2)) break;
                point.Offset(step, step);
            }
            StartPosition = FormStartPosition.Manual;
            Location = new Point(Math.Max(left, Math.Min(right, point.X)), Math.Max(top, Math.Min(bottom, point.Y)));
        }

        private void LoadLatestFileContent()
        {
            if (!Directory.Exists(notePath))
            {
                Directory.CreateDirectory(notePath);
                return;
            }
            var latestFile = new DirectoryInfo(notePath).GetFiles("*.rtf")
                .OrderByDescending(f => f.LastWriteTime)
                .FirstOrDefault();

            if (latestFile != null)
            {
                suppressTextChangedTracking = true;
                try
                {
                    LoadRtfWithBackup(latestFile.FullName);
                    currentFileName = latestFile.Name;
                    hasUnsavedChanges = false;
                }
                finally { suppressTextChangedTracking = false; }
            }
        }

        private void LoadFileContent(string fileName)
        {
            string filePath = Path.Combine(notePath, fileName);
            if (File.Exists(filePath) || File.Exists(filePath + ".bak"))
            {
                suppressTextChangedTracking = true;
                try
                {
                    LoadRtfWithBackup(filePath);
                    currentFileName = fileName;
                    hasUnsavedChanges = false;
                }
                finally { suppressTextChangedTracking = false; }
            }
        }

        internal void ReloadFromDisk()
        {
            if (string.IsNullOrEmpty(FilePath) || (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak"))) return;
            suppressTextChangedTracking = true;
            try
            {
                emphasis.Dispose();
                LoadRtfWithBackup(FilePath);
                var meta = Storage.Metadata(FilePath);
                if (meta != null)
                {
                    ApplyTheme(NoteTheme.Resolve(meta.ThemeId));
                    RestoreEmphasis(meta.Marks);
                }
                hasUnsavedChanges = false;
                richTextBox1.Modified = false;
                SetSaveStatus("");
            }
            finally { suppressTextChangedTracking = false; }
        }

        private void SetUpRichTextBox()
        {
            richTextBox1.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            richTextBox1.BackColor = richTextBoxColor;
            richTextBox1.ForeColor = Color.FromArgb(43, 47, 54);
            richTextBox1.BorderStyle = BorderStyle.None;
            richTextBox1.ScrollBars = RichTextBoxScrollBars.None;
            richTextBox1.WordWrap = true;
            richTextBox1.DetectUrls = false;
            richTextBox1.AllowDrop = true;
            richTextBox1.MouseClick += ChecklistClick;
            richTextBox1.MouseMove += (s, e) => UpdateChecklistCursor(e.Location);
            richTextBox1.HideSelection = true;
            richTextBox1.KeyDown += RichTextBox1_KeyDown;
            richTextBox1.MouseWheel += RichTextBox1_MouseWheel;
            richTextBox1.TextChanged += RichTextBox1_TextChanged;
            richTextBox1.DragEnter += (s, e) =>
            {
                e.Effect = HasImageFiles(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            richTextBox1.DragDrop += (s, e) =>
            {
                if (HasImageFiles(e.Data)) TryInsertImageFiles(e.Data);
            };
            ((DocumentRichTextBox)richTextBox1).ImeCompositionEnded += (s, e) =>
            {
                lastEditUtc = DateTime.UtcNow;
                if (richTextBox1.Modified) MarkEdited();
                else ScheduleSave();
            };
        }

        private void LoadRtfWithBackup(string path)
        {
            try
            {
                using (var input = File.OpenRead(path))
                    richTextBox1.LoadFile(input, RichTextBoxStreamType.RichText);
            }
            catch (Exception error) when (error is ArgumentException || error is FileNotFoundException)
            {
                if (!File.Exists(path + ".bak")) throw;
                using (var backup = File.OpenRead(path + ".bak"))
                    richTextBox1.LoadFile(backup, RichTextBoxStreamType.RichText);
                if (!trace) Storage.Recover(path, error is FileNotFoundException);
            }
            richTextBox1.Modified = false;
            RememberPictureLayout(path);
        }

        private void RememberPictureLayout(string path)
        {
            if (experienceReady || trace || NoteImages.PictureBoxes(richTextBox1).Count == 0) return;
            initialDocument = path;
            initialDocumentStamp = File.GetLastWriteTimeUtc(path);
        }

        private int wheelRemainder;

        private void RichTextBox1_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled)
            {
                if (handled.Handled) return;
                handled.Handled = true;
            }
            if (e.Delta == 0) return;
            if (NoteImages.ZoomSelection(richTextBox1, e.Delta, out var resized))
            {
                if (resized) MarkEdited();
                return;
            }
            int rows = SystemInformation.MouseWheelScrollLines;
            if (rows < 0) rows = Math.Max(1, richTextBox1.ClientSize.Height / Math.Max(1, richTextBox1.Font.Height));
            wheelRemainder += rows * e.Delta;
            int lines = -wheelRemainder / SystemInformation.MouseWheelScrollDelta;
            wheelRemainder %= SystemInformation.MouseWheelScrollDelta;
            if (lines == 0) return;
            SendMessage(richTextBox1.Handle, EM_LINESCROLL, IntPtr.Zero, (IntPtr)lines);
        }

        private void RichTextBox1_TextChanged(object sender, EventArgs e)
        {
            if (suppressTextChangedTracking) return;
            MarkEdited();
        }

        private void RichTextBox1_KeyDown(object sender, KeyEventArgs e)
        {
            if (((DocumentRichTextBox)richTextBox1).ImeComposing) return;
            if (FormattingKey(e.KeyData)) { e.SuppressKeyPress = true; return; }
            if (e.Control && e.KeyCode == Keys.V)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                HandlePaste();
            }
        }

        private void HandlePaste()
        {
            if (Clipboard.ContainsImage())
            {
                using (var image = Clipboard.GetImage()) InsertImage(image);
                return;
            }
            if (Clipboard.ContainsFileDropList())
            {
                var list = Clipboard.GetFileDropList();
                var paths = new string[list.Count];
                list.CopyTo(paths, 0);
                if (InsertImagePaths(paths)) return;
            }
            if (Clipboard.ContainsText())
            {
                InsertPlainText(Clipboard.GetText(TextDataFormat.Text));
            }
        }

        internal void PasteContent() => HandlePaste();

        private static readonly HashSet<string> ImageImportExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"
        };

        private static bool HasImageFiles(IDataObject data)
        {
            try
            {
                var paths = data?.GetData(DataFormats.FileDrop) as string[];
                return paths != null && paths.Any(IsImportImageFile);
            }
            catch { return false; }
        }

        private static bool IsImportImageFile(string path) =>
            !string.IsNullOrWhiteSpace(path) && ImageImportExtensions.Contains(Path.GetExtension(path));

        private bool TryInsertImageFiles(IDataObject data)
        {
            var paths = data?.GetData(DataFormats.FileDrop) as string[];
            return paths != null && InsertImagePaths(paths.Where(IsImportImageFile).ToArray());
        }

        private bool InsertImagePaths(string[] paths)
        {
            var imageFiles = (paths ?? Array.Empty<string>()).Where(IsImportImageFile).ToArray();
            if (imageFiles.Length == 0) return false;
            const int maxFiles = 16;
            const long maxFileBytes = 24L * 1024 * 1024;
            const long maxBatchBytes = 64L * 1024 * 1024;
            const long maxPixels = 16_000_000;
            const long maxBatchPixels = 32_000_000;

            if (imageFiles.Length > maxFiles)
            {
                SetSaveStatus($"一次最多导入 {maxFiles} 张图片");
                return true;
            }

            long bytesLeft = maxBatchBytes, pixelsLeft = maxBatchPixels;
            int inserted = 0, failed = 0;
            foreach (string path in imageFiles)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > maxFileBytes || info.Length > bytesLeft) { failed++; continue; }
                    bytesLeft -= info.Length;
                    using (var fs = File.OpenRead(path))
                    using (var img = Image.FromStream(fs))
                    {
                        long px = (long)img.Width * img.Height;
                        if (px <= 0 || px > maxPixels || px > pixelsLeft) { failed++; continue; }
                        pixelsLeft -= px;
                        AppendRtfImage(richTextBox1, img);
                        inserted++;
                    }
                }
                catch { failed++; }
            }
            if (inserted > 0)
            {
                hasUnsavedChanges = true;
                SaveCurrentNoteSafe();
            }
            if (failed > 0) SetSaveStatus($"{failed} 张图片超出导入限制或无法打开");
            return true;
        }

        private void InsertPlainText(string text)
        {
            using (var font = richTextBox1.SelectionFont ?? (Font)richTextBox1.Font.Clone())
            {
                int start = richTextBox1.SelectionStart;
                int previousLength = richTextBox1.TextLength - richTextBox1.SelectionLength;
                richTextBox1.SelectedText = text ?? "";
                int length = richTextBox1.TextLength - previousLength;
                richTextBox1.Select(start, length);
                richTextBox1.SelectionFont = font;
                richTextBox1.Select(start + length, 0);
                richTextBox1.SelectionFont = font;
            }
        }

        public void InsertImage(Image image)
        {
            if (image == null || IsDisposed) return;
            AppendRtfImage(richTextBox1, image);
            hasUnsavedChanges = true;
            SaveCurrentNoteSafe();
        }

        internal static void AppendRtfImage(RichTextBox editor, Image image)
        {
            int maxWidth = Math.Max(96, editor.ClientSize.Width - 24);
            double scale = Math.Min(1d, (double)maxWidth / image.Width);
            using (var reference = editor.CreateGraphics())
            {
                int width = Math.Max(1, (int)Math.Round(image.Width * scale * 1440d / reference.DpiX));
                int height = Math.Max(1, (int)Math.Round(image.Height * scale * 1440d / reference.DpiY));
                RtfPicture.Insert(editor, image, width, height);
                NoteImages.RecordImageEdit(editor, (long)image.Width * image.Height * 3);
            }
        }

        internal void AppendImage(Image image)
        {
            richTextBox1.Select(richTextBox1.TextLength, 0);
            if (richTextBox1.TextLength > 0 && !richTextBox1.Text.EndsWith("\n", StringComparison.Ordinal))
                richTextBox1.SelectedText = Environment.NewLine;
            InsertImage(image);
            richTextBox1.Select(richTextBox1.TextLength, 0);
            richTextBox1.ScrollToCaret();
        }

        internal void AppendText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            richTextBox1.Select(richTextBox1.TextLength, 0);
            if (richTextBox1.TextLength > 0 && !richTextBox1.Text.EndsWith("\n", StringComparison.Ordinal))
                richTextBox1.SelectedText = Environment.NewLine;
            richTextBox1.SelectedText = text;
            richTextBox1.Select(richTextBox1.TextLength, 0);
            richTextBox1.ScrollToCaret();
            hasUnsavedChanges = true;
            SaveCurrentNoteSafe();
        }

        private void TodoConvert_Click(object sender, EventArgs e)
        {
            if (!TodoStore.TryLoad(true)) return;
            int selLen = richTextBox1.SelectionLength;
            string sel = selLen > 0 ? richTextBox1.SelectedText.Replace("\r\n", "\n") : "";
            bool fromSelection = !string.IsNullOrWhiteSpace(sel);

            if (!fromSelection)
            {
                Program.AppContext.ShowTodoList();
                return;
            }

            var dlg = new TodoEditDialog(sel.Trim(), true);
            dlg.FormClosed += (s2, e2) =>
            {
                if (dlg.DialogResult == DialogResult.OK)
                {
                    if (!SaveCurrentNoteSafe()) return;
                    var item = TodoStore.Add(dlg.TodoText, dlg.Due, currentFileName, NoteTitle(), dlg.Priority);
                    TodoStore.SetSchedule(item, dlg.Due, dlg.Repeat);
                    Program.AppContext.ShowTodoList(item.Id);
                }
            };
            if (!dlg.ShowBeside(this))
            {
                using (dlg)
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    if (!SaveCurrentNoteSafe()) return;
                    var item = TodoStore.Add(dlg.TodoText, dlg.Due, currentFileName, NoteTitle(), dlg.Priority);
                    TodoStore.SetSchedule(item, dlg.Due, dlg.Repeat);
                    Program.AppContext.ShowTodoList(item.Id);
                }
            }
        }

        private string NoteTitle()
        {
            var lines = richTextBox1.Text.Replace("\r\n", "\n").Split('\n')
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            return lines.Length > 0 ? lines[0] : null;
        }

        private const int ToolbarHeight = 31;
        private Panel toolbarPanel;
        private ToolIconButton todoButton;
        private ToolIconButton button2, button4, markButton, button6, button7, button8;
        private Panel bodyPanel;
        private Panel chromePanel;
        private PictureBox captionIcon;
        private ToolIconButton moreBtn, closeBtn;

        private void BuildChrome()
        {
            float s = DeviceDpi / 96f;
            this.FormBorderStyle = FormBorderStyle.None;
            this.Padding = new Padding((int)Math.Round(CompactLayout.NoteFramePadding * s));

            chromePanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = (int)Math.Round(FormChrome.NoteHeaderHeight * s),
                BackColor = formColor
            };
            chromePanel.Paint += (s2, e2) =>
            {
                if (currentTheme?.IsArtwork == true)
                {
                    DrawArtworkAligned(e2.Graphics, chromePanel, chromePanel.ClientRectangle);
                    ThemeArt.DrawArtworkBar(e2.Graphics, chromePanel.ClientRectangle, currentTheme, true, chromeFade);
                }
                else if (EffectiveOpacity < 100 && currentTheme != null)
                {
                    using (var b = new SolidBrush(EffectiveChromeColor()))
                        e2.Graphics.FillRectangle(b, chromePanel.ClientRectangle);
                }

                if (chromeFade > 0.05f && !isCollapsed)
                {
                    var p = DesktopPalette.For(Palette);
                    Color ruleCol = Color.FromArgb((int)Math.Round(p.NoteTitleRule.A * chromeFade), p.NoteTitleRule);
                    using (var pen = new Pen(ruleCol))
                        e2.Graphics.DrawLine(pen, 0, chromePanel.Height - 1, chromePanel.Width, chromePanel.Height - 1);
                }
            };
            chromePanel.MouseDown += (s2, e2) =>
            {
                if (e2.Button == MouseButtons.Left)
                {
                    Win32ApiHelper.ReleaseCapture();
                    Win32ApiHelper.SendMessage(this.Handle, Win32ApiHelper.WM_NCLBUTTONDOWN, Win32ApiHelper.HT_CAPTION, 0);
                }
            };
            chromePanel.MouseDoubleClick += (s2, e2) =>
            {
                if (e2.Button == MouseButtons.Left) ToggleCollapsed();
            };

            captionIcon = new PictureBox
            {
                Size = new Size((int)Math.Round(FormChrome.NoteHeaderLogoSize * s), (int)Math.Round(FormChrome.NoteHeaderLogoSize * s)),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent
            };
            captionIcon.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                Win32ApiHelper.ReleaseCapture();
                Win32ApiHelper.SendMessage(Handle, Win32ApiHelper.WM_NCLBUTTONDOWN, Win32ApiHelper.HT_CAPTION, 0);
            };
            captionIcon.MouseDoubleClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left) ToggleCollapsed();
            };

            int buttonSize = (int)Math.Round(FormChrome.NoteHeaderButtonSize * s);
            button7 = new ToolIconButton { IconId = "pin", AccessibleName = "置顶便签", Size = new Size(buttonSize, buttonSize) };
            button7.Click += button8_Click;
            button6 = new ToolIconButton { IconId = "add", AccessibleName = "新建便签", Size = new Size(buttonSize, buttonSize) };
            button6.Click += button7_Click;
            moreBtn = new ToolIconButton { IconId = "more", AccessibleName = "便签菜单", Size = new Size(buttonSize, buttonSize) };
            moreBtn.Click += (s2, e2) => ToggleMore();
            closeBtn = new ToolIconButton { IconId = "close", AccessibleName = "关闭便签", UseDangerClose = true, Size = new Size(buttonSize, buttonSize) };
            closeBtn.Click += (s2, e2) => this.Close();

            chromeFade = 1f;
            chromePanel.Controls.Add(captionIcon);
            chromePanel.Controls.Add(button7);
            chromePanel.Controls.Add(button6);
            chromePanel.Controls.Add(moreBtn);
            chromePanel.Controls.Add(closeBtn);
            chromePanel.Resize += (s2, e2) => LayoutChrome(DeviceDpi / 96f);
            Controls.Add(chromePanel);
            LayoutChrome(s);
        }

        private float chromeFade;

        private void ApplyChromeFade()
        {
            if (chromePanel == null) return;
            chromePanel.BackColor = EffectiveChromeColor();
            titleOverlay?.SetAmount(chromeFade, EffectiveChromeColor());
            toolsOverlay?.SetAmount(chromeFade, EffectiveToolsColor());
            chromePanel.Invalidate();
            toolbarPanel?.Invalidate();
            this.Invalidate();
        }

        private void DrawChromeFadeSurface(Graphics g, Rectangle rect)
        {
            if (currentTheme?.IsArtwork == true)
            {
                DrawArtworkAligned(g, chromePanel, rect);
                ThemeArt.DrawArtworkBar(g, rect, currentTheme, true, chromeFade);
            }
            else
            {
                using (var b = new SolidBrush(Blend(EffectiveToolsColor(), EffectiveChromeColor(), chromeFade)))
                    g.FillRectangle(b, rect);
            }
        }

        private void DrawToolsFadeSurface(Graphics g, Rectangle rect)
        {
            if (currentTheme?.IsArtwork == true)
            {
                DrawArtworkAligned(g, toolbarPanel, rect);
                ThemeArt.DrawArtworkBar(g, rect, currentTheme, false, chromeFade);
            }
            else
            {
                using (var b = new SolidBrush(EffectiveToolsColor()))
                    g.FillRectangle(b, rect);
            }
        }

        private void DrawArtworkAligned(Graphics g, Control target, Rectangle clipRect)
        {
            if (currentTheme == null || !currentTheme.IsArtwork || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            Point offset = target == this ? Point.Empty : PointToClient(target.PointToScreen(Point.Empty));
            var st = g.Save();
            g.SetClip(clipRect);
            g.TranslateTransform(-offset.X, -offset.Y);
            ThemeArt.DrawArtwork(g, ClientRectangle, currentTheme);
            g.Restore(st);
        }

        private static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public void ApplyTheme(NoteTheme t)
        {
            var resolved = NoteTheme.Resolve(t?.Id ?? NoteTheme.Current().Id);
            var previous = currentTheme;
            currentTheme = resolved;
            formats?.ApplyPalette(resolved);
            formColor = resolved.Body;
            richTextBoxColor = resolved.Body;
            toolbarColor = resolved.Body;
            toolbarLineColor = resolved.Divider;

            this.BackColor = resolved.Body;
            if (bodyPanel != null) bodyPanel.BackColor = resolved.Body;
            if (richTextBox1 != null)
            {
                richTextBox1.BackColor = resolved.Body;
                if (richTextBox1.IsHandleCreated)
                    SendMessage(richTextBox1.Handle, EM_SETBKGNDCOLOR, IntPtr.Zero,
                        (IntPtr)ColorTranslator.ToWin32(resolved.Body));
                if (richTextBox1.TextLength == 0)
                    richTextBox1.ForeColor = DefaultInk;
                else if (experienceReady && previous != null && previous.Id != resolved.Id && InkFor(previous).ToArgb() != DefaultInk.ToArgb())
                    ChangeThemeInk(InkFor(previous), DefaultInk);
            }
            if (toolbarPanel != null) toolbarPanel.BackColor = EffectiveToolsColor();
            if (chromePanel != null) chromePanel.BackColor = EffectiveChromeColor();
            if (captionIcon != null)
            {
                captionIcon.BackColor = Color.Transparent;
                var prev = captionIcon.Image;
                captionIcon.Image = TitleLogo.CreateUnowned(resolved, Math.Max(16, captionIcon.Width));
                prev?.Dispose();
            }
            if (saveStatus != null) SetSaveStatus(lastSaveStatusText);

            ApplyButtonTheme(this, resolved);
            ApplySearchBarTheme();

            if (quickPanel != null && !quickPanel.IsDisposed) quickPanel.ApplyTheme(resolved.Id);
            clickThroughEar?.ApplyNoteTheme(resolved);
            edgeTab?.ApplyPalette(resolved);

            titleOverlay?.InvalidateFrame();
            toolsOverlay?.InvalidateFrame();
            ApplyChromeFade();
            this.Invalidate(true);
        }

        private static void ApplyButtonTheme(Control parent, NoteTheme theme)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is ToolIconButton button)
                {
                    button.Theme = theme;
                    button.BackColor = parent.BackColor;
                    button.Invalidate();
                }
                ApplyButtonTheme(child, theme);
            }
        }

        private void PreviewOpacity(int percent)
        {
            if (IsDisposed || Disposing) return;
            if (Math.Abs(Opacity - percent / 100d) > .001) Opacity = percent / 100d;
            ApplyChromeFade();
            SyncClickThroughEar();
        }

        private void CommitOpacity(int percent)
        {
            int clamped = Math.Max(WindowOpacityControl.Minimum, Math.Min(100, percent));
            int? next = clamped == InitConfig.NoteBackgroundOpacity ? (int?)null : clamped;
            if (windowOpacity == next || IsDisposed || Disposing) return;
            windowOpacity = next;
            PreviewOpacity(EffectiveOpacity);
            quickPanel?.UpdateOpacity(EffectiveOpacity, InitConfig.NoteBackgroundOpacity, windowOpacity.HasValue);
            MarkLayoutDirty();
        }

        private void ResetOpacity() => CommitOpacity(InitConfig.NoteBackgroundOpacity);

        private void ToggleMore()
        {
            if (IsMoreOpen) { HideMore(); return; }
            moreOpen = true;
            if (quickPanel == null || quickPanel.IsDisposed)
            {
                quickPanel = new NoteQuickPanel(
                    SelectThemeFromPanel,
                    PreviewOpacity,
                    CommitOpacity,
                    ResetOpacity,
                    () => Program.AppContext.AddNewForm2(InitConfig.GetConfigValue("notesPath")),
                    () => Program.AppContext.AddNewForm3());
                quickPanel.ClosedPanel += () =>
                {
                    moreOpen = false;
                    if (moreBtn != null) moreBtn.Selected = false;
                };
            }
            quickPanel.ApplyTheme(Palette.Id);
            quickPanel.UpdateOpacity(EffectiveOpacity, InitConfig.NoteBackgroundOpacity, windowOpacity.HasValue);
            if (moreBtn != null) moreBtn.Selected = true;

            Rectangle titleRect = chromePanel.RectangleToScreen(chromePanel.ClientRectangle);
            quickPanel.ShowBelow(this, titleRect);
        }

        private void SelectThemeFromPanel(int id)
        {
            int defaultId = NoteTheme.DisplayThemeId(id);
            if (!trace && !Storage.Incognito && NoteTheme.Current().Id != defaultId)
            {
                try { NoteTheme.Save(defaultId); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Program.LogError(error); }
            }
            if (currentTheme?.Id == id) return;
            ApplyTheme(NoteTheme.Resolve(id));
            metadataDirty = true;
            previewThemeDirty = true;
            lastEditUtc = DateTime.UtcNow;
            ScheduleSave();
            SetSaveStatus("未保存");
        }

        private void HideMore()
        {
            moreOpen = false;
            if (moreBtn != null) moreBtn.Selected = false;
            if (quickPanel != null && !quickPanel.IsDisposed && quickPanel.Visible) quickPanel.HidePanel();
        }

        internal void SetClickThrough(bool enabled)
        {
            if (IsDisposed || Disposing) return;
            if (enabled)
            {
                RestoreFromEdge(activate: false);
                FinishRollAnimation();
                HideMore();
                CloseSearch(focusEditor: false);
                if (formats != null && !formats.IsDisposed && formats.Visible) formats.Hide();
                if (!topmostBeforeClickThrough.HasValue) topmostBeforeClickThrough = TopMost;
                TopMost = true;
                if (button7 != null) button7.Selected = true;
                WindowClickThrough.Set(this, true);
                SetChromeImmediate(false);
                SyncClickThroughEar();
            }
            else
            {
                WindowClickThrough.Set(this, false);
                if (topmostBeforeClickThrough.HasValue)
                {
                    TopMost = topmostBeforeClickThrough.Value;
                    if (button7 != null) button7.Selected = TopMost;
                    topmostBeforeClickThrough = null;
                }
                SyncClickThroughEar();
                SetChromeImmediate(ContainsFocus);
                if (Visible) Activate();
            }
        }

        private bool ShouldShowClickThroughEar =>
            !IsDisposed && !Disposing && Visible && WindowState == FormWindowState.Normal &&
            !IsEdgeDocked && !isRolling && !interactingWithBounds &&
            (EffectiveOpacity < 100 || IsClickThrough);

        internal void SyncClickThroughEar()
        {
            if (!ShouldShowClickThroughEar)
            {
                clickThroughEar?.HideTemporarily();
                return;
            }
            if (clickThroughEar == null || clickThroughEar.IsDisposed)
            {
                clickThroughEar = new ClickThroughEarForm(() =>
                {
                    bool next = !IsClickThrough;
                    SetClickThrough(next);
                    if (next)
                    {
                        string shortcut = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
                        string hint = string.IsNullOrEmpty(shortcut)
                            ? "便签已开启鼠标穿透，点击右上角小羊恢复"
                            : $"便签已开启鼠标穿透，点击右上角小羊或按 {shortcut} 恢复";
                        FloatingNotice.ShowNotice(hint, this);
                    }
                }, ClickThroughEarForm.NoteRightInset);
            }
            string keyLabel = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
            clickThroughEar.ApplyNoteTheme(Palette);
            clickThroughEar.UpdateState(IsClickThrough, keyLabel);
            clickThroughEar.Follow(this, Bounds);
        }

        private void RemoveClickThroughEar()
        {
            var ear = clickThroughEar;
            clickThroughEar = null;
            if (ear != null && !ear.IsDisposed) ear.Dispose();
        }

        private void LayoutChrome(float s)
        {
            int cy = (chromePanel.Height - closeBtn.Height) / 2;
            closeBtn.Location = new Point(chromePanel.Width - (int)Math.Round(1 * s) - closeBtn.Width, cy);
            moreBtn.Location = new Point(closeBtn.Left - moreBtn.Width, cy);
            button6.Location = new Point(moreBtn.Left - button6.Width, cy);
            button7.Location = new Point(button6.Left - button6.Width, cy);
            captionIcon.Location = new Point((int)Math.Round(5 * s), (chromePanel.Height - captionIcon.Height) / 2);
            PositionSaveStatus();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0 && IsPixelLayoutLocked)
            {
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == 0x02E0 && !changingWindowDpi && toolsOverlay != null)
            {
                var controls = new List<Control>();
                CollectLayoutControls(this, controls);
                foreach (var control in controls) control.SuspendLayout();
                changingWindowDpi = true;
                try
                {
                    base.WndProc(ref m);
                    ReconcileDpiLayout(DeviceDpi);
                }
                finally
                {
                    changingWindowDpi = false;
                    try
                    {
                        foreach (var control in controls)
                            if (!control.IsDisposed) control.ResumeLayout(true);
                        LayoutChrome(DeviceDpi / 96f);
                        RelayoutToolbar();
                        RestoreThemeSurface();
                    }
                    finally
                    {
                        if (IsHandleCreated && !IsDisposed)
                            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);
                    }
                }
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == MovingMessage) TrackEdgeDrag();
            if (m.Msg == ExitSizeMoveMessage) FinishEdgeDrag();
            if (m.Msg == CancelModeMessage) edgeDragStart = null;
            if (m.Msg == 0x84)
            {
                int lp = m.LParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                var pt = this.PointToClient(new Point(x, y));
                int b = Math.Max(this.Padding.Left, 4);
                bool l = pt.X <= b, r = pt.X >= this.ClientSize.Width - b;
                bool t = pt.Y <= b, bo = pt.Y >= this.ClientSize.Height - b;
                if (isCollapsed)
                {
                    if (l) m.Result = (IntPtr)10;
                    else if (r) m.Result = (IntPtr)11;
                    return;
                }
                if (l && t) m.Result = (IntPtr)13;
                else if (r && t) m.Result = (IntPtr)14;
                else if (l && bo) m.Result = (IntPtr)16;
                else if (r && bo) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10;
                else if (r) m.Result = (IntPtr)11;
                else if (t) m.Result = (IntPtr)12;
                else if (bo) m.Result = (IntPtr)15;
            }
        }

        private static void CollectLayoutControls(Control parent, List<Control> controls)
        {
            controls.Add(parent);
            foreach (Control child in parent.Controls) CollectLayoutControls(child, controls);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (currentTheme?.IsArtwork == true)
                ThemeArt.DrawArtwork(e.Graphics, ClientRectangle, currentTheme);
            else
                e.Graphics.Clear(BackColor);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int band = this.Padding.Top + (chromePanel != null && chromePanel.Visible ? chromePanel.Height : 0);
            if (band > 0)
            {
                var bandRect = new Rectangle(0, 0, this.ClientSize.Width, band);
                if (currentTheme?.IsArtwork == true)
                    ThemeArt.DrawArtworkBar(e.Graphics, bandRect, currentTheme, true, chromeFade);
                else
                {
                    using (var b = new SolidBrush(Blend(EffectiveToolsColor(), EffectiveChromeColor(), chromeFade)))
                        e.Graphics.FillRectangle(b, bandRect);
                }
            }
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, currentTheme, useNoteEdge: true);
        }

        private void BuildToolbar()
        {
            float s = DeviceDpi / 96f;
            toolbarPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = (int)Math.Round(ToolbarHeight * s),
                BackColor = toolbarColor
            };
            toolbarPanel.Paint += (s2, e2) =>
            {
                if (currentTheme?.IsArtwork == true)
                {
                    DrawArtworkAligned(e2.Graphics, toolbarPanel, toolbarPanel.ClientRectangle);
                    ThemeArt.DrawArtworkBar(e2.Graphics, toolbarPanel.ClientRectangle, currentTheme, false, chromeFade);
                }
                var p = DesktopPalette.For(Palette);
                using (var topPen = new Pen(p.NoteToolsRule))
                    e2.Graphics.DrawLine(topPen, 0, 0, toolbarPanel.Width, 0);
                if (button2 != null && todoButton != null)
                {
                    int divX = (button2.Right + todoButton.Left) / 2;
                    int divH = (int)Math.Round(12 * (DeviceDpi / 96f));
                    int divY = (toolbarPanel.Height - divH) / 2;
                    using (var divBrush = new SolidBrush(Color.FromArgb(77, p.Line)))
                        e2.Graphics.FillRectangle(divBrush, divX, divY, 1, divH);
                }
            };

            markButton = new ToolIconButton { IconId = "bold", FilledBold = true, AccessibleName = "标注重点" };
            markButton.Click += (sender, args) => MarkSelection();
            markButton.MouseUp += (sender, args) => { if (args.Button == MouseButtons.Right) ShowFormatting(); };

            button4 = new ToolIconButton { IconId = "strike", AccessibleName = "删除线" };
            button4.Click += button3_Click;

            button2 = new ToolIconButton { IconId = "bullet", AccessibleName = "项目符号" };
            button2.Click += button2_Click;
            button2.MouseUp += (sender, args) => { if (args.Button == MouseButtons.Right) ShowFormatting(); };

            todoButton = new ToolIconButton { IconId = "todo", AccessibleName = "待办清单" };
            todoButton.Click += TodoConvert_Click;

            button8 = new ToolIconButton { IconId = "scissors", AccessibleName = "截屏" };
            button8.Click += button9_Click;

            var ordered = new[] { markButton, button4, button2, todoButton, button8 };
            foreach (var b in ordered)
            {
                StyleToolButton(b, s);
                toolbarPanel.Controls.Add(b);
            }

            Controls.Add(toolbarPanel);
            RelayoutToolbar();
            toolbarPanel.SizeChanged += (s2, e2) =>
            {
                RelayoutToolbar();
                toolbarPanel.Invalidate();
            };

            int m = (int)Math.Round(5 * s);
            bodyPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(m, m, m, 0),
                BackColor = richTextBoxColor
            };
            bodyPanel.Paint += (s2, e2) =>
            {
                if (currentTheme?.IsArtwork == true)
                    DrawArtworkAligned(e2.Graphics, bodyPanel, e2.ClipRectangle);
            };
            richTextBox1.Dock = DockStyle.Fill;
            bodyPanel.Controls.Add(richTextBox1);
            Controls.Add(bodyPanel);
            bodyPanel.BringToFront();

            FitWidthToToolbar();
        }

        private int ToolbarNeededWidth()
        {
            var buttons = toolbarPanel.Controls.OfType<ToolIconButton>().ToArray();
            float scale = DeviceDpi / 96f;
            int divGap = (int)Math.Round(8 * scale);
            int w = 2 * CompactLayout.NoteToolbarMargin(scale) + Math.Max(0, buttons.Length - 1) * CompactLayout.NoteToolbarGap(scale) + divGap;
            foreach (var c in buttons) w += c.Width;
            return Math.Max(w + Padding.Horizontal, (int)Math.Round(CompactLayout.NoteMinWidth * scale));
        }

        private void UpdateToolbarVisibility()
        {
            if (toolbarPanel == null || toolbarPanel.IsDisposed) return;
            bool shouldShow = !isCollapsed && Width >= ToolbarNeededWidth() - 10;
            if (toolbarPanel.Visible != shouldShow) toolbarPanel.Visible = shouldShow;
        }

        private void RelayoutToolbar()
        {
            if (toolbarPanel == null || toolbarPanel.IsDisposed) return;
            var btns = toolbarPanel.Controls.OfType<ToolIconButton>().ToList();
            if (btns.Count == 0) return;

            int clientH = toolbarPanel.ClientSize.Height;
            float scale = DeviceDpi / 96f;
            int gap = CompactLayout.NoteToolbarGap(scale);
            int x = (int)Math.Round(2 * scale);
            int y = (clientH - btns[0].Height) / 2;
            for (int i = 0; i < btns.Count; i++)
            {
                var b = btns[i];
                b.Location = new Point(x, y);
                x += b.Width + gap;
                if (b == button2) x += (int)Math.Round(6 * scale);
            }
        }

        private void FitWidthToToolbar()
        {
            float s = DeviceDpi / 96f;
            toolbarPanel.PerformLayout();
            var wa = Screen.FromControl(this).WorkingArea;
            int minW = Math.Min((int)Math.Round(CompactLayout.NoteMinWidth * s), wa.Width);
            int minH = (int)Math.Round(CompactLayout.NoteMinHeight * s);
            this.MinimumSize = new Size(minW, minH);
            this.ClientSize = CompactLayout.DefaultNoteSize(s, wa.Size);
            expandedPixelHeight = Height;
        }

        private void StyleToolButton(ToolIconButton b, float s)
        {
            int size = (int)Math.Round(CompactLayout.NoteToolSize * s);
            b.Size = new Size(size, size);
            b.IconSize = 18;
            b.Margin = new Padding((int)Math.Round(1 * s));
            b.Click += (s2, e2) => richTextBox1.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            ((DocumentRichTextBox)richTextBox1).CompleteImeComposition();
            if (!DesktopSession.Exiting && (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.ApplicationExitCall || e.CloseReason == CloseReason.TaskManagerClosing))
            {
                foreach (var opened in Application.OpenForms.OfType<note>().ToArray())
                    if (!opened.SaveCurrentNoteSafe()) e.Cancel = true;
                DesktopSession.Remember();
                DesktopSession.Exiting = !e.Cancel;
            }
            if (!deleted && !SaveCurrentNoteSafe())
            {
                e.Cancel = true;
                Touch();
                ThemedDialog.ShowInfo("保存失败", "便签尚未保存，已保留此窗口。请检查笔记目录是否可写后重试。", this, Palette);
            }
            base.OnFormClosing(e);
            if (e.Cancel) DesktopSession.Exiting = false;
            if (!e.Cancel) UnregisterShutdownHandlers();
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            if (IsDisposed || shutdownHandlersRemoved) return;
            if (Environment.CurrentManagedThreadId != ownerThreadId)
            {
                try { BeginInvoke((Action)(() => OnSessionEnding(sender, e))); }
                catch (InvalidOperationException) { }
                return;
            }
            ((DocumentRichTextBox)richTextBox1).CompleteImeComposition();
            SaveCurrentNoteSafe();
        }

        private void OnProcessExit(object sender, EventArgs e) => SaveCurrentNoteSafe();
        private void OnApplicationExit(object sender, EventArgs e) => SaveCurrentNoteSafe();

        private void UnregisterShutdownHandlers()
        {
            if (shutdownHandlersRemoved) return;
            shutdownHandlersRemoved = true;
            idleTimer.Stop();
            idleTimer.Dispose();
            chromeAnimationTimer.Stop();
            chromeAnimationTimer.Dispose();
            rollTimer?.Stop();
            rollTimer?.Dispose();
            formats?.Dispose();
            formats = null;
            quickPanel?.Dispose();
            quickPanel = null;
            RemoveClickThroughEar();
            toolTip?.Dispose();
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            Application.ApplicationExit -= OnApplicationExit;

            if (autoSaveTimer != null)
            {
                autoSaveTimer.Stop();
                autoSaveTimer.Dispose();
            }
        }

        internal bool SaveCurrentNoteSafe()
        {
            if (Environment.CurrentManagedThreadId != ownerThreadId) return false;
            if (trace || deleted) return true;
            if (richTextBox1 == null || richTextBox1.IsDisposed) return true;
            if (colorPreview != null) PreviewInk(null);
            if (((DocumentRichTextBox)richTextBox1).ImeComposing) return false;
            if (!hasUnsavedChanges && !richTextBox1.Modified && !metadataDirty) return true;

            try
            {
                bool firstSave = string.IsNullOrEmpty(currentFileName);
                if (firstSave && string.IsNullOrWhiteSpace(richTextBox1.Text)
                    && NoteImages.PictureBoxes(richTextBox1).Count == 0)
                {
                    hasUnsavedChanges = false;
                    richTextBox1.Modified = false;
                    metadataDirty = false;
                    previewThemeDirty = false;
                    saveErrorShown = false;
                    SetSaveStatus("");
                    return true;
                }

                string fileName = firstSave
                    ? DateTime.Now.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N") + ".rtf"
                    : currentFileName;
                string path = Path.GetFullPath(Path.Combine(notePath, fileName));
                bool previewChanged = firstSave || hasUnsavedChanges || richTextBox1.Modified || !File.Exists(path);
                bool refreshList = previewChanged || previewThemeDirty;
                if (previewChanged)
                {
                    Storage.Write(path, temp => richTextBox1.SaveFile(temp, RichTextBoxStreamType.RichText));
                    if (!firstSave)
                    {
                        try { NoteLocalHistory.CaptureAfterSave(path); }
                        catch (Exception err) { Program.LogError(err); }
                    }
                    if (firstSave)
                    {
                        currentFileName = fileName;
                        metadataDirty = true;
                    }
                    RememberPictureLayout(path);
                    if (emphasis.Any) metadataDirty = true;
                }
                if (metadataDirty)
                    Storage.WriteText(path + ".meta.json", Newtonsoft.Json.JsonConvert.SerializeObject(CurrentMetadata()));
                hasUnsavedChanges = false;
                richTextBox1.Modified = false;
                metadataDirty = false;
                previewThemeDirty = false;
                saveErrorShown = false;
                savedStatusUntil = DateTime.UtcNow.AddSeconds(4);
                SetSaveStatus("已保存");
                ScheduleSave();
                DesktopSession.Remember();
                if (previewChanged)
                {
                    try { NoteIndex.UpdateFromText(path, richTextBox1); }
                    catch (Exception error) { Program.LogError(error); }
                }
                if (refreshList) Storage.NotifyNotesChanged();
                return true;
            }
            catch (Exception ex)
            {
                if (!saveErrorShown) Program.LogError(ex);
                saveErrorShown = true;
                SetSaveStatus("保存失败");
                ScheduleSave();
                return false;
            }
        }

        private void button9_Click(object sender, EventArgs e)
        {
            var screenshotForm = ScreenshotHelper.CaptureInteractive(InitConfig.GetConfigValue("imagesPath"), trace);
            if (screenshotForm != null && !screenshotForm.Visible) screenshotForm.Show();
        }

        private void button7_Click(object sender, EventArgs e) => Program.AppContext.AddNewForm();

        private void button8_Click(object sender, EventArgs e)
        {
            SetPinned(!TopMost);
            SaveCurrentNoteSafe();
        }

        private void SetPinned(bool pinned)
        {
            if (TopMost != pinned)
            {
                TopMost = pinned;
                metadataDirty = true;
            }
            if (button7 != null) button7.Selected = pinned;
            SyncClickThroughEar();
        }

        public void SetText(string text)
        {
            emphasis.Dispose();
            richTextBox1.Text = text;
            hasUnsavedChanges = true;
        }
    }
}
