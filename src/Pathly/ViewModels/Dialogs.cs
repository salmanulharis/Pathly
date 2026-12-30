using Pathly.Core.Operations;

namespace Pathly.ViewModels;

public enum NoticeKind { Info, Success, Partial, Error }

public sealed record Notice(NoticeKind Kind, string Text, IReadOnlyList<string> Details, string? ActionText = null, Action? Action = null)
{
    public bool HasDetails => Details.Count > 0;
    public string Glyph => Kind switch { NoticeKind.Success => "\uE73E", NoticeKind.Info => "\uE946", NoticeKind.Partial => "\uE7BA", _ => "\uEA39" };
}

public abstract class Dialog
{
    public abstract void Dismiss();
}

public sealed class ConfirmDialog : Dialog
{
    private const int MaxListed = 200;
    private readonly TaskCompletionSource<bool> _answer = new();

    public required string Title { get; init; }
    public required string Message { get; init; }
    public required string ConfirmText { get; init; }
    public string CancelText { get; init; } = "Cancel";
    public bool IsDanger { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];
    public IEnumerable<string> ListedItems => Items.Count <= MaxListed ? Items : Items.Take(MaxListed).Append($"…and {Items.Count - MaxListed:N0} more");
    public Task<bool> Answer => _answer.Task;
    public Command Confirm => new(() => _answer.TrySetResult(true));
    public Command Cancel => new(Dismiss);
    public override void Dismiss() => _answer.TrySetResult(false);
}

public sealed class ConflictDialog(Conflict conflict, int remaining, TransferKind kind, string destination) : Dialog
{
    private readonly TaskCompletionSource<ConflictDecision?> _answer = new();

    public string Title => conflict.IsFolderMerge ? $"“{conflict.Source.Name}” already exists as a folder" : $"“{conflict.Source.Name}” already exists";
    public string Message => conflict.CanReplace
        ? conflict.IsFolderMerge
            ? "Merging adds the new content and replaces files that have the same name. Other files in the folder stay."
            : $"Choose what to do in {destination}."
        : "One is a file and the other is a folder, so it can’t be replaced.";
    public string NewLabel => kind == TransferKind.Download ? "Download" : kind == TransferKind.Move ? "Moving" : "Copying";
    public string NewInfo => Describe(conflict.Source.IsDirectory, conflict.Source.Size, conflict.Source.Modified);
    public string ExistingInfo => Describe(conflict.ExistingIsDirectory, conflict.ExistingSize, conflict.ExistingModified);
    public bool CanReplace => conflict.CanReplace;
    public string ReplaceText => conflict.IsFolderMerge ? "Merge and replace" : "Replace";
    public bool HasMore => remaining > 0;
    public string ApplyText => remaining == 1 ? "Do this for the other conflict too" : $"Do this for the other {remaining:N0} conflicts too";
    public bool ApplyToAll { get; set; }
    public Task<ConflictDecision?> Answer => _answer.Task;
    public Command Replace => new(() => Decide(ConflictChoice.Replace));
    public Command Skip => new(() => Decide(ConflictChoice.Skip));
    public Command KeepBoth => new(() => Decide(ConflictChoice.KeepBoth));
    public Command Cancel => new(Dismiss);
    public override void Dismiss() => _answer.TrySetResult(null);
    private void Decide(ConflictChoice choice) => _answer.TrySetResult(new ConflictDecision(choice, ApplyToAll));

    private static string Describe(bool folder, long? size, DateTime? modified) => string.Join("  ·  ",
        new[] { folder ? "Folder" : ResultItem.FormatSize(size), modified?.ToString("g") }.Where(s => !string.IsNullOrEmpty(s)).DefaultIfEmpty("No details available"));
}

public sealed class RunningOperation(string verb) : Observable
{
    private readonly Lock _lock = new();
    private OperationProgress _latest;
    private string _text = verb + "…";
    private double _percent;
    private bool _isIndeterminate = true, _isVisible;

    public CancellationTokenSource Cancellation { get; } = new();
    public string Text { get => _text; private set => Set(ref _text, value); }
    public double Percent { get => _percent; private set => Set(ref _percent, value); }
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }
    /// <summary>Stays false for operations that finish almost immediately, so the strip doesn't flash.</summary>
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }

    /// <summary>Safe from any thread and cheap to call often; the UI samples it on a timer.</summary>
    public void Report(OperationProgress progress) { lock (_lock) _latest = progress; }

    public void Sample()
    {
        OperationProgress p;
        lock (_lock) p = _latest;
        if (Cancellation.IsCancellationRequested) { Text = "Cancelling…"; IsIndeterminate = true; return; }
        if (p.ItemsTotal == 0) return;
        Text = $"{verb} {Math.Min(p.ItemsDone + 1, p.ItemsTotal):N0} of {p.ItemsTotal:N0}{(p.CurrentName is null ? "" : "  ·  " + p.CurrentName)}";
        IsIndeterminate = p.Fraction is null;
        Percent = (p.Fraction ?? 0) * 100;
    }
}
