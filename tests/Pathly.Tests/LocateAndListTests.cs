using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Pathly.Core.Input;
using Pathly.Core.Operations;

namespace Pathly.Tests;

[Collection("Locate")]
public class LocateAndListTests
{
    private static async Task<(List<string> Found, LocateSummary Summary)> Search(string[] names, params string[] roots)
    {
        var found = new List<LocateMatch>();
        var summary = await MissingFileLocator.SearchAsync(names, roots, found.Add, null, default);
        return (found.Select(m => m.Path).Order().ToList(), summary);
    }

    [Fact]
    public async Task Finds_every_exact_match_in_one_pass()
    {
        using var t = new TempFolder();
        string a = t.File(@"x\Report.PDF"), b = t.File(@"y\deep\report.pdf"), c = t.File(@"y\日本 語.txt");
        t.File(@"x\report.pdf.bak"); t.File(@"x\my report.pdf"); t.File(@"x\report"); t.Folder(@"z\report.pdf");
        // The second root is inside the first and must not produce duplicates.
        var (found, summary) = await Search(["report.pdf", "日本 語.txt", "nowhere.txt"], t.Root, t.At("y"));
        Assert.Equal(new[] { a, b, c }.Order(), found);
        Assert.Equal((6, 0, 0, 0), (summary.Folders, summary.Unreadable, summary.Links, summary.Totals.Count));
    }

    [Fact]
    public async Task Does_not_follow_links_so_loops_end()
    {
        using var t = new TempFolder();
        using var outside = new TempFolder();
        outside.File("a.txt");
        var file = t.File(@"one\a.txt");
        foreach (var (link, target) in new[] { (t.At("one", "loop"), t.Root), (t.At("away"), outside.Root) })
            Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!.WaitForExit();
        var (found, summary) = await Search(["a.txt"], t.Root);
        Assert.Equal([file], found);
        Assert.Equal((2, 2), (summary.Folders, summary.Links));
        Directory.Delete(t.At("one", "loop")); // so that the folders can be removed afterwards
        Directory.Delete(t.At("away"));
    }

    [Fact]
    public async Task Reports_folders_it_could_not_read_and_continues()
    {
        using var t = new TempFolder();
        using var other = new TempFolder();
        var file = t.File(@"open\a.txt");
        t.File(@"closed\a.txt");
        var closed = new DirectoryInfo(t.At("closed"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = closed.GetAccessControl();
        security.AddAccessRule(rule);
        closed.SetAccessControl(security);
        try
        {
            var (found, summary) = await Search(["a.txt"], t.Root, other.At("no such folder"));
            Assert.Equal([file], found);
            Assert.Equal(2, summary.Unreadable);
        }
        finally { security.RemoveAccessRule(rule); closed.SetAccessControl(security); }
    }

    [Fact]
    public async Task Can_be_cancelled_and_limits_very_common_names()
    {
        using var t = new TempFolder();
        for (var i = 0; i < MissingFileLocator.MaxMatchesPerName + 5; i++) t.File($@"{i}\index.html");
        var (found, summary) = await Search(["index.html"], t.Root);
        Assert.Equal((MissingFileLocator.MaxMatchesPerName, MissingFileLocator.MaxMatchesPerName + 5), (found.Count, summary.Totals["INDEX.html"]));
        using var cts = new CancellationTokenSource();
        // Cancel() would continue this test on the search's own thread, whose file calls are being aborted.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MissingFileLocator.SearchAsync(["index.html"], [t.Root], _ => cts.CancelAsync(), null, cts.Token));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("+x", "'+x")]
    [InlineData("  =HYPERLINK(1,2)", "\"'  =HYPERLINK(1,2)\"")]
    [InlineData("＝1", "'＝1")]
    [InlineData("é 日本", "é 日本")]
    public void Csv_fields_are_quoted_and_cannot_become_formulas(string value, string expected) => Assert.Equal(expected, ListFiles.Field(value));

    [Fact]
    public async Task Exports_hide_credentials_and_signatures_unless_asked_and_import_again()
    {
        using var t = new TempFolder();
        string[] lines = [@"C:\Files\ä, b.txt", "https://user:secret@example.com/a%20b.zip?sig=abc#frag", "https://example.com/plain.zip", @"\\server\share\日本.txt"];
        var entries = lines.Select(l => InputParser.ParseEntry(l)).ToList();
        Assert.Equal(1, entries.Count(ListFiles.HasPrivateParts));

        var text = ListFiles.ToText(entries, includePrivate: false);
        Assert.Contains("https://example.com/a%20b.zip\r\n", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("sig=", text);
        Assert.Contains("sig=abc", ListFiles.ToText(entries, includePrivate: true));

        await ListFiles.SaveAsync(t.At("list.txt"), text);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(t.At("list.txt")).Take(3));
        Assert.Equal(4, InputParser.Parse(await ListFiles.ReadAsync(t.At("list.txt"))).Entries.Count);

        var csv = ListFiles.ToCsv([new("ä, b.txt", "File", "Found", entries[0], 1234, new DateTime(2025, 1, 2, 3, 4, 5), null)], false);
        Assert.Equal("Name,Type,Status,Location,Size (bytes),Modified,Details\r\n\"ä, b.txt\",File,Found,\"C:\\Files\\ä, b.txt\",1234,2025-01-02 03:04:05,\r\n", csv);
    }

    [Fact]
    public async Task Imports_common_encodings_and_rejects_binary_files()
    {
        using var t = new TempFolder();
        const string content = "C:\\é\\x.txt";
        File.WriteAllText(t.At("16.txt"), content, Encoding.Unicode);
        File.WriteAllBytes(t.At("ansi.txt"), Encoding.Latin1.GetBytes(content));
        File.WriteAllBytes(t.At("binary.txt"), [1, 0, 2, 0, 0]);
        Assert.Equal(content, await ListFiles.ReadAsync(t.At("16.txt")));
        Assert.Equal(content, await ListFiles.ReadAsync(t.At("ansi.txt")));
        await Assert.ThrowsAsync<IOException>(() => ListFiles.ReadAsync(t.At("binary.txt")));
    }
}
