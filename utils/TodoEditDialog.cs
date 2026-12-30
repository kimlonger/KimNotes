using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF TodoEditorWindow：316x456（新增）/476（编辑）/262（仅设提醒）无边框圆角窗。
    /// 支持 ShowBeside 非模态停靠，以及 ShowDialog 模态调用；内置优先级切换、1x4 快捷提醒、统一 Schedule Card 与无弹窗校验。
    /// </summary>
    internal class TodoEditDialog : AppWindow
    {
        private static readonly Dictionary<int, TodoEditDialog> openEditDialogs = new Dictionary<int, TodoEditDialog>();
        private static TodoEditDialog openAddDialog;

        private readonly bool timeOnly;
        private readonly bool editMode;
        private readonly NoteTheme th;
        private readonly DesktopPalette palette;

        private Panel chromeBar;
        private TextBox txtContent;
        private Label contentPlaceholder;
        private Panel contentFrame;
        private Label lblCreated, lblPriority, lblTime, lblSummary, lblTip;
        private PriorityButton[] priorityBtns;
        private PresetButton[] presets;
        private Panel scheduleCard;
        private ReminderField dateField, timeField;
        private Button repeatBox;
        private ThemedMenu repeatMenu;
        private RepeatRule repeatValue;
        private Label lblDate, lblClock, lblRepeat;
        private bool layoutReady;
        private string tipText;
        private ActionButton btnOk, btnCancel;

        private int picked; // 0=稍后 1=明天 2=不提醒 3=自定义
        private bool syncing;
        private bool modeless;
        private int editingId;
        private DateTime? originalCreated;
        private string baselineText;
        private DateTime? baselineDue;
        private RepeatRule baselineRepeat;
        private TodoPriority baselinePriority;
        private bool concurrentChecked;

        private Font fBase, fSmall, fInput, fBold;
        private readonly List<Font> ownedFonts = new List<Font>();

        protected override int CornerRadius => 8;
        internal TodoPriority Priority { get; set; } = TodoPriority.Normal;
        internal int EditingId
        {
            get => editingId;
            set => editingId = value;
        }

        private Font OwnFont(Font font) { ownedFonts.Add(font); return font; }

        public string TodoText => txtContent != null ? txtContent.Text.Trim() : "";

        public DateTime? Due
        {
            get
            {
                if (picked == 2) return null;
                var d = dateField.Value.Date;
                var t = timeField.Value;
                return d.Add(new TimeSpan(t.Hour, t.Minute, 0));
            }
        }

        public RepeatRule Repeat => Due.HasValue ? repeatValue : RepeatRule.None;

        public void SetRepeat(RepeatRule rule)
        {
            repeatValue = Enum.IsDefined(typeof(RepeatRule), rule) ? rule : RepeatRule.None;
            if (repeatBox != null) repeatBox.Text = RepeatText(repeatValue) + "  ▾";
        }

        private static string RepeatText(RepeatRule rule) =>
            rule == RepeatRule.Weekdays ? "工作日（周一至周五）" :
            rule == RepeatRule.Weekly ? "每周（所选日期）" :
            rule == RepeatRule.Monthly ? "每月" :
            TodoStore.RepeatLabel(rule);

        public TodoEditDialog(string initialText, bool fromSelection) : this(initialText, fromSelection, false, null) { }
        public TodoEditDialog(DateTime? currentDue) : this(null, false, true, currentDue) { }
        public TodoEditDialog(string initialText, DateTime? currentDue) : this(initialText, false, false, currentDue, true) { }

        private TodoEditDialog(string initialText, bool fromSelection, bool timeOnly, DateTime? currentDue, bool editMode = false)
        {
            this.timeOnly = timeOnly;
            this.editMode = editMode;
            th = NoteTheme.Current();
            palette = DesktopPalette.For(th);

            fBase = OwnFont(new Font("Microsoft YaHei UI", 8.8f));
            fSmall = OwnFont(new Font("Microsoft YaHei UI", 8f));
            fInput = OwnFont(new Font("Microsoft YaHei UI", 9.5f));
            fBold = OwnFont(new Font("Microsoft YaHei UI", 9f, FontStyle.Bold));

            Priority = editMode || timeOnly ? TodoPriority.Normal : InitConfig.TodoDefaultPriority;
            baselineText = (initialText ?? "").Trim();
            baselineDue = currentDue;
            baselinePriority = Priority;

            BackColor = palette.Surface;
            ForeColor = palette.Ink;
            Font = fBase;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScroll = false;
            AutoScaleMode = AutoScaleMode.None;
            Padding = new Padding((int)Math.Round(5 * S));

            int h = timeOnly ? CompactLayout.ReminderHeight : (editMode ? CompactLayout.EditorEditHeight : CompactLayout.EditorHeight);
            ClientSize = new Size((int)Math.Round(CompactLayout.EditorWidth * S), (int)Math.Round(h * S));

            Text = timeOnly ? "设置提醒" : (editMode ? "编辑待办" : (fromSelection ? "转待办" : "新增待办"));
            Icon = FormChrome.AppIcon;
            chromeBar = FormChrome.ApplyStandardHeader(this, Text, th, showIcon: true, logicalHeight: FormChrome.HeaderHeight, drawBottomRule: false);

            BuildBody(initialText, fromSelection, currentDue);
            layoutReady = true;
            Resize += (s, e) => LayoutBody();

            int initialPreset;
            if (currentDue.HasValue) initialPreset = 3;
            else if (editMode) initialPreset = 2;
            else if (timeOnly) initialPreset = 0;
            else initialPreset = InitConfig.TodoDefaultReminderDisabled ? 2 : 0;

            ApplyPreset(initialPreset, currentDue);
            LayoutBody();
            UpdateSummary();
            if (txtContent != null)
            {
                txtContent.Focus();
                txtContent.Select(txtContent.TextLength, 0);
            }
        }

        internal void PrepareForEdit(TodoItem item)
        {
            if (item == null) return;
            editingId = item.Id;
            originalCreated = item.Created;
            Priority = item.Priority;
            baselineText = (item.Text ?? "").Trim();
            baselineDue = item.Due;
            baselineRepeat = item.Repeat;
            baselinePriority = item.Priority;
            UpdatePriorityButtons();
            if (lblCreated != null)
            {
                lblCreated.Text = "创建于 " + item.Created.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
                lblCreated.Visible = true;
            }
            LayoutBody();
        }

        internal bool ShowBeside(Form anchor, Action<TodoEditDialog> onCommitted = null)
        {
            if (editMode && editingId > 0 && openEditDialogs.TryGetValue(editingId, out var existingEdit) && !existingEdit.IsDisposed)
            {
                existingEdit.WindowState = FormWindowState.Normal;
                existingEdit.Activate();
                existingEdit.BringToFront();
                Dispose();
                return true;
            }
            if (!editMode && !timeOnly && openAddDialog != null && !openAddDialog.IsDisposed)
            {
                string incoming = TodoText;
                if (!string.IsNullOrEmpty(incoming))
                {
                    openAddDialog.SetDraftText(incoming);
                }
                openAddDialog.WindowState = FormWindowState.Normal;
                openAddDialog.Activate();
                openAddDialog.BringToFront();
                Dispose();
                return true;
            }

            modeless = true;
            if (onCommitted != null)
            {
                FormClosed += (s, e) =>
                {
                    if (DialogResult == DialogResult.OK) onCommitted(this);
                };
            }

            if (editMode && editingId > 0)
            {
                openEditDialogs[editingId] = this;
                FormClosed += (s, e) =>
                {
                    if (openEditDialogs.TryGetValue(editingId, out var cur) && ReferenceEquals(cur, this))
                        openEditDialogs.Remove(editingId);
                };
            }
            else if (!editMode && !timeOnly)
            {
                openAddDialog = this;
                FormClosed += (s, e) =>
                {
                    if (ReferenceEquals(openAddDialog, this)) openAddDialog = null;
                };
            }

            Rectangle wa = anchor != null && !anchor.IsDisposed && anchor.Visible
                ? Screen.FromControl(anchor).WorkingArea
                : Screen.FromPoint(Cursor.Position).WorkingArea;

            int gap = (int)Math.Round(12 * S);
            int x, y;
            if (anchor != null && !anchor.IsDisposed && anchor.Visible)
            {
                if (!editMode && !timeOnly)
                {
                    x = anchor.Right + gap;
                    if (x + Width > wa.Right - 4) x = anchor.Left - gap - Width;
                    x = Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4));
                    y = Math.Max(wa.Top + 4, Math.Min(anchor.Top, wa.Bottom - Height - 4));
                }
                else
                {
                    x = Math.Max(wa.Left + 4, Math.Min(anchor.Left + (anchor.Width - Width) / 2, wa.Right - Width - 4));
                    y = Math.Max(wa.Top + 4, Math.Min(anchor.Top + (anchor.Height - Height) / 2, wa.Bottom - Height - 4));
                }
                TopMost = anchor.TopMost;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(x, y);
                Show(anchor);
            }
            else
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
                Show();
            }
            Activate();
            txtContent?.Focus();
            return true;
        }

        private void SetDraftText(string text)
        {
            if (txtContent == null) return;
            txtContent.Text = (text ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            txtContent.Select(txtContent.TextLength, 0);
            UpdatePlaceholder();
        }

        private void BuildBody(string initialText, bool fromSelection, DateTime? currentDue)
        {
            if (!timeOnly)
            {
                if (editMode)
                {
                    lblCreated = new Label
                    {
                        AutoSize = false,
                        ForeColor = palette.SettingsMuted,
                        Font = fSmall,
                        Text = originalCreated.HasValue
                            ? "创建于 " + originalCreated.Value.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture)
                            : "",
                        Visible = originalCreated.HasValue
                    };
                    Controls.Add(lblCreated);
                }

                contentFrame = new Panel { BackColor = palette.Surface };
                contentFrame.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    var box = new Rectangle(0, 0, contentFrame.Width - 1, contentFrame.Height - 1);
                    using (var path = TodoListForm.Rounded(box, (int)Math.Round(9 * S)))
                    using (var brush = new SolidBrush(palette.Field))
                    using (var pen = new Pen(txtContent.ContainsFocus ? palette.Accent : palette.Line))
                    {
                        e.Graphics.FillPath(brush, path);
                        e.Graphics.DrawPath(pen, path);
                    }
                };
                txtContent = new TextBox
                {
                    Multiline = true,
                    WordWrap = true,
                    AcceptsReturn = true,
                    ScrollBars = ScrollBars.Vertical,
                    BorderStyle = BorderStyle.None,
                    Font = fInput,
                    BackColor = palette.Field,
                    ForeColor = palette.Ink,
                    Text = (initialText ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                    TabIndex = 0
                };
                contentPlaceholder = new Label
                {
                    Text = "要做什么？",
                    Font = fInput,
                    ForeColor = palette.SettingsMuted,
                    BackColor = palette.Field,
                    AutoSize = true,
                    Cursor = Cursors.IBeam
                };
                contentPlaceholder.Click += (s, e) => txtContent.Focus();
                txtContent.GotFocus += (s, e) => { contentFrame.Invalidate(); UpdatePlaceholder(); };
                txtContent.LostFocus += (s, e) => { contentFrame.Invalidate(); UpdatePlaceholder(); };
                txtContent.TextChanged += (s, e) => { UpdatePlaceholder(); ClearInlineError(); };
                contentFrame.Controls.Add(txtContent);
                contentFrame.Controls.Add(contentPlaceholder);
                contentPlaceholder.BringToFront();
                Controls.Add(contentFrame);
                UpdatePlaceholder();

                lblPriority = new Label { Text = "优先级", AutoSize = true, ForeColor = palette.SettingsMuted, Font = fSmall };
                Controls.Add(lblPriority);
                var pLabels = new[] { (TodoPriority.Normal, "普通"), (TodoPriority.Important, "重要"), (TodoPriority.Urgent, "紧急") };
                priorityBtns = new PriorityButton[pLabels.Length];
                for (int i = 0; i < pLabels.Length; i++)
                {
                    var entry = pLabels[i];
                    var btn = new PriorityButton(this, entry.Item1, entry.Item2, fSmall);
                    btn.Click += (s, e) =>
                    {
                        Priority = entry.Item1;
                        UpdatePriorityButtons();
                    };
                    priorityBtns[i] = btn;
                    Controls.Add(btn);
                }
                UpdatePriorityButtons();
            }

            lblTime = new Label { Text = "提醒", AutoSize = true, ForeColor = palette.SettingsMuted, Font = fSmall };
            lblSummary = new Label
            {
                AutoSize = false,
                ForeColor = palette.Accent,
                Font = fSmall,
                TextAlign = ContentAlignment.MiddleRight
            };
            Controls.Add(lblTime);
            Controls.Add(lblSummary);

            var names = new[] { "稍后", "明天", "不提醒", "自定义" };
            presets = new PresetButton[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int idx = i;
                var b = new PresetButton(this, names[i], fSmall);
                b.Click += (s, e) => ApplyPreset(idx, null);
                presets[i] = b;
                Controls.Add(b);
            }

            scheduleCard = new Panel { BackColor = palette.Surface };
            scheduleCard.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, scheduleCard.Width - 1, scheduleCard.Height - 1);
                using (var path = TodoListForm.Rounded(box, (int)Math.Round(9 * S)))
                using (var fill = new SolidBrush(picked == 2 ? palette.Surface : palette.Field))
                using (var pen = new Pen(palette.Line))
                {
                    e.Graphics.FillPath(fill, path);
                    e.Graphics.DrawPath(pen, path);
                }
                int sepY = dateField.Bottom + (int)Math.Round(8 * S);
                using (var sep = new Pen(palette.Line))
                    e.Graphics.DrawLine(sep, (int)Math.Round(10 * S), sepY, scheduleCard.Width - (int)Math.Round(10 * S), sepY);
            };
            Controls.Add(scheduleCard);

            lblDate = new Label { Text = "日期", AutoSize = true, ForeColor = palette.SettingsMuted, BackColor = palette.Field, Font = fSmall };
            lblClock = new Label { Text = "时间", AutoSize = true, ForeColor = palette.SettingsMuted, BackColor = palette.Field, Font = fSmall };
            dateField = new ReminderField(true, th);
            timeField = new ReminderField(false, th);
            dateField.ValueChanged += (s, e) => { SelectCustomPreset(); UpdateSummary(); ClearInlineError(); };
            timeField.ValueChanged += (s, e) => { SelectCustomPreset(); UpdateSummary(); ClearInlineError(); };

            lblRepeat = new Label { Text = "重复", AutoSize = true, ForeColor = palette.SettingsMuted, BackColor = palette.Field, Font = fSmall };
            repeatBox = new Button
            {
                FlatStyle = FlatStyle.Flat,
                Font = fSmall,
                Cursor = Cursors.Hand,
                BackColor = palette.Field,
                ForeColor = palette.Ink,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "提醒重复方式"
            };
            repeatBox.FlatAppearance.BorderSize = 0;
            repeatBox.FlatAppearance.MouseOverBackColor = palette.Tint;
            repeatMenu = new ThemedMenu(() => th, checks: true);
            foreach (RepeatRule rule in Enum.GetValues(typeof(RepeatRule)))
            {
                var choice = rule;
                var mi = new ToolStripMenuItem(RepeatText(rule), null, (s, e) => SetRepeat(choice)) { Tag = rule };
                repeatMenu.Items.Add(mi);
            }
            repeatBox.Click += (s, e) =>
            {
                foreach (ToolStripMenuItem item in repeatMenu.Items) item.Checked = (RepeatRule)item.Tag == repeatValue;
                repeatMenu.Show(repeatBox, new Point(0, repeatBox.Height));
            };
            SetRepeat(RepeatRule.None);

            scheduleCard.Controls.AddRange(new Control[] { lblDate, lblClock, dateField, timeField, lblRepeat, repeatBox });

            tipText = timeOnly
                ? "到点会弹出置顶提醒"
                : (fromSelection ? "已带入选中文字，原便签保留" : "Ctrl+Enter 快速提交");
            lblTip = new Label
            {
                AutoSize = false,
                ForeColor = palette.SettingsMuted,
                Font = fSmall,
                Text = tipText,
                TabStop = false
            };
            Controls.Add(lblTip);

            btnCancel = new ActionButton(this, "取消", false, fBase, () =>
            {
                DialogResult = DialogResult.Cancel;
                if (modeless) Close();
            });
            btnOk = new ActionButton(this, timeOnly || editMode ? "保存" : "加入待办", true, fBold, Submit);

            Controls.Add(btnCancel);
            Controls.Add(btnOk);
            if (timeOnly) AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void ClearInlineError()
        {
            if (lblTip == null) return;
            lblTip.Text = tipText;
            lblTip.ForeColor = palette.SettingsMuted;
        }

        private void ShowInlineError(string msg)
        {
            if (lblTip == null) return;
            lblTip.Text = msg;
            lblTip.ForeColor = palette.Danger;
        }

        private void Submit()
        {
            if (picked != 2 && (!dateField.Commit() || !timeField.Commit()))
            {
                ShowInlineError("请填写有效日期（年-月-日）和 24 小时时间。");
                DialogResult = DialogResult.None;
                return;
            }
            if (!timeOnly && string.IsNullOrWhiteSpace(txtContent.Text))
            {
                ShowInlineError("请输入待办内容。");
                DialogResult = DialogResult.None;
                txtContent?.Focus();
                return;
            }
            if (editMode && editingId > 0)
            {
                var current = TodoStore.Find(editingId);
                if (current == null || current.DeletedAt.HasValue)
                {
                    ShowInlineError("该待办已被删除，无法保存。");
                    DialogResult = DialogResult.None;
                    return;
                }
                bool changedExternally = !string.Equals((current.Text ?? "").Trim(), baselineText, StringComparison.Ordinal) ||
                    current.Due != baselineDue || current.Repeat != baselineRepeat || current.Priority != baselinePriority;
                if (changedExternally && !concurrentChecked)
                {
                    bool overwrite = ThemedDialog.Confirm(this, "内容已变更",
                        "这条待办在打开编辑后已被其他操作更新。确定以当前修改覆盖吗？",
                        confirmLabel: "覆盖保存", destructive: false, cancelLabel: "取消", theme: th);
                    if (!overwrite)
                    {
                        DialogResult = DialogResult.None;
                        return;
                    }
                    concurrentChecked = true;
                }
            }
            DialogResult = DialogResult.OK;
            if (modeless) Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                if (modeless) Close();
                else Close();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Enter))
            {
                Submit();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdatePlaceholder()
        {
            if (contentPlaceholder != null && txtContent != null)
                contentPlaceholder.Visible = txtContent.TextLength == 0;
        }

        private void ApplyPreset(int idx, DateTime? currentDue)
        {
            picked = idx;
            syncing = true;
            try
            {
                DateTime v = currentDue ?? PresetDue(idx) ?? CustomDueFallback();
                dateField.Value = timeField.Value = v;
                dateField.SyncText();
                timeField.SyncText();
            }
            finally { syncing = false; }

            bool enableSchedule = idx != 2;
            dateField.Enabled = timeField.Enabled = repeatBox.Enabled = enableSchedule;
            lblDate.ForeColor = lblClock.ForeColor = lblRepeat.ForeColor = enableSchedule ? palette.SettingsMuted : Color.FromArgb(140, palette.SettingsMuted);
            repeatBox.BackColor = enableSchedule ? palette.Field : palette.Surface;
            repeatBox.ForeColor = enableSchedule ? palette.Ink : palette.SettingsMuted;
            lblDate.BackColor = lblClock.BackColor = lblRepeat.BackColor = enableSchedule ? palette.Field : palette.Surface;
            scheduleCard.Invalidate();

            ClearInlineError();
            UpdatePresetButtons();
            UpdateSummary();
        }

        private void SelectCustomPreset()
        {
            if (syncing || picked == 3) return;
            picked = 3;
            UpdatePresetButtons();
        }

        private void UpdatePriorityButtons()
        {
            if (priorityBtns == null) return;
            foreach (var btn in priorityBtns) btn.Invalidate();
        }

        private void UpdatePresetButtons()
        {
            for (int i = 0; i < presets.Length; i++) presets[i].Selected = (i == picked);
        }

        private void UpdateSummary()
        {
            if (lblSummary == null) return;
            if (picked == 2 || !Due.HasValue)
            {
                lblSummary.Text = "不提醒";
                lblSummary.ForeColor = palette.SettingsMuted;
                return;
            }
            DateTime d = Due.Value;
            lblSummary.ForeColor = d <= DateTime.Now ? palette.Danger : palette.Accent;
            if (d.Date == DateTime.Today) lblSummary.Text = "今天 " + d.ToString("HH:mm", CultureInfo.InvariantCulture);
            else if (d.Date == DateTime.Today.AddDays(1)) lblSummary.Text = "明天 " + d.ToString("HH:mm", CultureInfo.InvariantCulture);
            else if (d.Year == DateTime.Today.Year) lblSummary.Text = d.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
            else lblSummary.Text = d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private DateTime? PresetDue(int idx)
        {
            if (idx == 0)
            {
                int mins = Math.Max(5, InitConfig.TodoDefaultReminderMinutes);
                DateTime now = DateTime.Now;
                DateTime cap = now.Date.AddHours(23).AddMinutes(59);
                DateTime candidate = now.AddMinutes(mins);
                candidate = new DateTime(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, candidate.Minute, 0);
                return candidate > cap ? cap : candidate;
            }
            if (idx == 1)
            {
                DateTime tomorrow = DateTime.Today.AddDays(1);
                if (TimeSpan.TryParseExact(InitConfig.TodoTomorrowTime, "hh\\:mm", CultureInfo.InvariantCulture, out var ts))
                    return tomorrow.Add(ts);
                return tomorrow.AddHours(9).AddMinutes(30);
            }
            return null;
        }

        private DateTime CustomDueFallback()
        {
            if (dateField != null && timeField != null)
                return dateField.Value.Date.AddHours(timeField.Value.Hour).AddMinutes(timeField.Value.Minute);
            return DateTime.Today.AddHours(18);
        }

        private float S => IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;

        protected override void PrepareDpiFrame()
        {
            if (layoutReady)
            {
                Padding = new Padding((int)Math.Round(5 * S));
                LayoutBody();
            }
            base.PrepareDpiFrame();
        }

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, th);
        }

        private void LayoutBody()
        {
            if (!layoutReady) return;
            int pad = (int)Math.Round(16 * S);
            int wide = ClientSize.Width - pad * 2;
            int x = pad;
            int y = (chromeBar != null ? chromeBar.Bottom : 0) + (int)Math.Round(10 * S);

            if (!timeOnly)
            {
                if (editMode && lblCreated != null && lblCreated.Visible)
                {
                    lblCreated.SetBounds(x, y, wide, (int)Math.Round(16 * S));
                    y = lblCreated.Bottom + (int)Math.Round(4 * S);
                }

                contentFrame.Bounds = new Rectangle(x, y, wide, (int)Math.Round(108 * S));
                int txtPad = (int)Math.Round(10 * S);
                txtContent.Bounds = new Rectangle(txtPad, txtPad, wide - txtPad * 2, contentFrame.Height - txtPad * 2);
                if (contentPlaceholder != null) contentPlaceholder.Location = new Point(txtPad + 1, txtPad);
                y = contentFrame.Bottom + (int)Math.Round(10 * S);

                lblPriority.Location = new Point(x, y + (int)Math.Round(5 * S));
                int pLeft = x + (int)Math.Round(50 * S);
                int pGap = (int)Math.Round(6 * S);
                int pWidth = (wide - (pLeft - x) - pGap * 2) / 3;
                int pH = (int)Math.Round(26 * S);
                for (int i = 0; i < priorityBtns.Length; i++)
                    priorityBtns[i].SetBounds(pLeft + i * (pWidth + pGap), y, i == 2 ? (x + wide - (pLeft + 2 * (pWidth + pGap))) : pWidth, pH);
                y += pH + (int)Math.Round(12 * S);
            }

            lblTime.Location = new Point(x, y);
            lblSummary.SetBounds(x + (int)Math.Round(44 * S), y, Math.Max(40, wide - (int)Math.Round(44 * S)), lblTime.Height);
            y = lblTime.Bottom + (int)Math.Round(6 * S);

            int preGap = (int)Math.Round(6 * S);
            int preW = (wide - preGap * 3) / 4;
            int preH = (int)Math.Round(28 * S);
            for (int i = 0; i < presets.Length; i++)
                presets[i].SetBounds(x + i * (preW + preGap), y, i == 3 ? (x + wide - (x + 3 * (preW + preGap))) : preW, preH);
            y += preH + (int)Math.Round(8 * S);

            int cardPad = (int)Math.Round(10 * S);
            int innerW = wide - cardPad * 2;
            int fieldGap = (int)Math.Round(8 * S);
            int colW = (innerW - fieldGap) / 2;
            lblDate.Location = new Point(cardPad, (int)Math.Round(8 * S));
            lblClock.Location = new Point(cardPad + colW + fieldGap, (int)Math.Round(8 * S));
            int fieldY = lblDate.Bottom + (int)Math.Round(4 * S);
            dateField.SetBounds(cardPad, fieldY, colW, (int)Math.Round(30 * S));
            timeField.SetBounds(cardPad + colW + fieldGap, fieldY, innerW - colW - fieldGap, (int)Math.Round(30 * S));

            int repeatY = dateField.Bottom + (int)Math.Round(14 * S);
            lblRepeat.Location = new Point(cardPad, repeatY + (int)Math.Round(5 * S));
            repeatBox.SetBounds(cardPad + (int)Math.Round(44 * S), repeatY, innerW - (int)Math.Round(44 * S), (int)Math.Round(26 * S));

            scheduleCard.SetBounds(x, y, wide, repeatBox.Bottom + (int)Math.Round(8 * S));
            y = scheduleCard.Bottom + (int)Math.Round(6 * S);

            lblTip.SetBounds(x, y, wide, Math.Max(lblTip.Font.Height + 2, (int)Math.Round(18 * S)));
            y = lblTip.Bottom + (int)Math.Round(8 * S);

            int btnH = (int)Math.Round(32 * S);
            int btnGap = (int)Math.Round(8 * S);
            int minH = y + btnH + pad;
            MinimumSize = new Size((int)Math.Round(CompactLayout.EditorWidth * S), minH);
            int btnY = Math.Max(y, ClientSize.Height - pad - btnH);
            int cancelW = (wide - btnGap) * 38 / 100;
            int okW = wide - btnGap - cancelW;
            btnCancel.SetBounds(x, btnY, cancelW, btnH);
            btnOk.SetBounds(btnCancel.Right + btnGap, btnY, okW, btnH);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0 && !IsPixelLayoutLocked && layoutReady) MinimumSize = Size.Empty;
            base.WndProc(ref m);
            if (m.Msg != 0x84) return;
            long lp = m.LParam.ToInt64();
            var point = new Point(unchecked((short)(lp & 0xffff)), unchecked((short)((lp >> 16) & 0xffff)));
            int hit = FormChrome.HitTest(this, PointToClient(point), Math.Max(Padding.Left, 4));
            if (hit != 0) m.Result = (IntPtr)hit;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                repeatMenu?.Dispose();
                foreach (var font in ownedFonts) font.Dispose();
                ownedFonts.Clear();
            }
        }

        private sealed class PriorityButton : Control
        {
            private readonly TodoEditDialog owner;
            private readonly TodoPriority level;
            private bool hover;

            internal PriorityButton(TodoEditDialog owner, TodoPriority level, string text, Font font)
            {
                this.owner = owner;
                this.level = level;
                Text = text;
                Font = font;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = owner.palette;
                bool active = owner.Priority == level;
                Color bg, border, fg;
                if (active)
                {
                    if (level == TodoPriority.Urgent)
                    {
                        bg = p.DangerTint; border = p.Danger; fg = p.Danger;
                    }
                    else if (level == TodoPriority.Important)
                    {
                        bg = p.CautionTint; border = p.Caution; fg = p.Caution;
                    }
                    else
                    {
                        bg = p.Tint; border = p.Accent; fg = p.Accent;
                    }
                }
                else
                {
                    bg = hover ? DesktopPalette.Over(p.Field, p.ToolHover) : p.Field;
                    border = p.Line;
                    fg = p.SettingsMuted;
                }
                e.Graphics.Clear(p.Surface);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int r = (int)Math.Round(7 * owner.S);
                using (var path = TodoListForm.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), r))
                {
                    using (var fill = new SolidBrush(bg)) e.Graphics.FillPath(fill, path);
                    using (var pen = new Pen(border)) e.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class PresetButton : Control
        {
            private readonly TodoEditDialog owner;
            private bool hover, selected;

            internal bool Selected
            {
                get => selected;
                set { if (selected == value) return; selected = value; Invalidate(); }
            }

            internal PresetButton(TodoEditDialog owner, string text, Font font)
            {
                this.owner = owner;
                Text = text;
                Font = font;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = owner.palette;
                Color bg = selected ? p.Tint : hover ? DesktopPalette.Over(p.Field, p.ToolHover) : p.Field;
                Color border = selected ? p.Accent : p.Line;
                Color fg = selected ? p.Accent : p.Ink;
                e.Graphics.Clear(p.Surface);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int r = (int)Math.Round(7 * owner.S);
                using (var path = TodoListForm.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), r))
                {
                    using (var fill = new SolidBrush(bg)) e.Graphics.FillPath(fill, path);
                    using (var pen = new Pen(border)) e.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class ActionButton : Button
        {
            private readonly TodoEditDialog owner;
            private readonly bool primary;
            private readonly Action action;
            private bool hover, pressed;

            internal ActionButton(TodoEditDialog owner, string text, bool primary, Font font, Action action)
            {
                this.owner = owner;
                this.primary = primary;
                this.action = action;
                Text = text;
                Font = font;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; pressed = false; Invalidate(); };
                MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
                MouseUp += (s, e) => { pressed = false; Invalidate(); };
                Click += (s, e) => this.action?.Invoke();
            }

            protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(owner.palette.Surface);

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = owner.palette;
                Color bg, border, fg;
                if (primary)
                {
                    bg = pressed ? DesktopPalette.Mix(p.Accent, Color.Black, 0.14f)
                        : hover ? DesktopPalette.Mix(p.Accent, Color.Black, 0.06f) : p.Accent;
                    border = bg;
                    fg = p.PrimaryInk;
                }
                else
                {
                    bg = pressed ? p.Tint : hover ? DesktopPalette.Over(p.Field, p.ToolHover) : p.Field;
                    border = p.Line;
                    fg = p.Ink;
                }
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int r = (int)Math.Round(8 * owner.S);
                using (var path = TodoListForm.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), r))
                {
                    using (var fill = new SolidBrush(bg)) e.Graphics.FillPath(fill, path);
                    if (!primary) using (var pen = new Pen(border)) e.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), fg, bg);
            }
        }
    }
}
