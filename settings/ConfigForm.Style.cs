using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes.settings
{
    public partial class ConfigForm
    {
        private Panel stylePage;
        private StylePreviewCard stylePreview;
        private SettingsGroupCard styleDefaultCard, styleQuickCard;
        private SettingsSegmentBar fontSizeSegment, reuseSizeSegment;
        private SettingsButton btnSizeMinus, btnSizePlus;
        private TextBox txtFontSize;
        private SettingsInputHost fontSizeBox;
        private StyleColors bodyColors, markColors;
        private ThemeSwatchButton[] themeSwatches;
        private WindowOpacityControl bgOpacitySlider;
        private Label lblBgOpacityVal, lblContrastWarning;
        private ListStyleCardButton[] listStyleBtns;
        private SettingsCheckBox chkMarkBold, chkContinueStyle;
        private bool syncingStyleUi;

        private void BuildStylePage()
        {
            stylePage = CreatePageHost();

            var lblPreviewTitle = CreateSectionLabel("预览");
            var lblPreviewHint = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsSurface,
                TextAlign = ContentAlignment.MiddleRight,
                Text = "在便签内右键选择「文本格式」",
                Tag = "surface-muted"
            };
            stylePreview = new StylePreviewCard(this);
            stylePage.Controls.AddRange(new Control[] { lblPreviewTitle, lblPreviewHint, stylePreview });

            var lblGroup1 = CreateSectionLabel("新便签默认样式");
            styleDefaultCard = new SettingsGroupCard(palette);
            stylePage.Controls.Add(lblGroup1);
            stylePage.Controls.Add(styleDefaultCard);

            // Row 1: 字号 (小 / 中 / 大 + - box +)
            var lblSize = CreateRowTitle("正文字号");
            fontSizeSegment = new SettingsSegmentBar(new[] { "小", "中", "大" }, palette);
            fontSizeSegment.SelectedIndexChanged += (s, e) =>
            {
                if (syncingStyleUi) return;
                int sz = fontSizeSegment.SelectedIndex == 0 ? 12 : fontSizeSegment.SelectedIndex == 2 ? 18 : 14;
                SetDraftFontSize(sz);
            };
            btnSizeMinus = new SettingsButton("−", SettingsButtonKind.Secondary, palette);
            btnSizeMinus.Click += (s, e) => SetDraftFontSize(draft.NoteStyle.Size - 1);
            btnSizePlus = new SettingsButton("+", SettingsButtonKind.Secondary, palette);
            btnSizePlus.Click += (s, e) => SetDraftFontSize(draft.NoteStyle.Size + 1);
            txtFontSize = new TextBox
            {
                TextAlign = HorizontalAlignment.Center,
                Font = fBase
            };
            txtFontSize.Leave += (s, e) => CommitFontSizeInput();
            txtFontSize.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitFontSizeInput(); }
            };
            fontSizeBox = new SettingsInputHost(txtFontSize, palette);
            styleDefaultCard.Controls.AddRange(new Control[] { lblSize, fontSizeSegment, btnSizeMinus, fontSizeBox, btnSizePlus });

            // Row 2: 正文颜色
            var lblBodyCol = CreateRowTitle("正文颜色");
            bodyColors = new StyleColors(palette.Theme)
            {
                AccessibleName = "正文颜色",
                Sample = () => "整理本周计划"
            };
            bodyColors.Preview = c => { stylePreview.BodyPreview = c; stylePreview.Invalidate(); };
            bodyColors.Chosen += c =>
            {
                draft.NoteStyle.TextPreset = bodyColors.ChosenPreset;
                draft.NoteStyle.TextColor = draft.NoteStyle.TextPreset == 0 ? c : NoteStyle.Colors[draft.NoteStyle.TextPreset];
                OnDraftChanged();
                stylePreview.Invalidate();
            };
            styleDefaultCard.Controls.AddRange(new Control[] { lblBodyCol, bodyColors });

            // Row 3: 默认主题 (10 SelectableThemes)
            var lblTheme = CreateRowTitle("默认主题");
            var selectable = NoteTheme.SelectableThemes;
            themeSwatches = new ThemeSwatchButton[selectable.Count];
            styleDefaultCard.Controls.Add(lblTheme);
            for (int i = 0; i < selectable.Count; i++)
            {
                var themeChoice = selectable[i];
                var sw = new ThemeSwatchButton(themeChoice, () => draft.ThemeId == themeChoice.Id, palette);
                toolTip.SetToolTip(sw, themeChoice.Name);
                sw.Click += (s, e) =>
                {
                    draft.ThemeId = themeChoice.Id;
                    RefreshStyleColorsUi();
                    OnDraftChanged();
                };
                themeSwatches[i] = sw;
                styleDefaultCard.Controls.Add(sw);
            }

            // Row 4: 背景透明度
            var lblOpacity = CreateRowTitle("背景透明度");
            bgOpacitySlider = new WindowOpacityControl(palette.Theme)
            {
                SliderOnly = true,
                ResetValue = 100,
                SurfaceBackColor = palette.SettingsGroup
            };
            bgOpacitySlider.Preview = v =>
            {
                draft.NoteStyle.WindowOpacity = v;
                lblBgOpacityVal.Text = v + "%";
                stylePreview.Invalidate();
                OnDraftChanged();
            };
            bgOpacitySlider.Commit = v =>
            {
                draft.NoteStyle.WindowOpacity = v;
                lblBgOpacityVal.Text = v + "%";
                stylePreview.Invalidate();
                OnDraftChanged();
            };
            lblBgOpacityVal = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.SettingsMuted,
                BackColor = palette.SettingsGroup,
                TextAlign = ContentAlignment.MiddleRight,
                Cursor = Cursors.Hand,
                Tag = "group-muted"
            };
            lblBgOpacityVal.Click += (s, e) =>
            {
                bgOpacitySlider.SetValue(100);
                draft.NoteStyle.WindowOpacity = 100;
                lblBgOpacityVal.Text = "100%";
                stylePreview.Invalidate();
                OnDraftChanged();
            };
            styleDefaultCard.Controls.AddRange(new Control[] { lblOpacity, bgOpacitySlider, lblBgOpacityVal });

            // Row 5: 窗口大小
            var lblWinSize = CreateRowTitle("窗口大小");
            reuseSizeSegment = new SettingsSegmentBar(new[] { "默认", "沿用上次" }, palette);
            reuseSizeSegment.SelectedIndexChanged += (s, e) =>
            {
                if (syncingStyleUi) return;
                draft.NoteStyle.ReuseSize = reuseSizeSegment.SelectedIndex == 1;
                OnDraftChanged();
            };
            styleDefaultCard.Controls.AddRange(new Control[] { lblWinSize, reuseSizeSegment });

            // Quick edit group
            var lblGroup2 = CreateSectionLabel("快捷编辑");
            styleQuickCard = new SettingsGroupCard(palette);
            stylePage.Controls.Add(lblGroup2);
            stylePage.Controls.Add(styleQuickCard);

            // Row 1: 默认项目符号 (5 vector preview tiles)
            var lblList = CreateRowTitle("默认项目符号");
            listStyleBtns = new ListStyleCardButton[NoteStyle.ListNames.Length];
            styleQuickCard.Controls.Add(lblList);
            for (int i = 0; i < NoteStyle.ListNames.Length; i++)
            {
                int idx = i;
                var lb = new ListStyleCardButton(idx, NoteStyle.ListShortNames[idx], () => draft.NoteStyle.ListStyle == idx, palette);
                toolTip.SetToolTip(lb, NoteStyle.ListNames[idx]);
                lb.Click += (s, e) =>
                {
                    draft.NoteStyle.ListStyle = idx;
                    foreach (var b in listStyleBtns) b.Invalidate();
                    stylePreview.Invalidate();
                    OnDraftChanged();
                };
                listStyleBtns[i] = lb;
                styleQuickCard.Controls.Add(lb);
            }

            // Row 2: 一键标注颜色 + 同时加粗 + 对比度守卫提示
            var lblMarkCol = CreateRowTitle("一键标注");
            markColors = new StyleColors(palette.Theme)
            {
                AccessibleName = "标注颜色",
                Sample = () => "周五前交初稿"
            };
            markColors.Preview = c => { stylePreview.MarkPreview = c; stylePreview.Invalidate(); };
            markColors.Chosen += c =>
            {
                draft.NoteStyle.MarkPreset = markColors.ChosenPreset;
                draft.NoteStyle.MarkColor = draft.NoteStyle.MarkPreset == 0 ? c : NoteStyle.Colors[draft.NoteStyle.MarkPreset];
                UpdateContrastWarning();
                OnDraftChanged();
                stylePreview.Invalidate();
            };
            chkMarkBold = new SettingsCheckBox("同时加粗", null, palette) { Compact = true };
            chkMarkBold.CheckedChanged += (s, e) =>
            {
                if (syncingStyleUi) return;
                draft.NoteStyle.MarkBold = chkMarkBold.Checked;
                stylePreview.Invalidate();
                OnDraftChanged();
            };
            lblContrastWarning = new Label
            {
                AutoSize = false,
                Font = fSmall,
                ForeColor = palette.Caution,
                BackColor = palette.SettingsGroup,
                Text = "当前标注颜色与主题背景对比度偏低，可能影响辨认",
                Visible = false,
                Tag = "group-caution"
            };
            styleQuickCard.Controls.AddRange(new Control[] { lblMarkCol, markColors, chkMarkBold, lblContrastWarning });

            // Row 3: 换行沿用格式
            chkContinueStyle = new SettingsCheckBox("换行沿用格式", "在便签内按 Enter 时延续当前项目符号与标注", palette);
            chkContinueStyle.CheckedChanged += (s, e) =>
            {
                if (syncingStyleUi) return;
                draft.NoteStyle.Continue = chkContinueStyle.Checked;
                OnDraftChanged();
            };
            styleQuickCard.Controls.Add(chkContinueStyle);

            stylePage.Resize += (s, e) => LayoutStylePage(lblPreviewTitle, lblPreviewHint, lblGroup1, lblSize, lblBodyCol, lblTheme, lblOpacity, lblWinSize,
                lblGroup2, lblList, lblMarkCol);
            LayoutStylePage(lblPreviewTitle, lblPreviewHint, lblGroup1, lblSize, lblBodyCol, lblTheme, lblOpacity, lblWinSize,
                lblGroup2, lblList, lblMarkCol);
        }

        private void LayoutStylePage(Label lblPreviewTitle, Label lblPreviewHint, Label lblGroup1, Label lblSize, Label lblBodyCol, Label lblTheme, Label lblOpacity, Label lblWinSize,
            Label lblGroup2, Label lblList, Label lblMarkCol)
        {
            if (stylePage == null) return;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int padX = Dpi(20);
            int padY = Dpi(12);
            int cardPadY = Dpi(3);
            int insetX = Dpi(3);
            int w = Math.Max(200, stylePage.ClientSize.Width - padX * 2);
            int innerPad = Dpi(16);

            lblPreviewTitle.SetBounds(padX, padY, Dpi(68), Dpi(22));
            lblPreviewHint.SetBounds(lblPreviewTitle.Right + Dpi(8), padY, Math.Max(80, w - Dpi(76)), Dpi(22));
            stylePreview.SetBounds(padX, lblPreviewTitle.Bottom + Dpi(6), w, Dpi(80));
            lblGroup1.SetBounds(padX, stylePreview.Bottom + Dpi(12), w, Dpi(22));

            int rowH = Dpi(40);
            int y = cardPadY;
            var dividers1 = new List<int>();

            // Row 1: Size
            lblSize.SetBounds(innerPad, y + Dpi(2), Dpi(96), rowH - Dpi(4));
            int plusW = Dpi(28);
            int boxW = Dpi(46);
            int numGroupW = plusW * 2 + boxW + Dpi(8);
            int segW = Math.Max(Dpi(108), Math.Min(Dpi(150), w - innerPad * 2 - Dpi(106) - numGroupW - Dpi(10)));
            int rightEdge = w - innerPad;
            btnSizePlus.SetBounds(rightEdge - plusW, y + (rowH - Dpi(28)) / 2, plusW, Dpi(28));
            fontSizeBox.SetBounds(btnSizePlus.Left - Dpi(4) - boxW, y + (rowH - Dpi(28)) / 2, boxW, Dpi(28));
            btnSizeMinus.SetBounds(fontSizeBox.Left - Dpi(4) - plusW, y + (rowH - Dpi(28)) / 2, plusW, Dpi(28));
            fontSizeSegment.SetBounds(btnSizeMinus.Left - Dpi(10) - segW, y + (rowH - Dpi(28)) / 2, segW, Dpi(28));
            y += rowH;
            dividers1.Add(y);
            y += 1;

            // Row 2: Body colors
            lblBodyCol.SetBounds(innerPad, y + Dpi(2), Dpi(96), rowH - Dpi(4));
            bodyColors.SetBounds(rightEdge - Dpi(236), y + (rowH - Dpi(30)) / 2, Dpi(236), Dpi(30));
            y += rowH;
            dividers1.Add(y);
            y += 1;

            // Row 3: Default themes (5 x 2 grid)
            int themeRowH = Dpi(74);
            lblTheme.SetBounds(innerPad, y + Dpi(7), Dpi(96), Dpi(28));
            int swW = Dpi(36), swH = Dpi(26), swGapX = Dpi(8), swGapY = Dpi(6);
            int gridStartX = rightEdge - (5 * swW + 4 * swGapX);
            for (int i = 0; i < themeSwatches.Length; i++)
            {
                int col = i % 5;
                int row = i / 5;
                themeSwatches[i].SetBounds(gridStartX + col * (swW + swGapX), y + Dpi(8) + row * (swH + swGapY), swW, swH);
            }
            y += themeRowH;
            dividers1.Add(y);
            y += 1;

            // Row 4: Opacity
            lblOpacity.SetBounds(innerPad, y + Dpi(2), Dpi(96), rowH - Dpi(4));
            lblBgOpacityVal.SetBounds(rightEdge - Dpi(44), y + Dpi(2), Dpi(44), rowH - Dpi(4));
            bgOpacitySlider.SetBounds(lblBgOpacityVal.Left - Dpi(176), y + (rowH - Dpi(26)) / 2, Dpi(172), Dpi(26));
            y += rowH;
            dividers1.Add(y);
            y += 1;

            // Row 5: Reuse size
            lblWinSize.SetBounds(innerPad, y + Dpi(2), Dpi(96), rowH - Dpi(4));
            reuseSizeSegment.SetBounds(rightEdge - Dpi(160), y + (rowH - Dpi(28)) / 2, Dpi(160), Dpi(28));
            y += rowH;

            styleDefaultCard.SetDividers(dividers1);
            styleDefaultCard.SetBounds(padX, lblGroup1.Bottom + Dpi(6), w, y + cardPadY);

            // Group 2: Quick Edit
            lblGroup2.SetBounds(padX, styleDefaultCard.Bottom + Dpi(14), w, Dpi(22));
            int y2 = cardPadY;
            var dividers2 = new List<int>();

            int listRowH = Dpi(52);
            lblList.SetBounds(innerPad, y2 + Dpi(2), Dpi(106), listRowH - Dpi(4));
            int lw = Dpi(44), lh = Dpi(36), lgap = Dpi(6);
            int lx = rightEdge - (listStyleBtns.Length * lw + (listStyleBtns.Length - 1) * lgap);
            for (int i = 0; i < listStyleBtns.Length; i++)
                listStyleBtns[i].SetBounds(lx + i * (lw + lgap), y2 + (listRowH - lh) / 2, lw, lh);
            y2 += listRowH;
            dividers2.Add(y2);
            y2 += 1;

            int markRowH = lblContrastWarning.Visible ? Dpi(64) : Dpi(42);
            lblMarkCol.SetBounds(innerPad, y2 + Dpi(2), Dpi(94), Dpi(38));
            int boldW = chkMarkBold.PreferredCompactWidth(s);
            chkMarkBold.SetBounds(rightEdge - boldW, y2 + Dpi(6), boldW, Dpi(30));
            markColors.SetBounds(chkMarkBold.Left - Dpi(8) - Dpi(228), y2 + Dpi(6), Dpi(228), Dpi(30));
            lblContrastWarning.SetBounds(innerPad, y2 + Dpi(40), w - innerPad * 2, Dpi(18));
            y2 += markRowH;
            dividers2.Add(y2);
            y2 += 1;

            int contH = chkContinueStyle.PreferredRowHeight(s);
            chkContinueStyle.SetBounds(insetX, y2, w - insetX * 2, contH);
            y2 += contH;

            styleQuickCard.SetDividers(dividers2);
            styleQuickCard.SetBounds(padX, lblGroup2.Bottom + Dpi(6), w, y2 + cardPadY);
        }

        private void SyncStyleControlsFromDraft()
        {
            syncingStyleUi = true;
            try
            {
                var st = draft.NoteStyle;
                txtFontSize.Text = st.Size.ToString(CultureInfo.InvariantCulture);
                fontSizeSegment.SetIndexSilent(st.Size <= 12 ? 0 : st.Size >= 18 ? 2 : 1);
                reuseSizeSegment.SetIndexSilent(st.ReuseSize ? 1 : 0);
                bgOpacitySlider.SetValue(st.WindowOpacity);
                lblBgOpacityVal.Text = st.WindowOpacity + "%";
                chkMarkBold.SetCheckedSilent(st.MarkBold);
                chkContinueStyle.SetCheckedSilent(st.Continue);
                RefreshStyleColorsUi();
                foreach (var lb in listStyleBtns) lb.Invalidate();
            }
            finally { syncingStyleUi = false; }
        }

        private void RefreshStyleColorsUi()
        {
            var draftTheme = NoteTheme.Resolve(draft.ThemeId);
            bodyColors.InkTheme = markColors.InkTheme = draftTheme;
            bodyColors.Value = draft.NoteStyle.BodyInk(draftTheme);
            markColors.Value = draft.NoteStyle.MarkInk(draftTheme);
            bodyColors.Invalidate();
            markColors.Invalidate();
            if (themeSwatches != null) foreach (var sw in themeSwatches) sw.Invalidate();
            stylePreview.Invalidate();
            UpdateContrastWarning();
        }

        private void UpdateContrastWarning()
        {
            if (lblContrastWarning == null) return;
            var draftTheme = NoteTheme.Resolve(draft.ThemeId);
            Color bg = draftTheme.EffectiveCardBase;
            Color fg = draft.NoteStyle.MarkInk(draftTheme);
            bool lowContrast = ContrastRatio(fg, bg) < 3.0;
            if (lblContrastWarning.Visible != lowContrast)
            {
                lblContrastWarning.Visible = lowContrast;
                stylePage?.PerformLayout();
            }
        }

        private static double RelativeLuminance(Color c)
        {
            double Comp(byte v)
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Comp(c.R) + 0.7152 * Comp(c.G) + 0.0722 * Comp(c.B);
        }

        private static double ContrastRatio(Color a, Color b)
        {
            double la = RelativeLuminance(a) + 0.05;
            double lb = RelativeLuminance(b) + 0.05;
            return la > lb ? la / lb : lb / la;
        }

        private void SetDraftFontSize(int size)
        {
            int clamped = Math.Max(NoteStyle.MinSize, Math.Min(NoteStyle.MaxSize, size));
            draft.NoteStyle.Size = clamped;
            syncingStyleUi = true;
            try
            {
                txtFontSize.Text = clamped.ToString(CultureInfo.InvariantCulture);
                fontSizeSegment.SetIndexSilent(clamped <= 12 ? 0 : clamped >= 18 ? 2 : 1);
            }
            finally { syncingStyleUi = false; }
            stylePreview.Invalidate();
            OnDraftChanged();
        }

        private void CommitFontSizeInput()
        {
            if (int.TryParse(txtFontSize.Text.Trim(), out int val)) SetDraftFontSize(val);
            else txtFontSize.Text = draft.NoteStyle.Size.ToString(CultureInfo.InvariantCulture);
        }

        private void RestyleStylePage(DesktopPalette p)
        {
            if (stylePage == null) return;
            styleDefaultCard?.ApplyPalette(p);
            styleQuickCard?.ApplyPalette(p);
            fontSizeSegment?.ApplyPalette(p);
            reuseSizeSegment?.ApplyPalette(p);
            btnSizeMinus?.ApplyPalette(p);
            btnSizePlus?.ApplyPalette(p);
            fontSizeBox?.ApplyPalette(p);
            if (lblBgOpacityVal != null)
            {
                lblBgOpacityVal.BackColor = p.SettingsGroup;
                lblBgOpacityVal.ForeColor = p.SettingsMuted;
            }
            if (lblContrastWarning != null)
            {
                lblContrastWarning.BackColor = p.SettingsGroup;
                lblContrastWarning.ForeColor = p.Caution;
            }
            if (bgOpacitySlider != null)
            {
                bgOpacitySlider.Palette = p.Theme;
                bgOpacitySlider.SurfaceBackColor = p.SettingsGroup;
                bgOpacitySlider.Invalidate();
            }
            chkMarkBold?.ApplyPalette(p);
            chkContinueStyle?.ApplyPalette(p);
            if (bodyColors != null) { bodyColors.Palette = p.Theme; bodyColors.Invalidate(); }
            if (markColors != null) { markColors.Palette = p.Theme; markColors.Invalidate(); }
            if (themeSwatches != null) foreach (var sw in themeSwatches) sw.ApplyPalette(p);
            if (listStyleBtns != null) foreach (var lb in listStyleBtns) lb.ApplyPalette(p);
            stylePreview?.Invalidate();
        }

        private sealed class StylePreviewCard : Control
        {
            private readonly ConfigForm owner;
            internal Color? BodyPreview, MarkPreview;

            internal StylePreviewCard(ConfigForm parent)
            {
                owner = parent;
                DoubleBuffered = true;
                TabStop = false;
                SetStyle(ControlStyles.ResizeRedraw, true);
                AccessibleName = "新便签样式预览";
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = owner.palette;
                var draftTheme = NoteTheme.Resolve(owner.draft.ThemeId);
                var st = owner.draft.NoteStyle;
                float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;

                g.Clear(p.SettingsSurface);
                var outer = new Rectangle(0, 0, Width - 1, Height - 1);
                if (outer.Width < 16 || outer.Height < 16) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                int outerR = (int)Math.Round(8 * s);
                using (var outerPath = ToolIconButton.RoundedPath(outer, outerR))
                {
                    var save = g.Save();
                    g.SetClip(outerPath, CombineMode.Intersect);
                    Color c1 = p.Dark ? Color.FromArgb(37, 49, 68) : Color.FromArgb(245, 246, 248);
                    Color c2 = p.Dark ? Color.FromArgb(27, 36, 52) : Color.FromArgb(228, 231, 236);
                    if (st.WindowOpacity < 100)
                    {
                        int cell = Math.Max(4, (int)Math.Round(7 * s));
                        using (var b1 = new SolidBrush(c1))
                        using (var b2 = new SolidBrush(c2))
                        {
                            g.FillRectangle(b1, outer);
                            for (int y = 0; y < Height; y += cell)
                                for (int x = ((y / cell) % 2) * cell; x < Width; x += cell * 2)
                                    g.FillRectangle(b2, x, y, cell, cell);
                        }
                    }

                    float alpha = st.WindowOpacity / 100f;
                    if (draftTheme.IsArtwork)
                    {
                        ThemeArt.DrawArtwork(g, outer, draftTheme);
                        if (alpha < 0.99f)
                        {
                            using (var veil = new SolidBrush(Color.FromArgb((int)Math.Round((1f - alpha) * 180), c1)))
                                g.FillRectangle(veil, outer);
                        }
                    }
                    else
                    {
                        using (var fill = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * 255), draftTheme.Body)))
                            g.FillRectangle(fill, outer);
                    }
                    g.Restore(save);

                    int padX = (int)Math.Round(12 * s);
                    int textW = Math.Max(40, outer.Width - padX * 2);
                    int styleIdx = Math.Max(0, Math.Min(4, st.ListStyle));
                    string prefix1 = (new[] { "•", "1.", "一、", "(1)", "☑" })[styleIdx];
                    string prefix2 = (new[] { "•", "2.", "二、", "(2)", "☐" })[styleIdx];
                    Color bodyInk = BodyPreview ?? st.BodyInk(draftTheme);
                    if (bodyInk.IsEmpty) bodyInk = draftTheme.Text;
                    Color markInk = MarkPreview ?? st.MarkInk(draftTheme);
                    if (markInk.IsEmpty) markInk = bodyInk;

                    if (st.Size > 26)
                    {
                        // Compact single-line sample when large font sizes exceed two-line height (matches WPF).
                        string part1 = prefix1 + " 计划   ";
                        string part2 = prefix2 + " 交稿";
                        using (var f1 = new Font("Microsoft YaHei UI", st.Size * s, FontStyle.Regular, GraphicsUnit.Pixel))
                        using (var f2 = new Font("Microsoft YaHei UI", st.Size * s, st.MarkBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                        {
                            int w1 = TextRenderer.MeasureText(g, part1, f1, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                            var r1 = new Rectangle(outer.X + padX, outer.Y, Math.Min(textW, w1 + (int)Math.Round(4 * s)), outer.Height);
                            TextRenderer.DrawText(g, part1, f1, r1, bodyInk,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                            int x2 = outer.X + padX + w1;
                            int w2 = outer.Right - padX - x2;
                            if (w2 > 8)
                            {
                                TextRenderer.DrawText(g, part2, f2, new Rectangle(x2, outer.Y, w2, outer.Height), markInk,
                                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                            }
                        }
                    }
                    else
                    {
                        int rawLineH = Math.Max((int)Math.Round(20 * s), (int)Math.Round(st.Size * s * 1.44f));
                        int lineH = Math.Min((outer.Height - (int)Math.Round(6 * s)) / 2, rawLineH);
                        int startY = outer.Y + (outer.Height - lineH * 2) / 2;
                        for (int i = 0; i < 2; i++)
                        {
                            Color ink = i == 0 ? bodyInk : markInk;
                            string text = (i == 0 ? prefix1 : prefix2) + "  " + (i == 0 ? "整理本周计划" : "周五前交初稿");
                            var lineRect = new Rectangle(outer.X + padX, startY + i * lineH, textW, lineH);
                            using (var font = new Font("Microsoft YaHei UI", st.Size * s, i == 1 && st.MarkBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                                TextRenderer.DrawText(g, text, font, lineRect, ink,
                                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        }
                    }

                    using (var border = new Pen(p.SettingsLine))
                        g.DrawPath(border, outerPath);
                }
            }
        }

        private sealed class ThemeSwatchButton : Control
        {
            private readonly NoteTheme themeChoice;
            private readonly Func<bool> isSelected;
            private DesktopPalette hostPalette;
            private bool hover;

            internal ThemeSwatchButton(NoteTheme themeChoice, Func<bool> isSelected, DesktopPalette hostPalette)
            {
                this.themeChoice = themeChoice;
                this.isSelected = isSelected;
                this.hostPalette = hostPalette;
                AccessibleName = themeChoice.Name;
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; Invalidate(); };
            }

            internal void ApplyPalette(DesktopPalette p) { hostPalette = p; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
                g.Clear(hostPalette.SettingsGroup);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                bool sel = isSelected();
                var rect = Rectangle.Inflate(ClientRectangle, -2, -2);
                int r = (int)Math.Round(6 * s);

                using (var path = ToolIconButton.RoundedPath(rect, r))
                {
                    if (themeChoice.IsArtwork)
                    {
                        var bmp = ThemeArt.GetSwatchBitmap(themeChoice);
                        if (bmp != null)
                        {
                            var save = g.Save();
                            g.SetClip(path, CombineMode.Intersect);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(bmp, rect);
                            g.Restore(save);
                        }
                        else
                        {
                            using (var b = new SolidBrush(themeChoice.Body)) g.FillPath(b, path);
                        }
                    }
                    else
                    {
                        using (var b = new SolidBrush(themeChoice.Body)) g.FillPath(b, path);
                    }

                    using (var pen = new Pen(sel ? hostPalette.Accent : hover ? hostPalette.Icon : themeChoice.Divider, sel ? 1.8f : 1f))
                        g.DrawPath(pen, path);
                }

                if (sel)
                {
                    var ring = new Rectangle(rect.Right - (int)Math.Round(12 * s), rect.Bottom - (int)Math.Round(12 * s), (int)Math.Round(10 * s), (int)Math.Round(10 * s));
                    using (var b = new SolidBrush(hostPalette.Accent)) g.FillEllipse(b, ring);
                    ToolIconButton.DrawVectorGlyph(g, "check", RectangleF.Inflate(ring, -1.5f * s, -1.5f * s), hostPalette.PrimaryInk, 1.5f);
                }
            }
        }

        private sealed class ListStyleCardButton : Control
        {
            private readonly int index;
            private readonly string caption;
            private readonly Func<bool> isSelected;
            private DesktopPalette palette;
            private bool hover;
            private readonly Font font;

            internal ListStyleCardButton(int index, string caption, Func<bool> isSelected, DesktopPalette palette)
            {
                this.index = index;
                this.caption = caption;
                this.isSelected = isSelected;
                this.palette = palette;
                Text = caption;
                AccessibleName = NoteStyle.ListNames[index];
                font = new Font("Microsoft YaHei UI", 8f);
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; Invalidate(); };
            }

            internal void ApplyPalette(DesktopPalette p) { palette = p; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
                g.Clear(palette.SettingsGroup);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                bool sel = isSelected();
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                Color bg = sel ? palette.SettingsSelected : hover ? DesktopPalette.Over(palette.SettingsInput, palette.SettingsRowHover) : palette.SettingsInput;
                Color border = sel ? palette.Accent : palette.SettingsLine;

                using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(6 * s)))
                using (var fill = new SolidBrush(bg))
                using (var pen = new Pen(border, sel ? 1.4f : 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }

                string[] markers = { "•", "1.", "一、", "(1)", "☐" };
                string mk = markers[index];
                Color mkInk = sel ? palette.Accent : palette.Ink;
                Color barInk = Color.FromArgb(sel ? 160 : 100, palette.SettingsMuted);
                int padX = (int)Math.Round(7 * s);
                int lineLeft = (int)Math.Round(21 * s);
                int lineW = Math.Max(8, Width - lineLeft - padX);
                for (int r = 0; r < 2; r++)
                {
                    int ry = (int)Math.Round((8 + r * 12) * s);
                    string m = r == 0 ? mk : (index == 1 ? "2." : index == 2 ? "二、" : index == 3 ? "(2)" : mk);
                    TextRenderer.DrawText(g, m, font, new Rectangle((int)Math.Round(3 * s), ry - 2, (int)Math.Round(18 * s), (int)Math.Round(12 * s)),
                        mkInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    using (var pen = new Pen(barInk, Math.Max(1.4f, 1.8f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(pen, lineLeft, ry + (int)Math.Round(4 * s), lineLeft + lineW - r * (int)Math.Round(6 * s), ry + (int)Math.Round(4 * s));
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) font.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
