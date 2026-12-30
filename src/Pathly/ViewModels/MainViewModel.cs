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
    public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(IsVisible)); } }
    public bool IsActive { get => _isActive; set { if (Set(ref _isActive, value)) Raise(nameof(IsVisible)); } }
    public bool IsVisible => Filter == ResultFilter.All || Count > 0 || IsActive;
    public Command Select => new(() => select(filter));
}

/// <summary>Input, checking, filtering and selection. File operations live in MainViewModel.Operations.cs.</summary>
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
    private int _pending, _checkTotal, _duplicates;
    private ResultFilter _filter;
    private bool _isCompact;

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

        Check = Add(new(() => SyncFromInput(recheck: true), () => InputText.Length > 0 && !IsChecking));
        StopCheck = Add(new(StopChecking, () => IsChecking));
        Clear = Add(new(ClearAll, () => InputText.Length > 0 || Items.Count > 0));
        Paste = new(PasteFromClipboard);
        RecheckAll = Add(new(() => StartCheck(Items), () => Items.Count > 0));
        RecheckSelected = Add(new(() => StartCheck(Selection), () => Selection.Count > 0));
        RemoveSelected = Add(new(RemoveFromList, () => Selection.Count > 0));
        SelectAvailable = Add(new(() => SelectionRequested?.Invoke(View.Cast<ResultItem>().Where(i => i.ExistsLocally || i.IsDownloadable).ToList()),
            () => Items.Any(i => i.ExistsLocally || i.IsDownloadable)));
        CreateOperationCommands();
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
    public Command RecheckAll { get; }
    public Command RecheckSelected { get; }
    public Command RemoveSelected { get; }
    public Command SelectAvailable { get; }

    public string InputText
    {
        get => _inputText;
        set
        {
            if (!Set(ref _inputText, value)) return;
            _duplicates = 0;
            UpdateHint();
            Check.Refresh();
            Clear.Refresh();
        }
    }

    public string InputHint { get => _inputHint; private set => Set(ref _inputHint, value); }
    public bool HasItems => Items.Count > 0;
    public bool IsChecking => _pending > 0;
    public double CheckPercent => _checkTotal == 0 ? 0 : 100.0 * (_checkTotal - _pending) / _checkTotal;
    public bool HasSelection => Selection.Count > 0;
    public bool HasVisibleResults => !HasItems || View.Count > 0;
    /// <summary>Set by the window when there isn't room for button labels.</summary>
    public bool IsCompact { get => _isCompact; set { if (Set(ref _isCompact, value)) Raise(nameof(ShowLabels)); } }
    public bool ShowLabels => !IsCompact;

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) { _searchDelay.Stop(); _searchDelay.Start(); } }
    }

    public AppTheme Theme
    {
        get => Settings.Theme;
        set { if (Settings.Theme == value) return; Settings.Theme = value; ThemeService.Apply(value); Settings.Save(); Raise(null); }
    }

    public bool CheckAfterPaste
    {
        get => Settings.CheckAfterPaste;
        set { Settings.CheckAfterPaste = value; Settings.Save(); Raise(); }
    }

    // ---------- Input ----------

    private void PasteFromClipboard()
    {
        if (ClipboardService.GetFiles() is { } files) AddLines(files.Paths);
        else if (ClipboardService.GetText() is { } text && !string.IsNullOrWhiteSpace(text)) AddLines([text.Trim('\r', '\n')]);
        else Notify(NoticeKind.Info, "The clipboard has no paths to paste.");
    }

    /// <summary>Appends dropped or pasted lines to the input and checks what is new.</summary>
    public void AddLines(IEnumerable<string> lines)
    {
        var added = string.Join(Environment.NewLine, lines);
        InputText = InputText.TrimEnd() is { Length: > 0 } current ? current + Environment.NewLine + added : added;
        if (CheckAfterPaste) SyncFromInput(recheck: false);
    }

    /// <summary>Makes the results mirror the input box, keeping existing rows for entries that are still there.</summary>
    public void SyncFromInput(bool recheck)
    {
        var parsed = InputParser.Parse(InputText);
        var existing = Items.ToDictionary(i => i.Entry.Key, StringComparer.Ordinal);
        var next = parsed.Entries.Select(e => existing.GetValueOrDefault(e.Key) ?? new ResultItem(e)).ToList();
        if (!next.SequenceEqual(Items))
        {
            SetFilter(ResultFilter.All);
            SearchText = "";
            Items.ReplaceAll(next);
        }
        _duplicates = parsed.DuplicateCount;
        StartCheck(recheck ? next : next.Where(i => i.Status == Availability.NotChecked).ToList());
    }

    private void ClearAll()
    {
        StopChecking();
        InputText = "";
        SearchText = "";
        Items.ReplaceAll([]);
        SetFilter(ResultFilter.All);
        Notification = null;
        UpdateSummary();
    }

    private void RemoveFromList()
    {
        var gone = Selection.ToHashSet();
        var keys = gone.Select(i => i.Entry.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var item in gone.Where(i => i.Status == Availability.Checking)) { item.CancelCheck(); _pending--; }
        InputText = InputParser.Rewrite(InputText, e => keys.Contains(e.Key) ? null : e.Original);
        Items.ReplaceAll(Items.Where(i => !gone.Contains(i)).ToList());
        UpdateSummary();
        Notify(NoticeKind.Info, $"Removed {Count(gone.Count, "entry", "entries")} from the list. Files weren’t touched.");
    }

    // ---------- Checking ----------

    public void StartCheck(IEnumerable<ResultItem> items)
    {
        var batch = items.ToList();
        if (_pending == 0) _checkTotal = 0;
        var ids = new int[batch.Count];
        for (var i = 0; i < batch.Count; i++)
        {
            if (batch[i].Status != Availability.Checking) { _pending++; _checkTotal++; }
            ids[i] = batch[i].BeginCheck();
        }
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
        for (var budget = 4000; budget > 0 && _arrived.TryDequeue(out var arrived); budget--)
        {
            if (arrived.Item.CheckId != arrived.Id || arrived.Item.Status != Availability.Checking) continue;
            arrived.Item.Apply(arrived.Result);
            _pending--;
            any = true;
        }
        if (_pending == 0)
        {
            _drain.Stop();
            if (_filter != ResultFilter.All || SearchText.Length > 0 || _sort != SortColumn.None) RefreshView();
        }
        if (any || _pending == 0) UpdateSummary();
    }

    public void StopChecking()
    {
        _checkCancellation.Cancel();
        _checkCancellation = new CancellationTokenSource();
        foreach (var item in Items) if (item.Status == Availability.Checking) item.CancelCheck();
        _pending = 0;
        UpdateSummary();
    }

    // ---------- Filtering, sorting and selection ----------

    private SortColumn _sort;
    public SortColumn Sort => _sort;
    public bool SortDescending { get; private set; }

    public void SortBy(SortColumn column)
    {
        // Third click returns to the order the paths were entered in.
        if (_sort != column) (_sort, SortDescending) = (column, false);
        else if (!SortDescending) SortDescending = true;
        else (_sort, SortDescending) = (SortColumn.None, false);
        View.CustomSort = _sort == SortColumn.None ? null : new ItemComparer(_sort, SortDescending);
        Raise(nameof(Sort));
        Raise(nameof(SortDescending));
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
        UpdateHint();
        Raise(nameof(HasItems));
        Raise(nameof(HasVisibleResults));
        Raise(nameof(IsChecking));
        Raise(nameof(CheckPercent));
        UpdateSelection();
    }

    private void UpdateHint()
    {
        var parts = new List<string>();
        if (IsChecking) parts.Add($"Checking {_checkTotal - _pending:N0} of {_checkTotal:N0}");
        else if (InputText.Length == 0) parts.Add("Enter checks  ·  Shift+Enter adds a line");
        else if (Items.Count > 0) parts.Add(Count(Items.Count, "path", "paths"));
        if (_duplicates > 0) parts.Add(Count(_duplicates, "duplicate", "duplicates") + " skipped");
        InputHint = string.Join("  ·  ", parts);
    }

    internal static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    private sealed class ItemComparer(SortColumn column, bool descending) : System.Collections.IComparer
    {
        public int Compare(object? a, object? b)
        {
            var (x, y) = ((ResultItem)a!, (ResultItem)b!);
            var order = column switch
            {
                SortColumn.Name => StrCmpLogicalW(x.Name, y.Name),
                SortColumn.Location => StrCmpLogicalW(x.Location, y.Location),
                SortColumn.Status => x.Status.CompareTo(y.Status),
                SortColumn.Size => Nullable.Compare(x.Result.Size, y.Result.Size),
                _ => Nullable.Compare(x.Result.Modified, y.Result.Modified),
            };
            if (order == 0) return StrCmpLogicalW(x.FullText, y.FullText);
            return descending ? -order : order;
        }

        [DllImport("shlwapi", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string a, string b); // Explorer's ordering: file2 before file10
    }
}
