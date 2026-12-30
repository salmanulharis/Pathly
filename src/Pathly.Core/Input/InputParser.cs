using System.Text;
using System.Text.RegularExpressions;

namespace Pathly.Core.Input;

/// <summary>
/// Turns pasted text into entries. Only line breaks separate entries; commas and spaces are legal in
/// paths and never split. The sole exception is a line made up entirely of double-quoted tokens, which is
/// unambiguous because a double quote cannot occur in a Windows path or a URL.
/// </summary>
public static partial class InputParser
{
    private const int MaxPathLength = 32_000;
    private static readonly char[] IllegalPathChars = ['<', '>', '|', '?', '*', '"', ':'];

    [GeneratedRegex("""^\s*(?:"[^"]+"[\s,;]*)+$""")]
    private static partial Regex QuotedTokensLine();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedToken();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.\-]+://")]
    private static partial Regex AnyScheme();

    /// <param name="baseFolder">Absolute folder that relative paths start from. Without one they are reported, never guessed.</param>
    public static ParseResult Parse(string? text, string? baseFolder = null)
    {
        var entries = new List<PathEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = 0;
        foreach (var token in Tokenize(text))
        {
            var entry = ParseEntry(token, baseFolder);
            if (seen.Add(entry.Key)) entries.Add(entry);
            else duplicates++;
        }
        return new ParseResult(entries, duplicates);
    }

    /// <summary>Rewrites the tokens of <paramref name="text"/>: the callback gets each entry's key and returns
    /// null to drop it, or the text to keep. Used to keep the input box in step with removed or moved results.</summary>
    public static string Rewrite(string text, Func<PathEntry, string?> map, string? baseFolder = null)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var token in Tokenize(text))
        {
            var mapped = map(ParseEntry(token, baseFolder));
            if (mapped is null) continue;
            if (sb.Length > 0) sb.Append(Environment.NewLine);
            sb.Append(mapped);
        }
        return sb.ToString();
    }

    private static IEnumerable<string> Tokenize(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Contains('"') && QuotedTokensLine().IsMatch(line))
            {
                foreach (Match m in QuotedToken().Matches(line))
                    if (Clean(m.Groups[1].Value) is { Length: > 0 } quoted) yield return quoted;
            }
            else if (Clean(line) is { Length: > 0 } cleaned) yield return cleaned;
        }
    }

    public static PathEntry ParseEntry(string raw, string? baseFolder = null)
    {
        var text = Clean(raw);
        if (StartsWith(text, "http://") || StartsWith(text, "https://")) return ParseUrl(text);
        if (StartsWith(text, "file:")) return ParseFileUri(text);
        if (AnyScheme().IsMatch(text)) return Invalid(text, "This link type isn’t supported. Use http, https or file.");
        return ParsePath(text, ExpandVariables(text), baseFolder);
    }

    private static string Clean(string s)
    {
        s = s.Trim().Trim(InvisibleMarks).Trim();
        if (s.Length < 2) return s;
        // A double quote is illegal in paths and URLs, so stray ones at the ends are always wrappers.
        s = s.Trim('"').Trim();
        if (s.Length > 2 && IsWrapped(s) && LooksRooted(s[1..^1].TrimStart())) s = s[1..^1].Trim();
        return s;
    }

    // Byte-order mark, zero-width characters and direction marks; Windows' own Properties dialog adds U+202A.
    private static readonly char[] InvisibleMarks =
        ['\uFEFF', '\u200B', '\u200E', '\u200F', '\u202A', '\u202B', '\u202C', '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069'];

    private static bool IsWrapped(string s) =>
        (s[0], s[^1]) is ('\'', '\'') or ('“', '”') or ('‘', '’') or ('<', '>') or ('`', '`');

    private static bool LooksRooted(string s) =>
        s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith('%') || AnyScheme().IsMatch(s) ||
        (s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == ':');

    private static PathEntry ParseUrl(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return Invalid(text, "This web address isn’t valid.");
        // Host and scheme are case-insensitive; path and query are not. Fragments never reach the server.
        var key = uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + uri.PathAndQuery;
        return new PathEntry(text, EntryKind.Url, text, "url|" + key, uri);
    }

    private static PathEntry ParseFileUri(string text)
    {
        // '#' is legal in file names and, in practice, never a fragment in a file link.
        if (!Uri.TryCreate(text.Replace("#", "%23"), UriKind.Absolute, out var uri) || !uri.IsFile)
            return Invalid(text, "This file link isn’t valid.");
        var path = uri.LocalPath;
        const string localhost = @"\\localhost\";
        if (StartsWith(path, localhost) && path.Length > localhost.Length + 1 && path[localhost.Length + 1] == ':')
            path = path[localhost.Length..];
        return ParsePath(text, path);
    }

    private static string ExpandVariables(string text)
    {
        if (!text.Contains('%')) return text;
        var expanded = Environment.ExpandEnvironmentVariables(text);
        // "%NAME%" can be a literal file name. If expanding put a second root inside the path, keep the literal.
        return expanded != text && LooksRooted(text) && !text.StartsWith('%') && expanded.IndexOf(':', 2) >= 0 ? text : expanded;
    }

    private static PathEntry ParsePath(string original, string path, string? baseFolder = null)
    {
        path = path.Replace('/', '\\');
        var isVerbatim = StartsWith(path, @"\\?\");
        if (StartsWith(path, @"\\?\UNC\")) path = @"\\" + path[8..];
        else if (StartsWith(path, @"\\?\")) path = path[4..];
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal)) return Invalid(original, "Device paths aren’t supported.");
        if (path.Length > MaxPathLength) return Invalid(original, "This path is too long.");

        int rootLength;
        EntryKind kind;
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            if (path.Length == 2) path += "\\";
            if (path[2] != '\\') return Invalid(original, "Use a full path, such as C:\\Folder\\file.txt.");
            (rootLength, kind) = (3, EntryKind.LocalPath);
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return Invalid(original, "A network path needs a server and a share, such as \\\\server\\share.");
            (rootLength, kind) = (2, EntryKind.NetworkPath);
        }
        else
        {
            if (path.StartsWith('%')) return Invalid(original, "This environment variable isn’t defined.");
            if (path.StartsWith('\\')) return Invalid(original, "This path has no drive. Use a full path, such as C:\\Folder\\file.txt.");
            if (baseFolder is null)
            {
                var looksRelative = path.Contains('\\') || Path.HasExtension(path);
                return Invalid(original, looksRelative ? "This is a relative path. Set a base folder to check it." : "Use a full path, such as C:\\Folder\\file.txt.") with { NeedsBase = looksRelative };
            }
            if (path.AsSpan().IndexOfAny(IllegalPathChars) >= 0) return Invalid(original, "This path contains characters Windows doesn’t allow.");
            var resolved = ParsePath(original, Path.Combine(baseFolder, path));
            var inside = Path.TrimEndingDirectorySeparator(baseFolder) + (baseFolder.EndsWith('\\') && baseFolder.Length <= 3 ? "" : "\\");
            return resolved.Kind == EntryKind.Invalid ? resolved : resolved with
            {
                IsRelative = true,
                IsOutsideBase = !StartsWith(resolved.Value, inside) && !resolved.Value.Equals(Path.TrimEndingDirectorySeparator(baseFolder), StringComparison.OrdinalIgnoreCase),
            };
        }

        var rest = path.AsSpan(rootLength);
        if (rest.IndexOfAny(IllegalPathChars) >= 0 || rest.IndexOfAnyInRange('\0', '\x1F') >= 0)
            return Invalid(original, "This path contains characters Windows doesn’t allow.");

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
        {
            return Invalid(original, "This path isn’t valid.");
        }
        if (full.StartsWith(@"\\.\", StringComparison.Ordinal)) return Invalid(original, "This is a reserved Windows device name.");
        full = Path.TrimEndingDirectorySeparator(full);
        // "\\?\C:\a." names a different file from "C:\a.", which Windows reads as "C:\a".
        if (isVerbatim && full != Path.TrimEndingDirectorySeparator(path)) return Invalid(original, "Without its \\\\?\\ prefix this path would mean a different item, so it can’t be used here.");
        return new PathEntry(original, kind, full, PathKey(full));
    }

    public static PathEntry FromPath(string path) => ParsePath(path, path);

    public static string PathKey(string path) => "path|" + Path.TrimEndingDirectorySeparator(path).ToUpperInvariant();

    private static PathEntry Invalid(string text, string problem) =>
        new(text, EntryKind.Invalid, text, "invalid|" + text, null, problem);

    private static bool StartsWith(string s, string prefix) => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
