using System.Diagnostics;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Pathly.UiDriver;

// Usage: Pathly.UiDriver <Pathly.exe> <output folder> [flow|extra|drag|shots|perf]...
// Works only on disposable files in C:\Users\Public\PathlyDemo, which it creates and removes. Uses the clipboard and restores its text or files.
const string Demo = @"C:\Users\Public\PathlyDemo";
int failures = 0;
var thread = new Thread(() => Main2(args)) { IsBackground = false };
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
return failures;

void Main2(string[] a)
{
    string exe = a[0], output = Directory.CreateDirectory(a[1]).FullName;
    var modes = a.Length > 2 ? a[2..] : ["flow", "extra", "shots", "perf"];
    if (Directory.Exists(Demo)) throw new InvalidOperationException(Demo + " already exists; refusing to touch it.");
    var savedText = Clip.ContainsText() ? Clip.GetText() : null;
    var savedFiles = Clip.ContainsFileDropList() ? Clip.GetFileDropList() : null;
    var settings = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PathlyDriver-" + Guid.NewGuid().ToString("N"))).FullName;
    using var web = new HttpListener();
    web.Prefixes.Add("http://localhost:48611/");
    web.Start();
    _ = Task.Run(async () => { while (web.IsListening) try { var c = await web.GetContextAsync(); _ = Task.Run(() => Serve(c)); } catch { return; } });
    try
    {
        foreach (var mode in modes)
        {
            CreateDemo();
            try
            {
                if (mode == "drag") Drag(settings);
                else if (mode == "extra") Extra(exe, settings);
                else if (mode == "flow") Flow(exe, settings);
                else if (mode == "shots") Shots(exe, settings, output);
                else Perf(exe, settings);
            }
            catch (Exception e) { failures++; Console.WriteLine($"FAIL  {mode} stopped: {e.Message}\n{e.StackTrace}"); }
            finally { Directory.Delete(Demo, true); }
        }
    }
    finally
    {
        Directory.Delete(settings, true);
        if (savedFiles is not null) Clip.SetFileDropList(savedFiles); else if (savedText is not null) Clip.SetText(savedText); else Clip.Clear();
    }
    Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
}

static void Serve(HttpListenerContext c)
{
    var name = c.Request.Url!.AbsolutePath;
    if (name.StartsWith("/private")) c.Response.StatusCode = 401;
    else if (name.EndsWith(".mp4"))
    {
        c.Response.ContentLength64 = 60_000_000;
        if (c.Request.HttpMethod != "HEAD")
            try { for (var i = 0; i < 600; i++) { c.Response.OutputStream.Write(new byte[100_000]); Thread.Sleep(10); } }
            catch (HttpListenerException) { return; }
    }
    else if (!name.StartsWith("/files")) c.Response.StatusCode = 404;
    else
    {
        var body = Encoding.UTF8.GetBytes(new string('x', 48_000));
        c.Response.ContentLength64 = body.Length;
        if (c.Request.HttpMethod != "HEAD") c.Response.OutputStream.Write(body);
    }
    c.Response.Close();
}

static string Make(string relative, int size)
{
    var path = Path.Combine(Demo, relative);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, new byte[size]);
    File.SetLastWriteTime(path, new DateTime(2026, 11, 3, 9, 30, 0).AddHours(relative.Length * 7));
    return path;
}

static void CreateDemo()
{
    Make(@"Projects\Spring campaign\Brief.docx", 48_200);
    Make(@"Projects\Spring campaign\Budget 2026.xlsx", 91_400);
    Make(@"Projects\Spring campaign\Hero image.png", 2_410_000);
    Make(@"Projects\Résumé – 最終版.pdf", 312_000);
    Make(@"Projects\Release notes.txt", 3_100);
    Make(@"Archive\2025\Contract, signed.pdf", 640_000);
    Make(@"Delivery\Brief.docx", 41_000);
    Make(@"Delivery\Hero image.png", 1_900_000);
}

static string[] Sample() =>
[
    $@"""{Demo}\Projects\Spring campaign\Brief.docx""",
    $@"{Demo}\Projects\Spring campaign\Budget 2026.xlsx",
    $@"{Demo}\Projects\Spring campaign\Hero image.png",
    $@"{Demo}\Projects\Résumé – 最終版.pdf",
    $@"{Demo}\Projects\Release notes.txt",
    $@"{Demo}\Archive\2025\Contract, signed.pdf",
    $@"{Demo}\Projects\Spring campaign",
    $@"{Demo}\Projects\Old logo.svg",
    "http://localhost:48611/files/Press%20kit.zip",
    "http://localhost:48611/private/Report.pdf",
    "http://localhost:48611/gone.pdf",
    @"Q:\Backup\Photos.zip",
    "notes about the launch",
];

