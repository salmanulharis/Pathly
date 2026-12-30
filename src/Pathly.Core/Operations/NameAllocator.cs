using Pathly.Core.Checking;

namespace Pathly.Core.Operations;

/// <summary>The destination itself is the problem, so trying further names would be pointless.</summary>
public sealed class DestinationException(string message) : IOException(message);

/// <summary>Hands out names that are free both on disk and within the current batch.</summary>
internal sealed class NameAllocator(string folder)
{
    private const int MaxNameLength = 255; // the NTFS, exFAT and ReFS limit
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _nextNumber = new(StringComparer.OrdinalIgnoreCase);

    public bool IsTaken(string name) => _taken.Contains(name);
    public void Reserve(string name) => _taken.Add(name);

    /// <exception cref="DestinationException">The destination can't be read, so no name can be proved free.</exception>
    public string Take(string name, bool isDirectory, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_taken.Contains(name) && !Exists(name))
        {
            _taken.Add(name);
            return name;
        }

        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isDirectory ? "" : Path.GetExtension(name);
        if (stem.Length == 0) (stem, extension) = (name, ""); // ".gitignore"

        // One listing instead of one probe per number.
        if (!_nextNumber.TryGetValue(name, out var number))
        {
            number = 2;
            LoadNumbered(ct);
        }
        for (; ; number++)
        {
            ct.ThrowIfCancellationRequested();
            var suffix = $" ({number}){extension}";
            if (suffix.Length >= MaxNameLength) throw new DestinationException("No shorter name is possible for this item.");
            var candidate = Shorten(stem, MaxNameLength - suffix.Length) + suffix;
            if (_taken.Contains(candidate) || Exists(candidate)) continue;
            _taken.Add(candidate);
            _nextNumber[name] = number + 1;
            return candidate;
        }
    }

    private bool _listed;

    private void LoadNumbered(CancellationToken ct)
    {
        if (_listed) return;
        _listed = true;
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder, "* (*)*"))
            {
                ct.ThrowIfCancellationRequested();
                _taken.Add(Path.GetFileName(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new DestinationException("The destination folder can’t be read. " + e.Message); }
    }

    private bool Exists(string name)
    {
        var probe = FileSystemProbe.Probe(Path.Combine(folder, name));
        return probe.Status switch
        {
            Availability.Missing => false,
            Availability.Found or Availability.Folder => true,
            _ => throw new DestinationException(probe.Detail ?? "The destination can’t be reached."),
        };
    }

    private static string Shorten(string stem, int length)
    {
        if (stem.Length <= length) return stem;
        if (char.IsHighSurrogate(stem[length - 1])) length--;
        return stem[..length].TrimEnd(' ', '.');
    }
}
