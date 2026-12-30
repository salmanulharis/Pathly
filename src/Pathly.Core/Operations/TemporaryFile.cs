using System.Runtime.InteropServices;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>
/// A file Pathly created to write into before the result gets its real name. Only that exact file is ever moved or
/// deleted: if something else has taken its place, or its folder was swapped for another, that is left alone.
/// </summary>
internal sealed class TemporaryFile
{
    private readonly FileId? _id;
    private bool _published;

    public string Path { get; }

    private TemporaryFile(string path, FileId? id) => (Path, _id) = (path, id);

    public static TemporaryFile Create(string folder, out FileStream stream)
    {
        var path = System.IO.Path.Combine(folder, $".{Guid.NewGuid():N}.pathly-partial");
        stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        return new TemporaryFile(path, FileStamp.IdOf(stream.SafeFileHandle));
    }

    /// <summary>False only if it is known to be something else. A few file systems give files no identity.</summary>
    private bool MayBeOurs => _id is null || FileStamp.Of(Path)?.Id == _id;

    public void EnsureInPlace()
    {
        if (!MayBeOurs) throw new DestinationException("The unfinished file was moved or replaced by another program.");
    }

    public void PublishAs(string target, bool overwrite)
    {
        EnsureInPlace();
        File.Move(Path, target, overwrite);
        _published = true;
    }

    /// <summary>Removes the file unless it was published. Checked and deleted through one handle, so nothing can be swapped in between.</summary>
    /// <returns>False if it had to be left behind.</returns>
    public bool CleanUp()
    {
        if (_published) return true;
        const uint delete = 0x00010000, readAttributes = 0x80;
        using var handle = NativeMethods.OpenItself(Path, delete | readAttributes);
        if (handle.IsInvalid) return Marshal.GetLastPInvokeError() is 2 or 3;
        if (_id is null) return false; // it can't be proved that this is still the same file
        if (FileStamp.IdOf(handle) != _id) return true;
        var yes = 1;
        return NativeMethods.SetFileInformationByHandle(handle, 4, ref yes, sizeof(int));
    }
}
