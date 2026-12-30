using System.Windows.Threading;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Core.Operations;
using Pathly.Services;

namespace Pathly.ViewModels;

public sealed partial class MainViewModel
{
    private const int OpenWithoutAsking = 10;

    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Notice? _notification;
    private Dialog? _dialog;
    private RunningOperation? _operation;
    private TaskCompletionSource? _operationEnded;
    private HashSet<string> _cutPaths = [];

    /// <summary>Supplied by the window. Returns null if the user cancels.</summary>
    public Func<string, string?> PickFolder { get; set; } = _ => null;

    public Command Open { get; private set; } = null!;
    public Command Reveal { get; private set; } = null!;
    public Command CopyFiles { get; private set; } = null!;
    public Command CutFiles { get; private set; } = null!;
    public Command PasteFiles { get; private set; } = null!;
    public Command PasteIntoFolder { get; private set; } = null!;
    public Command CopyTo { get; private set; } = null!;
    public Command MoveTo { get; private set; } = null!;
    public Command Download { get; private set; } = null!;
    public Command Delete { get; private set; } = null!;
    public Command CopyPaths { get; private set; } = null!;
    public Command CopyNames { get; private set; } = null!;
    public Command CopyExistingPaths { get; private set; } = null!;
    public Command CopyMissingPaths { get; private set; } = null!;
    public Command CancelOperation { get; private set; } = null!;
    public Command DismissNotice { get; private set; } = null!;
    public Command NoticeAction { get; private set; } = null!;

    private void CreateOperationCommands()
    {
        bool Idle() => Operation is null;
        Open = Add(new(() => _ = OpenAsync(), () => HasLocal || HasOnline));
        Reveal = Add(new(() => _ = RevealAsync(), () => Selection.Any(i => i.Entry.IsFileSystem)));
        CopyFiles = Add(new(() => PutOnClipboard(cut: false), () => HasLocal));
        CutFiles = Add(new(() => PutOnClipboard(cut: true), () => HasLocal && Idle()));
        PasteFiles = Add(new(() => _ = PasteFilesAsync(null), Idle));
        PasteIntoFolder = Add(new(() => _ = PasteFilesAsync(Selection[0].Entry.Value), () => Idle() && Selection is [{ IsFolder: true }]));
        CopyTo = Add(new(() => _ = TransferAsync(TransferKind.Copy, LocalPaths(), null), () => HasLocal && Idle()));
        MoveTo = Add(new(() => _ = TransferAsync(TransferKind.Move, LocalPaths(), null), () => HasLocal && Idle()));
        Download = Add(new(() => _ = DownloadAsync(), () => HasOnline && Idle()));
        Delete = Add(new(() => _ = DeleteAsync(), () => HasLocal && Idle()));
        CopyPaths = Add(new(() => CopyText(Selection.Select(i => i.FullText), "path", "paths"), () => HasSelection));
        CopyNames = Add(new(() => CopyText(Selection.Select(i => i.Name), "name", "names"), () => HasSelection));
        CopyExistingPaths = Add(new(() => CopyText(Items.Where(i => i.ExistsLocally || i.Status == Availability.Online).Select(i => i.FullText), "existing path", "existing paths"),
            () => Filters.Take(4).Skip(1).Any(f => f.Count > 0)));
        CopyMissingPaths = Add(new(() => CopyText(Items.Where(i => i.Status == Availability.Missing).Select(i => i.FullText), "missing path", "missing paths"),
            () => Filters[(int)ResultFilter.Missing].Count > 0));
        CancelOperation = new(() => { Operation?.Cancellation.Cancel(); Operation?.Sample(); });
        DismissNotice = new(() => Notification = null);
        NoticeAction = new(() => { var action = Notification?.Action; Notification = null; action?.Invoke(); });
        _noticeTimer.Tick += (_, _) => Notification = null;
    }

    public bool HasLocal { get; private set; }
    public bool HasOnline { get; private set; }
    public string SelectionText { get; private set; } = "";

