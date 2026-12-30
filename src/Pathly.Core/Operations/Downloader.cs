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
        // Written under a temporary name so an interrupted download can never look complete. Only a file this call created is ever removed.
        var ownsPartial = false;
        var partial = Path.Combine(folder, $".{Guid.NewGuid():N}.pathly-partial");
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
            if (plan.WhyNotInto(folder) is { } moved) return Fail(moved);
            var expected = response.Content.Headers.ContentLength;
            var framed = expected is not null || response.Headers.TransferEncodingChunked == true || response.Version.Major >= 2;
            long received = 0;

            await using (var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                ownsPartial = true;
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
            if (!MarkAsDownloaded(partial)) notes.Add("This drive can’t store the “downloaded from the internet” mark.");
            ct.ThrowIfCancellationRequested(); // last chance: nothing is published after a cancel
            if (plan.WhyNotInto(folder) is { } movedSince) return Fail(movedSince);
            var target = Publish(partial, folder, item, notes);
            return new ItemOutcome(item.Source.Path, OutcomeState.Succeeded, notes.Count == 0 ? null : string.Join(" ", notes), target);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(item.Source.Path, OutcomeState.Cancelled, "Cancelled."); }
        catch (OperationCanceledException) { return Fail("The server stopped sending data."); }
        catch (HttpRequestException e) { return Fail(PathlyHttp.Describe(e).Detail); }
        catch (HttpIOException) { return Fail("The connection was lost before the download finished."); }
        catch (UnauthorizedAccessException) { return Fail("You don’t have permission to write to this folder, or the file is protected."); }
        catch (IOException e) { return Fail(ShellErrors.Describe(e.HResult)); }
        finally
        {
            try { if (ownsPartial) File.Delete(partial); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Publish(string partial, string folder, PlannedTransfer item, List<string> notes)
    {
        var target = Path.Combine(folder, item.TargetName);
        if (item.Replace && ShellFileOperations.WhyNotReplace(item) is not null) notes.Add("The existing file changed after you were asked, so both were kept.");
        else if (item.Replace)
        {
            File.Move(partial, target, overwrite: true);
            return target;
        }
        while (true)
        {
            try
            {
                File.Move(partial, target, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(partial) && Path.Exists(target))
            {
                // The name was taken while downloading: keep both.
                target = Path.Combine(folder, new NameAllocator(folder).Take(item.TargetName, false));
            }
        }
    }

    /// <summary>Tags the file as coming from the internet so SmartScreen and Office protections apply. The URL is not stored.</summary>
    private static bool MarkAsDownloaded(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return false; } // FAT and some shares have no streams
    }
}
