using Pathly.Core.Native;

namespace Pathly.Core.Operations;

public enum TransferKind { Copy, Move, Download }

public enum OutcomeState { Succeeded, Skipped, Failed, Cancelled }

public enum SkipReason { None, AlreadyThere, WithParent, ByChoice, TargetChanged, Link }

/// <param name="Source">The path or URL the outcome refers to.</param>
/// <param name="ResultPath">Where the item ended up, when it succeeded.</param>
public sealed record ItemOutcome(string Source, OutcomeState State, string? Message = null, string? ResultPath = null)
{
    public SkipReason Reason { get; init; }
    /// <summary>A merged folder that succeeded except for files the user chose to leave behind.</summary>
    public bool Incomplete { get; init; }

    /// <summary>For a move: something is still at the source and could be retried.</summary>
    public bool StillToMove => State switch
    {
        OutcomeState.Succeeded => Incomplete,
        OutcomeState.Skipped => Reason is SkipReason.ByChoice or SkipReason.TargetChanged or SkipReason.Link,
        _ => true,
    };
}

/// <param name="Moved">Every path that really moved, mapped to its new location. Finer-grained than the outcomes for merged folders.</param>
public sealed record TransferResult(List<ItemOutcome> Outcomes, IReadOnlyDictionary<string, string> Moved);

public readonly record struct OperationProgress(long Done, long Total, int ItemsDone, int ItemsTotal, string? CurrentName)
{
    public double? Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : ItemsTotal > 0 && Total == 0 ? (double)ItemsDone / ItemsTotal : null;
}

public sealed record TransferSource(string Path, string Name, bool IsDirectory = false, long? Size = null, DateTime? Modified = null);

public enum ConflictKind
{
    /// <summary>A file meets a file: it can be replaced.</summary>
    File,
    /// <summary>A folder meets a folder: they can be merged. Files that clash inside are asked about separately.</summary>
    Folder,
    /// <summary>A file meets a folder, or a link is involved: nothing can safely be replaced.</summary>
    Mismatch,
}

/// <summary>Replace applies to files and Merge to folders.</summary>
public enum ConflictChoice { Replace, Merge, Skip, KeepBoth }

public sealed record ConflictDecision(ConflictChoice Choice, bool ApplyToAll);

public sealed record Conflict(ConflictKind Kind, TransferSource Source, string TargetFolder, bool ExistingIsDirectory, long? ExistingSize, DateTime? ExistingModified)
{
    /// <summary>Exactly which version of the existing file the user is asked about.</summary>
    internal FileStamp? Existing { get; init; }
    public bool InvolvesLink { get; init; }
    /// <summary>False where the drive gives files no identity: it could never be confirmed that the right file is replaced.</summary>
    public bool CanReplace => Kind == ConflictKind.File && Existing is not null;
}

/// <param name="root">The selected item this belongs to: itself, or the folder being merged.</param>
public sealed class PlannedTransfer(TransferSource source, string targetFolder, string targetName, string root)
{
    public TransferSource Source { get; } = source;
    public string TargetFolder { get; } = targetFolder;
    public string TargetName { get; set; } = targetName;
    public string Root { get; } = root;
    public string TargetPath => Path.Combine(TargetFolder, TargetName);
    public bool Replace { get; set; }
    public Conflict? Conflict { get; init; }
    /// <summary>Something the user should know even if this succeeds.</summary>
    public string? Note { get; init; }
}

public sealed record MergedFolder(string Source, string Target, string Root);

public sealed class TransferPlan(TransferKind kind, string destination)
{
    public TransferKind Kind { get; } = kind;
    public string Destination { get; } = destination;
    public List<PlannedTransfer> Items { get; internal set; } = [];
    /// <summary>Selected items already settled without running anything.</summary>
    public List<ItemOutcome> Settled { get; } = [];
    /// <summary>Folders being merged, parents before children.</summary>
    public List<MergedFolder> Merges { get; } = [];
    /// <summary>Items inside merged folders that were settled during planning.</summary>
    public List<(string Root, ItemOutcome Outcome)> SettledInside { get; } = [];

    // Where each folder that will receive something really is.
    private readonly Dictionary<string, (FileId? Id, string? Path)> _folders = new(StringComparer.OrdinalIgnoreCase);
    internal void Remember(string folder) => _folders.TryAdd(folder, (FileStamp.IdOf(folder), NativeMethods.FinalPath(folder)));

    /// <summary>Checked again right before writing, so a folder swapped for another one or for a link never receives anything.</summary>
    internal string? WhyNotInto(string folder) => !_folders.TryGetValue(folder, out var then) || then == (FileStamp.IdOf(folder), NativeMethods.FinalPath(folder))
        ? null : "The destination folder was removed, replaced or now leads somewhere else, so nothing was put there.";
}
