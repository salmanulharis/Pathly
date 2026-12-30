using System.Runtime.InteropServices;
using System.Windows.Input;

namespace Pathly.Services;

/// <summary>One system-wide hotkey, registered with Windows only while Pathly runs. No keyboard hook.</summary>
public static class GlobalShortcut
{
    public const int Message = 0x312, Id = 1;
    private const uint NoRepeat = 0x4000;

    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString());
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out ModifierKeys modifiers, out Key key)
    {
        (modifiers, key) = (ModifierKeys.None, Key.None);
        foreach (var part in (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            switch (part)
            {
                case "Ctrl": modifiers |= ModifierKeys.Control; break;
                case "Alt": modifiers |= ModifierKeys.Alt; break;
                case "Shift": modifiers |= ModifierKeys.Shift; break;
                case "Win": modifiers |= ModifierKeys.Windows; break;
                default: if (!Enum.TryParse(part.Length == 1 && char.IsAsciiDigit(part[0]) ? "D" + part : part, out key)) return false; break;
            }
        return IsAllowed(modifiers, key);
    }

    /// <summary>Requires Ctrl, Alt or Win, so ordinary typing can never trigger it.</summary>
    public static bool IsAllowed(ModifierKeys modifiers, Key key) =>
        key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.F1 and <= Key.F24) or Key.Space &&
        (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

    /// <returns>False if another program already uses it.</returns>
    public static bool Register(IntPtr window, ModifierKeys modifiers, Key key)
    {
        UnregisterHotKey(window, Id);
        return RegisterHotKey(window, Id, (uint)modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(key)); // WPF's modifier values match Win32's
    }

    public static void Unregister(IntPtr window) => UnregisterHotKey(window, Id);

    [DllImport("user32", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
