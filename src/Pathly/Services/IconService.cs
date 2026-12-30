using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pathly.Services;

/// <summary>Loads Shell icons lazily on one background thread, cached by file type.</summary>
public static class IconService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(string Key, string Path, Action<ImageSource?> Ready)> Queue = [];
    private static bool _started;
    public static bool LargeIcons { get; set; }

    /// <param name="ownIcon">True to read the file itself (executables and icons), which is only done on fixed local drives.</param>
    public static ImageSource? Get(string path, bool isFolder, bool ownIcon, Action<ImageSource?> ready)
    {
        var key = isFolder ? "\\" : ownIcon ? path : Path.GetExtension(path) is { Length: > 0 } e ? e : ".";
        if (Cache.TryGetValue(key, out var icon)) return icon;
        if (!_started)
        {
            _started = true;
            var thread = new Thread(Work) { IsBackground = true, Name = "Pathly icons", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        Queue.Add((key, ownIcon ? path : isFolder ? "folder" : "file" + key, ready));
        return null;
    }

    private static void Work()
    {
        foreach (var (key, path, ready) in Queue.GetConsumingEnumerable())
        {
            if (Cache.Count > 1000) Cache.Clear();
            ready(Cache.GetOrAdd(key, k => Load(path, k == "\\", k == path)));
        }
    }

    private static ImageSource? Load(string path, bool folder, bool readFile)
    {
        const uint icon = 0x100, small = 0x1, useAttributes = 0x10, directory = 0x10, normal = 0x80;
        var info = new FileInfoResult();
        SHGetFileInfoW(path, folder ? directory : normal, ref info, Marshal.SizeOf<FileInfoResult>(),
            icon | (LargeIcons ? 0 : small) | (readFile ? 0 : useAttributes));
        if (info.Icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is COMException or ArgumentException) { return null; }
        finally { DestroyIcon(info.Icon); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoResult
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref FileInfoResult info, int size, uint flags);

    [DllImport("user32")]
    private static extern bool DestroyIcon(IntPtr icon);
}