void Check(string what, bool ok, string? detail = null)
{
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}{(ok || detail is null ? "" : "  → " + detail)}");
}

static (string[] Files, int Effect) ClipFiles() =>
    (Clip.GetFileDropList().Cast<string>().ToArray(), Clip.GetData("Preferred DropEffect") is MemoryStream m ? m.ReadByte() : -1);

void Flow(string exe, string settings)
{
    const byte V = 0x56, C = 0x43, X = 0x58, A = 0x41, F = 0x46, Enter = 0x0D, Esc = 0x1B, Del = 0x2E, F5 = 0x74;
    using var p = new Driver(exe, settings);
    p.Centre(1200, 900);

    // Paste by keyboard, automatic check, mixed statuses, duplicates.
    Clip.SetText(string.Join("\r\n", Sample().Append($@"{Demo.ToLower()}\PROJECTS\release notes.txt")));
    p.Focus("InputBox"); p.Press(V, ctrl: true); p.WaitChecked();
    var s = p.Statuses().ToDictionary(r => r.Name, r => r.Status);
    Check("Ctrl+V pastes and checks a mixed batch", s.Count == 13 && s["Brief.docx"] == "Found" && s["Spring campaign"] == "Folder" && s["Old logo.svg"] == "Missing" && s["Press kit.zip"] == "Online" &&
        s["Report.pdf"] == "Authentication required" && s["Photos.zip"] == "Drive unavailable" && s["notes about the launch"] == "Invalid path", string.Join("; ", s));
    Check("Duplicates are reported", p.Text("InputHint").Contains("1 duplicate"), p.Text("InputHint"));

    // Text editing must never trigger file actions.
    p.Select("Release notes.txt");
    p.Focus("InputBox"); p.Press(A, ctrl: true); p.Press(C, ctrl: true);
    Check("Ctrl+A / Ctrl+C in the input copy text", Clip.ContainsText() && !Clip.ContainsFileDropList());
    p.Press(Esc); p.Focus("SearchBox"); p.Press(Del);
    Check("Delete in a text box asks nothing", p.Try("DialogConfirm") is null);

    // Clipboard interoperability.
    p.FocusRow("Release notes.txt"); p.Press(C, ctrl: true); p.WaitNotice("copied");
    var clip = ClipFiles();
    Check("Ctrl+C puts files on the clipboard as a copy", clip.Files is [$@"{Demo}\Projects\Release notes.txt"] && clip.Effect == 5, clip.Effect.ToString());
    p.Press(X, ctrl: true); p.WaitNotice("cut");
    clip = ClipFiles();
    Check("Ctrl+X marks files as cut", clip.Files.Length == 1 && clip.Effect == 2, clip.Effect.ToString());

    // Explorer itself pastes our cut file, then Pathly notices.
    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
    shell.NameSpace($@"{Demo}\Archive").Self.InvokeVerb("paste");
    for (var i = 0; i < 100 && !File.Exists($@"{Demo}\Archive\Release notes.txt"); i++) { Pump(); Thread.Sleep(50); }
    Check("Windows Shell pastes Pathly's cut file as a move", File.Exists($@"{Demo}\Archive\Release notes.txt") && !File.Exists($@"{Demo}\Projects\Release notes.txt"));

    // Files copied by another program paste into the list and into a folder.
    var drop = new System.Collections.Specialized.StringCollection { $@"{Demo}\Archive\Release notes.txt" };
    Clip.SetFileDropList(drop);
    p.FocusRow("Brief.docx"); p.Press(V, ctrl: true); p.WaitChecked();
    Check("Ctrl+V in the list adds copied files", p.Statuses().Count(r => r.Name == "Release notes.txt") == 2);
    p.FocusRow("Brief.docx"); p.Press(F5); p.WaitChecked();
    Check("F5 rechecks and shows the moved file as missing", p.Statuses().Count(r => r is ("Release notes.txt", "Missing")) == 1);
    p.Select("Brief.docx");
    p.Click("MoreButton"); MenuItem(p, "Paste files to…");
    p.PickFolder($@"{Demo}\Delivery"); p.WaitNotice("Copied 1 item");
    Check("Paste files to a chosen folder", File.Exists($@"{Demo}\Delivery\Release notes.txt"));

    // Copy with conflicts: one replaced, one kept twice.
    p.Select("Brief.docx", "Hero image.png");
    p.Click("CopyToButton"); p.PickFolder($@"{Demo}\Delivery");
    p.Click("ConflictReplace"); Thread.Sleep(200); p.Click("ConflictKeepBoth"); p.WaitNotice("Copied 2 items");
    Check("Conflict: replace", new FileInfo($@"{Demo}\Delivery\Brief.docx").Length == 48_200);
    Check("Conflict: keep both", new FileInfo($@"{Demo}\Delivery\Hero image.png").Length == 1_900_000 && new FileInfo($@"{Demo}\Delivery\Hero image (2).png").Length == 2_410_000);

    p.Click("CopyToButton"); p.PickFolder($@"{Demo}\Delivery"); p.Find("ConflictSkip"); p.Activate(); p.Press(Esc);
    p.WaitNotice("Cancelled");
    Check("Escape cancels at a conflict without changes", Directory.GetFiles($@"{Demo}\Delivery").Length == 4);

    // Move with a locked file: partial success, list follows the file.
    using (new FileStream($@"{Demo}\Projects\Résumé – 最終版.pdf", FileMode.Open, FileAccess.Read, FileShare.None))
    {
        p.Select("Budget 2026.xlsx", "Résumé – 最終版.pdf");
        p.Click("MoveToButton"); p.PickFolder($@"{Demo}\Delivery");
        var notice = p.WaitNotice("failed"); p.WaitChecked();
        Check("Move reports a partial failure", notice.Contains("Moved 1 item") && notice.Contains("1 failed"), notice);
    }
    Check("Moved row follows the file, and the input matches", p.Statuses().Contains(("Budget 2026.xlsx", "Found")) && p.Input.Contains($@"{Demo}\Delivery\Budget 2026.xlsx"));

    // Download.
    p.Select("Press kit.zip"); p.Click("DownloadButton"); p.PickFolder($@"{Demo}\Delivery"); p.WaitNotice("Downloaded 1 item"); p.WaitChecked();
    Check("Download saves the file and selects the local copy", new FileInfo($@"{Demo}\Delivery\Press kit.zip").Length == 48_000 && p.Try("MoveToButton") is not null);

    // Delete: cancelled, then confirmed.
    p.FocusRow("Contract, signed.pdf"); p.Select("Contract, signed.pdf"); p.Press(Del); p.Find("DialogConfirm"); p.Press(Esc);
    Driver.Until(() => p.Try("DialogConfirm") is null, "dialog to close");
    Check("Escape on the delete confirmation keeps the file", File.Exists($@"{Demo}\Archive\2025\Contract, signed.pdf"));
    p.FocusRow("Contract, signed.pdf"); p.Press(Del); p.Click("DialogConfirm"); p.WaitNotice("Recycle Bin"); p.WaitChecked();
    Check("Delete moves to the Recycle Bin", !File.Exists($@"{Demo}\Archive\2025\Contract, signed.pdf") && PurgeRecycled() == 1);
    Check("Deleted row becomes missing", p.Statuses().Contains(("Contract, signed.pdf", "Missing")));

    // Remove from list leaves files alone.
    p.Select("Hero image.png"); p.Click("MoreButton"); MenuItem(p, "Remove from this list"); p.WaitNotice("Removed 1 entry");
    Check("Remove from list keeps the file", p.Statuses().All(r => r.Name != "Hero image.png") && File.Exists($@"{Demo}\Projects\Spring campaign\Hero image.png") && !p.Input.Contains("campaign\\Hero image"));

    // Search, filter, select all, sort.
    p.FocusRow("Brief.docx"); p.Press(F, ctrl: true); Thread.Sleep(50); foreach (var letter in "BRIEF") p.Press((byte)letter);
    Driver.Until(() => p.Rows().Count == 1, "search to narrow");
    Check("Ctrl+F searches", p.Statuses()[0].Name == "Brief.docx");
    p.Press(Esc); Driver.Until(() => p.Rows().Count > 5, "search to clear");
    p.FocusRow("Brief.docx"); p.Press(A, ctrl: true);
    Driver.Until(() => p.Text("SelectionText").StartsWith(p.Rows().Count + " selected"), "select all");
    Check("Ctrl+A in the list selects every row", true);
    p.ClickRow("Brief.docx"); p.Press(0x28, shift: true); p.Press(0x28, shift: true);
    Check("Shift+Down extends the selection", p.Text("SelectionText").StartsWith("3 selected"), p.Text("SelectionText"));
    p.Click("SelectAllBox"); Thread.Sleep(100); p.Click("SelectAllBox"); p.Click("SelectAvailableButton");
    Driver.Until(() => p.Text("SelectionText").Length > 0, "available selection");
    var available = p.Statuses().Count(r => r.Status is "Found" or "Folder" or "Online");
    Check("Select all available skips missing and inaccessible", p.Text("SelectionText").StartsWith(available + " selected"), p.Text("SelectionText"));
    p.Focus("InputBox"); p.Press(Enter); p.WaitChecked();
    Check("Enter in the input checks", p.Statuses().All(r => r.Status is not ("Checking" or "Not checked")));
    p.Click("ClearButton");
    Driver.Until(() => p.Input.Length == 0 && p.Try("Results") is null, "clear");
    Check("Clear empties the input and list", true);
}

