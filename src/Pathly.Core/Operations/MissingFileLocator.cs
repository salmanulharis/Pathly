using System.IO.Enumeration;
using Pathly.Core.Checking;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

public sealed record LocateMatch(string Name, string Path, long Size, DateTime Modified);
public readonly record struct LocateProgress(int Folders, int Unreadable, string Current);

/// <param name="Unreadable">Folders that couldn't be opened or recognised, so the search may have missed something in them.</param>
/// <param name="Links">Links to other folders. They can lead outside the chosen folder or back into it, so they aren't followed.</param>
/// <param name="Totals">How many files really have each name, for names with more matches than were reported.</param>
public sealed record LocateSummary(int Folders, int Unreadable, int Links, IReadOnlyDictionary<string, int> Totals);

/// <summary>Looks for files by exact name. One pass over each chosen location covers every name; nothing is changed.</summary>
public static class MissingFileLocator
{
    public const int MaxMatchesPerName = 100, MaxMatches = 10_000;

    // A cancelled search of a location that no longer answers keeps its thread until Windows gives up on the call.
    // It also keeps its slot, so repeated attempts can't pile up threads.
    private static readonly BlockingIoRunner Threads = new(2);

    /// <param name="onMatch">Called from the search thread as each match is found, and never after the search was cancelled.</param>
    /// <exception cref="TimeoutException">Earlier searches are still waiting for a location that doesn't answer.</exception>
    public static Task<LocateSummary> SearchAsync(IEnumerable<string> names, IEnumerable<string> roots, Action<LocateMatch> onMatch,
        Action<LocateProgress>? onProgress, CancellationToken ct, int maxPerName = MaxMatchesPerName) =>
        Threads.RunAsync(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            return Search(names, roots, onMatch, onProgress, maxPerName, ct);
        }, Timeout.InfiniteTimeSpan, ct, slotTimeout: TimeSpan.FromSeconds(2));

    private static LocateSummary Search(IEnumerable<string> names, IEnumerable<string> roots, Action<LocateMatch> onMatch, Action<LocateProgress>? onProgress, int maxPerName, CancellationToken ct)
    {
        var counts = names.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(n => n, _ => 0, StringComparer.OrdinalIgnoreCase);
        var omitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lookup = counts.GetAlternateLookup<ReadOnlySpan<char>>();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false, RecurseSubdirectories = false };
        int folders = 0, unreadable = 0, links = 0, reported = 0;
        // A folder inside another chosen folder is already covered by it.
        var pending = new Stack<string>(PathRelations.RemoveNested(roots).Top.AsEnumerable().Reverse());

        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            folders++;
            if (folders % 50 == 1) onProgress?.Invoke(new LocateProgress(folders, unreadable, folder));
            try
            {
                var entries = new FileSystemEnumerable<(string Path, bool IsFolder, bool IsSpecial, long Size, DateTime Modified)>(NativeMethods.Extended(folder),
                    (ref FileSystemEntry e) => (System.IO.Path.Join(folder, e.FileName), e.IsDirectory, e.Attributes.HasFlag(FileAttributes.ReparsePoint), e.Length, e.LastWriteTimeUtc.LocalDateTime), options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory || lookup.ContainsKey(e.FileName),
                };
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.IsFolder)
                    {
                        switch (entry.IsSpecial ? NativeMethods.LinkStateOf(entry.Path) : LinkState.NotLink)
                        {
                            case LinkState.NotLink: pending.Push(entry.Path); break;
                            case LinkState.Link: links++; break;
                            default: unreadable++; break;
                        }
                        continue;
                    }
                    var name = System.IO.Path.GetFileName(entry.Path);
                    if (++counts[name] > maxPerName || reported >= MaxMatches) { omitted.Add(name); continue; }
                    reported++;
                    onMatch(new LocateMatch(name, entry.Path, entry.Size, entry.Modified));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable++; }
        }
        onProgress?.Invoke(new LocateProgress(folders, unreadable, ""));
        return new LocateSummary(folders, unreadable, links, omitted.ToDictionary(n => n, n => counts[n], StringComparer.OrdinalIgnoreCase));
    }
}