    public RunningOperation? Operation { get => _operation; private set { if (Set(ref _operation, value)) RefreshCommands(); } }
    public Dialog? Dialog { get => _dialog; private set => Set(ref _dialog, value); }

    public Notice? Notification
    {
        get => _notification;
        private set
        {
            _noticeTimer.Stop();
            if (Set(ref _notification, value) && value is { Kind: NoticeKind.Info or NoticeKind.Success, HasDetails: false }) _noticeTimer.Start();
        }
    }

    public void Notify(NoticeKind kind, string text, IReadOnlyList<string>? details = null, string? actionText = null, Action? action = null) =>
        Notification = new Notice(kind, text, details ?? [], actionText, action);

    private void UpdateSelection()
    {
        HasLocal = Selection.Any(i => i.ExistsLocally);
        HasOnline = Selection.Any(i => i.IsDownloadable);
        var size = Selection.Where(i => i.ExistsLocally || i.IsDownloadable).Sum(i => i.Result.Size ?? 0);
        SelectionText = Selection.Count == 0 ? "" : $"{Selection.Count:N0} selected{(size > 0 ? "  ·  " + ResultItem.FormatSize(size) : "")}";
        Raise(nameof(HasLocal));
        Raise(nameof(HasOnline));
        Raise(nameof(HasSelection));
        Raise(nameof(SelectionText));
        RefreshCommands();
    }

    private List<string> LocalPaths() => Selection.Where(i => i.ExistsLocally).Select(i => i.Entry.Value).ToList();

    // ---------- Open and clipboard ----------

    private async Task OpenAsync()
    {
        var items = Selection.Where(i => i.ExistsLocally || i.IsDownloadable).ToList();
        if (items.Count > OpenWithoutAsking && !await AskAsync(new ConfirmDialog
        {
            Title = $"Open {items.Count:N0} items?",
            Message = "Each one opens in its own app or window.",
            ConfirmText = "Open all",
            Items = items.Select(i => i.Name).ToList(),
        })) return;

        var failures = new List<string>();
        foreach (var item in items)
        {
            var problem = item.IsUrl ? await ShellLauncher.OpenUrlAsync(item.Entry.Url!) : await ShellLauncher.OpenAsync(item.Entry.Value);
            if (problem is not null) failures.Add($"{item.Name} — {problem}");
        }
        if (failures.Count > 0) Notify(NoticeKind.Error, $"Couldn’t open {Count(failures.Count, "item", "items")}.", failures);
    }

