using Pathly.Core.Input;
using Pathly.Core.Operations;

namespace Pathly.Tests;

/// <summary>Reading paths out of CSV files, free text and relative lists.</summary>
[Collection("Locate")]
public class TextTests
{
    // ---------- CSV ----------

    [Fact]
    public async Task What_pathly_exports_as_csv_can_be_imported_again()
    {
        using var t = new TempFolder();
        string[] lines = [@"C:\Files\ä, b.txt", @"\\server\share\日本 ""x"".txt".Replace("\"", "'"), "https://user:secret@example.com/a%20b.zip?sig=abc", "https://example.com/plain,1.zip", "=cmd|calc", @"C:\it's.txt"];
        var entries = lines.Select(l => InputParser.ParseEntry(l)).ToList();
        var rows = entries.Select(e => new ExportRow("name, \"quoted\"", "File", "Missing", e, 5, null, "line one\r\nline two"));
        await ListFiles.SaveAsync(t.At("full.csv"), ListFiles.ToCsv(rows, includePrivate: true));
        var table = CsvTable.Parse(await ListFiles.ReadAsync(t.At("full.csv")));
        Assert.Equal((3, 6), (table.PathColumn, table.Rows.Count)); // line breaks inside a field don't split its record
        Assert.Equal(lines, table.Values(table.PathColumn!.Value).Values);

        await ListFiles.SaveAsync(t.At("public.csv"), ListFiles.ToCsv(rows, includePrivate: false));
        var values = CsvTable.Parse(await ListFiles.ReadAsync(t.At("public.csv"))).Values(3).Values;
        Assert.Equal("https://example.com/a%20b.zip", values[2]);
        Assert.DoesNotContain("secret", File.ReadAllText(t.At("public.csv")));
    }

    [Theory]
    [InlineData("Name,Path\r\nx,C:\\a.txt", 1)]
    [InlineData("File Path;Size\nC:\\a.txt;5", 0)]
    [InlineData("id\tURL\n1\thttps://example.com/a", 1)]
    [InlineData("\"FilePath\",Other\nC:\\a.txt,C:\\b.txt", 0)]
    [InlineData("sep=;\nName;Where\nx;C:\\a.txt", 1)] // unknown name, but only one column holds paths
    [InlineData("x,C:\\a.txt\ny,C:\\b.txt", 1)] // no header
    [InlineData("C:\\a.txt\nC:\\b.txt", 0)]
    [InlineData("Source,Target\nC:\\a.txt,C:\\b.txt", null)]
    [InlineData("Path,URL\nC:\\a.txt,https://example.com/a", null)]
    [InlineData("Location,Folder\nBerlin,C:\\a", null)] // the name fits but the content doesn't
    public void The_path_column_is_recognised_or_left_to_the_user(string csv, int? column) => Assert.Equal(column, CsvTable.Parse(csv).PathColumn);

    [Fact]
    public void Csv_quoting_formulas_gaps_and_damage_are_handled()
    {
        var table = CsvTable.Parse("Path,Note\r\n\"C:\\a, \"\"b\"\".txt\",\"two\r\nlines\"\r\n\r\n,empty\r\nshort\r\n'=HYPERLINK(1),x\r\n'C:\\it.txt',y");
        Assert.Equal(["C:\\a, \"b\".txt", "short", "=HYPERLINK(1)", "'C:\\it.txt'"], table.Values(0).Values);
        Assert.Equal(1, table.Values(0).Empty);
        Assert.Equal(1, table.Values(1).Empty); // the row that is too short
        Assert.Contains("line 2", Assert.Throws<IOException>(() => CsvTable.Parse("Path\n\"C:\\a.txt\nC:\\b.txt")).Message);
        Assert.Empty(CsvTable.Parse("").Rows);
        Assert.Equal(EntryKind.Invalid, InputParser.ParseEntry("=HYPERLINK(1)").Kind);
    }

