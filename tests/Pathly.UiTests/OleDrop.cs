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

    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    private delegate int WithData(IntPtr self, IntPtr data, int keys, Point32 point, ref int effect);
    private delegate int WithoutData(IntPtr self, int keys, Point32 point, ref int effect);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
}
