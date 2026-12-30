using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Pathly.UiTests;

/// <summary>Calls the window's OLE drop target exactly as Explorer does during a drag.</summary>
internal static class OleDrop
{
    public const int Copy = 1, Move = 2, Link = 4;

    /// <returns>The effect Pathly answers with. "Move" would tell the source to delete its files.</returns>
    public static int Drop(Window window, string[] files, int allowed)
    {
        // Called through the COM vtable: casting would hand back WPF's private managed object instead.
        var iid = new Guid("00000122-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(GetProp(new WindowInteropHelper(window).Handle, "OleDropTargetInterface"), in iid, out var target));
        T Method<T>(int slot) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), slot * IntPtr.Size));
        var (dragEnter, dragOver, drop) = (Method<WithData>(3), Method<WithoutData>(4), Method<WithData>(6));
        var centre = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        var point = new Point32 { X = (int)centre.X, Y = (int)centre.Y };

        const int leftButton = 1;
        var data = Marshal.GetComInterfaceForObject<DataObject, IDataObject>(new DataObject(DataFormats.FileDrop, files));
        var effect = allowed;
        dragEnter(target, data, leftButton, point, ref effect);
        effect = allowed;
        dragOver(target, leftButton, point, ref effect);
        effect = allowed;
        drop(target, data, 0, point, ref effect);
        return effect;
    }

    /// <summary>Drops on a folder through Explorer's own drop target.</summary>
    public static int DropOnFolder(string folder, DataObject source, int allowed, bool shift)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, IntPtr.Zero, out var id, 0, out _));
        try
        {
            var iidFolder = new Guid("000214E6-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(SHBindToObject(IntPtr.Zero, id, IntPtr.Zero, in iidFolder, out var shellFolder));
            var iidTarget = new Guid("00000122-0000-0000-C000-000000000046");
            var createViewObject = Marshal.GetDelegateForFunctionPointer<CreateViewObject>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(shellFolder), 8 * IntPtr.Size));
            Marshal.ThrowExceptionForHR(createViewObject(shellFolder, IntPtr.Zero, in iidTarget, out var target));
            T Method<T>(int slot) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), slot * IntPtr.Size));
            var data = Marshal.GetComInterfaceForObject<DataObject, IDataObject>(source);
            var keys = 1 | (shift ? 4 : 0);
            var effect = allowed;
            Marshal.ThrowExceptionForHR(Method<WithData>(3)(target, data, keys, default, ref effect));
            var over = allowed;
            Method<WithoutData>(4)(target, keys, default, ref over);
            var answer = over;
            effect = allowed;
            Marshal.ThrowExceptionForHR(Method<WithData>(6)(target, data, shift ? 4 : 0, default, ref effect));
            return answer | effect;
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    private delegate int CreateViewObject(IntPtr self, IntPtr owner, in Guid iid, out IntPtr result);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr id, uint wanted, out uint attributes);
    [DllImport("shell32")] private static extern int SHBindToObject(IntPtr parent, IntPtr id, IntPtr context, in Guid iid, out IntPtr result);

    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    private delegate int WithData(IntPtr self, IntPtr data, int keys, Point32 point, ref int effect);
    private delegate int WithoutData(IntPtr self, int keys, Point32 point, ref int effect);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
}
