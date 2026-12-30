using System.Text;
using Microsoft.Win32;
using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>What is known about the Recycle Bin that would receive an item.</summary>
internal sealed record BinFacts(DriveType Drive, bool HasVolume, bool OffByPolicy, bool OffForVolume, long? Capacity);

/// <summary>
/// Decides whether an item can really go to the Recycle Bin. Windows permanently deletes items that can't, so
/// anything not established here is refused; <see cref="ShellFileOperations"/> also vetoes such deletions as they run.
/// </summary>
public static class RecycleBinPolicy
{
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\";
    private const string NoBin = "This drive has no Recycle Bin, so this was not deleted.";

    /// <returns>Null when recycling is available, otherwise the reason it isn't.</returns>
    public static string? WhyNotRecyclable(string path, CancellationToken ct = default)
    {
        if (PathRelations.IsRoot(path) || IsMountPoint(path)) return "A whole drive or share can’t be deleted.";
        if (Decide(Gather(path)) is { } reason) return reason;

        // A junction or subst drive in the path can lead to a volume with different rules, so judge where it really is.
        // The item itself is not resolved: deleting a link removes the link, not what it points to.
        if (NativeMethods.FinalPath(Path.GetDirectoryName(path)!) is not { } realFolder) return "This location can’t be inspected, so this was not deleted.";
        var real = Path.Combine(realFolder, Path.GetFileName(path));
        var facts = Gather(real);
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
        { Capacity: null } => "The size of this drive’s Recycle Bin is unknown, so this was not deleted.",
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

        const string policies = ExplorerKey + @"Policies\Explorer";
        var byPolicy = Read(Registry.CurrentUser, policies, "NoRecycleFiles") == 1 || Read(Registry.LocalMachine, policies, "NoRecycleFiles") == 1;
        var name = volume.ToString();
        var key = $@"{ExplorerKey}Explorer\BitBucket\Volume\{name[name.IndexOf('{')..].TrimEnd('\\')}";
        var megabytes = Read(Registry.CurrentUser, key, "MaxCapacity");
        return new BinFacts(drive, true, byPolicy, Read(Registry.CurrentUser, key, "NukeOnDelete") == 1,
            megabytes is { } mb ? (long)mb << 20 : DefaultCapacity(mount.ToString()));
    }

    /// <summary>Windows' own default until the user changes it: 10% of the first 40 GB and 5% of the rest. Used at half, to stay on the safe side.</summary>
    private static long? DefaultCapacity(string mount)
    {
        try
        {
            const long first = 40L << 30;
            var size = new DriveInfo(mount).TotalSize;
            return (Math.Min(size, first) / 10 + Math.Max(0, size - first) / 20) / 2;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static bool IsMountPoint(string path)
    {
        var volume = new StringBuilder(64);
        return NativeMethods.GetVolumeNameForVolumeMountPointW(path.TrimEnd('\\') + "\\", volume, volume.Capacity);
    }

    private static uint? Read(RegistryKey hive, string path, string value)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(value) is int number ? unchecked((uint)number) : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <returns>Whether the item exceeds the limit, or null if that can't be established.</returns>
    internal static bool? Measure(string path, long limit, CancellationToken ct)
    {
        try
        {
            if (NativeMethods.IsLink(path)) return false; // only the link is recycled
            if (!File.GetAttributes(path).HasFlag(FileAttributes.Directory)) return new FileInfo(path).Length > limit;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.None };
            long total = 0;
            // Links inside are counted as links: the enumerator is told not to descend into them.
            var files = new System.IO.Enumeration.FileSystemEnumerable<long>(path, (ref System.IO.Enumeration.FileSystemEntry e) => e.IsDirectory ? 0 : e.Length, options)
            {
                ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.Attributes.HasFlag(FileAttributes.ReparsePoint) || !NativeMethods.IsLink(e.ToFullPath()),
            };
            foreach (var length in files)
            {
                ct.ThrowIfCancellationRequested();
                if ((total += length) > limit) return true;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
