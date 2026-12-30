using System.Text;
using Microsoft.Win32;
using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>What is known about the Recycle Bin that would receive an item.</summary>
/// <param name="Capacity">The limit Windows really applies, or null if it isn't recorded anywhere. Never an estimate.</param>
/// <param name="Unreadable">A setting exists but couldn't be read, so it could say anything.</param>
internal sealed record BinFacts(DriveType Drive, bool HasVolume, bool OffByPolicy, bool OffForVolume, long? Capacity, bool Unreadable = false);

/// <summary>
/// Decides whether an item can really go to the Recycle Bin. Windows permanently deletes items that can't, so
/// anything not established here is refused. This check is essential: Windows announces most permanent deletions, which
/// <see cref="ShellFileOperations"/> then vetoes, but it deletes a single file above the limit for good without announcing it.
/// </summary>
public static class RecycleBinPolicy
{
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\";
    private const string NoBin = "This drive has no Recycle Bin, so this was not deleted.";

    /// <returns>Null when recycling is available, otherwise the reason it isn't.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while a folder was being measured.</exception>
    public static string? WhyNotRecyclable(string path, CancellationToken ct = default) => WhyNotRecyclable(path, Gather, ct);

    /// <param name="gather">Replaced by tests, to try limits without needing files of that size.</param>
    internal static string? WhyNotRecyclable(string path, Func<string, BinFacts> gather, CancellationToken ct)
    {
        if (PathRelations.IsRoot(path) || IsMountPoint(path)) return "A whole drive or share can’t be deleted.";
        if (Decide(gather(path)) is { } reason) return reason;

        // A junction or subst drive in the path can lead to a volume with different rules, so judge where it really is.
        // The item itself is not resolved: deleting a link removes the link, not what it points to.
        if (NativeMethods.FinalPath(Path.GetDirectoryName(path)!) is not { } realFolder) return "This location can’t be inspected, so this was not deleted.";
        var real = Path.Combine(realFolder, Path.GetFileName(path));
        var facts = gather(real);
        return Decide(facts) ?? (Measure(path, facts.Capacity!.Value, ct) switch
        {
            false => null,
            true => "This is larger than the Recycle Bin allows, so it was not deleted.",
            null => "Some of its contents can’t be read, so it isn’t certain it would fit in the Recycle Bin. It was not deleted.",
        });
    }

    internal static string? Decide(BinFacts facts) => facts switch
    {
        { Drive: DriveType.Network } => "Network locations have no Recycle Bin, so this was not deleted.",
        { Drive: not DriveType.Fixed } or { HasVolume: false } => NoBin,
        { OffByPolicy: true } => "The Recycle Bin is turned off by policy, so this was not deleted.",
        { OffForVolume: true } or { Capacity: 0 } => "The Recycle Bin is turned off for this drive, so this was not deleted.",
        { Unreadable: true } => "The Recycle Bin settings of this drive can’t be read, so this was not deleted.",
        { Capacity: null } => "Windows hasn’t recorded a size limit for this drive’s Recycle Bin, so it isn’t certain this could be restored. It was not deleted.",
        _ => null,
    };

    private static BinFacts Gather(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return new BinFacts(DriveType.Network, false, false, false, null);
        var drive = FileSystemProbe.GetDriveType(path);
        var mount = new StringBuilder(1024);
        var volume = new StringBuilder(64);
        if (drive != DriveType.Fixed || !NativeMethods.GetVolumePathNameW(path, mount, mount.Capacity) ||
            !NativeMethods.GetVolumeNameForVolumeMountPointW(mount.ToString(), volume, volume.Capacity))
            return new BinFacts(drive, false, false, false, null);

        // External disks count as fixed. Windows gives them a Recycle Bin like any other, or this query fails.
        var root = mount.ToString();
        if (!HasBin(root, volume.ToString())) return new BinFacts(drive, false, false, false, null);

        long? size = null;
        try { size = new DriveInfo(root).TotalSize; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        var name = volume.ToString();
        return Interpret(drive, name[name.IndexOf('{')..].TrimEnd('\\'), size, (machine, key, value) =>
        {
            using var opened = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(key);
            return opened?.GetValue(value);
        });
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> BinSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows goes through the whole Recycle Bin to answer this, so a "yes" is reused for a few seconds. The settings are always read again.</summary>
    private static bool HasBin(string root, string volume)
    {
        if (BinSeen.TryGetValue(volume, out var seen) && Environment.TickCount64 - seen < 5000) return true;
        var info = new NativeMethods.BinInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.BinInfo>() };
        if (NativeMethods.SHQueryRecycleBinW(root, ref info) < 0) return false;
        BinSeen[volume] = Environment.TickCount64;
        return true;
    }

    /// <param name="read">Reads a registry value of this user or of the machine. Null if it doesn't exist.</param>
    internal static BinFacts Interpret(DriveType drive, string volume, long? driveSize, Func<bool, string, string, object?> read)
    {
        var unreadable = false;
        long? Number(bool machine, string key, string value)
        {
            try
            {
                switch (read(machine, key, value))
                {
                    case null: return null;
                    case int number: return unchecked((uint)number);
                    default: unreadable = true; return null; // of a type Windows doesn't use here, so what it does with it is unknown
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { unreadable = true; return null; }
        }
        const string policies = ExplorerKey + @"Policies\Explorer";
        var byPolicy = Number(false, policies, "NoRecycleFiles") > 0 | Number(true, policies, "NoRecycleFiles") > 0;
        var percent = Number(false, policies, "RecycleBinSize") ?? Number(true, policies, "RecycleBinSize");
        var key = $@"{ExplorerKey}Explorer\BitBucket\Volume\{volume}";
        var off = Number(false, key, "NukeOnDelete") > 0;
        var capacity = Number(false, key, "MaxCapacity") << 20;
        if (percent is { } p && capacity is { } c)
        {
            if (p <= 100 && driveSize is { } size) capacity = Math.Min(c, size / 100 * p); else unreadable = true;
        }
        return new BinFacts(drive, true, byPolicy, off, capacity, unreadable);
    }

    private static bool IsMountPoint(string path)
    {
        var volume = new StringBuilder(64);
        return NativeMethods.GetVolumeNameForVolumeMountPointW(path.TrimEnd('\\') + "\\", volume, volume.Capacity);
    }

    /// <returns>Whether the item exceeds the limit, or null if that can't be established.</returns>
    internal static bool? Measure(string path, long limit, CancellationToken ct)
    {
        try
        {
            var itself = NativeMethods.LinkStateOf(path);
            if (itself == LinkState.Unknown) return null;
            if (itself == LinkState.Link) return false; // only the link is recycled
            if (!File.GetAttributes(path).HasFlag(FileAttributes.Directory)) return new FileInfo(path).Length >= limit;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.None };
            long total = 0;
            var unknown = false;
            bool IsRealFolder(string folder)
            {
                var state = NativeMethods.LinkStateOf(folder);
                unknown |= state == LinkState.Unknown;
                return state == LinkState.NotLink;
            }
            // Links inside are counted as links: the enumerator is told not to descend into them.
            var files = new System.IO.Enumeration.FileSystemEnumerable<long>(path, (ref System.IO.Enumeration.FileSystemEntry e) => e.IsDirectory ? 0 : e.Length, options)
            {
                ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.Attributes.HasFlag(FileAttributes.ReparsePoint) || IsRealFolder(e.ToFullPath()),
            };
            foreach (var length in files)
            {
                ct.ThrowIfCancellationRequested();
                if (length >= limit - total) return true; // never adds up past the limit, so it can't overflow
                total += length;
            }
            return unknown ? null : false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
