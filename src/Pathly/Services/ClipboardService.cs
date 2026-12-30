using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Pathly.Services;

/// <summary>Explorer-compatible clipboard access: files travel as CF_HDROP plus "Preferred DropEffect".</summary>
/// <remarks>
/// Another program can hold the clipboard open, so everything is tried again for a moment without blocking the window.
/// When the clipboard is free, the first attempt succeeds and the returned task is already complete.
/// </remarks>
public static class ClipboardService
{
    private const uint HDrop = 15, UnicodeText = 13;
    private const int CopyEffect = 5, MoveEffect = 2; // copy | link, as Explorer writes
    private const int Attempts = 30, PauseMilliseconds = 20;
    private static readonly uint DropEffect = RegisterClipboardFormatW("Preferred DropEffect");
    private static HwndSource? _owner;
    private static int _turn;

    public enum WriteResult
    {
        Done,
        /// <summary>Another program kept the clipboard open. It still holds what it held.</summary>
        Busy,
        /// <summary>Something else was copied in the meantime, and was left alone.</summary>
        Changed,
        /// <summary>There wasn't enough memory to prepare the data. The clipboard still holds what it held.</summary>
        NotPrepared,
        /// <summary>Windows refused the data after the clipboard was emptied, so it is empty now.</summary>
        Lost,
    }

    public sealed record Files(IReadOnlyList<string> Paths, bool IsCut, uint Sequence);
    public sealed record Content(Files? Files, string? Text);

    // Replaced by tests to provoke failures that Windows practically never produces.
    internal static Func<nuint, IntPtr> Allocate { get; set; } = size => GlobalAlloc(2, size); // 2: movable, which the clipboard requires
    internal static Func<uint, IntPtr, IntPtr> Publish { get; set; } = SetClipboardData;

    // Emptying the clipboard makes the window that opened it the owner, and only an owner may put data on it. A
    // message-only window exists for exactly that, whichever app windows come and go.
    private static IntPtr Owner => (_owner ??= new HwndSource(new HwndSourceParameters("Pathly clipboard") { ParentWindow = -3, WindowStyle = 0 })).Handle;

    public static uint Sequence => GetClipboardSequenceNumber();
    public static bool HasFiles => IsClipboardFormatAvailable(HDrop);

    // ---------- Writing ----------

    public static Task<WriteResult> SetFilesAsync(IReadOnlyCollection<string> paths, bool cut) => WriteAsync(null, FileFormats(paths, cut), ++_turn);
    public static Task<WriteResult> SetTextAsync(string text) => WriteAsync(null, [(UnicodeText, Encoding.Unicode.GetBytes(text + "\0"))], ++_turn);

    /// <summary>
    /// After a cut-and-paste: leaves only what still has to be moved on the clipboard, or nothing. Does nothing if
    /// anything else was copied since. The check and the change happen while the clipboard is locked.
    /// </summary>
    public static Task<WriteResult> KeepOnlyCutAsync(Files files, IReadOnlyCollection<string> remaining) =>
        WriteAsync(files.Sequence, remaining.Count > 0 ? FileFormats(remaining, cut: true) : [], null);

    private static List<(uint, byte[])> FileFormats(IEnumerable<string> paths, bool cut)
    {
        // DROPFILES: offset of the list, an unused point and flag, then "wide characters". The list ends with an empty string.
        var list = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var data = new byte[20 + list.Length];
        BitConverter.TryWriteBytes(data, 20);
        BitConverter.TryWriteBytes(data.AsSpan(16), 1);
        list.CopyTo(data, 20);
        // The effect goes first: files must never be readable without it.
        return [(DropEffect, BitConverter.GetBytes(cut ? MoveEffect : CopyEffect)), (HDrop, data)];
    }

