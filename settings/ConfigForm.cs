using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes.settings
{
    public partial class ConfigForm : AppWindow
    {
        private Panel chromeBar;
        private Panel sidebarPanel;
        private Panel contentHost;
        private Panel footerPanel;
        private NoteTheme currentTheme;
        private DesktopPalette palette;
        private SettingsDraft baseline, draft;

        private SettingsNavButton[] navButtons;
        private Panel[] pages;
        private int activePageIndex;
        private readonly ToolTip toolTip = new ToolTip { AutoPopDelay = 12000 };

        // Page 0: General
        private Panel generalPage;
        private SettingsCheckBox chkStartup, chkTaskbar, chkIncognito, chkNoteDock, chkTodoDock;
        private SettingsCheckBox chkRemPopup, chkRemSound;
        private SettingsDropdown ddlDefaultReminder;
        private TextBox txtCustomMinutes;
        private SettingsInputHost customMinutesBox;
        private Label lblReminderHint, lblCustomUnit;
        private SettingsSegmentBar segDefaultPriority;
        private SettingsGroupCard genAppCard, genTodoCard;

        // Page 1: Hotkeys
        private Panel hotkeyPage;
        private SettingsGroupCard hkCommonCard, hkImageCard;
        private readonly Dictionary<string, SettingsKeycapRow> hotkeyRows = new Dictionary<string, SettingsKeycapRow>(StringComparer.Ordinal);
        private string capturingKey;

        // Page 3: Storage
        private Panel storagePage;
        private SettingsGroupCard storageCard;
        private SettingsPathField fldNotesPath, fldTodosPath, fldImagesPath;
        private SettingsButton btnPickNotes, btnPickTodos, btnPickImages;
        private ToolIconButton btnOpenNotes, btnOpenTodos, btnOpenImages;
        private Label lblNotesErr, lblTodosErr, lblImagesErr;

        // Page 4 & 5: Changelog & About
        private Panel changelogPage, aboutPage;
        private SettingsSidebarLink btnSidebarHelp;
        private int sidebarDividerY = -1;
        private int sidebarHelpDividerY = -1;
        private SettingsGroupCard changelogCard, aboutCard;
        private SettingsBadgeLabel badgeCurrent;
        private SettingsButton btnChangelogMore, btnAboutWeb, btnAboutGuide, btnAboutCopyQq;
        private Label lblQqVal;
        private Timer aboutCopyTimer;

        // Footer
        private Label lblFooterStatus;
        private SettingsButton btnUndoDraft, btnResetDefaults, btnSaveDraft;
        private ThemedMenu resetMenu;

        private Font fTitle, fSection, fBase, fSmall, fBrand, fTagline, fHero;
        private bool syncingUi;

        protected override int CornerRadius => 12;

        public ConfigForm() : this(0) { }

        internal ConfigForm(int initialPage)
        {
            InitializeComponent();
            currentTheme = NoteTheme.Current();
            palette = DesktopPalette.For(currentTheme);

            fTitle = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            fSection = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold);
            fBase = new Font("Microsoft YaHei UI", 9f);
            fSmall = new Font("Microsoft YaHei UI", 8.2f);
            fBrand = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
            fTagline = new Font("Microsoft YaHei UI", 9.2f);
            fHero = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);

            baseline = SettingsDraft.Load();
            draft = baseline.Clone();

            BackColor = palette.SettingsSurface;
            ForeColor = palette.Ink;
            Font = fBase;
            Padding = new Padding(Dpi(5));
            MinimumSize = new Size(Dpi(CompactLayout.SettingsMinWidth), Dpi(CompactLayout.SettingsMinHeight));
            ClientSize = new Size(Dpi(CompactLayout.SettingsWidth), Dpi(CompactLayout.SettingsHeight));
            CenterOnScreen();

            chromeBar = FormChrome.ApplyStandardHeader(this, "设置", currentTheme,
                showIcon: true, logicalHeight: FormChrome.SettingsHeaderHeight, drawBottomRule: true);

            BuildShell();
            SwitchPage(Math.Max(0, Math.Min(pages.Length - 1, initialPage)));

            KeyPreview = true;
            KeyDown += ConfigForm_KeyDown;
            Deactivate += (s, e) => CancelShortcutCapture();
            FormClosing += ConfigForm_FormClosing;
            Disposed += (s, e) =>
            {
                Program.AppContext?.SetShortcutCapture(false);
                aboutCopyTimer?.Dispose();
                resetMenu?.Dispose();
                toolTip.Dispose();
                foreach (var f in new[] { fTitle, fSection, fBase, fSmall, fBrand, fTagline, fHero }) f?.Dispose();
            };
        }

        private int Dpi(int v) => (int)Math.Round(v * (IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor));

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        private void CenterOnScreen()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        }

        private void ConfigForm_Load(object sender, EventArgs e)
        {
            SyncAllUiFromDraft();
            ValidateAndRefreshStatus();
        }

        private void BuildShell()
        {
            sidebarPanel = new Panel { Dock = DockStyle.Left, Width = Dpi(178), BackColor = palette.SettingsSidebar };
            sidebarPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(palette.SettingsLine))
                {
                    e.Graphics.DrawLine(pen, sidebarPanel.Width - 1, 0, sidebarPanel.Width - 1, sidebarPanel.Height);
                    int ruleInset = Dpi(14);
                    int ruleRight = sidebarPanel.Width - ruleInset - 1;
                    if (sidebarDividerY > 0 && ruleRight > ruleInset)
                        e.Graphics.DrawLine(pen, ruleInset, sidebarDividerY, ruleRight, sidebarDividerY);
                    if (sidebarHelpDividerY > 0 && ruleRight > ruleInset)
                        e.Graphics.DrawLine(pen, ruleInset, sidebarHelpDividerY, ruleRight, sidebarHelpDividerY);
                }
            };

            var navSpecs = new[]
            {
                ("gear", "常规", "应用行为"),
                ("keyboard", "快捷键", "全局快捷操作"),
                ("typography", "便签样式", "默认样式与主题"),
                ("folder", "保存位置", "本地目录"),
                ("history", "更新记录", "版本迭代"),
                ("info", "关于", "关于小羊便签")
            };
            navButtons = new SettingsNavButton[navSpecs.Length];
            for (int i = 0; i < navSpecs.Length; i++)
            {
                int idx = i;
                var nb = new SettingsNavButton(navSpecs[i].Item1, navSpecs[i].Item2, navSpecs[i].Item3, palette);
                nb.Click += (s, e) => SwitchPage(idx);
                navButtons[i] = nb;
                sidebarPanel.Controls.Add(nb);
            }

            btnSidebarHelp = new SettingsSidebarLink("help", "使用帮助", "open-note", palette);
            toolTip.SetToolTip(btnSidebarHelp, "在官网查看各功能使用说明书");
            btnSidebarHelp.Click += (s, e) => OpenUrl("https://note.kimlulu.com/guide/");
            sidebarPanel.Controls.Add(btnSidebarHelp);

            sidebarPanel.Resize += (s, e) => LayoutSidebar();
            LayoutSidebar();

            contentHost = new Panel { Dock = DockStyle.Fill, BackColor = palette.SettingsSurface };

            footerPanel = new Panel { Dock = DockStyle.Bottom, Height = Dpi(52), BackColor = palette.SettingsSurface };
            footerPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(palette.SettingsLine))
                    e.Graphics.DrawLine(pen, 0, 0, footerPanel.Width, 0);
            };
            BuildFooter();

            BuildGeneralPage();
            BuildHotkeyPage();
            BuildStylePage();
            BuildStoragePage();
            BuildChangelogPage();
            BuildAboutPage();

            pages = new[] { generalPage, hotkeyPage, stylePage, storagePage, changelogPage, aboutPage };
            foreach (var p in pages)
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                contentHost.Controls.Add(p);
            }

            Controls.Add(contentHost);
            contentHost.Controls.Add(footerPanel);
            Controls.Add(sidebarPanel);
            footerPanel.SendToBack();
            contentHost.BringToFront();
            sidebarPanel.SendToBack();
            chromeBar.SendToBack();
        }

        private void LayoutSidebar()
        {
            if (sidebarPanel == null || navButtons == null) return;
            int padX = Dpi(8);
            int y = Dpi(10);
            int h = Dpi(36);
            int gap = Dpi(4);
            int w = Math.Max(40, sidebarPanel.Width - padX * 2 - 1);
            for (int i = 0; i < navButtons.Length; i++)
            {
                if (i == 4)
                {
                    sidebarDividerY = y + Dpi(5);
                    y += Dpi(12);
                }
                navButtons[i].SetBounds(padX, y, w, h);
                y += h + gap;
            }
            if (btnSidebarHelp != null)
            {
                int helpY = Math.Max(y + Dpi(10), sidebarPanel.Height - Dpi(46));
                sidebarHelpDividerY = helpY - Dpi(7);
                btnSidebarHelp.SetBounds(padX, helpY, w, Dpi(36));
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        private void ApplyScrollTheme(Control c)
        {
            if (c == null || !c.IsHandleCreated) return;
            try { SetWindowTheme(c.Handle, palette.Dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch { }
        }

        private Panel CreatePageHost()
        {
            var host = new Panel
            {
                AutoScroll = true,
                BackColor = palette.SettingsSurface,
                Padding = new Padding(0, 0, 0, Dpi(14))
            };
            host.HandleCreated += (s, e) => ApplyScrollTheme(host);
            return host;
        }

        private Label CreateSectionLabel(string text) => new Label
        {
            Text = text,
            AutoSize = false,
            Font = fSection,
            ForeColor = palette.Ink,
            BackColor = palette.SettingsSurface,
            TextAlign = ContentAlignment.MiddleLeft,
            Tag = "surface-heading"
        };

        private Label CreateRowTitle(string text) => new Label
        {
            Text = text,
            AutoSize = false,
            Font = fBase,
            ForeColor = palette.Ink,
            BackColor = palette.SettingsGroup,
            TextAlign = ContentAlignment.MiddleLeft,
            Tag = "group-title"
        };

        private void SwitchPage(int index)
        {
            CancelShortcutCapture();
            activePageIndex = index;
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = (i == index);
                navButtons[i].Selected = (i == index);
            }
            footerPanel.Visible = index < 4;
            footerPanel.SendToBack();
            if (pages[index] != null) pages[index].BringToFront();
            ValidateAndRefreshStatus();
        }

        // ================= Page 0: General =================
        private void BuildGeneralPage()
        {
            generalPage = CreatePageHost();
            var lblApp = CreateSectionLabel("应用行为");
            genAppCard = new SettingsGroupCard(palette);

            chkStartup = new SettingsCheckBox("开机启动", "登录 Windows 后自动启动小羊便签", palette);
            chkTaskbar = new SettingsCheckBox("显示任务栏图标", "开启后便签、待办和设置在任务栏显示图标", palette);
            chkIncognito = new SettingsCheckBox("无痕模式", "不将新增内容、贴图或历史快照写入磁盘", palette);
            chkNoteDock = new SettingsCheckBox("便签贴边", "拖到屏幕边缘时自动收起为窄标签", palette);
            chkTodoDock = new SettingsCheckBox("待办贴边", "待办清单拖到屏幕边缘并支持悬停预览", palette);

            chkStartup.CheckedChanged += (s, e) => { if (!syncingUi) { draft.Startup = chkStartup.Checked; OnDraftChanged(); } };
            chkTaskbar.CheckedChanged += (s, e) => { if (!syncingUi) { draft.ShowInTaskbar = chkTaskbar.Checked; OnDraftChanged(); } };
            chkIncognito.CheckedChanged += (s, e) => { if (!syncingUi) { draft.Incognito = chkIncognito.Checked; OnDraftChanged(); } };
            chkNoteDock.CheckedChanged += (s, e) => { if (!syncingUi) { draft.NoteEdgeDock = chkNoteDock.Checked; OnDraftChanged(); } };
            chkTodoDock.CheckedChanged += (s, e) => { if (!syncingUi) { draft.TodoEdgeDock = chkTodoDock.Checked; OnDraftChanged(); } };

            genAppCard.Controls.AddRange(new Control[] { chkStartup, chkTaskbar, chkIncognito, chkNoteDock, chkTodoDock });

            var lblTodo = CreateSectionLabel("待办");
            genTodoCard = new SettingsGroupCard(palette);

            var lblRemTitle = CreateRowTitle("提醒方式");
            chkRemPopup = new SettingsCheckBox("弹窗提醒", null, palette) { Compact = true };
            chkRemSound = new SettingsCheckBox("提示音", null, palette) { Compact = true };
            lblReminderHint = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.Danger,
                BackColor = palette.SettingsGroup,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "至少保留一种提醒方式",
                Visible = false,
                Tag = "group-danger"
            };

            chkRemPopup.BeforeToggle = next =>
            {
                if (!next && !chkRemSound.Checked) { ShowReminderMinHint(); return false; }
                return true;
            };
            chkRemSound.BeforeToggle = next =>
            {
                if (!next && !chkRemPopup.Checked) { ShowReminderMinHint(); return false; }
                return true;
            };
            chkRemPopup.CheckedChanged += (s, e) =>
            {
                if (syncingUi) return;
                lblReminderHint.Visible = false;
                draft.ReminderPopup = chkRemPopup.Checked;
                OnDraftChanged();
            };
            chkRemSound.CheckedChanged += (s, e) =>
            {
                if (syncingUi) return;
                lblReminderHint.Visible = false;
                draft.ReminderSound = chkRemSound.Checked;
                OnDraftChanged();
            };

            var lblDefRem = CreateRowTitle("新建默认提醒");
            var lblDefPri = CreateRowTitle("新建默认优先级");
            ddlDefaultReminder = new SettingsDropdown(new[] { "5 分钟后", "15 分钟后", "30 分钟后", "自定义", "不提醒" }, palette, currentTheme);
            txtCustomMinutes = new TextBox
            {
                TextAlign = HorizontalAlignment.Center,
                Font = fBase
            };
            customMinutesBox = new SettingsInputHost(txtCustomMinutes, palette) { Visible = false };
            lblCustomUnit = new Label
            {
                Text = "分钟后",
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsGroup,
                TextAlign = ContentAlignment.MiddleLeft,
                Visible = false,
                Tag = "group-muted"
            };
            ddlDefaultReminder.SelectedIndexChanged += (s, e) =>
            {
                if (syncingUi) return;
                int idx = ddlDefaultReminder.SelectedIndex;
                if (idx == 0) draft.TodoDefaultReminder = "5";
                else if (idx == 1) draft.TodoDefaultReminder = "15";
                else if (idx == 2) draft.TodoDefaultReminder = "30";
                else if (idx == 4) draft.TodoDefaultReminder = "none";
                else
                {
                    int cur = InitConfig.TryParseTodoReminder(draft.TodoDefaultReminder, out int m, out _, out bool none) && !none ? m : InitConfig.CustomTodoReminderMinutes;
                    draft.TodoDefaultReminder = "custom:" + cur.ToString(CultureInfo.InvariantCulture);
                    txtCustomMinutes.Text = cur.ToString(CultureInfo.InvariantCulture);
                }
                UpdateCustomReminderVisibility();
                LayoutGeneralPage(lblApp, lblTodo, lblRemTitle, lblDefRem, lblDefPri);
                OnDraftChanged();
            };
            txtCustomMinutes.TextChanged += (s, e) =>
            {
                if (syncingUi || ddlDefaultReminder.SelectedIndex != 3) return;
                if (int.TryParse(txtCustomMinutes.Text.Trim(), out int val))
                {
                    int clamped = Math.Max(1, Math.Min(180, val));
                    draft.TodoDefaultReminder = "custom:" + clamped.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    draft.TodoDefaultReminder = "custom:" + txtCustomMinutes.Text.Trim();
                }
                OnDraftChanged();
            };
            txtCustomMinutes.Leave += (s, e) =>
            {
                if (ddlDefaultReminder.SelectedIndex == 3 &&
                    int.TryParse(txtCustomMinutes.Text.Trim(), out int val))
                {
                    int clamped = Math.Max(1, Math.Min(180, val));
                    syncingUi = true;
                    txtCustomMinutes.Text = clamped.ToString(CultureInfo.InvariantCulture);
                    syncingUi = false;
                    draft.TodoDefaultReminder = "custom:" + clamped.ToString(CultureInfo.InvariantCulture);
                    OnDraftChanged();
                }
            };

            segDefaultPriority = new SettingsSegmentBar(new[] { "普通", "重要", "紧急" }, palette);
            segDefaultPriority.SelectedIndexChanged += (s, e) =>
            {
                if (syncingUi) return;
                draft.TodoDefaultPriority = segDefaultPriority.SelectedIndex == 2 ? "urgent"
                    : segDefaultPriority.SelectedIndex == 1 ? "important" : "normal";
                OnDraftChanged();
            };

            genTodoCard.Controls.AddRange(new Control[]
            {
                lblRemTitle, chkRemPopup, chkRemSound, lblReminderHint,
                lblDefRem, ddlDefaultReminder, customMinutesBox, lblCustomUnit,
                lblDefPri, segDefaultPriority
            });

            generalPage.Controls.AddRange(new Control[] { lblApp, genAppCard, lblTodo, genTodoCard });
            generalPage.Resize += (s, e) => LayoutGeneralPage(lblApp, lblTodo, lblRemTitle, lblDefRem, lblDefPri);
            LayoutGeneralPage(lblApp, lblTodo, lblRemTitle, lblDefRem, lblDefPri);
        }

        private void ShowReminderMinHint()
        {
            lblReminderHint.Visible = true;
        }

        private void UpdateCustomReminderVisibility()
        {
            bool custom = ddlDefaultReminder.SelectedIndex == 3;
            if (customMinutesBox != null) customMinutesBox.Visible = custom;
            txtCustomMinutes.Visible = custom;
            lblCustomUnit.Visible = custom;
        }

        private void LayoutGeneralPage(Label lblApp, Label lblTodo, Label lblRemTitle, Label lblDefRem, Label lblDefPri)
        {
            if (generalPage == null) return;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int padX = Dpi(20);
            int padY = Dpi(12);
            int cardPadY = Dpi(3);
            int insetX = Dpi(3);
            int w = Math.Max(200, generalPage.ClientSize.Width - padX * 2);

            lblApp.SetBounds(padX, padY, w, Dpi(22));

            var appChecks = new[] { chkStartup, chkTaskbar, chkIncognito, chkNoteDock, chkTodoDock };
            int ay = cardPadY;
            var appDivs = new List<int>();
            for (int i = 0; i < appChecks.Length; i++)
            {
                int rh = appChecks[i].PreferredRowHeight(s);
                appChecks[i].SetBounds(insetX, ay, w - insetX * 2, rh);
                ay += rh;
                if (i < appChecks.Length - 1)
                {
                    appDivs.Add(ay);
                    ay += 1;
                }
            }
            genAppCard.SetDividers(appDivs);
            genAppCard.SetBounds(padX, lblApp.Bottom + Dpi(6), w, ay + cardPadY);

            lblTodo.SetBounds(padX, genAppCard.Bottom + Dpi(14), w, Dpi(22));

            int innerPad = Dpi(16);
            int rowH = Dpi(40);
            int ty = cardPadY;
            var todoDivs = new List<int>();
            int rightEdge = w - innerPad;

            lblRemTitle.SetBounds(innerPad, ty + Dpi(2), Dpi(96), rowH - Dpi(4));
            int sndW = chkRemSound.PreferredCompactWidth(s);
            int popW = chkRemPopup.PreferredCompactWidth(s);
            chkRemSound.SetBounds(rightEdge - sndW, ty + Dpi(2), sndW, rowH - Dpi(4));
            chkRemPopup.SetBounds(chkRemSound.Left - Dpi(12) - popW, ty + Dpi(2), popW, rowH - Dpi(4));
            int hintLeft = lblRemTitle.Right + Dpi(4);
            lblReminderHint.SetBounds(hintLeft, ty + Dpi(2), Math.Max(40, chkRemPopup.Left - Dpi(6) - hintLeft), rowH - Dpi(4));
            ty += rowH;
            todoDivs.Add(ty);
            ty += 1;

            lblDefRem.SetBounds(innerPad, ty + Dpi(2), Dpi(110), rowH - Dpi(4));
            if (customMinutesBox.Visible)
            {
                lblCustomUnit.SetBounds(rightEdge - Dpi(42), ty + Dpi(2), Dpi(42), rowH - Dpi(4));
                customMinutesBox.SetBounds(lblCustomUnit.Left - Dpi(4) - Dpi(48), ty + (rowH - Dpi(27)) / 2, Dpi(48), Dpi(27));
                ddlDefaultReminder.SetBounds(customMinutesBox.Left - Dpi(8) - Dpi(116), ty + (rowH - Dpi(28)) / 2, Dpi(116), Dpi(28));
            }
            else
            {
                ddlDefaultReminder.SetBounds(rightEdge - Dpi(130), ty + (rowH - Dpi(28)) / 2, Dpi(130), Dpi(28));
            }
            ty += rowH;
            todoDivs.Add(ty);
            ty += 1;

            lblDefPri.SetBounds(innerPad, ty + Dpi(2), Dpi(120), rowH - Dpi(4));
            segDefaultPriority.SetBounds(rightEdge - Dpi(180), ty + (rowH - Dpi(28)) / 2, Dpi(180), Dpi(28));
            ty += rowH;

            genTodoCard.SetDividers(todoDivs);
            genTodoCard.SetBounds(padX, lblTodo.Bottom + Dpi(6), w, ty + cardPadY);
        }

        // ================= Page 1: Hotkeys =================
        private void BuildHotkeyPage()
        {
            hotkeyPage = CreatePageHost();
            var lblCommon = CreateSectionLabel("常用");
            var lblTip = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsSurface,
                TextAlign = ContentAlignment.MiddleRight,
                Text = "点击键位修改（单键默认 Ctrl+），Delete 停用，Esc 取消",
                Tag = "surface-muted"
            };
            hkCommonCard = new SettingsGroupCard(palette);

            var commonSpecs = new[]
            {
                ("shortcutKey", "快速截屏"),
                (InitConfig.LatestNoteHotkeyKey, "唤起便签"),
                (InitConfig.BossKeyHotkeyKey, "显隐便签"),
                (InitConfig.ClickThroughHotkeyKey, "鼠标穿透")
            };
            foreach (var (k, title) in commonSpecs)
            {
                var row = new SettingsKeycapRow(k, title, palette);
                row.RecordingRequested += (s, e) => StartShortcutCapture(k);
                hotkeyRows[k] = row;
                hkCommonCard.Controls.Add(row);
            }

            var lblImages = CreateSectionLabel("贴图");
            hkImageCard = new SettingsGroupCard(palette);
            var imageSpecs = new[]
            {
                ("recallKey", "唤回贴图"),
                ("previousImageKey", "上一张贴图"),
                ("nextImageKey", "下一张贴图")
            };
            foreach (var (k, title) in imageSpecs)
            {
                var row = new SettingsKeycapRow(k, title, palette);
                row.RecordingRequested += (s, e) => StartShortcutCapture(k);
                hotkeyRows[k] = row;
                hkImageCard.Controls.Add(row);
            }

            hotkeyPage.Controls.AddRange(new Control[] { lblCommon, lblTip, hkCommonCard, lblImages, hkImageCard });
            hotkeyPage.Resize += (s, e) => LayoutHotkeyPage(lblCommon, lblImages, lblTip);
            LayoutHotkeyPage(lblCommon, lblImages, lblTip);
        }

        private void LayoutHotkeyPage(Label lblCommon, Label lblImages, Label lblTip)
        {
            if (hotkeyPage == null) return;
            int padX = Dpi(20);
            int padY = Dpi(12);
            int cardPadY = Dpi(3);
            int insetX = Dpi(3);
            int w = Math.Max(200, hotkeyPage.ClientSize.Width - padX * 2);
            int rowH = Dpi(42);

            lblCommon.SetBounds(padX, padY, Dpi(60), Dpi(22));
            lblTip.SetBounds(lblCommon.Right + Dpi(8), padY, Math.Max(100, w - Dpi(68)), Dpi(22));

            int y = cardPadY;
            var divs1 = new List<int>();
            var commonKeys = new[] { "shortcutKey", InitConfig.LatestNoteHotkeyKey, InitConfig.BossKeyHotkeyKey, InitConfig.ClickThroughHotkeyKey };
            for (int i = 0; i < commonKeys.Length; i++)
            {
                hotkeyRows[commonKeys[i]].SetBounds(insetX, y, w - insetX * 2, rowH);
                y += rowH;
                if (i < commonKeys.Length - 1) { divs1.Add(y); y += 1; }
            }
            hkCommonCard.SetDividers(divs1);
            hkCommonCard.SetBounds(padX, lblCommon.Bottom + Dpi(6), w, y + cardPadY);

            lblImages.SetBounds(padX, hkCommonCard.Bottom + Dpi(14), w, Dpi(22));
            y = cardPadY;
            var divs2 = new List<int>();
            var imageKeys = new[] { "recallKey", "previousImageKey", "nextImageKey" };
            for (int i = 0; i < imageKeys.Length; i++)
            {
                hotkeyRows[imageKeys[i]].SetBounds(insetX, y, w - insetX * 2, rowH);
                y += rowH;
                if (i < imageKeys.Length - 1) { divs2.Add(y); y += 1; }
            }
            hkImageCard.SetDividers(divs2);
            hkImageCard.SetBounds(padX, lblImages.Bottom + Dpi(6), w, y + cardPadY);
        }

        private void StartShortcutCapture(string keyName)
        {
            Program.AppContext?.SetShortcutCapture(true);
            capturingKey = keyName;
            foreach (var pair in hotkeyRows) pair.Value.Recording = (pair.Key == keyName);
            Focus();
        }

        private void CancelShortcutCapture()
        {
            if (capturingKey == null) return;
            capturingKey = null;
            foreach (var row in hotkeyRows.Values) row.Recording = false;
            Program.AppContext?.SetShortcutCapture(false);
        }

        [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
        private static extern uint MapVirtualKey(uint code, uint type);

        private static Keys ResolveHardwareKey(Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) != Keys.ProcessKey) return keyData;
            uint scan = (uint)((msg.LParam.ToInt64() >> 16) & 0x1ff);
            if ((scan & 0xff) == 0) return Keys.None;
            if ((scan & 0x100) != 0) scan = (scan & 0xff) | 0xe000;
            return (keyData & Keys.Modifiers) | (Keys)MapVirtualKey(scan, 3);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (capturingKey != null)
            {
                Keys resolved = ResolveHardwareKey(msg, keyData);
                HandleCapturedKey(new KeyEventArgs(resolved));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ConfigForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (capturingKey != null) HandleCapturedKey(e);
        }

        private void HandleCapturedKey(KeyEventArgs e)
        {
            if (capturingKey == null) return;
            e.Handled = e.SuppressKeyPress = true;
            Keys keyCode = e.KeyCode;
            if (IsModifierOnlyKey(keyCode)) return;

            string keyName = capturingKey;
            if (keyCode == Keys.Escape)
            {
                CancelShortcutCapture();
                return;
            }
            if (keyCode == Keys.Back || keyCode == Keys.Delete)
            {
                draft.Hotkeys[keyName] = "None";
                hotkeyRows[keyName].ShortcutValue = "None";
            }
            else if (keyCode != Keys.None)
            {
                uint mods = 0;
                if ((e.Modifiers & Keys.Control) != 0) mods |= GlobalHotkeys.ModControl;
                if ((e.Modifiers & Keys.Alt) != 0) mods |= GlobalHotkeys.ModAlt;
                if ((e.Modifiers & Keys.Shift) != 0) mods |= GlobalHotkeys.ModShift;
                if ((mods & (GlobalHotkeys.ModControl | GlobalHotkeys.ModAlt)) == 0)
                    mods |= GlobalHotkeys.ModControl;

                string normalized = GlobalHotkeys.Normalize(mods, keyCode);
                draft.Hotkeys[keyName] = normalized;
                hotkeyRows[keyName].ShortcutValue = normalized;
            }
            CancelShortcutCapture();
            OnDraftChanged();
        }

        private static bool IsModifierOnlyKey(Keys k)
        {
            switch (k)
            {
                case Keys.None:
                case Keys.ProcessKey:
                case Keys.Packet:
                case Keys.LWin:
                case Keys.RWin:
                case Keys.ControlKey:
                case Keys.LControlKey:
                case Keys.RControlKey:
                case Keys.ShiftKey:
                case Keys.LShiftKey:
                case Keys.RShiftKey:
                case Keys.Menu:
                case Keys.LMenu:
                case Keys.RMenu:
                    return true;
                default:
                    return false;
            }
        }

        // ================= Page 3: Storage =================
        private void BuildStoragePage()
        {
            storagePage = CreatePageHost();
            var lblHeader = CreateSectionLabel("本地目录");
            storageCard = new SettingsGroupCard(palette);

            var lblNotes = CreateRowTitle("便签");
            var lblTodos = CreateRowTitle("待办");
            var lblImages = CreateRowTitle("贴图");

            fldNotesPath = new SettingsPathField(palette);
            fldTodosPath = new SettingsPathField(palette);
            fldImagesPath = new SettingsPathField(palette);

            fldNotesPath.PathChanged += (s, e) => { if (!syncingUi) { draft.NotesPath = fldNotesPath.PathText.Trim(); OnDraftChanged(); } };
            fldTodosPath.PathChanged += (s, e) => { if (!syncingUi) { draft.TodosPath = fldTodosPath.PathText.Trim(); OnDraftChanged(); } };
            fldImagesPath.PathChanged += (s, e) => { if (!syncingUi) { draft.ImagesPath = fldImagesPath.PathText.Trim(); OnDraftChanged(); } };

            btnPickNotes = new SettingsButton("选择", SettingsButtonKind.Secondary, palette);
            btnPickTodos = new SettingsButton("选择", SettingsButtonKind.Secondary, palette);
            btnPickImages = new SettingsButton("选择", SettingsButtonKind.Secondary, palette);

            btnPickNotes.Click += (s, e) => BrowseFolder(fldNotesPath);
            btnPickTodos.Click += (s, e) => BrowseFolder(fldTodosPath);
            btnPickImages.Click += (s, e) => BrowseFolder(fldImagesPath);

            btnOpenNotes = new ToolIconButton { IconId = "folder-open", IconSize = 15, Theme = currentTheme, BackColor = palette.SettingsGroup };
            btnOpenTodos = new ToolIconButton { IconId = "folder-open", IconSize = 15, Theme = currentTheme, BackColor = palette.SettingsGroup };
            btnOpenImages = new ToolIconButton { IconId = "folder-open", IconSize = 15, Theme = currentTheme, BackColor = palette.SettingsGroup };
            toolTip.SetToolTip(btnOpenNotes, "在文件资源管理器中打开");
            toolTip.SetToolTip(btnOpenTodos, "在文件资源管理器中打开");
            toolTip.SetToolTip(btnOpenImages, "在文件资源管理器中打开");
            btnOpenNotes.Click += (s, e) => OpenDirectoryInExplorer(fldNotesPath.PathText);
            btnOpenTodos.Click += (s, e) => OpenDirectoryInExplorer(fldTodosPath.PathText);
            btnOpenImages.Click += (s, e) => OpenDirectoryInExplorer(fldImagesPath.PathText);

            lblNotesErr = CreateStorageErrLabel();
            lblTodosErr = CreateStorageErrLabel();
            lblImagesErr = CreateStorageErrLabel();

            storageCard.Controls.AddRange(new Control[]
            {
                lblNotes, fldNotesPath, btnPickNotes, btnOpenNotes, lblNotesErr,
                lblTodos, fldTodosPath, btnPickTodos, btnOpenTodos, lblTodosErr,
                lblImages, fldImagesPath, btnPickImages, btnOpenImages, lblImagesErr
            });

            var lblNote = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsSurface,
                Text = "修改目录后保存时，可选择将已有数据文件一并复制迁移到新目录；所有文件均保存在您指定的本地位置。",
                Tag = "surface-muted"
            };

            storagePage.Controls.AddRange(new Control[] { lblHeader, storageCard, lblNote });
            storagePage.Resize += (s, e) => LayoutStoragePage(lblHeader, lblNotes, lblTodos, lblImages, lblNote);
            LayoutStoragePage(lblHeader, lblNotes, lblTodos, lblImages, lblNote);
        }

        private Label CreateStorageErrLabel() => new Label
        {
            AutoSize = false,
            Font = fSmall,
            ForeColor = palette.Danger,
            BackColor = palette.SettingsGroup,
            Visible = false,
            Tag = "group-danger"
        };

        private void LayoutStoragePage(Label lblHeader, Label lblNotes, Label lblTodos, Label lblImages, Label lblNote)
        {
            if (storagePage == null) return;
            int padX = Dpi(20);
            int padY = Dpi(12);
            int cardPadY = Dpi(3);
            int w = Math.Max(200, storagePage.ClientSize.Width - padX * 2);
            int innerPad = Dpi(16);

            lblHeader.SetBounds(padX, padY, w, Dpi(22));

            int y = cardPadY;
            var divs = new List<int>();
            void PlaceRow(Label lbl, SettingsPathField fld, SettingsButton pick, ToolIconButton open, Label err, bool last)
            {
                int rh = err.Visible ? Dpi(66) : Dpi(48);
                lbl.SetBounds(innerPad, y + Dpi(9), Dpi(48), Dpi(30));
                int openSz = Dpi(28);
                int pickW = Dpi(56);
                int right = w - innerPad;
                open.SetBounds(right - openSz, y + Dpi(10), openSz, openSz);
                pick.SetBounds(open.Left - Dpi(6) - pickW, y + Dpi(10), pickW, openSz);
                int fldLeft = lbl.Right + Dpi(8);
                fld.SetBounds(fldLeft, y + Dpi(9), Math.Max(60, pick.Left - Dpi(8) - fldLeft), Dpi(30));
                err.SetBounds(fldLeft, y + Dpi(42), Math.Max(60, w - fldLeft - innerPad), Dpi(18));
                y += rh;
                if (!last)
                {
                    divs.Add(y);
                    y += 1;
                }
            }

            PlaceRow(lblNotes, fldNotesPath, btnPickNotes, btnOpenNotes, lblNotesErr, false);
            PlaceRow(lblTodos, fldTodosPath, btnPickTodos, btnOpenTodos, lblTodosErr, false);
            PlaceRow(lblImages, fldImagesPath, btnPickImages, btnOpenImages, lblImagesErr, true);

            storageCard.SetDividers(divs);
            storageCard.SetBounds(padX, lblHeader.Bottom + Dpi(6), w, y + cardPadY);
            lblNote.SetBounds(padX, storageCard.Bottom + Dpi(10), w, Dpi(36));
        }

        private void BrowseFolder(SettingsPathField target)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                if (!string.IsNullOrWhiteSpace(target.PathText) && Directory.Exists(target.PathText))
                    dlg.SelectedPath = target.PathText;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    target.PathText = dlg.SelectedPath;
            }
        }

        private void OpenDirectoryInExplorer(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                string full = Path.GetFullPath(path.Trim());
                Directory.CreateDirectory(full);
                Process.Start("explorer.exe", full);
            }
            catch (Exception ex)
            {
                ThemedDialog.ShowInfo("无法打开目录", ex.Message, this, currentTheme);
            }
        }

        private void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ThemedDialog.ShowInfo("无法打开官网", ex.Message, this, currentTheme);
            }
        }

        private static string DisplayVersion()
        {
            var v = typeof(ConfigForm).Assembly.GetName().Version;
            return v == null ? Application.ProductVersion : v.Major + "." + v.Minor + "." + v.Build;
        }

        // ================= Page 4: Changelog =================
        private void BuildChangelogPage()
        {
            changelogPage = CreatePageHost();
            var lblHead = CreateSectionLabel("更新记录");

            changelogCard = new SettingsGroupCard(palette);
            string ver1 = "v" + DisplayVersion();
            var lblV1 = new Label { Text = ver1, Font = fTitle, ForeColor = palette.Ink, BackColor = palette.SettingsGroup, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-title" };
            badgeCurrent = new SettingsBadgeLabel("当前版本", palette);
            var lblDate1 = new Label { Text = "2026-12", Font = fSmall, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Tag = "group-muted" };
            var lblBody1 = new Label
            {
                Text = "• 视觉与交互全面统一：提供 10 套浅/深色与水彩主题，动态适配标题栏、便签、待办与设置界面\n" +
                       "• 便签体验增强：支持双击标题栏卷起/展开、Ctrl+F 便签内搜索、点击小羊图标开启鼠标穿透、本地历史版本快照预览与恢复\n" +
                       "• 待办清单升级：支持置顶与重要/紧急优先级、分组卡片、完成撤销悬浮提示条及屏幕贴边悬停预览\n" +
                       "• 截屏与文字识别升级：新增取色放大镜交互锁、标注调色浮动面板、矢量线条画笔及文字识别结果窗\n" +
                       "• 全局热键与高清贴图：支持老板键与全快捷键即时热更新，无需重启即可生效",
                Font = fBase,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsGroup,
                AutoSize = false,
                Tag = "group-muted"
            };

            var lblV2 = new Label { Text = "桌面体验与稳定性改进", Font = fBase, ForeColor = palette.Ink, BackColor = palette.SettingsGroup, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-title" };
            var lblBody2 = new Label
            {
                Text = "• 高清贴图平滑滚轮缩放、贴边页签快速预览以及多屏 DPI 自适应排版\n" +
                       "• 支持便签、待办与贴图保存目录自由迁移及原子安全写入",
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsGroup,
                AutoSize = false,
                Tag = "group-muted"
            };

            changelogCard.Controls.AddRange(new Control[] { lblV1, badgeCurrent, lblDate1, lblBody1, lblV2, lblBody2 });

            btnChangelogMore = new SettingsButton("查看更多", SettingsButtonKind.Secondary, palette);
            btnChangelogMore.Click += (s, e) => OpenUrl("https://note.kimlulu.com/changelog/");

            changelogPage.Controls.AddRange(new Control[] { lblHead, changelogCard, btnChangelogMore });
            changelogPage.Resize += (s, e) =>
            {
                int padX = Dpi(20);
                int w = Math.Max(200, changelogPage.ClientSize.Width - padX * 2);
                int inner = Dpi(16);
                lblHead.SetBounds(padX, Dpi(12), w, Dpi(22));

                int txtW = Math.Max(80, w - inner * 2);
                int verW = TextRenderer.MeasureText(lblV1.Text, fTitle, Size.Empty, TextFormatFlags.NoPadding).Width + Dpi(4);
                int topY = Dpi(14);
                lblV1.SetBounds(inner, topY, Math.Min(Dpi(130), verW), Dpi(24));
                badgeCurrent.SetBounds(lblV1.Right + Dpi(8), topY + Dpi(3), Dpi(56), Dpi(19));
                lblDate1.SetBounds(w - inner - Dpi(80), topY, Dpi(80), Dpi(24));

                int h1 = TextRenderer.MeasureText(lblBody1.Text, fBase, new Size(txtW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Dpi(8);
                lblBody1.SetBounds(inner, lblV1.Bottom + Dpi(8), txtW, h1);

                int divY = lblBody1.Bottom + Dpi(12);
                lblV2.SetBounds(inner, divY + 1 + Dpi(10), txtW, Dpi(22));
                int h2 = TextRenderer.MeasureText(lblBody2.Text, fSmall, new Size(txtW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Dpi(8);
                lblBody2.SetBounds(inner, lblV2.Bottom + Dpi(4), txtW, h2);

                changelogCard.SetDividers(new[] { divY });
                changelogCard.SetBounds(padX, lblHead.Bottom + Dpi(6), w, lblBody2.Bottom + Dpi(14));
                btnChangelogMore.SetBounds(padX, changelogCard.Bottom + Dpi(12), Dpi(92), Dpi(32));
            };
        }

        // ================= Page 5: About =================
        private void BuildAboutPage()
        {
            aboutPage = CreatePageHost();

            var logoBox = new Panel { BackColor = palette.SettingsSurface };
            logoBox.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.Clear(palette.SettingsSurface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, logoBox.Width - 1, logoBox.Height - 1);
                int r = Dpi(14);
                using (var path = ToolIconButton.RoundedPath(rect, r))
                using (var fill = new SolidBrush(palette.SettingsSelected))
                using (var pen = new Pen(palette.SettingsLine))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
                int iconSz = Dpi(36);
                using (var bmp = TitleLogo.CreateUnowned(currentTheme, iconSz))
                {
                    if (bmp != null)
                        g.DrawImage(bmp, (logoBox.Width - iconSz) / 2, (logoBox.Height - iconSz) / 2, iconSz, iconSz);
                }
            };

            var lblName = new Label { Text = "小羊便签", Font = fHero, ForeColor = palette.Ink, BackColor = palette.SettingsSurface, TextAlign = ContentAlignment.BottomLeft, Tag = "surface-heading" };
            var lblTag = new Label { Text = "随手落笔的此刻，便是未来的浮木", Font = fTagline, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsSurface, TextAlign = ContentAlignment.TopLeft, Tag = "surface-muted" };

            aboutCard = new SettingsGroupCard(palette);

            var lblWebKey = new Label { Text = "官网", Font = fBase, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-muted" };
            var lblWebVal = new Label { Text = "https://note.kimlulu.com", Font = fBase, ForeColor = palette.Ink, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-title" };
            btnAboutWeb = new SettingsButton("打开", SettingsButtonKind.Secondary, palette);
            btnAboutWeb.Click += (s, e) => OpenUrl("https://note.kimlulu.com/");

            var lblGuideKey = new Label { Text = "使用帮助", Font = fBase, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-muted" };
            var lblGuideVal = new Label { Text = "各功能操作说明与快捷键", Font = fSmall, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-muted" };
            btnAboutGuide = new SettingsButton("查看", SettingsButtonKind.Secondary, palette);
            btnAboutGuide.Click += (s, e) => OpenUrl("https://note.kimlulu.com/guide/");

            var lblQqKey = new Label { Text = "QQ群", Font = fBase, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-muted" };
            lblQqVal = new Label { Text = "1135382915", Font = fBase, ForeColor = palette.Ink, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-title" };
            btnAboutCopyQq = new SettingsButton("复制", SettingsButtonKind.Secondary, palette);
            btnAboutCopyQq.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText("1135382915");
                    lblQqVal.Text = "1135382915  ·  已复制群号";
                    lblQqVal.ForeColor = palette.SettingsAccent;
                }
                catch
                {
                    lblQqVal.Text = "1135382915  ·  复制失败";
                    lblQqVal.ForeColor = palette.Danger;
                }
                aboutCopyTimer?.Stop();
                if (aboutCopyTimer == null)
                {
                    aboutCopyTimer = new Timer { Interval = 2000 };
                    aboutCopyTimer.Tick += (ts, te) =>
                    {
                        aboutCopyTimer.Stop();
                        if (lblQqVal != null && !lblQqVal.IsDisposed)
                        {
                            lblQqVal.Text = "1135382915";
                            lblQqVal.ForeColor = palette.Ink;
                        }
                    };
                }
                aboutCopyTimer.Start();
            };

            var lblVerKey = new Label { Text = "版本", Font = fBase, ForeColor = palette.SettingsMuted, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-muted" };
            var lblVerVal = new Label { Text = "v" + DisplayVersion(), Font = fBase, ForeColor = palette.Ink, BackColor = palette.SettingsGroup, TextAlign = ContentAlignment.MiddleLeft, Tag = "group-title" };

            aboutCard.Controls.AddRange(new Control[]
            {
                lblWebKey, lblWebVal, btnAboutWeb,
                lblGuideKey, lblGuideVal, btnAboutGuide,
                lblQqKey, lblQqVal, btnAboutCopyQq,
                lblVerKey, lblVerVal
            });

            var lblThanks = new Label
            {
                Text = "小羊便签 · 倾听与共创，感谢朋友们的每一份建议",
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsSurface,
                TextAlign = ContentAlignment.MiddleLeft,
                Tag = "surface-muted"
            };

            aboutPage.Controls.AddRange(new Control[] { logoBox, lblName, lblTag, aboutCard, lblThanks });

            aboutPage.Resize += (s, e) =>
            {
                int padX = Dpi(20);
                int w = Math.Max(200, aboutPage.ClientSize.Width - padX * 2);

                int lsz = Dpi(54);
                int heroY = Dpi(18);
                logoBox.SetBounds(padX, heroY, lsz, lsz);
                int infoX = logoBox.Right + Dpi(14);
                int infoW = Math.Max(100, padX + w - infoX);
                lblName.SetBounds(infoX, heroY + Dpi(2), infoW, Dpi(28));
                lblTag.SetBounds(infoX, lblName.Bottom + Dpi(2), infoW, Dpi(22));

                int cardPadY = Dpi(3);
                int innerPad = Dpi(16);
                int rowH = Dpi(48);
                int btnW = Dpi(68);
                int btnH = Dpi(28);
                int keyW = Dpi(72);
                int rightEdge = w - innerPad;
                int valX = innerPad + keyW;
                int valW = Math.Max(80, rightEdge - btnW - Dpi(10) - valX);

                int y = cardPadY;
                var divs = new List<int>();
                void PlaceAboutRow(Label k, Label v, Control action, bool last)
                {
                    k.SetBounds(innerPad, y + Dpi(2), keyW, rowH - Dpi(4));
                    v.SetBounds(valX, y + Dpi(2), action != null ? valW : Math.Max(80, rightEdge - valX), rowH - Dpi(4));
                    if (action != null)
                        action.SetBounds(rightEdge - btnW, y + (rowH - btnH) / 2, btnW, btnH);
                    y += rowH;
                    if (!last) { divs.Add(y); y += 1; }
                }

                PlaceAboutRow(lblWebKey, lblWebVal, btnAboutWeb, false);
                PlaceAboutRow(lblGuideKey, lblGuideVal, btnAboutGuide, false);
                PlaceAboutRow(lblQqKey, lblQqVal, btnAboutCopyQq, false);
                PlaceAboutRow(lblVerKey, lblVerVal, null, true);

                aboutCard.SetDividers(divs);
                aboutCard.SetBounds(padX, logoBox.Bottom + Dpi(18), w, y + cardPadY);
                lblThanks.SetBounds(padX + Dpi(2), aboutCard.Bottom + Dpi(12), w, Dpi(20));
            };
        }

        // ================= Footer & Draft Logic =================
        private void BuildFooter()
        {
            lblFooterStatus = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsOk,
                BackColor = palette.SettingsSurface,
                TextAlign = ContentAlignment.MiddleLeft
            };
            btnUndoDraft = new SettingsButton("撤销", SettingsButtonKind.Ghost, palette) { Visible = false };
            btnResetDefaults = new SettingsButton("恢复默认", SettingsButtonKind.Secondary, palette);
            btnSaveDraft = new SettingsButton("保存", SettingsButtonKind.Primary, palette);

            btnUndoDraft.Click += (s, e) =>
            {
                draft = baseline.Clone();
                SyncAllUiFromDraft();
                ValidateAndRefreshStatus();
            };

            btnResetDefaults.Click += (s, e) => ShowResetMenu();
            btnSaveDraft.Click += (s, e) => ApplySaveDraft();

            footerPanel.Controls.AddRange(new Control[] { lblFooterStatus, btnUndoDraft, btnResetDefaults, btnSaveDraft });
            footerPanel.Resize += (s, e) => LayoutFooter();
            LayoutFooter();
        }

        private void LayoutFooter()
        {
            if (footerPanel == null) return;
            int padX = Dpi(20);
            int btnH = Dpi(32);
            int y = (footerPanel.Height - btnH) / 2;

            btnSaveDraft.SetBounds(footerPanel.Width - padX - Dpi(86), y, Dpi(86), btnH);
            btnResetDefaults.SetBounds(btnSaveDraft.Left - Dpi(8) - Dpi(86), y, Dpi(86), btnH);

            int statusW = Math.Min(Dpi(130), Math.Max(60, btnResetDefaults.Left - padX - Dpi(70)));
            lblFooterStatus.SetBounds(padX, 1, statusW, Math.Max(10, footerPanel.Height - 1));
            btnUndoDraft.SetBounds(lblFooterStatus.Right + Dpi(6), y, Dpi(56), btnH);
        }

        private void ShowResetMenu()
        {
            resetMenu?.Dispose();
            resetMenu = new ThemedMenu(() => currentTheme);
            resetMenu.AddAction("恢复本页默认", () =>
            {
                draft.ApplyPageDefaults(activePageIndex);
                SyncAllUiFromDraft();
                ValidateAndRefreshStatus();
            });
            resetMenu.AddAction("恢复全部默认", () =>
            {
                draft.ApplyAllDefaults();
                SyncAllUiFromDraft();
                ValidateAndRefreshStatus();
            }, separatorBefore: true);
            resetMenu.Show(btnResetDefaults, new Point(0, -resetMenu.GetPreferredSize(Size.Empty).Height - 2));
        }

        private void OnDraftChanged()
        {
            ValidateAndRefreshStatus();
        }

        private void SyncAllUiFromDraft()
        {
            syncingUi = true;
            try
            {
                chkStartup.SetCheckedSilent(draft.Startup);
                chkTaskbar.SetCheckedSilent(draft.ShowInTaskbar);
                chkIncognito.SetCheckedSilent(draft.Incognito);
                chkNoteDock.SetCheckedSilent(draft.NoteEdgeDock);
                chkTodoDock.SetCheckedSilent(draft.TodoEdgeDock);

                chkRemPopup.SetCheckedSilent(draft.ReminderPopup);
                chkRemSound.SetCheckedSilent(draft.ReminderSound);
                lblReminderHint.Visible = false;

                if (InitConfig.TryParseTodoReminder(draft.TodoDefaultReminder, out int mins, out bool isCustom, out bool isNone))
                {
                    if (isNone) ddlDefaultReminder.SetIndexSilent(4);
                    else if (isCustom) { ddlDefaultReminder.SetIndexSilent(3); txtCustomMinutes.Text = mins.ToString(CultureInfo.InvariantCulture); }
                    else ddlDefaultReminder.SetIndexSilent(mins == 5 ? 0 : mins == 30 ? 2 : 1);
                }
                else
                {
                    ddlDefaultReminder.SetIndexSilent(1);
                }
                UpdateCustomReminderVisibility();

                string pri = (draft.TodoDefaultPriority ?? "normal").ToLowerInvariant();
                segDefaultPriority.SetIndexSilent(pri == "urgent" ? 2 : pri == "important" ? 1 : 0);

                foreach (var pair in hotkeyRows)
                {
                    if (draft.Hotkeys.TryGetValue(pair.Key, out string val))
                        pair.Value.ShortcutValue = val;
                }

                fldNotesPath.PathText = draft.NotesPath;
                fldTodosPath.PathText = draft.TodosPath;
                fldImagesPath.PathText = draft.ImagesPath;

                SyncStyleControlsFromDraft();
            }
            finally { syncingUi = false; }
        }

        private void ValidateAndRefreshStatus()
        {
            // 1. Hotkey conflicts
            int hkErrors = 0;
            var parsedHotkeys = new Dictionary<string, (uint Mods, Keys Key)>();
            foreach (var key in GlobalHotkeys.AllKeys)
            {
                if (draft.Hotkeys.TryGetValue(key, out string raw) &&
                    GlobalHotkeys.TryParse(raw, out uint m, out Keys k) && k != Keys.None)
                    parsedHotkeys[key] = (m, k);
            }
            foreach (var pair in hotkeyRows)
            {
                string err = null;
                if (parsedHotkeys.TryGetValue(pair.Key, out var cur))
                {
                    foreach (var other in parsedHotkeys)
                    {
                        if (other.Key != pair.Key && other.Value.Mods == cur.Mods && other.Value.Key == cur.Key)
                        {
                            err = "与“" + hotkeyRows[other.Key].LabelText + "”重复";
                            hkErrors++;
                            break;
                        }
                    }
                }
                pair.Value.ConflictError = err;
            }
            navButtons[1].ErrorCount = hkErrors;

            // 2. Storage validation
            int stErrors = 0;
            string ValidateField(string raw, string prevPath)
            {
                if (string.IsNullOrWhiteSpace(raw)) return "目录路径不能为空";
                string full;
                try { full = Path.GetFullPath(raw.Trim()); }
                catch { return "路径包含非法字符或格式无效"; }
                if (!StorageMigration.IsSamePath(prevPath, full) && StorageMigration.IsNestedInside(prevPath, full))
                    return "目标目录不能位于原目录内部";
                return null;
            }

            string errN = ValidateField(draft.NotesPath, baseline.NotesPath);
            string errT = ValidateField(draft.TodosPath, baseline.TodosPath);
            string errI = ValidateField(draft.ImagesPath, baseline.ImagesPath);
            if (errN != null) stErrors++;
            if (errT != null) stErrors++;
            if (errI != null) stErrors++;

            fldNotesPath.ErrorText = errN;
            fldTodosPath.ErrorText = errT;
            fldImagesPath.ErrorText = errI;
            lblNotesErr.Text = errN ?? ""; lblNotesErr.Visible = errN != null;
            lblTodosErr.Text = errT ?? ""; lblTodosErr.Visible = errT != null;
            lblImagesErr.Text = errI ?? ""; lblImagesErr.Visible = errI != null;
            navButtons[3].ErrorCount = stErrors;

            // 3. Custom minutes check
            int genErrors = 0;
            if (ddlDefaultReminder.SelectedIndex == 3 &&
                (!int.TryParse(txtCustomMinutes.Text.Trim(), out int cm) || cm < 1 || cm > 180))
                genErrors++;
            navButtons[0].ErrorCount = genErrors;

            int totalErrors = hkErrors + stErrors + genErrors;
            bool dirty = !draft.Equals(baseline);

            if (totalErrors > 0)
            {
                lblFooterStatus.Text = "请先修正错误";
                lblFooterStatus.ForeColor = palette.Danger;
            }
            else if (dirty)
            {
                lblFooterStatus.Text = "有未保存的更改";
                lblFooterStatus.ForeColor = palette.SettingsMuted;
            }
            else
            {
                lblFooterStatus.Text = "已保存";
                lblFooterStatus.ForeColor = palette.SettingsOk;
            }
            btnUndoDraft.Visible = dirty;
            btnSaveDraft.Enabled = dirty && totalErrors == 0;
        }

        private void ApplySaveDraft()
        {
            ValidateAndRefreshStatus();
            if (!btnSaveDraft.Enabled) return;

            bool anyMigratable =
                (!StorageMigration.IsSamePath(baseline.NotesPath, draft.NotesPath) && StorageMigration.HasMigratableFiles(baseline.NotesPath, StorageKind.Notes)) ||
                (!StorageMigration.IsSamePath(baseline.TodosPath, draft.TodosPath) && StorageMigration.HasMigratableFiles(baseline.TodosPath, StorageKind.Todos)) ||
                (!StorageMigration.IsSamePath(baseline.ImagesPath, draft.ImagesPath) && StorageMigration.HasMigratableFiles(baseline.ImagesPath, StorageKind.Images));

            bool copy = true;
            if (anyMigratable)
            {
                copy = ThemedDialog.Confirm(this, "迁移本地数据",
                    "检测到保存目录已变更，是否将原目录中的现有文件复制到新目录？",
                    confirmLabel: "复制并迁移", destructive: false, cancelLabel: "仅更改目录", theme: currentTheme);
            }

            try
            {
                ApplySaveDraftCore(copy, showErrors: true);
            }
            catch (Exception) { }
        }

        internal void ApplySaveDraftCore(bool copyMigratable, bool showErrors)
        {
            ValidateAndRefreshStatus();
            if (!btnSaveDraft.Enabled) return;

            var tasks = new List<StorageMigration.MigrationTask>();
            void EnqueueTask(StorageKind kind, string src, string dst)
            {
                bool changed = !StorageMigration.IsSamePath(src, dst);
                bool hasData = changed && copyMigratable && StorageMigration.HasMigratableFiles(src, kind);
                tasks.Add(new StorageMigration.MigrationTask { Kind = kind, Source = src, Destination = dst, CopyFiles = hasData });
            }

            EnqueueTask(StorageKind.Notes, baseline.NotesPath, draft.NotesPath);
            EnqueueTask(StorageKind.Todos, baseline.TodosPath, draft.TodosPath);
            EnqueueTask(StorageKind.Images, baseline.ImagesPath, draft.ImagesPath);

            var prevConfig = InitConfig.Snapshot();
            try
            {
                StorageMigration.Execute(tasks);

                var values = draft.ToConfigMap();
                if (draft.NoteStyle.ReuseSize && !baseline.NoteStyle.ReuseSize && !draft.Incognito)
                {
                    Application.OpenForms.OfType<note>()
                        .Where(n => n.Visible && !n.IsEdgeDocked && n.WindowState == FormWindowState.Normal)
                        .OrderByDescending(n => n.LastUsedOrder).FirstOrDefault()?.CaptureNewNoteSize(values);
                }
                else if (!draft.NoteStyle.ReuseSize)
                {
                    values["lastNoteWidth"] = values["lastNoteHeight"] = "";
                }

                InitConfig.SetConfigValues(values);

                // Live hot-apply without restarting process
                Program.AppContext?.ApplyStartupSetting();
                Program.AppContext?.ApplyTaskbarSetting();
                Program.AppContext?.ApplyHotkeySettings(GlobalHotkeys.ReadAll());

                if (!draft.NoteEdgeDock)
                {
                    foreach (var n in Application.OpenForms.OfType<note>().ToArray())
                        if (!n.IsDisposed && n.IsEdgeDocked) n.RestoreFromEdge(false);
                }
                if (!draft.TodoEdgeDock)
                    Program.AppContext?.RestoreEdgeDockedTodo();

                foreach (var open in Application.OpenForms.OfType<note>().ToArray())
                    if (!open.IsDisposed && !open.Disposing) open.RefreshEditingPreferences();

                if (!StorageMigration.IsSamePath(baseline.TodosPath, draft.TodosPath) || baseline.Incognito != draft.Incognito)
                    TodoStore.Reload();
                if (!StorageMigration.IsSamePath(baseline.NotesPath, draft.NotesPath) || baseline.Incognito != draft.Incognito)
                    Storage.NotifyNotesChanged();

                var newTheme = NoteTheme.Resolve(draft.ThemeId);
                RestyleTheme(newTheme);
                Program.AppContext?.ApplyLiveTheme(newTheme);

                baseline = draft.Clone();
                ValidateAndRefreshStatus();
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                try { InitConfig.Restore(prevConfig); } catch { }
                if (showErrors) ThemedDialog.ShowInfo("配置未应用", ex.Message, this, currentTheme);
                else throw;
            }
        }

        private void RestyleTheme(NoteTheme next)
        {
            currentTheme = NoteTheme.Resolve((next ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(currentTheme);

            BackColor = palette.SettingsSurface;
            ForeColor = palette.Ink;
            FormChrome.ApplyHeaderTheme(chromeBar, currentTheme);

            if (sidebarPanel != null) sidebarPanel.BackColor = palette.SettingsSidebar;
            if (contentHost != null) contentHost.BackColor = palette.SettingsSurface;
            if (footerPanel != null) footerPanel.BackColor = palette.SettingsSurface;
            foreach (var nb in navButtons) nb.ApplyPalette(palette);
            btnSidebarHelp?.ApplyPalette(palette);
            foreach (var p in pages)
            {
                if (p == null) continue;
                p.BackColor = palette.SettingsSurface;
                ApplyScrollTheme(p);
                RestyleLabels(p);
            }

            genAppCard?.ApplyPalette(palette);
            genTodoCard?.ApplyPalette(palette);
            chkStartup?.ApplyPalette(palette);
            chkTaskbar?.ApplyPalette(palette);
            chkIncognito?.ApplyPalette(palette);
            chkNoteDock?.ApplyPalette(palette);
            chkTodoDock?.ApplyPalette(palette);
            chkRemPopup?.ApplyPalette(palette);
            chkRemSound?.ApplyPalette(palette);
            ddlDefaultReminder?.ApplyPalette(palette);
            segDefaultPriority?.ApplyPalette(palette);
            customMinutesBox?.ApplyPalette(palette);

            hkCommonCard?.ApplyPalette(palette);
            hkImageCard?.ApplyPalette(palette);
            foreach (var hr in hotkeyRows.Values) hr.ApplyPalette(palette);

            storageCard?.ApplyPalette(palette);
            fldNotesPath?.ApplyPalette(palette);
            fldTodosPath?.ApplyPalette(palette);
            fldImagesPath?.ApplyPalette(palette);
            btnPickNotes?.ApplyPalette(palette);
            btnPickTodos?.ApplyPalette(palette);
            btnPickImages?.ApplyPalette(palette);
            foreach (var ob in new[] { btnOpenNotes, btnOpenTodos, btnOpenImages })
                if (ob != null) { ob.Theme = currentTheme; ob.BackColor = palette.SettingsGroup; ob.Invalidate(); }

            changelogCard?.ApplyPalette(palette);
            badgeCurrent?.ApplyPalette(palette);
            btnChangelogMore?.ApplyPalette(palette);
            aboutCard?.ApplyPalette(palette);
            btnAboutWeb?.ApplyPalette(palette);
            btnAboutGuide?.ApplyPalette(palette);
            btnAboutCopyQq?.ApplyPalette(palette);

            btnUndoDraft?.ApplyPalette(palette);
            btnResetDefaults?.ApplyPalette(palette);
            btnSaveDraft?.ApplyPalette(palette);
            if (lblFooterStatus != null) lblFooterStatus.BackColor = palette.SettingsSurface;
            ValidateAndRefreshStatus();

            RestyleStylePage(palette);
            Invalidate(true);
        }

        private void RestyleLabels(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label lbl && lbl.Tag is string role)
                {
                    switch (role)
                    {
                        case "surface-heading": lbl.BackColor = palette.SettingsSurface; lbl.ForeColor = palette.Ink; break;
                        case "surface-muted": lbl.BackColor = palette.SettingsSurface; lbl.ForeColor = palette.SettingsMuted; break;
                        case "group-title": lbl.BackColor = palette.SettingsGroup; lbl.ForeColor = palette.Ink; break;
                        case "group-muted": lbl.BackColor = palette.SettingsGroup; lbl.ForeColor = palette.SettingsMuted; break;
                        case "group-accent": lbl.BackColor = palette.SettingsGroup; lbl.ForeColor = palette.SettingsAccent; break;
                        case "group-danger": lbl.BackColor = palette.SettingsGroup; lbl.ForeColor = palette.Danger; break;
                        case "group-caution": lbl.BackColor = palette.SettingsGroup; lbl.ForeColor = palette.Caution; break;
                    }
                }
                if (c.HasChildren) RestyleLabels(c);
            }
        }

        private void ConfigForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            CancelShortcutCapture();
            if (e.CloseReason != CloseReason.UserClosing) return;
            if (draft.Equals(baseline)) return;

            bool discard = ThemedDialog.Confirm(this, "未保存的更改",
                "当前设置尚未保存，关闭后修改将丢失。确定要关闭设置窗口吗？",
                confirmLabel: "放弃更改", destructive: true, cancelLabel: "继续编辑", theme: currentTheme);
            if (!discard) e.Cancel = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, currentTheme);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84)
            {
                int lp = m.LParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                int code = FormChrome.HitTest(this, PointToClient(new Point(x, y)), Math.Max(Padding.Left, 4));
                if (code != 0) m.Result = (IntPtr)code;
            }
        }

        private sealed class SettingsDraft
        {
            internal bool Startup, ShowInTaskbar, Incognito, NoteEdgeDock, TodoEdgeDock;
            internal bool ReminderPopup, ReminderSound;
            internal string TodoDefaultReminder, TodoDefaultPriority;
            internal Dictionary<string, string> Hotkeys = new Dictionary<string, string>(StringComparer.Ordinal);
            internal NoteStyle NoteStyle = new NoteStyle();
            internal int ThemeId;
            internal string NotesPath, TodosPath, ImagesPath;

            internal static SettingsDraft Load()
            {
                var d = new SettingsDraft
                {
                    Startup = bool.TryParse(InitConfig.GetConfigValue("checkBox1"), out bool s1) && s1,
                    ShowInTaskbar = InitConfig.ShowTaskbarIcons,
                    Incognito = Storage.Incognito,
                    NoteEdgeDock = InitConfig.NoteEdgeDock,
                    TodoEdgeDock = InitConfig.TodoEdgeDock,
                    ReminderPopup = InitConfig.ReminderPopupEnabled,
                    ReminderSound = InitConfig.ReminderSoundEnabled,
                    TodoDefaultReminder = InitConfig.GetConfigValue(InitConfig.TodoDefaultReminderKey) ?? "15",
                    TodoDefaultPriority = InitConfig.GetConfigValue(InitConfig.TodoDefaultPriorityKey) ?? "normal",
                    Hotkeys = GlobalHotkeys.ReadAll(),
                    NoteStyle = NoteStyle.Load(),
                    ThemeId = NoteTheme.DisplayThemeId(NoteTheme.Current().Id),
                    NotesPath = InitConfig.GetConfigValue("notesPath") ?? "",
                    TodosPath = InitConfig.GetConfigValue(InitConfig.TodosPathKey) ?? "",
                    ImagesPath = InitConfig.GetConfigValue("imagesPath") ?? ""
                };
                return d;
            }

            internal SettingsDraft Clone()
            {
                var copy = new SettingsDraft
                {
                    Startup = Startup,
                    ShowInTaskbar = ShowInTaskbar,
                    Incognito = Incognito,
                    NoteEdgeDock = NoteEdgeDock,
                    TodoEdgeDock = TodoEdgeDock,
                    ReminderPopup = ReminderPopup,
                    ReminderSound = ReminderSound,
                    TodoDefaultReminder = TodoDefaultReminder,
                    TodoDefaultPriority = TodoDefaultPriority,
                    Hotkeys = new Dictionary<string, string>(Hotkeys, StringComparer.Ordinal),
                    NoteStyle = new NoteStyle
                    {
                        Size = NoteStyle.Size,
                        WindowOpacity = NoteStyle.WindowOpacity,
                        ListStyle = NoteStyle.ListStyle,
                        TextPreset = NoteStyle.TextPreset,
                        MarkPreset = NoteStyle.MarkPreset,
                        TextColor = NoteStyle.TextColor,
                        MarkColor = NoteStyle.MarkColor,
                        MarkBold = NoteStyle.MarkBold,
                        Continue = NoteStyle.Continue,
                        ReuseSize = NoteStyle.ReuseSize
                    },
                    ThemeId = ThemeId,
                    NotesPath = NotesPath,
                    TodosPath = TodosPath,
                    ImagesPath = ImagesPath
                };
                return copy;
            }

            internal void ApplyPageDefaults(int page)
            {
                var def = InitConfig.DefaultValues();
                if (page == 0)
                {
                    Startup = bool.Parse(def["checkBox1"]);
                    ShowInTaskbar = bool.Parse(def["showInTaskbar"]);
                    Incognito = bool.Parse(def["checkBox3"]);
                    NoteEdgeDock = bool.Parse(def[InitConfig.NoteEdgeDockKey]);
                    TodoEdgeDock = bool.Parse(def[InitConfig.TodoEdgeDockKey]);
                    ReminderPopup = bool.Parse(def[InitConfig.ReminderPopupKey]);
                    ReminderSound = def["remindMode"] == "1";
                    TodoDefaultReminder = def[InitConfig.TodoDefaultReminderKey];
                    TodoDefaultPriority = def[InitConfig.TodoDefaultPriorityKey];
                }
                else if (page == 1)
                {
                    foreach (string k in GlobalHotkeys.AllKeys)
                        Hotkeys[k] = def[k];
                }
                else if (page == 2)
                {
                    NoteStyle = new NoteStyle();
                    ThemeId = int.Parse(def["theme"], CultureInfo.InvariantCulture);
                }
                else if (page == 3)
                {
                    NotesPath = def["notesPath"];
                    TodosPath = def[InitConfig.TodosPathKey];
                    ImagesPath = def["imagesPath"];
                }
            }

            internal void ApplyAllDefaults()
            {
                for (int i = 0; i < 4; i++) ApplyPageDefaults(i);
            }

            internal Dictionary<string, string> ToConfigMap()
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["checkBox1"] = Startup.ToString(),
                    ["showInTaskbar"] = ShowInTaskbar.ToString(),
                    ["checkBox3"] = Incognito.ToString(),
                    [InitConfig.NoteEdgeDockKey] = NoteEdgeDock.ToString(),
                    [InitConfig.TodoEdgeDockKey] = TodoEdgeDock.ToString(),
                    [InitConfig.ReminderPopupKey] = ReminderPopup.ToString(),
                    ["remindMode"] = ReminderSound ? "1" : "0",
                    [InitConfig.TodoDefaultReminderKey] = TodoDefaultReminder,
                    [InitConfig.TodoDefaultPriorityKey] = TodoDefaultPriority,
                    ["pasteShortcutVersion"] = "3",
                    ["theme"] = NoteTheme.DisplayThemeId(ThemeId).ToString(CultureInfo.InvariantCulture),
                    ["notesPath"] = NotesPath,
                    [InitConfig.TodosPathKey] = TodosPath,
                    ["imagesPath"] = ImagesPath
                };
                foreach (var k in GlobalHotkeys.AllKeys)
                    map[k] = Hotkeys.TryGetValue(k, out string v) ? v : "None";
                NoteStyle.WriteTo(map);
                return map;
            }

            public bool Equals(SettingsDraft other)
            {
                if (other == null) return false;
                if (Startup != other.Startup || ShowInTaskbar != other.ShowInTaskbar ||
                    Incognito != other.Incognito || NoteEdgeDock != other.NoteEdgeDock ||
                    TodoEdgeDock != other.TodoEdgeDock || ReminderPopup != other.ReminderPopup ||
                    ReminderSound != other.ReminderSound ||
                    !string.Equals(TodoDefaultReminder, other.TodoDefaultReminder, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(TodoDefaultPriority, other.TodoDefaultPriority, StringComparison.OrdinalIgnoreCase) ||
                    ThemeId != other.ThemeId ||
                    !string.Equals(NotesPath, other.NotesPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(TodosPath, other.TodosPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(ImagesPath, other.ImagesPath, StringComparison.OrdinalIgnoreCase))
                    return false;

                foreach (var k in GlobalHotkeys.AllKeys)
                {
                    Hotkeys.TryGetValue(k, out string a);
                    other.Hotkeys.TryGetValue(k, out string b);
                    if (!string.Equals(a ?? "None", b ?? "None", StringComparison.OrdinalIgnoreCase)) return false;
                }

                var s1 = NoteStyle;
                var s2 = other.NoteStyle;
                return s1.Size == s2.Size && s1.WindowOpacity == s2.WindowOpacity && s1.ListStyle == s2.ListStyle &&
                    s1.TextPreset == s2.TextPreset && s1.MarkPreset == s2.MarkPreset &&
                    s1.TextColor.ToArgb() == s2.TextColor.ToArgb() && s1.MarkColor.ToArgb() == s2.MarkColor.ToArgb() &&
                    s1.MarkBold == s2.MarkBold && s1.Continue == s2.Continue && s1.ReuseSize == s2.ReuseSize;
            }
        }
    }
}
