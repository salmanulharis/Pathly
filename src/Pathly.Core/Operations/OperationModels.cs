namespace Pathly.Core.Operations;

public enum TransferKind { Copy, Move, Download }

public enum OutcomeState { Succeeded, Skipped, Failed, Cancelled }

/// <param name="Source">The path or URL the outcome refers to.</param>
/// <param name="ResultPath">Where the item ended up, when it succeeded.</param>
public sealed record ItemOutcome(string Source, OutcomeState State, string? Message = null, string? ResultPath = null);

public readonly record struct OperationProgress(long Done, long Total, int ItemsDone, int ItemsTotal, string? CurrentName)
{
    public double? Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : ItemsTotal > 0 && Total == 0 ? (double)ItemsDone / ItemsTotal : null;
}

public sealed record TransferSource(string Path, string Name, bool IsDirectory = false, long? Size = null, DateTime? Modified = null);

public enum ConflictChoice { Replace, Skip, KeepBoth }

public sealed record ConflictDecision(ConflictChoice Choice, bool ApplyToAll);

/// <param name="CanReplace">False when a file would have to replace a folder or the reverse.</param>
public sealed record Conflict(
    TransferSource Source, bool ExistingIsDirectory, long? ExistingSize, DateTime? ExistingModified, bool CanReplace)
{
    public bool IsFolderMerge => Source.IsDirectory && ExistingIsDirectory;
}

public sealed class PlannedTransfer(TransferSource source, string targetName)
{
    public TransferSource Source { get; } = source;
    public string TargetName { get; set; } = targetName;
    public bool Replace { get; set; }
    public Conflict? Conflict { get; init; }
}

public sealed class TransferPlan(TransferKind kind, string destination)
{
    public TransferKind Kind { get; } = kind;
    public string Destination { get; } = destination;
    public List<PlannedTransfer> Items { get; } = [];
    /// <summary>Entries already settled without running anything: skipped, refused or covered by a parent folder.</summary>
    public List<ItemOutcome> Settled { get; } = [];
}
