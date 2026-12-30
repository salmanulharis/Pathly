using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Pathly.UiTests;

/// <summary>
/// Runs this program again on a window station of its own. The clipboard, keyboard state and desktop belong to the
/// window station, so nothing the tests copy, cut, type or click can reach the user's session, however they end.
/// </summary>
internal static class PrivateDesktop
{
    /// <summary>The user's interactive station is always called WinSta0.</summary>
    public static bool IsPrivate => !NameOf(GetProcessWindowStation()).Equals("WinSta0", StringComparison.OrdinalIgnoreCase);

    public static int RunSelf(string arguments, TimeSpan limit)
    {
        // Unnamed stations of one logon session are the same station, so two runs would share a clipboard.
        using var turn = new Mutex(false, "PathlyUiTests");
        try { turn.WaitOne(); } catch (AbandonedMutexException) { }
        const uint all = 0x37F, desktopAll = 0x1FF;
        var original = GetProcessWindowStation();
        var station = CreateWindowStationW(null, 0, all, IntPtr.Zero); // unnamed: named ones need an administrator
        if (station == IntPtr.Zero) throw new Win32Exception();
        var name = NameOf(station);
        IntPtr desktop;
        try
        {
            if (!SetProcessWindowStation(station)) throw new Win32Exception();
            desktop = CreateDesktopW("PathlyTests", null, IntPtr.Zero, 0, desktopAll, IntPtr.Zero);
        }
        finally { SetProcessWindowStation(original); }
        if (desktop == IntPtr.Zero) throw new Win32Exception();

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = $@"{name}\PathlyTests", Flags = 0x100, Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
        var command = new StringBuilder($"\"{Environment.ProcessPath}\" {arguments}");
        if (!CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, null, ref startup, out var process)) throw new Win32Exception();
        const uint timedOut = 258;
        if (WaitForSingleObject(process.Process, (uint)limit.TotalMilliseconds) == timedOut)
        {
            Console.WriteLine("TIMED OUT");
            TerminateProcess(process.Process, 3);
        }
        GetExitCodeProcess(process.Process, out var code);
        return code;
    }

    private static string NameOf(IntPtr handle)
    {
        const int nameIndex = 2;
        var name = new StringBuilder(256);
        return GetUserObjectInformationW(handle, nameIndex, name, name.Capacity * 2, out _) ? name.ToString() : throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2;
        public IntPtr Reserved3, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("user32")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowStationW(string? name, uint flags, uint access, IntPtr security);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktopW(string name, string? device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder info, int length, out int needed);
    [DllImport("kernel32")] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string? folder, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32")] private static extern bool TerminateProcess(IntPtr process, int code);
}
