using Pathly.UiTests;

// flow [name]     end-to-end checks on a private window station with its own clipboard
// perf [memory]   measurements, also off-screen
// shots <folder>  screenshots of sample data on the visible desktop; never uses the clipboard
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var mode = args.FirstOrDefault() ?? "flow";
        if (mode is "flow" or "perf" && !args.Contains("--inside"))
            return PrivateDesktop.RunSelf(string.Join(' ', args.DefaultIfEmpty("flow").Select(a => $"\"{a}\"")) + " --inside", TimeSpan.FromMinutes(4));
        var option = args.Skip(1).FirstOrDefault(a => a != "--inside");
        return mode switch
        {
            "flow" => Harness.Host(() => Flow.RunAsync(option)),
            "perf" => Harness.Host(() => Perf.RunAsync(option is null ? [1000, 5000, 10000] : option == "memory" ? [] : [int.Parse(option)])),
            "shots" when option is not null => Harness.Host(() => Shots.RunAsync(option)),
            _ => 2,
        };
    }
}
