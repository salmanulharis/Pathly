using Pathly.Core.Checking;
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

    /// <summary>It succeeded, but something inside couldn't be copied and was left out.</summary>
    public bool Omitted { get; init; }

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
    /// <summary>What Windows will leave out, even if it reports success.</summary>
    public string? Omits { get; init; }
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

    /// <summary>Everything a copy would leave out, to be confirmed before it starts.</summary>
    public IEnumerable<(string Path, string What)> Omissions =>
        Kind != TransferKind.Copy ? [] : Items.Where(i => i.Omits is not null).Select(i => (i.Source.Path, i.Omits!))
            .Concat(SettledInside.Where(s => s.Outcome.Reason == SkipReason.Link).Select(s => (s.Outcome.Source, s.Outcome.Message!)));

    private readonly Dictionary<string, FolderPlace> _folders = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Records which folder this really is, for <see cref="WhyNotInto"/>.</summary>
    internal void Remember(string folder) => _folders.TryAdd(folder, FolderPlace.Of(folder));
    internal void Remember(string folder, FolderPlace place) => _folders[folder] = place;

    /// <summary>Checked again right before writing, so a folder swapped for another one or for a link never receives anything.</summary>
    /// <param name="replacing">Something there will be overwritten. That needs proof; merely adding a file under a free name doesn't.</param>
    internal string? WhyNotInto(string folder, bool replacing)
    {
        const string changed = "The destination folder was removed, replaced or now leads somewhere else, so nothing was put there.";
        if (!_folders.TryGetValue(folder, out var then)) return "The destination folder wasn’t checked beforehand, so nothing was put there.";
        return then.Compare(FolderPlace.Of(folder)) switch
        {
            PlaceState.Verified => null,
            PlaceState.Changed => changed,
            _ when replacing => "This location can’t confirm that it is still the same folder, so nothing there was replaced.",
            _ => FileSystemProbe.Probe(folder).Status == Availability.Folder ? null : changed,
        };
    }
}

internal enum PlaceState { Verified, Changed, Unverifiable }

/// <summary>Where a folder that will receive something really is. Either part is null if the location doesn't provide it.</summary>
internal sealed record FolderPlace(FileId? Id, string? Path)
{
    public static FolderPlace Of(string folder) => new(FileStamp.IdOf(folder), NativeMethods.FinalPath(folder));

    /// <summary>Two missing identities prove nothing.</summary>
    public PlaceState Compare(FolderPlace now)
    {
        if ((Id is not null && Id != now.Id) || (Path is not null && !Path.Equals(now.Path, StringComparison.OrdinalIgnoreCase))) return PlaceState.Changed;
        return Id is null ? PlaceState.Unverifiable : PlaceState.Verified;
    }
}
