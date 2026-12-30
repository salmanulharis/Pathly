using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>The real window in this process, driven with real key messages and the same calls assistive technology makes.</summary>
internal sealed class Harness
{
    public MainWindow Window { get; }
    public MainViewModel Model { get; }
    public IntPtr Handle { get; }

    public Harness(Settings? settings = null, bool activate = true)
    {
        Model = new MainViewModel(settings ?? new Settings());
        Window = new MainWindow(Model) { ShowActivated = activate };
        Window.Show();
        Handle = new WindowInteropHelper(Window).Handle;
        if (activate) { Window.Activate(); SetFocus(Handle); }
    }

    /// <summary>Starts WPF without the app's own startup, runs the work on its dispatcher, and returns the exit code.</summary>
    public static int Host(Func<Task<int>> work)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PathlyTests", Guid.NewGuid().ToString("N"))).FullName;
        Environment.SetEnvironmentVariable("PATHLY_SETTINGS_DIR", folder);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var code = 1;
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { code = await work(); }
            catch (Exception e) { Console.WriteLine("CRASHED: " + e); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        try { Directory.Delete(folder, true); } catch (IOException) { }
        return code;
    }

    // ---------- Waiting ----------

    public static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    public static async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        var deadline = Environment.TickCount64 + seconds * 1000;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Waited too long for: " + what);
            await Task.Delay(15);
        }
        await Idle();
    }

    public Task Checked() => Until(() => !Model.IsChecking, "checking to finish");
    public async Task OperationDone()
    {
        await Idle(); // answering a dialog starts the operation a moment later, not at once
        await Until(() => Model.Operation is null && !Model.IsChecking, "the operation to finish", 30);
    }
    public async Task DialogOpen()
    {
        try { await Until(() => Model.Dialog is not null, "a dialog"); }
        catch (TimeoutException e) { throw new TimeoutException($"{e.Message}. Operation: {Model.Operation?.Text}; notice: {Model.Notification?.Text} {string.Join(" | ", Model.Notification?.Details ?? [])}; selected: {string.Join(", ", Model.Selection.Select(i => i.Name + " " + i.StatusText))}"); }
    }

    // ---------- Keyboard ----------

    public async Task Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        const int down = 0x100, up = 0x101;
        var state = new byte[256];
        if (modifiers.HasFlag(ModifierKeys.Control)) state[0x11] = state[0xA2] = 0x80;
        if (modifiers.HasFlag(ModifierKeys.Shift)) state[0x10] = state[0xA0] = 0x80;
        if (modifiers.HasFlag(ModifierKeys.Alt)) state[0x12] = state[0xA4] = 0x80;
        // With Alt held, Windows sends the "system key" messages.
        var (press, release, alt) = modifiers.HasFlag(ModifierKeys.Alt) ? (0x104, 0x105, 1 << 29) : (down, up, 0);
        var code = KeyInterop.VirtualKeyFromKey(key);
        // The arrow, Delete and similar keys carry the "extended" flag; without it WPF sees the numeric keypad.
        var extended = key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Delete or Key.Home or Key.End ? 1 << 24 : 0;
        SetKeyboardState(state);
        PostMessageW(Handle, press, code, 1 | extended | alt);
        await Idle();
        PostMessageW(Handle, release, code, unchecked((int)0xC0000001) | extended | alt);
        await Idle();
        SetKeyboardState(new byte[256]);
        await Idle();
    }

    public async Task Type(string text)
    {
        const int character = 0x102;
        foreach (var c in text) PostMessageW(Handle, character, c, 1);
        await Idle();
    }

    // ---------- Elements ----------

    public T Get<T>(string name) where T : FrameworkElement => (T)(Window.FindName(name) ?? throw new InvalidOperationException("No element named " + name));

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    public FrameworkElement ById(string id) => Descendants<FrameworkElement>(Window).First(e => AutomationProperties.GetAutomationId(e) == id && e.IsVisible);

    public Task Click(string name) => Click(Window.FindName(name) as ButtonBase ?? (ButtonBase)ById(name));

    public static async Task Click(ButtonBase button)
    {
        if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException($"{button.Name}{button.Content} can’t be clicked (visible {button.IsVisible}, enabled {button.IsEnabled}).");
        var peer = UIElementAutomationPeer.CreatePeerForElement(button);
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
        await Idle();
        await Idle();
    }

    /// <summary>Opens a menu button, picks an entry and lets the menu close.</summary>
    public async Task Choose(string button, string header)
    {
        ContextMenu? menu = null;
        void Opened(object s, RoutedEventArgs e) => menu = (ContextMenu)e.OriginalSource;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(Opened));
        await Click(button);
        await Until(() => menu is not null, "the menu of " + button);
        static IEnumerable<MenuItem> All(ItemsControl parent) => parent.Items.OfType<MenuItem>().SelectMany(i => All(i).Prepend(i));
        var item = All(menu!).First(i => !i.HasItems && ((string)i.Header).StartsWith(header, StringComparison.Ordinal));
        if (!item.IsEnabled) throw new InvalidOperationException(header + " is disabled");
        ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
        menu!.IsOpen = false;
        await Idle();
    }

    /// <summary>Types a folder into the destination dialog and confirms it.</summary>
    public async Task GoTo(string folder)
    {
        await Until(() => Model.Dialog is FolderDialog, "the destination dialog");
        ((TextBox)ById("FolderPath")).Text = folder;
        await Until(() => Model.Dialog is not FolderDialog { Confirm: var c } || c.CanExecute(null), "the confirm button");
        await Click("FolderConfirm");
        await Until(() => Model.Dialog is not FolderDialog, "the folder to be accepted");
    }

    public void Select(params ResultItem[] items) => Get<Controls.ResultsList>("Results").Select(items);
    public ResultItem Item(string name) => Model.Items.Single(i => i.Name == name);

    [DllImport("user32")] private static extern IntPtr SetFocus(IntPtr window);
    [DllImport("user32")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32")] private static extern bool PostMessageW(IntPtr window, int message, nint wParam, nint lParam);
}
