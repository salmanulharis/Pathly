using Pathly.Core.Input;

namespace Pathly.Tests;

public class InputParserTests
{
    [Theory]
    [InlineData(@"C:\Data\a.txt", @"C:\Data\a.txt")]
    [InlineData("  \"C:\\My Files\\a, b; c.txt\"  ", @"C:\My Files\a, b; c.txt")]
    [InlineData(@"C:/Data/sub/../a.txt", @"C:\Data\a.txt")]
    [InlineData("\u202AC:\\Data\\a.txt", @"C:\Data\a.txt")]
    [InlineData("'C:\\Data\\a.txt'", @"C:\Data\a.txt")]
    [InlineData("“C:\\Data\\a.txt”", @"C:\Data\a.txt")]
    [InlineData(@"D:", @"D:\")]
    [InlineData(@"C:\Data\", @"C:\Data")]
    [InlineData(@"C:\Données\日本語 📁.txt", @"C:\Données\日本語 📁.txt")]
    [InlineData(@"C:\It's\100% done & more (1).txt", @"C:\It's\100% done & more (1).txt")]
    [InlineData(@"\\?\C:\Data\a.txt", @"C:\Data\a.txt")]
    [InlineData("file:///C:/My%20Files/a%23b.txt", @"C:\My Files\a#b.txt")]
    [InlineData("file:///C:/Data/a#b.txt", @"C:\Data\a#b.txt")]
    [InlineData("file://localhost/C:/Data/a.txt", @"C:\Data\a.txt")]
    public void Local_paths_are_normalised(string input, string expected)
    {
        var e = InputParser.ParseEntry(input);
        Assert.Equal((EntryKind.LocalPath, expected), (e.Kind, e.Value));
    }

    [Theory]
    [InlineData(@"\\server\share\a b.txt", @"\\server\share\a b.txt")]
    [InlineData("//server/share/x", @"\\server\share\x")]
    [InlineData("file://server/share/a%20b.txt", @"\\server\share\a b.txt")]
    [InlineData(@"\\?\UNC\server\share\x", @"\\server\share\x")]
    public void Network_paths_are_recognised(string input, string expected)
    {
        var e = InputParser.ParseEntry(input);
        Assert.Equal((EntryKind.NetworkPath, expected), (e.Kind, e.Value));
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData(@"C:relative.txt")]
    [InlineData(@"C:\a<b>.txt")]
    [InlineData(@"C:\what?.txt")]
    [InlineData(@"C:\file.txt:stream")]
    [InlineData(@"\\server")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("ftp://example.com/a")]
    [InlineData("http://")]
    [InlineData(@"%PATHLY_NOT_DEFINED%\a.txt")]
    public void Invalid_input_is_reported_with_a_reason(string input)
    {
        var e = InputParser.ParseEntry(input);
        Assert.Equal(EntryKind.Invalid, e.Kind);
        Assert.False(string.IsNullOrEmpty(e.Problem));
        Assert.Equal(input, e.Original);
    }

    [Fact]
    public void Urls_keep_their_exact_text()
    {
        const string url = "https://Example.com/A%20b/file,1.pdf?sig=a%2Bb&x=%TEMP%#part";
        var e = InputParser.ParseEntry(url);
        Assert.Equal((EntryKind.Url, url), (e.Kind, e.Value));
    }

    [Fact]
    public void Environment_variables_expand_only_when_the_result_makes_sense()
    {
        Environment.SetEnvironmentVariable("PATHLY_T", @"C:\Data");
        Environment.SetEnvironmentVariable("PATHLY_N", "bob");
        Assert.Equal(@"C:\Data\a.txt", InputParser.ParseEntry(@"%PATHLY_T%\a.txt").Value);
        Assert.Equal(@"C:\Users\bob\a.txt", InputParser.ParseEntry(@"C:\Users\%PATHLY_N%\a.txt").Value);
        Assert.Equal(@"C:\x\%PATHLY_T%\a.txt", InputParser.ParseEntry(@"C:\x\%PATHLY_T%\a.txt").Value); // literal name
        Assert.Equal(@"C:\%PATHLY_N%.txt", InputParser.ParseEntry("file:///C:/%25PATHLY_N%25.txt").Value); // URIs never expand
    }

    [Fact]
    public void Duplicates_are_case_insensitive_for_paths_but_not_for_url_paths()
    {
        var r = InputParser.Parse("C:\\Data\\A.txt\r\n\"c:\\data\\a.TXT\"\n\nC:/data/a.txt\nhttps://EX.com/A\nhttps://ex.com:443/A#x\nhttps://ex.com/a");
        Assert.Equal((3, 3), (r.Entries.Count, r.DuplicateCount));
    }

    [Fact]
    public void Several_quoted_paths_on_one_line_are_separated_but_commas_never_split()
    {
        Assert.Equal([@"C:\a b", @"C:\c, d"], InputParser.Parse("\"C:\\a b\", \"C:\\c, d\"").Entries.Select(e => e.Value));
        Assert.Single(InputParser.Parse(@"C:\a, C:\b").Entries);
    }

    [Fact]
    public void Rewrite_drops_and_renames_lines()
    {
        var gone = InputParser.PathKey(@"C:\gone");
        var moved = InputParser.PathKey(@"C:\old");
        var text = InputParser.Rewrite("C:\\keep\nC:\\GONE\n\"C:\\old\"\nhalf typed", e => e.Key == gone ? null : e.Key == moved ? @"D:\new" : e.Original);
        Assert.Equal(["C:\\keep", "D:\\new", "half typed"], text.Split(Environment.NewLine));
    }

    /// <summary>With the prefix, Windows takes every character literally. Dropping it must never point at a different file.</summary>
    [Theory]
    [InlineData(@"\\?\C:\a\b.txt", @"C:\a\b.txt")]
    [InlineData(@"\\?\UNC\server\share\b.txt", @"\\server\share\b.txt")]
    [InlineData(@"\\?\C:\a\b.txt.", null)]
    [InlineData(@"\\?\C:\a \b.txt", @"C:\a \b.txt")] // only the end of a path is trimmed
    [InlineData(@"\\?\C:\a\..\b.txt", null)]
    [InlineData(@"C:\a\..\b.txt", @"C:\b.txt")]
    public void A_literal_path_is_never_turned_into_another_one(string text, string? expected)
    {
        var entry = InputParser.ParseEntry(text);
        if (expected is null) Assert.Equal(EntryKind.Invalid, entry.Kind); else Assert.Equal(expected, entry.Value);
    }
}
