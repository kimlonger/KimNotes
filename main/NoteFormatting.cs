using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class note
    {
        private const uint BoldFlag = 1, StrikeFlag = 8, SizeFlag = 0x80000000, ColorFlag = 0x40000000;
        private NoteStyle style = NoteStyle.Load();
        private FormatPalette formats;
        private bool formatting;
        private int bodySize = 14;
        private Color bodyColor = Color.Empty;
        private bool continueStyle;
        private int bodyPreset;
        private Color InkFor(NoteTheme t) => bodyColor.IsEmpty ? t.Text : NoteStyle.Resolve(bodyColor, bodyPreset, t);
        private Color DefaultInk => InkFor(Palette);

        private void InitializeWriting(NoteMetadata metadata)
        {
            continueStyle = style.Continue;
            richTextBox1.Disposed += (s, e) => emphasis.Dispose();
            richTextBox1.MouseDown += (s, e) => RestoreSelectionVisibility();
            richTextBox1.KeyDown += (s, e) => RestoreSelectionVisibility();
            richTextBox1.SelectionChanged += (s, e) => RestoreSelectionVisibility();
            if (metadata == null)
            {
                bodySize = style.Size;
                bodyColor = style.TextColor;
                bodyPreset = style.TextPreset;
            }
            else
            {
                bodySize = metadata.TextSize >= NoteStyle.MinSize && metadata.TextSize <= NoteStyle.MaxSize ? metadata.TextSize : 14;
                bodyColor = NoteStyle.Parse(metadata.TextColor);
                bodyPreset = metadata.TextPreset;
            }
            if (richTextBox1.TextLength == 0)
                WriteFormat(SizeFlag | ColorFlag, 0, bodySize, DefaultInk);
            else RestoreEmphasis(metadata?.Marks);
        }

        internal void RefreshEditingPreferences()
        {
            var next = NoteStyle.Load();
            if (next.Continue != style.Continue) continueStyle = next.Continue;
            style = next;
            if (!windowOpacity.HasValue) PreviewOpacity(EffectiveOpacity);
            quickPanel?.UpdateOpacity(EffectiveOpacity, InitConfig.NoteBackgroundOpacity, windowOpacity.HasValue);
            SyncClickThroughEar();
            UpdateFormatButtons();
        }

        private void ChangeThemeInk(Color oldInk, Color newInk)
        {
            try
            {
                using (var ink = RichTextInk.Open(richTextBox1, false))
                    if (ink?.ReplaceDefault(oldInk, newInk) == true) MarkEdited();
            }
            catch (COMException error) { Program.LogError(error); }
        }

        private RichTextInk colorPreview;
        private readonly RichTextInk.Marks emphasis = new RichTextInk.Marks();

        private void RestoreEmphasis(TextMarks marks)
        {
            if (marks == null) return;
            try { emphasis.Load(richTextBox1, marks, FilePath); }
            catch (Exception error) when (error is COMException || error is System.IO.IOException
                || error is UnauthorizedAccessException)
            {
                emphasis.Dispose();
                Program.LogError(error);
            }
        }

        private TextMarks SavedEmphasis()
        {
            try { return emphasis.Save(richTextBox1, FilePath, DefaultInk); }
            catch (COMException error)
            {
                Program.LogError(error);
                return null;
            }
        }

        private void PreviewInk(Color? value)
        {
            if (richTextBox1.IsDisposed) return;
            bool tracking = suppressTextChangedTracking;
            suppressTextChangedTracking = true;
            try
            {
                if (value.HasValue)
                {
                    if (colorPreview == null) colorPreview = RichTextInk.Open(richTextBox1, true);
                    colorPreview?.Preview(value);
                }
                else
                {
                    var old = colorPreview;
                    colorPreview = null;
                    old?.Dispose();
                }
            }
            catch (COMException error) { Program.LogError(error); }
            finally { suppressTextChangedTracking = tracking; }
        }

        internal void ShowFormatting()
        {
            if (isCollapsed) SetCollapsed(false, animate: false);
            if (formats == null || formats.IsDisposed)
            {
                formats = new FormatPalette(this);
                formats.FormClosed += (s, e) => formats = null;
            }
            if (!formats.Visible) formats.Show(this);
            else formats.BringToFront();
            UpdateFormatButtons();
            richTextBox1.Focus();
        }

        private CharacterFormat ReadFormat()
        {
            var cf = new CharacterFormat { Size = (uint)Marshal.SizeOf(typeof(CharacterFormat)) };
            if (richTextBox1.IsHandleCreated) FormatMessage(richTextBox1.Handle, 0x043A, (IntPtr)1, ref cf);
            return cf;
        }

        private static bool HasEffect(CharacterFormat cf, uint mask) => (cf.Mask & cf.Effects & mask) != 0;

        private void WriteFormat(uint mask, uint effects, int pixels = 14, Color color = default(Color))
        {
            var cf = new CharacterFormat
            {
                Size = (uint)Marshal.SizeOf(typeof(CharacterFormat)),
                Mask = mask, Effects = effects, Height = Math.Max(NoteStyle.MinSize, Math.Min(pixels, NoteStyle.MaxSize)) * 15,
                Color = ColorTranslator.ToWin32(color.IsEmpty ? Palette.Text : color)
            };
            FormatMessage(richTextBox1.Handle, 0x0444, (IntPtr)1, ref cf); // EM_SETCHARFORMAT / SCF_SELECTION
        }

        private void ApplyFormat(uint mask, uint effects, int size = 14, Color color = default(Color))
        {
            if (((DocumentRichTextBox)richTextBox1).ImeComposing || formatting) return;
            WriteFormat(mask, effects, size, color);
            if (richTextBox1.SelectionLength > 0) MarkEdited();
            richTextBox1.Focus();
            UpdateFormatButtons();
        }

        private void ChangeSize(int pixels) => ApplyFormat(SizeFlag, 0, pixels);

        private void ChangeInk(Color color)
        {
            ApplyFormat(ColorFlag, 0, bodySize, color);
            if (richTextBox1.SelectionLength > 0)
            {
                SendMessage(richTextBox1.Handle, 0x043F, (IntPtr)1, IntPtr.Zero); // EM_HIDESELECTION
                selectionHidden = true;
            }
        }

        private bool selectionHidden;
        private void RestoreSelectionVisibility()
        {
            if (!selectionHidden || richTextBox1.IsDisposed || !richTextBox1.IsHandleCreated) return;
            selectionHidden = false;
            SendMessage(richTextBox1.Handle, 0x043F, IntPtr.Zero, IntPtr.Zero);
        }

        private void ClearFormatting() => ApplyFormat(SizeFlag | ColorFlag | 0xF, 0, bodySize, DefaultInk);

        internal void MarkSelection()
        {
            if (((DocumentRichTextBox)richTextBox1).ImeComposing || formatting) return;
            var box = richTextBox1;
            int oldStart = box.SelectionStart;
            int oldLen = box.SelectionLength;
            bool selectedLine = false;
            if (oldLen == 0)
            {
                if (box.TextLength == 0) return;
                string text = box.Text;
                int start = ParagraphStart(text, oldStart);
                int end = text.IndexOf('\n', start);
                int lineLen = (end < 0 ? text.Length : end) - start;
                if (lineLen <= 0) return;
                box.Select(start, lineLen);
                selectedLine = true;
            }

            var markInk = style.MarkInk(Palette);
            bool toggled = false;
            try
            {
                if (emphasis.Toggle(box, DefaultInk, markInk, style.MarkBold))
                {
                    MarkEdited();
                    toggled = true;
                }
            }
            catch (COMException error) { Program.LogError(error); }

            if (!toggled)
            {
                var current = ReadFormat();
                Color ink = markInk.IsEmpty ? DefaultInk : markInk;
                bool marked = (current.Mask & ColorFlag) != 0 && current.Color == ColorTranslator.ToWin32(ink)
                    && (!style.MarkBold || HasEffect(current, BoldFlag));
                ApplyFormat(ColorFlag | (!marked && style.MarkBold ? BoldFlag : 0u), BoldFlag, bodySize, marked ? DefaultInk : ink);
            }

            if (selectedLine) box.Select(oldStart, 0);
            box.Focus();
            UpdateFormatButtons();
        }

        private void ToggleEffect(uint effect) => ApplyFormat(effect, HasEffect(ReadFormat(), effect) ? 0u : effect);

        private void UpdateFormatButtons()
        {
            if (formatting || !richTextBox1.IsHandleCreated || richTextBox1.IsDisposed) return;
            var cf = ReadFormat();
            bool bold = HasEffect(cf, BoldFlag);
            bool strike = HasEffect(cf, StrikeFlag);
            int list = CurrentList();

            if (markButton != null) markButton.Selected = bold;
            if (button4 != null) button4.Selected = strike;
            if (button2 != null) button2.Selected = list >= 0;

            if (formats == null || formats.IsDisposed) return;
            int size = (cf.Mask & SizeFlag) == 0 ? 0 : (int)Math.Round(cf.Height / 15.0);
            var color = (cf.Mask & ColorFlag) == 0 ? Color.Empty : ColorTranslator.FromWin32(cf.Color);
            formats.Sync(size, color, bold, list, continueStyle);
        }

        private void button1_Click(object sender, EventArgs e)
        {
            var box = richTextBox1;
            if (box.SelectionLength != 0 || box.TextLength == 0) { ToggleEffect(BoldFlag); return; }
            var text = box.Text;
            int start = ParagraphStart(text, box.SelectionStart);
            int end = text.IndexOf('\n', start);
            int caret = box.SelectionStart;
            box.Select(start, (end < 0 ? text.Length : end) - start);
            ToggleEffect(BoldFlag);
            if (box.SelectionLength > 0) box.Select(caret, 0);
        }

        private void button3_Click(object sender, EventArgs e) => ToggleEffect(StrikeFlag);

        private void button2_Click(object sender, EventArgs e)
            => ToggleList(CurrentList() < 0 ? style.ListStyle : -1);

        private bool FormattingKey(Keys key)
        {
            if (formatting || ((DocumentRichTextBox)richTextBox1).ImeComposing) return false;
            switch (key)
            {
                case Keys.Control | Keys.B: ToggleEffect(BoldFlag); break;
                case Keys.Control | Keys.Shift | Keys.H: MarkSelection(); break;
                case Keys.Control | Keys.Shift | Keys.D8: button2_Click(this, EventArgs.Empty); break;
                case Keys.Control | Keys.Shift | Keys.D7: ToggleList(1); break;
                case Keys.Control | Keys.F: OpenSearch(); break;
                case Keys.Control | Keys.S: SaveCurrentNoteSafe(); break;
                case Keys.Control | Keys.O: Program.AppContext?.AddNewForm2(InitConfig.GetConfigValue("notesPath")); break;
                case Keys.Control | Keys.OemOpenBrackets:
                case Keys.Control | Keys.OemCloseBrackets:
                    var cf = ReadFormat();
                    int size = (cf.Mask & SizeFlag) == 0 ? bodySize : (int)Math.Round(cf.Height / 15d);
                    ChangeSize(size + ((key & Keys.KeyCode) == Keys.OemOpenBrackets ? -1 : 1));
                    break;
                case Keys.Space: return TryToggleChecklistAtCaret();
                case Keys.Enter: return ContinueParagraph();
                case Keys.Back: return RemoveEmptyMarker();
                default: return false;
            }
            return true;
        }
    }
}
