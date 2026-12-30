using System.Runtime.InteropServices;
using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>Copy, move and recycle through the Windows Shell, so Explorer's semantics (and its Undo) apply.</summary>
public static class ShellFileOperations
{
    private const FileOperationFlags Common =
        FileOperationFlags.NoErrorUi | FileOperationFlags.NoConfirmMkDir | FileOperationFlags.AllowUndo |
        FileOperationFlags.AddUndoRecord | FileOperationFlags.NoConnectedElements;

    public static Task<TransferResult> TransferAsync(TransferPlan plan, Action<OperationProgress>? progress, CancellationToken ct) =>
        StaRunner.RunAsync(() =>
        {
            var steps = new Dictionary<string, ItemOutcome>(StringComparer.OrdinalIgnoreCase);
            // Items without approval to replace run under rename-on-collision: if something appears at the
            // destination after planning, the worst case is an extra copy, never an overwrite.
            RunSteps(plan, plan.Items.Where(i => !i.Replace).ToList(), Common | FileOperationFlags.RenameOnCollision, steps, progress, ct);
            RunSteps(plan, plan.Items.Where(i => i.Replace).ToList(), Common | FileOperationFlags.NoConfirmation, steps, progress, ct);
            return Collect(plan, steps, ct);
        });

    private static void RunSteps(TransferPlan plan, List<PlannedTransfer> queue, FileOperationFlags flags,
        Dictionary<string, ItemOutcome> outcomes, Action<OperationProgress>? progress, CancellationToken ct)
    {
        var bySource = queue.ToDictionary(i => i.Source.Path, StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            if (ct.IsCancellationRequested)
            {
                foreach (var item in queue) outcomes[item.Source.Path] = Cancelled(item.Source.Path);
                return;
            }
            var misplaced = queue.Select(i => i.TargetFolder).Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (Folder: f, Problem: plan.WhyNotInto(f, queue[0].Replace)))
                .Where(f => f.Problem is not null).ToDictionary(f => f.Folder, f => f.Problem, StringComparer.OrdinalIgnoreCase);
            if (misplaced.Count > 0)
            {
                foreach (var item in queue)
                    if (misplaced.TryGetValue(item.TargetFolder, out var problem)) outcomes[item.Source.Path] = new(item.Source.Path, OutcomeState.Failed, problem);
                queue = queue.Where(i => !misplaced.ContainsKey(i.TargetFolder)).ToList();
                continue;
            }
            var done = outcomes.Count;
            var monitor = new Monitor(queue.Select(i => i.Source.Path), ct, p => progress?.Invoke(p with { ItemsDone = done + p.ItemsDone, ItemsTotal = plan.Items.Count }))
            {
                // Looked at again immediately before each replacement, not just when the user was asked.
                Refuse = path => bySource[path] is var item && plan.WhyNotInto(item.TargetFolder, item.Replace) is { } moved ? moved : item.Replace ? WhyNotReplace(item) : null,
            };
            Perform(flags, monitor, (operation, path, source) =>
            {
                var item = bySource[path];
                if (!folders.TryGetValue(item.TargetFolder, out var folder)) folders[item.TargetFolder] = folder = Item(item.TargetFolder);
                var name = item.TargetName == item.Source.Name ? null : item.TargetName;
                if (plan.Kind == TransferKind.Move) operation.MoveItem(source, folder, name, IntPtr.Zero);
                else operation.CopyItem(source, folder, name, IntPtr.Zero);
            });
            queue = Settle(queue, i => i.Source.Path, monitor, item =>
            {
                var outcome = monitor.OutcomeFor(item.Source.Path, item.TargetPath);
                outcomes[item.Source.Path] = outcome.State == OutcomeState.Succeeded && item.Omits is not null ? outcome with { Message = item.Omits, Omitted = true } : outcome;
            });
        }
    }

    /// <summary>A refusal aborts the rest of a batch, so record what was attempted and return what still has to run.</summary>
    private static List<T> Settle<T>(List<T> queue, Func<T, string> path, Monitor monitor, Action<T> record)
    {
        var attempted = monitor.HasRefusals ? queue.Where(i => monitor.WasAttempted(path(i))).ToList() : queue;
        if (attempted.Count == 0) attempted = queue; // never loop without progress
        attempted.ForEach(record);
        if (attempted.Count == queue.Count) return [];
        var settled = attempted.Select(path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return queue.Where(i => !settled.Contains(path(i))).ToList();
    }

    /// <summary>
    /// Null if the existing file is still exactly the one the user agreed to replace. Windows has no "replace only this
    /// file" operation, so a moment remains between this check and the replacement itself.
    /// </summary>
    internal static string? WhyNotReplace(PlannedTransfer item)
    {
        if (FileStamp.Of(item.TargetPath) is { } now) return now == item.Conflict!.Existing ? null : "The existing file changed after you were asked, so it was not replaced.";
        return FileSystemProbe.Probe(item.TargetPath).Status == Availability.Missing ? null // gone: nothing left to protect
            : "The existing file can’t be inspected any more, so it was not replaced.";
    }

    /// <summary>Turns step results into one outcome per selected item, and tidies up folders emptied by a merge.</summary>
    private static TransferResult Collect(TransferPlan plan, Dictionary<string, ItemOutcome> steps, CancellationToken ct)
    {
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var isMove = plan.Kind == TransferKind.Move;
        if (isMove)
        {
            foreach (var step in steps.Values)
                if (step is { State: OutcomeState.Succeeded, ResultPath: not null }) moved[step.Source] = step.ResultPath;
            if (!ct.IsCancellationRequested)
                foreach (var merge in Enumerable.Reverse(plan.Merges))
                {
                    // Not recursive, so a folder that still holds anything stays.
                    try { Directory.Delete(merge.Source); moved[merge.Source] = merge.Target; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
        }

        var outcomes = new List<ItemOutcome>(plan.Settled);
        var mergeRoots = plan.Merges.DistinctBy(m => m.Root, StringComparer.OrdinalIgnoreCase).ToDictionary(m => m.Root, m => m.Target, StringComparer.OrdinalIgnoreCase);
        outcomes.AddRange(plan.Items.Where(i => !mergeRoots.ContainsKey(i.Root)).Select(i => steps[i.Source.Path]));
        var inside = plan.Items.Where(i => mergeRoots.ContainsKey(i.Root)).Select(i => (i.Root, Outcome: steps[i.Source.Path]))
            .Concat(plan.SettledInside).ToLookup(x => x.Root, x => x.Outcome, StringComparer.OrdinalIgnoreCase);
        foreach (var (root, target) in mergeRoots)
        {
            var results = inside[root].ToList();
            int Count(OutcomeState state) => results.Count(r => r.State == state);
            int failed = Count(OutcomeState.Failed), cancelled = Count(OutcomeState.Cancelled), skipped = Count(OutcomeState.Skipped);
            if (failed > 0)
            {
                var first = results.First(r => r.State == OutcomeState.Failed);
                outcomes.Add(new(root, OutcomeState.Failed, $"{failed} of {results.Count} items inside failed. {Path.GetFileName(first.Source)}: {first.Message}", target));
            }
            else if (cancelled > 0 || (ct.IsCancellationRequested && results.Count == 0)) outcomes.Add(new(root, OutcomeState.Cancelled, $"Cancelled part-way: {cancelled} of {results.Count} items inside were not {(isMove ? "moved" : "copied")}."));
            else outcomes.Add(new(root, OutcomeState.Succeeded, MergeNote(results, skipped), target)
            {
                Incomplete = isMove && Directory.Exists(root),
                Omitted = !isMove && results.Any(r => r.Omitted || r.Reason == SkipReason.Link),
            });
        }
        return new TransferResult(outcomes, moved);
    }

    private static string? MergeNote(List<ItemOutcome> inside, int skipped)
    {
        var links = inside.Count(r => r.Reason == SkipReason.Link);
        var notes = new List<string>();
        if (skipped > links) notes.Add($"{skipped - links} file{(skipped - links == 1 ? "" : "s")} inside skipped.");
        if (links > 0) notes.Add(inside.First(r => r.Reason == SkipReason.Link).Message!);
        notes.AddRange(inside.Where(r => r is { State: OutcomeState.Succeeded, Message: not null }).Select(r => $"{Path.GetFileName(r.Source)}: {r.Message}").Take(3));
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    public static Task<List<ItemOutcome>> RecycleAsync(IEnumerable<string> paths, Action<OperationProgress>? progress, CancellationToken ct) =>
        RecycleAsync(paths, progress, RecycleBinPolicy.WhyNotRecyclable, ct);

    /// <param name="policy">Replaced by tests, to prove that the check made while Windows deletes is enough on its own.</param>
    internal static Task<List<ItemOutcome>> RecycleAsync(IEnumerable<string> paths, Action<OperationProgress>? progress, Func<string, CancellationToken, string?> policy, CancellationToken ct) =>
        StaRunner.RunAsync(() =>
        {
            var (top, covered) = PathRelations.RemoveNested(paths);
            var outcomes = new List<ItemOutcome>();
            var queue = new List<string>();
            var identities = new Dictionary<string, ItemIdentity>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in top)
            {
                if (ct.IsCancellationRequested) { outcomes.Add(Cancelled(path)); continue; }
                var probe = FileSystemProbe.Probe(path);
                string? refusal;
                if (probe.Status is not (Availability.Found or Availability.Folder)) refusal = probe.Detail ?? "The item is no longer available.";
                else if (ItemIdentity.Of(path) is not { } identity) refusal = "This can’t be identified reliably, so it was not deleted.";
                else
                {
                    identities[path] = identity;
                    try { refusal = policy(path, ct); }
                    catch (OperationCanceledException) { outcomes.Add(Cancelled(path)); continue; }
                }
                if (refusal is null) queue.Add(path);
                else outcomes.Add(new ItemOutcome(path, OutcomeState.Failed, refusal));
            }

            var total = queue.Count;
            while (queue.Count > 0)
            {
                if (ct.IsCancellationRequested) { outcomes.AddRange(queue.Select(Cancelled)); break; }
                var done = total - queue.Count;
                var monitor = new Monitor(queue, ct, p => progress?.Invoke(p with { ItemsDone = done + p.ItemsDone, ItemsTotal = total }))
                {
                    Refuse = path => WhyNotDelete(path, identities[path], policy, ct),
                };
                Perform(Common | FileOperationFlags.NoConfirmation | FileOperationFlags.RecycleOnDelete | FileOperationFlags.WantNukeWarning, monitor,
                    (operation, _, item) => operation.DeleteItem(item, IntPtr.Zero));

                queue = Settle(queue, p => p, monitor, path => outcomes.Add(monitor.RecycleOutcomeFor(path)));
            }

            var parents = outcomes.ToDictionary(o => o.Source, StringComparer.OrdinalIgnoreCase);
            foreach (var child in covered)
            {
                var folder = Path.GetDirectoryName(child);
                while (!parents.ContainsKey(folder!)) folder = Path.GetDirectoryName(folder);
                var parent = parents[folder!];
                outcomes.Add(parent.State == OutcomeState.Succeeded
                    ? new ItemOutcome(child, OutcomeState.Skipped, "Deleted with its selected parent folder.") { Reason = SkipReason.WithParent }
                    : parent with { Source = child, ResultPath = null });
            }
            return outcomes;
        });

    /// <summary>
    /// Everything is established again right before Windows deletes an item, because Windows doesn't stop something that has
    /// grown too large: it deletes it for good. Folders are measured again too. Nothing on a folder shows that something
    /// deeper inside has changed, so there is no shortcut.
    /// </summary>
    private static string? WhyNotDelete(string path, ItemIdentity then, Func<string, CancellationToken, string?> policy, CancellationToken ct)
    {
        var probe = FileSystemProbe.Probe(path);
        if (probe.Status == Availability.Missing) return "This was moved or deleted by something else in the meantime.";
        if (probe.Status is not (Availability.Found or Availability.Folder) || ItemIdentity.Of(path) is not { } now)
            return $"This can’t be inspected any more, so it was not deleted. {probe.Detail}".TrimEnd();
        return now != then ? "This was replaced or changed into something else after it was checked, so it was not deleted." : policy(path, ct);
    }

    private static ItemOutcome Cancelled(string path) => new(path, OutcomeState.Cancelled, "Cancelled.");

    private static void Perform(FileOperationFlags flags, Monitor monitor, Action<IFileOperation, string, IShellItem> queue)
    {
        var operation = (IFileOperation)new FileOperationCoClass();
        try
        {
            operation.SetOperationFlags(flags);
            operation.SetProgressDialog(monitor);
            operation.Advise(monitor, out var cookie);
            var queued = 0;
            foreach (var path in monitor.Paths)
            {
                try
                {
                    var item = Item(path);
                    monitor.Know(path, item);
                    queue(operation, path, item);
                    queued++;
                }
                catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    monitor.Fail(path, e.HResult);
                }
            }
            if (queued > 0) monitor.Finish(operation.PerformOperations());
            operation.Unadvise(cookie);
        }
        finally { Marshal.FinalReleaseComObject(operation); }
    }

    private static IShellItem Item(string path) => NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID);

    /// <summary>Receives Shell callbacks: collects per-item results, reports progress, and cancels on request.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Monitor(IEnumerable<string> paths, CancellationToken ct, Action<OperationProgress> report)
        : IFileOperationProgressSink, IOperationsProgressDialog
    {
        private const int Ok = 0, Abort = unchecked((int)0x80004004), UserIgnored = 0x00270005;
        private const uint RecycleIfPossible = 0x80, FileSystemPath = 0x80058000;

        private sealed class State
        {
            public bool Attempted, Completed;
            public string? Refusal;
            public int Result, NestedFailures, FirstNestedError;
            public string? ResultPath;
        }

        private readonly Lock _lock = new();
        private readonly List<string> _paths = paths.ToList();
        private readonly Dictionary<string, State> _states = paths.ToDictionary(p => p, _ => new State(), StringComparer.OrdinalIgnoreCase);
        // The Shell may spell a path differently from the user, for example with long instead of short names.
        private readonly Dictionary<string, string> _spellings = new(StringComparer.OrdinalIgnoreCase);
        private string? _current;
        private bool _metUnexpectedItem;
        private int _overall, _completed;
        private long _done, _total;

        public IReadOnlyList<string> Paths => _paths;
        public bool HasRefusals { get; private set; }
        /// <summary>Asked just before each item is touched. A reason stops that item; the caller then resumes with the rest.</summary>
        public Func<string, string?>? Refuse { get; init; }

        public void Know(string path, IShellItem item) { if (PathOf(item) is { } spelling) _spellings.TryAdd(spelling, path); }

        /// <summary>The requested path a Shell item stands for, or null if it isn't one of them.</summary>
        private string? Requested(string? path) => path is null ? null : _states.ContainsKey(path) ? path : _spellings.GetValueOrDefault(path);

        /// <summary>The requested folder an item is inside of.</summary>
        private string? OwnerOf(string? path)
        {
            for (var p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p)) if (Requested(p) is { } owner) return owner;
            return null;
        }

        public bool WasAttempted(string path) => _states[path] is { } s && (s.Attempted || s.Result != 0);
        public void Fail(string path, int hresult) => _states[path].Result = hresult;
        public void Finish(int hresult) => _overall = hresult;

        public ItemOutcome OutcomeFor(string source, string? expectedTarget)
        {
            var s = _states[source];
            if (s.Refusal is not null) return new(source, OutcomeState.Skipped, s.Refusal) { Reason = SkipReason.TargetChanged }; // recycling reports it as a failure instead
            if (s.Result < 0 && !IsCancel(s.Result)) return new(source, OutcomeState.Failed, ShellErrors.Describe(s.Result));
            if (s.NestedFailures > 0 && !ct.IsCancellationRequested)
                return new(source, OutcomeState.Failed,
                    $"{s.NestedFailures} item{(s.NestedFailures == 1 ? "" : "s")} inside couldn’t be processed. {ShellErrors.Describe(s.FirstNestedError)}", s.ResultPath);
            // When cancelled part-way through a folder, the folder itself may already have been reported as done.
            var interrupted = ct.IsCancellationRequested && string.Equals(source, _current, StringComparison.OrdinalIgnoreCase) && Directory.Exists(source);
            if (s.Completed && s.Result >= Ok && s.Result != UserIgnored && !interrupted)
                return new(source, OutcomeState.Succeeded, null, s.ResultPath ?? expectedTarget);
            if (ct.IsCancellationRequested) return new(source, OutcomeState.Cancelled, s.Attempted ? "Cancelled part-way." : "Cancelled.");
            if (_metUnexpectedItem) return new(source, OutcomeState.Failed, "Windows was about to touch something Pathly didn’t ask for, so it was stopped.");
            return new(source, OutcomeState.Failed, _overall < 0 ? ShellErrors.Describe(_overall) : "Windows didn’t complete this item.");
        }

        public ItemOutcome RecycleOutcomeFor(string source)
        {
            var outcome = OutcomeFor(source, null);
            if (_states[source].Refusal is { } refusal) return new(source, OutcomeState.Failed, refusal);
            // Success without a place in the Recycle Bin would mean it can't be restored. Never call that a success.
            return outcome.State == OutcomeState.Succeeded && !Path.Exists(outcome.ResultPath)
                ? new(source, OutcomeState.Failed, "Windows removed this without confirming that it is in the Recycle Bin, so it may not be possible to restore it.") : outcome;
        }

        private static bool IsCancel(int hr) => hr is Abort or unchecked((int)0x80270000) or unchecked((int)0x80270001) or unchecked((int)0x800704C7);

        private int Before(IShellItem? item)
        {
            if (ct.IsCancellationRequested) return Abort;
            lock (_lock)
            {
                var actual = PathOf(item);
                if (Requested(actual) is not { } path)
                {
                    // Part of a folder that was approved as a whole. Anything else was never looked at, so it isn't touched.
                    if (OwnerOf(actual) is { } owner && _states[owner] is { Attempted: true, Refusal: null }) return Ok;
                    _metUnexpectedItem = true;
                    return Abort;
                }
                var state = _states[path];
                string? reason;
                try { reason = Refuse?.Invoke(path); }
                catch (OperationCanceledException) { return Abort; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException) { reason = "This couldn’t be checked again right before the change, so it was left alone."; }
                state.Attempted = true;
                _current = path;
                if (reason is not null) return Stop(state, reason);
            }
            Report();
            return Ok;
        }

        private int Stop(State state, string reason)
        {
            HasRefusals = true;
            state.Refusal = reason;
            return Abort;
        }

        private int After(IShellItem? item, int hresult, IShellItem? created)
        {
            lock (_lock)
            {
                var path = PathOf(item);
                if (Requested(path) is { } requested)
                {
                    var state = _states[requested];
                    if (!state.Completed) _completed++;
                    state.Completed = state.Attempted = true;
                    if (state.Refusal is null) state.Result = hresult;
                    state.ResultPath = PathOf(created);
                }
                else if ((hresult < 0 && !IsCancel(hresult)) || hresult == UserIgnored)
                {
                    var owner = OwnerOf(path) ?? _current;
                    if (owner is not null && _states[owner].NestedFailures++ == 0) _states[owner].FirstNestedError = hresult;
                }
            }
            Report();
            return Ok;
        }

        private void Report() => report(new OperationProgress(_done, _total, _completed, _paths.Count, _current is null ? null : Path.GetFileName(_current)));

        private static string? PathOf(IShellItem? item) =>
            item is not null && item.GetDisplayName(FileSystemPath, out var path) >= 0 ? path : null;

        public int PreMoveItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName) => Before(item);
        public int PostMoveItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName, int result, IShellItem? created) => After(item, result, created);
        public int PreCopyItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName) => Before(item);
        public int PostCopyItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName, int result, IShellItem? created) => After(item, result, created);

        public int PreDeleteItem(uint flags, IShellItem? item)
        {
            var result = Before(item);
            if (result != Ok || (flags & RecycleIfPossible) != 0) return result;
            // The Shell is about to delete permanently.
            lock (_lock) return _current is null ? Abort : Stop(_states[_current], "Windows can’t move this to the Recycle Bin, so it was not deleted.");
        }

        public int PostDeleteItem(uint flags, IShellItem? item, int result, IShellItem? created) => After(item, result, created);

        public int StartOperations() => Ok;
        public int FinishOperations(int result) => Ok;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr newName) => Ok;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int result, IntPtr created) => Ok;
        public int PreNewItem(uint flags, IntPtr destination, IntPtr newName) => Ok;
        public int PostNewItem(uint flags, IntPtr destination, IntPtr newName, IntPtr template, uint attributes, int result, IntPtr created) => Ok;
        int IFileOperationProgressSink.UpdateProgress(uint total, uint soFar) => ct.IsCancellationRequested ? Abort : Ok;

        int IOperationsProgressDialog.UpdateProgress(ulong pointsCurrent, ulong pointsTotal, ulong sizeCurrent, ulong sizeTotal, ulong itemsCurrent, ulong itemsTotal)
        {
            (_done, _total) = sizeTotal > 0 ? ((long)sizeCurrent, (long)sizeTotal) : ((long)pointsCurrent, (long)pointsTotal);
            Report();
            return Ok;
        }

        public int GetOperationStatus(out int status)
        {
            const int running = 1, cancelled = 3;
            status = ct.IsCancellationRequested ? cancelled : running;
            return Ok;
        }

        public int GetMilliseconds(out ulong elapsed, out ulong remaining) { elapsed = remaining = 0; return Ok; }
        public int StartProgressDialog(IntPtr owner, uint flags) => Ok;
        public int StopProgressDialog() => Ok;
        public int SetOperation(int action) => Ok;
        public int SetMode(uint mode) => Ok;
        public int UpdateLocations(IntPtr source, IntPtr target, IntPtr item) => Ok;
        public int ResetTimer() => Ok;
        public int PauseTimer() => Ok;
        public int ResumeTimer() => Ok;
    }
}

internal static class ShellErrors
{
    public static string Describe(int hresult) => unchecked((uint)hresult) switch
    {
        0x80270021 or 0x80270022 or 0x80270002 or 0x80070005 => "You don’t have permission to do this.",
        0x80270027 or 0x80270028 or 0x80070020 or 0x80070021 => "The file is open in another program.",
        0x80270023 or 0x80270024 or 0x80070002 or 0x80070003 => "The item or folder can’t be found any more.",
        0x80270025 or 0x80270026 or 0x80070035 or 0x80070040 or 0x80070043 or 0x80070037 => "The connection to the network location was lost.",
        0x80270031 or 0x8027000E or 0x80070070 => "There isn’t enough space at the destination.",
        0x8027000D => "The file is too large for the destination drive.",
        0x8027001D or 0x8027001E or 0x800700CE => "The path is too long.",
        0x80270009 or 0x8027000A => "A folder can’t be placed inside itself.",
        0x80070013 => "The destination is write-protected.",
        0x80070015 => "The drive isn’t ready.",
        0x00270005 => "Windows skipped it.",
        _ => $"Windows couldn’t complete this (0x{unchecked((uint)hresult):X8}).",
    };
}
