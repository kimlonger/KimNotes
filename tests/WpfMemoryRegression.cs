using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KimNotes;
using KimNotes.utils;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Runtime;
using KimNotes.Windows.Summary;
using KimNotes.Windows.Todos;

internal static class WpfMemoryRegression
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint type);
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, [Out] UIntPtr[] info, int size);
    private static readonly Process Self = Process.GetCurrentProcess();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<WeakReference> Closed = new List<WeakReference>();
    private static readonly List<WeakReference> Images = new List<WeakReference>();
    private static NoteWorkspace workspace;
    private static WorkSummarySession summary;
    private static string path;
    private static int sourceCount;

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Show(Window window)
    {
        window.ShowActivated = window.ShowInTaskbar = window.Topmost = false;
        window.IsHitTestVisible = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -20000;
        window.Show();
        Pump(75);
    }

    private static NoteWindow MakeNote()
    {
        var note = new NoteWindow();
        note.Connect(workspace, path, null);
        return note;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InsertThenDelete(RichTextBox editor, int width)
    {
        var source = new WriteableBitmap(width, 320, 96, 96, PixelFormats.Bgra32, null);
        source.WritePixels(new Int32Rect(0, 0, 1, 1), new[] { unchecked((int)0xffab1234) }, 4, 0);
        source.Freeze();
        var image = new Image { Width = 180 };
        var inline = new InlineUIContainer(image, editor.Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward));
        NoteBitmap.Attach(editor.Document, image, source);
        Pump(100);
        var display = new WeakReference(image.Source);
        new TextRange(inline.ElementStart, inline.ElementEnd).Text = "";
        return display;
    }

    private static void VerifyImage(FlowDocument document, int width)
    {
        for (var p = document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            var image = p.GetAdjacentElement(LogicalDirection.Forward) as Image;
            if (image == null) continue;
            var bitmap = NoteBitmap.GetFullResolutionSource(image);
            var pixel = new int[1];
            bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            if (bitmap.PixelWidth != width || bitmap.PixelHeight != 320 || pixel[0] != unchecked((int)0xffab1234))
                throw new InvalidOperationException("Undo or saving changed the original image.");
            return;
        }
        throw new InvalidOperationException("The restored image is missing.");
    }

    private static void CheckImageUndo(int width)
    {
        var editor = new RichTextBox(new FlowDocument(new Paragraph()));
        var window = new Window { Width = 320, Height = 340, Content = editor };
        Show(window);
        try
        {
            var deleted = InsertThenDelete(editor, width);
            Pump(2200);
            GC.Collect();
            if (deleted.IsAlive) throw new InvalidOperationException("Undo kept the decoded image in memory.");
            if (!editor.Undo()) throw new InvalidOperationException("Image undo was lost.");
            Pump(100);
            VerifyImage(editor.Document, width);
            using (var output = new MemoryStream())
            {
                NoteDocumentRtf.Write(editor.Document, output);
                output.Position = 0;
                VerifyImage(NoteDocumentRtf.Read(output), width);
            }
            if (!editor.Redo() || !editor.Undo()) throw new InvalidOperationException("Cannot repeat image undo.");
            Pump(150);
            VerifyImage(editor.Document, width);
        }
        finally { window.Close(); }
    }

    // Use a disposable generated frame. Disposing before the dispatcher runs
    // exercises overlay teardown without grabbing or revealing the real desktop.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CancelCapture(int width = 2560, int height = 1600)
    {
        var area = new System.Drawing.Rectangle(-20000, -20000, width, height);
        var frame = new WriteableBitmap(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null);
        frame.Freeze();
        Images.Add(new WeakReference(frame));
        var snapshot = new ScreenSnapshot(new Dictionary<System.Drawing.Rectangle, BitmapSource> { { area, frame } });
        using (var selection = new CaptureSelection(new[] { new CaptureDisplay(area, area) }, delegate { }))
        {
            selection.Prepare();
            selection.Show(snapshot);
        }
    }

    private static void ExpectMode(RenderMode mode, string action)
    {
        if (RenderOptions.ProcessRenderMode != mode)
            throw new InvalidOperationException(action + " left the process in " + RenderOptions.ProcessRenderMode);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckHybrid(NoteWindow note)
    {
        Pump(4550);
        ExpectMode(RenderMode.SoftwareOnly, "Idle after initial show");
        Sample("reading", 0);
        foreach (var key in new[] { Key.LeftCtrl, Key.D1, Key.F2, Key.Escape })
        {
            note.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(note), Environment.TickCount, key)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            ExpectMode(RenderMode.SoftwareOnly, "Capture shortcut or dismissal: " + key);
        }

        // A 4K frame fills an entire image batch. Do not pump between captures:
        // the second Prepare pauses the timer before the first batch can run.
        CancelCapture(3840, 2160);
        CancelCapture(3840, 2160);
        Pump(2100);
        Sample("captureBurst", 2);
        if (Images.Any(x => x.IsAlive))
            throw new InvalidOperationException("Back-to-back 4K captures left the image cleanup timer stopped.");
        ExpectMode(RenderMode.SoftwareOnly, "Cancelling consecutive captures");

        CloseAfterRender(new WorkSummaryWindow(summary));
        Pump(3900);
        Sample("summaryIdle", 1);
        if (!note.IsVisible || Closed.Any(x => x.IsAlive))
            throw new InvalidOperationException("Closing the summary must release it while the note remains visible.");

        for (int i = 1; i <= 3; i++)
        {
            var view = new WorkSummaryWindow(summary);
            Show(view);
            ExpectMode(RenderMode.SoftwareOnly, "Opening a summary");
            view.Close();
            Closed.Add(new WeakReference(view));
            CancelCapture();
            Pump(150);
            ExpectMode(RenderMode.SoftwareOnly, "Closing the summary and the selection");
            Sample("summaryCapture", i);
        }
        Pump(1800);
        Sample("captureIdle", 3);
        if (Images.Any(x => x.IsAlive)) throw new InvalidOperationException("Cancelled monitor frames survived idle cleanup.");

        var catalog = new NoteCatalogWindow(workspace);
        Show(catalog);
        ExpectMode(RenderMode.SoftwareOnly, "Opening the catalog for reading");
        catalog.WindowState = WindowState.Minimized;
        Pump(1750);
        ExpectMode(RenderMode.SoftwareOnly, "Minimizing the catalog");
        catalog.WindowState = WindowState.Normal;
        Pump(600);
        ExpectMode(RenderMode.SoftwareOnly, "Restoring the catalog for reading");
        catalog.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        ExpectMode(RenderMode.Default, "Scrolling the catalog");
        catalog.Close();
        Pump(1800);
        ExpectMode(RenderMode.SoftwareOnly, "Closing the catalog");

        var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120);
        wheel.RoutedEvent = UIElement.PreviewMouseWheelEvent;
        note.RaiseEvent(wheel);
        ExpectMode(RenderMode.Default, "Scrolling the note");
        var enter = new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount);
        enter.RoutedEvent = UIElement.MouseEnterEvent;
        note.RaiseEvent(enter);
        Pump(4550);
        ExpectMode(RenderMode.SoftwareOnly, "Resting the pointer over a note");
        note.Hide();
        note.Show();
        Pump(650);
        ExpectMode(RenderMode.SoftwareOnly, "Revealing a note for reading");
        var text = new TextComposition(InputManager.Current, note, "a");
        note.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, text) { RoutedEvent = UIElement.PreviewTextInputEvent });
        ExpectMode(RenderMode.Default, "Typing in a note");
        note.Hide();
        Pump(500);
        ExpectMode(RenderMode.SoftwareOnly, "Hiding the last note");
        note.Show();
        Pump(650);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Cycle(int step)
    {
        DesktopCardTheme.Apply(NoteTheme.All[step % NoteTheme.All.Count].Id);
        var note = MakeNote();
        Show(note);
        note.Width += 130;
        note.Height += 70;
        Pump(45);
        note.DiscardAndClose();
        Closed.Add(new WeakReference(note));

        var image = new WriteableBitmap(1600, 1000, 96, 96, PixelFormats.Bgra32, null);
        image.Freeze();
        Images.Add(new WeakReference(image));
        var doc = new CaptureAnnotationDocument(image);
        doc.Add(CaptureTool.Mosaic, new Point(3, 3), new Point(260, 210), null, false);
        var pin = new PinnedImageWindow(image, true, true, null) { Width = 440, Height = 300 };
        CloseAfterRender(pin);
        CloseAfterRender(new WorkSummaryWindow(summary));
        CloseAfterRender(new TodoWindow());
        CloseAfterRender(new NoteCatalogWindow(workspace));
        Pump(325);
    }

    private static void CloseAfterRender(Window window)
    {
        Show(window);
        window.Close();
        Closed.Add(new WeakReference(window));
    }

    private static void CheckTray(int step)
    {
        Pump(400);
        if (RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly)
            throw new InvalidOperationException("Background surfaces can reactivate the graphics device.");
        var sources = PresentationSource.CurrentSources.OfType<HwndSource>().ToArray();
        if (sources.Length != 2 || sources.Any(x => x.CompositionTarget.RenderMode != RenderMode.SoftwareOnly))
            throw new InvalidOperationException("Only the software hotkey and menu targets should survive in the tray.");
        Sample("tray", step);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckReactivation(RenderMode launchMode)
    {
        // A popup can get its own HWND without adding a Window to Application.Windows.
        using (var popup = new HwndSource(new HwndSourceParameters("Test background surface", 160, 80)
        {
            WindowStyle = unchecked((int)0x90000000), // WS_POPUP | WS_VISIBLE
            ExtendedWindowStyle = 0x08000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            UsesPerPixelOpacity = true, PositionX = -20000, PositionY = -20000
        }))
        {
            popup.RootVisual = new System.Windows.Controls.Border { Background = Brushes.White };
            Pump(150);
            if (RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly)
                throw new InvalidOperationException("A background surface woke the hardware renderer.");
            Sample("background", 1);
        }
        CheckTray(2);

        // A plain window has no NoteWindowChrome. Closing it must also return to tray mode.
        var transient = new Window { Width = 250, Height = 140 };
        MemoryReclaimer.TrackWindow(transient);
        Show(transient);
        if (RenderOptions.ProcessRenderMode != (MemoryReclaimer.HybridRendering ? RenderMode.Default : launchMode))
            throw new InvalidOperationException("A normal window did not restore its launch renderer.");
        transient.Close();
        CheckTray(3);

        var reopened = MakeNote();
        Show(reopened);
        if (RenderOptions.ProcessRenderMode != launchMode ||
            ((HwndSource)PresentationSource.FromVisual(reopened)).CompositionTarget.RenderMode != RenderMode.Default)
            throw new InvalidOperationException("Reopening a note changed its rendering mode.");
        Sample("reopen", 1);
        reopened.DiscardAndClose();
        // Open a replacement before the pending idle callback runs.
        var next = MakeNote();
        Show(next);
        if (RenderOptions.ProcessRenderMode != launchMode)
            throw new InvalidOperationException("A stale tray callback changed a live note's renderer.");
        next.DiscardAndClose();
        CheckTray(4);
    }

    private static void Sample(string stage, int step)
    {
        Self.Refresh();
        int sources = PresentationSource.CurrentSources.OfType<HwndSource>().Count();
        if (stage == "start") sourceCount = sources;
        if (sources > sourceCount)
        {
            var open = PresentationSource.CurrentSources.OfType<HwndSource>().Select(x =>
                x.RootVisual == null ? "empty" : x.RootVisual.GetType().Name);
            throw new InvalidOperationException("Extra window surface after round " + step + ": " + string.Join(", ", open));
        }
        var info = new UIntPtr[14];
        // PROCESS_MEMORY_COUNTERS_EX2 ends with PrivateWorkingSetSize and a 64-bit SharedCommitUsage.
        int bytes = 16 + 10 * IntPtr.Size;
        info[0] = (UIntPtr)(uint)bytes;
        // Earlier Windows builds may only support EX. Don't substitute total WS for private WS.
        ulong privateWs = GetProcessMemoryInfo(Self.Handle, info, bytes) ? info[9 + 8 / IntPtr.Size].ToUInt64() : 0;
        Console.WriteLine("{0},{1},{2:F2},{3},{4:F2},{5:F2},{6},{7},{8},{9},{10},{11},{12}",
            stage, step, Clock.Elapsed.TotalSeconds, privateWs == 0 ? "" : (privateWs / 1048576.0).ToString("F2"),
            Self.PrivateMemorySize64 / 1048576.0, GC.GetTotalMemory(false) / 1048576.0, GC.CollectionCount(2),
            Self.HandleCount, GetGuiResources(Self.Handle, 0), GetGuiResources(Self.Handle, 1),
            sources, Closed.Count(x => x.IsAlive), Images.Count(x => x.IsAlive));
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception error) { Console.Error.WriteLine(error); return 2; }
    }

    private static int Run(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        var root = Path.GetFullPath(args[0]);
        if (Directory.Exists(root)) throw new InvalidOperationException("Use a new disposable profile.");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", root);
        if (!string.Equals(Path.GetFullPath(Storage.Root), root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated storage.");
        MemoryReclaimer.ConfigureRendering(args);
        bool expectHybrid = !args.Contains("--software-rendering") && !args.Contains("--default-rendering");
        if (MemoryReclaimer.HybridRendering != expectHybrid)
            throw new InvalidOperationException("The normal startup must use hybrid rendering and respect explicit overrides.");
        ExpectMode(expectHybrid || args.Contains("--software-rendering") ? RenderMode.SoftwareOnly : RenderMode.Default, "Startup");
        var launchMode = RenderOptions.ProcessRenderMode;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var folder = Path.Combine(root, "notes");
        Directory.CreateDirectory(folder);
        path = Path.Combine(folder, "test.rtf");
        File.WriteAllText(Path.Combine(root, "config.txt"), "theme=4\r\nshowInTaskbar=False\r\nnoteEdgeDock=False\r\nnotesPath=" + folder + "\r\n");
        File.WriteAllText(path, @"{\rtf1\ansi A small desktop note\par Repeatable test}");
        InitConfig.InitSettings();
        DesktopCardTheme.Ensure();
        workspace = new NoteWorkspace();
        summary = new WorkSummarySession(workspace, null, null);
        // Keep both real background targets alive without reserving keys or touching the user's tray.
        var hotkeys = new GlobalHotkeys();
        var owner = DesktopTray.CreateMenuOwner(-20000, -20000);
        var anchor = MakeNote();
        Show(anchor);
        var rounds = int.Parse(args[1]);
        Console.WriteLine("phase,round,seconds,privateWS,commit,managed,gen2,handles,gdi,user,sources,closedAlive,imagesAlive");
        Sample("start", 0);
        if (MemoryReclaimer.HybridRendering) CheckHybrid(anchor);
        for (int i = 1; i <= rounds; i++) { Cycle(i); Sample("cycle", i); }
        for (int i = 0; i < int.Parse(args[2]); i++) { Pump(1000); Sample("idle", rounds); }
        anchor.DiscardAndClose();
        CheckTray(1);
        Pump(6500);
        Sample("trayIdle", 1);
        CheckReactivation(launchMode);
        Pump(6500);
        Sample("trayIdle", 4);
        // Only after all measurements have finished, distinguish rooted objects from pending GC.
        var theme = NoteTheme.All.First(t => t.Id == 4);
        var body = (ImageBrush)NoteThemeBrushes.Body(theme);
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Pump(100); }
        Sample("diagnostic", rounds);
        var survivors = Closed.Select(x => x.Target).Where(x => x != null).GroupBy(x => x.GetType().Name);
        foreach (var group in survivors) Console.Error.WriteLine("Retained {0} x {1}", group.Key, group.Count());
        var selected = (DrawingBrush)NoteThemeBrushes.SelectedBody(theme);
        var picture = (ImageDrawing)((DrawingGroup)selected.Drawing).Children[0];
        if (!ReferenceEquals(body, NoteThemeBrushes.Body(theme)) || !ReferenceEquals(body.ImageSource, picture.ImageSource))
            throw new InvalidOperationException("A live theme image was replaced after the selection brush was collected.");
        bool clean = !survivors.Any() && !Images.Any(x => x.IsAlive);
        CheckImageUndo(530);
        CheckImageUndo(1440);
        owner.Dispose();
        hotkeys.Dispose();
        summary.Dispose();
        app.Shutdown();
        return clean ? 0 : 1;
    }
}
