using System.Collections.Concurrent;
using System.Net;
using Pathly.Core.Checking;
using Pathly.Core.Input;

namespace Pathly.Tests;

/// <summary>A disposable folder under %TEMP%. Every destructive test works only inside one of these.</summary>
public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PathlyTests", Guid.NewGuid().ToString("N"))).FullName;

    public string At(params string[] parts) => Path.Combine([Root, .. parts]);

    public string File(string relative, string content = "test")
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public string Folder(string relative) => Directory.CreateDirectory(At(relative)).FullName;

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Takes this test's own files back out of the Recycle Bin. Each one is identified by the exact location Windows reported
/// when it was recycled, and restored by the Shell to the disposable folder it came from. Nothing else is touched,
/// and anything not positively identified is left where it is.
/// </summary>
internal static class RecycledFixtures
{
    public static void TakeBack(IEnumerable<Pathly.Core.Operations.ItemOutcome> outcomes)
    {
        var own = outcomes.Where(o => o.State == Pathly.Core.Operations.OutcomeState.Succeeded && o.ResultPath is not null)
            .ToDictionary(o => o.ResultPath!, o => o.Source, StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(Path.GetTempPath(), "PathlyTests") + "\\";
        if (own.Count == 0 || own.Values.Any(source => !source.StartsWith(root, StringComparison.OrdinalIgnoreCase))) return;
        lock (Gate) // one Shell object at a time: tests run in parallel
        {
            Exception? problem = null;
            var thread = new Thread(() =>
            {
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                    foreach (dynamic item in shell.NameSpace(10).Items())
                        if (own.ContainsKey((string)item.Path)) item.InvokeVerb("undelete");
                }
                catch (Exception e) { problem = e; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(problem);
        }
        // Proves the Shell gave them back, so nothing of this test is left in the user's Recycle Bin.
        Assert.All(own.Values, source => Assert.True(Path.Exists(source), "Not restored from the Recycle Bin: " + source));
    }

    private static readonly Lock Gate = new();
}

/// <summary>A controlled HTTP endpoint on localhost.</summary>
public sealed class TestServer : IDisposable
{
    private HttpListener _listener = null!;
    public string Base { get; }
    public ConcurrentBag<(string Method, string Path, string? Authorization, string? Range)> Requests { get; } = [];
    public ConcurrentDictionary<string, long> BytesSent { get; } = new();
    private readonly TaskCompletionSource _delayedAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _delayedMayAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once /delayed.txt was asked for. Its answer is held back until <see cref="AnswerDelayed"/>, so nothing has been written yet.</summary>
    public Task DelayedAsked => _delayedAsked.Task.WaitAsync(TimeSpan.FromSeconds(20));
    public void AnswerDelayed() => _delayedMayAnswer.SetResult();

    public TestServer()
    {
        for (var attempt = 0; ; attempt++)
        {
            var port = Random.Shared.Next(20000, 60000);
            Base = $"http://localhost:{port}";
            _listener = new HttpListener(); // one that failed to start can't be reused
            _listener.Prefixes.Add(Base + "/");
            try { _listener.Start(); break; } catch (HttpListenerException) when (attempt < 20) { }
        }
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => HandleAsync(context));
            }
        });
    }

    public Uri Url(string path) => new(Base + path);

    private async Task HandleAsync(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        var head = c.Request.HttpMethod == "HEAD";
        Requests.Add((c.Request.HttpMethod, path, c.Request.Headers["Authorization"], c.Request.Headers["Range"]));
        try
        {
            switch (path)
            {
                case "/ok.txt":
                    c.Response.AddHeader("Last-Modified", "Wed, 01 Jan 2025 10:00:00 GMT");
                    await Send(c, "hello pathly"u8.ToArray(), head); break;
                case "/no-head.bin" when head: c.Response.StatusCode = 405; break;
                case "/head-404.bin" when head: c.Response.StatusCode = 404; break;
                case "/head-404.bin": await Send(c, new byte[500], false); break;
                case "/no-head.bin":
                    if (c.Request.Headers["Range"] is not null)
                    {
                        c.Response.StatusCode = 206;
                        c.Response.AddHeader("Content-Range", "bytes 0-0/5000000");
                        await Send(c, new byte[1], false);
                    }
                    else await Send(c, new byte[5_000_000], false);
                    break;
                case "/ignores-range.bin" when head: c.Response.StatusCode = 501; break;
                case "/ignores-range.bin": await Send(c, new byte[200_000_000], false); break;
                case "/redirect": c.Response.Redirect("/ok.txt"); break;
                case "/loop": c.Response.Redirect("/loop"); break;
                case "/auth":
                    c.Response.StatusCode = 401;
                    c.Response.AddHeader("WWW-Authenticate", "Negotiate"); break;
                case "/forbidden": c.Response.StatusCode = 403; break;
                case "/broken": c.Response.StatusCode = 503; break;
                case "/slow": await Task.Delay(8000); break;
                case "/named":
                    c.Response.AddHeader("Content-Disposition", "attachment; filename=\"..\\\\..\\\\evil?.txt\"");
                    await Send(c, "named"u8.ToArray(), head); break;
                case "/trickle.bin":
                    c.Response.ContentLength64 = 50_000_000;
                    if (head) break;
                    for (var i = 0; i < 500; i++) { await c.Response.OutputStream.WriteAsync(new byte[100_000]); await Task.Delay(20); }
                    break;
                case "/partial": c.Response.StatusCode = 206; await Send(c, new byte[10], head); break;
                case "/accepted": c.Response.StatusCode = 202; await Send(c, new byte[10], head); break;
                case "/delayed.txt":
                    _delayedAsked.TrySetResult();
                    await _delayedMayAnswer.Task;
                    await Send(c, "delayed"u8.ToArray(), head); break;
                case "/truncated.bin":
                    c.Response.ContentLength64 = 1000;
                    if (head) break;
                    await c.Response.OutputStream.WriteAsync(new byte[100]);
                    await c.Response.OutputStream.FlushAsync();
                    c.Response.Abort(); return;
                default: c.Response.StatusCode = 404; break;
            }
            c.Response.Close();
        }
        catch { try { c.Response.Abort(); } catch { } }
    }

    private async Task Send(HttpListenerContext c, byte[] body, bool head)
    {
        c.Response.ContentLength64 = body.Length;
        if (head) return;
        for (var i = 0; i < body.Length; i += 65536)
        {
            var n = Math.Min(65536, body.Length - i);
            await c.Response.OutputStream.WriteAsync(body.AsMemory(i, n));
            BytesSent.AddOrUpdate(c.Request.Url!.AbsolutePath, n, (_, x) => x + n);
        }
    }

    public void Dispose() => _listener.Close();
}

internal static class Run
{
    public static readonly HttpClient Http = PathlyHttp.CreateClient();

    public static async Task<CheckResult[]> Check(IEnumerable<string> lines, CheckerOptions? options = null, CancellationToken ct = default)
    {
        var entries = lines.Select(l => InputParser.ParseEntry(l)).ToList();
        var results = new CheckResult[entries.Count];
        await new AvailabilityChecker(Http, options).CheckAsync(entries, (i, r) => results[i] = r, ct);
        return results;
    }

    public static async Task<Availability> Check(string line, CheckerOptions? options = null) => (await Check([line], options))[0].Status;
}
