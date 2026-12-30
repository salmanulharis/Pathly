using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Core.Operations;
using Pathly.Services;

namespace Pathly.ViewModels;

/// <summary>Asks for one folder: typed, pasted, browsed for or picked from the recent ones.</summary>
public sealed class FolderDialog : Dialog
{
    private readonly TaskCompletionSource<string?> _answer = new();
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly string _action;
    private CancellationTokenSource _checking = new();
    private Task _check = Task.CompletedTask;
    private string _path = "", _message = "";
    private FolderState? _state;
    private bool _createIt, _isBusy;

    /// <param name="action">The confirm button, such as "Copy 3 items".</param>
    public FolderDialog(string title, string note, string action, IEnumerable<string> recent, Func<string, string?> browse)
    {
        (Title, Note, _action) = (title, note, action);
        Recent = recent.ToList();
        _delay.Tick += (_, _) => BeginCheck();
        Browse = new(() => { if (browse(title) is { } chosen) Path = chosen; });
        Use = new(path => Path = path);
        Confirm = new(() => _ = ConfirmAsync(), () => !_isBusy && Path.Trim().Length > 0 && (_state != FolderState.Missing || CreateIt) && _state != FolderState.Unusable);
        Cancel = new(Dismiss);
        if (Recent.Count > 0) Path = Recent[0];
    }

    public override double Width => 560;
    public string Title { get; }
    public string Note { get; }
    public IReadOnlyList<string> Recent { get; }
    public bool HasRecent => Recent.Count > 0;
    public Command Browse { get; }
    public Command<string> Use { get; }
    public Command Confirm { get; }
    public Command Cancel { get; }
    public Task<string?> Answer => _answer.Task;
    public string ConfirmText => IsMissing && CreateIt ? "Create folder and " + char.ToLowerInvariant(_action[0]) + _action[1..] : _action;
    public string Message { get => _message; private set => Set(ref _message, value); }
    public bool IsMissing => _state == FolderState.Missing;
    public bool CreateIt { get => _createIt; set { if (Set(ref _createIt, value)) RaiseState(); } }

    public string Path
    {
        get => _path;
        set
        {
            if (!Set(ref _path, value)) return;
            _checking.Cancel();
            _state = null;
            _createIt = false;
            Message = "";
            Raise(nameof(CreateIt));
            RaiseState();
            _delay.Stop();
            _delay.Start();
        }
    }

    private void RaiseState() { Raise(nameof(IsMissing)); Raise(nameof(ConfirmText)); Confirm.Refresh(); }

    private PathEntry? Folder => InputParser.Parse(Path).Entries is [{ IsFileSystem: true } only] ? only : null;

    private void BeginCheck()
    {
        _delay.Stop();
        _checking.Cancel();
        _checking = new CancellationTokenSource();
        _check = CheckAsync(_checking.Token);
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        if (Path.Trim().Length == 0) return;
        var (state, problem) = (FolderState.Unusable, (string?)"Use a full path, such as C:\\Folder.");
        try { if (Folder is { } folder) (state, problem) = await FolderProbe.CheckAsync(folder.Value, ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested) return;
        _state = state;
        Message = problem ?? (state == FolderState.Missing ? "This folder doesn’t exist." : "");
        RaiseState();
    }

    private async Task ConfirmAsync()
    {
        _isBusy = true;
        Confirm.Refresh();
        try
        {
            if (_state is null) BeginCheck(); // Enter can come before the pause after typing is over
            await _check;
            if (Folder is not { } folder || _answer.Task.IsCompleted) return;
            if (_state == FolderState.Missing && CreateIt)
            {
                if (await FolderProbe.CreateAsync(folder.Value, default) is { } problem) { Message = problem; return; }
                _state = FolderState.Exists;
            }
            if (_state == FolderState.Exists) _answer.TrySetResult(folder.Value);
        }
        finally { _isBusy = false; Confirm.Refresh(); }
    }

    public override void Dismiss()
    {
        _delay.Stop();
        _checking.Cancel();
        _answer.TrySetResult(null);
    }
}

public sealed class ExtractCandidate(PathEntry entry, Action changed) : Observable
{
    private bool _isChosen = true;
    private string _text = entry.Value;
    public PathEntry Entry { get; private set; } = entry;
    public bool IsUsable => Entry.Kind != EntryKind.Invalid;
    public string KindText => Entry.Kind switch { EntryKind.LocalPath => "This PC", EntryKind.NetworkPath => "Network", EntryKind.Url => "Link", _ => "Not a full path" };
    public bool IsChosen { get => _isChosen; set { if (Set(ref _isChosen, value)) changed(); } }

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            Entry = InputParser.ParseEntry(value);
            Raise(nameof(KindText));
            Raise(nameof(IsUsable));
            changed();
        }
    }
}

