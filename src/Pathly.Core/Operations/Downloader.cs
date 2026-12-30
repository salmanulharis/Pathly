using System.Net;
using Pathly.Core.Checking;

namespace Pathly.Core.Operations;

public sealed class Downloader(HttpClient client, TimeSpan? stallTimeout = null)
{
    private const int Concurrency = 3;
    private readonly TimeSpan _stall = stallTimeout ?? TimeSpan.FromSeconds(30);

    public async Task<List<ItemOutcome>> DownloadAsync(TransferPlan plan, Action<OperationProgress>? progress, CancellationToken ct)
    {
        var results = new ItemOutcome[plan.Items.Count];
        long received = 0;
        var expected = plan.Items.All(i => i.Source.Size is not null) ? plan.Items.Sum(i => i.Source.Size!.Value) : -1;
        var finished = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, plan.Items.Count), new ParallelOptions { MaxDegreeOfParallelism = Concurrency }, async (i, _) =>
        {
            var item = plan.Items[i];
            void Report(int bytes) =>
                progress?.Invoke(new OperationProgress(Interlocked.Add(ref received, bytes), expected, Volatile.Read(ref finished), plan.Items.Count, item.TargetName));
            results[i] = ct.IsCancellationRequested
                ? new ItemOutcome(item.Source.Path, OutcomeState.Cancelled, "Cancelled.")
                : await DownloadOneAsync(item, plan, Report, ct).ConfigureAwait(false);
            Interlocked.Increment(ref finished);
            Report(0);
        }).ConfigureAwait(false);
        return [.. plan.Settled, .. results];
    }

    private async Task<ItemOutcome> DownloadOneAsync(PlannedTransfer item, TransferPlan plan, Action<int> report, CancellationToken ct)
    {
        var folder = plan.Destination;
        ItemOutcome Fail(string? message) => new(item.Source.Path, OutcomeState.Failed, message);
        // Written under a temporary name so an interrupted download can never look complete.
        TemporaryFile? partial = null;
        try { return await RunAsync().ConfigureAwait(false); }
        finally { partial?.CleanUp(); }

        async Task<ItemOutcome> RunAsync()
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                stall.CancelAfter(_stall);
                using var request = new HttpRequestMessage(HttpMethod.Get, item.Source.Path);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return Fail(PathlyHttp.Describe(response.StatusCode).Detail);
                // The whole file was requested. "Partial content", "accepted" or "no content" is not the whole file.
                if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NonAuthoritativeInformation))
                    return Fail($"The server didn’t send the complete file (HTTP {(int)response.StatusCode}).");
                if (plan.WhyNotInto(folder, replacing: false) is { } moved) return Fail(moved);
                var expected = response.Content.Headers.ContentLength;
                var framed = expected is not null || response.Headers.TransferEncodingChunked == true || response.Version.Major >= 2;
                long received = 0;

                await using (var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
                await using (var file = CreatePartial())
                {
                    var buffer = new byte[128 * 1024];
                    int read;
                    while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
                    {
                        stall.CancelAfter(Timeout.InfiniteTimeSpan); // a slow disk is not a stalled server
                        await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        received += read;
                        report(read);
                        stall.CancelAfter(_stall);
                    }
                }
                if (expected is not null && received != expected) return Fail("The download was incomplete.");
                var notes = new List<string>();
                if (!framed) notes.Add("The server gave no size, so it couldn’t be confirmed that the file is complete.");
                if (!MarkAsDownloaded(partial!)) notes.Add("This drive can’t store the “downloaded from the internet” mark.");
                ct.ThrowIfCancellationRequested(); // last chance: nothing is published after a cancel
                if (plan.WhyNotInto(folder, replacing: false) is { } movedSince) return Fail(movedSince);
                var target = Publish(partial!, plan, item, notes);
                return new ItemOutcome(item.Source.Path, OutcomeState.Succeeded, notes.Count == 0 ? null : string.Join(" ", notes), target);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(item.Source.Path, OutcomeState.Cancelled, "Cancelled."); }
            catch (OperationCanceledException) { return Fail("The server stopped sending data."); }
            catch (HttpRequestException e) { return Fail(PathlyHttp.Describe(e).Detail); }
            catch (HttpIOException) { return Fail("The connection was lost before the download finished."); }
            catch (UnauthorizedAccessException) { return Fail("You don’t have permission to write to this folder, or the file is protected."); }
            catch (DestinationException e) { return Fail(e.Message); }
            catch (IOException e) { return Fail(ShellErrors.Describe(e.HResult)); }
        }

        FileStream CreatePartial()
        {
            partial = TemporaryFile.Create(folder, out var stream);
            return stream;
        }
    }

    private static string Publish(TemporaryFile partial, TransferPlan plan, PlannedTransfer item, List<string> notes)
    {
        var folder = plan.Destination;
        var target = Path.Combine(folder, item.TargetName);
        if (item.Replace)
        {
            if (plan.WhyNotInto(folder, replacing: true) is null && ShellFileOperations.WhyNotReplace(item) is null)
            {
                partial.PublishAs(target, overwrite: true);
                return target;
            }
            notes.Add("It couldn’t be confirmed that the existing file is still the one you agreed to replace, so both were kept.");
        }
        while (true)
        {
            try
            {
                partial.PublishAs(target, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(partial.Path) && Path.Exists(target))
            {
                // The name was taken while downloading: keep both.
                target = Path.Combine(folder, new NameAllocator(folder).Take(item.TargetName, false));
            }
        }
    }

    /// <summary>Tags the file as coming from the internet so SmartScreen and Office protections apply. The URL is not stored.</summary>
    private static bool MarkAsDownloaded(TemporaryFile file)
    {
        file.EnsureInPlace();
        try { File.WriteAllText(file.Path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return false; } // FAT and some shares have no streams
    }
}
