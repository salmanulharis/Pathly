using System.Diagnostics;
using Pathly.Core.Operations;

namespace Pathly.Tests;

public class OperationTests
{
    private static async Task<List<ItemOutcome>> Transfer(TransferKind kind, string destination, IEnumerable<string> sources,
        Func<Conflict, int, ConflictDecision?>? ask = null, CancellationToken ct = default, Action<OperationProgress>? progress = null)
    {
        var plan = TransferPlanner.PlanFiles(kind, sources, destination);
        ask ??= (c, _) => throw new InvalidOperationException("Unexpected conflict: " + c.Source.Name);
        Assert.True(await TransferPlanner.ResolveConflictsAsync(plan, (c, n) => Task.FromResult(ask(c, n))));
        return await ShellFileOperations.TransferAsync(plan, progress, ct);
    }

    private static void AssertAll(OutcomeState expected, IEnumerable<ItemOutcome> outcomes) =>
        Assert.All(outcomes, o => Assert.True(o.State == expected, o.ToString()));

    [Fact]
    public async Task Copies_files_and_folders()
    {
        using var t = new TempFolder();
        var r = await Transfer(TransferKind.Copy, t.Folder("dest"), [t.File("ä b.txt", "A"), Path.GetDirectoryName(t.File(@"dir\in\x.txt", "X"))!]);
        AssertAll(OutcomeState.Succeeded, r);
        Assert.Equal("A", File.ReadAllText(t.At("dest", "ä b.txt")));
        Assert.Equal("X", File.ReadAllText(t.At("dest", "in", "x.txt")));
        Assert.True(File.Exists(t.At("ä b.txt")));
        Assert.All(r, o => Assert.True(Path.Exists(o.ResultPath)));
    }

