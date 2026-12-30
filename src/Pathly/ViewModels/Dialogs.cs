using Pathly.Core.Operations;

namespace Pathly.ViewModels;

public enum NoticeKind { Info, Success, Partial, Error }

public sealed record Notice(NoticeKind Kind, string Text, IReadOnlyList<string> Details, string? ActionText = null, Action? Action = null)
{
    public bool HasDetails => Details.Count > 0;
    public string Glyph => Kind switch { NoticeKind.Success => "\uE73E", NoticeKind.Info => "\uE946", NoticeKind.Partial => "\uE7BA", _ => "\uEA39" };
}

public abstract class Dialog : Observable
{
    public virtual double Width => 460;
    public abstract void Dismiss();
}

public enum DialogAnswer { Cancel, Confirm, Alternate }

public sealed class ConfirmDialog : Dialog
{
    private const int MaxListed = 200;
    private readonly TaskCompletionSource<DialogAnswer> _answer = new();

    public required string Title { get; init; }
    public required string Message { get; init; }
    public required string ConfirmText { get; init; }
    public string CancelText { get; init; } = "Cancel";
    /// <summary>A second way to go ahead, shown less prominently.</summary>
    public string? AlternateText { get; init; }
    /// <summary>Red confirm button, and Cancel has the focus.</summary>
    public bool IsDanger { get; init; }
    public bool IsSafe => !IsDanger;
    public IReadOnlyList<string> Items { get; init; } = [];
    public bool HasItems => Items.Count > 0;
    public IEnumerable<string> ListedItems => Items.Count <= MaxListed ? Items : Items.Take(MaxListed).Append($"…and {Items.Count - MaxListed:N0} more");
    public Task<DialogAnswer> Answer => _answer.Task;
    public Command Confirm => new(() => _answer.TrySetResult(DialogAnswer.Confirm));
    public Command Alternate => new(() => _answer.TrySetResult(DialogAnswer.Alternate));
    public Command Cancel => new(Dismiss);
    public override void Dismiss() => _answer.TrySetResult(DialogAnswer.Cancel);
}

/// <param name="remaining">How many conflicts of the same kind are still waiting.</param>
public sealed class ConflictDialog(Conflict conflict, int remaining, TransferPlan plan) : Dialog
{
    private readonly TaskCompletionSource<ConflictDecision?> _answer = new();

    private bool IsFolder => conflict.Kind == ConflictKind.Folder;
    private string Where => PathRelations.AreEqual(conflict.TargetFolder, plan.Destination)
        ? MainViewModel.FolderName(plan.Destination)
        : MainViewModel.FolderName(plan.Destination) + "\\" + Path.GetRelativePath(plan.Destination, conflict.TargetFolder);

    public string Title => IsFolder ? $"A folder named “{conflict.Source.Name}” already exists" : $"“{conflict.Source.Name}” already exists";
    public string Message => conflict.Kind switch
    {
        ConflictKind.Folder => $"In {Where}. Merging adds the new content and keeps everything already there. If files inside have the same name, you’ll be asked about them next.",
        ConflictKind.File when !conflict.CanReplace => $"In {Where}. This location can’t confirm which file would be replaced, so replacing isn’t offered. Keeping both adds the new file under a numbered name.",
        ConflictKind.File => $"In {Where}. Keeping both adds the new file under a numbered name.",
        _ when conflict.InvolvesLink => $"In {Where}. A link is involved, and replacing or merging could change files somewhere else, so neither is offered.",
        _ => $"In {Where}. One is a file and the other a folder, so it can’t be replaced or merged.",
    };
    public string NewLabel => plan.Kind switch { TransferKind.Download => "Download", TransferKind.Move => "Moving", _ => "Copying" };
    public string NewInfo => Describe(conflict.Source.IsDirectory, conflict.Source.Size, conflict.Source.Modified, conflict.ExistingModified);
    public string ExistingInfo => Describe(conflict.ExistingIsDirectory, conflict.ExistingSize, conflict.ExistingModified, conflict.Source.Modified);
    public bool CanReplace => IsFolder || conflict.CanReplace;
    public string ReplaceText => IsFolder ? "Merge folders" : "Replace";
    public bool HasMore => remaining > 0;
    public string ApplyText
    {
        get
        {
            var (one, many) = conflict.Kind switch { ConflictKind.Folder => ("folder", "folders"), ConflictKind.File => ("file", "files"), _ => ("item", "items") };
            return remaining == 1 ? $"Do this for the other {one} too" : $"Do this for the other {remaining:N0} {many} too";
        }
    }
    public bool ApplyToAll { get; set; }
    public Task<ConflictDecision?> Answer => _answer.Task;
    public Command Replace => new(() => Decide(IsFolder ? ConflictChoice.Merge : ConflictChoice.Replace));
    public Command Skip => new(() => Decide(ConflictChoice.Skip));
    public Command KeepBoth => new(() => Decide(ConflictChoice.KeepBoth));
    public Command Cancel => new(Dismiss);
    public override void Dismiss() => _answer.TrySetResult(null);
    private void Decide(ConflictChoice choice) => _answer.TrySetResult(new ConflictDecision(choice, ApplyToAll));

    private static string Describe(bool folder, long? size, DateTime? modified, DateTime? other) => string.Join("  ·  ",
        new[] { folder ? "Folder" : ResultItem.FormatSize(size), modified?.ToString("g"), modified > other ? "newer" : null }.Where(s => !string.IsNullOrEmpty(s)).DefaultIfEmpty("No details available"));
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
        var bytes = p.Total > 1 << 20 ? $"  ·  {ResultItem.FormatSize(p.Done)} of {ResultItem.FormatSize(p.Total)}" : "";
        Text = $"{verb} {Math.Min(p.ItemsDone + 1, p.ItemsTotal):N0} of {p.ItemsTotal:N0}{bytes}{(p.CurrentName is null ? "" : "  ·  " + p.CurrentName)}";
        IsIndeterminate = p.Fraction is null;
        Percent = (p.Fraction ?? 0) * 100;
    }
}
