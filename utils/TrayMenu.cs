using System;
using System.Windows.Forms;

namespace KimNotes
{
    internal sealed class TrayMenu : ThemedMenu
    {
        internal TrayMenu() : base(null, false, 130) { }

        internal void AddItem(string text, Action action, bool separatorAfter = false)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => action();
            Items.Add(item);
            if (separatorAfter) Items.Add(new ToolStripSeparator());
        }
    }
}
