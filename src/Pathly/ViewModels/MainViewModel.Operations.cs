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
    private HashSet<string> _cut = [];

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
    public Command CancelOperation { get; private set; } = null!;
    public Command DismissNotice { get; private set; } = null!;
    public Command NoticeAction { get; private set; } = null!;

    private void CreateOperationCommands()
    {
        bool Idle() => Operation is null;
        Open = Add(new(() => _ = OpenAsync(), () => HasLocal || HasOnline));
        Reveal = Add(new(() => _ = RevealAsync(), () => Selection.Any(i => i.Entry.IsFileSystem)));
        CopyFiles = Add(new(() => PutOnClipboard(Selection, cut: false), () => HasLocal));
        CutFiles = Add(new(() => PutOnClipboard(Selection, cut: true), () => HasLocal && Idle()));
        PasteFiles = Add(new(() => _ = PasteFilesAsync(null), Idle));
        PasteIntoFolder = Add(new(() => _ = PasteFilesAsync(Selection[0].Entry.Value), () => Idle() && Selection is [{ IsFolder: true }]));
        CopyTo = Add(new(() => CopyOrMoveTo(TransferKind.Copy, null), () => HasLocal && Idle()));
        MoveTo = Add(new(() => CopyOrMoveTo(TransferKind.Move, null), () => HasLocal && Idle()));
        Download = Add(new(() => _ = DownloadAsync(null), () => HasOnline && Idle()));
        Delete = Add(new(() => _ = DeleteAsync(), () => HasLocal && Idle()));
        CopyPaths = Add(new(() => CopyText(Selection.Select(i => i.FullText), "path", "paths"), () => HasSelection));
        CopyNames = Add(new(() => CopyText(Selection.Select(i => i.Name), "name", "names"), () => HasSelection));
        CancelOperation = new(() => { Operation?.Cancellation.Cancel(); Operation?.Sample(); });
        DismissNotice = new(() => Notification = null);
        NoticeAction = new(() => { var action = Notification?.Action; Notification = null; action?.Invoke(); });
        _noticeTimer.Tick += (_, _) => Notification = null;
    }

    // How many of the selected items each kind of action applies to.
    private int _localCount, _onlineCount, _missingCount;
    public bool HasSelection => Selection.Count > 0;
    public bool HasLocal => _localCount > 0;
    public bool HasOnline => _onlineCount > 0;
    public bool HasMissing => _missingCount > 0;
    /// <summary>Nothing selected can be opened, copied or downloaded.</summary>
    public bool HasOnlyUnavailable => HasSelection && !HasLocal && !HasOnline;
    public bool HasNoLocal => !HasLocal;
    public string SelectionText { get; private set; } = "";
    public string CopyLabel => Eligible("Copy", _localCount);
    public string CutLabel => Eligible("Cut", _localCount);
    public string CopyToLabel => Eligible("Copy", _localCount) + " to…";
    public string MoveToLabel => Eligible("Move", _localCount) + " to…";
    public string DeleteLabel => Eligible("Delete", _localCount);
    public string DownloadLabel => Eligible("Download", _onlineCount) + "…";
    public string BrowserLabel => Eligible("Open", _onlineCount) + " in browser";
    public string LocateLabel => Eligible("Locate", _missingCount) + "…";
    public string PasteIntoText => Selection is [{ IsFolder: true } folder] ? $"Paste files into “{folder.Name}”" : "Paste files into selected folder";

    /// <summary>Names the number only when the action covers part of the selection.</summary>
    private string Eligible(string verb, int count) => count == Selection.Count ? verb : $"{verb} {count:N0}";

    public RunningOperation? Operation { get => _operation; private set { if (Set(ref _operation, value)) RefreshCommands(); } }
    public Dialog? Dialog { get => _dialog; private set => Set(ref _dialog, value); }

    public Notice? Notification
    {
        get => _notification;
        private set
        {
            _noticeTimer.Stop();
            if (Set(ref _notification, value) && value is { Kind: NoticeKind.Info or NoticeKind.Success, HasDetails: false })
            {
                _noticeTimer.Interval = TimeSpan.FromSeconds(value.ActionText is null ? 6 : 12);
                _noticeTimer.Start();
            }
        }
    }

    public void Notify(NoticeKind kind, string text, IReadOnlyList<string>? details = null, string? actionText = null, Action? action = null) =>
        Notification = new Notice(kind, text, details ?? [], actionText, action);

    private void UpdateSelection()
    {
        long size = 0;
        int local = 0, online = 0, missing = 0;
        foreach (var item in Selection)
        {
            if (item.ExistsLocally) local++; else if (item.IsDownloadable) online++; else { if (item.IsMissingFile) missing++; continue; }
            size += item.Result.Size ?? 0;
        }
        (_localCount, _onlineCount, _missingCount) = (local, online, missing);
        SelectionText = Selection.Count == 0 ? "" : $"{Selection.Count:N0} selected{(size > 0 ? "  ·  " + ResultItem.FormatSize(size) : "")}";
        foreach (var name in new[] { nameof(HasLocal), nameof(HasNoLocal), nameof(HasOnline), nameof(HasMissing), nameof(HasOnlyUnavailable), nameof(HasSelection), nameof(SelectionText), nameof(CopyLabel), nameof(CutLabel),
            nameof(CopyToLabel), nameof(MoveToLabel), nameof(DeleteLabel), nameof(DownloadLabel), nameof(BrowserLabel), nameof(LocateLabel), nameof(PasteIntoText) }) Raise(name);
        RefreshCommands();
    }

    private List<string> LocalPaths() => Selection.Where(i => i.ExistsLocally).Select(i => i.Entry.Value).ToList();

    /// <summary>What can be dragged to another program. Files inside a folder that is dragged too would arrive twice.</summary>
    public List<string> DraggablePaths() => PathRelations.RemoveNested(LocalPaths()).Top;

    // ---------- Open and clipboard ----------

    private async Task OpenAsync()
    {
        var items = Selection.Where(i => i.ExistsLocally || i.IsDownloadable).ToList();
        if (items.Count > OpenWithoutAsking && await AskAsync(new ConfirmDialog
        {
            Title = $"Open {items.Count:N0} items?",
            Message = "Each one opens in its own app or window.",
            ConfirmText = "Open all",
            Items = items.Select(i => i.Name).ToList(),
        }) == DialogAnswer.Cancel) return;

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
            await AskAsync(new ConfirmDialog { Title = $"Open {windows:N0} folders?", Message = "The selection is spread across many folders. Each one opens its own window.", ConfirmText = "Open all" }) == DialogAnswer.Cancel) return;
        var existing = Selection.Where(i => i.ExistsLocally).Select(i => i.Entry.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = await ShellLauncher.RevealAsync(paths);
        failed.RemoveAll(p => !existing.Contains(p) && Directory.Exists(Path.GetDirectoryName(p)));
        if (failed.Count > 0) Notify(NoticeKind.Error, $"Couldn’t show {Count(failed.Count, "item", "items")}. The folder may no longer exist.", failed);
    }

    private async void PutOnClipboard(IEnumerable<ResultItem> items, bool cut)
    {
        var (paths, _) = PathRelations.RemoveNested(items.Where(i => i.ExistsLocally).Select(i => i.Entry.Value));
        if (await ClipboardService.SetFilesAsync(paths, cut) is var result and not ClipboardService.WriteResult.Done) { ExplainClipboard(result); return; }
        SyncCutState(cut ? paths : []);
        Notify(NoticeKind.Success, $"{Count(paths.Count, "file or folder", "files and folders")} {(cut ? "cut" : "copied")}. Paste in Explorer, or use “Paste files to…”.");
    }

    private async void CopyText(IEnumerable<string> lines, string one, string many)
    {
        var list = lines.ToList();
        var result = await ClipboardService.SetTextAsync(string.Join(Environment.NewLine, list));
        if (result == ClipboardService.WriteResult.Done) Notify(NoticeKind.Success, $"Copied {Count(list.Count, one, many)} as text.");
        else ExplainClipboard(result);
    }

    private void ExplainClipboard(ClipboardService.WriteResult result)
    {
        if (result == ClipboardService.WriteResult.Busy) ClipboardBusy();
        else if (result == ClipboardService.WriteResult.NotPrepared) Notify(NoticeKind.Error, "There isn’t enough memory to copy this. The clipboard is unchanged.");
        else if (result == ClipboardService.WriteResult.Lost) Notify(NoticeKind.Error, "Windows didn’t accept this, and the clipboard is now empty. Try again.");
        // "Changed": a later copy took its place.
    }

    public void ClipboardBusy() => Notify(NoticeKind.Error, "Another app is using the clipboard. Try again.");

    // ---------- Cut state ----------

    /// <summary>Called when any program changes the clipboard, so dimmed rows always match what is really cut.</summary>
    public async void OnClipboardChanged()
    {
        if (_cut.Count == 0 && (Items.Count == 0 || !ClipboardService.HasFiles)) return;
        if (await ClipboardService.ReadAsync() is not { } content) return; // busy: another change will follow
        SyncCutState(content.Files is { IsCut: true } files ? files.Paths : []);
    }

    private void SyncCutState(IEnumerable<string> paths)
    {
        var before = _cut;
        _cut = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (before.SetEquals(_cut)) return;
        MarkCutItems();
        // Leaving the clipboard usually means the files were pasted somewhere, so look again.
        RecheckUnder(before.Where(p => !_cut.Contains(p)));
    }

    private void MarkCutItems()
    {
        foreach (var item in Items) item.IsCut = _cut.Count > 0 && item.Entry.IsFileSystem && Covering(item.Entry.Value, _cut.Contains) is not null;
    }

    /// <summary>Called when the window regains focus: another program may be part-way through moving cut files.</summary>
    public void RefreshCutItems() => RecheckUnder(_cut);

    private void RecheckUnder(IEnumerable<string> paths)
    {
        if (Operation is not null) return; // the operation refreshes what it touched
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Count == 0) return;
        var affected = Items.Where(i => i.Entry.IsFileSystem && Covering(i.Entry.Value, set.Contains) is not null).ToList();
        if (affected.Count > 0) StartCheck(affected);
    }

    private async Task PasteFilesAsync(string? destination)
    {
        var content = await ClipboardService.ReadAsync();
        if (content is null) { ClipboardBusy(); return; }
        if (content.Files is not { } files)
        {
            Notify(NoticeKind.Info, "The clipboard has no files. Copy or cut files here or in Explorer first.");
            return;
        }
        if (destination is null)
        {
            destination = await AskFolderAsync(files.IsCut ? TransferKind.Move : TransferKind.Copy, files.Paths.Count, "from the clipboard");
            if (destination is null) return;
            if (files.IsCut && ClipboardService.Sequence != files.Sequence) { Notify(NoticeKind.Info, "The clipboard changed while you chose a folder, so nothing was moved."); return; }
        }
        var result = await TransferAsync(files.IsCut ? TransferKind.Move : TransferKind.Copy, files.Paths, destination);
        if (!files.IsCut || result is null || result.Moved.Count == 0) return; // nothing left its place, so the clipboard is still right
        var unmoved = result.Outcomes.Where(o => o.StillToMove).Select(o => o.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = files.Paths.Where(unmoved.Contains).ToList(); // in the order they were cut
        if (await ClipboardService.KeepOnlyCutAsync(files, remaining) == ClipboardService.WriteResult.Done)
        {
            SyncCutState(remaining);
            if (remaining.Count > 0 && Notification is { } n)
                Notification = n with { Details = [.. n.Details, $"{Count(remaining.Count, "item stays", "items stay")} cut on the clipboard, so you can paste again."] };
        }
        else OnClipboardChanged();
    }

    // ---------- Copy, move, delete, download ----------

    /// <param name="destination">Null asks for a folder.</param>
    public void CopyOrMoveTo(TransferKind kind, string? destination) => _ = TransferAsync(kind, LocalPaths(), destination);

    /// <returns>The folder, which exists, or null if the user cancelled. Cancelling changes nothing.</returns>
    private async Task<string?> AskFolderAsync(TransferKind kind, int count, string? origin = null)
    {
        var (verb, note) = kind switch
        {
            TransferKind.Move => ("Move", "They leave their present location."),
            TransferKind.Download => ("Download", "Downloaded files are never opened automatically."),
            _ => ("Copy", "The originals stay where they are."),
        };
        var what = kind == TransferKind.Download ? Count(count, "file", "files") : Count(count, "item", "items");
        var dialog = new FolderDialog($"{verb} {what}{(origin is null ? "" : " " + origin)} to", note, $"{verb} {what}", RecentDestinations, title => PickFolder(title));
        return await ShowAsync(dialog, dialog.Answer);
    }

    /// <returns>What happened, or null if nothing was started.</returns>
    public async Task<TransferResult?> TransferAsync(TransferKind kind, IReadOnlyList<string> sources, string? destination)
    {
        if (sources.Count == 0 || Operation is not null) return null;
        var (verb, done) = kind == TransferKind.Move ? ("Moving", "Moved") : ("Copying", "Copied");
        destination ??= await AskFolderAsync(kind, sources.Count);
        if (destination is null || Operation is not null) return null;

        TransferResult? result = null;
        await RunOperationAsync(verb, async operation =>
        {
            var ct = operation.Cancellation.Token;
            var plan = await Task.Run(() => TransferPlanner.PlanFiles(kind, sources, destination, ct)).WaitAsync(ct);
            if (!await TransferPlanner.ResolveConflictsAsync(plan, (c, n) => AskConflictAsync(c, n, plan, ct), ct) || !await AcceptOmissionsAsync(plan, ct))
            {
                Notify(NoticeKind.Info, $"Cancelled. Nothing was {done.ToLowerInvariant()}.");
                return;
            }
            result = await ShellFileOperations.TransferAsync(plan, operation.Report, ct);
            AfterFileOperation(result);
            if (result.Outcomes.Any(o => o.State == OutcomeState.Succeeded)) RememberDestination(destination);
            Summarise(result.Outcomes, done, " to " + FolderName(destination), destination);
        });
        return result;
    }

    private async Task DeleteAsync()
    {
        var paths = LocalPaths();
        var ignored = Selection.Count - paths.Count;
        if (await AskAsync(new ConfirmDialog
        {
            Title = $"Move {Count(paths.Count, "item", "items")} to the Recycle Bin?",
            Message = "Pathly will ask Windows to move the actual files and folders to the Recycle Bin. Anything that can’t be safely recycled is not deleted and stays where it is." +
                (ignored > 0 ? $" {Count(ignored, "selected entry isn’t", "selected entries aren’t")} on this PC and will be left alone." : ""),
            ConfirmText = "Move to Recycle Bin",
            IsDanger = true,
            Items = paths,
        }) != DialogAnswer.Confirm) return;

        await RunOperationAsync("Deleting", async operation =>
        {
            var outcomes = await ShellFileOperations.RecycleAsync(paths, operation.Report, operation.Cancellation.Token);
            AfterFileOperation(new TransferResult(outcomes.Select(o => o with { ResultPath = null }).ToList(), new Dictionary<string, string>()));
            Summarise(outcomes, "Moved", " to the Recycle Bin", null, "not deleted");
        });
    }

    public async Task DownloadAsync(string? destination)
    {
        var items = Selection.Where(i => i.IsDownloadable).ToList();
        if (items.Count == 0) return;
        destination ??= await AskFolderAsync(TransferKind.Download, items.Count);
        if (destination is null) return;
        await RunOperationAsync("Downloading", async operation =>
        {
            var ct = operation.Cancellation.Token;
            var sources = items.Select(i => new TransferSource(i.Entry.Url!.AbsoluteUri, i.Name, Size: i.Result.Size, Modified: i.Result.Modified));
            var plan = await Task.Run(() => TransferPlanner.PlanDownloads(sources, destination, ct)).WaitAsync(ct);
            if (!await TransferPlanner.ResolveConflictsAsync(plan, (c, n) => AskConflictAsync(c, n, plan, ct), ct))
            {
                Notify(NoticeKind.Info, "Cancelled. Nothing was downloaded.");
                return;
            }
            var outcomes = await _downloader.Value.DownloadAsync(plan, operation.Report, ct);
            AddDownloads(items, outcomes);
            if (outcomes.Any(o => o.State == OutcomeState.Succeeded)) RememberDestination(destination);
            Summarise(outcomes, "Downloaded", " to " + FolderName(destination), destination);
        });
    }

    /// <summary>Lists each downloaded file below its link and selects it, so local actions apply straight away.</summary>
    private void AddDownloads(List<ResultItem> links, List<ItemOutcome> outcomes)
    {
        var files = outcomes.Where(o => o.State == OutcomeState.Succeeded).ToLookup(o => o.Source, o => o.ResultPath!);
        var added = new List<ResultItem>();
        var next = new List<ResultItem>();
        var wanted = links.ToHashSet();
        var known = Items.ToDictionary(i => i.Entry.Key, StringComparer.Ordinal);
        foreach (var item in Items)
        {
            next.Add(item);
            if (!wanted.Contains(item)) continue;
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
        _appliedInput = InputText;
        if (_isSubmitting) _ = SubmitAsync(recheck: false);
        _sortVersion++;
        Items.ReplaceAll(next);
        StartCheck(added);
        SelectionRequested?.Invoke(added);
    }

    /// <summary>Brings the list in step with what actually happened on disk, including rows inside affected folders.</summary>
    private void AfterFileOperation(TransferResult result)
    {
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in result.Outcomes)
        {
            touched.Add(o.Source);
            if (o.ResultPath is not null) touched.Add(o.ResultPath);
        }
        foreach (var (from, to) in result.Moved) { touched.Add(from); touched.Add(to); }

        var relocated = new Dictionary<ResultItem, string>();
        var recheck = new List<ResultItem>();
        foreach (var item in Items)
        {
            if (!item.Entry.IsFileSystem) continue;
            var path = item.Entry.Value;
            if (Covering(path, result.Moved.ContainsKey) is { } root) relocated[item] = result.Moved[root] + path[root.Length..];
            else if (Covering(path, touched.Contains) is not null) recheck.Add(item);
        }
        if (result.Moved.Count > 0) _undo.ForEach(s => s.Moves.Add(result.Moved));
        Relocate(relocated, recheck);
    }

    /// <summary>Points rows at new paths, updates the input to match, and checks them there.</summary>
    private void Relocate(Dictionary<ResultItem, string> relocated, IEnumerable<ResultItem> alsoCheck)
    {
        var recheck = alsoCheck.Concat(relocated.Keys).ToHashSet();
        if (relocated.Count > 0)
        {
            var renames = relocated.ToDictionary(p => p.Key.Entry.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var (item, path) in relocated) item.MoveTo(path);
            RewriteInput(e => renames.GetValueOrDefault(e.Key) ?? e.Original);
            // The new path may already have been listed.
            var unique = Items.DistinctBy(i => i.Entry.Key).ToList();
            if (unique.Count != Items.Count)
            {
                foreach (var extra in Items.Except(unique).Where(i => i.Status == Availability.Checking)) { extra.CancelCheck(); _pending--; }
                recheck.IntersectWith(unique);
                _sortVersion++;
                Items.ReplaceAll(unique);
            }
        }
        StartCheck(Items.Where(recheck.Contains).ToList());
    }

    // ---------- Locate missing files ----------

    public async Task LocateAsync(IReadOnlyList<ResultItem> missing)
    {
        if (missing.Count == 0 || Dialog is not null) return;
        IReadOnlyList<string> Folders() => PickFolders("Choose folders or drives to search");
        if (Folders() is not { Count: > 0 } roots) return;
        var dialog = new LocateDialog(missing, Folders);
        Notification = null;
        Dialog = dialog;
        IReadOnlyList<LocateCandidate>? chosen;
        try
        {
            _ = dialog.SearchAsync(roots);
            chosen = await dialog.Answer;
        }
        finally { Dialog = null; }
        if (chosen is null || chosen.Count == 0) return;
        // Entries removed or changed in the meantime are left alone.
        var current = Items.ToHashSet();
        var relocated = chosen.Where(c => current.Contains(c.Group.Item)).ToDictionary(c => c.Group.Item, c => c.Path);
        var moves = relocated.ToDictionary(r => r.Key.Entry.Value, r => r.Value, StringComparer.OrdinalIgnoreCase);
        _undo.ForEach(s => s.Moves.Add(moves));
        Relocate(relocated, []);
        Notify(NoticeKind.Success, $"Updated {Count(relocated.Count, "entry", "entries")} to the location you chose. No files were changed.");
    }

    /// <returns>The path itself, or its nearest ancestor, that satisfies the condition.</returns>
    private static string? Covering(string path, Func<string, bool> condition)
    {
        for (var p = path; p is not null; p = Path.GetDirectoryName(p)) if (condition(p)) return p;
        return null;
    }

    private void Summarise(List<ItemOutcome> outcomes, string done, string where, string? openFolder, string failedWord = "failed")
    {
        int succeeded = outcomes.Count(o => o.State == OutcomeState.Succeeded), failed = outcomes.Count(o => o.State == OutcomeState.Failed),
            skipped = outcomes.Count(o => o.State == OutcomeState.Skipped), cancelled = outcomes.Count(o => o.State == OutcomeState.Cancelled);
        var text = succeeded > 0 ? $"{done} {Count(succeeded, "item", "items")}{where}" : $"Nothing was {done.ToLowerInvariant()}{where}";
        if (failed > 0) text += $"  ·  {failed:N0} {failedWord}";
        if (outcomes.Count(o => o.Omitted) is var omitted and > 0) text += $"  ·  {omitted:N0} incomplete";
        if (skipped > 0) text += $"  ·  {skipped:N0} skipped";
        if (cancelled > 0) text += $"  ·  {cancelled:N0} cancelled";
        var details = outcomes.Where(o => o.Message is not null).OrderByDescending(o => o.State == OutcomeState.Failed)
            .Select(o => $"{DisplayName(o.Source)} — {o.Message}").ToList();
        var kind = failed > 0 || outcomes.Any(o => o.Omitted || o.Reason == SkipReason.TargetChanged) ? succeeded > 0 ? NoticeKind.Partial : NoticeKind.Error : succeeded > 0 ? NoticeKind.Success : NoticeKind.Info;
        // After trouble, the useful next step is the items that still need attention; otherwise it is the result.
        var unfinished = outcomes.Where(o => o.State is OutcomeState.Failed or OutcomeState.Cancelled || o.Reason == SkipReason.TargetChanged).Select(o => o.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = unfinished.Count == 0 ? [] : Items.Where(i => unfinished.Contains(i.Entry.Url?.AbsoluteUri ?? i.Entry.Value)).ToList();
        if (rows.Count > 0) Notify(kind, text, details, $"Select unfinished ({rows.Count:N0})", () => { ResetFilters(); SelectionRequested?.Invoke(rows); });
        else if (succeeded > 0 && openFolder is not null) Notify(kind, text, details, "Open folder", () => _ = ShellLauncher.OpenAsync(openFolder));
        else Notify(kind, text, details);
    }

    private static string DisplayName(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host + uri.AbsolutePath : Path.GetFileName(source) is { Length: > 0 } n ? n : source;

    internal static string FolderName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;

    // ---------- Operation, dialog and shutdown plumbing ----------

    private async Task RunOperationAsync(string verb, Func<RunningOperation, Task> work)
    {
        if (Operation is not null) return;
        var operation = new RunningOperation(verb);
        var ended = _operationEnded = new TaskCompletionSource();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var ticks = 0;
        timer.Tick += (_, _) => { operation.Sample(); if (++ticks >= 3 && Dialog is null) operation.IsVisible = true; };
        Operation = operation;
        Notification = null;
        timer.Start();
        try { await work(operation); }
        catch (OperationCanceledException) { Notify(NoticeKind.Info, "Cancelled. Nothing was changed."); }
        catch (Exception e) { Notify(NoticeKind.Error, "The operation couldn’t be completed.", [e.Message]); }
        finally
        {
            timer.Stop();
            Operation = null;
            ended.SetResult();
        }
    }

    private async Task<DialogAnswer> AskAsync(ConfirmDialog dialog)
    {
        if (Dialog is not null) return DialogAnswer.Cancel;
        Dialog = dialog;
        try { return await dialog.Answer; }
        finally { Dialog = null; }
    }

    /// <summary>A question from a running operation. It waits for its turn, and goes away if the operation is cancelled.</summary>
    private async Task<T> AskDuringOperationAsync<T>(Dialog dialog, Task<T> answer, CancellationToken ct)
    {
        while (Dialog is not null) await Task.Delay(50, ct); // never takes away something the user has open
        ct.ThrowIfCancellationRequested();
        Dialog = dialog;
        using var dismissal = ct.Register(dialog.Dismiss);
        try { return await answer; }
        finally { Dialog = null; }
    }

    private Task<ConflictDecision?> AskConflictAsync(Conflict conflict, int remaining, TransferPlan plan, CancellationToken ct)
    {
        var dialog = new ConflictDialog(conflict, remaining, plan);
        return AskDuringOperationAsync(dialog, dialog.Answer, ct);
    }

    /// <summary>Says what a copy would leave out before it starts, not just afterwards.</summary>
    private async Task<bool> AcceptOmissionsAsync(TransferPlan plan, CancellationToken ct)
    {
        var omissions = plan.Omissions.ToList();
        if (omissions.Count == 0) return true;
        var dialog = new ConfirmDialog
        {
            Title = omissions.Count == 1 ? $"“{DisplayName(omissions[0].Path)}” can’t be copied completely" : $"{omissions.Count:N0} items can’t be copied completely",
            Message = (omissions.Count == 1 ? omissions[0].What + " " : "") + "Everything else is copied, and the originals aren’t changed.",
            ConfirmText = "Copy the rest",
            Items = omissions.Count == 1 ? [omissions[0].Path] : omissions.Select(o => $"{DisplayName(o.Path)}: {o.What}").ToList(),
        };
        return await AskDuringOperationAsync(dialog, dialog.Answer, ct) == DialogAnswer.Confirm;
    }

    /// <summary>Escape: dismisses the most immediate thing.</summary>
    /// <returns>False if there was nothing to dismiss.</returns>
    public bool Escape()
    {
        if (Dialog is not null) Dialog.Dismiss();
        else if (Operation is not null) CancelOperation.Execute(null);
        else if (IsChecking) StopChecking();
        else if (HasItems && IsInputOpen) IsInputOpen = false;
        else if (Notification is not null) Notification = null;
        else return false;
        return true;
    }

    /// <returns>True when it is safe to close now.</returns>
    public async Task<bool> PrepareToCloseAsync()
    {
        if (Dialog is { } open)
        {
            open.Dismiss();
            while (Dialog == open) await Task.Delay(10);
            // If it was a question from an operation, dismissing it ended that operation before anything was changed.
            if (Operation is not null) await Task.WhenAny(_operationEnded!.Task, Task.Delay(500));
        }
        if (Operation is { } running)
        {
            var close = await AskAsync(new ConfirmDialog
            {
                Title = "Stop and close?",
                Message = "A file operation is still running. Items already finished stay as they are.",
                ConfirmText = "Stop and close",
                CancelText = "Keep going",
            }) == DialogAnswer.Confirm;
            if (!close) return false;
            running.Cancellation.Cancel();
            await _operationEnded!.Task;
        }
        StopChecking();
        return true;
    }
}
