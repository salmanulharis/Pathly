using System.Text.RegularExpressions;

namespace Pathly.Core.Input;

/// <summary>
/// Finds likely Windows paths and links inside logs, messages, configuration files and other text. Where an unquoted path
/// ends can be ambiguous, so results are suggestions for the user to confirm. Nothing is looked up or contacted.
/// </summary>
public static partial class PathExtractor
{
    public const int MaxCandidates = 5000;

    // A link, or the start of an absolute path. The letter check keeps "http://" and "abc:/" from looking like a drive.
    [GeneratedRegex(@"https?:(?:\\?/){2}[^\s<>""|]+|file:(?:\\?/){2,}[^\s<>""|]+|(?<![\p{L}\p{N}])[A-Za-z]:(?:\\|\\?/(?!/))|(?<![\\\p{L}\p{N}:/.])\\\\(?:\?\\|(?:\\\\)?[\p{L}\p{N}])|%[A-Za-z_][\w()]*%\\", RegexOptions.IgnoreCase)]
    private static partial Regex Start();

    [GeneratedRegex(@"\.[\p{L}\p{N}_~-]{1,12}(?=$|[\s,;:(){}\[\]'’!?。，、；：）」]|\.(?:\s|$))")]
    private static partial Regex Extension();

    // Words that follow a file name in a sentence rather than belong to it.
    [GeneratedRegex(@"\G[\s,;:)\]}'’]*\s(?:->|=>|[-–—|]|and|or|to|into|from|in|at|on|is|was|were|has|not|does|could|cannot|for|with|by|because|due)\s", RegexOptions.IgnoreCase)]
    private static partial Regex Continues();

    public static List<PathEntry> Extract(string text)
    {
        var found = new List<PathEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.IndexOfAny('\\', '/') < 0) continue;
            foreach (var candidate in FromLine(line.ToString()))
            {
                var entry = InputParser.ParseEntry(candidate);
                if (entry.Kind == EntryKind.Invalid || !seen.Add(entry.Key)) continue;
                found.Add(entry);
                if (found.Count == MaxCandidates) return found;
            }
        }
        return found;
    }

    private static IEnumerable<string> FromLine(string line)
    {
        for (var at = 0; at < line.Length;)
        {
            var match = Start().Match(line, at);
            if (!match.Success) yield break;
            var start = match.Index;
            if (match.Value.Contains("//", StringComparison.Ordinal) || match.Value.Contains(@"\/\/", StringComparison.Ordinal))
            {
                if (match.Length > 7 && match.Value[1] != ':')
                {
                    var link = TrimEnd(Closed(line, start, match.Value).Replace(@"\/", "/"));
                    at = start + Math.Max(link.Length, 1);
                    yield return link;
                    continue;
                }
            }
            var (path, end) = Closing(line, start) is { } close and >= 0 ? (line[start..close].TrimEnd('\\'), close + 1) : Unquoted(line, start);
            at = Math.Max(end, start + 1);
            yield return Unescape(path);
        }
    }

    /// <summary>A single-quoted link ends at its quote, although an apostrophe is legal in a link.</summary>
    private static string Closed(string line, int start, string value) =>
        start > 0 && line[start - 1] is '\'' or '`' or '‘' && value.IndexOf(line[start - 1] == '‘' ? '’' : line[start - 1]) is var end and > 0 ? value[..end] : value;

    /// <returns>Where the quotation that starts right before the path ends, or -1.</returns>
    private static int Closing(string line, int start)
    {
        if (start == 0) return -1;
        var close = line[start - 1] switch { '"' => '"', '\'' => '\'', '`' => '`', '“' => '”', '‘' => '’', '<' => '>', _ => '\0' };
        if (close == '\0') return -1;
        for (var i = start; (i = line.IndexOf(close, i)) >= 0; i++)
            // An apostrophe inside a name ("Anna's files") is followed by a letter.
            if (close is not ('\'' or '’') || i + 1 == line.Length || !char.IsLetterOrDigit(line[i + 1])) return i;
        return -1;
    }

    private static (string Path, int End) Unquoted(string line, int start)
    {
        // It can't go past a character that no path contains, or past the start of the next path.
        var limit = line.AsSpan(start + 2).IndexOfAny("<>|?*\"\t:") is var illegal and >= 0 ? start + 2 + illegal : line.Length;
        if (line.AsSpan(start).StartsWith(@"\\?\")) limit = line.AsSpan(start + 6).IndexOfAny("<>|?*\"\t:") is var next and >= 0 ? start + 6 + next : line.Length;
        if (limit + 1 < line.Length && limit - 1 > start && line[limit] == ':' && (line[limit + 1] is '\\' or '/') && !char.IsLetterOrDigit(line[limit - 2])) limit--;
        if (line.AsSpan(start + 2, limit - start - 2).IndexOf(@" \\") is var share and >= 0) limit = start + 2 + share;
        var run = line[start..limit];

        // Usually it ends with the first file extension, unless more folders follow.
        foreach (Match extension in Extension().Matches(run))
        {
            var end = extension.Index + extension.Length;
            if (run.IndexOf('\\', end) < 0 && run.IndexOf('/', end) < 0 || Continues().IsMatch(run, end)) return (run[..end], start + end);
        }
        // Otherwise it is a folder. A line that holds nothing else is taken whole; in a sentence the last name ends at a space.
        if (!line.AsSpan(0, start).IsWhiteSpace() || limit < line.Length)
        {
            var last = run.LastIndexOfAny(['\\', '/']);
            var space = run.IndexOf(' ', last + 1);
            if (space > 0) run = run[..space];
        }
        return (TrimEnd(run), start + run.Length);
    }

    private static string TrimEnd(string s)
    {
        while (s.Length > 0 && (s[^1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '’' or '`' or ' ' || Unbalanced(s))) s = s[..^1];
        return s;

        static bool Unbalanced(string s)
        {
            var open = s[^1] switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
            return open != '\0' && s.Count(c => c == open) < s.Count(c => c == s[^1]);
        }
    }

    /// <summary>JSON and source code double every backslash.</summary>
    private static string Unescape(string path)
    {
        path = path.Replace(@"\/", "/");
        var body = path.StartsWith(@"\\", StringComparison.Ordinal) ? path.StartsWith(@"\\\\", StringComparison.Ordinal) ? 0 : 2 : 0;
        return path.IndexOf(@"\\", body, StringComparison.Ordinal) >= 0 ? path[..body] + path[body..].Replace(@"\\", @"\") : path;
    }
}
