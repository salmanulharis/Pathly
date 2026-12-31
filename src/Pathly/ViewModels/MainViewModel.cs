using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Threading;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Core.Operations;
using Pathly.Services;

namespace Pathly.ViewModels;

public enum ResultFilter { All, Files, Folders, Online, Missing, Issues }
public enum SortColumn { None, Name, Location, Status, Size, Modified }

public sealed class FilterOption(ResultFilter filter, string label, Action<ResultFilter> select) : Observable
{
    private int _count;
    private bool _isActive = filter == ResultFilter.All;
    public ResultFilter Filter => filter;
    public string Label => label;
    public int Count { get => _count; set => Set(ref _count, value); }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public Command Select => new(() => select(filter));
}

/// <summary>Input, checking, filtering and selection. File operations, lists and preferences are in the other parts.</summary>
public sealed partial class MainViewModel : Observable
{
    // Created on first use: loading the network stack would slow every launch.
    private static readonly Lazy<HttpClient> Http = new(PathlyHttp.CreateClient);
    private readonly Lazy<AvailabilityChecker> _checker = new(() => new AvailabilityChecker(Http.Value));
    private readonly Lazy<Downloader> _downloader = new(() => new Downloader(Http.Value));
    private readonly ConcurrentQueue<(ResultItem Item, int Id, CheckResult Result)> _arrived = new();
    private readonly DispatcherTimer _drain = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private CancellationTokenSource _checkCancellation = new();
    private string _inputText = "", _searchText = "", _inputHint = "";
    private int _pending, _checkTotal, _duplicates, _submission;
    private string _appliedInput = ""; // the text the list was made from
    private bool _baseChanged;
    private bool _isSubmitting, _recheckOnSubmit, _isInputOpen, _isCompact, _editorIsStale;
    private ResultFilter _filter;

    public MainViewModel(Settings settings)
    {
        Settings = settings;
        View = new ListCollectionView(Items) { Filter = o => Matches((ResultItem)o) };
        Filters =
        [
            new(ResultFilter.All, "All", SetFilter), new(ResultFilter.Files, "Files", SetFilter), new(ResultFilter.Folders, "Folders", SetFilter),
            new(ResultFilter.Online, "Online", SetFilter), new(ResultFilter.Missing, "Missing", SetFilter), new(ResultFilter.Issues, "Issues", SetFilter),
        ];
        _drain.Tick += (_, _) => Drain();
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshView(); };

