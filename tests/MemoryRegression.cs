using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows.Forms;
using KimNotes;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Run in a fresh process with a new, private data folder. No live screen capture,
// startup change, system hotkey, network request, clipboard write or working-set trim.
internal static class MemoryRegression
{
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static readonly Assembly App = typeof(note).Assembly;
    static readonly List<WeakReference> windows = new List<WeakReference>();
    static readonly Process Self = Process.GetCurrentProcess();
    static string notes;

    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, uint flag);
    [DllImport("psapi.dll", SetLastError = true)] static extern bool GetProcessMemoryInfo(IntPtr process, ref Counters info, uint size);
    [StructLayout(LayoutKind.Sequential)]
    struct Counters
    {
        internal uint Size, Faults;
        internal UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool,
            PageFile, PeakPageFile, PrivateBytes, PrivateWorkingSet;
        internal ulong SharedCommit;
    }

    static object Call(object o, string name, params object[] args) =>
        (o is Type ? (Type)o : o.GetType()).GetMethod(name, Flags).Invoke(o is Type ? null : o, args);

    static void Drain(int ms)
    {
        var watch = Stopwatch.StartNew();
        do { Application.DoEvents(); if (ms > 0) Thread.Sleep(10); } while (watch.ElapsedMilliseconds < ms);
    }

    static void Measure(string stage)
    {
        Self.Refresh();
        var stats = new Counters { Size = (uint)Marshal.SizeOf(typeof(Counters)) };
        bool supported = GetProcessMemoryInfo(Self.Handle, ref stats, stats.Size);
        double privateWS = supported && stats.PrivateWorkingSet.ToUInt64() > 0
            ? stats.PrivateWorkingSet.ToUInt64() / 1048576d : double.NaN;
        Console.WriteLine("{0},{1:F1},{2:F1},{3:F1},{4:F1},{5},{6},{7},{8},{9}", stage, privateWS,
            Self.WorkingSet64 / 1048576d, Self.PrivateMemorySize64 / 1048576d, GC.GetTotalMemory(false) / 1048576d,
            Self.HandleCount, GetGuiResources(Self.Handle, 0), GetGuiResources(Self.Handle, 1), Application.OpenForms.Count,
            windows.Count(w => w.IsAlive));
    }

    static Bitmap Frame(int w, int h)
    {
        var frame = new Bitmap(w, h);
        using (var g = Graphics.FromImage(frame))
        {
            g.Clear(Color.AliceBlue);
            for (int y = 0; y < h; y += 26)
                g.DrawString("Demo screen / 这是一段测试文本 0123456789", SystemFonts.MenuFont, Brushes.MidnightBlue, 6, y);
        }
        return frame;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Capture()
    {
        var t = App.GetType("KimNotes.utils.ScreenOverlay");
        using (var overlay = (Form)Activator.CreateInstance(t, Flags, null, new object[] {
            new Rectangle(0, 0, 1920, 1080), Frame(1920, 1080) }, null))
        {
            windows.Add(new WeakReference(overlay));
            overlay.Show(); Drain(0);
            Call(overlay, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 20, 20, 0));
            Call(overlay, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 870, 520, 0));
            Call(overlay, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 870, 520, 0));
            Drain(0); overlay.Close();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Pin(List<double> wheel)
    {
        using (var f = (Form)Call(typeof(ScreenshotHelper), "CreateScreenshotForm", Frame(960, 540), new Rectangle(50, 50, 960, 540)))
        {
            windows.Add(new WeakReference(f));
            f.Show(); Drain(0);
            var canvas = f.Controls.OfType<PictureBox>().First();
            for (int i = 0; i < 12; i++)
            {
                var watch = Stopwatch.StartNew();
                Call(canvas, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 100, 100, i % 6 < 3 ? -120 : 120));
                Drain(0);
                wheel.Add(watch.Elapsed.TotalMilliseconds);
            }
            f.Close();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Insert(note n)
    {
        var editor = (RichTextBox)typeof(note).GetField("richTextBox1", Flags).GetValue(n);
        int before = editor.TextLength;
        editor.Select(before, 0);
        using (var image = Frame(960, 540)) n.InsertImage(image);
        if (editor.TextLength <= before) throw new Exception("picture insertion failed");
        editor.Select(before, editor.TextLength - before);
        editor.SelectedText = "";
        Call(n, "SaveCurrentNoteSafe");
        Drain(0);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Catalog()
    {
        using (var f = (Form)Activator.CreateInstance(App.GetType("KimNotes.history"), new object[] { notes }))
        {
            windows.Add(new WeakReference(f));
            f.Show(); Drain(450); f.Close();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Session(int rounds)
    {
        var wheel = new List<double>();
        using (var n = new note())
        {
            windows.Add(new WeakReference(n));
            n.Show(); n.SetText("Memory / 单张便签"); Call(n, "SaveCurrentNoteSafe");
            Console.WriteLine("dpi={0}, note={1}x{2}", n.DeviceDpi, n.Width, n.Height);
            Drain(800); Measure("one");
            for (int pass = 1; pass <= rounds; pass++)
            {
                for (int j = 0; j < 6; j++) Capture();
                Drain(500); Measure("cancel" + pass);
                for (int j = 0; j < 6; j++) Pin(wheel);
                Drain(600); Measure("pins" + pass);
                for (int j = 0; j < 4; j++) Insert(n);
                Drain(600); Measure("deleted" + pass);
                for (int j = 0; j < 2; j++) Catalog();
                Drain(600); Measure("list" + pass);
            }
            wheel.Sort();
            Console.WriteLine("wheel-ms,median={0:F2},p95={1:F2}", wheel[wheel.Count/2], wheel[(int)(.95*wheel.Count)]);
            Drain(3500); Measure("one-idle");
            n.Close();
        }
    }

    // High-entropy synthetic pixels are a worst case for screenshot compression.
    // First sample with the source still alive, then after the cache is emptied.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PrivateHistory()
    {
        var archive = App.GetType("KimNotes.utils.ScreenshotArchive");
        var active = archive.GetField("compressing", Flags);
        var gate = archive.GetField("temporary", Flags).GetValue(null);
        string[] Entries() => (string[])Call(archive, "List", true);
        string[] Disk() => (string[])Call(archive, "List", false);
        var disk = Disk();
        using (var image = Frame(1920, 1080))
        {
            var random = new Random(73);
            var row = new byte[image.Width * 4];
            var data = image.LockBits(new Rectangle(Point.Empty, image.Size),
                System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < image.Height; y++)
                {
                    random.NextBytes(row);
                    for (int i = 3; i < row.Length; i += 4) row[i] = 255;
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { image.UnlockBits(data); }
            Measure("private-start");
            for (int i = 0; i < 20; i++)
            {
                image.SetPixel(33, 17, Color.FromArgb(i, 102, 3));
                Call(archive, "SavePrivatePin", image, null);
                if (i % 4 == 3) Measure("private-" + (i + 1));
                Drain(80);
            }
            if (!SpinWait.SpinUntil(() => { lock (gate) return !(bool)active.GetValue(null); }, 30000))
                throw new TimeoutException("Private screenshot encoder did not drain");
            string[] kept = Entries();
            using (var copy = (Bitmap)Call(archive, "Load", kept[0], true))
                if (copy.GetPixel(33, 17).R != 19) throw new Exception("Newest snapshot missing");
            Measure("private-retained-" + kept.Length);
            foreach (string id in kept) Call(archive, "Delete", id, true);
            Drain(1800); Measure("private-cleared");
            if (Entries().Length != 0 || !disk.SequenceEqual(Disk()))
                throw new Exception("Private history escaped its cache");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        int rounds = 3;
        if (args.Length < 1 || args.Length > 3 || Directory.Exists(args[0]) || File.Exists(args[0])
            || (args.Length == 3 && args[2] != "--private-history")
            || (args.Length >= 2 && (!int.TryParse(args[1], out rounds) || rounds < 1 || rounds > 50))) return 2;
        string dir = Path.GetFullPath(args[0]);
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", dir);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Call(App.GetType("KimNotes.utils.InitConfig"), "InitSettings");
        notes = Path.Combine(dir, "notes");
        Directory.CreateDirectory(notes);
        for (int i = 0; i < 196; i++)
            File.WriteAllText(Path.Combine(notes, i.ToString("D4") + ".rtf"), @"{\rtf1\ansi Sample " + i + @"\par sample}");
        var context = FormatterServices.GetUninitializedObject(App.GetType("KimNotes.MyApplicationContext"));
        using (var menu = (ContextMenuStrip)Call(context, "CreateTrayMenu"))
        {
            Call(context, "SetupReminders");
            Console.WriteLine("stage,privWS,totalWS,commit,managed,handles,gdi,user,open,weak");
            Session(rounds);
            Drain(1000); Measure("no-ui-1s");
            Drain(6000); Measure("no-ui-7s");
            Drain(8000); Measure("no-ui-15s");
            if (args.Length == 3) PrivateHistory();
            // Only the final leak check collects. All numbers above are natural.
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Drain(500); Measure("diagnostic-only");
            return windows.Count(w => w.IsAlive) == 0 ? 0 : 1;
        }
    }
}
