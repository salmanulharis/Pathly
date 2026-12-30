using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pathly.Core.Operations;
using Pathly.Services;
using Pathly.Tests;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>Takes pictures of the real window as Windows draws it. The window opens behind all others, is never activated, and the clipboard isn't used.</summary>
internal static class Shots
{
    private static string _out = "", _demo = "";

    public static async Task<int> RunAsync(string output)
    {
        _out = Directory.CreateDirectory(output).FullName;
        _demo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "..", "PathlyDemo-" + Guid.NewGuid().ToString("N")[..4]);
        _demo = Directory.CreateDirectory(Path.GetFullPath(_demo)).FullName;
        try
        {
            CheckRealHotkey();
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark }) await Take(theme);
        }
        finally { Directory.Delete(_demo, true); }
        return 0;
    }

    private static string At(string relative) => Path.Combine(_demo, relative);

    private static string Make(string relative, int size = 1200, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), content + new string('x', size));
        File.SetLastWriteTime(At(relative), new DateTime(2026, 11, 3, 9, 20, 0).AddHours(size % 97));
        return At(relative);
    }

    private static Harness Open(AppTheme theme, double width = 1080, double height = 700)
    {
        ThemeService.Apply(theme);
        var h = new Harness(new Settings { Theme = theme, Width = width, Height = height }, activate: false);
        h.Window.WindowStartupLocation = WindowStartupLocation.Manual;
        (h.Window.Left, h.Window.Top) = (0, 0);
        SendToBack(h.Handle);
        return h;
    }

    private static async Task Take(AppTheme theme)
    {
        var dark = theme == AppTheme.Dark;
        string Name(string n) => $"{(dark ? "dark" : "light")}-{n}";
        using var server = new TestServer();
        if (Directory.Exists(At("Projects"))) Directory.Delete(_demo, true);
        string[] lines =
        [
            Make(@"Projects\Atlas\Atlas launch plan – final version for review.docx", 48_213),
            Make(@"Projects\Atlas\Budget 2027.xlsx", 131_400),
            Directory.CreateDirectory(At(@"Projects\Atlas\Photography")).FullName,
            At(@"Projects\Atlas\Contract signed.pdf"),
            Make(@"Projects\Shared\日本語 資料.txt", 2_100),
            server.Base + "/ok.txt?token=sample",
            Make(@"Projects\Shared\setup-notes.md", 5_800),
            At(@"Projects\Archive\Old logo.svg"),
            server.Base + "/auth",
            "\"C:\\unfinished|name.txt\"",
            Make(@"Projects\Atlas\Photography\cover-photo-high-resolution-export-with-a-very-long-descriptive-name-v12.jpeg", 640_000),
        ];

        var h = Open(theme);
        await Save(h, Name("01-empty"));
        h.Model.CheckAfterPaste = false;
        h.Model.AddLines(lines);
        await Save(h, Name("02-expanded-input"));
        h.Model.CheckAfterPaste = true;
        h.Model.Check.Execute(null);
        await h.Checked();
        await Save(h, Name("03-collapsed-input-mixed-results"));
        h.Select(h.Model.Items[0]);
        await Save(h, Name("04-single-selection"));
        h.Select([.. h.Model.Items.Take(7)]);
        await Save(h, Name("05-multiple-selection"));

        h.Get<ToggleButton>("SettingsButton").IsChecked = true;
        h.Get<Popup>("SettingsPopup").StaysOpen = true;
        await Save(h, Name("06-settings"), h.Get<Popup>("SettingsPopup"), alignRight: true);
        h.Get<ToggleButton>("SettingsButton").IsChecked = false;

        h.Select(h.Model.Items[0], h.Model.Items[1]);
        await Harness.Idle();
        h.Model.Delete.Execute(null);
        await h.DialogOpen();
        await Save(h, Name("07-delete-confirmation"));
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();

        // Conflicts: a folder first, then the files inside it.
        Make(@"Backup\Photography\cover-photo-high-resolution-export-with-a-very-long-descriptive-name-v12.jpeg", 610_000);
        Make(@"Backup\Photography\notes.txt", 100);
        Make(@"Projects\Atlas\Photography\notes.txt", 140);
        h.Select(h.Model.Items[2]);
        h.Model.CopyOrMoveTo(TransferKind.Copy, At("Backup"));
        await h.DialogOpen();
        await Save(h, Name("08-conflict-folder"));
        var folder = (ConflictDialog)h.Model.Dialog!;
        folder.Replace.Execute(null);
        await Harness.Until(() => h.Model.Dialog is not null && h.Model.Dialog != folder, "the file conflict");
        await Save(h, Name("09-conflict-file-inside"));
        h.Model.Dialog!.Dismiss();
        await h.OperationDone();

        // One locked file among several.
        using (new FileStream(h.Model.Items[1].FullText, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            h.Select(h.Model.Items[0], h.Model.Items[1], h.Model.Items[4], h.Model.Items[6]);
            h.Model.CopyOrMoveTo(TransferKind.Copy, Directory.CreateDirectory(At("Delivery")).FullName);
            await h.OperationDone();
        }
        h.Get<ToggleButton>("NoticeDetails").IsChecked = true;
        await Save(h, Name("10-partial-failure"));
        h.Model.DismissNotice.Execute(null);

        (h.Window.Width, h.Window.Height) = (560, 420);
        await Save(h, Name("11-small-window"));
        h.Model.Clear.Execute(null);
        (h.Window.Width, h.Window.Height) = (1080, 700);

        // Everything missing, then the search for it.
        foreach (var (file, size) in new[] { (@"Archive\2025\Atlas\Contract signed.pdf", 88_000), (@"Archive\2026\Final\Contract signed.pdf", 91_500), (@"Archive\2026\Brand\Old logo.svg", 7_300) }) Make(file, size);
        h.Model.AddLines([At(@"Projects\Atlas\Contract signed.pdf"), At(@"Projects\Archive\Old logo.svg"), At(@"Projects\Archive\Meeting minutes.docx")]);
        await h.Checked();
        await Save(h, Name("12-everything-missing"));
        h.Model.PickFolders = _ => [@"C:\Windows\WinSxS"]; // big enough to photograph the search while it runs
        h.Model.LocateAllMissing.Execute(null);
        await h.DialogOpen();
        var dialog = (LocateDialog)h.Model.Dialog!;
        await Task.Delay(500);
        await Save(h, Name("13-missing-file-search"));
        dialog.Stop.Execute(null);
        await Harness.Until(() => dialog.IsIdle, "the search to stop");
        dialog.Close.Execute(null);
        await Harness.Idle();
        h.Model.PickFolders = _ => [At("Archive")];
        h.Model.LocateAllMissing.Execute(null);
        await h.DialogOpen();
        dialog = (LocateDialog)h.Model.Dialog!;
        await Harness.Until(() => dialog.IsIdle && dialog.HasRows, "the matches");
        dialog.Rows.OfType<LocateCandidate>().First(c => c.Path.Contains("Final")).IsChosen = true;
        await Save(h, Name("14-multiple-matches"));
        dialog.Close.Execute(null);
        h.Model.Clear.Execute(null);
        await Harness.Idle();

        h.Model.AddLines([server.Base + "/trickle.bin", lines[0]]);
        await h.Checked();
        h.Select(h.Model.Items[0]);
        await Harness.Idle();
        _ = h.Model.DownloadAsync(At("Delivery"));
        await Task.Delay(1500);
        await Save(h, Name("15-download-progress"));
        h.Model.CancelOperation.Execute(null);
        await h.OperationDone();
        h.Model.Clear.Execute(null);

        if (!dark)
        {
            // Windows' own "the scale changed" message, so this is the app's real behaviour on a display with that scale.
            foreach (var dpi in new[] { 120, 144, 168 })
            {
                h.Model.AddLines(lines);
                await h.Checked();
                h.Select([.. h.Model.Items.Take(7)]);
                ChangeDpi(h.Handle, dpi, 1097 * dpi / 96, 617 * dpi / 96);
                await Harness.Idle();
                var actual = VisualTreeHelper.GetDpi(h.Window).DpiScaleX * 96;
                Console.WriteLine($"scale {dpi * 100 / 96}%: window reports {actual * 100 / 96:0}%, {h.Window.ActualWidth:0}x{h.Window.ActualHeight:0} units");
                await Save(h, $"scale-{dpi * 100 / 96}-percent");
                h.Model.Clear.Execute(null);
            }
        }
        h.Window.Close();
        await Harness.Idle();
    }

    /// <summary>Real registration, for a moment, of a combination nobody uses.</summary>
    private static void CheckRealHotkey()
    {
        const ModifierKeys all = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
        Harness first = Open(AppTheme.Light), second = Open(AppTheme.Light);
        first.Model.SetShortcut(all, Key.F23);
        second.Model.SetShortcut(all, Key.F23);
        first.Model.ShortcutEnabled = true;
        second.Model.ShortcutEnabled = true;
        var conflict = first.Model.ShortcutEnabled && !second.Model.ShortcutEnabled && second.Model.ShortcutProblem is not null;
        first.Model.ShortcutEnabled = false;
        second.Model.ShortcutEnabled = true;
        Console.WriteLine($"{(conflict && second.Model.ShortcutEnabled ? "PASS" : "FAIL")}  Real hotkey: registered, conflict reported, freed again");
        second.Model.ShortcutEnabled = false;
        first.Window.Close();
        second.Window.Close();
    }

    private static async Task Save(Harness h, string name, Popup? popup = null, bool alignRight = false)
    {
        await Harness.Idle();
        await Task.Delay(180);
        var picture = Capture(h.Handle);
        if (popup is not null)
        {
            // A popup is a transparent window of its own, so it is rendered separately and laid over the picture.
            var content = (FrameworkElement)popup.Child;
            var child = new RenderTargetBitmap((int)content.ActualWidth + 16, (int)content.ActualHeight + 16, 96, 96, PixelFormats.Pbgra32);
            child.Render(content);
            var visual = new DrawingVisual();
            using (var d = visual.RenderOpen())
            {
                d.DrawImage(picture, new Rect(0, 0, picture.PixelWidth, picture.PixelHeight));
                d.DrawImage(child, new Rect(picture.PixelWidth - child.PixelWidth - 140, 40, child.PixelWidth, child.PixelHeight));
            }
            var both = new RenderTargetBitmap(picture.PixelWidth, picture.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            both.Render(visual);
            picture = both;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        await using var file = File.Create(Path.Combine(_out, name + ".png"));
        encoder.Save(file);
    }

    private static BitmapSource Capture(IntPtr window)
    {
        const uint fullContent = 2;
        GetWindowRect(window, out var r);
        IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, r.Right - r.Left, r.Bottom - r.Top), old = SelectObject(memory, bitmap);
        try
        {
            PrintWindow(window, memory, fullContent);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }

    private static void ChangeDpi(IntPtr window, int dpi, int width, int height)
    {
        const int dpiChanged = 0x2E0;
        var r = new Bounds { Left = 0, Top = 0, Right = width, Bottom = height };
        SendMessageW(window, dpiChanged, dpi | dpi << 16, ref r);
        SendToBack(window);
    }

    private static void SendToBack(IntPtr window)
    {
        const int bottom = 1;
        const uint noSize = 1, noMove = 2, noActivate = 16;
        SetWindowPos(window, bottom, 0, 0, 0, 0, noSize | noMove | noActivate);
    }

    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32")] private static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);
    [DllImport("user32")] private static extern nint SendMessageW(IntPtr window, int message, nint wParam, ref Bounds bounds);
    [DllImport("user32")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32")] private static extern bool DeleteDC(IntPtr dc);
}