/// <summary>Finds paths in arbitrary text and lets the user correct them. Nothing is checked or contacted until they are added.</summary>
public sealed class ExtractDialog : Dialog
{
    private const int MaxShownCharacters = 100_000;
    private readonly TaskCompletionSource<IReadOnlyList<string>?> _answer = new();
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private string _text;
    private int _version;
    private bool _isReading;

    public ExtractDialog(string text)
    {
        _text = text;
        IsLarge = text.Length > MaxShownCharacters;
        _delay.Tick += (_, _) => { _delay.Stop(); _ = ExtractAsync(); };
        Apply = new(() => _answer.TrySetResult(Chosen.Select(c => c.Entry.Value).ToList()), () => Chosen.Any());
        Close = new(Dismiss);
        ToggleAll = new(() => { var all = Candidates.All(c => c.IsChosen); foreach (var c in Candidates) c.IsChosen = !all; });
        _ = ExtractAsync();
    }

    public override double Width => 760;
    public bool IsLarge { get; }
    public bool IsSmall => !IsLarge;
    public string LargeText => $"The clipboard text has {_text.Length:N0} characters, too many to show here.";
    public string Text { get => IsLarge ? "" : _text; set { if (Set(ref _text, value)) { _version++; _delay.Stop(); _delay.Start(); } } }
    public BulkCollection<ExtractCandidate> Candidates { get; } = [];
    private IEnumerable<ExtractCandidate> Chosen => Candidates.Where(c => c.IsChosen && c.IsUsable);
    public bool HasCandidates => Candidates.Count > 0;
    public string Status => _isReading ? "Looking for paths…" : Candidates.Count == 0 ? _text.Length == 0 ? "" : "No full paths or links were found in this text."
        : $"{MainViewModel.Count(Candidates.Count, "possible path", "possible paths")} found{(Candidates.Count == PathExtractor.MaxCandidates ? " (the most that can be shown)" : "")}. Correct or untick any that are wrong.";
    public string ApplyText => Chosen.Count() is var n and > 0 ? $"Add {MainViewModel.Count(n, "path", "paths")}" : "Add paths";
    public Command Apply { get; }
    public Command Close { get; }
    public Command ToggleAll { get; }
    public Task<IReadOnlyList<string>?> Answer => _answer.Task;

    private async Task ExtractAsync()
    {
        var version = ++_version;
        var text = _text;
        _isReading = true;
        Raise(nameof(Status));
        var found = await Task.Run(() => PathExtractor.Extract(text));
        if (version != _version) return;
        _isReading = false;
        Candidates.ReplaceAll(found.Select(e => new ExtractCandidate(e, Changed)));
        Raise(nameof(HasCandidates));
        Changed();
    }

    private void Changed() { Raise(nameof(Status)); Raise(nameof(ApplyText)); Apply.Refresh(); }

    public override void Dismiss() { _delay.Stop(); _version++; _answer.TrySetResult(null); }
}

public sealed record ColumnOption(int Index, string Name, string Sample, Command Choose);

/// <summary>Asks which column of a CSV file holds the paths.</summary>
public sealed class ColumnDialog : Dialog
{
    private readonly TaskCompletionSource<int?> _answer = new();
    public ColumnDialog(CsvTable table)
    {
        Options = table.Columns.Select((name, i) => new ColumnOption(i, name, table.Sample(i) is { Length: > 0 } sample ? sample : "Empty", new(() => _answer.TrySetResult(i)))).ToList();
        Cancel = new(Dismiss);
    }
    public IReadOnlyList<ColumnOption> Options { get; }
    public Command Cancel { get; }
    public Task<int?> Answer => _answer.Task;
    public override void Dismiss() => _answer.TrySetResult(null);
}

public sealed record DetailRow(string Label, string Value, bool IsProblem = false);

