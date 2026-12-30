using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using Pathly.Core.Operations;
using Pathly.Services;

namespace Pathly.ViewModels;

/// <summary>A missing entry that has at least one candidate.</summary>
public sealed class LocateGroup(ResultItem item) : Observable
{
    public ResultItem Item => item;
    public string Name => item.Name;
    public string Original => "Was in " + item.Location;
    public List<LocateCandidate> Candidates { get; } = [];
    public string CountText => MainViewModel.Count(Candidates.Count, "match", "matches");
    public void Added() => Raise(nameof(CountText));
}

public sealed class LocateCandidate(LocateGroup group, LocateMatch match, Action changed) : Observable
{
    private bool _isChosen;
    public LocateGroup Group => group;
    public string Path => match.Path;
    public string Folder => System.IO.Path.GetDirectoryName(match.Path) ?? "";
    public string Info => $"{ResultItem.FormatSize(match.Size)}  ·  {match.Modified:g}";
    /// <summary>At most one per missing file. Never set automatically: a matching name proves nothing about the content.</summary>
    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            if (value) foreach (var other in group.Candidates) if (other != this) other.IsChosen = false;
            if (Set(ref _isChosen, value)) changed();
        }
    }
}

/// <summary>Searches chosen folders for missing files and lets the user decide which matches to use.</summary>
public sealed class LocateDialog : Dialog
{
    private readonly TaskCompletionSource<IReadOnlyList<LocateCandidate>?> _answer = new();
    private readonly ConcurrentQueue<LocateMatch> _found = new();
    private readonly DispatcherTimer _drain = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly ILookup<string, LocateGroup> _groups;
    private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _searched = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _total;
    private CancellationTokenSource _cancellation = new();
    private LocateProgress _progress;
    private int _unreadable, _withMatches;
    private bool _isSearching, _wasStopped;
    private string _note = "", _title;

    public LocateDialog(IReadOnlyList<ResultItem> missing, Func<IReadOnlyList<string>> pickFolders)
    {
        _total = missing.Count;
        _groups = missing.Select(i => new LocateGroup(i)).ToLookup(g => g.Name, StringComparer.OrdinalIgnoreCase);
        _title = $"Locate {MainViewModel.Count(_total, "missing file", "missing files")}";
        _drain.Tick += (_, _) => Drain();
        AddFolder = new(() => { if (pickFolders() is { Count: > 0 } roots) _ = SearchAsync(roots); }, () => !IsSearching);
        Stop = new(() => _cancellation.Cancel(), () => IsSearching);
        Apply = new(() => _answer.TrySetResult(Chosen), () => Chosen.Count > 0);
        Close = new(Dismiss);
        Open = new(c => _ = RunAsync(ShellLauncher.OpenAsync(c.Path)));
        Reveal = new(c => _ = RunAsync(RevealAsync(c.Path)));
        CopyPath = new(c => Note = ClipboardService.SetText(c.Path) ? "Path copied as text." : "Another app is using the clipboard. Try again.");
    }

    public override double Width => 720;
    public string Title { get => _title; private set => Set(ref _title, value); }
    /// <summary>Groups and their candidates in one flat list, so it can be virtualized.</summary>
    public ObservableCollection<object> Rows { get; } = [];
    public Command AddFolder { get; }
    public Command Stop { get; }
    public Command Apply { get; }
    public Command Close { get; }
    public Command<LocateCandidate> Open { get; }
    public Command<LocateCandidate> Reveal { get; }
    public Command<LocateCandidate> CopyPath { get; }
    public Task<IReadOnlyList<LocateCandidate>?> Answer => _answer.Task;

    private List<LocateCandidate> Chosen => _groups.SelectMany(g => g).SelectMany(g => g.Candidates).Where(c => c.IsChosen).ToList();
    public string ApplyText => Chosen.Count is var n and > 0 ? $"Use {MainViewModel.Count(n, "match", "matches")}" : "Use matches";
    public bool IsSearching { get => _isSearching; private set { if (Set(ref _isSearching, value)) { AddFolder.Refresh(); Stop.Refresh(); Raise(nameof(IsIdle)); Raise(nameof(EmptyText)); } } }
    public bool IsIdle => !IsSearching;
    public bool HasRows => Rows.Count > 0;
    public string EmptyText => IsSearching ? "Matches appear here as they are found." : "No files with these exact names were found. Try another folder.";
    public string Note { get => _note; private set => Set(ref _note, value); }

    public string Status
    {
        get
        {
            var found = $"{_withMatches:N0} of {_total:N0} have matches";
            if (IsSearching) return $"{found}  ·  {_progress.Folders:N0} folders searched  ·  {_progress.Current}";
            var gaps = _unreadable > 0 ? $"  ·  {MainViewModel.Count(_unreadable, "folder", "folders")} couldn’t be read, so matches may be missing" : "";
            return (_wasStopped ? "Stopped early" : "Search finished") + "  ·  " + found + gaps;
        }
    }

    public async Task SearchAsync(IReadOnlyList<string> roots)
    {
        var fresh = roots.Where(_searched.Add).ToList();
        if (fresh.Count == 0) { Note = "That folder was already searched."; return; }
        Note = "";
        _wasStopped = false;
        _cancellation = new CancellationTokenSource();
        var before = _unreadable;
        IsSearching = true;
        _drain.Start();
        try
        {
            var summary = await MissingFileLocator.SearchAsync(_groups.Select(g => g.Key), fresh, _found.Enqueue, p => _progress = p, _cancellation.Token);
            _unreadable = before + summary.Unreadable;
            if (summary.Capped > 0) Note = $"Only the first {MissingFileLocator.MaxMatchesPerName} matches per name are shown.";
        }
        catch (OperationCanceledException)
        {
            _wasStopped = true;
            _searched.ExceptWith(fresh); // it can be searched again in full
        }
        catch (Exception e) { Note = e.Message; }
        _drain.Stop();
        IsSearching = false;
        Drain();
    }

    private void Drain()
    {
        for (var budget = 300; (budget > 0 || !IsSearching) && _found.TryDequeue(out var match); budget--)
        {
            if (!_known.Add(match.Path)) continue;
            foreach (var group in _groups[match.Name])
            {
                var candidate = new LocateCandidate(group, match, () => { Apply.Refresh(); Raise(nameof(ApplyText)); });
                if (group.Candidates.Count == 0)
                {
                    Rows.Add(group);
                    Rows.Add(candidate);
                    _withMatches++;
                }
                else Rows.Insert(Rows.IndexOf(group.Candidates[^1]) + 1, candidate);
                group.Candidates.Add(candidate);
                group.Added();
            }
        }
        Raise(nameof(HasRows));
        Raise(nameof(Status));
    }

    private async Task RunAsync(Task<string?> action) => Note = await action ?? "";
    private static async Task<string?> RevealAsync(string path) => (await ShellLauncher.RevealAsync([path])).Count > 0 ? "The folder couldn’t be opened." : null;

    public override void Dismiss()
    {
        _cancellation.Cancel();
        _answer.TrySetResult(null);
    }
}
