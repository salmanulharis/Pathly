using Pathly.Core.Native;

namespace Pathly.Core.Operations;

public static class PathRelations
{
    public static bool AreEqual(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);

    public static bool IsInside(string path, string folder)
    {
        var parent = Trim(folder);
        if (!parent.EndsWith('\\')) parent += "\\";
        return Trim(path).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRoot(string path) => AreEqual(Path.GetPathRoot(path) ?? "", path);

    /// <summary>Splits a selection into items to act on and items already contained in a selected folder.</summary>
    public static (List<string> Top, List<string> Covered) RemoveNested(IEnumerable<string> paths)
    {
        var all = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var set = new HashSet<string>(all.Select(Trim), StringComparer.OrdinalIgnoreCase);
        List<string> top = [], covered = [];
        foreach (var path in all)
        {
            var parent = Path.GetDirectoryName(Trim(path));
            while (parent is not null && !set.Contains(Trim(parent))) parent = Path.GetDirectoryName(parent);
            (parent is null ? top : covered).Add(path);
        }
        return (top, covered);
    }

    /// <summary>True when two paths reach the same file or folder, even through links, subst drives or short names.</summary>
    public static bool AreSameItem(string a, string b)
    {
        if (AreEqual(a, b)) return true;
        return FileStamp.IdOf(a) is { } x && FileStamp.IdOf(b) is { } y && x == y;
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        if (AreEqual(path, folder) || IsInside(path, folder)) return true;
        if (FileStamp.IdOf(folder) is not { } target) return false;
        for (var p = path; p is not null; p = Path.GetDirectoryName(p))
            if (FileStamp.IdOf(p) == target) return true;
        return false;
    }

    /// <summary>Whether Windows can move between two folders by renaming.</summary>
    /// <returns>False also when it can't be established.</returns>
    public static bool AreOnSameVolume(string a, string b) =>
        FileStamp.IdOf(a)?.Volume is { } x && FileStamp.IdOf(b)?.Volume == x &&
        // A share reports the volume behind it, but Windows still copies between a share and that same volume's drive letter.
        NativeMethods.FinalPath(a) is { } p && NativeMethods.FinalPath(b) is { } q && string.Equals(Path.GetPathRoot(p), Path.GetPathRoot(q), StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);
}
