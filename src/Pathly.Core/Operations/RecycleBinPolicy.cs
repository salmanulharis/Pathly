using System.Text;
using Microsoft.Win32;
using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>
/// Decides whether an item can really go to the Recycle Bin. Windows permanently deletes items that can't,
/// so this runs first; <see cref="ShellFileOperations"/> also vetoes such deletions while they run.
/// </summary>
public static class RecycleBinPolicy
{
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\";

    /// <returns>Null when recycling is available, otherwise the reason it isn't.</returns>
    public static string? WhyNotRecyclable(string path, CancellationToken ct = default)
    {
        if (PathRelations.IsRoot(path)) return "A whole drive or share can’t be deleted.";
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "Network locations have no Recycle Bin, so this was not deleted.";
        if (FileSystemProbe.GetDriveType(path) != DriveType.Fixed) return "This drive has no Recycle Bin, so this was not deleted.";

        var mount = new StringBuilder(1024);
        var volume = new StringBuilder(64);
        if (!NativeMethods.GetVolumePathNameW(path, mount, mount.Capacity) ||
            !NativeMethods.GetVolumeNameForVolumeMountPointW(mount.ToString(), volume, volume.Capacity))
            return "This drive has no Recycle Bin, so this was not deleted.";

        const string policies = ExplorerKey + @"Policies\Explorer";
        if (Read(Registry.CurrentUser, policies, "NoRecycleFiles") == 1 || Read(Registry.LocalMachine, policies, "NoRecycleFiles") == 1)
            return "The Recycle Bin is turned off by policy, so this was not deleted.";

        var name = volume.ToString();
        var key = $@"{ExplorerKey}Explorer\BitBucket\Volume\{name[name.IndexOf('{')..].TrimEnd('\\')}";
        if (Read(Registry.CurrentUser, key, "NukeOnDelete") == 1)
            return "The Recycle Bin is turned off for this drive, so this was not deleted.";
        if (Read(Registry.CurrentUser, key, "MaxCapacity") is { } megabytes && SizeExceeds(path, (long)megabytes << 20, ct))
            return "This is larger than the Recycle Bin allows, so it was not deleted.";
        return null;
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

    internal static bool SizeExceeds(string path, long limit, CancellationToken ct)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.Directory)) return new FileInfo(path).Length > limit;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            long total = 0;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if ((total += file.Length) > limit) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }
}
