using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>Measures the window with large lists. Uses nothing newer than Phase 01, so both versions can be compared with the same code.</summary>
internal static class Perf
{
    private const int Repeats = 5;

    public static async Task<int> RunAsync(int[] sizes)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PathlyTests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            for (var i = 0; i < 400; i++) File.WriteAllText(Path.Combine(folder, $"existing {i:000}.txt"), "x");
            if (sizes.Length == 0) { await Memory(folder); return 0; } // memory alone, in a fresh process
            await Measure(folder, 1000, 2, report: false); // warm-up: JIT and first use of the network and Shell code
            foreach (var size in sizes) await Measure(folder, size, Repeats, report: true);
        }
        finally { Directory.Delete(folder, true); }
        return 0;
    }

    private static string Lines(string folder, int count, int run) => string.Join("\r\n",
        Enumerable.Range(0, count).Select(i => Path.Combine(folder, i % 5 == 0 ? $"missing {run} {i}.txt" : i < 400 ? $"existing {i:000}.txt" : $@"sub {i % 40}\file {i}.docx")));

    private static async Task Measure(string folder, int count, int repeats, bool report)
    {
        var names = new[] { "paste total", "paste pause", "recheck total", "recheck pause", "select all pause", "search pause", "sort pause", "append one pause" };
        var values = names.ToDictionary(n => n, _ => new List<double>());
        for (var run = 0; run < repeats; run++)
        {
            var h = new Harness(new Settings());
            await Harness.Idle();
            async Task Step(string name, Func<Task> start, bool untilChecked)
            {
                using var probe = new PauseProbe();
                var clock = Stopwatch.StartNew();
                await start();
                while (untilChecked && (h.Model.IsChecking || h.Model.Items.Count == 0)) await Task.Delay(5);
                await Harness.Idle();
                var total = clock.Elapsed.TotalMilliseconds;
                if (untilChecked && values.TryGetValue(name + " total", out var totals)) totals.Add(total);
                values[name + " pause"].Add(probe.Longest);
            }
            Clipboard.SetText(Lines(folder, count, run));
            await Step("paste", () => h.Press(Key.V, ModifierKeys.Control), true);
            await Step("recheck", () => { h.Model.RecheckAll.Execute(null); return Task.CompletedTask; }, true);
            await Step("select all", () => { ((ListView)h.Window.FindName("Results")).SelectAll(); return Task.CompletedTask; }, false);
            await Step("search", async () => { h.Model.SearchText = "existing"; await Task.Delay(200); }, false);
            h.Model.SearchText = "";
            await Task.Delay(200);
            await Step("sort", () => { h.Model.SortBy(SortColumn.Name); return Task.CompletedTask; }, false);
            await Step("append one", () => { h.Model.AddLines([Path.Combine(folder, "one more.txt")]); return Task.CompletedTask; }, true);
            h.Window.Close();
            await Harness.Idle();
        }
        if (report) Console.WriteLine($"{count,6}  " + string.Join("  ", names.Select(n => $"{n} {Median(values[n]):0}")) + $"  (each paste pause: {string.Join(", ", values["paste pause"].Select(v => $"{v:0}"))})");
    }

    private static double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);

    /// <summary>Rechecks the same 5,000 entries again and again. Only natural garbage collection takes place while measuring.</summary>
    private static async Task Memory(string folder)
    {
        var h = new Harness(new Settings());
        h.Model.AddLines([Lines(folder, 5000, 0)]);
        while (h.Model.IsChecking || h.Model.Items.Count == 0) await Task.Delay(10);
        var readings = new List<string>();
        for (var i = 1; i <= 60; i++)
        {
            h.Model.RecheckAll.Execute(null);
            while (h.Model.IsChecking) await Task.Delay(5);
            if (i % 10 != 0) continue;
            using var me = Process.GetCurrentProcess();
            readings.Add($"{me.PrivateMemorySize64 >> 20}");
        }
        Console.WriteLine($"memory  private MB after 10..60 rechecks of 5,000: {string.Join(", ", readings)}");
        await Task.Delay(500);
        using var process = Process.GetCurrentProcess();
        var before = process.TotalProcessorTime;
        await Task.Delay(5000);
        process.Refresh();
        Console.WriteLine($"idle    CPU with 5,000 results: {(process.TotalProcessorTime - before).TotalMilliseconds:0} ms in 5 s");
        // Only now, after the last reading: what is really retained, as opposed to garbage not collected yet.
        Console.WriteLine($"live    managed memory: {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB with results");
        h.Model.Clear.Execute(null);
        await Task.Delay(300);
        Console.WriteLine($"live    managed memory: {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB after clearing");
        h.Window.Close();
    }

    /// <summary>Asks the UI thread for attention all the time and remembers the longest wait: what a user would feel as a freeze.</summary>
    private sealed class PauseProbe : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public double Longest { get; private set; }

        public PauseProbe()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            _loop = Task.Run(async () =>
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
