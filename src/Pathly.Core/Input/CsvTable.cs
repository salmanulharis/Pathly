using System.Text;

namespace Pathly.Core.Input;

/// <summary>A CSV file as text. Cells are only ever data: nothing in them is evaluated.</summary>
public sealed class CsvTable
{
    private static readonly HashSet<string> PathNames = new(StringComparer.OrdinalIgnoreCase)
        { "location", "path", "filepath", "fullpath", "filelocation", "fullname", "url", "uri", "link" };

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<string[]> Rows { get; }
    /// <summary>The column that holds the paths, or null if the user has to say.</summary>
    public int? PathColumn { get; }

    private CsvTable(List<string[]> records)
    {
        var width = records.Count == 0 ? 0 : records.Max(r => r.Length);
        var first = records.FirstOrDefault() ?? [];
        var named = Enumerable.Range(0, first.Length).Where(i => PathNames.Contains(new string(first[i].Where(char.IsLetter).ToArray()))).ToList();
        var hasHeader = named.Count > 0 || (!first.Any(IsPath) && records.Skip(1).Any(r => r.Any(IsPath)));
        Rows = hasHeader ? records.Skip(1).ToList() : records;
        Columns = Enumerable.Range(0, width).Select(i => hasHeader && i < first.Length && first[i].Trim().Length > 0 ? first[i].Trim() : $"Column {i + 1}").ToList();
        var withPaths = Enumerable.Range(0, width).Where(i => Rows.Take(200).Any(r => i < r.Length && IsPath(r[i]))).ToList();
        PathColumn = width == 1 ? 0
            : named.Count == 1 && (withPaths.Count == 0 || withPaths.Contains(named[0])) ? named[0]
            : named.Count == 0 && withPaths.Count == 1 ? withPaths[0] : null;
    }

    private static bool IsPath(string cell) => InputParser.ParseEntry(Unguard(cell)).Kind != EntryKind.Invalid;

    /// <summary>The first few values of a column, to recognise it by.</summary>
    public string Sample(int column) => string.Join("  ·  ", Values(column).Values.Take(2));

    /// <returns>The non-empty cells of a column, and how many rows had none.</returns>
    public (List<string> Values, int Empty) Values(int column)
    {
        var values = Rows.Select(r => column < r.Length ? Unguard(r[column]).Trim() : "").ToList();
        return (values.Where(v => v.Length > 0).ToList(), values.Count(v => v.Length == 0));
    }

    /// <summary>Removes the apostrophe that <see cref="ListFiles"/> and spreadsheets put before text that looks like a formula.</summary>
    private static string Unguard(string cell) => cell.Length > 1 && cell[0] == '\'' && ListFiles.LooksLikeFormula(cell.AsSpan(1)) ? cell[1..] : cell;

    /// <exception cref="IOException">The file isn't well-formed enough to trust any of it.</exception>
    public static CsvTable Parse(string text)
    {
        // A first line such as "sep=;" is Excel's way of naming the separator.
        char? declared = null;
        if (text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && text.Length > 4)
        {
            declared = text[4];
            text = text[Math.Min(text.Length, text.IndexOf('\n') is var end and >= 0 ? end + 1 : text.Length)..];
        }
        var separator = declared ?? FindSeparator(text);
        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, wasQuoted = false;
        int line = 1, openedAt = 0;
        void EndField() { fields.Add(field.ToString()); field.Clear(); wasQuoted = false; }
        void EndRecord()
        {
            EndField();
            if (fields.Count > 1 || fields[0].Trim().Length > 0) records.Add([.. fields]);
            fields.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || (c == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))) line++;
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && !wasQuoted && string.IsNullOrWhiteSpace(field.ToString())) { field.Clear(); (quoted, wasQuoted, openedAt) = (true, true, line); }
            else if (c == separator) EndField();
            else if (c == '\n') EndRecord();
            else if (c == '\r') { if (i + 1 == text.Length || text[i + 1] != '\n') EndRecord(); }
            else field.Append(c);
        }
        if (quoted) throw new IOException($"The quotation mark opened on line {openedAt:N0} is never closed, so the file can’t be read reliably.");
        if (field.Length > 0 || fields.Count > 0) EndRecord();
        return new CsvTable(records);
    }

    private static char FindSeparator(string text)
    {
        // Commas, semicolons (used by Excel in many countries) or tabs, whichever the first line has most of outside quotes.
        Span<int> counts = [0, 0, 0];
        const string separators = ",;\t";
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && c is '\r' or '\n') break;
            else if (!quoted && separators.IndexOf(c) is var i and >= 0) counts[i]++;
        }
        return counts[1] > counts[0] && counts[1] >= counts[2] ? ';' : counts[2] > counts[0] ? '\t' : ',';
    }
}
