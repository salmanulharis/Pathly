using Pathly.Core.Input;
using Pathly.Services;

namespace Pathly.ViewModels;

/// <summary>Undo for the list, the base folder, and the dialogs that bring paths in or explain one.</summary>
public sealed partial class MainViewModel
{
    public Command UndoList { get; private set; } = null!;
    public Command ChooseBase { get; private set; } = null!;
    public Command ClearBase { get; private set; } = null!;
    public Command ExtractPaths { get; private set; } = null!;
    public Command ShowDetails { get; private set; } = null!;

    private void CreateToolCommands()
    {
        UndoList = Add(new(UndoLastChange, () => _undo.Count > 0));
        ChooseBase = new(() => _ = ChooseBaseAsync());
        ClearBase = Add(new(() => SetBase(null), () => HasBase));
        ExtractPaths = new(() => _ = ExtractAsync());
        ShowDetails = Add(new(() => _ = ShowDetailsAsync(), () => Selection.Count == 1));
    }

    private async Task<T?> ShowAsync<T>(Dialog dialog, Task<T> answer)
    {
        if (Dialog is not null) return default;
        Dialog = dialog;
        try { return await answer; }
        finally { Dialog = null; }
    }

    // ---------- Undo ----------

    internal const int MaxUndoSteps = 20, MaxUndoRows = 100_000, MaxOlderUndoRows = 25_000;

    /// <summary>The list as it was. Results aren’t kept: everything brought back is checked again.</summary>
    private sealed record Snapshot(string What, string Input, string? BaseFolder, PathEntry[] Rows)
    {
        /// <summary>Which files and folders were moved since, and where to, so undoing never brings back an outdated location. Also covers what had already left the list.</summary>
        public List<IReadOnlyDictionary<string, string>> Moves { get; } = [];
    }

    private readonly List<Snapshot> _undo = [];
    public string UndoText => _undo.Count > 0 ? $"Undo “{_undo[^1].What}”" : "Undo list change";
    internal int UndoSteps => _undo.Count;

    /// <summary>Kept in memory only, and forgotten when Pathly closes.</summary>
    /// <returns>False if the list is too large to keep.</returns>
    private bool RememberList(string what, string input)
    {
        if (Items.Count == 0 && string.IsNullOrWhiteSpace(input)) return false;
        _undo.Add(new Snapshot(what, input, BaseFolder, Items.Select(i => i.Entry).ToArray()));
        // The latest step is what people want back, so it may be large. Older ones share a smaller allowance.
        while (_undo.Count > MaxUndoSteps || (_undo.Count > 1 && _undo.Sum(s => s.Rows.Length) > MaxOlderUndoRows) || (_undo.Count == 1 && _undo[0].Rows.Length > MaxUndoRows)) _undo.RemoveAt(0);
        RaiseUndo();
        return _undo.Count > 0;
    }

    private void RaiseUndo() { Raise(nameof(UndoText)); UndoList.Refresh(); }

    private void NotifyUndoable(string text, bool canUndo) =>
        Notify(NoticeKind.Info, text, null, canUndo ? "Undo" : null, canUndo ? UndoLastChange : null);

