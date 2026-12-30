using System.Collections.Concurrent;
using Pathly.Core.Input;

namespace Pathly.Core.Checking;

public sealed record CheckerOptions
{
    public TimeSpan SlowPathTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// Checks batches with bounded concurrency. Fixed drives, slow locations (grouped by server or drive) and web
/// servers run in separate lanes, so an unreachable server can't hold up anything else.
/// </summary>
public sealed class AvailabilityChecker(HttpClient http, CheckerOptions? options = null)
{
    private const int LocalConcurrency = 8;
    private const int SlowThreads = 16, SlowPerHost = 2;
    private const int HttpRequests = 24, HttpPerHost = 6;

    private readonly CheckerOptions _options = options ?? new();
    private readonly BlockingIoRunner _slowIo = new(SlowThreads);
    private readonly SemaphoreSlim _httpSlots = new(HttpRequests, HttpRequests);
    private readonly HttpProbe _httpProbe = new(http);

    /// <param name="onResult">Called from background threads, once per entry index unless cancelled.</param>
    public Task CheckAsync(IReadOnlyList<PathEntry> entries, Action<int, CheckResult> onResult, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var local = new List<int>();
            var slow = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            var web = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            var fixedDrives = new Dictionary<char, bool>();

            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                switch (e.Kind)
                {
                    case EntryKind.Invalid: onResult(i, new CheckResult(Availability.InvalidPath, e.Problem)); break;
                    case EntryKind.Url: Add(web, e.Url!.Authority, i); break;
                    case EntryKind.NetworkPath: Add(slow, @"\\" + ServerOf(e.Value), i); break;
                    default:
                        var letter = char.ToUpperInvariant(e.Value[0]);
                        if (!fixedDrives.TryGetValue(letter, out var isFixed))
                            fixedDrives[letter] = isFixed = FileSystemProbe.GetDriveType(e.Value) is DriveType.Fixed or DriveType.Ram or DriveType.NoRootDirectory;
                        if (isFixed) local.Add(i); else Add(slow, letter + ":", i);
                        break;
                }
            }

            var lanes = new List<Task> { Task.Run(() => CheckLocal(local, entries, onResult, ct), ct) };
            lanes.AddRange(slow.Values.Select(lane => RunLaneAsync(lane, SlowPerHost, (i, state) => CheckSlowAsync(entries[i].Value, state, ct), onResult, ct)));
            lanes.AddRange(web.Values.Select(lane => RunLaneAsync(lane, HttpPerHost, (i, state) => CheckHttpAsync(entries[i].Url!, state, ct), onResult, ct)));
            await Task.WhenAll(lanes).ConfigureAwait(false);
        }, ct);

    private static void CheckLocal(List<int> lane, IReadOnlyList<PathEntry> entries, Action<int, CheckResult> onResult, CancellationToken ct) =>
        Parallel.ForEach(lane, new ParallelOptions { MaxDegreeOfParallelism = LocalConcurrency, CancellationToken = ct },
            i => onResult(i, Guard(() => FileSystemProbe.Probe(entries[i].Value))));

    private static Task RunLaneAsync(List<int> lane, int concurrency, Func<int, LaneState, Task<CheckResult>> check,
        Action<int, CheckResult> onResult, CancellationToken ct)
    {
        var state = new LaneState();
        return Parallel.ForEachAsync(lane, new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct },
            async (i, _) => onResult(i, await check(i, state).ConfigureAwait(false)));
    }

    private async Task<CheckResult> CheckSlowAsync(string path, LaneState lane, CancellationToken ct)
    {
        var share = path.StartsWith(@"\\", StringComparison.Ordinal) ? Path.GetPathRoot(path) ?? path : path[..2];
        if (lane.KnownFailure(share) is { } known) return known;
        CheckResult result;
        try
        {
            result = await _slowIo.RunAsync(() => FileSystemProbe.Probe(path), _options.SlowPathTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { result = new CheckResult(Availability.TimedOut, "The location took too long to respond."); }
        catch (Exception e) when (e is not OperationCanceledException) { result = new CheckResult(Availability.Error, e.Message); }

        // The whole share is unreachable, so don't make every other entry on it wait for the same answer.
        if (result.Status is Availability.NetworkUnavailable or Availability.DriveUnavailable) lane.FailScope(share, result);
        else if (result.Status == Availability.TimedOut) lane.FailHost(result);
        return result;
    }

    private async Task<CheckResult> CheckHttpAsync(Uri url, LaneState lane, CancellationToken ct)
    {
        await _httpSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (lane.KnownFailure(url.Scheme) is { } known) return known;
            var result = await _httpProbe.ProbeAsync(url, _options.HttpTimeout, ct).ConfigureAwait(false);
            if (result.Status == Availability.NetworkUnavailable) lane.FailScope(url.Scheme, result);
            else if (result.Status == Availability.TimedOut) lane.CountTimeout(result);
            else lane.ResetTimeouts();
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return new CheckResult(Availability.Error, "The check failed unexpectedly."); }
        finally { _httpSlots.Release(); }
    }

    private static CheckResult Guard(Func<CheckResult> probe)
    {
        try { return probe(); }
        catch (Exception e) { return new CheckResult(Availability.Error, e.Message); }
    }

    private static string ServerOf(string unc) => unc[2..].Split('\\', 2)[0];

    private static void Add(Dictionary<string, List<int>> lanes, string key, int index)
    {
        if (!lanes.TryGetValue(key, out var lane)) lanes[key] = lane = [];
        lane.Add(index);
    }

    /// <summary>What one batch has learned about one server, so repeated failures are answered immediately.</summary>
    private sealed class LaneState
    {
        private const int TimeoutsBeforeGivingUp = 3;
        private readonly ConcurrentDictionary<string, CheckResult> _failed = new(StringComparer.OrdinalIgnoreCase);
        private volatile CheckResult? _hostFailure;
        private int _timeouts;

        public CheckResult? KnownFailure(string scope) => _hostFailure ?? _failed.GetValueOrDefault(scope);
        public void FailScope(string scope, CheckResult result) => _failed[scope] = result;
        public void FailHost(CheckResult result) => _hostFailure = result;
        public void ResetTimeouts() => Volatile.Write(ref _timeouts, 0);
        public void CountTimeout(CheckResult result)
        {
            if (Interlocked.Increment(ref _timeouts) >= TimeoutsBeforeGivingUp) _hostFailure = result;
        }
    }
}
