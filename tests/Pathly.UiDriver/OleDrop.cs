using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Pathly.ViewModels;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Pathly.UiDriver;

/// <summary>Hosts the real window in this process and calls its OLE drop target exactly as Explorer does during a drag.</summary>
internal static class OleDrop
{
    public static (int Effect, int MoveOnlyEffect, List<string> Statuses) Run(string[] files)
    {
        var app = new App();
        app.InitializeComponent();
        var model = new MainViewModel(new Services.Settings());
        var window = new MainWindow(model);
        window.Show();
        Pump(300);
        // Called through the COM vtable: casting would hand back WPF's private managed object instead.
        var iid = new Guid("00000122-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(GetProp(new WindowInteropHelper(window).Handle, "OleDropTargetInterface"), in iid, out var target));
        T Method<T>(int slot) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), slot * IntPtr.Size));
        var (dragEnter, dragOver, drop) = (Method<WithData>(3), Method<WithoutData>(4), Method<WithData>(6));
        var centre = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        var point = new Point32 { X = (int)centre.X, Y = (int)centre.Y };

        int Drop(int allowed)
        {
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

        const int copy = 1, move = 2, link = 4;
        var moveOnly = Drop(move);
        Pump(300);
        model.Clear.Execute(null);
        var effect = Drop(copy | move | link);
        for (var i = 0; i < 50 && (model.Items.Count == 0 || model.IsChecking); i++) Pump(50);
        var statuses = model.Items.Select(i => i.StatusText).ToList();
        window.Close();
        app.Shutdown();
        return (effect, moveOnly, statuses);
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    private delegate int WithData(IntPtr self, IntPtr data, int keys, Point32 point, ref int effect);
    private delegate int WithoutData(IntPtr self, int keys, Point32 point, ref int effect);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
}
