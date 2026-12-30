using System.IO.Enumeration;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

public sealed record LocateMatch(string Name, string Path, long Size, DateTime Modified);
public readonly record struct LocateProgress(int Folders, int Unreadable, string Current);

/// <param name="Unreadable">Folders that couldn't be opened, so the search may have missed something in them.</param>
/// <param name="Capped">Names with more matches than were reported.</param>
public sealed record LocateSummary(int Folders, int Unreadable, int Capped);

/// <summary>Looks for files by exact name. One pass over each chosen location covers every name; nothing is changed.</summary>
public static class MissingFileLocator
{
    public const int MaxMatchesPerName = 100;

    /// <param name="onMatch">Called from the search thread as each match is found.</param>
    public static Task<LocateSummary> SearchAsync(IEnumerable<string> names, IEnumerable<string> roots, Action<LocateMatch> onMatch,
        Action<LocateProgress>? onProgress, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<LocateSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A dedicated thread, because a hung network folder would otherwise hold a pool thread.
        new Thread(() =>
        {
            try { completion.TrySetResult(Search(names, roots, onMatch, onProgress, ct)); }
            catch (OperationCanceledException) { completion.TrySetCanceled(ct); }
            catch (Exception e) { completion.TrySetException(e); }
        }) { IsBackground = true, Name = "Pathly search", Priority = ThreadPriority.BelowNormal }.Start();
        return completion.Task.WaitAsync(ct);
    }

    private static LocateSummary Search(IEnumerable<string> names, IEnumerable<string> roots, Action<LocateMatch> onMatch, Action<LocateProgress>? onProgress, CancellationToken ct)
    {
        var counts = names.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(n => n, _ => 0, StringComparer.OrdinalIgnoreCase);
        var lookup = counts.GetAlternateLookup<ReadOnlySpan<char>>();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false, RecurseSubdirectories = false };
        int folders = 0, unreadable = 0, capped = 0;
        // A folder inside another chosen folder is already covered by it.
        var pending = new Stack<string>(PathRelations.RemoveNested(roots).Top.AsEnumerable().Reverse());

        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            folders++;
            if (folders % 50 == 1) onProgress?.Invoke(new LocateProgress(folders, unreadable, folder));
            try
            {
                var entries = new FileSystemEnumerable<(string Path, bool IsFolder, bool IsLink, long Size, DateTime Modified)>(NativeMethods.Extended(folder),
                    (ref FileSystemEntry e) => (System.IO.Path.Join(folder, e.FileName), e.IsDirectory, e.Attributes.HasFlag(FileAttributes.ReparsePoint), e.Length, e.LastWriteTimeUtc.LocalDateTime), options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory || lookup.ContainsKey(e.FileName),
                };
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.IsFolder)
                    {
                        // Links can point back up the tree, or to places the user didn't choose.
                        if (!entry.IsLink || !NativeMethods.IsLink(entry.Path)) pending.Push(entry.Path);
                        continue;
                    }
                    var name = System.IO.Path.GetFileName(entry.Path);
                    var count = ++counts[name];
                    if (count <= MaxMatchesPerName) onMatch(new LocateMatch(name, entry.Path, entry.Size, entry.Modified));
                    else if (count == MaxMatchesPerName + 1) capped++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable++; }
        }
        onProgress?.Invoke(new LocateProgress(folders, unreadable, ""));
        return new LocateSummary(folders, unreadable, capped);
    }
}