    private async Task RevealAsync()
    {
        // For a missing file this still opens the folder it should be in, when that exists.
        var paths = Selection.Where(i => i.Entry.IsFileSystem).Select(i => i.Entry.Value).ToList();
        if (paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count() is var windows and > OpenWithoutAsking &&
            !await AskAsync(new ConfirmDialog { Title = $"Open {windows:N0} folders?", Message = "The selection is spread across many folders. Each one opens its own window.", ConfirmText = "Open all" })) return;
        var existing = Selection.Where(i => i.ExistsLocally).Select(i => i.Entry.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = await ShellLauncher.RevealAsync(paths);
        failed.RemoveAll(p => !existing.Contains(p) && Directory.Exists(Path.GetDirectoryName(p)));
        if (failed.Count > 0) Notify(NoticeKind.Error, $"Couldn’t show {Count(failed.Count, "item", "items")}. The folder may no longer exist.", failed);
    }

    private void PutOnClipboard(bool cut)
    {
        var (paths, _) = PathRelations.RemoveNested(LocalPaths());
        if (!ClipboardService.SetFiles(paths, cut)) { ClipboardBusy(); return; }
        _cutPaths = cut ? paths.ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        Notify(NoticeKind.Success, $"{Count(paths.Count, "item", "items")} {(cut ? "cut" : "copied")}. Paste in Explorer or any app.");
    }

    private void CopyText(IEnumerable<string> lines, string one, string many)
    {
        var list = lines.ToList();
        if (ClipboardService.SetText(string.Join(Environment.NewLine, list))) Notify(NoticeKind.Success, $"Copied {Count(list.Count, one, many)} as text.");
        else ClipboardBusy();
    }

    private void ClipboardBusy() => Notify(NoticeKind.Error, "Another app is using the clipboard. Try again.");

    /// <summary>Called when the window regains focus: items that were cut may have been pasted elsewhere.</summary>
    public void RefreshCutItems()
    {
        if (_cutPaths.Count == 0 || Operation is not null) return;
        var affected = Items.Where(i => i.Entry.IsFileSystem && Covering(i.Entry.Value, _cutPaths.Contains) is not null).ToList();
        if (ClipboardService.GetFiles() is not { IsCut: true }) _cutPaths = [];
        if (affected.Count > 0) StartCheck(affected);
    }

    private async Task PasteFilesAsync(string? destination)
    {
        if (ClipboardService.GetFiles() is not { } files)
        {
            Notify(NoticeKind.Info, "The clipboard has no files. Copy files here or in Explorer first.");
            return;
        }
        var moved = await TransferAsync(files.IsCut ? TransferKind.Move : TransferKind.Copy, files.Paths, destination);
        if (moved && files.IsCut) { ClipboardService.ClearIfUnchanged(files); _cutPaths = []; }
    }

    // ---------- Copy, move, delete, download ----------

    /// <returns>True when at least one item was transferred.</returns>
    public async Task<bool> TransferAsync(TransferKind kind, IReadOnlyList<string> sources, string? destination)
    {
        var (verb, done) = kind == TransferKind.Move ? ("Moving", "Moved") : ("Copying", "Copied");
        destination ??= PickFolder($"{(kind == TransferKind.Move ? "Move" : "Copy")} {Count(sources.Count, "item", "items")} to");
        if (destination is null) return false;

        return await RunOperationAsync(verb, async operation =>
        {
            var ct = operation.Cancellation.Token;
            var plan = await Task.Run(() => TransferPlanner.PlanFiles(kind, sources, destination)).WaitAsync(ct);
            if (!await TransferPlanner.ResolveConflictsAsync(plan, (c, n) => AskConflictAsync(c, n, kind, destination)))
            {
                Notify(NoticeKind.Info, $"Cancelled. Nothing was {done.ToLowerInvariant()}.");
                return false;
            }
            var outcomes = await ShellFileOperations.TransferAsync(plan, operation.Report, ct);
            AfterFileOperation(outcomes, plan, isMove: kind == TransferKind.Move);
            Summarise(outcomes, done, " to " + FolderName(destination), destination);
            return outcomes.Any(o => o.State == OutcomeState.Succeeded);
        });
    }

    private async Task DeleteAsync()
    {
        var paths = LocalPaths();
        var ignored = Selection.Count - paths.Count;
        if (!await AskAsync(new ConfirmDialog
        {
            Title = $"Move {Count(paths.Count, "item", "items")} to the Recycle Bin?",
            Message = "This deletes the actual files and folders from their location. You can restore them from the Recycle Bin." +
                (ignored > 0 ? $" {Count(ignored, "selected entry isn’t", "selected entries aren’t")} on this PC and will be left alone." : ""),
            ConfirmText = "Move to Recycle Bin",
            IsDanger = true,
            Items = paths,
        })) return;

        await RunOperationAsync("Deleting", async operation =>
        {
            var outcomes = await ShellFileOperations.RecycleAsync(paths, operation.Report, operation.Cancellation.Token);
            AfterFileOperation(outcomes, null, isMove: false);
            Summarise(outcomes, "Moved", " to the Recycle Bin", null);
            return true;
        });
    }

    private async Task DownloadAsync()
    {
        var items = Selection.Where(i => i.IsDownloadable).ToList();
        if (PickFolder($"Download {Count(items.Count, "file", "files")} to") is not { } destination) return;
        await RunOperationAsync("Downloading", async operation =>
        {
            var ct = operation.Cancellation.Token;
            var sources = items.Select(i => new TransferSource(i.Entry.Url!.AbsoluteUri, i.Name, Size: i.Result.Size, Modified: i.Result.Modified));
            var plan = await Task.Run(() => TransferPlanner.PlanDownloads(sources, destination)).WaitAsync(ct);
            if (!await TransferPlanner.ResolveConflictsAsync(plan, (c, n) => AskConflictAsync(c, n, TransferKind.Download, destination)))
            {
                Notify(NoticeKind.Info, "Cancelled. Nothing was downloaded.");
                return false;
            }
            var outcomes = await _downloader.Value.DownloadAsync(plan, operation.Report, ct);
            AddDownloads(items, outcomes);
            Summarise(outcomes, "Downloaded", " to " + FolderName(destination), destination);
            return true;
        });
    }

    /// <summary>Lists each downloaded file below its link and selects it, so local actions apply straight away.</summary>
    private void AddDownloads(List<ResultItem> links, List<ItemOutcome> outcomes)
    {
        var files = outcomes.Where(o => o.State == OutcomeState.Succeeded).ToLookup(o => o.Source, o => o.ResultPath!);
        var added = new List<ResultItem>();
        var next = new List<ResultItem>();
        var known = Items.ToDictionary(i => i.Entry.Key, StringComparer.Ordinal);
        foreach (var item in Items)
        {
            next.Add(item);
            if (!links.Contains(item)) continue;
            foreach (var path in files[item.Entry.Url!.AbsoluteUri])
            {
                var entry = InputParser.FromPath(path);
                if (known.TryGetValue(entry.Key, out var existing)) { added.Add(existing); continue; } // replaced a listed file
                known[entry.Key] = new ResultItem(entry);
                next.Add(known[entry.Key]);
                added.Add(known[entry.Key]);
            }
        }
        if (added.Count == 0) return;
        InputText = string.Join(Environment.NewLine, new[] { InputText.TrimEnd() }.Concat(added.Select(i => i.Entry.Value)));
        Items.ReplaceAll(next);
        StartCheck(added);
        SelectionRequested?.Invoke(added);
    }

    /// <summary>Brings the list in step with what actually happened on disk, including rows inside affected folders.</summary>
    private void AfterFileOperation(List<ItemOutcome> outcomes, TransferPlan? plan, bool isMove)
    {
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in outcomes)
        {
            touched.Add(o.Source);
            if (o.ResultPath is not null && plan is not null) touched.Add(o.ResultPath);
            if (isMove && o is { State: OutcomeState.Succeeded, ResultPath: not null }) moved[o.Source] = o.ResultPath;
        }

        var recheck = new List<ResultItem>();
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Items.Where(i => i.Entry.IsFileSystem))
        {
            var path = item.Entry.Value;
            if (Covering(path, moved.ContainsKey) is { } root)
            {
                var target = moved[root] + path[root.Length..];
                renames[item.Entry.Key] = target;
                item.MoveTo(target);
                recheck.Add(item);
            }
            else if (Covering(path, touched.Contains) is not null) recheck.Add(item);
        }
        if (renames.Count > 0)
        {
            InputText = InputParser.Rewrite(InputText, e => renames.GetValueOrDefault(e.Key) ?? e.Original);
            // A move can land on a path that was already listed.
            var unique = Items.DistinctBy(i => i.Entry.Key).ToList();
            if (unique.Count != Items.Count)
            {
                recheck = recheck.Intersect(unique).ToList();
                Items.ReplaceAll(unique);
            }
        }
        StartCheck(recheck);
    }

    /// <returns>The path itself, or its nearest ancestor, that satisfies the condition.</returns>
    private static string? Covering(string path, Func<string, bool> condition)
    {
        for (var p = path; p is not null; p = Path.GetDirectoryName(p)) if (condition(p)) return p;
        return null;
    }

    private void Summarise(List<ItemOutcome> outcomes, string done, string where, string? openFolder)
    {
        int succeeded = outcomes.Count(o => o.State == OutcomeState.Succeeded), failed = outcomes.Count(o => o.State == OutcomeState.Failed),
            skipped = outcomes.Count(o => o.State == OutcomeState.Skipped), cancelled = outcomes.Count(o => o.State == OutcomeState.Cancelled);
        var text = succeeded > 0 ? $"{done} {Count(succeeded, "item", "items")}{where}" : $"Nothing was {done.ToLowerInvariant()}";
        if (failed > 0) text += $"  ·  {failed:N0} failed";
        if (skipped > 0) text += $"  ·  {skipped:N0} skipped";
        if (cancelled > 0) text += $"  ·  {cancelled:N0} cancelled";
        var details = outcomes.Where(o => o.State is OutcomeState.Failed or OutcomeState.Skipped or OutcomeState.Cancelled).OrderByDescending(o => o.State == OutcomeState.Failed)
            .Select(o => $"{DisplayName(o.Source)} — {o.Message}").ToList();
        var kind = failed > 0 ? succeeded > 0 ? NoticeKind.Partial : NoticeKind.Error : succeeded > 0 ? NoticeKind.Success : NoticeKind.Info;
        var canOpen = succeeded > 0 && openFolder is not null;
        Notify(kind, text, details, canOpen ? "Open folder" : null, canOpen ? () => _ = ShellLauncher.OpenAsync(openFolder!) : null);
    }

    private static string DisplayName(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host + uri.AbsolutePath : Path.GetFileName(source) is { Length: > 0 } n ? n : source;

    private static string FolderName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;

    // ---------- Operation, dialog and shutdown plumbing ----------

    private async Task<bool> RunOperationAsync(string verb, Func<RunningOperation, Task<bool>> work)
    {
        if (Operation is not null) return false;
        var operation = new RunningOperation(verb);
        var ended = _operationEnded = new TaskCompletionSource();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var ticks = 0;
        timer.Tick += (_, _) => { operation.Sample(); if (++ticks >= 3 && Dialog is null) operation.IsVisible = true; };
        Operation = operation;
        Notification = null;
        timer.Start();
        try { return await work(operation); }
        catch (OperationCanceledException) { Notify(NoticeKind.Info, "Cancelled."); return false; }
        catch (Exception e) { Notify(NoticeKind.Error, "The operation couldn’t be completed.", [e.Message]); return false; }
        finally
        {
            timer.Stop();
            Operation = null;
            ended.SetResult();
        }
    }

    private async Task<bool> AskAsync(ConfirmDialog dialog)
    {
        if (Dialog is not null) return false;
        Dialog = dialog;
        try { return await dialog.Answer; }
        finally { Dialog = null; }
    }

    private async Task<ConflictDecision?> AskConflictAsync(Conflict conflict, int remaining, TransferKind kind, string destination)
    {
        var dialog = new ConflictDialog(conflict, remaining, kind, FolderName(destination));
        Dialog = dialog;
        try { return await dialog.Answer; }
        finally { Dialog = null; }
    }

    /// <summary>Escape: dismisses the most immediate thing.</summary>
    /// <returns>False if there was nothing to dismiss.</returns>
    public bool Escape()
    {
        if (Dialog is not null) Dialog.Dismiss();
        else if (Operation is not null) CancelOperation.Execute(null);
        else if (IsChecking) StopChecking();
        else if (Notification is not null) Notification = null;
        else return false;
        return true;
    }

    /// <returns>True when it is safe to close now.</returns>
    public async Task<bool> PrepareToCloseAsync()
    {
        if (Dialog is not null) Dialog.Dismiss();
        if (Operation is { } running)
        {
            var close = await AskAsync(new ConfirmDialog
            {
                Title = "Stop and close?",
                Message = "A file operation is still running. Items already finished stay as they are.",
                ConfirmText = "Stop and close",
                CancelText = "Keep going",
            });
            if (!close) return false;
            running.Cancellation.Cancel();
            await _operationEnded!.Task;
        }
        StopChecking();
        return true;
    }
}
