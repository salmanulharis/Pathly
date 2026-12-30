using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Pathly.Core.Native;

namespace Pathly.Core.Checking;

/// <summary>
/// A single blocking metadata query. Uses the Win32 call directly because File.Exists and friends collapse
/// "missing", "access denied", "drive not ready" and "server unreachable" into one answer.
/// </summary>
public static class FileSystemProbe
{
    private const int InvalidHandle = -1;

    // Stops Windows showing "insert a disk" style dialogs for empty drives.
    static FileSystemProbe() => _ = NativeMethods.SetErrorMode(0x0001 | 0x8000);

    public static CheckResult Probe(string path)
    {
        var name = NativeMethods.Extended(path);
        if (NativeMethods.GetFileAttributesExW(name, 0, out var data)) return Describe(path, data);

        var error = Marshal.GetLastPInvokeError();
        if (error == 32) // In exclusive use (for example pagefile.sys): it exists, so read it from the directory listing.
        {
            var handle = NativeMethods.FindFirstFileW(name, out var found);
            if (handle != InvalidHandle)
            {
                NativeMethods.FindClose(handle);
                return Describe(path, found.Data);
            }
        }
        return FromError(path, error);
    }

    private static CheckResult Describe(string path, in NativeMethods.FileAttributeData data)
    {
        var attributes = (FileAttributes)data.Attributes;
        var ticks = ((long)data.LastWrite.dwHighDateTime << 32) | (uint)data.LastWrite.dwLowDateTime;
        DateTime? modified = ticks > 0 ? DateTime.FromFileTime(ticks) : null;
        const FileAttributes recallOnOpen = (FileAttributes)0x40000, recallOnRead = (FileAttributes)0x400000;
        var isOnlineOnly = !attributes.HasFlag(FileAttributes.Directory) && (attributes & (FileAttributes.Offline | recallOnOpen | recallOnRead)) != 0;
        var detail = isOnlineOnly ? "Stored online. Windows downloads it when it is opened." : attributes.HasFlag(FileAttributes.ReparsePoint) ? LinkProblem(path, attributes) : null;
        var isSpecial = attributes.HasFlag(FileAttributes.ReparsePoint);
        return attributes.HasFlag(FileAttributes.Directory)
            ? new CheckResult(Availability.Folder, detail, null, modified, IsSpecial: isSpecial)
            : new CheckResult(Availability.Found, detail, ((long)data.SizeHigh << 32) | data.SizeLow, modified, IsOnlineOnly: isOnlineOnly, IsSpecial: isSpecial);
    }

    private static string? LinkProblem(string path, FileAttributes attributes)
    {
        try
        {
            FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
            // Never follow a link onto the network from here: this may be the fast local lane.
            return info.LinkTarget is { } target && !target.StartsWith(@"\\", StringComparison.Ordinal) &&
                info.ResolveLinkTarget(true) is not { Exists: true } ? "The link exists, but its target is missing." : null;
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) == 1921) { return "The link leads back to itself."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "This is a link, but where it leads couldn’t be checked."; }
    }

    internal static CheckResult FromError(string path, int error)
    {
        switch (error)
        {
            case 2: // file not found
            case 3: // path not found
            case 267: // a parent is a file, not a directory
                return RootProblem(path) ?? new CheckResult(Availability.Missing, "Nothing exists at this path.");
            case 5:
            case 65:
                return new CheckResult(Availability.AccessDenied, "You don’t have permission to see this location.");
            case 15 or 19 or 20 or 21 or 1112 or 1167 or 433:
                return RootProblem(path) ?? new CheckResult(Availability.DriveUnavailable, "The drive isn’t ready or has no media.");
            case 51 or 53 or 54 or 55 or 59 or 64 or 67 or 1201 or 1203 or 1222 or 1225 or 1231 or 1232 or 1236:
                return new CheckResult(Availability.NetworkUnavailable,
                    error == 67 ? "The server has no share with this name." : "The server or share can’t be reached.");
            case 86 or 1219 or 1244 or 1326 or 1327 or 1328 or 1330 or 1331 or 1907 or 1909:
                return new CheckResult(Availability.AuthenticationRequired, "Sign in to this network location, then check again.");
            case 121 or 258 or 995 or 1460:
                return new CheckResult(Availability.TimedOut, "The location took too long to respond.");
            case 123 or 161 or 206:
                return new CheckResult(Availability.InvalidPath, "Windows doesn’t accept this path.");
            default:
                return new CheckResult(Availability.Error, new Win32Exception(error).Message);
        }
    }

    /// <summary>Explains a "not found" caused by the drive letter itself rather than the file.</summary>
    private static CheckResult? RootProblem(string path)
    {
        if (path.Length < 2 || path[1] != ':') return null;
        var type = GetDriveType(path);
        if (type is not (DriveType.NoRootDirectory or DriveType.Unknown)) return null;
        var length = 1024;
        var connection = NativeMethods.WNetGetConnectionW(path[..2], new StringBuilder(length), ref length);
        return connection is 0 or 1201
            ? new CheckResult(Availability.NetworkUnavailable, "This mapped network drive is disconnected.")
            : new CheckResult(Availability.DriveUnavailable, $"There is no drive {char.ToUpperInvariant(path[0])}: connected.");
    }

    public static DriveType GetDriveType(string path) => NativeMethods.GetDriveTypeW(path[..2] + "\\");
}
