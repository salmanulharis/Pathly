using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Pathly.Core.Checking;
using Xunit.Abstractions;

namespace Pathly.Tests;

public class CheckingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Mixed_batch_gets_distinct_statuses_and_metadata()
    {
        using var t = new TempFolder();
        var file = t.File("ünï 文件.txt", "12345");
        var freeDrive = "ZYXWVUTSRQ".First(c => FileSystemProbe.GetDriveType(c + ":") == DriveType.NoRootDirectory);
        var r = await Run.Check([file, t.At("nope.txt"), t.At("no", "dir", "x"), t.Folder("dir"), "bad", freeDrive + @":\x.txt", Path.Combine(file, "child")]);
        Assert.Equal([Availability.Found, Availability.Missing, Availability.Missing, Availability.Folder, Availability.InvalidPath, Availability.DriveUnavailable, Availability.Missing],
            r.Select(x => x.Status));
        Assert.Equal(5, r[0].Size);
        Assert.NotNull(r[0].Modified);
        Assert.Null(r[3].Size);
    }

    [Fact]
    public async Task Denied_folder_content_is_access_denied_not_missing()
    {
        using var t = new TempFolder();
        var file = t.File(@"locked\secret.txt");
        var info = new DirectoryInfo(t.At("locked"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(rule);
        info.SetAccessControl(acl);
        try { Assert.Equal(Availability.AccessDenied, await Run.Check(file)); }
        finally { acl.RemoveAccessRule(rule); info.SetAccessControl(acl); }
    }

    [Fact]
    public async Task Exclusively_locked_and_very_long_paths_are_found()
    {
        using var t = new TempFolder();
        var file = t.File("locked.txt");
        var deep = Path.Combine([t.Root, .. Enumerable.Repeat(new string('d', 60), 6)]);
        Directory.CreateDirectory(@"\\?\" + deep);
        File.WriteAllText(@"\\?\" + deep + @"\f.txt", "x");
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(Availability.Found, await Run.Check(file));
        Assert.Equal(Availability.Found, await Run.Check(deep + @"\f.txt"));
        Directory.Delete(@"\\?\" + t.At(new string('d', 60)), true);
    }

    [Theory]
    [InlineData(5, Availability.AccessDenied)]
    [InlineData(21, Availability.DriveUnavailable)]
    [InlineData(53, Availability.NetworkUnavailable)]
    [InlineData(67, Availability.NetworkUnavailable)]
    [InlineData(1326, Availability.AuthenticationRequired)]
    [InlineData(121, Availability.TimedOut)]
    [InlineData(123, Availability.InvalidPath)]
    [InlineData(1392, Availability.Error)]
    public void Windows_errors_map_to_statuses(int error, Availability expected) =>
        Assert.Equal(expected, FileSystemProbe.FromError(@"C:\x", error).Status);

    [Fact]
    public async Task Hung_calls_never_exceed_the_thread_limit()
    {
        var runner = new BlockingIoRunner(3);
        int running = 0, peak = 0;
        var calls = Enumerable.Range(0, 12).Select(_ => runner.RunAsync(() =>
        {
            var n = Interlocked.Increment(ref running);
            lock (runner) peak = Math.Max(peak, n);
            Thread.Sleep(300);
            Interlocked.Decrement(ref running);
            return 0;
        }, TimeSpan.FromMilliseconds(100), default)).ToList();
        foreach (var c in calls) await Assert.ThrowsAsync<TimeoutException>(() => c);
        Assert.InRange(peak, 1, 3);
    }

    [Fact]
    public async Task Http_statuses_are_accurate()
    {
        using var s = new TestServer();
        async Task<CheckResult> Probe(string path) => (await Run.Check([s.Base + path], new CheckerOptions { HttpTimeout = TimeSpan.FromSeconds(3) }))[0];

        var ok = await Probe("/ok.txt?token=secret");
        Assert.Equal((Availability.Online, 12L, "ok.txt"), (ok.Status, ok.Size, ok.RemoteName));
        Assert.NotNull(ok.Modified);
        Assert.Equal(Availability.Online, (await Probe("/redirect")).Status);
        Assert.Equal(Availability.Error, (await Probe("/loop")).Status);
        Assert.Equal(Availability.Missing, (await Probe("/none")).Status);
        Assert.Equal(Availability.AuthenticationRequired, (await Probe("/auth")).Status);
        Assert.Equal(Availability.AccessDenied, (await Probe("/forbidden")).Status);
        Assert.Equal(Availability.Error, (await Probe("/broken?token=secret")).Status);
        Assert.DoesNotContain("secret", (await Probe("/broken?token=secret")).Detail);
        Assert.Equal(Availability.TimedOut, (await Probe("/slow")).Status);
        Assert.Equal(Availability.NetworkUnavailable, await Run.Check("http://localhost:9/x"));
        Assert.Equal(Availability.NetworkUnavailable, await Run.Check("http://pathly-test.invalid/x"));
        Assert.All(s.Requests, r => Assert.Null(r.Authorization)); // even after a Negotiate challenge
    }

    [Fact]
    public async Task Servers_without_head_support_are_checked_without_downloading()
    {
        using var s = new TestServer();
        var r = await Run.Check([s.Base + "/no-head.bin", s.Base + "/head-404.bin", s.Base + "/ignores-range.bin"]);
        Assert.All(r, x => Assert.Equal(Availability.Online, x.Status));
        Assert.Equal(5_000_000, r[0].Size);
        await Task.Delay(300);
        Assert.InRange(s.BytesSent.GetValueOrDefault("/ignores-range.bin"), 0, 20_000_000); // of 200 MB; the rest is socket buffering
    }

    [Fact]
    public async Task Untrusted_certificates_are_rejected()
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
                try { await new SslStream((await listener.AcceptTcpClientAsync()).GetStream()).AuthenticateAsServerAsync(certificate); }
                catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException) { }
        });
        var r = (await Run.Check([$"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/x"]))[0];
        listener.Stop();
        Assert.Equal(Availability.Error, r.Status);
        Assert.Contains("certificate", r.Detail);
    }

    [Fact]
    public async Task Large_batch_is_fast()
    {
        using var t = new TempFolder();
        var lines = Enumerable.Range(0, 5000).Select(i => i % 2 == 0 ? t.File($"f{i}.txt") : t.At($"missing{i}.txt")).ToList();
        var clock = Stopwatch.StartNew();
        var parsed = Core.Input.InputParser.Parse(string.Join("\r\n", lines));
        var parse = clock.Elapsed.TotalMilliseconds;
        var r = await Run.Check(lines);
        output.WriteLine($"MEASURE 5,000 local paths: parse {parse:F0} ms, check {clock.Elapsed.TotalMilliseconds - parse:F0} ms");
        Assert.Equal(5000, parsed.Entries.Count);
        Assert.Equal(2500, r.Count(x => x.Status == Availability.Found));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 5000);
    }
}