    /// <summary>Brings back what left the list. Anything added since stays, so undoing never loses an entry either.</summary>
    private void UndoLastChange()
    {
        if (_undo.Count == 0) return;
        var then = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        var (input, rows) = (then.Input, then.Rows);
        void Follow(string? baseFolder)
        {
            foreach (var moves in then.Moves)
            {
                string? NewPath(PathEntry e) => e.IsFileSystem && Covering(e.Value, moves.ContainsKey) is { } root ? moves[root] + e.Value[root.Length..] : null;
                input = InputParser.Rewrite(input, e => NewPath(e) ?? e.Original, baseFolder);
                rows = rows.Select(r => NewPath(r) is { } path ? InputParser.FromPath(path) : r).ToArray();
            }
        }
        Follow(then.BaseFolder);
        if (then.BaseFolder != BaseFolder)
        {
            // Relative paths follow the base folder in use now, like the ones that stayed in the list.
            rows = rows.Select(r => r.IsRelative || r.NeedsBase ? InputParser.ParseEntry(r.Original, BaseFolder) : r).ToArray();
            Follow(BaseFolder);
        }

        var present = Items.ToDictionary(i => i.Entry.Key, StringComparer.Ordinal);
        var list = new List<ResultItem>(rows.Length);
        var restored = new List<ResultItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in rows)
        {
            if (!seen.Add(entry.Key)) continue;
            if (!present.Remove(entry.Key, out var row))
            {
                row = new ResultItem(entry);
                restored.Add(row);
            }
            list.Add(row);
        }
        var added = present.Values.ToHashSet();
        list.AddRange(Items.Where(added.Contains));
        var extra = string.IsNullOrWhiteSpace(InputText) ? "" : InputParser.Rewrite(InputText, e => seen.Contains(e.Key) ? null : e.Original, BaseFolder);

        ResetFilters(refreshView: false);
        // Quietly: the text box would lay out every line only to be collapsed a moment later.
        SetInputQuietly(extra.Length == 0 ? input : input.TrimEnd() + Environment.NewLine + extra);
        _appliedInput = InputText;
        _sortVersion++;
        Items.ReplaceAll(list);
        if (_isSubmitting) _ = SubmitAsync(recheck: false);
        if (list.Count > 0 && CollapsesAfterSubmit) _isInputOpen = false;
        Raise(nameof(IsInputOpen));
        RaiseInputState();
        RaiseUndo();
        if (_cut.Count > 0) MarkCutItems();
        // The disk may have changed since they were last looked at.
        StartCheck(restored);
        Notify(NoticeKind.Info, restored.Count > 0 ? $"Brought back {Count(restored.Count, "entry", "entries")}. This changes the list only, not files." : "Brought back the previous text.");
    }

    // ---------- Base folder ----------

    private string? _baseFolder;
    /// <summary>Where relative paths start. Chosen by the user, for this session only.</summary>
    public string? BaseFolder { get => _baseFolder; private set { if (Set(ref _baseFolder, value)) { Raise(nameof(HasBase)); Raise(nameof(HasCollapsedBase)); } } }
    public bool HasBase => BaseFolder is not null;
    public bool HasCollapsedBase => HasBase && IsInputCollapsed;

    internal void SetBase(string? folder)
    {
        if (folder == BaseFolder) return;
        BaseFolder = folder;
        ClearBase.Refresh();
        // Entries that aren't relative keep their rows and results; the others are resolved again and checked.
        if (Items.Count > 0 || _isSubmitting) { _baseChanged = true; _ = SubmitAsync(recheck: false); }
    }

    private async Task ChooseBaseAsync()
    {
        var dialog = new FolderDialog("Base folder for relative paths", "Entries such as src\\app.js are looked up in this folder. Full paths and links stay as they are.", "Use this folder", HasBase ? [BaseFolder!] : [], title => PickFolder(title));
        if (await ShowAsync(dialog, dialog.Answer) is { } folder) SetBase(folder);
    }

    // ---------- Extract and details ----------

    /// <param name="text">Null starts with the clipboard's text.</param>
    internal async Task ExtractAsync(string? text = null)
    {
        if (Dialog is not null) return;
        var dialog = new ExtractDialog(text ?? (await ClipboardService.ReadAsync())?.Text ?? "");
        if (await ShowAsync(dialog, dialog.Answer) is { Count: > 0 } paths) _ = AddLines(paths, alwaysCheck: true);
    }

    private async Task ShowDetailsAsync()
    {
        if (Selection is not [{ } item] || Dialog is not null) return;
        var dialog = new DetailsDialog(item, () => StartCheck([item]), RevealAsync);
        Dialog = dialog;
        try { await dialog.Closed; }
        finally { Dialog = null; }
    }
}
