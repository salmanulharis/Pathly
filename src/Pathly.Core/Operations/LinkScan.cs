using System.IO.Enumeration;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>What a folder holds that can't simply be copied. A cancelled scan has no result at all: it throws.</summary>
/// <param name="Complete">False if anything couldn't be read. Links may be hiding there, so this is never the same as "no links".</param>
/// <param name="Folders">Junctions, mounted volumes and symbolic links to folders. Windows copies each as an empty folder.</param>
/// <param name="Files">Symbolic links to files. Windows copies the content they lead to.</param>
/// <param name="Unrecognised">Special items of a kind Pathly doesn't know.</param>
internal sealed record LinkScan(bool Complete, int Folders, int Files, int Unrecognised)
{
    public static readonly LinkScan Nothing = new(true, 0, 0, 0);

    /// <exception cref="OperationCanceledException"/>
    public static LinkScan Of(string folder, CancellationToken ct)
    {
        try
        {
            using var scanner = new Scanner(NativeMethods.Extended(folder), ct);
            while (scanner.MoveNext()) { }
            return new LinkScan(!scanner.MissedSomething, scanner.Folders, scanner.Files, scanner.Unrecognised);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Nothing with { Complete = false }; }
    }

    private sealed class Scanner(string folder, CancellationToken ct) : FileSystemEnumerator<bool>(folder,
        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.None })
    {
        public int Folders, Files, Unrecognised;
        public bool MissedSomething;

        protected override bool ContinueOnError(int error) => MissedSomething = true;

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry e) =>
            !e.Attributes.HasFlag(FileAttributes.ReparsePoint) || NativeMethods.LinkStateOf(e.ToFullPath()) == LinkState.NotLink;

        protected override bool ShouldIncludeEntry(ref FileSystemEntry e)
        {
            ct.ThrowIfCancellationRequested();
            if (!e.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            switch (NativeMethods.LinkStateOf(e.ToFullPath()))
            {
                case LinkState.Link: if (e.IsDirectory) Folders++; else Files++; break;
                case LinkState.Unknown: Unrecognised++; break;
            }
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry e) => true;
    }
}