/// <summary>Real unreachable servers. Separate classes run in parallel with the rest of the suite.</summary>
public class UnreachableServerTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Unreachable_servers_do_not_delay_local_results()
    {
        using var t = new TempFolder();
        var local = Enumerable.Range(0, 200).Select(i => t.File($"f{i}.txt")).ToList();
        // 192.0.2.0/24 and 198.51.100.0/24 are reserved for documentation and never answer.
        var remote = Enumerable.Range(0, 100).Select(i => $@"\\192.0.2.{i % 4 + 1}\share\f{i}.txt").ToList();
        var entries = remote.Concat(local).Select(line => Core.Input.InputParser.ParseEntry(line)).ToList();
        var results = new CheckResult?[entries.Count];
        var clock = Stopwatch.StartNew();
        long localDone = 0;
        var left = local.Count;
        await new AvailabilityChecker(Run.Http, new CheckerOptions { SlowPathTimeout = TimeSpan.FromSeconds(3) }).CheckAsync(entries, (i, r) =>
        {
            results[i] = r;
            if (i >= remote.Count && Interlocked.Decrement(ref left) == 0) localDone = clock.ElapsedMilliseconds;
        }, default);
        output.WriteLine($"MEASURE local results with 4 dead servers in batch: {localDone} ms; whole batch: {clock.ElapsedMilliseconds} ms");
        Assert.InRange(localDone, 0, 1000);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 15_000);
        Assert.All(results.Take(remote.Count), r => Assert.True(r!.Status is Availability.NetworkUnavailable or Availability.TimedOut, r.ToString()));
    }
}

public class CancellationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Cancelling_stops_a_batch()
    {
        using var cts = new CancellationTokenSource(500);
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run.Check(Enumerable.Range(0, 50).Select(i => $@"\\198.51.100.{i + 1}\s\f"), ct: cts.Token));
        output.WriteLine($"MEASURE cancel requested at 500 ms, batch ended at {clock.ElapsedMilliseconds} ms");
        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
    }
}
