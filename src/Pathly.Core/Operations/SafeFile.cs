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
        if (File.Exists(path) && NativeMethods.LinkStateOf(path) == LinkState.Link)
            path = NativeMethods.FinalPath(path) ?? throw new IOException("This is a link, and where it leads can’t be determined.");
        var temporary = TemporaryFile.Create(Path.GetDirectoryName(path)!, out var stream);
        try
        {
            await using (stream)
            {
                await write(stream, ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            temporary.PublishAs(path, overwrite: true);
        }
        finally { temporary.CleanUp(); }
    }
}