    [Fact]
    public async Task Moves_report_the_new_location()
    {
        using var t = new TempFolder();
        var file = t.File("a.txt", "A");
        var r = await Transfer(TransferKind.Move, t.Folder("dest"), [file]);
        AssertAll(OutcomeState.Succeeded, r);
        Assert.Equal(t.At("dest", "a.txt"), r[0].ResultPath);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Conflicts_follow_each_decision()
    {
        using var t = new TempFolder();
        foreach (var n in new[] { "replace", "skip", "both" }) { t.File($"{n}.txt", "new"); t.File($@"dest\{n}.txt", "old"); }
        var r = await Transfer(TransferKind.Copy, t.At("dest"), [t.At("replace.txt"), t.At("skip.txt"), t.At("both.txt")],
            (c, _) => new(c.Source.Name switch { "replace.txt" => ConflictChoice.Replace, "skip.txt" => ConflictChoice.Skip, _ => ConflictChoice.KeepBoth }, false));
        Assert.Equal("new", File.ReadAllText(t.At("dest", "replace.txt")));
        Assert.Equal("old", File.ReadAllText(t.At("dest", "skip.txt")));
        Assert.Equal("old", File.ReadAllText(t.At("dest", "both.txt")));
        Assert.Equal("new", File.ReadAllText(t.At("dest", "both (2).txt")));
        Assert.Equal(1, r.Count(o => o.State == OutcomeState.Skipped));
    }

    [Fact]
    public async Task Apply_to_all_asks_once_but_never_replaces_a_folder_with_a_file()
    {
        using var t = new TempFolder();
        for (var i = 0; i < 3; i++) { t.File($"f{i}", "new"); if (i < 2) t.File($@"dest\f{i}", "old"); }
        t.File(@"dest\f2\keep.txt", "keep");
        var asked = 0;
        await Transfer(TransferKind.Copy, t.At("dest"), [t.At("f0"), t.At("f1"), t.At("f2")],
            (c, _) => ++asked == 1 ? new(ConflictChoice.Replace, true) : c.CanReplace ? throw new Exception() : new(ConflictChoice.Skip, false));
        Assert.Equal(2, asked);
        Assert.Equal("new", File.ReadAllText(t.At("dest", "f1")));
        Assert.True(File.Exists(t.At("dest", "f2", "keep.txt")));
    }

    [Fact]
    public async Task Replacing_a_folder_merges_and_keeps_unrelated_content()
    {
        using var t = new TempFolder();
        t.File(@"src\box\a.txt", "new"); t.File(@"dest\box\a.txt", "old"); t.File(@"dest\box\other.txt", "other");
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Copy, t.At("dest"), [t.At("src", "box")], (c, _) => { Assert.True(c.IsFolderMerge); return new(ConflictChoice.Replace, false); }));
        Assert.Equal("new", File.ReadAllText(t.At("dest", "box", "a.txt")));
        Assert.Equal("other", File.ReadAllText(t.At("dest", "box", "other.txt")));
    }

    [Fact]
    public async Task A_file_appearing_after_planning_is_not_overwritten()
    {
        using var t = new TempFolder();
        var plan = TransferPlanner.PlanFiles(TransferKind.Move, [t.File("a.txt", "new")], t.Folder("dest"));
        t.File(@"dest\a.txt", "late arrival");
        var r = await ShellFileOperations.TransferAsync(plan, null, default);
        AssertAll(OutcomeState.Succeeded, r);
        Assert.Equal("late arrival", File.ReadAllText(t.At("dest", "a.txt")));
        Assert.Equal("new", File.ReadAllText(r[0].ResultPath!));
    }

    [Fact]
    public async Task Same_names_from_different_folders_are_both_kept()
    {
        using var t = new TempFolder();
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Move, t.Folder("dest"), [t.File(@"1\a.txt", "one"), t.File(@"2\a.txt", "two")]));
        Assert.Equal(["one", "two"], Directory.GetFiles(t.At("dest")).Select(File.ReadAllText).Order());
    }

    [Fact]
    public async Task Same_folder_nested_and_overlapping_cases_are_safe()
    {
        using var t = new TempFolder();
        var file = t.File(@"box\a.txt", "A");
        AssertAll(OutcomeState.Skipped, await Transfer(TransferKind.Move, t.At("box"), [file]));
        AssertAll(OutcomeState.Succeeded, await Transfer(TransferKind.Copy, t.At("box"), [file]));
        Assert.True(File.Exists(t.At("box", "a (2).txt")));
        AssertAll(OutcomeState.Failed, await Transfer(TransferKind.Move, t.Folder(@"box\inner"), [t.At("box")]));
        AssertAll(OutcomeState.Failed, await Transfer(TransferKind.Copy, t.At("box"), [t.At("box")]));
        AssertAll(OutcomeState.Failed, await Transfer(TransferKind.Copy, t.Root, [@"C:\"]));

        var r = await Transfer(TransferKind.Move, t.Folder("dest"), [file, t.At("box"), file.ToUpperInvariant()]);
        Assert.Equal([OutcomeState.Skipped, OutcomeState.Succeeded], r.Select(o => o.State));
        Assert.Equal("A", File.ReadAllText(t.At("dest", "box", "a.txt")));
    }

    [Fact]
    public async Task A_junction_to_the_same_folder_is_recognised()
    {
        using var t = new TempFolder();
        var file = t.File(@"real\a.txt", "A");
        Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{t.At("alias")}\" \"{t.At("real")}\"") { CreateNoWindow = true })!.WaitForExit();
        AssertAll(OutcomeState.Skipped, await Transfer(TransferKind.Move, t.At("alias"), [file]));
        AssertAll(OutcomeState.Failed, await Transfer(TransferKind.Copy, t.At("alias"), [t.At("real")]));
        Assert.Equal("A", File.ReadAllText(file));
        Directory.Delete(t.At("alias"));
    }

    [Fact]
    public async Task Locked_and_missing_files_fail_without_stopping_the_rest()
    {
        using var t = new TempFolder();
        string a = t.File("a.txt"), locked = t.File("locked.txt"), z = t.File("z.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var r = (await Transfer(TransferKind.Move, t.Folder("dest"), [a, locked, t.At("gone.txt"), z])).ToDictionary(o => Path.GetFileName(o.Source));
        Assert.Equal(OutcomeState.Succeeded, r["a.txt"].State);
        Assert.Equal(OutcomeState.Succeeded, r["z.txt"].State);
        Assert.Equal(OutcomeState.Failed, r["gone.txt"].State);
        Assert.Equal((OutcomeState.Failed, "The file is open in another program."), (r["locked.txt"].State, r["locked.txt"].Message));
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public async Task A_locked_file_inside_a_folder_is_a_reported_partial_failure()
    {
        using var t = new TempFolder();
        t.File(@"box\a.txt"); var locked = t.File(@"box\locked.txt"); t.File(@"box\z.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var r = await Transfer(TransferKind.Copy, t.Folder("dest"), [t.At("box")]);
        AssertAll(OutcomeState.Failed, r);
        Assert.Contains("1 item inside", r[0].Message);
        Assert.True(File.Exists(t.At("dest", "box", "z.txt")));
    }

    [Fact]
    public async Task Cancelling_mid_file_leaves_the_source_and_no_partial_copy()
    {
        using var t = new TempFolder();
        using (var big = File.Create(t.At("big.bin")))
        {
            var block = new byte[4 << 20];
            Random.Shared.NextBytes(block);
            for (var i = 0; i < 300; i++) big.Write(block);
        }
        using var cts = new CancellationTokenSource();
        var bytes = new List<long>();
        var r = await Transfer(TransferKind.Copy, t.Folder("dest"), [t.At("big.bin"), t.File("next.txt")], ct: cts.Token, progress: p =>
        {
            lock (bytes) bytes.Add(p.Done);
            if (p.Done > 50 << 20) cts.Cancel();
        });
        Assert.True(cts.IsCancellationRequested, "copy finished before progress was seen: " + string.Join(',', bytes));
        AssertAll(OutcomeState.Cancelled, r);
        Assert.Empty(Directory.GetFiles(t.At("dest")));
        Assert.Equal(1200L << 20, new FileInfo(t.At("big.bin")).Length);
    }

    [Fact]
    public async Task Recycling_really_uses_the_recycle_bin()
    {
        using var t = new TempFolder();
        string file = t.File("bin me.txt", "recoverable"), child = t.File(@"folder\child.txt"), keep = t.File("keep.txt");
        // A web page's companion folder was not selected, so it must survive.
        var page = t.File("page.htm"); t.File(@"page_files\img.txt");
        var r = await ShellFileOperations.RecycleAsync([file, t.At("folder"), child, page, t.At("gone")], null, default);
        try
        {
            Assert.Equal(3, r.Count(o => o.State == OutcomeState.Succeeded));
            Assert.Equal((OutcomeState.Skipped, OutcomeState.Failed), (r.Single(o => o.Source == child).State, r.Single(o => o.Source == t.At("gone")).State));
            Assert.False(Path.Exists(file) || Path.Exists(t.At("folder")) || Path.Exists(page));
            Assert.True(File.Exists(keep) && Directory.Exists(t.At("page_files")));
            var recycled = r.Single(o => o.Source == file).ResultPath!;
            Assert.Contains("$Recycle.Bin", recycled, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("recoverable", File.ReadAllText(recycled));
        }
        finally { PurgeFixtures(r); }
    }

    /// <summary>Removes only this test's own entries from the Recycle Bin.</summary>
    private static void PurgeFixtures(IEnumerable<ItemOutcome> outcomes)
    {
        foreach (var path in outcomes.Select(o => o.ResultPath).OfType<string>().Where(p => p.Contains(@"\$R", StringComparison.Ordinal)))
        {
            if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "$I" + Path.GetFileName(path)[2..]));
        }
    }

    [Fact]
    public async Task Deletion_is_refused_where_there_is_no_recycle_bin()
    {
        using var t = new TempFolder();
        var file = t.File("subst.txt");
        var letter = "ZYXWVUTSRQ".First(c => !Directory.Exists(c + @":\"));
        Process.Start(new ProcessStartInfo("subst", $"{letter}: \"{t.Root}\"") { CreateNoWindow = true })!.WaitForExit();
        try { AssertAll(OutcomeState.Failed, await ShellFileOperations.RecycleAsync([$@"{letter}:\subst.txt", @"\\localhost\share\x", $@"{letter}:\"], null, default)); }
        finally { Process.Start(new ProcessStartInfo("subst", $"{letter}: /d") { CreateNoWindow = true })!.WaitForExit(); }
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Locked_file_cannot_be_recycled_and_is_reported()
    {
        using var t = new TempFolder();
        var locked = t.File("locked.txt"); var free = t.File("free.txt");
        List<ItemOutcome> r;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r = await ShellFileOperations.RecycleAsync([locked, free], null, default);
        PurgeFixtures(r);
        Assert.Equal([OutcomeState.Failed, OutcomeState.Succeeded], r.Select(o => o.State));
        Assert.True(File.Exists(locked));
    }

    [Theory]
    [InlineData(@"..\..\evil?.txt", "evil_.txt")]
    [InlineData("a/b/c.pdf", "c.pdf")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("name. . ", "name")]
    [InlineData("invoice\u202Efdp.exe", "invoicefdp.exe")]
    [InlineData("", "download")]
    [InlineData("..", "download")]
    [InlineData("日本 語.zip", "日本 語.zip")]
    public void Download_names_are_made_safe(string input, string expected) => Assert.Equal(expected, SafeFileName.From(input));

    private static async Task<List<ItemOutcome>> Download(string destination, IEnumerable<TransferSource> urls, ConflictChoice? choice = null, CancellationToken ct = default, Action<OperationProgress>? progress = null)
    {
        var plan = TransferPlanner.PlanDownloads(urls, destination);
        await TransferPlanner.ResolveConflictsAsync(plan, (_, _) => Task.FromResult<ConflictDecision?>(new(choice ?? throw new Exception("Unexpected conflict"), true)));
        return await new Downloader(Run.Http).DownloadAsync(plan, progress, ct);
    }

    [Fact]
    public async Task Downloads_stream_to_safe_names_and_respect_conflicts()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        t.File("ok.txt", "mine");
        var ok = new TransferSource(s.Base + "/ok.txt", "ok.txt", Size: 12);
        AssertAll(OutcomeState.Skipped, await Download(t.Root, [ok], ConflictChoice.Skip));
        AssertAll(OutcomeState.Succeeded, await Download(t.Root, [ok], ConflictChoice.KeepBoth));
        Assert.Equal(("mine", "hello pathly"), (File.ReadAllText(t.At("ok.txt")), File.ReadAllText(t.At("ok (2).txt"))));
        Assert.Contains("ZoneId=3", File.ReadAllText(t.At("ok (2).txt") + ":Zone.Identifier"));
        AssertAll(OutcomeState.Succeeded, await Download(t.Root, [ok], ConflictChoice.Replace));
        Assert.Equal("hello pathly", File.ReadAllText(t.At("ok.txt")));

        var r = await Download(t.Root, [new(s.Base + "/no-head.bin", "big.bin"), new(s.Base + "/none", "none"), new(s.Base + "/truncated.bin", "cut.bin")]);
        Assert.Equal([OutcomeState.Succeeded, OutcomeState.Failed, OutcomeState.Failed], r.Select(o => o.State));
        Assert.Equal(5_000_000, new FileInfo(t.At("big.bin")).Length);
        Assert.Equal(["big.bin", "ok (2).txt", "ok.txt"], Directory.GetFiles(t.Root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Cancelled_downloads_leave_nothing_behind()
    {
        using var s = new TestServer();
        using var t = new TempFolder();
        using var cts = new CancellationTokenSource();
        var r = await Download(t.Root, [new(s.Base + "/trickle.bin", "t.bin")], ct: cts.Token, progress: p => { if (p.Done > 500_000) cts.Cancel(); });
        AssertAll(OutcomeState.Cancelled, r);
        Assert.Empty(Directory.GetFiles(t.Root));
    }
}
