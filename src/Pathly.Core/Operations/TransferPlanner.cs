using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>
/// Works out what a copy, move or download will do before anything is touched. A file is only ever replaced after
/// a decision about that file; merging a folder approves nothing about the files inside it.
/// </summary>
public static class TransferPlanner
{
    public static TransferPlan PlanFiles(TransferKind kind, IEnumerable<string> sources, string destination, CancellationToken ct = default)
    {
        var plan = new TransferPlan(kind, destination);
        var (top, covered) = PathRelations.RemoveNested(sources);
        if (!CheckDestination(plan, top.Concat(covered))) return plan;
        plan.Settled.AddRange(covered.Select(p => new ItemOutcome(p, OutcomeState.Skipped, "Included with its selected parent folder.") { Reason = SkipReason.WithParent }));

        void Refuse(string path, string reason) => plan.Settled.Add(new ItemOutcome(path, OutcomeState.Failed, reason));
        var pending = new List<(TransferSource Source, bool SamePlace)>();
        // Most selections share a few parent folders; compare each parent with the destination once.
        var parents = new Dictionary<string, (bool SamePlace, bool Crosses)>(StringComparer.OrdinalIgnoreCase);
        var omissions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in top)
        {
            ct.ThrowIfCancellationRequested();
            if (PathRelations.IsRoot(path)) { Refuse(path, "A whole drive or share can’t be copied or moved."); continue; }
            var probe = FileSystemProbe.Probe(path);
            if (probe.Status is not (Availability.Found or Availability.Folder)) { Refuse(path, probe.Detail ?? "The item is no longer available."); continue; }
            var isDirectory = probe.Status == Availability.Folder;
            if (isDirectory && PathRelations.IsSameOrInside(destination, path)) { Refuse(path, "A folder can’t be placed inside itself."); continue; }

            var parent = Path.GetDirectoryName(path)!;
            if (!parents.TryGetValue(parent, out var relation)) parents[parent] = relation = (PathRelations.AreSameItem(parent, destination), CrossesDrives(kind, parent, destination));
            var samePlace = relation.SamePlace;
            if (samePlace && kind == TransferKind.Move)
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Skipped, "Already in this folder.") { Reason = SkipReason.AlreadyThere });
                continue;
            }
            if (CheckLinks(kind, relation.Crosses, path, isDirectory, probe.IsSpecial, ct, out var omits) is { } problem) { Refuse(path, problem); continue; }
            if (omits is not null) omissions[path] = omits;
            pending.Add((new TransferSource(path, Path.GetFileName(path), isDirectory, probe.Size, probe.Modified), samePlace));
        }
        Allocate(plan, pending, ct, omissions);
        return plan;
    }

    public static TransferPlan PlanDownloads(IEnumerable<TransferSource> urls, string destination, CancellationToken ct = default)
    {
        var plan = new TransferPlan(TransferKind.Download, destination);
        var list = urls.ToList();
        if (CheckDestination(plan, list.Select(u => u.Path)))
            Allocate(plan, list.Select(u => (u with { Name = SafeFileName.From(u.Name) }, false)), ct);
        return plan;
    }

    private static bool CheckDestination(TransferPlan plan, IEnumerable<string> sources)
    {
        var probe = FileSystemProbe.Probe(plan.Destination);
        if (probe.Status == Availability.Folder) { plan.Remember(plan.Destination); return true; }
        var reason = probe.Status is Availability.Missing or Availability.Found ? "The destination folder doesn’t exist." : probe.Detail;
        plan.Settled.AddRange(sources.Select(s => new ItemOutcome(s, OutcomeState.Failed, reason)));
        return false;
    }

    private static void Allocate(TransferPlan plan, IEnumerable<(TransferSource Source, bool SamePlace)> sources, CancellationToken ct, Dictionary<string, string>? omissions = null)
    {
        var names = new NameAllocator(plan.Destination);
        string? unusable = null;
        foreach (var (source, samePlace) in sources)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (unusable is not null) throw new DestinationException(unusable);
                // Duplicating in place, and two selected items sharing a name, can never mean "replace": keep both.
                var conflict = samePlace || names.IsTaken(source.Name) ? null : FindConflict(plan.Kind, source, plan.Destination);
                if (conflict is not null) names.Reserve(source.Name);
                plan.Items.Add(new PlannedTransfer(source, plan.Destination, conflict is null ? names.Take(source.Name, source.IsDirectory, ct) : source.Name, source.Path) { Conflict = conflict, Omits = omissions?.GetValueOrDefault(source.Path) });
            }
            catch (DestinationException e)
            {
                unusable = e.Message;
                plan.Settled.Add(new ItemOutcome(source.Path, OutcomeState.Failed, e.Message));
            }
        }
    }

    /// <returns>Null when the name is free, or when the "existing" item is the source itself.</returns>
    private static Conflict? FindConflict(TransferKind kind, TransferSource source, string folder)
    {
        var target = Path.Combine(folder, source.Name);
        var existing = FileSystemProbe.Probe(target);
        if (existing.Status == Availability.Missing) return null;
        if (existing.Status is not (Availability.Found or Availability.Folder)) throw new DestinationException(existing.Detail ?? "The destination can’t be reached.");
        if (PathRelations.AreSameItem(source.Path, target)) return null;
        var existingIsFolder = existing.Status == Availability.Folder;
        // Writing to a link would change what it points to, somewhere the user never mentioned.
        // Moving a link over a file would leave neither content there.
        var isLink = NativeMethods.LinkStateOf(target) != LinkState.NotLink || ((source.IsDirectory || kind == TransferKind.Move) && NativeMethods.LinkStateOf(source.Path) != LinkState.NotLink);
        var conflict = existingIsFolder != source.IsDirectory || isLink ? ConflictKind.Mismatch : source.IsDirectory ? ConflictKind.Folder : ConflictKind.File;
        return new Conflict(conflict, source, folder, existingIsFolder, existing.Size, existing.Modified)
        {
            InvolvesLink = isLink,
            Existing = conflict == ConflictKind.File ? FileStamp.Of(target) : null,
        };
    }

    /// <summary>Whether a move has to copy everything and then delete the originals. Assumed when it can't be established.</summary>
    private static bool CrossesDrives(TransferKind kind, string from, string to) => kind == TransferKind.Move && !PathRelations.AreOnSameVolume(from, to);

    /// <summary>
    /// Links: Windows leaves them alone when it moves within a drive, but turns links to folders into empty folders when
    /// it copies. That must not look like a complete copy, and the originals must never be deleted after one.
    /// </summary>
    /// <param name="omits">What a copy would leave out.</param>
    /// <returns>Why the item can't be transferred, or null.</returns>
    private static string? CheckLinks(TransferKind kind, bool crossesDrives, string path, bool isDirectory, bool isSpecial, CancellationToken ct, out string? omits)
    {
        omits = null;
        if (kind == TransferKind.Move && !crossesDrives) return null;
        var itself = isSpecial ? NativeMethods.LinkStateOf(path) : LinkState.NotLink;
        return JudgeLinks(crossesDrives, itself, isDirectory && itself != LinkState.Unknown ? LinkScan.Of(path, ct) : LinkScan.Nothing, out omits);
    }

    internal static string? JudgeLinks(bool crossesDrives, LinkState itself, LinkScan inside, out string? omits)
    {
        omits = null;
        if (itself == LinkState.Unknown) return "This is of a kind Pathly doesn’t recognise, so it was left alone.";
        // Copying a selected link copies what it leads to, but moving it would leave that behind.
        if (crossesDrives && itself == LinkState.Link) return "This is a link. Links can’t be moved to another drive.";
        if (crossesDrives)
        {
            if (inside.Folders + inside.Files is var all and > 0) return $"Contains {(all == 1 ? "1 link" : $"{all:N0} links")}, which would be lost on another drive. Nothing was moved.";
            return inside is { Complete: true, Unrecognised: 0 } ? null : "Some of its contents can’t be inspected, so it isn’t certain that everything would reach the other drive. Nothing was moved.";
        }
        var parts = new List<string>();
        if (inside.Folders > 0) parts.Add(inside.Folders == 1 ? "Contains 1 link to another folder. What it leads to isn’t copied: it becomes an empty folder in the copy."
            : $"Contains {inside.Folders:N0} links to other folders. What they lead to isn’t copied: they become empty folders in the copy.");
        if (inside.Unrecognised > 0) parts.Add($"Contains {(inside.Unrecognised == 1 ? "1 special item" : $"{inside.Unrecognised:N0} special items")} of a kind Pathly doesn’t recognise, which may not be copied.");
        if (!inside.Complete) parts.Add("Some of its contents can’t be read, so the copy may be incomplete.");
        if (parts.Count > 0) omits = string.Join(" ", parts);
        return null;
    }

    /// <param name="ask">Receives a conflict and how many of the same kind are waiting behind it; returns null to cancel everything.</param>
    /// <returns>False if the user cancelled. Nothing has been changed on disk in either case.</returns>
    public static async Task<bool> ResolveConflictsAsync(TransferPlan plan, Func<Conflict, int, Task<ConflictDecision?>> ask, CancellationToken ct = default)
    {
        var names = new Dictionary<string, NameAllocator>(StringComparer.OrdinalIgnoreCase);
        NameAllocator NamesIn(string folder)
        {
            if (!names.TryGetValue(folder, out var allocator)) names[folder] = allocator = new NameAllocator(folder);
            return allocator;
        }
        foreach (var item in plan.Items) NamesIn(item.TargetFolder).Reserve(item.TargetName);

        var dropped = new HashSet<PlannedTransfer>();
        void Settle(PlannedTransfer item, ItemOutcome outcome)
        {
            dropped.Add(item);
            if (item.Root == item.Source.Path) plan.Settled.Add(outcome); else plan.SettledInside.Add((item.Root, outcome));
        }

        // Folders first: merging one can uncover file conflicts, and by then their total is known.
        foreach (var kind in new[] { ConflictKind.Folder, ConflictKind.Mismatch, ConflictKind.File })
        {
            var conflicts = plan.Items.Where(i => i.Conflict?.Kind == kind).ToList();
            ConflictChoice? forAll = null;
            for (var i = 0; i < conflicts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = conflicts[i];
                if (forAll is not { } choice)
                {
                    if (await ask(item.Conflict!, conflicts.Count - i - 1) is not { } decision) return false;
                    choice = decision.Choice;
                    if (decision.ApplyToAll) forAll = choice;
                }
                switch (choice)
                {
                    case ConflictChoice.Replace when item.Conflict!.CanReplace:
                        item.Replace = true;
                        break;
                    case ConflictChoice.Merge when kind == ConflictKind.Folder:
                        dropped.Add(item);
                        var inside = await Task.Run(() => ExpandMerge(plan, item, ct), ct);
                        foreach (var child in inside) NamesIn(child.TargetFolder).Reserve(child.TargetName);
                        plan.Items.AddRange(inside);
                        break;
                    case ConflictChoice.KeepBoth:
                        try { item.TargetName = await Task.Run(() => NamesIn(item.TargetFolder).Take(item.Source.Name, item.Source.IsDirectory, ct), ct); }
                        catch (DestinationException e) { Settle(item, new ItemOutcome(item.Source.Path, OutcomeState.Failed, e.Message)); }
                        break;
                    default:
                        Settle(item, new ItemOutcome(item.Source.Path, OutcomeState.Skipped, "Skipped: an item with this name already exists.") { Reason = SkipReason.ByChoice });
                        break;
                }
            }
        }
        plan.Items = plan.Items.Where(i => !dropped.Contains(i)).ToList();
        return true;
    }

    /// <summary>
    /// Replaces one "merge this folder" with a separate step for each thing inside it, so clashing files surface as
    /// their own conflicts and anything that exists only at the destination is never mentioned to Windows at all.
    /// </summary>
    private static List<PlannedTransfer> ExpandMerge(TransferPlan plan, PlannedTransfer folder, CancellationToken ct)
    {
        var steps = new List<PlannedTransfer>();
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((folder.Source.Path, folder.TargetPath));
        while (pending.TryPop(out var pair))
        {
            ct.ThrowIfCancellationRequested();
            plan.Merges.Add(new MergedFolder(pair.Source, pair.Target, folder.Root));
            plan.Remember(pair.Target);
            var crosses = CrossesDrives(plan.Kind, pair.Source, pair.Target);
            try
            {
                foreach (var child in new DirectoryInfo(pair.Source).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    var isDirectory = child.Attributes.HasFlag(FileAttributes.Directory);
                    var source = new TransferSource(child.FullName, child.Name, isDirectory, (child as FileInfo)?.Length, child.LastWriteTime);
                    var isSpecial = child.Attributes.HasFlag(FileAttributes.ReparsePoint);
                    if (isSpecial && (isDirectory ? plan.Kind == TransferKind.Copy || crosses : crosses) && NativeMethods.LinkStateOf(child.FullName) == LinkState.Link)
                    {
                        plan.SettledInside.Add((folder.Root, new ItemOutcome(child.FullName, OutcomeState.Skipped, $"“{child.Name}” is a link to another {(isDirectory ? "folder" : "file")} and is left out.") { Reason = SkipReason.Link }));
                        continue;
                    }
                    var conflict = FindConflict(plan.Kind, source, pair.Target);
                    if (conflict?.Kind == ConflictKind.Folder) pending.Push((child.FullName, Path.Combine(pair.Target, child.Name)));
                    else if (CheckLinks(plan.Kind, crosses, child.FullName, isDirectory, isSpecial, ct, out var omits) is { } problem)
                        plan.SettledInside.Add((folder.Root, new ItemOutcome(child.FullName, OutcomeState.Failed, problem)));
                    else steps.Add(new PlannedTransfer(source, pair.Target, child.Name, folder.Root) { Conflict = conflict, Omits = omits });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                plan.SettledInside.Add((folder.Root, new ItemOutcome(pair.Source, OutcomeState.Failed, e is DestinationException ? e.Message : ShellErrors.Describe(e.HResult))));
            }
        }
        return steps;
    }
}
