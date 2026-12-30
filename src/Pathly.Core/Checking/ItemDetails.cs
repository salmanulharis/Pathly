using System.Runtime.InteropServices;
using Pathly.Core.Native;

namespace Pathly.Core.Checking;

/// <param name="TypeName">What Windows calls this type of file, such as "PNG File".</param>
/// <param name="LinkTarget">Where a junction or symbolic link leads.</param>
public sealed record FileDetails(string? TypeName, DateTime? Created, DateTime? Modified, string? LinkTarget, string? Attributes);

/// <summary>Reads the details that aren't needed for checking. Never opens the content, so cloud files stay in the cloud.</summary>
public static class ItemDetails
{
    private static readonly BlockingIoRunner Threads = new(2);

    /// <exception cref="TimeoutException">The location doesn't answer.</exception>
    public static Task<FileDetails> ReadAsync(string path, bool isFolder, CancellationToken ct) => Threads.RunAsync(() => Read(path, isFolder), TimeSpan.FromSeconds(8), ct);

    private static FileDetails Read(string path, bool isFolder)
    {
        FileSystemInfo info = isFolder ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists) return new FileDetails(TypeName(path, isFolder), null, null, null, null);
        var notes = new List<string>();
        if (info.Attributes.HasFlag(FileAttributes.ReadOnly) && !isFolder) notes.Add("Read-only");
        if (info.Attributes.HasFlag(FileAttributes.Hidden)) notes.Add("Hidden");
        if (info.Attributes.HasFlag(FileAttributes.System)) notes.Add("System");
        return new FileDetails(TypeName(path, isFolder), info.CreationTime, info.LastWriteTime,
            info.Attributes.HasFlag(FileAttributes.ReparsePoint) ? info.LinkTarget : null, notes.Count == 0 ? null : string.Join(", ", notes));
    }

    private static string? TypeName(string path, bool isFolder)
    {
        const uint typeName = 0x400, byNameOnly = 0x10, directory = 0x10, normal = 0x80;
        var info = new NativeMethods.TypeInfo();
        return NativeMethods.SHGetFileInfoW(isFolder ? "folder" : "file" + Path.GetExtension(path), isFolder ? directory : normal, ref info, Marshal.SizeOf<NativeMethods.TypeInfo>(), typeName | byNameOnly) != 0 && info.TypeName.Length > 0 ? info.TypeName : null;
    }
}