static void Pump()
{
    var frame = new System.Windows.Threading.DispatcherFrame();
    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
    System.Windows.Threading.Dispatcher.PushFrame(frame);
}

void Drag(string settings)
{
    Environment.SetEnvironmentVariable("PATHLY_SETTINGS_DIR", settings);
    string[] files = [$@"{Demo}\Projects\Release notes.txt", $@"{Demo}\Projects\Spring campaign", $@"{Demo}\Delivery\Hero image.png"];
    var (effect, moveOnly, statuses) = OleDrop.Run(files);
    Check("Drop tells the source app it was a copy, never a move", effect == 1, effect.ToString());
    Check("A move-only drag is refused", moveOnly == 0, moveOnly.ToString());
    Check("Dropped files and folders are listed and checked", statuses.SequenceEqual(["Found", "Folder", "Found"]), string.Join(", ", statuses));
    Check("Dropping leaves the originals in place", files.All(Path.Exists));
}

void Extra(string exe, string settings)
{
    using var p = new Driver(exe, settings);
    p.Centre(1100, 760);
    Clip.SetText($"{Demo}\\Projects\\Release notes.txt\n{Demo}\\Projects\\Spring campaign\n{Demo}\\Delivery\\Hero image.png");
    p.Click("PasteButton"); p.WaitChecked();

    void Header(string start) => ((InvokePattern)Driver.Wait(() => p.Find("Results").FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.HeaderItem)).Cast<AutomationElement>().FirstOrDefault(h => h.Current.Name.StartsWith(start)), start).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    string Order() { Thread.Sleep(200); return string.Join("|", p.Statuses().Select(r => r.Name)); }
    var entered = Order();
    Header("Name"); var up = Order(); Header("Name"); var down = Order(); Header("Name");
    Check("Sorting: ascending, descending, original order", up == "Hero image.png|Release notes.txt|Spring campaign" && down == "Spring campaign|Release notes.txt|Hero image.png" && Order() == entered, $"{up} / {down} / {Order()}");

    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
    dynamic? Explorer(string folder)
    {
        foreach (dynamic w in shell.Windows()) try { if (string.Equals((string)w.Document.Folder.Self.Path, folder, StringComparison.OrdinalIgnoreCase)) return w; } catch (Exception) { }
        return null;
    }
    void InExplorer(string what, string folder, Func<dynamic, bool> ok)
    {
        dynamic? w = null;
        for (var i = 0; i < 100 && !(w is not null && ok(w)); i++) { Thread.Sleep(100); w = Explorer(folder); }
        Check(what, w is not null && ok(w));
        w?.Quit(); // only the window this test opened, on the demo folder
    }
    p.Select("Release notes.txt"); p.Click("RevealButton");
    InExplorer("Show in folder opens Explorer with the file selected", $@"{Demo}\Projects", w => w.Document.SelectedItems().Count == 1 && (string)w.Document.SelectedItems().Item(0).Path == $@"{Demo}\Projects\Release notes.txt");
    p.Select("Spring campaign"); p.Press(0x0D);
    InExplorer("Enter opens a folder", $@"{Demo}\Projects\Spring campaign", _ => true);

    p.ClickAt("MaximizeButton");
    Check("Maximize button works with a real click", p.State == WindowVisualState.Maximized, p.State.ToString());
    p.ClickAt("MaximizeButton");
    Check("Restore button works with a real click", p.State == WindowVisualState.Normal, p.State.ToString());

    p.Click("ClearButton");
    Clip.SetText("http://localhost:48611/files/Product%20video.mp4");
    p.Click("PasteButton"); p.WaitChecked();
    p.Select("Product video.mp4"); p.Click("DownloadButton"); p.PickFolder($@"{Demo}\Archive"); Thread.Sleep(600);
    p.Process.CloseMainWindow(); p.Click("DialogCancel"); Thread.Sleep(300);
    Check("Closing during an operation asks first", !p.Process.HasExited && p.Try("CancelOperationButton") is not null);
    p.Process.CloseMainWindow(); p.Click("DialogConfirm");
    Check("Stop and close ends the app and cleans up", p.Process.WaitForExit(5000) && Directory.GetFiles($@"{Demo}\Archive").Length == 0);
}

