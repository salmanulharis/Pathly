using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>
/// Measures the window with large, realistic lists of real files. Uses nothing newer than Phase 02 except by name, so
/// that version can be measured with the same code. Scenarios: existing, mixed, missing, names, network, select, cycles, locate, plan.
/// </summary>
internal static class Perf
{
    private static string _folder = "";

    public static async Task<int> RunAsync(string scenario)
    {
        _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PathlyTests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await List([.. Existing(500), .. Missing(500)], 2, null); // warm-up: JIT and first use of the network and Shell code
            switch (scenario)
            {
                case "existing": foreach (var n in new[] { 1000, 5000, 10000 }) await List(Existing(n), 4, $"{n,6} existing files"); break;
                case "mixed": foreach (var n in new[] { 1000, 5000, 10000 }) await List([.. Existing(n * 6 / 10), .. Missing(n * 3 / 10), .. Folders(n / 10)], 4, $"{n,6} mixed (60% files, 30% missing, 10% folders)"); break;
                case "missing": foreach (var n in new[] { 1000, 5000, 10000 }) await List([.. Existing(n / 10), .. Missing(n * 9 / 10)], 4, $"{n,6} mostly missing (90%)"); break;
                case "names": await List(SameName(5000), 4, "  5000 files with one name in 5,000 folders"); break;
                case "network": await Network(); break;
                case "select": await Select(); break;
                case "cycles": await Cycles(); break;
                case "memory": await Memory(); break;
                case "locate": await Locate(); break;
                case "plan": Plan(); break;
                default: return 2;
            }
        }
        finally { Directory.Delete(_folder, true); }
        return 0;
    }

    // ---------- Disposable files ----------

    private static readonly string[] Extensions = [".txt", ".docx", ".pdf", ".jpg", ".xlsx", ".png", ".cs", ".mp4"];

    private static string[] Make(int count, Func<int, string> name)
    {
        var paths = Enumerable.Range(0, count).Select(i => Path.Combine(_folder, name(i))).ToArray();
        foreach (var folder in paths.Select(p => Path.GetDirectoryName(p)!).Distinct()) Directory.CreateDirectory(folder);
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 6 }, p => { if (!File.Exists(p)) File.WriteAllText(p, "x"); });
        return paths;
    }

    private static string[] Existing(int count) => Make(count, i => $@"files\{i / 250:00}\document {i:00000}{Extensions[i % Extensions.Length]}");
    private static string[] SameName(int count) => Make(count, i => $@"same\{i / 100:00}\{i:00000}\report.docx");
    private static string[] Missing(int count) => Enumerable.Range(0, count).Select(i => Path.Combine(_folder, $@"files\{i / 250:00}\gone {i:00000}.docx")).ToArray();
    private static string[] Folders(int count) => Enumerable.Range(0, count).Select(i => Directory.CreateDirectory(Path.Combine(_folder, $@"folders\{i:0000}")).FullName).ToArray();

    // ---------- Scenarios ----------

    private static async Task List(string[] paths, int repeats, string? label)
    {
        // Interleaved, as a real list would be, but the same on every run.
        paths = [.. paths.Select((p, i) => (p, Order: i * 7919L % paths.Length)).OrderBy(x => x.Order).Select(x => x.p)];
        var values = new Dictionary<string, List<double>>();
        for (var run = 0; run < repeats; run++)
        {
            var h = new Harness(new Settings());
            await Harness.Idle();
            void Note(string name, double value) { if (!values.TryGetValue(name, out var list)) values[name] = list = []; list.Add(value); }
            async Task Step(string name, Func<Task> start, bool untilChecked)
            {
                var (total, pause) = await Timed(async () =>
                {
                    await start();
                    while (untilChecked && (h.Model.IsChecking || h.Model.Items.Count == 0)) await Task.Delay(5);
                });
                if (untilChecked) Note(name + " total", total);
                Note(name + " pause", pause);
            }
            Clipboard.SetText(string.Join("\r\n", paths));
            await Step("paste", () => h.Press(Key.V, ModifierKeys.Control), true);
            if (h.Model.Items.Count != paths.Length) throw new InvalidOperationException($"{h.Model.Items.Count} of {paths.Length} were added.");
            await Step("recheck", () => { h.Model.RecheckAll.Execute(null); return Task.CompletedTask; }, true);
            await Step("scroll", async () =>
            {
                var list = (ListView)h.Window.FindName("Results");
                for (var i = 0; i < 20; i++) { list.ScrollIntoView(h.Model.Items[i * (paths.Length - 1) / 19]); await Harness.Idle(); }
            }, false);
            await Step("search", async () => { h.Model.SearchText = "document"; await Task.Delay(200); }, false);
            h.Model.SearchText = "";
            await Task.Delay(200);
            var preSortComparer = h.Model.View.CustomSort;
            await Step("sort", () => { h.Model.SortBy(SortColumn.Name); return Task.CompletedTask; }, false);
            await Harness.Until(() => h.Model.View.CustomSort is not null && h.Model.View.CustomSort != preSortComparer, "the ascending sort to apply");
            var ascComparer = h.Model.View.CustomSort;
            var sortClock = Stopwatch.StartNew();
            h.Model.SortBy(SortColumn.Name); // 2nd click: descending
            await Harness.Until(() => h.Model.View.CustomSort is not null && h.Model.View.CustomSort != ascComparer, "the descending sort to apply");
            Note("sort total", sortClock.Elapsed.TotalMilliseconds);
            h.Model.SortBy(SortColumn.Name); // 3rd click: reset sort
            await Harness.Idle();
            Note("clear pause", (await Timed(() => { h.Model.Clear.Execute(null); return Task.CompletedTask; })).Pause);
            if (h.Model.GetType().GetProperty("UndoList")?.GetValue(h.Model) is Command undo) await Step("undo", () => { undo.Execute(null); return Task.CompletedTask; }, true);
            h.Window.Close();
            await Harness.Idle();
        }
        if (label is not null) Console.WriteLine(label + "\n        " + string.Join("  ", values.Select(v => $"{v.Key} {Median(v.Value):0}")));
    }

    private static async Task Network()
    {
        var local = Existing(1000);
        // Reserved, so it can never be a real server. Windows has to find that out for itself.
        var remote = Enumerable.Range(0, 200).Select(i => $@"\\pathly-test.invalid\share{i % 4}\file {i}.txt").ToArray();
        var h = new Harness(new Settings());
        await Harness.Idle();
        Clipboard.SetText(string.Join("\r\n", local.Zip(Enumerable.Range(0, 1000), (p, i) => i % 5 == 0 ? remote[i / 5] + "\r\n" + p : p)));
        double localDone = 0;
        var (total, pause) = await Timed(async () =>
        {
            var clock = Stopwatch.StartNew();
            await h.Press(Key.V, ModifierKeys.Control);
            while (h.Model.IsChecking || h.Model.Items.Count == 0)
            {
                if (localDone == 0 && h.Model.Items.Count > 0 && h.Model.Items.Where(i => i.Entry.Value[0] != '\\').All(i => i.ExistsLocally)) localDone = clock.Elapsed.TotalMilliseconds;
                await Task.Delay(5);
            }
        });
        Console.WriteLine($"1,000 local files + 200 on an unreachable server\n        local files done {localDone:0}  everything {total:0}  longest pause {pause:0}  statuses {string.Join(", ", h.Model.Items.GroupBy(i => i.StatusText).Select(g => $"{g.Key} {g.Count()}"))}");
        h.Window.Close();
    }

    private static async Task Select()
    {
        var h = new Harness(new Settings());
        Clipboard.SetText(string.Join("\r\n", Existing(10000)));
        await h.Press(Key.V, ModifierKeys.Control);
        while (h.Model.IsChecking || h.Model.Items.Count == 0) await Task.Delay(5);
        var list = (Controls.ResultsList)h.Window.FindName("Results");
        var all = await Timed(() => { list.SelectAll(); return Task.CompletedTask; });
        var none = await Timed(() => { list.UnselectAll(); return Task.CompletedTask; });
        var many = await Timed(async () => { for (var i = 0; i < 40; i++) { list.Select(h.Model.Items.Where((_, n) => n % 40 >= i).ToList()); await Harness.Idle(); } });
        var single = await Timed(async () => { for (var i = 0; i < 200; i++) { list.SelectedItem = h.Model.Items[i]; await Harness.Idle(); } });
        Console.WriteLine($"10,000 rows: select all {all.Pause:0}, select none {none.Pause:0}, 40 changes of up to 10,000 selected: {many.Total / 40:0} each, longest pause {many.Pause:0}; 200 single selections: {single.Total / 200:0.0} each, longest {single.Pause:0}");
        h.Window.Close();
    }

    /// <summary>The same work again and again. Only natural garbage collection takes place while measuring.</summary>
    private static async Task Cycles()
    {
        var paths = string.Join("\r\n", [.. Existing(4000), .. Missing(1000)]);
        var h = new Harness(new Settings());
        async Task Settle() { while (h.Model.IsChecking || h.Model.Items.Count == 0) await Task.Delay(5); }
        string Now() { using var me = Process.GetCurrentProcess(); return $"{me.PrivateMemorySize64 >> 20} MB / {me.HandleCount} handles / {me.Threads.Count} threads"; }
        Clipboard.SetText(paths);
        await h.Press(Key.V, ModifierKeys.Control);
        await Settle();
        var undo = h.Model.GetType().GetProperty("UndoList")?.GetValue(h.Model) as Command;
        Console.WriteLine("clear, " + (undo is null ? "" : "undo, clear, ") + "paste, recheck and stop part-way with 5,000 entries\n        start  " + Now());
        for (var i = 1; i <= 40; i++)
        {
            h.Model.Clear.Execute(null);
            await Harness.Idle();
            if (undo is not null) { undo.Execute(null); await Settle(); h.Model.Clear.Execute(null); await Harness.Idle(); }
            await h.Press(Key.V, ModifierKeys.Control);
            await Settle();
            h.Model.RecheckAll.Execute(null);
            await Task.Delay(10);
            h.Model.StopChecking();
            h.Model.RecheckAll.Execute(null);
            await Settle();
            if (i % 10 == 0) Console.WriteLine($"        {i,5}  {Now()}");
        }
        await Task.Delay(500);
        using var process = Process.GetCurrentProcess();
        var before = process.TotalProcessorTime;
        await Task.Delay(5000);
        process.Refresh();
        Console.WriteLine($"        idle   {(process.TotalProcessorTime - before).TotalMilliseconds:0} ms of CPU in 5 s with 5,000 results");
        // Only now, after the last reading: what is really retained, as opposed to garbage not collected yet.
        Console.WriteLine($"        live   {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB managed with results");
        h.Window.Close();
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    private static async Task Memory()
    {
        var paths = string.Join("\r\n", [.. Existing(4000), .. Missing(1000)]);
        var h = new Harness(new Settings());
        async Task Settle() { while (h.Model.IsChecking || h.Model.Items.Count == 0) await Task.Delay(5); }

        string Snap(string label)
        {
            GC.Collect(2, GCCollectionMode.Default, false);
            using var me = Process.GetCurrentProcess();
            me.Refresh();
            var gdi = GetGuiResources(me.Handle, 0);
            var user = GetGuiResources(me.Handle, 1);
            var managed = GC.GetTotalMemory(false) >> 20;
            return $"        {label,-8} priv {me.PrivateMemorySize64 >> 20,4} MB  ws {me.WorkingSet64 >> 20,4} MB  managed {managed,4} MB  handles {me.HandleCount,5}  gdi {gdi,4}  user {user,4}  threads {me.Threads.Count,3}";
        }

        // Idle baseline
        await Harness.Idle();
        Console.WriteLine("200 load/clear cycles with 5,000 entries (4,000 existing + 1,000 missing)");
        Console.WriteLine(Snap("idle"));

        // Load once to get the "with results" baseline
        Clipboard.SetText(paths);
        await h.Press(Key.V, ModifierKeys.Control);
        await Settle();
        Console.WriteLine(Snap("loaded"));

        var undo = h.Model.GetType().GetProperty("UndoList")?.GetValue(h.Model) as Command;
        for (var i = 1; i <= 200; i++)
        {
            h.Model.Clear.Execute(null);
            await Harness.Idle();
            if (undo is not null) { undo.Execute(null); await Settle(); h.Model.Clear.Execute(null); await Harness.Idle(); }
            Clipboard.SetText(paths);
            await h.Press(Key.V, ModifierKeys.Control);
            await Settle();
            h.Model.RecheckAll.Execute(null);
            await Task.Delay(10);
            h.Model.StopChecking();
            h.Model.RecheckAll.Execute(null);
            await Settle();
            if (i % 20 == 0) Console.WriteLine(Snap($"{i}"));
        }

        // Final: force full GC and report managed heap
        await Task.Delay(500);
        Console.WriteLine(Snap("final"));
        Console.WriteLine($"        live   {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB managed after full GC");

        using var process = Process.GetCurrentProcess();
        var before = process.TotalProcessorTime;
        await Task.Delay(5000);
        process.Refresh();
        Console.WriteLine($"        cpu    {(process.TotalProcessorTime - before).TotalMilliseconds:0} ms of CPU in 5 s idle");
        h.Window.Close();
    }

    private static async Task Locate()
    {
        SameName(5000);
        Existing(5000);
        var missing = Enumerable.Range(0, 500).Select(i => Path.Combine(_folder, "nowhere", $"document {i * 8:00000}.txt")).Append(Path.Combine(_folder, "nowhere", "report.docx"));
        var h = new Harness(new Settings());
        Clipboard.SetText(string.Join("\r\n", missing));
        await h.Press(Key.V, ModifierKeys.Control);
        while (h.Model.IsChecking || h.Model.Items.Count == 0) await Task.Delay(5);
        h.Model.PickFolders = _ => [_folder];
        var (total, pause) = await Timed(async () =>
        {
            h.Model.LocateAllMissing.Execute(null);
            await h.DialogOpen();
            var dialog = (LocateDialog)h.Model.Dialog!;
            while (!dialog.IsIdle || !dialog.HasRows) await Task.Delay(5);
        });
        var open = (LocateDialog)h.Model.Dialog!;
        Console.WriteLine($"501 missing names among 10,000 files: {total:0} total, longest pause {pause:0}, {open.Rows.OfType<LocateCandidate>().Count():N0} matches listed\n        {open.Status}");
        open.Dismiss();
        await Harness.Idle();
        // Stopping: a large tree that is only read.
        var threads = Threads();
        h.Model.PickFolders = _ => [Environment.GetFolderPath(Environment.SpecialFolder.Windows)];
        var stops = new List<double>();
        for (var i = 0; i < 15; i++)
        {
            h.Model.LocateAllMissing.Execute(null);
            await h.DialogOpen();
            var dialog = (LocateDialog)h.Model.Dialog!;
            await Task.Delay(80);
            var clock = Stopwatch.StartNew();
            dialog.Stop.Execute(null);
            while (!dialog.IsIdle) await Task.Delay(1);
            stops.Add(clock.Elapsed.TotalMilliseconds);
            dialog.Dismiss();
            await Harness.Idle();
        }
        Console.WriteLine($"stopping a search 15 times: median {Median(stops):0}, slowest {stops.Max():0}; threads {threads} before, {Threads()} after");
        h.Window.Close();

        static int Threads() { using var me = Process.GetCurrentProcess(); return me.Threads.Count; }
    }

    /// <summary>What happens before a transfer or a deletion starts: nothing is copied, moved or deleted here.</summary>
    private static void Plan()
    {
        var files = Existing(20000);
        var many = files[..5000];
        var target = Directory.CreateDirectory(Path.Combine(_folder, "target")).FullName;
        foreach (var f in many.Take(1000)) File.WriteAllText(Path.Combine(target, Path.GetFileName(f)), "old");
        void Measure(string what, Func<object?> work)
        {
            var times = new List<double>();
            for (var i = 0; i < 5; i++) { var clock = Stopwatch.StartNew(); work(); times.Add(clock.Elapsed.TotalMilliseconds); }
            Console.WriteLine($"{what,-62} median {Median(times),5:0}  slowest {times.Max(),5:0}");
        }
        var tree = Path.Combine(_folder, "files");
        Measure("copy one folder with 20,000 files", () => Core.Operations.TransferPlanner.PlanFiles(Core.Operations.TransferKind.Copy, [tree], target));
        Measure("move one folder with 20,000 files, same drive", () => Core.Operations.TransferPlanner.PlanFiles(Core.Operations.TransferKind.Move, [tree], target));
        Measure("copy 5,000 single files, 1,000 with a conflict", () => Core.Operations.TransferPlanner.PlanFiles(Core.Operations.TransferKind.Copy, many, target));
        Measure("check one folder with 20,000 files before deleting it", () => Core.Operations.RecycleBinPolicy.WhyNotRecyclable(tree));
        Measure("check 200 single files before deleting them", () => many.Take(200).Count(f => Core.Operations.RecycleBinPolicy.WhyNotRecyclable(f) is null));
    }

    // ---------- Measuring ----------

    private static async Task<(double Total, double Pause)> Timed(Func<Task> work)
    {
        await Harness.Idle();
        using var probe = new PauseProbe();
        var clock = Stopwatch.StartNew();
        await work();
        await Harness.Idle();
        return (clock.Elapsed.TotalMilliseconds, probe.Longest);
    }

    private static double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);

    /// <summary>Asks the UI thread for attention all the time and remembers the longest wait: what a user would feel as a freeze.</summary>
    private sealed class PauseProbe : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        public double Longest { get; private set; }

        public PauseProbe()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    var clock = Stopwatch.StartNew();
                    await dispatcher.InvokeAsync(() => { Longest = Math.Max(Longest, clock.Elapsed.TotalMilliseconds); }, DispatcherPriority.Input);
                    await Task.Delay(1);
                }
            });
        }

        public void Dispose() => _stop.Cancel();
    }

}
