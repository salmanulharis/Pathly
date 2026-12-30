using Pathly.UiTests;

// flow [name]     end-to-end checks on a private window station with its own clipboard
// perf <scenario>  measurements, also off-screen; see Perf.cs for the scenarios
// shots <folder>  screenshots of sample data on the visible desktop; never uses the clipboard
// site <folder>   the pictures used on the website and in the README, at 175 % scale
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
            "perf" => Harness.Host(() => Perf.RunAsync(option ?? "existing")),
            "shots" when option is not null => Harness.Host(() => Shots.RunAsync(option)),
            "site" when option is not null => Harness.Host(() => Shots.SiteAsync(option)),
            _ => 2,
        };
    }
}
