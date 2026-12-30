using System.Diagnostics;

namespace Pathly.Tests;

public class ReleaseGateTests
{
    /// <summary>The scripts that decide whether a version may be published, against a made-up repository and draft.</summary>
    [Fact]
    public async Task Only_the_tested_and_currently_approved_files_can_be_published()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Pathly.slnx"))) folder = folder.Parent;
        var script = Path.Combine(Assert.IsType<DirectoryInfo>(folder).FullName, "tests", "release-gate.ps1");
        // The workflows use PowerShell 7. Where it isn't installed, the one in Windows runs the same scripts.
        var newer = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Any(p => p.Length > 0 && File.Exists(Path.Combine(p, "pwsh.exe")));
        var start = new ProcessStartInfo(newer ? "pwsh" : "powershell") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }) start.ArgumentList.Add(argument);

        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEndAsync();
        var errors = run.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try { await run.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { run.Kill(true); throw; }

        var text = await output;
        Assert.True(run.ExitCode == 0, text + await errors);
        Assert.DoesNotContain("FAIL", text);
        Assert.Contains("0 failed", text);
    }
}