    /// <param name="turn">Of several writes waiting for the clipboard, only the latest goes ahead.</param>
    private static async Task<WriteResult> WriteAsync(uint? onlyIfSequence, List<(uint Format, byte[] Data)> formats, int? turn)
    {
        // Everything that can fail for lack of memory happens before the clipboard is touched.
        var prepared = new Queue<(uint Format, IntPtr Memory)>();
        try
        {
            foreach (var (format, data) in formats)
            {
                var memory = Allocate((nuint)data.Length);
                if (memory == IntPtr.Zero) return WriteResult.NotPrepared;
                prepared.Enqueue((format, memory));
                var target = GlobalLock(memory);
                if (target == IntPtr.Zero) return WriteResult.NotPrepared;
                Marshal.Copy(data, 0, target, data.Length);
                GlobalUnlock(memory);
            }
            for (var attempt = 1; !OpenClipboard(Owner); attempt++)
            {
                if (attempt == Attempts) return WriteResult.Busy;
                await Task.Delay(PauseMilliseconds);
                if (turn is not null && turn != _turn) return WriteResult.Changed;
            }
            // Nothing is awaited while the clipboard is open.
            try
            {
                if (onlyIfSequence is { } expected && GetClipboardSequenceNumber() != expected) return WriteResult.Changed;
                if (!EmptyClipboard()) return WriteResult.Busy;
                while (prepared.TryPeek(out var next))
                {
                    if (Publish(next.Format, next.Memory) == IntPtr.Zero)
                    {
                        EmptyClipboard(); // no half-written clipboard
                        return WriteResult.Lost;
                    }
                    prepared.Dequeue(); // Windows owns the memory now
                }
                return WriteResult.Done;
            }
            finally { CloseClipboard(); }
        }
        finally { foreach (var (_, memory) in prepared) GlobalFree(memory); }
    }

    // ---------- Reading ----------

    /// <returns>Files and text as one consistent snapshot, or null if another program kept the clipboard open.</returns>
    public static async Task<Content?> ReadAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            if (Read() is { } content) return content;
            if (attempt == Attempts) return null;
            await Task.Delay(PauseMilliseconds);
        }
    }

    private static Content? Read()
    {
        if (!OpenClipboard(Owner)) return null;
        try
        {
            Files? files = null;
            if (IsClipboardFormatAvailable(HDrop) && GetClipboardData(HDrop) is var drop && drop != IntPtr.Zero)
            {
                var paths = new List<string>();
                var count = DragQueryFileW(drop, uint.MaxValue, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var name = new StringBuilder((int)DragQueryFileW(drop, i, null, 0) + 1);
                    if (DragQueryFileW(drop, i, name, (uint)name.Capacity) > 0) paths.Add(name.ToString());
                }
                var effect = IsClipboardFormatAvailable(DropEffect) && Bytes(GetClipboardData(DropEffect)) is { Length: >= 4 } bytes ? BitConverter.ToInt32(bytes) : CopyEffect;
                if (paths.Count > 0) files = new Files(paths, (effect & MoveEffect) != 0 && (effect & 1) == 0, GetClipboardSequenceNumber());
            }
            var text = files is null && IsClipboardFormatAvailable(UnicodeText) && Bytes(GetClipboardData(UnicodeText)) is { } raw ? Encoding.Unicode.GetString(raw, 0, raw.Length & ~1) : null;
            return new Content(files, text is null ? null : text.IndexOf('\0') is var end and >= 0 ? text[..end] : text);
        }
        finally { CloseClipboard(); }
    }

    private static byte[]? Bytes(IntPtr memory)
    {
        if (memory == IntPtr.Zero || GlobalLock(memory) is var source && source == IntPtr.Zero) return null;
        try
        {
            var data = new byte[(int)GlobalSize(memory)];
            Marshal.Copy(source, data, 0, data.Length);
            return data;
        }
        finally { GlobalUnlock(memory); }
    }

    // ---------- Dragging out ----------

    /// <summary>Files for another program to copy. The preferred effect is "copy" and callers must offer nothing else.</summary>
    public static DataObject DragData(IReadOnlyCollection<string> paths)
    {
        var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        return data;
    }

    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32")] private static extern bool CloseClipboard();
    [DllImport("user32", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder? name, uint length);
    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32")] private static extern nuint GlobalSize(IntPtr memory);
    [DllImport("kernel32")] private static extern IntPtr GlobalFree(IntPtr memory);
}
