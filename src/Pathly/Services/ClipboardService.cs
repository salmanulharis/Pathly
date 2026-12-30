using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Pathly.Services;

/// <summary>Explorer-compatible clipboard access: files travel as CF_HDROP plus "Preferred DropEffect".</summary>
public static class ClipboardService
{
    private const uint HDrop = 15, UnicodeText = 13;
    private const int CopyEffect = 5, MoveEffect = 2; // copy | link, as Explorer writes
    private static readonly uint DropEffect = RegisterClipboardFormatW("Preferred DropEffect");

    public sealed record Files(IReadOnlyList<string> Paths, bool IsCut, uint Sequence);

    public static bool SetFiles(IReadOnlyCollection<string> paths, bool cut) => Write(null, () => PutFiles(paths, cut));
    public static bool SetText(string text) => Write(null, () => Put(UnicodeText, Encoding.Unicode.GetBytes(text + "\0")));

    /// <summary>
    /// After a cut-and-paste: leaves only what still has to be moved on the clipboard, or nothing. Does nothing if
    /// anything else was copied since. The check and the change happen while the clipboard is locked.
    /// </summary>
    public static bool KeepOnlyCut(Files files, IReadOnlyCollection<string> remaining) =>
        Write(files.Sequence, () => { if (remaining.Count > 0) PutFiles(remaining, cut: true); });

    public static bool HasFiles => IsClipboardFormatAvailable(HDrop);

    public static Files? GetFiles() => !HasFiles ? null : Read(() =>
    {
        // Sampled first: if the clipboard changes while reading, the later comparison simply fails safe.
        var sequence = GetClipboardSequenceNumber();
        if (!Clipboard.ContainsFileDropList()) return null;
        var paths = Clipboard.GetFileDropList().Cast<string>().ToList();
        var effect = Clipboard.GetData("Preferred DropEffect") is MemoryStream { Length: >= 4 } s ? s.ReadByte() : CopyEffect;
        return paths.Count == 0 ? null : new Files(paths, (effect & MoveEffect) != 0 && (effect & 1) == 0, sequence);
    });

    public static string? GetText() => Read(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);

    // Another program can hold the clipboard open. WPF already retries for a moment before throwing.
    private static T? Read<T>(Func<T?> action) where T : class
    {
        try { return action(); }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException) { return null; }
    }

    private static bool Write(uint? onlyIfSequence, Action put)
    {
        for (var attempt = 0; !OpenClipboard(IntPtr.Zero); attempt++)
        {
            if (attempt == 10) return false;
            Thread.Sleep(20);
        }
        try
        {
            if (onlyIfSequence is { } expected && GetClipboardSequenceNumber() != expected) return false;
            if (!EmptyClipboard()) return false;
            put();
            return true;
        }
        catch (Win32Exception) { return false; }
        finally { CloseClipboard(); }
    }

    private static void PutFiles(IEnumerable<string> paths, bool cut)
    {
        // DROPFILES: offset of the list, an unused point and flag, then "wide characters". The list ends with an empty string.
        var list = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var data = new byte[20 + list.Length];
        BitConverter.TryWriteBytes(data, 20);
        BitConverter.TryWriteBytes(data.AsSpan(16), 1);
        list.CopyTo(data, 20);
        Put(HDrop, data);
        Put(DropEffect, BitConverter.GetBytes(cut ? MoveEffect : CopyEffect));
    }

    private static void Put(uint format, byte[] data)
    {
        const uint moveable = 2;
        var memory = GlobalAlloc(moveable, (nuint)data.Length);
        if (memory == IntPtr.Zero) throw new Win32Exception();
        Marshal.Copy(data, 0, GlobalLock(memory), data.Length);
        GlobalUnlock(memory);
        if (SetClipboardData(format, memory) != IntPtr.Zero) return; // Windows owns the memory now
        var error = new Win32Exception();
        GlobalFree(memory);
        throw error;
    }

    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32")] private static extern bool CloseClipboard();
    [DllImport("user32", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32")] private static extern IntPtr GlobalFree(IntPtr memory);
}