static void MenuItem(Driver p, string name)
{
    var item = Driver.Wait(() => AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, p.Process.Id)).Cast<AutomationElement>()
        .Select(w => w.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem), new PropertyCondition(AutomationElement.NameProperty, name)))).FirstOrDefault(m => m is not null), "menu item " + name);
    ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    Thread.Sleep(150);
}

// Removes only entries that came from the demo folder.
static int PurgeRecycled()
{
    var count = 0;
    var bin = @"C:\$Recycle.Bin\" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
    foreach (var index in Directory.GetFiles(bin, "$I*"))
    {
        if (!Encoding.Unicode.GetString(File.ReadAllBytes(index)).Contains(Demo + "\\")) continue;
        var data = Path.Combine(bin, "$R" + Path.GetFileName(index)[2..]);
        if (Directory.Exists(data)) Directory.Delete(data, true); else File.Delete(data);
        File.Delete(index);
        count++;
    }
    return count;
}

void Shots(string exe, string settings, string output)
{
    string At(string n) => Path.Combine(output, n + ".png");
    using var p = new Driver(exe, settings);
    p.Click("SettingsButton"); ThemeButton(p, "ThemeLight");
    p.Centre(1080, 700);
    p.Activate();
    p.Shot(At("01-empty-light"));
    Clip.SetText(string.Join("\r\n", Sample()));
    p.Click("PasteButton"); p.WaitChecked(); Thread.Sleep(400);
    p.Shot(At("02-mixed-results-light"));
    p.Select("Brief.docx", "Budget 2026.xlsx", "Hero image.png");
    p.Shot(At("03-selection-actions-light"));
    p.Click("CopyToButton"); p.PickFolder($@"{Demo}\Delivery"); p.Find("ConflictSkip");
    p.Shot(At("04-conflict-light"));
    p.Click("ConflictKeepBoth"); Thread.Sleep(200); p.Click("ConflictKeepBoth"); p.WaitNotice("Copied"); 
    p.Click("SettingsButton"); ThemeButton(p, "ThemeDark");
    p.Shot(At("05-results-dark"));
    using (new FileStream($@"{Demo}\Projects\Résumé – 最終版.pdf", FileMode.Open, FileAccess.Read, FileShare.None))
    {
        p.Select("Résumé – 最終版.pdf", "Release notes.txt");
        p.Click("MoveToButton"); p.PickFolder($@"{Demo}\Delivery"); p.WaitNotice("failed"); p.WaitChecked();
        p.Click("NoticeDetails");
        p.Shot(At("06-partial-failure-dark"));
    }
    p.Select("Brief.docx", "Budget 2026.xlsx"); p.Click("DeleteButton"); p.Find("DialogConfirm");
    p.Shot(At("07-delete-confirmation-dark"));
    p.Click("DialogCancel"); Thread.Sleep(200);
    p.Centre(640, 520);
    p.Shot(At("08-small-window-dark"));
    p.Click("ClearButton"); p.Centre(1080, 700);
    Clip.SetText("http://localhost:48611/files/Product%20video.mp4\r\n" + string.Join("\r\n", Sample()));
    p.Click("PasteButton"); p.WaitChecked();
    p.Select("Product video.mp4"); p.Click("DownloadButton"); p.PickFolder($@"{Demo}\Archive"); Thread.Sleep(2000);
    p.Shot(At("10-download-progress-dark"));
    p.Click("CancelOperationButton"); p.WaitNotice("cancelled");
    Check("Cancelling a download leaves no partial file", Directory.GetFiles($@"{Demo}\Archive").Length == 0);
    p.Click("ClearButton");
    p.Shot(At("09-empty-dark"));
}

