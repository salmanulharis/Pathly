using Pathly.Core.Checking;

namespace Pathly.Core.Operations;

/// <summary>
/// Works out what a copy, move or download will do before anything is touched. Existing items are only ever
/// replaced after an explicit decision; everything else gets a free name.
/// </summary>
public static class TransferPlanner
{
    public static TransferPlan PlanFiles(TransferKind kind, IEnumerable<string> sources, string destination)
    {
        var plan = new TransferPlan(kind, destination);
        if (!CheckDestination(plan, sources)) return plan;
        var (top, covered) = PathRelations.RemoveNested(sources);
        plan.Settled.AddRange(covered.Select(p => new ItemOutcome(p, OutcomeState.Skipped, "Included with its selected parent folder.")));

        var names = new NameAllocator(destination);
        var pending = new List<(TransferSource Source, bool SamePlace)>();
        foreach (var path in top)
        {
            var probe = FileSystemProbe.Probe(path);
            if (probe.Status is not (Availability.Found or Availability.Folder))
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Failed, probe.Detail ?? "The item is no longer available."));
                continue;
            }
            var isDirectory = probe.Status == Availability.Folder;
            if (PathRelations.IsRoot(path))
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Failed, "A whole drive or share can’t be copied or moved."));
                continue;
            }
            if (isDirectory && PathRelations.IsSameOrInside(destination, path))
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Failed, "A folder can’t be placed inside itself."));
                continue;
            }
            var samePlace = PathRelations.AreSameItem(Path.GetDirectoryName(path)!, destination);
            if (samePlace && kind == TransferKind.Move)
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Skipped, "Already in this folder."));
                continue;
            }
            pending.Add((new TransferSource(path, Path.GetFileName(path), isDirectory, probe.Size, probe.Modified), samePlace));
        }
        Allocate(plan, names, pending);
        return plan;
    }

    public static TransferPlan PlanDownloads(IEnumerable<TransferSource> urls, string destination)
    {
        var plan = new TransferPlan(TransferKind.Download, destination);
        var list = urls.ToList();
        if (CheckDestination(plan, list.Select(u => u.Path)))
            Allocate(plan, new NameAllocator(destination), list.Select(u => (u with { Name = SafeFileName.From(u.Name) }, false)));
        return plan;
    }

    private static bool CheckDestination(TransferPlan plan, IEnumerable<string> sources)
    {
        var probe = FileSystemProbe.Probe(plan.Destination);
        if (probe.Status == Availability.Folder) return true;
        var reason = probe.Status is Availability.Missing or Availability.Found ? "The destination folder doesn’t exist." : probe.Detail;
        plan.Settled.AddRange(sources.Select(s => new ItemOutcome(s, OutcomeState.Failed, reason)));
        return false;
    }

    private static void Allocate(TransferPlan plan, NameAllocator names, IEnumerable<(TransferSource Source, bool SamePlace)> sources)
    {
        foreach (var (source, samePlace) in sources)
        {
            var target = Path.Combine(plan.Destination, source.Name);
            var existing = FileSystemProbe.Probe(target);
            var exists = existing.Status is not Availability.Missing;
            // Duplicating in place, and two selected items sharing a name, can never mean "replace": keep both.
            if (!exists || samePlace || names.IsTaken(source.Name) || PathRelations.AreSameItem(source.Path, target))
            {
                plan.Items.Add(new PlannedTransfer(source, names.Take(source.Name, source.IsDirectory)));
                continue;
            }
            names.Reserve(source.Name);
            var existingIsFolder = existing.Status == Availability.Folder;
            var canReplace = existing.Status is Availability.Found or Availability.Folder && existingIsFolder == source.IsDirectory;
            plan.Items.Add(new PlannedTransfer(source, source.Name)
            {
                Conflict = new Conflict(source, existingIsFolder, existing.Size, existing.Modified, canReplace),
            });
        }
    }

    /// <param name="ask">Receives a conflict and how many remain after it; returns null to cancel everything.</param>
    /// <returns>False if the user cancelled.</returns>
    public static async Task<bool> ResolveConflictsAsync(TransferPlan plan, Func<Conflict, int, Task<ConflictDecision?>> ask)
    {
        var names = new NameAllocator(plan.Destination);
        foreach (var item in plan.Items) names.Reserve(item.TargetName);

        ConflictChoice? forAll = null;
        var conflicts = plan.Items.Where(i => i.Conflict is not null).ToList();
        for (var i = 0; i < conflicts.Count; i++)
        {
            var item = conflicts[i];
            var choice = forAll;
            if (choice is null || (choice == ConflictChoice.Replace && !item.Conflict!.CanReplace))
            {
                if (await ask(item.Conflict!, conflicts.Count - i - 1) is not { } decision) return false;
                choice = decision.Choice;
                if (decision.ApplyToAll) forAll = decision.Choice;
            }
            switch (choice)
            {
                case ConflictChoice.Replace when item.Conflict!.CanReplace:
                    item.Replace = true;
                    break;
                case ConflictChoice.KeepBoth:
                    item.TargetName = await Task.Run(() => names.Take(item.Source.Name, item.Source.IsDirectory));
                    break;
                default:
                    plan.Items.Remove(item);
                    plan.Settled.Add(new ItemOutcome(item.Source.Path, OutcomeState.Skipped, "Skipped: an item with this name already exists."));
                    break;
            }
        }
        return true;
    }
}

/// <summary>Hands out names that are free both on disk and within the current batch.</summary>
internal sealed class NameAllocator(string folder)
{
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);

    public bool IsTaken(string name) => _taken.Contains(name);
    public void Reserve(string name) => _taken.Add(name);

    public string Take(string name, bool isDirectory)
    {
        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isDirectory ? "" : Path.GetExtension(name);
        if (stem.Length == 0) (stem, extension) = (name, ""); // ".gitignore"
        var candidate = name;
        for (var n = 2; _taken.Contains(candidate) || FileSystemProbe.Probe(Path.Combine(folder, candidate)).Status != Availability.Missing; n++)
        {
            if (n > 100_000) throw new IOException("No free name is available in the destination folder.");
            candidate = $"{stem} ({n}){extension}";
        }
        _taken.Add(candidate);
        return candidate;
    }
}
