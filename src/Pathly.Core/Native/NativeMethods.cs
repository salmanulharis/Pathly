using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Pathly.Core.Native;

/// <summary>"Unknown" means it couldn't be inspected or is of a kind Pathly doesn't recognise. It is never treated as an ordinary folder.</summary>
internal enum LinkState { NotLink, Link, Unknown }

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

    [StructLayout(LayoutKind.Sequential)] internal struct BasicInfo { public long Created, Accessed, Modified, Changed; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] internal struct TagInfo { public uint Attributes, Tag; }
    [StructLayout(LayoutKind.Sequential)] internal struct IdInfo { public ulong Volume, Low, High; }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInfo info, int size);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out TagInfo info, int size);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out IdInfo info, int size);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct TypeInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    internal static extern nint SHGetFileInfoW(string path, uint attributes, ref TypeInfo info, int size, uint flags);

    [StructLayout(LayoutKind.Sequential)] internal struct BinInfo { public int Size; public long Bytes, Items; }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    internal static extern int SHQueryRecycleBinW(string root, ref BinInfo info);

    [DllImport("shell32")]
    internal static extern IntPtr ILFindLastID(IntPtr pidl);

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    internal static extern IShellItem SHCreateItemFromParsingName(
        string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid);

    private const uint BackupSemantics = 0x02000000, OpenLinkItself = 0x00200000; // the first is needed to open directories

    /// <summary>Opens for metadata only, which never downloads a cloud file.</summary>
    internal static SafeFileHandle OpenForIdentity(string path, bool followLinks = true) => CreateFileW(Extended(path), 0,
        FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics | (followLinks ? 0 : OpenLinkItself), IntPtr.Zero);

    /// <summary>Opens the item itself, never what a link leads to.</summary>
    internal static SafeFileHandle OpenItself(string path, uint access) => CreateFileW(Extended(path), access,
        FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics | OpenLinkItself, IntPtr.Zero);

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

    /// <summary>Whether a path is a junction, symbolic link or mounted volume. Cloud placeholders are real content, not links.</summary>
    internal static LinkState LinkStateOf(string path)
    {
        using var file = OpenForIdentity(path, followLinks: false);
        if (!file.IsInvalid && GetFileInformationByHandleEx(file, 9, out TagInfo info, Marshal.SizeOf<TagInfo>())) return Classify(info.Attributes, info.Tag);
        // Opening can be denied while the parent folder can still be listed.
        var handle = FindFirstFileW(Extended(path), out var found);
        if (handle == -1) return LinkState.Unknown;
        FindClose(handle);
        return Classify(found.Data.Attributes, found.Reserved0);
    }

    internal static LinkState Classify(uint attributes, uint tag)
    {
        const uint nameSurrogate = 0x20000000;
        if (!((FileAttributes)attributes).HasFlag(FileAttributes.ReparsePoint)) return LinkState.NotLink;
        if ((tag & nameSurrogate) != 0) return LinkState.Link;
        // Real content stored in a special way: cloud files, OneDrive, compression, deduplication, projected and archived files.
        var isContent = (tag & 0xFFFF0FFF) == 0x9000001A || tag is 0x80000021 or 0x80000017 or 0x80000013 or 0x9000001C or 0x8000001E or 0x80000018 or 0x90001018 or 0xC0000004 or 0x80000006 or 0x80000007 or 0x80000012;
        return isContent ? LinkState.NotLink : LinkState.Unknown;
    }

    /// <summary>Adds the \\?\ prefix only where it is needed, so ordinary paths keep ordinary semantics.</summary>
    internal static string Extended(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}
