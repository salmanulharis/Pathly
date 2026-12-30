using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Pathly.Services;

public static class ThemeService
{
    private static AppTheme _choice;
    private static bool _isDark, _listening;

    public static void Apply(AppTheme choice)
    {
        _choice = choice;
        if (!_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.BeginInvoke(Refresh);
            };
        }
        Refresh();
    }

    private static void Refresh()
    {
        var dark = _choice == AppTheme.Dark || (_choice == AppTheme.System && SystemIsDark());
        if (dark != _isDark)
        {
            _isDark = dark;
            Application.Current.Resources.MergedDictionaries[0] =
                new ResourceDictionary { Source = new Uri($"/Pathly;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        }
        foreach (Window window in Application.Current.Windows) ApplyFrame(window);
    }

    /// <summary>Matches the window's border and shadow to the theme.</summary>
    public static void ApplyFrame(Window window)
    {
        const int immersiveDarkMode = 20;
        var handle = new WindowInteropHelper(window).Handle;
        var value = _isDark ? 1 : 0;
        if (handle != IntPtr.Zero) _ = DwmSetWindowAttribute(handle, immersiveDarkMode, ref value, sizeof(int));
    }

    private static bool SystemIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
