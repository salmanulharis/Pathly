namespace Pathly.Core.Checking;

public enum FolderState { Exists, Missing, Unusable }

/// <summary>Checks and creates destination folders without ever holding up the window, even if a server doesn't answer.</summary>
public static class FolderProbe
{
    private static readonly BlockingIoRunner Threads = new(4);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    public static async Task<(FolderState State, string? Problem)> CheckAsync(string path, CancellationToken ct)
    {
        try
        {
            return await Threads.RunAsync(() => FileSystemProbe.Probe(path), Limit, ct).ConfigureAwait(false) switch
            {
                { Status: Availability.Folder } => (FolderState.Exists, null),
                { Status: Availability.Missing } => (FolderState.Missing, null),
                { Status: Availability.Found } => (FolderState.Unusable, "This is a file, not a folder."),
                var other => (FolderState.Unusable, other.Detail ?? "This folder can’t be used."),
            };
        }
        catch (TimeoutException) { return (FolderState.Unusable, "This location took too long to respond."); }
    }

    /// <returns>Null on success, otherwise the reason.</returns>
    public static async Task<string?> CreateAsync(string path, CancellationToken ct)
    {
        try { return await Threads.RunAsync<string?>(() => { Directory.CreateDirectory(path); return null; }, Limit, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return "This location took too long to respond."; }
        catch (UnauthorizedAccessException) { return "You don’t have permission to create a folder here."; }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return e.Message; }
    }
}