static void ThemeButton(Driver p, string id)
{
    var e = Driver.Wait(() => AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, p.Process.Id)).Cast<AutomationElement>().Select(w => p.Try(id, w)).FirstOrDefault(x => x is not null), id);
    ((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
    Thread.Sleep(200);
    p.Click("SettingsButton");
    Thread.Sleep(200);
}

void Perf(string exe, string settings)
{
    var starts = new List<double>();
    for (var i = 0; i < 6; i++) { using var p = new Driver(exe, settings); starts.Add(p.StartupMs); Thread.Sleep(300); }
    Console.WriteLine($"MEASURE startup to ready window: first {starts[0]:F0} ms, then median {starts.Skip(1).Order().ElementAt(2):F0} ms (all: {string.Join(", ", starts.Select(x => x.ToString("F0")))})");

    using var app = new Driver(exe, settings);
    Thread.Sleep(8000); // let launch work settle
    app.Process.Refresh();
    Console.WriteLine($"MEASURE idle memory: private {app.Process.PrivateMemorySize64 / 1048576.0:F0} MB, working set {app.Process.WorkingSet64 / 1048576.0:F0} MB");
    var cpu = app.Process.TotalProcessorTime;
    Thread.Sleep(10000);
    app.Process.Refresh();
    Console.WriteLine($"MEASURE idle CPU over 10 s: {(app.Process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms");

    Directory.CreateDirectory($@"{Demo}\bulk");
    foreach (var count in new[] { 1000, 5000 })
    {
        var lines = Enumerable.Range(0, count).Select(i => { var f = $@"{Demo}\bulk\file {i}.txt"; if (i % 4 != 0 && !File.Exists(f)) File.WriteAllText(f, "x"); return f; });
        Clip.SetText(string.Join("\r\n", lines));
        if (app.Input.Length > 0) app.Click("ClearButton");
        var clock = Stopwatch.StartNew();
        var worst = app.WorstLatency(() => app.Click("PasteButton"), () => app.Text("InputHint").StartsWith($"{count:N0} paths"));
        Console.WriteLine($"MEASURE paste + check {count:N0} paths, fully displayed: {clock.ElapsedMilliseconds} ms; longest UI pause {worst:F0} ms");
        var containers = app.Rows().Count;
        Check($"List of {count:N0} is virtualized ({containers} rows realised)", containers < 100);
    }
    worstOf(app, "select all available", () => app.Click("SelectAvailableButton"), () => app.Text("SelectionText").StartsWith("3,750 selected"));
    worstOf(app, "recheck 5,000", () => { app.Activate(); app.Press(0x74); }, () => app.Try("StopButton") is null);
    app.Process.Refresh();
    Console.WriteLine($"MEASURE memory with 5,000 results: private {app.Process.PrivateMemorySize64 / 1048576.0:F0} MB");

    void worstOf(Driver d, string what, Action act, Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        var worst = d.WorstLatency(act, done);
        Console.WriteLine($"MEASURE {what}: {clock.ElapsedMilliseconds} ms; longest UI pause {worst:F0} ms");
    }
}

/// <summary>Clipboard access that waits its turn when another program is using it.</summary>
internal static class Clip
{
    private static T Retry<T>(Func<T> action)
    {
        for (var i = 0; ; i++)
            try { return action(); } catch (System.Runtime.InteropServices.COMException) when (i < 30) { Thread.Sleep(100); }
    }
    public static bool ContainsText() => Retry(Clipboard.ContainsText);
    public static bool ContainsFileDropList() => Retry(Clipboard.ContainsFileDropList);
    public static string GetText() => Retry(Clipboard.GetText);
    public static System.Collections.Specialized.StringCollection GetFileDropList() => Retry(Clipboard.GetFileDropList);
    public static object? GetData(string format) => Retry(() => Clipboard.GetData(format));
    public static void SetText(string text) => Retry(() => { Clipboard.SetDataObject(text, true); return 0; });
    public static void SetFileDropList(System.Collections.Specialized.StringCollection files) => Retry(() => { Clipboard.SetFileDropList(files); return 0; });
    public static void Clear() => Retry(() => { Clipboard.Clear(); return 0; });
}
