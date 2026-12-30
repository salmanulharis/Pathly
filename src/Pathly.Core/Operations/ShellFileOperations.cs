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

    public static Task<List<ItemOutcome>> TransferAsync(TransferPlan plan, Action<OperationProgress>? progress, CancellationToken ct) =>
        StaRunner.RunAsync(() =>
        {
            var outcomes = new List<ItemOutcome>(plan.Settled);
            // Items without approval to replace run under rename-on-collision: if something appears at the
            // destination after planning, the worst case is an extra copy, never an overwrite.
            var groups = new[]
            {
                (Items: plan.Items.Where(i => !i.Replace).ToList(), Flags: Common | FileOperationFlags.RenameOnCollision),
                (Items: plan.Items.Where(i => i.Replace).ToList(), Flags: Common | FileOperationFlags.NoConfirmation),
            };
            var finished = 0;
            foreach (var (items, flags) in groups)
            {
                if (items.Count == 0) continue;
                var baseline = finished;
                var monitor = new Monitor(items.Select(i => i.Source.Path), ct,
                    p => progress?.Invoke(p with { ItemsDone = baseline + p.ItemsDone, ItemsTotal = plan.Items.Count }), forbidPermanentDelete: false);
                if (!ct.IsCancellationRequested) Perform(flags, monitor, (operation, path) =>
                {
                    var item = items.First(i => ReferenceEquals(i.Source.Path, path));
                    var destination = Item(plan.Destination);
                    var name = item.TargetName == item.Source.Name ? null : item.TargetName;
                    if (plan.Kind == TransferKind.Move) operation.MoveItem(Item(path), destination, name, IntPtr.Zero);
                    else operation.CopyItem(Item(path), destination, name, IntPtr.Zero);
                });
                outcomes.AddRange(items.Select(i => monitor.OutcomeFor(i.Source.Path, Path.Combine(plan.Destination, i.TargetName))));
                finished += items.Count;
            }
            return outcomes;
        });

    public static Task<List<ItemOutcome>> RecycleAsync(IEnumerable<string> paths, Action<OperationProgress>? progress, CancellationToken ct) =>
        StaRunner.RunAsync(() =>
        {
            var (top, covered) = PathRelations.RemoveNested(paths);
            var outcomes = new List<ItemOutcome>();
            var queue = new List<string>();
            foreach (var path in top)
            {
                if (ct.IsCancellationRequested) { outcomes.Add(Cancelled(path)); continue; }
                var probe = FileSystemProbe.Probe(path);
                string? refusal;
                if (probe.Status is not (Availability.Found or Availability.Folder)) refusal = probe.Detail ?? "The item is no longer available.";
                else
                {
                    try { refusal = RecycleBinPolicy.WhyNotRecyclable(path, ct); }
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
                var monitor = new Monitor(queue, ct,
                    p => progress?.Invoke(p with { ItemsDone = done + p.ItemsDone, ItemsTotal = total }), forbidPermanentDelete: true);
                Perform(Common | FileOperationFlags.NoConfirmation | FileOperationFlags.RecycleOnDelete, monitor,
                    (operation, path) => operation.DeleteItem(Item(path), IntPtr.Zero));

                // A veto aborts the rest of the batch, so settle what was attempted and run the remainder again.
                var attempted = queue.Where(monitor.WasAttempted).ToList();
                if (attempted.Count == 0 || !monitor.Vetoed) attempted = queue.ToList();
                outcomes.AddRange(attempted.Select(p => monitor.OutcomeFor(p, null)));
                queue = queue.Except(attempted).ToList();
            }

            foreach (var child in covered)
            {
                var parent = outcomes.First(o => PathRelations.IsInside(child, o.Source));
                outcomes.Add(parent.State == OutcomeState.Succeeded
                    ? new ItemOutcome(child, OutcomeState.Skipped, "Deleted with its selected parent folder.")
                    : parent with { Source = child, ResultPath = null });
            }
            return outcomes;
        });

    private static ItemOutcome Cancelled(string path) => new(path, OutcomeState.Cancelled, "Cancelled.");

    private static void Perform(FileOperationFlags flags, Monitor monitor, Action<IFileOperation, string> queue)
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
                try { queue(operation, path); queued++; }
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
    private sealed class Monitor(IEnumerable<string> paths, CancellationToken ct, Action<OperationProgress> report, bool forbidPermanentDelete)
        : IFileOperationProgressSink, IOperationsProgressDialog
    {
        private const int Ok = 0, Abort = unchecked((int)0x80004004), UserIgnored = 0x00270005;
        private const uint RecycleIfPossible = 0x80, FileSystemPath = 0x80058000;

        private sealed class State
        {
            public bool Attempted, Completed, Vetoed;
            public int Result, NestedFailures, FirstNestedError;
            public string? ResultPath;
        }

        private readonly Lock _lock = new();
        private readonly List<string> _paths = paths.ToList();
        private readonly Dictionary<string, State> _states = paths.ToDictionary(p => p, _ => new State(), StringComparer.OrdinalIgnoreCase);
        private string? _current;
        private int _overall, _completed;
        private long _done, _total;

        public IReadOnlyList<string> Paths => _paths;
        public bool Vetoed { get; private set; }

        public bool WasAttempted(string path) => _states[path] is { } s && (s.Attempted || s.Result != 0);
        public void Fail(string path, int hresult) => _states[path].Result = hresult;
        public void Finish(int hresult) => _overall = hresult;

        public ItemOutcome OutcomeFor(string source, string? expectedTarget)
        {
            var s = _states[source];
            if (s.Vetoed) return new(source, OutcomeState.Failed, "Windows can’t move this to the Recycle Bin, so it was not deleted.");
            if (s.Result < 0 && !IsCancel(s.Result)) return new(source, OutcomeState.Failed, ShellErrors.Describe(s.Result));
            if (s.NestedFailures > 0 && !ct.IsCancellationRequested)
                return new(source, OutcomeState.Failed,
                    $"{s.NestedFailures} item{(s.NestedFailures == 1 ? "" : "s")} inside couldn’t be processed. {ShellErrors.Describe(s.FirstNestedError)}", s.ResultPath);
            // When cancelled part-way through a folder, the folder itself may already have been reported as done.
            var interrupted = ct.IsCancellationRequested && string.Equals(source, _current, StringComparison.OrdinalIgnoreCase) && Directory.Exists(source);
            if (s.Completed && s.Result >= Ok && s.Result != UserIgnored && !interrupted)
                return new(source, OutcomeState.Succeeded, null, s.ResultPath ?? expectedTarget);
            if (ct.IsCancellationRequested) return new(source, OutcomeState.Cancelled, s.Attempted ? "Cancelled part-way." : "Cancelled.");
            return new(source, OutcomeState.Failed, _overall < 0 ? ShellErrors.Describe(_overall) : "Windows didn’t complete this item.");
        }

        private static bool IsCancel(int hr) => hr is Abort or unchecked((int)0x80270000) or unchecked((int)0x80270001) or unchecked((int)0x800704C7);

        private int Before(IShellItem? item)
        {
            if (ct.IsCancellationRequested) return Abort;
            var path = PathOf(item);
            lock (_lock)
            {
                if (path is null || !_states.TryGetValue(path, out var state)) return Ok;
                state.Attempted = true;
                _current = path;
            }
            Report();
            return Ok;
        }

        private int After(IShellItem? item, int hresult, IShellItem? created)
        {
            var path = PathOf(item);
            lock (_lock)
            {
                if (path is not null && _states.TryGetValue(path, out var state))
                {
                    if (!state.Completed) _completed++;
                    state.Completed = state.Attempted = true;
                    if (!state.Vetoed) state.Result = hresult;
                    state.ResultPath = PathOf(created);
                }
                else if ((hresult < 0 && !IsCancel(hresult)) || hresult == UserIgnored)
                {
                    var owner = path is null ? _current : _paths.Find(p => PathRelations.IsInside(path, p)) ?? _current;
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
            if (result != Ok || !forbidPermanentDelete || (flags & RecycleIfPossible) != 0) return result;
            // The Shell is about to delete permanently. Refuse.
            Vetoed = true;
            if (_current is not null) _states[_current].Vetoed = true;
            return Abort;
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
