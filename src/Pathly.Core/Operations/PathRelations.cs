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
        return Identity(a) is { } x && Identity(b) is { } y && x == y;
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        if (AreEqual(path, folder) || IsInside(path, folder)) return true;
        if (Identity(folder) is not { } target) return false;
        for (var p = path; p is not null; p = Path.GetDirectoryName(p))
            if (Identity(p) == target) return true;
        return false;
    }

    private static (uint, uint, uint)? Identity(string path)
    {
        const uint backupSemantics = 0x02000000; // needed to open directories
        using var handle = NativeMethods.CreateFileW(NativeMethods.Extended(path), 0,
            FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
        return !handle.IsInvalid && NativeMethods.GetFileInformationByHandle(handle, out var info)
            ? (info.VolumeSerial, info.IndexHigh, info.IndexLow) : null;
    }

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);
}
