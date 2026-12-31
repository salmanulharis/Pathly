using System.Runtime.InteropServices;
using System.Windows;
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

    /// <summary>A few tidy scenes, sharp enough for high-resolution displays.</summary>
    public static async Task<int> SiteAsync(string output)
    {
        _out = Directory.CreateDirectory(output).FullName;
        _demo = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "..", "Studio"));
        if (Directory.Exists(_demo)) throw new IOException(_demo + " already exists, so it isn't used for sample data.");
        Directory.CreateDirectory(_demo);
        try
        {
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                var name = theme == AppTheme.Dark ? "dark" : "light";
                string[] lines =
                [
                    Make(@"Atlas\Launch plan.docx", 48_213),
                    Make(@"Atlas\Budget 2027.xlsx", 131_400),
                    Directory.CreateDirectory(At(@"Atlas\Photography")).FullName,
                    At(@"Atlas\Contract signed.pdf"),
                    Make(@"Shared\Meeting notes.txt", 2_100),
                    Make(@"Shared\Setup guide.md", 5_800),
                    At(@"Brand\Old logo.png"),
                    Make(@"Brand\Colour palette.png", 88_400),
                    Make(@"Atlas\Photography\Harbour at dawn.jpg", 2_640_000),
                ];
                foreach (var (file, size) in new[] { (@"Archive\2025\Contract signed.pdf", 88_000), (@"Archive\2026\Contract signed.pdf", 91_500), (@"Archive\2026\Old logo.png", 7_300) }) Make(file, size);

                var h = Open(theme);
                ChangeDpi(h.Handle, 168, 1680, 1050);
                await Save(h, name + "-start");
                _ = h.Model.AddLines(lines);
                await h.Checked();
                await Task.Delay(800); // the icons arrive a little later
                await Save(h, name + "-results");
                h.Select(h.Model.Items[0], h.Model.Items[1], h.Model.Items[4], h.Model.Items[5]);
                await Save(h, name + "-selection");

                h.Model.CopyOrMoveTo(TransferKind.Copy, Directory.CreateDirectory(At("Delivery")).FullName);
                await h.OperationDone();
                await Save(h, name + "-copied");
                h.Model.DismissNotice.Execute(null);

                h.Model.Delete.Execute(null);
                await h.DialogOpen();
                await Save(h, name + "-recycle");
                h.Model.Dialog!.Dismiss();
                await Harness.Idle();

                h.Model.PickFolders = _ => [At("Archive")];
                h.Model.LocateAllMissing.Execute(null);
                await h.DialogOpen();
                var dialog = (LocateDialog)h.Model.Dialog!;
                await Harness.Until(() => dialog.IsIdle && dialog.HasRows, "the matches");
                dialog.Rows.OfType<LocateCandidate>().First(c => c.Path.Contains("2026")).IsChosen = true;
                await Save(h, name + "-locate");
                dialog.Close.Execute(null);
                h.Window.Close();
                await Harness.Idle();
                Directory.Delete(At("Delivery"), true);
            }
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
        _ = h.Model.AddLines(lines);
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
        await Save(h, Name("06-settings"), h.Get<Popup>("SettingsPopup"));
        h.Get<ToggleButton>("SettingsButton").IsChecked = false;

        h.Select(h.Model.Items[0], h.Model.Items[1]);
        await Harness.Idle();
        h.Model.Delete.Execute(null);
        await h.DialogOpen();
        await Save(h, Name("07-delete-confirmation"));
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();

        // Through this PC's own share, where there is no Recycle Bin: refused before anything happens.
        var shared = new[] { lines[0], lines[1] }.Select(p => $@"\\localhost\{p[0]}${p[2..]}").ToArray();
        if (File.Exists(shared[0]))
        {
            _ = h.Model.AddLines(shared);
            await h.Checked();
            var added = h.Model.Items.Where(i => i.FullText.StartsWith(@"\\", StringComparison.Ordinal)).ToArray();
            h.Select(added);
            await Harness.Idle();
            h.Model.Delete.Execute(null);
            await h.DialogOpen();
            ((ConfirmDialog)h.Model.Dialog!).Confirm.Execute(null);
            await h.OperationDone();
            h.Get<ToggleButton>("NoticeDetails").IsChecked = true;
            await Save(h, Name("26-delete-refused"));
            h.Model.RemoveSelected.Execute(null);
            h.Model.DismissNotice.Execute(null);
        }

        // A copy that would leave something out.
        Make(@"Projects\Library\readme.txt");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{At(@"Projects\Library\Shared")}\" \"{At(@"Projects\Shared")}\"") { CreateNoWindow = true })!.WaitForExit();
        _ = h.Model.AddLines([At(@"Projects\Library")]);
        await h.Checked();
        h.Select(h.Item("Library"));
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Copy, Directory.CreateDirectory(At("Copies")).FullName);
        await h.DialogOpen();
        await Save(h, Name("27-copy-would-be-incomplete"));
        h.Model.Dialog!.Dismiss();
        await h.OperationDone();
        h.Model.RemoveSelected.Execute(null);
        Directory.Delete(At(@"Projects\Library\Shared"));
        h.Model.DismissNotice.Execute(null);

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
        await Harness.Idle();
        h.Get<ToggleButton>("NoticeDetails").IsChecked = true;
        await Save(h, Name("10-partial-failure"));
        h.Model.DismissNotice.Execute(null);

        (h.Window.Width, h.Window.Height) = (560, 420);
        await Save(h, Name("11-small-window"));
        (h.Window.Width, h.Window.Height) = (1080, 700);
        h.Select(h.Model.Items[7], h.Model.Items[3]);
        await Harness.Idle();
        h.Model.RemoveSelected.Execute(null);
        await Save(h, Name("16-undo-list-change"));
        h.Model.UndoList.Execute(null);
        await h.Checked();

        // Destination, details, extraction, relative paths.
        h.Select(h.Model.Items[0], h.Model.Items[1], h.Model.Items[4]);
        await Harness.Idle();
        h.Model.CopyTo.Execute(null);
        await h.DialogOpen();
        await Save(h, Name("17-destination"));
        ((FolderDialog)h.Model.Dialog!).Path = At(@"Delivery\2027\Client review");
        await Harness.Until(() => ((FolderDialog)h.Model.Dialog!).IsMissing, "the folder check");
        ((FolderDialog)h.Model.Dialog!).CreateIt = true;
        await Save(h, Name("18-destination-new-folder"));
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();
        foreach (var (index, what) in new[] { (0, "19-details-file"), (5, "20-details-link") })
        {
            h.Select(h.Model.Items[index]);
            await Harness.Idle();
            h.Model.ShowDetails.Execute(null);
            await h.DialogOpen();
            await Task.Delay(300);
            await Save(h, Name(what));
            h.Model.Dialog!.Dismiss();
            await Harness.Idle();
        }
        _ = h.Model.ExtractAsync($"Hi, the upload failed again for \"{lines[0]}\" and {lines[1]}.\r\nLog: [11:42:07] ERROR cannot open {At(@"Projects\Atlas\Contract signed.pdf")}: not found (see https://example.com/help/errors, code 0x2)\r\nPlease check {lines[6]}, thanks!");
        await h.DialogOpen();
        await Harness.Until(() => ((ExtractDialog)h.Model.Dialog!).HasCandidates, "the extraction");
        await Save(h, Name("21-extract-paths"));
        h.Model.Dialog!.Dismiss();
        h.Model.Clear.Execute(null);
        await h.Model.AddLines([@"Atlas\Budget 2027.xlsx", @"Shared\setup-notes.md", @"Shared\missing.md", @"..\Backup\Photography\notes.txt", lines[0]]);
        await h.Checked();
        await Save(h, Name("22-relative-needs-base"));
        h.Model.SetBase(At("Projects"));
        await h.Checked();
        h.Model.DismissNotice.Execute(null);
        await Save(h, Name("23-relative-paths"));
        h.Model.SetBase(null);
        await h.Checked();
        h.Model.Clear.Execute(null);
        h.Model.DismissNotice.Execute(null);

        File.WriteAllText(At("inventory.csv"), $"Source,Copy,Owner\n{lines[0]},D:\\Backup\\a.docx,Design\n{lines[1]},D:\\Backup\\b.xlsx,Finance\n");
        h.Model.PickTextFile = () => At("inventory.csv");
        h.Model.Import.Execute(null);
        await h.DialogOpen();
        await Save(h, Name("24-import-choose-column"));
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();

        // Everything missing, then the search for it.
        foreach (var (file, size) in new[] { (@"Archive\2025\Atlas\Contract signed.pdf", 88_000), (@"Archive\2026\Final\Contract signed.pdf", 91_500), (@"Archive\2026\Brand\Old logo.svg", 7_300) }) Make(file, size);
        _ = h.Model.AddLines([At(@"Projects\Atlas\Contract signed.pdf"), At(@"Projects\Archive\Old logo.svg"), At(@"Projects\Archive\Meeting minutes.docx")]);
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

        for (var i = 0; i < 140; i++) Make($@"Many\Client {i:000}\brief.docx", 900 + i * 37);
        await h.Model.AddLines([At(@"Projects\Atlas\brief.docx"), lines[0]]);
        await h.Checked();
        h.Model.PickFolders = _ => [At("Many")];
        h.Model.LocateAllMissing.Execute(null);
        await h.DialogOpen();
        dialog = (LocateDialog)h.Model.Dialog!;
        await Harness.Until(() => dialog.IsIdle && dialog.HasRows, "the many matches");
        await Save(h, Name("25-more-matches-than-listed"));
        dialog.Close.Execute(null);
        h.Model.Clear.Execute(null);
        await Harness.Idle();

        _ = h.Model.AddLines([server.Base + "/trickle.bin", lines[0]]);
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
            foreach (var dpi in new[] { 120, 144, 168, 192 })
            {
                _ = h.Model.AddLines(lines);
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

    private static async Task Save(Harness h, string name, Popup? popup = null)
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
