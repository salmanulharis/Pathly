namespace Pathly.Core.Input;

public enum EntryKind { Invalid, LocalPath, NetworkPath, Url }

/// <summary>One line of user input, normalised but with the original text preserved.</summary>
/// <param name="Original">The text as the user supplied it (surrounding quotes and whitespace removed).</param>
/// <param name="Value">Normalised absolute path, or the URL exactly as entered.</param>
/// <param name="Key">Identity used for duplicate detection. Compare ordinally.</param>
/// <param name="Problem">Why the entry is invalid; null when it is valid.</param>
public sealed record PathEntry(string Original, EntryKind Kind, string Value, string Key, Uri? Url = null, string? Problem = null)
{
    /// <summary>Entered as a relative path and resolved against the base folder the user chose.</summary>
    public bool IsRelative { get; init; }
    /// <summary>A relative path that climbs out of the base folder with "..".</summary>
    public bool IsOutsideBase { get; init; }
    /// <summary>Would be a relative path if there were a base folder.</summary>
    public bool NeedsBase { get; init; }
    public bool IsFileSystem => Kind is EntryKind.LocalPath or EntryKind.NetworkPath;
}

public sealed record ParseResult(IReadOnlyList<PathEntry> Entries, int DuplicateCount);
