using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF BossKeyController：一键隐藏/恢复所有应用窗口，保持 Z 序、置顶状态与窗口状态，并联动提醒静默。
    /// </summary>
    internal sealed class BossKeyController : IDisposable
    {
        private const uint GwHwndNext = 2;

        private sealed class HiddenEntry
        {
            internal Form Form;
            internal FormWindowState State;
            internal bool WasActive;
            internal bool WasTopMost;
            internal FormClosedEventHandler ClosedHandler;
        }

        private readonly Action prepareHide;
        private readonly Action afterRestore;
        private readonly List<HiddenEntry> hidden = new List<HiddenEntry>();
        private bool disposed;

        internal bool IsHidden => hidden.Count > 0;

        internal BossKeyController(Action prepareHide = null, Action afterRestore = null)
        {
            this.prepareHide = prepareHide;
            this.afterRestore = afterRestore;
        }

        internal void Toggle()
        {
            if (disposed) return;
            if (IsHidden) Restore();
            else Hide();
        }

        internal void Hide()
        {
            if (disposed || IsHidden) return;
            prepareHide?.Invoke();

            var visible = Application.OpenForms.Cast<Form>()
                .Where(f => !f.IsDisposed && f.Visible && !(f is FloatingNotice) && !(f is HotKeyHandlerForm))
                .ToList();
            if (visible.Count == 0) return;

            var zOrder = CaptureZOrder();
            visible.Sort((a, b) => CompareBottomToTop(a, b, zOrder));

            Form active = Form.ActiveForm;
            foreach (var form in visible)
            {
                var entry = new HiddenEntry
                {
                    Form = form,
                    State = form.WindowState,
                    WasActive = ReferenceEquals(form, active),
                    WasTopMost = form.TopMost
                };
                entry.ClosedHandler = (s, e) => RemoveClosedEntry(entry);
                form.FormClosed += entry.ClosedHandler;
                hidden.Add(entry);
            }

            for (int i = hidden.Count - 1; i >= 0; i--)
            {
                var form = hidden[i].Form;
                if (!form.IsDisposed && form.Visible) form.Hide();
            }
        }

        internal void Restore()
        {
            if (disposed || !IsHidden) return;
            var entries = hidden.ToArray();
            hidden.Clear();
            foreach (var entry in entries)
            {
                if (!entry.Form.IsDisposed) entry.Form.FormClosed -= entry.ClosedHandler;
            }

            Form activeTarget = null;
            foreach (var entry in entries)
            {
                var form = entry.Form;
                if (form.IsDisposed || form.Visible) continue;
                try
                {
                    form.WindowState = entry.State;
                    ShowWindow(form.Handle, 4); // SW_SHOWNOACTIVATE
                    form.Visible = true;
                    form.TopMost = entry.WasTopMost;
                    if (entry.WasActive && entry.State != FormWindowState.Minimized && !IsClickThroughForm(form))
                        activeTarget = form;
                }
                catch { }
            }

            if (activeTarget != null && !activeTarget.IsDisposed && activeTarget.Visible)
                activeTarget.Activate();

            afterRestore?.Invoke();
        }

        private void RemoveClosedEntry(HiddenEntry entry)
        {
            if (!entry.Form.IsDisposed) entry.Form.FormClosed -= entry.ClosedHandler;
            hidden.Remove(entry);
        }

        private static bool IsClickThroughForm(Form form) =>
            form is ClickThroughEarForm || WindowClickThrough.IsEnabled(form);

        private static Dictionary<IntPtr, int> CaptureZOrder()
        {
            var order = new Dictionary<IntPtr, int>();
            IntPtr current = GetTopWindow(IntPtr.Zero);
            int index = 0;
            while (current != IntPtr.Zero && index < 10000)
            {
                if (!order.ContainsKey(current)) order.Add(current, index++);
                current = GetWindow(current, GwHwndNext);
            }
            return order;
        }

        private static int CompareBottomToTop(Form a, Form b, Dictionary<IntPtr, int> zOrder)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (IsOwnedBy(a, b)) return 1;
            if (IsOwnedBy(b, a)) return -1;
            if (a.TopMost != b.TopMost) return a.TopMost ? 1 : -1;
            return ZIndex(b, zOrder).CompareTo(ZIndex(a, zOrder));
        }

        private static bool IsOwnedBy(Form child, Form potentialAncestor)
        {
            for (var owner = child.Owner; owner != null; owner = owner.Owner)
                if (ReferenceEquals(owner, potentialAncestor)) return true;
            return false;
        }

        private static int ZIndex(Form form, Dictionary<IntPtr, int> zOrder)
        {
            return form.IsHandleCreated && zOrder.TryGetValue(form.Handle, out int index) ? index : int.MaxValue;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var entry in hidden)
                if (!entry.Form.IsDisposed) entry.Form.FormClosed -= entry.ClosedHandler;
            hidden.Clear();
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr parent);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint cmd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    }
}
