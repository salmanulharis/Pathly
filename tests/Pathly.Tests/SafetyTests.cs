using System.Diagnostics;
using Pathly.Core.Checking;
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
    public void Size_is_measured_through_folders_but_not_links_and_unreadable_means_unknown()
    {
        using var t = new TempFolder();
        t.File(@"big\a.bin", new string('x', 3000)); t.File(@"big\deep\b.bin", new string('x', 3000)); t.Folder("small");
        Junction(t.At("small", "link"), t.At("big"));
        Assert.True(RecycleBinPolicy.Measure(t.At("big"), 5000, default));
        Assert.False(RecycleBinPolicy.Measure(t.At("big"), 6000, default));
        Assert.False(RecycleBinPolicy.Measure(t.At("small"), 5000, default));
        Assert.False(RecycleBinPolicy.Measure(t.At("small", "link"), 5000, default));
        Assert.Null(RecycleBinPolicy.Measure(t.At("gone"), 5000, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => { RecycleBinPolicy.Measure(t.At("big"), 6000, cancelled.Token); });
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
        await Task.Delay(200);
        t.File("delayed.txt", "mine, edited meanwhile");
        var r = await download;
        AssertAll(OutcomeState.Succeeded, r);
        Assert.Contains("both were kept", r[0].Message);
        Assert.Equal(("mine, edited meanwhile", "delayed"), (File.ReadAllText(t.At("delayed.txt")), File.ReadAllText(t.At("delayed (2).txt"))));
    }

    private static Task<List<ItemOutcome>> Download(string folder, string[] paths, TestServer s, ConflictChoice choice) =>
        OperationTests.Download(folder, paths.Select(p => new TransferSource(s.Base + p, p.TrimStart('/'))), choice);
}
