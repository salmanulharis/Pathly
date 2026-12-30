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
        var parents = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in top)
        {
            ct.ThrowIfCancellationRequested();
            if (PathRelations.IsRoot(path)) { Refuse(path, "A whole drive or share can’t be copied or moved."); continue; }
            var probe = FileSystemProbe.Probe(path);
            if (probe.Status is not (Availability.Found or Availability.Folder)) { Refuse(path, probe.Detail ?? "The item is no longer available."); continue; }
            var isDirectory = probe.Status == Availability.Folder;
            if (isDirectory && PathRelations.IsSameOrInside(destination, path)) { Refuse(path, "A folder can’t be placed inside itself."); continue; }

            var parent = Path.GetDirectoryName(path)!;
            if (!parents.TryGetValue(parent, out var samePlace)) parents[parent] = samePlace = PathRelations.AreSameItem(parent, destination);
            if (samePlace && kind == TransferKind.Move)
            {
                plan.Settled.Add(new ItemOutcome(path, OutcomeState.Skipped, "Already in this folder.") { Reason = SkipReason.AlreadyThere });
                continue;
            }
            string? note = null;
            if (isDirectory && CheckLinks(kind, path, destination, ct, out note) is { } problem) { Refuse(path, problem); continue; }
            if (note is not null) notes[path] = note;
            pending.Add((new TransferSource(path, Path.GetFileName(path), isDirectory, probe.Size, probe.Modified), samePlace));
        }
        Allocate(plan, pending, ct, notes);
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

    private static void Allocate(TransferPlan plan, IEnumerable<(TransferSource Source, bool SamePlace)> sources, CancellationToken ct, Dictionary<string, string>? notes = null)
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
                var conflict = samePlace || names.IsTaken(source.Name) ? null : FindConflict(source, plan.Destination);
                if (conflict is not null) names.Reserve(source.Name);
                plan.Items.Add(new PlannedTransfer(source, plan.Destination, conflict is null ? names.Take(source.Name, source.IsDirectory, ct) : source.Name, source.Path) { Conflict = conflict, Note = notes?.GetValueOrDefault(source.Path) });
            }
            catch (DestinationException e)
            {
                unusable = e.Message;
                plan.Settled.Add(new ItemOutcome(source.Path, OutcomeState.Failed, e.Message));
            }
        }
    }

    /// <returns>Null when the name is free, or when the "existing" item is the source itself.</returns>
    private static Conflict? FindConflict(TransferSource source, string folder)
    {
        var target = Path.Combine(folder, source.Name);
        var existing = FileSystemProbe.Probe(target);
        if (existing.Status == Availability.Missing) return null;
        if (existing.Status is not (Availability.Found or Availability.Folder)) throw new DestinationException(existing.Detail ?? "The destination can’t be reached.");
        if (PathRelations.AreSameItem(source.Path, target)) return null;
        var existingIsFolder = existing.Status == Availability.Folder;
        // Writing to a link would change what it points to, somewhere the user never mentioned.
        var isLink = NativeMethods.LinkStateOf(target) != LinkState.NotLink || (source.IsDirectory && NativeMethods.LinkStateOf(source.Path) != LinkState.NotLink);
        var kind = existingIsFolder != source.IsDirectory || isLink ? ConflictKind.Mismatch : source.IsDirectory ? ConflictKind.Folder : ConflictKind.File;
        return new Conflict(kind, source, folder, existingIsFolder, existing.Size, existing.Modified)
        {
            InvolvesLink = isLink,
            Existing = kind == ConflictKind.File ? FileStamp.Of(target) : null,
        };
    }

    /// <summary>
    /// Links inside a folder: Windows leaves them alone when it moves within a drive, but turns links to folders into
    /// empty folders when it copies. That must not look like a complete copy.
    /// </summary>
    /// <returns>Why the folder can't be transferred, or null.</returns>
    private static string? CheckLinks(TransferKind kind, string folder, string destination, CancellationToken ct, out string? note)
    {
        note = null;
        var crossesDrives = kind == TransferKind.Move && !PathRelations.AreOnSameVolume(Path.GetDirectoryName(folder)!, destination);
        return kind == TransferKind.Move && !crossesDrives ? null : JudgeLinks(crossesDrives, NativeMethods.LinkStateOf(folder), CountLinks(folder, ct), out note);
    }

    internal static string? JudgeLinks(bool crossesDrives, LinkState folder, int inside, out string? note)
    {
        note = null;
        if (folder == LinkState.Unknown) return "This folder is of a kind Pathly doesn’t recognise, so it was left alone.";
        if (crossesDrives && folder == LinkState.Link) return "This is a link to another folder. Links can’t be moved to another drive.";
        if (inside == 0) return null;
        var links = inside == 1 ? "1 link to another folder" : $"{inside} links to other folders";
        if (crossesDrives) return $"Contains {links}, which would be lost on another drive. Nothing was moved.";
        note = $"Contains {links}. What they lead to wasn’t copied: they are empty folders in the copy.";
        return null;
    }

    private static int CountLinks(string folder, CancellationToken ct)
    {
        var count = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None };
        var entries = new System.IO.Enumeration.FileSystemEnumerable<bool>(folder, (ref System.IO.Enumeration.FileSystemEntry e) => e.IsDirectory && e.Attributes.HasFlag(FileAttributes.ReparsePoint) && NativeMethods.LinkStateOf(e.ToFullPath()) != LinkState.NotLink, options)
        {
            ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.Attributes.HasFlag(FileAttributes.ReparsePoint) || NativeMethods.LinkStateOf(e.ToFullPath()) == LinkState.NotLink,
        };
        try { foreach (var isLink in entries) { ct.ThrowIfCancellationRequested(); if (isLink) count++; } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the transfer itself will report it
        return count;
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
            try
            {
                foreach (var child in new DirectoryInfo(pair.Source).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    var isDirectory = child.Attributes.HasFlag(FileAttributes.Directory);
                    var source = new TransferSource(child.FullName, child.Name, isDirectory, (child as FileInfo)?.Length, child.LastWriteTime);
                    var conflict = FindConflict(source, pair.Target);
                    if (conflict?.Kind == ConflictKind.Folder) pending.Push((child.FullName, Path.Combine(pair.Target, child.Name)));
                    else if (isDirectory && conflict is null && child.Attributes.HasFlag(FileAttributes.ReparsePoint) && NativeMethods.LinkStateOf(child.FullName) != LinkState.NotLink &&
                        (plan.Kind == TransferKind.Copy || !PathRelations.AreOnSameVolume(pair.Source, pair.Target)))
                        plan.SettledInside.Add((folder.Root, new ItemOutcome(child.FullName, OutcomeState.Skipped, $"“{child.Name}” is a link to another folder and was left out.") { Reason = SkipReason.Link }));
                    else
                    {
                        string? note = null;
                        if (isDirectory && conflict is null && CheckLinks(plan.Kind, child.FullName, pair.Target, ct, out note) is { } problem)
                            plan.SettledInside.Add((folder.Root, new ItemOutcome(child.FullName, OutcomeState.Failed, problem)));
                        else steps.Add(new PlannedTransfer(source, pair.Target, child.Name, folder.Root) { Conflict = conflict, Note = note });
                    }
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