/// <summary>Everything known about one entry. Details that need another look at the disk arrive later.</summary>
public sealed class DetailsDialog : Dialog
{
    private readonly TaskCompletionSource _closed = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly ResultItem _item;
    private FileDetails? _details;
    private (Availability Status, DateTime? Modified)? _loadedFor;
    private bool _showPrivate;
    private string _note = "";

    public DetailsDialog(ResultItem item, Action recheck, Func<Task> reveal)
    {
        _item = item;
        CopyPath = new(async void () => Note = await ClipboardService.SetTextAsync(_item.FullText) == ClipboardService.WriteResult.Done ? (HasPrivate ? "Copied, including its private parts." : "Copied as text.") : "Another app is using the clipboard. Try again.");
        Reveal = new(() => _ = reveal(), () => _item.Entry.IsFileSystem);
        Recheck = new(recheck, () => _item.Status != Availability.Checking);
        ShowPrivate = new(() => { _showPrivate = true; Refresh(); });
        Close = new(Dismiss);
        PropertyChangedEventManager.AddHandler(_item, OnItemChanged, "");
        Refresh();
    }

    public override double Width => 560;
    public string Title => _item.Entry.Kind == EntryKind.Invalid ? ListFiles.PublicForm(_item.Entry) : _item.Name;
    public bool IsFile => _item.Entry.IsFileSystem;
    private bool HasPrivate => ListFiles.HasPrivateParts(_item.Entry);
    public bool CanShowPrivate => HasPrivate && !_showPrivate;
    public string CopyText => _item.IsUrl ? "Copy link" : "Copy path";
    public ObservableCollection<DetailRow> Rows { get; } = [];
    public string Note { get => _note; private set => Set(ref _note, value); }
    public Command CopyPath { get; }
    public Command Reveal { get; }
    public Command Recheck { get; }
    public Command ShowPrivate { get; }
    public Command Close { get; }
    public Task Closed => _closed.Task;

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var (entry, result) = (_item.Entry, _item.Result);
        var rows = new List<DetailRow>();
        void Add(string label, string? value, bool problem = false) { if (!string.IsNullOrEmpty(value)) rows.Add(new(label, value, problem)); }
        Add("Status", _item.StatusText);
        Add(_item.Tone is StatusTone.Error or StatusTone.Warning ? "Reason" : "Note", result.Detail ?? entry.Problem, _item.Tone is StatusTone.Error or StatusTone.Warning);
        if (entry.IsFileSystem)
        {
            Add("Location", _item.Location);
            if (entry.Original != entry.Value) Add("You entered", entry.Original);
            if (entry.IsOutsideBase) Add("Base folder", "This path leads outside the base folder.", true);
        }
        else Add(entry.Kind == EntryKind.Url ? "Address" : "You entered", _showPrivate ? entry.Value : ListFiles.PublicForm(entry) + (HasPrivate ? "  (private parts hidden)" : ""));
        Add("Type", _item.IsUrl ? result.ContentType : _details?.TypeName);
        if (result.Size is { } size) Add("Size", size < 1024 ? $"{size:N0} bytes" : $"{ResultItem.FormatSize(size)} ({size:N0} bytes)");
        Add("Created", _details?.Created?.ToString("F"));
        Add("Modified", (_details?.Modified ?? result.Modified)?.ToString("F"));
        Add("Link to", _details?.LinkTarget);
        Add("Attributes", _details?.Attributes);
        if (!Rows.SequenceEqual(rows))
        {
            Rows.Clear();
            rows.ForEach(Rows.Add);
        }
        Raise(nameof(Title));
        Raise(nameof(CanShowPrivate));
        Recheck.Refresh();
        if (_item.ExistsLocally && _loadedFor != (_item.Status, result.Modified)) _ = LoadAsync();
        else if (!_item.ExistsLocally && _item.Status != Availability.Checking) _details = null;
    }

    private async Task LoadAsync()
    {
        _loadedFor = (_item.Status, _item.Result.Modified);
        try { _details = await ItemDetails.ReadAsync(_item.Entry.Value, _item.IsFolder, _cancellation.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { Note = "Some details couldn’t be read."; return; }
        if (!_closed.Task.IsCompleted) Refresh();
    }

    public override void Dismiss()
    {
        PropertyChangedEventManager.RemoveHandler(_item, OnItemChanged, "");
        _cancellation.Cancel();
        _closed.TrySetResult();
    }
}
