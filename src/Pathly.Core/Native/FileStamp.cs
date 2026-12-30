using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pathly.Core.Native;

/// <summary>What Windows uses to tell files apart, whatever they are called.</summary>
internal readonly record struct FileId(ulong Volume, ulong High, ulong Low);

/// <summary>Which item a path named when a decision about it was made. Its content may change since; what it is may not.</summary>
internal sealed record ItemIdentity(FileId Id, bool IsDirectory, LinkState Link, string Folder)
{
    /// <returns>Null if any of it can't be established.</returns>
    public static ItemIdentity? Of(string path) =>
        FileStamp.Of(path) is { } item && Path.GetDirectoryName(path) is { } parent && NativeMethods.FinalPath(parent) is { } folder
            ? new(item.Id, item.IsDirectory, item.Link, folder) : null;
}

/// <summary>
/// Identifies one version of one file. The change time is kept by the file system itself and moves on every write, so it
/// also reveals an edit that put the old size and modification date back. Reading it never opens the content.
/// </summary>
internal sealed record FileStamp(FileId Id, long Size, long Modified, long Changed, uint Kind, uint ReparseTag)
{
    private const uint KindBits = (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint);

    /// <summary>The item itself: a link is not followed.</summary>
    /// <returns>Null if it can't be opened or its file system gives files no identity.</returns>
    public static FileStamp? Of(string path)
    {
        using var handle = NativeMethods.OpenForIdentity(path, followLinks: false);
        if (Read(handle) is not { } id || !NativeMethods.GetFileInformationByHandle(handle, out var info) ||
            !NativeMethods.GetFileInformationByHandleEx(handle, 0, out NativeMethods.BasicInfo basic, Marshal.SizeOf<NativeMethods.BasicInfo>())) return null;
        var tag = basic.Attributes & (uint)FileAttributes.ReparsePoint;
        if (tag != 0 && NativeMethods.GetFileInformationByHandleEx(handle, 9, out NativeMethods.TagInfo t, Marshal.SizeOf<NativeMethods.TagInfo>())) tag = t.Tag;
        return new FileStamp(id, ((long)info.Data1.SizeLow << 32) | info.SizeLow, basic.Modified, basic.Changed, basic.Attributes & KindBits, tag);
    }

    public bool IsDirectory => (Kind & (uint)FileAttributes.Directory) != 0;
    public LinkState Link => NativeMethods.Classify(Kind, ReparseTag);

    /// <summary>What the path leads to, through any links.</summary>
    public static FileId? IdOf(string path)
    {
        using var handle = NativeMethods.OpenForIdentity(path);
        return Read(handle);
    }

    public static FileId? IdOf(SafeFileHandle handle) => Read(handle);

    private static FileId? Read(SafeFileHandle handle)
    {
        if (handle.IsInvalid) return null;
        FileId id = default;
        if (NativeMethods.GetFileInformationByHandleEx(handle, 18, out NativeMethods.IdInfo full, Marshal.SizeOf<NativeMethods.IdInfo>())) id = new(full.Volume, full.High, full.Low);
        else if (NativeMethods.GetFileInformationByHandle(handle, out var info)) id = new(info.VolumeSerial, 0, ((ulong)info.IndexHigh << 32) | info.IndexLow);
        return id is { High: 0, Low: 0 } ? null : id; // zero means "not supported here"
    }
}
