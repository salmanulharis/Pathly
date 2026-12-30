using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;

namespace Pathly.Services;

/// <summary>Explorer-compatible clipboard access: files travel as CF_HDROP plus "Preferred DropEffect".</summary>
public static class ClipboardService
{
    private const string DropEffect = "Preferred DropEffect";
    private const int CopyEffect = 5, MoveEffect = 2; // copy | link, as Explorer writes

    public sealed record Files(IReadOnlyList<string> Paths, bool IsCut, uint Sequence);

    public static bool SetFiles(IEnumerable<string> paths, bool cut) => Try(() =>
    {
        var list = new StringCollection();
        list.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(list);
        data.SetData(DropEffect, new MemoryStream(BitConverter.GetBytes(cut ? MoveEffect : CopyEffect)));
        Clipboard.SetDataObject(data, copy: true);
        return true;
    });

    public static bool SetText(string text) => Try(() => { Clipboard.SetDataObject(text, copy: true); return true; });

    public static Files? GetFiles() => Try(() =>
    {
        if (!Clipboard.ContainsFileDropList()) return null;
        var paths = Clipboard.GetFileDropList().Cast<string>().ToList();
        var effect = Clipboard.GetData(DropEffect) is MemoryStream { Length: >= 4 } s ? s.ReadByte() : CopyEffect;
        return paths.Count == 0 ? null : new Files(paths, (effect & MoveEffect) != 0 && (effect & 1) == 0, GetClipboardSequenceNumber());
    });

    public static string? GetText() => Try(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);

    /// <summary>After a completed cut-and-paste, as Explorer does, unless something else was copied meanwhile.</summary>
    public static void ClearIfUnchanged(Files files)
    {
        if (GetClipboardSequenceNumber() == files.Sequence) Try(() => { Clipboard.Clear(); return true; });
    }

    // Another program can hold the clipboard open. WPF already retries for a moment before throwing.
    private static T? Try<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException) { return default; }
    }

    [DllImport("user32")]
    private static extern uint GetClipboardSequenceNumber();
}
