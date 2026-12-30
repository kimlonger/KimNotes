using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class note
    {
        private Label saveStatus;
        private string lastSaveStatusText = "";
        private DateTime lastEditUtc, dirtySinceUtc, savedStatusUntil;
        private bool experienceReady, restoringBounds;
        private bool interactingWithBounds;
        private Size dragStartSize;
        private int dragStartDpi;

        private void SetupExperience()
        {
            saveStatus = new Label
            {
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.4f),
                ForeColor = Palette.ChromeText,
                BackColor = Color.Transparent
            };
            saveStatus.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                Win32ApiHelper.ReleaseCapture();
                Win32ApiHelper.SendMessage(Handle, Win32ApiHelper.WM_NCLBUTTONDOWN, Win32ApiHelper.HT_CAPTION, 0);
            };
            saveStatus.MouseDoubleClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left) ToggleCollapsed();
            };
            chromePanel.Controls.Add(saveStatus);
            HookInteraction(saveStatus);
            chromePanel.Resize += (s, e) => PositionSaveStatus();
            Move += (s, e) =>
            {
                MarkLayoutDirty();
                SyncClickThroughEar();
            };
            ResizeBegin += (s, e) =>
            {
                interactingWithBounds = true;
                dragStartSize = ClientSize;
                dragStartDpi = DeviceDpi;
                SyncClickThroughEar();
            };
            ResizeEnd += (s, e) =>
            {
                interactingWithBounds = false;
                MarkLayoutDirty();
                if (experienceReady && !restoringBounds && !isCollapsed && !isRolling &&
                    ClientSize != dragStartSize && dragStartDpi == DeviceDpi && WindowState == FormWindowState.Normal)
                    RememberNewNoteSize();
                SyncClickThroughEar();
            };
            SizeChanged += (s, e) =>
            {
                if (!isCollapsed && !isRolling && WindowState == FormWindowState.Normal)
                    expandedPixelHeight = Height;
                MarkLayoutDirty();
                SyncClickThroughEar();
            };
            FormClosed += (s, e) => DesktopSession.Remember(this);
            NoteImages.Attach(richTextBox1, this, () => { MarkEdited(); SaveCurrentNoteSafe(); });
        }

        internal void CaptureNewNoteSize(Dictionary<string, string> values)
        {
            if (trace || DeviceDpi <= 0 || WindowState != FormWindowState.Normal || IsEdgeDocked) return;
            int Logical(int pixels) => (int)Math.Round(pixels * 96.0 / DeviceDpi);
            int width = Logical(ClientSize.Width);
            int height = Logical(ExpandedPixelHeight);
            values["lastNoteWidth"] = width.ToString();
            values["lastNoteHeight"] = height.ToString();
            values["lastNoteSize"] = width + "," + height;
        }

        private void RememberNewNoteSize()
        {
            if (!style.ReuseSize) return;
            try
            {
                var values = new Dictionary<string, string>();
                CaptureNewNoteSize(values);
                if (values.Count != 0) InitConfig.SetConfigValues(values);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                Program.LogError(ex);
            }
        }

        private void ApplyNewNoteSize()
        {
            if (FilePath != null || !style.ReuseSize || trace) return;
            int w = 0, h = 0;
            string combined = InitConfig.GetConfigValue("lastNoteSize");
            if (!string.IsNullOrEmpty(combined))
            {
                var parts = combined.Split(',');
                if (parts.Length == 2)
                {
                    int.TryParse(parts[0], out w);
                    int.TryParse(parts[1], out h);
                }
            }
            if (w < 100 || h < 100)
            {
                if (!int.TryParse(InitConfig.GetConfigValue("lastNoteWidth"), out w) ||
                    !int.TryParse(InitConfig.GetConfigValue("lastNoteHeight"), out h) || w < 100 || h < 100)
                    return;
            }
            var work = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size((int)Math.Min(work.Width, Math.Round(w * (double)DeviceDpi / 96)),
                (int)Math.Min(work.Height, Math.Round(h * (double)DeviceDpi / 96)));
            expandedPixelHeight = Height;
            Location = new Point(Math.Max(work.Left, Math.Min(Left, work.Right - Width)),
                Math.Max(work.Top, Math.Min(Top, work.Bottom - Height)));
        }

        private void PositionSaveStatus()
        {
            if (saveStatus == null || captionIcon == null || button7 == null) return;
            float s = (layoutDpi > 0 ? layoutDpi : DeviceDpi) / 96f;
            int x = captionIcon.Right + (int)Math.Round(6 * s);
            saveStatus.Location = new Point(x, (chromePanel.Height - saveStatus.Height) / 2);
            saveStatus.MaximumSize = new Size(Math.Max(1, button7.Left - x - (int)Math.Round(5 * s)), chromePanel.Height);
            saveStatus.AutoEllipsis = true;
            saveStatus.Visible = (!compact || isCollapsed) && !string.IsNullOrEmpty(saveStatus.Text) && x + (int)Math.Round(12 * s) < button7.Left;
        }

        private void SetSaveStatus(string text)
        {
            if (saveStatus == null) return;
            if (!isCollapsed) lastSaveStatusText = trace ? "仅本次保留" : (text ?? "");
            string shown = isCollapsed ? CollapsedCaption() : (trace ? "仅本次保留" : (text ?? ""));
            saveStatus.Text = shown;
            saveStatus.BackColor = Color.Transparent;
            var p = DesktopPalette.For(Palette);
            saveStatus.ForeColor = saveErrorShown ? p.Danger : p.ChromeText;
            PositionSaveStatus();
        }

        private void MarkEdited()
        {
            initialDocument = null;
            var now = DateTime.UtcNow;
            if (!hasUnsavedChanges) dirtySinceUtc = now;
            lastEditUtc = now;
            hasUnsavedChanges = true;
            ScheduleSave();
            SetSaveStatus("未保存");
        }

        private void MarkLayoutDirty()
        {
            if (!experienceReady || restoringBounds || WindowState != FormWindowState.Normal) return;
            metadataDirty = true;
            lastEditUtc = DateTime.UtcNow;
            ScheduleSave();
        }

        private void ScheduleSave()
        {
            if (trace || shutdownHandlersRemoved || autoSaveTimer == null || autoSaveTimer.Enabled ||
                interactingWithBounds || ((DocumentRichTextBox)richTextBox1).ImeComposing) return;
            var now = DateTime.UtcNow;
            bool dirty = hasUnsavedChanges || metadataDirty || richTextBox1.Modified;
            var due = dirty ? lastEditUtc.AddSeconds(2) : savedStatusUntil;
            if (hasUnsavedChanges && dirtySinceUtc.AddSeconds(5) < due) due = dirtySinceUtc.AddSeconds(5);
            if (!dirty && due <= now) return;
            autoSaveTimer.Interval = saveErrorShown ? 5000 : (int)Math.Max(25, Math.Min(5000, (due - now).TotalMilliseconds));
            autoSaveTimer.Start();
        }

        private void AutoSaveTick(DateTime now)
        {
            autoSaveTimer.Stop();
            if (interactingWithBounds || ((DocumentRichTextBox)richTextBox1).ImeComposing) return;
            if (trace) { if (hasUnsavedChanges) SetSaveStatus("仅本次保留"); return; }
            if ((hasUnsavedChanges || richTextBox1.Modified || metadataDirty) &&
                ((now - lastEditUtc).TotalSeconds >= 2 || (hasUnsavedChanges && (now - dirtySinceUtc).TotalSeconds >= 5)))
                SaveCurrentNoteSafe();
            else if (!hasUnsavedChanges && !metadataDirty && !saveErrorShown && now >= savedStatusUntil)
            {
                savedStatusUntil = DateTime.MinValue;
                SetSaveStatus("");
            }
            ScheduleSave();
        }

        private NoteMetadata CurrentMetadata()
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (isCollapsed || isRolling) bounds.Height = ExpandedPixelHeight;
            var screen = Screen.FromRectangle(bounds);
            return new NoteMetadata
            {
                ThemeId = currentTheme.Id,
                TextSize = bodySize,
                BackgroundOpacity = windowOpacity,
                WindowOpacity = windowOpacity,
                TextColor = NoteStyle.Hex(bodyColor),
                TextPreset = bodyPreset,
                Marks = SavedEmphasis(),
                Bounds = bounds,
                Monitor = screen.DeviceName,
                WorkingArea = screen.WorkingArea,
                Dpi = DeviceDpi,
                Pinned = TopMost,
                LocalHistoryKey = localHistoryKey,
                ExpandedHeight = DeviceDpi > 0 ? Math.Round(ExpandedPixelHeight * 96.0 / DeviceDpi) : CompactLayout.NoteDefaultHeight,
                Collapsed = isCollapsed
            };
        }

        private bool RestoreNoteLayout(NoteMetadata metadata)
        {
            if (metadata == null || FilePath == null || trace) return false;
            localHistoryKey = metadata.LocalHistoryKey;
            if (metadata.Pinned.HasValue) { TopMost = metadata.Pinned.Value; button7.Selected = TopMost; }
            if (!metadata.Bounds.HasValue) return false;
            var saved = metadata.Bounds.Value;
            if (metadata.ExpandedHeight.HasValue && metadata.ExpandedHeight.Value >= CompactLayout.NoteMinHeight)
            {
                double scale = metadata.Dpi >= 72 && metadata.Dpi <= 960 ? metadata.Dpi / 96.0 : 1.0;
                saved.Height = Math.Max(saved.Height, (int)Math.Round(metadata.ExpandedHeight.Value * scale));
            }
            if (saved.Width < 100 || saved.Height < 100) return false;
            var monitor = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == metadata.Monitor) ?? Screen.FromRectangle(saved);
            Bounds = CardPlacement.Restore(saved, metadata.WorkingArea ?? Rectangle.Empty, metadata.Dpi,
                monitor.WorkingArea, DeviceDpi, MinimumSize);
            expandedPixelHeight = Height;
            QueueDpiLayout(DeviceDpi);
            if (metadata.Collapsed) SetCollapsed(true, animate: false);
            return true;
        }
    }
}
