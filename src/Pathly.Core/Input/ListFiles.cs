using System.Globalization;
using System.Text;

namespace Pathly.Core.Input;

public sealed record ExportRow(string Name, string Type, string Status, PathEntry Entry, long? Size, DateTime? Modified, string? Detail);

/// <summary>Reads and writes lists of paths.</summary>
public static class ListFiles
{
    private const long MaxImportBytes = 32 << 20;

    /// <summary>True when a URL carries sign-in details, a query string (often a signature or token) or a fragment.</summary>
    public static bool HasPrivateParts(PathEntry entry) =>
        entry.Url is { } url && (url.UserInfo.Length > 0 || url.Query.Length > 1 || url.Fragment.Length > 1);

    public static string PublicForm(PathEntry entry) => HasPrivateParts(entry)
        ? entry.Url!.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : entry.Value;

    private static string Address(PathEntry entry, bool includePrivate) => includePrivate ? entry.Value : PublicForm(entry);

    public static string ToCsv(IEnumerable<ExportRow> rows, bool includePrivate)
    {
        var sb = new StringBuilder("Name,Type,Status,Location,Size (bytes),Modified,Details\r\n");
        foreach (var r in rows)
        {
            string[] fields = [r.Name, r.Type, r.Status, Address(r.Entry, includePrivate), r.Size?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.Modified?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "", r.Detail ?? ""];
            sb.AppendJoin(',', fields.Select(Field)).Append("\r\n");
        }
        return sb.ToString();
    }

    public static string ToText(IEnumerable<PathEntry> entries, bool includePrivate) =>
        string.Concat(entries.Select(e => Address(e, includePrivate) + "\r\n"));

    /// <summary>Quotes when needed, and stops spreadsheets from running a cell as a formula.</summary>
    internal static string Field(string value)
    {
        if (value.TrimStart(' ') is { Length: > 0 } t && "=+-@\t\r\n＝＋－＠".Contains(t[0])) value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 || value.StartsWith(' ') || value.EndsWith(' ') ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    /// <summary>UTF-8 with a byte-order mark, which Excel needs to read Unicode correctly.</summary>
    public static Task SaveAsync(string path, string content) => File.WriteAllTextAsync(path, content, new UTF8Encoding(true));

    /// <exception cref="IOException">The file can't be read or isn't a reasonable list.</exception>
    public static async Task<string> ReadAsync(string path, CancellationToken ct = default)
    {
        if (new FileInfo(path).Length > MaxImportBytes) throw new IOException("This file is too large to be a list of paths.");
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); } // an older, non-Unicode text file
        return text.Contains('\0') ? throw new IOException("This isn’t a text file.") : text;
    }
}
