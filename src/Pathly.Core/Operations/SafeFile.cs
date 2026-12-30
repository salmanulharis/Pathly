using System.Text;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>Writes a complete file under a temporary name first, so a failure never damages the file that was there.</summary>
public static class SafeFile
{
    public static Task WriteTextAsync(string path, string content, Encoding encoding, CancellationToken ct = default) => WriteAsync(path, async (stream, token) =>
    {
        await stream.WriteAsync(encoding.GetPreamble(), token).ConfigureAwait(false);
        await stream.WriteAsync(encoding.GetBytes(content), token).ConfigureAwait(false);
    }, ct);

    /// <exception cref="IOException">Nothing was changed.</exception>
    public static async Task WriteAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        // Saving to a link means saving to the file it leads to, not replacing the link.
        if (File.Exists(path) && NativeMethods.LinkStateOf(path) == LinkState.Link) path = NativeMethods.FinalPath(path) ?? path;
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.pathly-partial");
        var isOurs = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                isOurs = true;
                await write(stream, ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            isOurs = false;
        }
        finally
        {
            try { if (isOurs) File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
