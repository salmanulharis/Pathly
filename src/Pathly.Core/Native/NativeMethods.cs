using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Pathly.Core.Native;

internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileAttributeData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, LastAccess, LastWrite;
        public uint SizeHigh, SizeLow;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct FindData
    {
        public FileAttributeData Data;
        public uint Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleInfo
    {
        public FileAttributeData Data1; // attributes + times; the size fields overlay the volume serial and size-high
        public uint SizeLow, Links, IndexHigh, IndexLow;
        public readonly uint VolumeSerial => Data1.SizeHigh;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileAttributesExW(string name, int level, out FileAttributeData data);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr FindFirstFileW(string name, out FindData data);

    [DllImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindClose(IntPtr handle);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    internal static extern DriveType GetDriveTypeW(string root);

    [DllImport("kernel32")]
    internal static extern uint SetErrorMode(uint mode);

    [DllImport("mpr", CharSet = CharSet.Unicode)]
    internal static extern int WNetGetConnectionW(string localName, StringBuilder remoteName, ref int length);

    [DllImport("kernel32")]
    internal static extern uint GetCurrentThreadId();

    [DllImport("kernel32", SetLastError = true)]
    internal static extern SafeWaitHandle OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CancelSynchronousIo(SafeWaitHandle thread);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(
        string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleInfo info);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, int length);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int length);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    internal static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32")]
    internal static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, [In] IntPtr[]? items, uint flags);

    [DllImport("shell32")]
    internal static extern IntPtr ILFindLastID(IntPtr pidl);

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    internal static extern IShellItem SHCreateItemFromParsingName(
        string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid);

    private const uint BackupSemantics = 0x02000000; // needed to open directories

    internal static SafeFileHandle OpenForIdentity(string path) => CreateFileW(Extended(path), 0,
        FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero);

    /// <summary>Where a path really leads once junctions, links and subst drives are resolved; null if it can't be opened.</summary>
    internal static string? FinalPath(string path)
    {
        using var handle = OpenForIdentity(path);
        if (handle.IsInvalid) return null;
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length > buffer.Capacity) length = GetFinalPathNameByHandleW(handle, buffer = new StringBuilder((int)length + 1), length + 1, 0);
        if (length == 0) return null;
        var final = buffer.ToString();
        return final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + final[8..] : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
    }

    /// <summary>True for junctions, symbolic links and mounted volumes, but not for cloud placeholders, which are real content.</summary>
    internal static bool IsLink(string path)
    {
        const uint nameSurrogate = 0x20000000;
        var handle = FindFirstFileW(Extended(path), out var found);
        if (handle == -1) return false;
        FindClose(handle);
        return ((FileAttributes)found.Data.Attributes).HasFlag(FileAttributes.ReparsePoint) && (found.Reserved0 & nameSurrogate) != 0;
    }

    /// <summary>Adds the \\?\ prefix only where it is needed, so ordinary paths keep ordinary semantics.</summary>
    internal static string Extended(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}
