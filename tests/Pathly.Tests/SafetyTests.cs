using System.Diagnostics;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Core.Native;
using Pathly.Core.Operations;
using static Pathly.Tests.OperationTests;

namespace Pathly.Tests;

/// <summary>Regression tests for the ways an operation could lose or overwrite something.</summary>
public class SafetyTests
{
    private static void Junction(string link, string target) =>
        Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!.WaitForExit();

    private static ConflictDecision? Decide(Conflict c, ConflictChoice file) => new(c.Kind == ConflictKind.Folder ? ConflictChoice.Merge : file, false);

    // ---------- Folder merge ----------

    [Theory]
    [InlineData(TransferKind.Copy)]
    [InlineData(TransferKind.Move)]
    public async Task Merging_asks_about_each_file_inside_and_never_replaces_silently(TransferKind kind)
    {
        using var t = new TempFolder();
        foreach (var n in new[] { "replace", "skip", "both" }) { t.File($@"src\box\deep\{n}.txt", "new"); t.File($@"dest\box\deep\{n}.txt", "old"); }
        t.File(@"src\box\fresh.txt", "fresh"); t.File(@"src\box\newdir\x.txt", "x"); t.File(@"dest\box\only here.txt", "keep");
        var asked = new List<string>();
        var r = await TransferWithMoves(kind, t.At("dest"), [t.At("src", "box")], (c, _) =>
        {
            asked.Add($"{c.Kind}:{c.Source.Name}");
            return Decide(c, c.Source.Name switch { "replace.txt" => ConflictChoice.Replace, "skip.txt" => ConflictChoice.Skip, _ => ConflictChoice.KeepBoth });
        });
        Assert.Equal(["Folder:box", "File:both.txt", "File:replace.txt", "File:skip.txt"], asked.Take(1).Concat(asked.Skip(1).Order()));
        string Read(params string[] p) => File.ReadAllText(t.At(["dest", "box", .. p]));
        Assert.Equal(("new", "old", "old", "new"), (Read("deep", "replace.txt"), Read("deep", "skip.txt"), Read("deep", "both.txt"), Read("deep", "both (2).txt")));
        Assert.Equal(("fresh", "x", "keep"), (Read("fresh.txt"), Read("newdir", "x.txt"), Read("only here.txt")));

        var outcome = Assert.Single(r.Outcomes);
        Assert.Equal(OutcomeState.Succeeded, outcome.State);
        Assert.Contains("1 file inside skipped", outcome.Message);
        // The skipped file stays at the source and can be moved later; everything else is gone from there.
        var left = Directory.GetFiles(t.At("src"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(kind == TransferKind.Move, outcome.StillToMove);
        Assert.Equal(kind == TransferKind.Move ? ["skip.txt"] : ["both.txt", "fresh.txt", "replace.txt", "skip.txt", "x.txt"], left);
        if (kind == TransferKind.Move) Assert.Equal(t.At("dest", "box", "deep", "both (2).txt"), r.Moved[t.At("src", "box", "deep", "both.txt")]);
    }

    [Fact]
    public async Task A_complete_merge_move_removes_the_emptied_folders_and_reports_every_new_location()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a\1.txt"); t.File(@"src\box\2.txt"); t.Folder(@"dest\box\a");
        var r = await TransferWithMoves(TransferKind.Move, t.At("dest"), [t.At("src", "box")], (c, _) => Decide(c, ConflictChoice.Skip));
        Assert.False(r.Outcomes.Single().StillToMove);
        Assert.False(Directory.Exists(t.At("src", "box")));
        Assert.Equal(t.At("dest", "box"), r.Moved[t.At("src", "box")]);
        Assert.Equal(t.At("dest", "box", "a", "1.txt"), r.Moved[t.At("src", "box", "a", "1.txt")]);
    }

    [Fact]
    public async Task Apply_to_all_covers_only_conflicts_of_the_same_kind()
    {
        using var t = new TempFolder();
        foreach (var box in new[] { "b1", "b2" }) { t.File($@"src\{box}\f.txt", "new"); t.File($@"dest\{box}\f.txt", "old"); }
        t.File(@"src\b1\odd", "file"); t.File(@"dest\b1\odd\inner.txt", "inner"); // a file meets a folder
        var asked = new List<(ConflictKind, int)>();
        await Transfer(TransferKind.Copy, t.At("dest"), [t.At("src", "b1"), t.At("src", "b2")], (c, n) =>
        {
            asked.Add((c.Kind, n));
            return new(c.Kind switch { ConflictKind.Folder => ConflictChoice.Merge, ConflictKind.File => ConflictChoice.Replace, _ => ConflictChoice.Replace }, true);
        });
        Assert.Equal([(ConflictKind.Folder, 1), (ConflictKind.Mismatch, 0), (ConflictKind.File, 1)], asked);
        Assert.Equal("new", File.ReadAllText(t.At("dest", "b2", "f.txt")));
        Assert.Equal("inner", File.ReadAllText(t.At("dest", "b1", "odd", "inner.txt"))); // "replace" is not possible here, so it was skipped
    }

    [Fact]
    public async Task Cancelling_at_any_question_changes_nothing()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a.txt", "new"); t.File(@"src\box\b.txt", "b"); t.File(@"dest\box\a.txt", "old");
        var plan = TransferPlanner.PlanFiles(TransferKind.Move, [t.At("src", "box")], t.At("dest"));
        Assert.False(await TransferPlanner.ResolveConflictsAsync(plan, (c, _) => Task.FromResult(c.Kind == ConflictKind.Folder ? Decide(c, default) : null)));
        Assert.Equal("old", File.ReadAllText(t.At("dest", "box", "a.txt")));
        Assert.Equal(["a.txt"], Directory.GetFiles(t.At("dest", "box")).Select(Path.GetFileName));
        Assert.Equal(2, Directory.GetFiles(t.At("src", "box")).Length);
    }

    [Fact]
    public async Task A_locked_file_makes_a_merge_a_retryable_partial_failure()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a.txt"); var locked = t.File(@"src\box\locked.txt", "mine"); t.Folder(@"dest\box");
        TransferResult r;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r = await TransferWithMoves(TransferKind.Move, t.At("dest"), [t.At("src", "box")], (c, _) => Decide(c, default));
        var outcome = Assert.Single(r.Outcomes);
        Assert.Equal((OutcomeState.Failed, true), (outcome.State, outcome.StillToMove));
        Assert.Contains("locked.txt", outcome.Message);
        Assert.True(File.Exists(t.At("dest", "box", "a.txt")) && File.Exists(locked));