    [Theory]
    [InlineData("https://user:pw@example.com/a?t=1#x", "https://example.com/a")]
    [InlineData("ftp://user:pw@example.com/a?t=1", "ftp://example.com/a")] // unsupported type
    [InlineData("https://user:pw@/a?token=1", "https:///a")] // malformed
    [InlineData("https://?token=1", "https://")]
    [InlineData("https://example.com/me@home", "https://example.com/me@home")]
    [InlineData(@"C:\a#1@home.txt", @"C:\a#1@home.txt")]
    [InlineData(@"C:\bad|name#1@x?.txt", @"C:\bad|name#1@x?.txt")]
    public void Private_parts_are_recognised_even_in_unusable_links(string text, string expected)
    {
        var entry = InputParser.ParseEntry(text);
        Assert.Equal((expected, expected != text), (ListFiles.PublicForm(entry), ListFiles.HasPrivateParts(entry)));
        var csv = ListFiles.ToCsv([new ExportRow(entry.Url is null ? entry.Original : "a", "", "", entry, null, null, null)], false);
        Assert.DoesNotContain("pw", csv);
        Assert.DoesNotContain("token", csv);
    }

    // ---------- Relative paths ----------

    [Theory]
    [InlineData(@"src\app.js", @"D:\Projects\Website\src\app.js", false)]
    [InlineData(@".\README.md", @"D:\Projects\Website\README.md", false)]
    [InlineData("assets/logo.png", @"D:\Projects\Website\assets\logo.png", false)]
    [InlineData(@"src\..\a b.txt", @"D:\Projects\Website\a b.txt", false)]
    [InlineData(@"..\Website2\x.txt", @"D:\Projects\Website2\x.txt", true)]
    [InlineData("..", @"D:\Projects", true)]
    [InlineData(".", @"D:\Projects\Website", false)]
    public void Relative_paths_start_at_the_base_folder(string line, string expected, bool outside)
    {
        foreach (var folder in new[] { @"D:\Projects\Website", @"D:\Projects\Website\" })
        {
            var entry = InputParser.ParseEntry(line, folder);
            Assert.Equal((expected, line, true, outside), (entry.Value, entry.Original, entry.IsRelative, entry.IsOutsideBase));
        }
    }

    [Fact]
    public void A_base_folder_changes_nothing_else_and_is_never_guessed()
    {
        const string text = "C:\\a.txt\r\nhttps://example.com/x\r\nsrc\\a.txt\r\n\\rooted.txt\r\nC:relative.txt\r\nplain words";
        var with = InputParser.Parse(text, @"D:\").Entries;
        Assert.Equal([@"C:\a.txt", "https://example.com/x", @"D:\src\a.txt", @"\rooted.txt", "C:relative.txt", @"D:\plain words"], with.Select(e => e.Value));
        Assert.Equal([false, false, true, false, false, true], with.Select(e => e.IsRelative));
        Assert.DoesNotContain(with, e => e.IsOutsideBase);
        var without = InputParser.Parse(text).Entries;
        Assert.Equal([EntryKind.LocalPath, EntryKind.Url, EntryKind.Invalid, EntryKind.Invalid, EntryKind.Invalid, EntryKind.Invalid], without.Select(e => e.Kind));
        Assert.Equal([false, false, true, false, false, false], without.Select(e => e.NeedsBase));
        // The same file entered both ways is one entry.
        Assert.Equal(1, InputParser.Parse("a.txt\nD:\\a.txt", @"D:\").DuplicateCount);
        Assert.Equal("a.txt", InputParser.Rewrite("a.txt\nb.txt", e => e.Value.EndsWith("a.txt") ? e.Original : null, @"D:\"));
    }

    // ---------- Extraction ----------

    [Theory]
    [InlineData(@"C:\src\app\Main Window.cs(12,5): error CS0103: The name 'x' does not exist [C:\src\app\App.csproj]", @"C:\src\app\Main Window.cs", @"C:\src\app\App.csproj")]
    [InlineData(@"   at Program.Main() in D:\work\Tool\Program.cs:line 42", @"D:\work\Tool\Program.cs")]
    [InlineData(@"error at D:\work\Tool\Program.cs:42:7", @"D:\work\Tool\Program.cs")]
    [InlineData(@"Copied C:\Program Files (x86)\My App\read me.txt to \\server\share\folder\read me.txt.", @"C:\Program Files (x86)\My App\read me.txt", @"\\server\share\folder\read me.txt")]
    [InlineData(@"{""path"":""C:\\Users\\Public\\a b.json"",""share"":""\\\\server\\data\\x.csv"",""url"":""https:\/\/example.com\/a?b=1&c=2""}", @"C:\Users\Public\a b.json", @"\\server\data\x.csv", "https://example.com/a?b=1&c=2")]
    [InlineData(@"""C:\one file.txt"" ""D:\two, files.txt""", @"C:\one file.txt", @"D:\two, files.txt")]
    [InlineData(@"See https://example.com/page_(info), or (https://example.com/x).", "https://example.com/page_(info)", "https://example.com/x")]
    [InlineData(@"<a href='https://example.com/a.zip'>x</a> file:///C:/Temp/a%20b.txt", "https://example.com/a.zip", @"C:\Temp\a b.txt")]
    [InlineData(@"PATH=C:\Windows\system32;C:\Windows;D:\Tools\bin", @"C:\Windows\system32", @"C:\Windows", @"D:\Tools\bin")]
    [InlineData(@"C:\Projects\Annual report 2026\Final version", @"C:\Projects\Annual report 2026\Final version")]
    [InlineData(@"The folder C:\Projects\Alpha was removed", @"C:\Projects\Alpha")]
    [InlineData(@"'C:\Anna's files\x.txt' missing", @"C:\Anna's files\x.txt")]
    [InlineData(@"C:\v1.2 beta\Übersicht (2).xlsx", @"C:\v1.2 beta\Übersicht (2).xlsx")]
    [InlineData(@"C:\data\archive.tar.gz, C:\data\日本 語.txt。", @"C:\data\archive.tar.gz", @"C:\data\日本 語.txt")]
    [InlineData(@"PS C:\Users\Public> dir", @"C:\Users\Public")]
    [InlineData(@"cp C:/work/a.txt D:/backup/a.txt", @"C:\work\a.txt", @"D:\backup\a.txt")]
    [InlineData(@"ratio 3:/4, http:// and a\b and x/y at 10:30")]
    [InlineData("nothing here")]
    public void Paths_are_found_in_surrounding_text(string text, params string[] expected) =>
        Assert.Equal(expected, PathExtractor.Extract(text).Select(e => e.Value));

    [Fact]
    public void Extraction_removes_duplicates_and_stays_fast_on_large_text()
    {
        Assert.Single(PathExtractor.Extract("C:\\a.txt\nc:\\A.TXT\n\"C:/a.txt\""));
        var log = string.Concat(Enumerable.Range(0, 40_000).Select(i => $"[12:30:{i % 60:00}] warning: could not open C:\\logs\\run {i % 900}\\step.log (code 5) after retry\r\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(900, PathExtractor.Extract(log).Count);
        PathExtractor.Extract(new string('\\', 200_000));
        PathExtractor.Extract(string.Concat(Enumerable.Repeat("C:\\a b ", 30_000)));
        Assert.True(clock.Elapsed.TotalSeconds < 8, clock.Elapsed.ToString());
    }

    // ---------- Locate ----------

    [Fact]
    public async Task Stalled_searches_cannot_pile_up_and_never_report_late()
    {
        using var t = new TempFolder();
        t.File("a.txt"); t.File(@"sub\a.txt");
        using var release = new ManualResetEventSlim();
        int late = 0;
        var stalled = Enumerable.Range(0, 2).Select(_ =>
        {
            var cts = new CancellationTokenSource();
            var started = new TaskCompletionSource();
            var count = 0;
            // The first match blocks like a server that stopped answering.
            var search = MissingFileLocator.SearchAsync(["a.txt"], [t.Root], _ => { if (++count > 1) Interlocked.Increment(ref late); started.TrySetResult(); release.Wait(); }, null, cts.Token);
            return (cts, started, search);
        }).ToList();
        foreach (var (cts, started, search) in stalled)
        {
            await started.Task;
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search); // the caller is released at once
        }
        await Assert.ThrowsAsync<TimeoutException>(() => MissingFileLocator.SearchAsync(["a.txt"], [t.Root], _ => { }, null, default));
        release.Set();
        await Task.Delay(300);
        var found = 0;
        await MissingFileLocator.SearchAsync(["a.txt"], [t.Root], _ => found++, null, default);
        Assert.Equal((2, 0), (found, late));
    }

    [Fact]
    public async Task More_matches_can_be_requested()
    {
        using var t = new TempFolder();
        for (var i = 0; i < 12; i++) t.File($@"{i}\a.txt");
        async Task<(int, int)> Search(int limit)
        {
            var found = 0;
            var summary = await MissingFileLocator.SearchAsync(["a.txt", "b.txt"], [t.Root], _ => found++, null, default, limit);
            return (found, summary.Totals.GetValueOrDefault("a.txt"));
        }
        Assert.Equal((5, 12), await Search(5));
        Assert.Equal((12, 0), await Search(50));
    }
}