        Check = Add(new(() => _ = SubmitAsync(recheck: true), () => !string.IsNullOrWhiteSpace(InputText) && !IsChecking));
        StopCheck = Add(new(StopChecking, () => IsChecking));
        Clear = Add(new(ClearAll, () => InputText.Length > 0 || Items.Count > 0));
        Paste = new(PasteFromClipboard);
        ExpandInput = new(() => IsInputOpen = true);
        CollapseInput = Add(new(() => IsInputOpen = false, () => Items.Count > 0));
        ClearFilters = new(() => { SearchText = ""; _searchDelay.Stop(); if (_filter == ResultFilter.All) RefreshView(); else SetFilter(ResultFilter.All); });
        CreateListCommands();
        CreateOperationCommands();
        CreateToolCommands();
        InitialisePreferences();
        UpdateHint();
    }

    private readonly List<Command> _commands = [];
    private Command Add(Command command) { _commands.Add(command); return command; }
    private void RefreshCommands() => _commands.ForEach(c => c.Refresh());

    public Settings Settings { get; }
    public BulkCollection<ResultItem> Items { get; } = [];
    public ListCollectionView View { get; }
    public IReadOnlyList<FilterOption> Filters { get; }
    public IReadOnlyList<ResultItem> Selection { get; private set; } = [];

    /// <summary>Asks the window to change the list selection.</summary>
    public event Action<IReadOnlyList<ResultItem>>? SelectionRequested;

    public Command Check { get; }
    public Command StopCheck { get; }
    public Command Clear { get; }
    public Command Paste { get; }
    public Command ExpandInput { get; }
    public Command CollapseInput { get; }
    public Command ClearFilters { get; }

    /// <summary>The complete input. It stays here while collapsed, so the text box never has to lay out thousands of lines.</summary>
    public string InputText
    {
        get => _inputText;
        private set
        {
            if (!Set(ref _inputText, value)) return;
            _duplicates = 0;
            UpdateHint();
            Check.Refresh();
            Clear.Refresh();
            Raise(nameof(EditorText));
        }
    }

    /// <summary>What the text box shows: the complete input while it is open, otherwise nothing.</summary>
    public string EditorText
    {
        get => IsEditorVisible ? InputText : "";
        // While a paste is being read the box still shows the old text, which must not replace the new.
        set { if (IsEditorVisible && !_editorIsStale) InputText = value; }
    }

    public bool IsInputOpen
    {
        get => _isInputOpen;
        set { if (Set(ref _isInputOpen, value)) RaiseInputState(); }
    }

    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => !HasItems;
    /// <summary>With no results the editor is the main content; with results it is open only on request.</summary>
    public bool IsEditorVisible => !HasItems || IsInputOpen;
    public bool IsInputCollapsed => !IsEditorVisible;

    private void RaiseInputState()
    {
        _editorIsStale = false;
        Raise(nameof(HasItems));
        Raise(nameof(IsEmpty));
        Raise(nameof(IsEditorVisible));
        Raise(nameof(IsInputCollapsed));
        Raise(nameof(HasCollapsedBase));
        Raise(nameof(EditorText));
        UpdateHint();
    }

    public string InputHint { get => _inputHint; private set => Set(ref _inputHint, value); }
    public string PathCountText => Count(Items.Count, "path", "paths");
    public bool IsChecking => _pending > 0 || _isSubmitting;
    public bool IsNotChecking => !IsChecking;
    public double CheckPercent => _checkTotal == 0 ? 0 : 100.0 * (_checkTotal - _pending) / _checkTotal;
    public bool HasVisibleResults => !HasItems || View.Count > 0;
    /// <summary>Set by the window when there isn't room for button labels.</summary>
    public bool IsCompact { get => _isCompact; set { if (Set(ref _isCompact, value)) Raise(nameof(ShowLabels)); } }
    public bool ShowLabels => !IsCompact;

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) { _searchDelay.Stop(); _searchDelay.Start(); } }
    }

    // ---------- Input ----------

    /// <summary>Adds the clipboard's paths, or the paths of files copied in Explorer, to the list. Never moves or copies files.</summary>
    private async void PasteFromClipboard()
    {
        var content = await ClipboardService.ReadAsync();
        if (content is null) ClipboardBusy();
        else if (content.Files is { } files) _ = AddLines(files.Paths);
        else if (!string.IsNullOrWhiteSpace(content.Text)) _ = AddLines([content.Text.Trim('\r', '\n')]);
        else Notify(NoticeKind.Info, "The clipboard has no paths to paste.");
    }

    /// <summary>Appends lines to the input and, if the user wants that, checks what is new.</summary>
    /// <returns>Completes when the list shows them; checking continues.</returns>
    public Task AddLines(IEnumerable<string> lines, bool alwaysCheck = false)
    {
        var added = string.Join(Environment.NewLine, lines);
        var current = InputText.AsSpan().TrimEnd();
        var text = current.Length > 0 ? string.Concat(current, Environment.NewLine, added) : added;
        if (alwaysCheck || CheckAfterPaste)
        {
            // Skip the text box: it would lay out every line only to be collapsed a moment later.
            SetInputQuietly(text);
            return SubmitAsync(recheck: false);
        }
        else
        {
            InputText = text;
            IsInputOpen = true;
            return Task.CompletedTask;
        }
    }

    private void SetInputQuietly(string text)
    {
        if (IsEditorVisible && !CollapsesAfterSubmit) { InputText = text; return; }
        _inputText = text;
        _editorIsStale = IsEditorVisible;
        _duplicates = 0;
        Clear.Refresh();
    }

    private bool CollapsesAfterSubmit => Settings.CollapseInput;

    /// <summary>
    /// Makes the results mirror the input, keeping existing rows for entries that are still there. Parsing runs in the
    /// background; if another submission, a clear or a removal happens meanwhile, the older one is dropped.
    /// </summary>
    public async Task SubmitAsync(bool recheck)
    {
        var submission = ++_submission;
        _recheckOnSubmit |= recheck;
        var text = InputText;
        _isSubmitting = true;
        RaiseChecking();
        var baseFolder = BaseFolder;
        var parsed = await Task.Run(() => InputParser.Parse(text, baseFolder));
        if (submission != _submission) return;
        _isSubmitting = false;
        recheck = _recheckOnSubmit;
        _recheckOnSubmit = false;

        var existing = new Dictionary<string, ResultItem>(Items.Count, StringComparer.Ordinal);
        foreach (var item in Items) existing[item.Entry.Key] = item;
        var next = new List<ResultItem>(parsed.Entries.Count);
        int kept = 0, needBase = 0;
        foreach (var entry in parsed.Entries)
        {
            if (existing.GetValueOrDefault(entry.Key) is { } row) { row.Adopt(entry); kept++; }
            else { row = new ResultItem(entry); if (entry.NeedsBase) needBase++; }
            next.Add(row);
        }
        var changed = !next.SequenceEqual(Items);
        var removed = Items.Count - kept;
        var canUndo = removed > 0 && !_baseChanged && RememberList("Edit list", _appliedInput);
        if (changed)
        {
            _sortVersion++;
            ResetFilters(refreshView: false);
            Items.ReplaceAll(next);
        }
        _duplicates = parsed.DuplicateCount;
        if (next.Count > 0 && CollapsesAfterSubmit) _isInputOpen = false;
        else if (changed && next.Count > 0) _isInputOpen = true;
        Raise(nameof(IsInputOpen));
        RaiseInputState();
        if (_cut.Count > 0) MarkCutItems();
        if (needBase > 0) Notify(NoticeKind.Info, $"{Count(needBase, "relative path needs", "relative paths need")} a base folder.", null, "Choose base folder…", () => _ = ChooseBaseAsync());
        else if (removed > 0 && !_baseChanged) NotifyUndoable($"{Count(removed, "entry", "entries")} left the list with your edit.", canUndo);
        _baseChanged = false;
        _appliedInput = text;
        StartCheck(recheck ? next : next.Where(i => i.Status == Availability.NotChecked));
    }

    private void ResetFilters(bool refreshView = true)
    {
        _searchDelay.Stop();
        if (Set(ref _searchText, "", nameof(SearchText)) | _filter != ResultFilter.All)
        {
            _filter = ResultFilter.All;
            foreach (var option in Filters) option.IsActive = option.Filter == ResultFilter.All;
            if (refreshView) RefreshView();
        }
    }

    private void ClearAll()
    {
        var count = Items.Count;
        var canUndo = RememberList("Clear", InputText);
        CancelSubmission();
        StopChecking();
        _sortVersion++;
        ResetFilters(refreshView: false);
        Items.ReplaceAll([]);
        InputText = "";
        _appliedInput = "";
        _isInputOpen = false;
        if (count > 0) NotifyUndoable($"Cleared {Count(count, "entry", "entries")}. Files weren’t touched.", canUndo); else Notification = null;
        RaiseInputState();
        UpdateSummary();
    }

    private void CancelSubmission()
    {
        _submission++;
        _isSubmitting = false;
        _recheckOnSubmit = false;
    }

    /// <summary>Keeps the input in step after results were removed or moved.</summary>
    private void RewriteInput(Func<PathEntry, string?> map)
    {
        InputText = InputParser.Rewrite(InputText, map, BaseFolder);
        _appliedInput = InputText;
        if (_isSubmitting) _ = SubmitAsync(recheck: false); // the running one was reading the old text
    }

    private void RemoveFromList(IEnumerable<ResultItem> items)
    {
        var gone = items.ToHashSet();
        if (gone.Count == 0) return;
        var canUndo = RememberList("Remove from list", InputText);
        var keys = gone.Select(i => i.Entry.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var item in gone.Where(i => i.Status == Availability.Checking)) { item.CancelCheck(); _pending--; }
        _sortVersion++;
        Items.ReplaceAll(Items.Where(i => !gone.Contains(i)).ToList());
        RewriteInput(e => keys.Contains(e.Key) ? null : e.Original);
        RaiseInputState();
        UpdateSummary();
        NotifyUndoable($"Removed {Count(gone.Count, "entry", "entries")} from the list. Files weren’t touched.", canUndo);
    }

    // ---------- Checking ----------

    public void StartCheck(IEnumerable<ResultItem> items)
    {
        var batch = items.ToList();
        if (_pending == 0) _checkTotal = 0;
        var ids = new int[batch.Count];
        var silent = batch.Count > 1;
        for (var i = 0; i < batch.Count; i++)
        {
            if (batch[i].Status != Availability.Checking) { _pending++; _checkTotal++; }
            ids[i] = silent ? batch[i].BeginCheckSilent() : batch[i].BeginCheck();
        }
        if (silent) View.Refresh();
        if (batch.Count > 0)
        {
            var entries = batch.Select(i => i.Entry).ToList();
            _ = RunCheckAsync(entries, (i, result) => _arrived.Enqueue((batch[i], ids[i], result)), _checkCancellation.Token);
            _drain.Start();
        }
        UpdateSummary();
    }

    private async Task RunCheckAsync(List<PathEntry> entries, Action<int, CheckResult> onResult, CancellationToken ct)
    {
        try { await _checker.Value.CheckAsync(entries, onResult, ct); }
        catch (OperationCanceledException) { }
    }

    private void Drain()
    {
        var any = false;
        // Stops after a few milliseconds even if more is waiting, so input is never held up.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 12 && _arrived.TryDequeue(out var arrived))
        {
            if (arrived.Item.CheckId != arrived.Id || arrived.Item.Status != Availability.Checking) continue;
            arrived.Item.Apply(arrived.Result);
            _pending--;
            any = true;
        }
        var finished = _pending == 0;
        if (finished)
        {
            _drain.Stop();
            if (_sort != SortColumn.None) _ = ApplySortAsync();
            else if (_filter != ResultFilter.All || SearchText.Length > 0) RefreshView();
        }
        if (any || finished) UpdateSummary();
        if (any && finished) SuggestLocating();
    }

    private void SuggestLocating()
    {
        if (Notification is { ActionText: not null } or { Kind: NoticeKind.Error or NoticeKind.Partial } || Operation is not null || Items.Count < 2 || !Items.All(i => i.IsMissingFile)) return;
        Notify(NoticeKind.Info, $"None of these {Items.Count:N0} files were found. They may have been moved.", null, "Locate files…",
            () => _ = LocateAsync(Items.Where(i => i.IsMissingFile).ToList()));
    }

    public void StopChecking()
    {
        _checkCancellation.Cancel();
        _checkCancellation = new CancellationTokenSource();
        foreach (var item in Items) if (item.Status == Availability.Checking) item.CancelCheck();
        _pending = 0;
        UpdateSummary();
    }

    private void RaiseChecking()
    {
        Raise(nameof(IsChecking));
        Raise(nameof(IsNotChecking));
        Raise(nameof(CheckPercent));
        Check.Refresh();
        StopCheck.Refresh();
        UpdateHint();
    }

    // ---------- Filtering, sorting and selection ----------

    private SortColumn _sort;
    private int _sortVersion;
    public SortColumn Sort => _sort;
    public bool SortDescending { get; private set; }

    public async void SortBy(SortColumn column)
    {
        // Third click returns to the order the paths were entered in.
        if (_sort != column) (_sort, SortDescending) = (column, false);
        else if (!SortDescending) SortDescending = true;
        else (_sort, SortDescending) = (SortColumn.None, false);
        Raise(nameof(Sort));
        Raise(nameof(SortDescending));

        if (_sort == SortColumn.None) { _sortVersion++; View.CustomSort = null; }
        else await ApplySortAsync();
    }

    private async Task ApplySortAsync()
    {
        if (_sort == SortColumn.None || Items.Count == 0) return;
        var version = ++_sortVersion;
        var column = _sort;
        var descending = SortDescending;

        var count = Items.Count;
        var items = new ResultItem[count];
        var keys = new SortKey[count];
        for (var i = 0; i < count; i++)
        {
            var item = Items[i];
            items[i] = item;
            keys[i] = new SortKey(item.Status, item.Result.Size, item.Result.Modified, item.Name, item.Location, item.FullText);
        }

        try
        {
            await Task.Run(() => Array.Sort(keys, items, new KeyComparer(column, descending)));
        }
        catch
        {
            if (version == _sortVersion) RefreshView();
            return;
        }

        if (version != _sortVersion) return;
        var order = new Dictionary<ResultItem, int>(count);
        for (var i = 0; i < count; i++) order[items[i]] = i;
        View.CustomSort = new PrecomputedComparer(order);
        Raise(nameof(HasVisibleResults));
        UpdateScope();
        RefreshCommands();
    }

    private void SetFilter(ResultFilter filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        foreach (var option in Filters) option.IsActive = option.Filter == filter;
        RefreshView();
    }

    private void RefreshView()
    {
        View.Refresh(); // hidden rows leave the selection, so actions never apply to something the user can't see
        Raise(nameof(HasVisibleResults));
        UpdateScope();
        RefreshCommands();
    }

    private bool Matches(ResultItem item) =>
        (_filter == ResultFilter.All || GroupOf(item) == _filter) &&
        (SearchText.Length == 0 || item.FullText.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
         item.Name.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private static ResultFilter GroupOf(ResultItem item) => item.Status switch
    {
        Availability.Found => ResultFilter.Files,
        Availability.Folder => ResultFilter.Folders,
        Availability.Online => ResultFilter.Online,
        Availability.Missing => ResultFilter.Missing,
        Availability.Checking or Availability.NotChecked => ResultFilter.All,
        _ => ResultFilter.Issues,
    };

    public void SetSelection(IReadOnlyList<ResultItem> selection)
    {
        Selection = selection;
        UpdateSelection();
    }

    private void UpdateSummary()
    {
        var counts = new int[6];
        foreach (var item in Items) if (GroupOf(item) is var g and not ResultFilter.All) counts[(int)g]++;
        counts[0] = Items.Count;
        foreach (var option in Filters) option.Count = counts[(int)option.Filter];
        Raise(nameof(HasVisibleResults));
        Raise(nameof(PathCountText));
        UpdateScope();
        RaiseChecking();
        UpdateSelection();
    }

    private void UpdateHint()
    {
        var parts = new List<string>();
        if (_isSubmitting && _pending == 0) parts.Add("Reading paths…");
        else if (_pending > 0) parts.Add($"Checking {_checkTotal - _pending:N0} of {_checkTotal:N0}");
        else if (Items.Count > 0) parts.Add(Count(Items.Count, "path", "paths"));
        if (_duplicates > 0) parts.Add(Count(_duplicates, "duplicate", "duplicates") + " skipped");
        InputHint = string.Join("  ·  ", parts);
    }

    internal static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    private readonly record struct SortKey(Availability Status, long? Size, DateTime? Modified, string Name, string Location, string FullText);

    private sealed class KeyComparer(SortColumn column, bool descending) : IComparer<SortKey>
    {
        public int Compare(SortKey x, SortKey y)
        {
            var order = column switch
            {
                SortColumn.Name => StrCmpLogicalW(x.Name, y.Name),
                SortColumn.Location => StrCmpLogicalW(x.Location, y.Location),
                SortColumn.Status => x.Status.CompareTo(y.Status),
                SortColumn.Size => Nullable.Compare(x.Size, y.Size),
                _ => Nullable.Compare(x.Modified, y.Modified),
            };
            if (order == 0) return StrCmpLogicalW(x.FullText, y.FullText);
            return descending ? -order : order;
        }

        [DllImport("shlwapi", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string a, string b);
    }

    private sealed class PrecomputedComparer(Dictionary<ResultItem, int> order) : System.Collections.IComparer
    {
        public int Compare(object? a, object? b) =>
            order.GetValueOrDefault((ResultItem)a!, int.MaxValue).CompareTo(order.GetValueOrDefault((ResultItem)b!, int.MaxValue));
    }
}