        // The same request again finishes the job.
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Move, t.At("dest"), [t.At("src", "box")], (c, _) => Decide(c, default)));
        Assert.Equal("mine", File.ReadAllText(t.At("dest", "box", "locked.txt")));
        Assert.False(Directory.Exists(t.At("src", "box")));
    }

    [Fact]
    public async Task Cancelling_during_a_merge_keeps_what_was_not_moved()
    {
        using var t = new TempFolder();
        for (var i = 0; i < 300; i++) t.File($@"src\box\{i:000}.txt", i.ToString());
        t.Folder(@"dest\box");
        using var cts = new CancellationTokenSource();
        var r = await TransferWithMoves(TransferKind.Move, t.At("dest"), [t.At("src", "box")], (c, _) => Decide(c, default), cts.Token, p => { if (p.ItemsDone >= 20) cts.Cancel(); });
        var outcome = Assert.Single(r.Outcomes);
        Assert.Equal((OutcomeState.Cancelled, true), (outcome.State, outcome.StillToMove));
        int source = Directory.GetFiles(t.At("src", "box")).Length, target = Directory.GetFiles(t.At("dest", "box")).Length;
        Assert.True(source > 0 && target > 0);
        Assert.Equal(300, source + target);
        Assert.Equal(target, r.Moved.Count);
    }

    [Fact]
    public async Task Links_are_never_merged_into()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a.txt", "new"); t.File(@"elsewhere\a.txt", "old"); t.Folder("dest");
        Junction(t.At("dest", "box"), t.At("elsewhere"));
        AssertAll(OutcomeState.Skipped, await Transfer(TransferKind.Copy, t.At("dest"), [t.At("src", "box")], (c, _) =>
        {
            Assert.Equal(ConflictKind.Mismatch, c.Kind);
            return new(ConflictChoice.Replace, false);
        }));
        Assert.Equal("old", File.ReadAllText(t.At("elsewhere", "a.txt")));
        Directory.Delete(t.At("dest", "box"));
    }

    // ---------- Destination changes ----------

    [Fact]
    public async Task A_target_that_changed_after_the_question_is_not_replaced()
    {
        using var t = new TempFolder();
        foreach (var n in new[] { "a", "b", "c" }) { t.File($"{n}.txt", "new " + n); t.File($@"dest\{n}.txt", "old"); }
        var plan = TransferPlanner.PlanFiles(TransferKind.Move, [t.At("a.txt"), t.At("b.txt"), t.At("c.txt")], t.At("dest"));
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, true)));
        t.File(@"dest\b.txt", "edited by someone else");
        var r = (await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes.ToDictionary(o => Path.GetFileName(o.Source));
        Assert.Equal((OutcomeState.Skipped, SkipReason.TargetChanged, true), (r["b.txt"].State, r["b.txt"].Reason, r["b.txt"].StillToMove));
        Assert.Equal(("edited by someone else", "new b"), (File.ReadAllText(t.At("dest", "b.txt")), File.ReadAllText(t.At("b.txt"))));
        Assert.Equal(("new a", "new c"), (File.ReadAllText(t.At("dest", "a.txt")), File.ReadAllText(t.At("dest", "c.txt"))));
    }

    /// <summary>Same name, size, creation and modification time: only the file system's own identity tells them apart.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_target_with_identical_details_but_different_content_is_not_replaced(bool sameFile)
    {
        using var t = new TempFolder();
        string source = t.File("a.txt", "new"), target = t.File(@"dest\a.txt", "old");
        var plan = TransferPlanner.PlanFiles(TransferKind.Copy, [source], t.At("dest"));
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, false)));
        var (created, modified) = (File.GetCreationTimeUtc(target), File.GetLastWriteTimeUtc(target));
        if (!sameFile) File.Move(target, t.At("dest", "moved away.txt"));
        File.WriteAllText(target, "OLD");
        File.SetCreationTimeUtc(target, created);
        File.SetLastWriteTimeUtc(target, modified);
        Assert.Equal((3, modified), (new FileInfo(target).Length, File.GetLastWriteTimeUtc(target)));
        var outcome = Assert.Single((await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes);
        Assert.Equal(SkipReason.TargetChanged, outcome.Reason);
        Assert.Equal("OLD", File.ReadAllText(target));
    }

    [Fact]
    public async Task A_target_or_destination_swapped_for_a_link_receives_nothing()
    {
        using var t = new TempFolder();
        string a = t.File("a.txt", "new"), b = t.File("b.txt", "new"), precious = t.File(@"elsewhere\a.txt", "precious");
        t.File(@"dest\a.txt", "old");
        var plan = TransferPlanner.PlanFiles(TransferKind.Copy, [a, b], t.At("dest"));
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, false)));
        Directory.Move(t.At("dest"), t.At("real dest"));
        Junction(t.At("dest"), t.At("elsewhere"));
        var r = (await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes;
        AssertAll(OutcomeState.Failed, r);
        Assert.Contains("leads somewhere else", r[0].Message);
        Assert.Equal(("precious", 1), (File.ReadAllText(precious), Directory.GetFiles(t.At("elsewhere")).Length));
        Directory.Delete(t.At("dest"));
    }

    /// <summary>Creating links to files needs Developer Mode or an administrator.</summary>
    private sealed class FileLinkFactAttribute : FactAttribute
    {
        public FileLinkFactAttribute()
        {
            using var t = new TempFolder();
            try { File.CreateSymbolicLink(t.At("link"), t.File("file")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip = "This account may not create symbolic links."; }
        }
    }

    [FileLinkFact]
    public async Task A_link_to_a_file_is_copied_with_its_content_but_never_moved_over_another_file()
    {
        using var t = new TempFolder();
        var target = t.File("target.txt", "content");
        t.File(@"dest\link.txt", "old"); t.Folder("fresh");
        File.CreateSymbolicLink(t.At("link.txt"), target);
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Copy, t.At("fresh"), [t.At("link.txt")]));
        Assert.Equal(("content", null), (File.ReadAllText(t.At("fresh", "link.txt")), new FileInfo(t.At("fresh", "link.txt")).LinkTarget));
        AssertAll(OutcomeState.Skipped, await Transfer(TransferKind.Move, t.At("dest"), [t.At("link.txt")], (c, _) => { Assert.False(c.CanReplace); return new(ConflictChoice.Replace, false); }));
        Assert.Equal("old", File.ReadAllText(t.At("dest", "link.txt")));
        if (OverLoopback(t.At("fresh")) is not { } share) return;
        t.Folder("empty");
        var r = await Transfer(TransferKind.Move, share[..^5] + "empty", [t.At("link.txt")]);
        Assert.Contains("can’t be moved to another drive", Assert.Single(r).Message);
        Assert.NotNull(new FileInfo(t.At("link.txt")).LinkTarget);
    }

    [FileLinkFact]
    public async Task A_file_link_at_the_destination_cannot_be_replaced()
    {
        using var t = new TempFolder();
        string a = t.File("a.txt", "new"), precious = t.File("precious.txt", "precious");
        t.Folder("dest");
        File.CreateSymbolicLink(t.At("dest", "a.txt"), precious);
        AssertAll(OutcomeState.Skipped, await Transfer(TransferKind.Copy, t.At("dest"), [a], (c, _) =>
        {
            Assert.True(c is { Kind: ConflictKind.Mismatch, InvolvesLink: true, CanReplace: false });
            return new(ConflictChoice.Replace, false);
        }));
        Assert.Equal("precious", File.ReadAllText(precious));
    }

    [Fact]
    public async Task Where_files_have_no_identity_replacing_is_not_possible()
    {
        var conflict = new Conflict(ConflictKind.File, new TransferSource(@"C:\a.txt", "a.txt"), @"C:\dest", false, 3, DateTime.Now);
        Assert.False(conflict.CanReplace);
        var plan = new TransferPlan(TransferKind.Copy, @"C:\dest");
        plan.Items.Add(new PlannedTransfer(conflict.Source, @"C:\dest", "a.txt", @"C:\a.txt") { Conflict = conflict });
        Assert.True(await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, false))));
        Assert.Equal(OutcomeState.Skipped, Assert.Single(plan.Settled).State);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void Two_missing_identities_never_prove_that_a_folder_is_the_same()
    {
        FileId a = new(1, 0, 2), b = new(1, 0, 3);
        FolderPlace none = new(null, null), pathOnly = new(null, @"X:\dest"), full = new(a, @"X:\dest");
        Assert.Equal(PlaceState.Unverifiable, none.Compare(none));
        Assert.Equal(PlaceState.Unverifiable, pathOnly.Compare(pathOnly));
        Assert.Equal(PlaceState.Changed, pathOnly.Compare(new(null, @"X:\other")));
        Assert.Equal(PlaceState.Changed, pathOnly.Compare(none));
        Assert.Equal(PlaceState.Changed, full.Compare(none)); // it could be identified before
        Assert.Equal(PlaceState.Changed, full.Compare(pathOnly));
        Assert.Equal(PlaceState.Changed, full.Compare(new(b, @"X:\dest")));
        Assert.Equal(PlaceState.Changed, full.Compare(new(a, @"X:\other")));
        Assert.Equal(PlaceState.Verified, full.Compare(new(a, @"x:\DEST")));
        Assert.Contains("wasn’t checked", new TransferPlan(TransferKind.Copy, @"C:\").WhyNotInto(@"C:\", replacing: false));
    }

    [Theory]
    [InlineData(TransferKind.Copy)]
    [InlineData(TransferKind.Move)]
    public async Task Where_the_destination_has_no_identity_files_are_added_but_never_replaced(TransferKind kind)
    {
        using var t = new TempFolder();
        string clash = t.File("clash.txt", "new"), free = t.File("free.txt", "new");
        t.File(@"dest\clash.txt", "old");
        var plan = TransferPlanner.PlanFiles(kind, [clash, free], t.At("dest"));
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, false)));
        plan.Remember(t.At("dest"), new FolderPlace(null, NativeMethods.FinalPath(t.At("dest")))); // as some network drives and RAM disks answer
        var r = (await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes;
        Assert.Equal(OutcomeState.Succeeded, r.Single(o => o.Source == free).State);
        Assert.Equal(OutcomeState.Failed, r.Single(o => o.Source == clash).State);
        Assert.Equal(("old", "new"), (File.ReadAllText(t.At("dest", "clash.txt")), File.ReadAllText(clash)));
    }

    [Fact]
    public async Task A_folder_inside_a_merge_that_is_swapped_receives_nothing_and_keeps_what_it_had()
    {
        using var t = new TempFolder();
        t.File(@"src\box\in\a.txt", "new"); t.File(@"src\box\b.txt", "new"); t.File(@"dest\box\in\only here.txt", "keep");
        var plan = TransferPlanner.PlanFiles(TransferKind.Move, [t.At("src", "box")], t.At("dest"));
        await TransferPlanner.ResolveConflictsAsync(plan, (c, _) => Task.FromResult(Decide(c, default)));
        Directory.Move(t.At("dest", "box", "in"), t.At("in away"));
        t.File(@"dest\box\in\somebody else's.txt", "theirs");
        var outcome = Assert.Single((await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes);
        Assert.Equal((OutcomeState.Failed, true), (outcome.State, outcome.StillToMove));
        Assert.Equal(["somebody else's.txt"], Directory.GetFiles(t.At("dest", "box", "in")).Select(Path.GetFileName));
        Assert.True(File.Exists(t.At("src", "box", "in", "a.txt")) && File.Exists(t.At("in away", "only here.txt")) && File.Exists(t.At("dest", "box", "b.txt")));
    }

    [Fact]
    public async Task A_destination_that_disappears_fails_without_touching_the_sources()
    {
        using var t = new TempFolder();
        var source = t.File("a.txt", "a");
        var plan = TransferPlanner.PlanFiles(TransferKind.Move, [source], t.Folder("dest"));
        Directory.Delete(t.At("dest"));
        AssertAll(OutcomeState.Failed, (await ShellFileOperations.TransferAsync(plan, null, default)).Outcomes);
        Assert.True(File.Exists(source) && !Directory.Exists(t.At("dest")));
    }

    // ---------- Moving to another volume ----------

    /// <summary>
    /// This PC's own drive reached through its built-in share. To Windows that is another volume, so it copies and then deletes,
    /// over the real network file system. Only this test's disposable folder is used.
    /// </summary>
    private static string? OverLoopback(string path)
    {
        var share = $@"\\localhost\{path[0]}${path[2..]}";
        return Directory.Exists(share) ? share : null;
    }

    private sealed class LoopbackFactAttribute : FactAttribute
    {
        public LoopbackFactAttribute() { if (OverLoopback(Path.GetTempPath()) is null) Skip = @"\\localhost\C$ isn't available. It needs an administrator account and file sharing."; }
    }

    [LoopbackFact]
    public async Task Moving_to_another_volume_only_removes_what_arrived()
    {
        using var t = new TempFolder();
        t.File(@"box\one.txt", "1"); t.File(@"box\deep\three.txt", "3"); t.Folder("dest");
        var locked = t.File(@"box\deep\locked.txt", "2");
        var dest = OverLoopback(t.At("dest"))!;
        Assert.False(PathRelations.AreOnSameVolume(t.Root, dest));
        Assert.True(PathRelations.AreSameItem(t.At("dest"), dest));
        ItemOutcome first;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            first = Assert.Single(await Transfer(TransferKind.Move, dest, [t.At("box")]));
        Assert.Equal((OutcomeState.Failed, true), (first.State, first.StillToMove));
        Assert.Equal("2", File.ReadAllText(locked));
        Assert.Equal(("1", "3"), (File.ReadAllText(t.At("dest", "box", "one.txt")), File.ReadAllText(t.At("dest", "box", "deep", "three.txt"))));
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Move, dest, [t.At("box")], (c, _) => Decide(c, default)));
        Assert.Equal("2", File.ReadAllText(t.At("dest", "box", "deep", "locked.txt")));
        Assert.False(Directory.Exists(t.At("box")));
    }

    [LoopbackFact]
    public async Task Links_and_unreadable_contents_stop_a_move_to_another_volume()
    {
        using var t = new TempFolder();
        t.File(@"linked\a.txt"); t.File(@"plain\a.txt"); t.File(@"real\precious.txt", "precious"); t.File(@"hidden\in\a.txt"); t.Folder("dest");
        Junction(t.At("linked", "out"), t.At("real"));
        Junction(t.At("top"), t.At("real"));
        var dest = OverLoopback(t.At("dest"))!;
        var inner = new DirectoryInfo(t.At("hidden", "in"));
        System.Security.AccessControl.FileSystemAccessRule deny = new(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var rules = inner.GetAccessControl();
        rules.AddAccessRule(deny);
        inner.SetAccessControl(rules);
        List<ItemOutcome> r;
        try { r = await Transfer(TransferKind.Move, dest, [t.At("linked"), t.At("top"), t.At("hidden"), t.At("plain")]); }
        finally { rules.RemoveAccessRule(deny); inner.SetAccessControl(rules); }
        string? Message(string name) => r.Single(o => o.Source == t.At(name)).Message;
        Assert.Contains("lost on another drive", Message("linked"));
        Assert.Contains("can’t be moved to another drive", Message("top"));
        Assert.Contains("can’t be inspected", Message("hidden"));
        Assert.Equal(OutcomeState.Succeeded, r.Single(o => o.Source == t.At("plain")).State);
        Assert.Equal(["plain"], Directory.GetDirectories(t.At("dest")).Select(Path.GetFileName));
        Assert.True(File.Exists(t.At("hidden", "in", "a.txt")) && File.Exists(t.At("linked", "out", "precious.txt")));
        Directory.Delete(t.At("linked", "out")); Directory.Delete(t.At("top"));
    }

    [LoopbackFact]
    public async Task Cancelling_a_move_to_another_volume_loses_nothing()
    {
        using var t = new TempFolder();
        for (var i = 0; i < 200; i++) t.File($@"box\{i:000}.txt", i.ToString());
        t.Folder("dest");
        var dest = OverLoopback(t.At("dest"))!;
        using var cts = new CancellationTokenSource();
        var r = await Transfer(TransferKind.Move, dest, [t.At("box")], null, cts.Token, p => { if (p.Fraction > 0.2) cts.Cancel(); });
        Assert.NotEqual(OutcomeState.Failed, Assert.Single(r).State);
        for (var i = 0; i < 200; i++)
            Assert.Contains(new[] { t.At("box", $"{i:000}.txt"), t.At("dest", "box", $"{i:000}.txt") }, p => File.Exists(p) && File.ReadAllText(p) == i.ToString());
    }

    // ---------- Links ----------

    [Theory]
    [InlineData(0u, 0u, LinkState.NotLink)]
    [InlineData(0x400u, 0xA0000003u, LinkState.Link)] // junction or mounted volume
    [InlineData(0x400u, 0xA000000Cu, LinkState.Link)] // symbolic link
    [InlineData(0x400u, 0x9000101Au, LinkState.NotLink)] // cloud placeholder
    [InlineData(0x400u, 0x9000F01Au, LinkState.NotLink)]
    [InlineData(0x400u, 0x80000017u, LinkState.NotLink)] // compressed by Windows
    [InlineData(0x400u, 0x80001234u, LinkState.Unknown)]
    [InlineData(0x400u, 0u, LinkState.Unknown)]
    internal void Reparse_points_are_links_content_or_unknown(uint attributes, uint tag, LinkState expected) => Assert.Equal(expected, NativeMethods.Classify(attributes, tag));

    [Fact]
    public void A_path_that_cannot_be_inspected_is_unknown_not_ordinary()
    {
        using var t = new TempFolder();
        Assert.Equal(LinkState.Unknown, NativeMethods.LinkStateOf(t.At("gone")));
        Assert.Equal(LinkState.NotLink, NativeMethods.LinkStateOf(t.Root));
    }

    /// <summary>"Couldn't look everywhere" is never read as "there are no links".</summary>
    [Theory]
    [InlineData(true, LinkState.NotLink, true, 0, 0, 0, null, null)]
    [InlineData(true, LinkState.NotLink, true, 2, 0, 0, "lost on another drive", null)]
    [InlineData(true, LinkState.NotLink, true, 0, 1, 0, "lost on another drive", null)]
    [InlineData(true, LinkState.NotLink, true, 0, 0, 1, "can’t be inspected", null)]
    [InlineData(true, LinkState.NotLink, false, 0, 0, 0, "can’t be inspected", null)]
    [InlineData(true, LinkState.Link, true, 0, 0, 0, "can’t be moved to another drive", null)]
    [InlineData(true, LinkState.Unknown, true, 0, 0, 0, "doesn’t recognise", null)]
    [InlineData(false, LinkState.Unknown, true, 0, 0, 0, "doesn’t recognise", null)]
    [InlineData(false, LinkState.NotLink, true, 0, 0, 0, null, null)]
    [InlineData(false, LinkState.NotLink, true, 0, 3, 0, null, null)] // linked files are copied with their content
    [InlineData(false, LinkState.NotLink, true, 1, 0, 0, null, "1 link to another folder")]
    [InlineData(false, LinkState.NotLink, true, 0, 0, 1, null, "1 special item")]
    [InlineData(false, LinkState.NotLink, false, 0, 0, 0, null, "may be incomplete")]
    internal void Links_and_unfinished_inspections_are_judged(bool crossesDrives, LinkState itself, bool complete, int folders, int files, int unrecognised, string? refusal, string? omission)
    {
        var actual = TransferPlanner.JudgeLinks(crossesDrives, itself, new LinkScan(complete, folders, files, unrecognised), out var omits);
        if (refusal is null) Assert.Null(actual); else Assert.Contains(refusal, actual);
        if (omission is null) Assert.Null(omits); else Assert.Contains(omission, omits);
    }

    [Fact]
    public async Task Copying_a_folder_with_links_ends_and_says_so_and_moving_keeps_them()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a.txt"); t.File(@"other\o.txt", "o"); t.Folder("copy"); t.Folder("move"); t.Folder(@"merge\box");
        Junction(t.At("src", "box", "loop"), t.At("src"));
        Junction(t.At("src", "box", "out"), t.At("other"));
        // Known before anything starts, so the user can be asked.
        Assert.Contains("2 links to other folders", Assert.Single(TransferPlanner.PlanFiles(TransferKind.Copy, [t.At("src", "box")], t.At("copy")).Omissions).What);
        Assert.Empty(TransferPlanner.PlanFiles(TransferKind.Move, [t.At("src", "box")], t.At("move")).Omissions);
        var copied = Assert.Single(await Transfer(TransferKind.Copy, t.At("copy"), [t.At("src", "box")]));
        Assert.Equal((OutcomeState.Succeeded, true), (copied.State, copied.Omitted));
        Assert.Contains("2 links to other folders", copied.Message);
        Assert.Equal(["a.txt"], Directory.GetFiles(t.At("copy"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));

        var merged = Assert.Single(await Transfer(TransferKind.Copy, t.At("merge"), [t.At("src", "box")], (c, _) => Decide(c, default)));
        Assert.Contains("link to another folder and is left out", merged.Message);
        Assert.True(merged.Omitted);
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(t.At("merge", "box")).Select(Path.GetFileName));

        var moved = Assert.Single(await Transfer(TransferKind.Move, t.At("move"), [t.At("src", "box")]));
        Assert.Equal((OutcomeState.Succeeded, null), (moved.State, moved.Message));
        Assert.Equal(t.At("other"), new DirectoryInfo(t.At("move", "box", "out")).LinkTarget);
        Assert.Equal("o", File.ReadAllText(t.At("other", "o.txt")));
        foreach (var link in new[] { "loop", "out" }) Directory.Delete(t.At("move", "box", link));
    }

    [Fact]
    public void Availability_explains_links_that_loop_and_files_kept_online()
    {
        using var t = new TempFolder();
        Junction(t.At("one"), t.At("two"));
        Junction(t.At("two"), t.At("one"));
        Assert.Contains("link", FileSystemProbe.Probe(t.At("one")).Detail);
        var file = t.File("online.txt");
        File.SetAttributes(file, FileAttributes.Offline); // what archive and cloud software sets
        var probe = FileSystemProbe.Probe(file);
        Assert.True(probe is { Status: Availability.Found, IsOnlineOnly: true } && probe.Detail!.Contains("Stored online"));
        foreach (var link in new[] { "one", "two" }) Directory.Delete(t.At(link));
    }

    // ---------- Saving ----------

    [Fact]
    public async Task A_failed_or_cancelled_save_leaves_the_existing_file_and_no_leftovers()
    {
        using var t = new TempFolder();
        var file = t.File("list.csv", "original");
        // As when the disk fills up half-way.
        await Assert.ThrowsAsync<IOException>(() => SafeFile.WriteAsync(file, async (s, _) => { await s.WriteAsync(new byte[5000]); throw new IOException("There is not enough space on the disk."); }));
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SafeFile.WriteAsync(file, async (s, _) => { await s.WriteAsync(new byte[10]); cts.Cancel(); }, cts.Token));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<Exception>(() => ListFiles.SaveAsync(file, "new"));
        File.SetAttributes(file, FileAttributes.ReadOnly);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ListFiles.SaveAsync(file, "new"));
        File.SetAttributes(file, FileAttributes.Normal);
        Assert.Equal(("original", 1), (File.ReadAllText(file), Directory.GetFiles(t.Root).Length));
        await ListFiles.SaveAsync(file, "new");
        Assert.Equal(("new", 1), (File.ReadAllText(file), Directory.GetFiles(t.Root).Length));
    }

    [Fact]
    public async Task Only_the_exact_temporary_file_is_ever_published_or_removed()
    {
        using var t = new TempFolder();
        var mine = TemporaryFile.Create(t.Root, out var stream);
        stream.Dispose();
        File.Move(mine.Path, t.At("moved by someone.txt"));
        File.WriteAllText(mine.Path, "theirs");
        Assert.ThrowsAny<IOException>(() => mine.PublishAs(t.At("result.txt"), overwrite: true));
        Assert.True(mine.CleanUp());
        Assert.Equal("theirs", File.ReadAllText(mine.Path));
        Assert.True(File.Exists(t.At("moved by someone.txt")) && !File.Exists(t.At("result.txt")));

        var ordinary = TemporaryFile.Create(t.Root, out stream);
        stream.Dispose();
        Assert.True(ordinary.CleanUp());
        Assert.False(File.Exists(ordinary.Path));
        Assert.True(ordinary.CleanUp()); // nothing left to do

        // The whole folder replaced while saving: what is there now belongs to someone else.
        t.File(@"list\list.csv", "original");
        string? unfinished = null;
        await Assert.ThrowsAnyAsync<IOException>(() => SafeFile.WriteAsync(t.At("list", "list.csv"), async (s, _) =>
        {
            await s.WriteAsync(new byte[10]);
            await s.DisposeAsync(); // Windows keeps a folder in place while a file in it is open
            unfinished = Path.GetFileName(Directory.GetFiles(t.At("list"), "*.pathly-partial").Single());
            Directory.Move(t.At("list"), t.At("list away"));
            t.File(@"list\list.csv", "theirs"); t.File($@"list\{unfinished}", "theirs too");
            throw new IOException("stopped");
        }));
        Assert.Equal(("theirs", "theirs too"), (File.ReadAllText(t.At("list", "list.csv")), File.ReadAllText(t.At("list", unfinished!))));
        Assert.Equal("original", File.ReadAllText(t.At("list away", "list.csv")));
    }

    // ---------- Selections ----------

    [Fact]
    public async Task Moving_reports_exactly_what_still_has_to_move()
    {
        using var t = new TempFolder();
        string ok = t.File("ok.txt"), locked = t.File("locked.txt"), skipped = t.File("skipped.txt"), nested = t.File(@"dir\in.txt"), there = t.File(@"dest\there.txt");
        t.File(@"dest\skipped.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var r = await Transfer(TransferKind.Move, t.At("dest"), [ok, locked, skipped, t.At("dir"), nested, there], (_, _) => new(ConflictChoice.Skip, false));
        Assert.Equal([locked, skipped], r.Where(o => o.StillToMove).Select(o => o.Source).Order());
    }

    // ---------- Recycle Bin ----------

    [Theory]
    [InlineData(DriveType.Fixed, true, false, false, 100L, true)]
    [InlineData(DriveType.Network, true, false, false, 100L, false)]
    [InlineData(DriveType.Removable, true, false, false, 100L, false)]
    [InlineData(DriveType.CDRom, true, false, false, 100L, false)]
    [InlineData(DriveType.Ram, true, false, false, 100L, false)]
    [InlineData(DriveType.Unknown, true, false, false, 100L, false)]
    [InlineData(DriveType.NoRootDirectory, true, false, false, 100L, false)]
    [InlineData(DriveType.Fixed, false, false, false, 100L, false)]
    [InlineData(DriveType.Fixed, true, true, false, 100L, false)]
    [InlineData(DriveType.Fixed, true, false, true, 100L, false)]
    [InlineData(DriveType.Fixed, true, false, false, 0L, false)]
    [InlineData(DriveType.Fixed, true, false, false, null, false)]
    public void Recycling_is_refused_unless_it_is_established(DriveType drive, bool volume, bool policy, bool off, long? capacity, bool allowed) =>
        Assert.Equal(allowed, RecycleBinPolicy.Decide(new BinFacts(drive, volume, policy, off, capacity)) is null);

    [Fact]
    public void Settings_that_cannot_be_read_and_unknown_limits_block_recycling()
    {
        Assert.Contains("can’t be read", RecycleBinPolicy.Decide(new BinFacts(DriveType.Fixed, true, false, false, 100, Unreadable: true)));
        Assert.Contains("hasn’t recorded a size", RecycleBinPolicy.Decide(new BinFacts(DriveType.Fixed, true, false, false, null)));
    }

    [Fact]
    public async Task A_file_that_grows_after_the_first_check_is_not_deleted()
    {
        using var t = new TempFolder();
        string a = t.File("a.txt"), b = t.File("b.txt");
        var asked = new Dictionary<string, int>();
        // Allowed when first looked at, too large when Windows is about to delete it.
        var r = await ShellFileOperations.RecycleAsync([a, b], null, (path, ct) => (asked[path] = asked.GetValueOrDefault(path) + 1) > 1 && path == a ? "too large" : RecycleBinPolicy.WhyNotRecyclable(path, ct), default);
        Assert.Equal((OutcomeState.Failed, "too large"), (r.Single(o => o.Source == a).State, r.Single(o => o.Source == a).Message));
        Assert.True(File.Exists(a));
        RecycledFixtures.TakeBack(r);
        Assert.True(File.Exists(b));
    }

    // Everything about this PC's Recycle Bin is real except its size.
    private static Func<string, CancellationToken, string?> Limit(long bytes, Action<string>? before = null, Action<string>? after = null) => (path, ct) =>
    {
        before?.Invoke(path);
        var reason = RecycleBinPolicy.WhyNotRecyclable(path, _ => new BinFacts(DriveType.Fixed, true, false, false, bytes), ct);
        after?.Invoke(path);
        return reason;
    };

    /// <summary>Runs something once, right after the first check, which is when another program could interfere.</summary>
    private static Func<string, CancellationToken, string?> Meanwhile(string target, Action change, long limit = 1 << 20)
    {
        var done = false;
        return Limit(limit, after: path => { if (path == target && !done) { done = true; change(); } });
    }

    [Fact]
    public async Task Items_larger_than_the_recycle_bin_are_refused_and_the_rest_is_still_recycled()
    {
        using var t = new TempFolder();
        string big = t.File("big.bin", new string('x', 5000)), small = t.File("small.txt"), other = t.File(@"okay\in.txt");
        t.File(@"folder\deep\big.bin", new string('x', 5000));
        var r = await ShellFileOperations.RecycleAsync([big, small, t.At("folder"), t.At("okay")], null, Limit(4000), default);
        Assert.All(r.Where(o => o.Source == big || o.Source == t.At("folder")), o => { Assert.Equal(OutcomeState.Failed, o.State); Assert.Contains("larger than the Recycle Bin", o.Message); });
        Assert.All(r.Where(o => o.Source == small || o.Source == t.At("okay")), o => Assert.Equal(OutcomeState.Succeeded, o.State));
        Assert.True(File.Exists(big) && File.Exists(t.At("folder", "deep", "big.bin")) && !File.Exists(small));
        RecycledFixtures.TakeBack(r);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task A_folder_that_grows_after_the_first_check_is_not_deleted_and_the_others_are()
    {
        using var t = new TempFolder();
        string a = t.Folder("a"), b = t.Folder("b"), c = t.File("c.txt");
        t.File(@"a\deep\1.txt"); t.File(@"b\2.txt");
        var r = await ShellFileOperations.RecycleAsync([b, a, c], null, Meanwhile(a, () => t.File(@"a\deep\big.bin", new string('x', 5000)), 4000), default);
        var refused = r.Single(o => o.Source == a);
        Assert.Equal(OutcomeState.Failed, refused.State);
        Assert.Contains("larger than the Recycle Bin", refused.Message);
        Assert.True(File.Exists(t.At("a", "deep", "big.bin")) && File.Exists(t.At("a", "deep", "1.txt")));
        AssertAll(OutcomeState.Succeeded, r.Where(o => o.Source != a));
        RecycledFixtures.TakeBack(r);
    }

    [Theory]
    [InlineData("file becomes folder")]
    [InlineData("folder becomes link")]
    [InlineData("folder is swapped")]
    [InlineData("file is swapped")]
    [InlineData("parent leads elsewhere")]
    public async Task Something_else_under_the_same_name_is_not_deleted(string what)
    {
        using var t = new TempFolder();
        var precious = t.File(@"elsewhere\x\precious.txt", "precious");
        var isFile = what.StartsWith("file");
        var target = isFile ? t.File(@"p\x") : Path.GetDirectoryName(t.File(@"p\x\old.txt"))!;
        var r = await ShellFileOperations.RecycleAsync([target], null, Meanwhile(target, () =>
        {
            if (what.StartsWith("parent")) { Directory.Move(t.At("p"), t.At("p away")); Junction(t.At("p"), t.At("elsewhere")); return; }
            if (isFile) File.Move(target, t.At("away")); else Directory.Move(target, t.At("away"));
            if (what == "file becomes folder") t.File(@"p\x\new.txt");
            else if (what == "folder becomes link") Junction(target, t.At("elsewhere", "x"));
            else if (what == "folder is swapped") t.File(@"p\x\old.txt");
            else t.File(@"p\x");
        }), default);
        var outcome = Assert.Single(r);
        Assert.Equal(OutcomeState.Failed, outcome.State);
        Assert.Contains("replaced or changed into something else", outcome.Message);
        Assert.True(Path.Exists(target));
        Assert.Equal("precious", File.ReadAllText(precious));
        foreach (var link in new[] { target, t.At("p") }) if (new DirectoryInfo(link).LinkTarget is not null) Directory.Delete(link);
    }

    [Fact]
    public async Task An_item_that_disappears_or_can_no_longer_be_read_is_not_reported_as_deleted()
    {
        using var t = new TempFolder();
        string gone = t.File("gone.txt"), locked = t.Folder("locked");
        t.File(@"locked\inner\in.txt");
        var r = await ShellFileOperations.RecycleAsync([gone], null, Meanwhile(gone, () => File.Move(gone, t.At("moved.txt"))), default);
        Assert.Equal(OutcomeState.Failed, Assert.Single(r).State);
        var inner = new DirectoryInfo(t.At("locked", "inner"));
        var denied = inner.GetAccessControl();
        denied.AddAccessRule(new(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
        try { r = await ShellFileOperations.RecycleAsync([locked], null, Meanwhile(locked, () => inner.SetAccessControl(denied)), default); }
        finally
        {
            var restored = inner.GetAccessControl();
            restored.RemoveAccessRule(new(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
            inner.SetAccessControl(restored);
        }
        Assert.Equal(OutcomeState.Failed, Assert.Single(r).State);
        Assert.Contains("can’t be read", r[0].Message);
        Assert.True(File.Exists(t.At("locked", "inner", "in.txt")));
    }

    [Theory]
    [InlineData(1)] // while measuring before anything starts
    [InlineData(2)] // while measuring again, when Windows is about to delete
    public async Task Cancelling_while_a_folder_is_measured_deletes_nothing(int during)
    {
        using var t = new TempFolder();
        string folder = t.Folder("folder"), file = t.File("z.txt");
        t.File(@"folder\in.txt");
        using var cts = new CancellationTokenSource();
        var measured = 0;
        var r = await ShellFileOperations.RecycleAsync([folder, file], null, Limit(1 << 20, before: path => { if (path == folder && ++measured == during) cts.Cancel(); }), cts.Token);
        AssertAll(OutcomeState.Cancelled, r);
        Assert.Equal(during, measured);
        Assert.True(File.Exists(t.At("folder", "in.txt")) && File.Exists(file));
    }

    /// <summary>Windows may report the long name of something that was selected by its short one. It must still be recognised and checked.</summary>
    [Fact]
    public async Task Items_named_by_their_short_name_are_checked_too()
    {
        using var t = new TempFolder();
        t.File(@"a rather long folder name\a rather long file name.txt");
        var shortPath = t.At("ARATHE~1", "ARATHE~1.TXT");
        if (!File.Exists(shortPath)) return; // this drive doesn't create short names
        var asked = 0;
        var r = await ShellFileOperations.RecycleAsync([shortPath], null, (path, _) => { Assert.Equal(shortPath, path); return ++asked > 1 ? "stop" : null; }, default);
        Assert.Equal((2, OutcomeState.Failed, "stop"), (asked, r[0].State, r[0].Message));
        Assert.True(File.Exists(shortPath));
        r = await ShellFileOperations.RecycleAsync([shortPath], null, default);
        AssertAll(OutcomeState.Succeeded, r);
        RecycledFixtures.TakeBack(r);
    }

    [Fact]
    public void Recycle_bin_settings_of_an_unexpected_kind_or_size_block_recycling()
    {
        static string? With(params (string Name, object Value)[] values) =>
            RecycleBinPolicy.Decide(RecycleBinPolicy.Interpret(DriveType.Fixed, "{id}", 1000L << 30, (machine, _, name) => machine ? null : values.FirstOrDefault(v => v.Name == name).Value));
        Assert.Null(With(("MaxCapacity", 5000)));
        Assert.Null(With(("MaxCapacity", 5000), ("NukeOnDelete", 0), ("RecycleBinSize", 10)));
        Assert.Contains("hasn’t recorded a size", With());
        Assert.Contains("turned off for this drive", With(("MaxCapacity", 5000), ("NukeOnDelete", 1)));
        Assert.Contains("turned off by policy", With(("MaxCapacity", 5000), ("NoRecycleFiles", 1)));
        Assert.Contains("can’t be read", With(("MaxCapacity", 5000), ("NukeOnDelete", "1")));
        Assert.Contains("can’t be read", With(("MaxCapacity", 5000L)));
        Assert.Contains("can’t be read", With(("MaxCapacity", 5000), ("NoRecycleFiles", new byte[] { 1 })));
        Assert.Contains("can’t be read", With(("MaxCapacity", 5000), ("RecycleBinSize", -1)));
        Assert.Contains("can’t be read", RecycleBinPolicy.Decide(RecycleBinPolicy.Interpret(DriveType.Fixed, "{id}", null, (_, _, name) => name == "NukeOnDelete" ? throw new UnauthorizedAccessException() : name == "MaxCapacity" ? 5 : null)));
    }

    [Fact]
    public void Size_is_measured_through_folders_but_not_links_and_unreadable_means_unknown()
    {
        using var t = new TempFolder();
        t.File(@"big\a.bin", new string('x', 3000)); t.File(@"big\deep\b.bin", new string('x', 3000)); t.Folder("small");
        Junction(t.At("small", "link"), t.At("big"));
        Assert.True(RecycleBinPolicy.Measure(t.At("big"), 5000, default));
        Assert.True(RecycleBinPolicy.Measure(t.At("big", "a.bin"), 3000, default)); // exactly at the limit is not safely below it
        Assert.False(RecycleBinPolicy.Measure(t.At("big"), 6001, default));
        Assert.False(RecycleBinPolicy.Measure(t.At("small"), 5000, default));
        Assert.False(RecycleBinPolicy.Measure(t.At("small", "link"), 5000, default));
        Assert.Null(RecycleBinPolicy.Measure(t.At("gone"), 5000, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => { RecycleBinPolicy.Measure(t.At("big"), 6001, cancelled.Token); });
        Directory.Delete(t.At("small", "link"));
    }

    [Fact]
    public async Task Recycling_a_junction_leaves_what_it_points_to()
    {
        using var t = new TempFolder();
        var precious = t.File(@"real\precious.txt", "precious");
        Junction(t.At("link"), t.At("real"));
        var r = await ShellFileOperations.RecycleAsync([t.At("link")], null, default);
        Assert.Equal("precious", File.ReadAllText(precious));
        // Windows may recycle the link or refuse it, but must not report success without a place in the Recycle Bin.
        Assert.True(r[0].State == OutcomeState.Failed ? Directory.Exists(t.At("link")) : r[0].ResultPath is not null, r[0].ToString());
        RecycledFixtures.TakeBack(r);
        Assert.Equal("precious", File.ReadAllText(precious));
        if (Directory.Exists(t.At("link"))) Directory.Delete(t.At("link"));
    }

    [Fact]
    public async Task Cancelled_recycling_leaves_the_files()
    {
        using var t = new TempFolder();
        var file = t.File("a.txt");
        AssertAll(OutcomeState.Cancelled, await ShellFileOperations.RecycleAsync([file], null, new CancellationToken(true)));
        Assert.True(File.Exists(file));
    }

    // ---------- Names ----------

    [Fact]
    public void Numbered_names_do_not_probe_one_by_one_and_stay_within_limits()
    {
        using var t = new TempFolder();
        t.File("a.txt");
        for (var i = 2; i <= 400; i++) t.File($"a ({i}).txt");
        var names = new NameAllocator(t.Root);
        Assert.Equal(["a (401).txt", "a (402).txt", "new.txt", "new (2).txt"], [names.Take("a.txt", false), names.Take("a.txt", false), names.Take("new.txt", false), names.Take("NEW.txt", false).Replace("NEW", "new")]);
        Assert.Equal("v1.2 (2)", Twice("v1.2", true));
        Assert.Equal(".gitignore (2)", Twice(".gitignore", false));
        var longName = new string('n', 251) + ".txt";
        var numbered = Twice(longName, false);
        Assert.True(numbered.Length <= 255 && numbered.EndsWith(" (2).txt"));

        string Twice(string name, bool folder) { names.Take(name, folder); return names.Take(name, folder); }
    }

    [Fact]
    public void An_unusable_destination_stops_at_once_instead_of_trying_more_names()
    {
        var clock = Stopwatch.StartNew();
        Assert.Throws<DestinationException>(() => new NameAllocator(@"Q:\no such drive").Take("a.txt", false));
        Assert.True(clock.ElapsedMilliseconds < 5000);
        Assert.Throws<OperationCanceledException>(() => new NameAllocator(Path.GetTempPath()).Take("a.txt", false, new CancellationToken(true)));
    }

    // ---------- Downloads ----------

    [Fact]
    public async Task Responses_that_are_not_the_whole_file_are_rejected_and_keep_the_existing_one()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        foreach (var n in new[] { "partial", "accepted", "truncated.bin" }) t.File(n, "mine");
        AssertAll(OutcomeState.Failed, await Download(t.Root, ["/partial", "/accepted", "/truncated.bin"], s, ConflictChoice.Replace));
        Assert.Equal(["mine", "mine", "mine"], Directory.GetFiles(t.Root).Select(File.ReadAllText));
    }

    [Fact]
    public async Task A_file_changed_during_the_download_is_kept_beside_the_new_one()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        t.File("delayed.txt", "mine");
        var download = Download(t.Root, ["/delayed.txt"], s, ConflictChoice.Replace);
        await s.DelayedAsked;
        t.File("delayed.txt", "mine, edited meanwhile");
        s.AnswerDelayed();
        var r = await download;
        AssertAll(OutcomeState.Succeeded, r);
        Assert.Contains("both were kept", r[0].Message);
        Assert.Equal(("mine, edited meanwhile", "delayed"), (File.ReadAllText(t.At("delayed.txt")), File.ReadAllText(t.At("delayed (2).txt"))));
    }

    [Fact]
    public async Task A_download_into_a_folder_that_was_replaced_writes_nothing_there()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        t.File(@"dest\delayed.txt", "mine"); t.File(@"other\delayed.txt", "theirs");
        var download = Download(t.At("dest"), ["/delayed.txt"], s, ConflictChoice.Replace);
        await s.DelayedAsked; // Windows refuses to rename a folder while the unfinished file in it is open
        Directory.Move(t.At("dest"), t.At("dest away"));
        Junction(t.At("dest"), t.At("other"));
        s.AnswerDelayed();
        var r = await download;
        AssertAll(OutcomeState.Failed, r);
        Assert.Equal(["theirs"], Directory.GetFiles(t.At("other")).Select(File.ReadAllText));
        Assert.Equal(["mine"], Directory.GetFiles(t.At("dest away")).Select(File.ReadAllText));
        Directory.Delete(t.At("dest"));
    }

    [Fact]
    public async Task A_cancelled_download_keeps_the_existing_file_and_leaves_nothing_behind()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        t.File("trickle.bin", "mine");
        using var cts = new CancellationTokenSource();
        var plan = TransferPlanner.PlanDownloads([new TransferSource(s.Base + "/trickle.bin", "trickle.bin")], t.Root);
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(ConflictChoice.Replace, false)));
        AssertAll(OutcomeState.Cancelled, await new Downloader(Run.Http).DownloadAsync(plan, p => { if (p.Done > 500_000) cts.Cancel(); }, cts.Token));
        Assert.Equal(["mine"], Directory.GetFiles(t.Root).Select(File.ReadAllText));
    }

    private static Task<List<ItemOutcome>> Download(string folder, string[] paths, TestServer s, ConflictChoice choice) =>
        OperationTests.Download(folder, paths.Select(p => new TransferSource(s.Base + p, p.TrimStart('/'))), choice);
}
