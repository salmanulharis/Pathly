using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Pathly.UiDriver;

/// <summary>Drives a real Pathly process through UI Automation and real keystrokes.</summary>
internal sealed class Driver : IDisposable
{
    public Process Process { get; }
    public AutomationElement Window { get; private set; }
    public IntPtr Handle { get; private set; }
    public double StartupMs { get; }

    public Driver(string exe, string settings)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.Environment["PATHLY_SETTINGS_DIR"] = settings;
        var clock = Stopwatch.StartNew();
        Process = Process.Start(info)!;
        Process.WaitForInputIdle();
        while (Process.MainWindowHandle == IntPtr.Zero) { Thread.Sleep(2); Process.Refresh(); }
        StartupMs = clock.Elapsed.TotalMilliseconds; // window created, message loop idle: ready for input
        Handle = Process.MainWindowHandle;
        Window = AutomationElement.FromHandle(Handle);
    }

    public static T Wait<T>(Func<T?> get, string what, int ms = 8000) where T : class
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(30))
            try { if (get() is { } found) return found; } catch (ElementNotAvailableException) { }
        throw new TimeoutException("Timed out waiting for " + what);
    }

    public static void Until(Func<bool> condition, string what, int ms = 8000) => Wait(() => condition() ? "" : null, what, ms);

    public AutomationElement? Try(string id, AutomationElement? root = null) =>
        (root ?? Window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
    public AutomationElement Find(string id) => Wait(() => Try(id), id);

    public void Click(string id)
    {
        var e = Find(id);
        Until(() => e.Current.IsEnabled, id + " to be enabled");
        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var i)) ((InvokePattern)i).Invoke();
        else if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var t)) ((TogglePattern)t).Toggle();
        else ((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
    }

    public string Text(string id) => Try(id)?.Current.Name ?? "";
    public string Input { get => ((ValuePattern)Find("InputBox").GetCurrentPattern(ValuePattern.Pattern)).Current.Value; set => ((ValuePattern)Find("InputBox").GetCurrentPattern(ValuePattern.Pattern)).SetValue(value); }

    public List<AutomationElement> Rows() =>
        Find("Results").FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem)).Cast<AutomationElement>().ToList();
    /// <summary>Visible rows as name → status.</summary>
    public List<(string Name, string Status)> Statuses() => Rows().Select(r => (r.Current.Name, r.Current.HelpText)).ToList();

    public void Select(params string[] names)
    {
        const byte ctrl = 0x11;
        for (var i = 0; i < names.Length; i++) ClickRow(names[i], i == 0 ? (byte)0 : ctrl);
        Until(() => Text("SelectionText").StartsWith(names.Length + " selected"), $"selection of {string.Join(", ", names)} (now: “{Text("SelectionText")}”; rows: {string.Join(", ", Statuses())})");
    }

    public void WaitChecked() => Until(() => Try("StopButton") is null && Try("CheckButton") is not null, "checking to finish", 20000);
    public string WaitNotice(string contains)
    {
        Until(() => Text("NoticeText").Contains(contains), $"notice “{contains}” (now: “{Text("NoticeText")}”)", 15000);
        return Text("NoticeText");
    }

    /// <summary>Answers the native folder picker.</summary>
    public void PickFolder(string path)
    {
        var dialog = Wait(() => Window.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "#32770")), "folder picker");
        var edit = Wait(() => Try("1152", dialog), "folder name box");
        ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
        // The picker ignores the button until it has finished loading, so ask again until it closes.
        for (var i = 0; i < 10; i++)
        {
            try
            {
                ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
                ((InvokePattern)Try("1", dialog)!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }
            catch (Exception e) when (e is ElementNotAvailableException or NullReferenceException or InvalidOperationException) { }
            for (var j = 0; j < 20; j++, Thread.Sleep(50))
                if (Window.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "#32770")) is null) return;
        }
        throw new TimeoutException("The folder picker did not close.");
    }

    // ---------- Keyboard: refuses to type unless Pathly is in front ----------

    public void Focus(string id) { Activate(); Find(id).SetFocus(); Thread.Sleep(80); }
    public void FocusRow(string name) { Activate(); Rows().First(r => r.Current.Name == name).SetFocus(); Thread.Sleep(80); }

    public void Activate()
    {
        for (var i = 0; i < 20 && GetForegroundWindow() != Handle; i++)
        {
            keybd_event(0x12, 0, 0, 0); SetForegroundWindow(Handle); keybd_event(0x12, 0, 2, 0); // a tap of Alt permits the switch
            Thread.Sleep(50);
        }
        if (GetForegroundWindow() != Handle) throw new InvalidOperationException("Pathly could not be brought to the front; not typing.");
    }

    public void Press(byte key, bool ctrl = false, bool shift = false)
    {
        if (GetForegroundWindow() != Handle) throw new InvalidOperationException("Pathly lost the foreground; not typing.");
        if (ctrl) keybd_event(0x11, 0, 0, 0);
        if (shift) keybd_event(0x10, 0, 0, 0);
        // Arrows and Delete must be marked "extended", or Windows treats them as number-pad keys and drops Shift.
        var extended = key is >= 0x25 and <= 0x28 or 0x2E ? 1u : 0;
        keybd_event(key, 0, extended, 0); keybd_event(key, 0, extended | 2, 0);
        if (shift) keybd_event(0x10, 0, 2, 0);
        if (ctrl) keybd_event(0x11, 0, 2, 0);
        Thread.Sleep(120);
    }

    /// <summary>A real mouse click on a row's name, optionally with Ctrl or Shift held.</summary>
    public void ClickRow(string name, byte modifier = 0)
    {
        Activate();
        var box = Rows().First(r => r.Current.Name == name).Current.BoundingRectangle;
        GetCursorPos(out var before);
        SetCursorPos((int)box.Left + 160, (int)(box.Top + box.Height / 2));
        if (modifier != 0) keybd_event(modifier, 0, 0, 0);
        mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0);
        Thread.Sleep(60);
        if (modifier != 0) keybd_event(modifier, 0, 2, 0);
        SetCursorPos(before.X, before.Y);
        Thread.Sleep(550); // keep successive clicks from becoming a double-click, which opens the file
    }

    /// <summary>A real mouse click in the middle of an element.</summary>
    public void ClickAt(string id)
    {
        Activate();
        var box = Find(id).Current.BoundingRectangle;
        SetCursorPos((int)(box.Left + box.Width / 2), (int)(box.Top + box.Height / 2));
        Thread.Sleep(80);
        mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0);
        Thread.Sleep(500);
    }

    public WindowVisualState State => ((WindowPattern)Window.GetCurrentPattern(WindowPattern.Pattern)).Current.WindowVisualState;

    // ---------- Window ----------

    public void Resize(int width, int height) { SetWindowPos(Handle, IntPtr.Zero, 0, 0, width, height, 0x16); Thread.Sleep(350); }
    public void Centre(int width, int height) { SetWindowPos(Handle, IntPtr.Zero, 200, 80, width, height, 0x14); Thread.Sleep(350); }

    public void Shot(string file)
    {
        Thread.Sleep(350);
        DwmGetWindowAttribute(Handle, 9, out var frame, 16);
        GetWindowRect(Handle, out var full);
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, full.Right - full.Left, full.Bottom - full.Top);
        var old = SelectObject(dc, bitmap);
        PrintWindow(Handle, dc, 2);
        SelectObject(dc, old);
        var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, new Int32Rect(frame.Left - full.Left, frame.Top - full.Top, frame.Right - frame.Left, frame.Bottom - frame.Top), BitmapSizeOptions.FromEmptyOptions());
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file)) png.Save(stream);
        DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen);
    }

    /// <summary>Longest time the UI thread took to answer while the action ran.</summary>
    public double WorstLatency(Action action, Func<bool> finished)
    {
        var worst = 0.0;
        var stop = false;
        var probe = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                var c = Stopwatch.StartNew();
                SendMessageTimeout(Handle, 0, IntPtr.Zero, IntPtr.Zero, 0, 10000, out _);
                worst = Math.Max(worst, c.Elapsed.TotalMilliseconds);
                Thread.Sleep(5);
            }
        });
        probe.Start();
        action();
        Until(finished, "work to finish", 30000);
        Volatile.Write(ref stop, true);
        probe.Join();
        return worst;
    }

    public void Dispose()
    {
        try { if (!Process.HasExited) { Process.CloseMainWindow(); if (!Process.WaitForExit(4000)) Process.Kill(); } } catch (InvalidOperationException) { }
        Process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
    [DllImport("user32")] private static extern bool GetCursorPos(out Pixel p);
    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int x, int y, uint data, nint extra);
    [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32")] private static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32")] private static extern IntPtr SendMessageTimeout(IntPtr w, uint m, IntPtr a, IntPtr b, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32")] private static extern IntPtr GetDC(IntPtr w);
    [DllImport("user32")] private static extern int ReleaseDC(IntPtr w, IntPtr dc);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr w, int a, out Rect r, int size);
}
