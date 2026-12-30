using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Pathly.Controls;
using Pathly.Core.Input;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly;

/// <summary>View concerns only: window frame, keyboard routing, drag and drop, and column layout.</summary>
public partial class MainWindow : Window
{
    private const double CompactBelow = 980;
    private readonly MainViewModel _model;
    private bool _readyToClose, _showingSelectAll;

    public MainWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        Width = Math.Min(model.Settings.Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(model.Settings.Height, SystemParameters.WorkArea.Height);
        if (model.Settings.Maximized) WindowState = WindowState.Maximized;

        model.PickFolder = title =>
        {
            var dialog = new OpenFolderDialog { Title = title };
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        };
        model.SelectionRequested += items => { Results.Select(items); Results.Focus(); };
        model.PropertyChanged += OnModelChanged;

        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(FrameHook);
            ThemeService.ApplyFrame(this);
            IconService.LargeIcons = VisualTreeHelper.GetDpi(this).DpiScaleX > 1;
        };
        DpiChanged += (_, e) => IconService.LargeIcons = e.NewDpi.DpiScaleX > 1;
        Loaded += (_, _) => InputBox.Focus();
        Activated += (_, _) => _model.RefreshCutItems();
        StateChanged += (_, _) => UpdateFrame();
        SizeChanged += (_, e) =>
        {
            _model.IsCompact = e.NewSize.Width < CompactBelow;
            SearchFrame.Width = e.NewSize.Width < 720 ? 150 : 200;
        };
        UpdateFrame();

        InputBox.PreviewKeyDown += OnInputKeyDown;
        CommandManager.AddPreviewCanExecuteHandler(InputBox, OnInputCanPaste);
        CommandManager.AddPreviewExecutedHandler(InputBox, OnInputPaste);
        Results.PreviewKeyDown += OnResultsKeyDown;
        PreviewKeyDown += OnWindowKeyDown;
        PreviewDragOver += OnDragOver;
        PreviewDragLeave += (_, e) => { if (!IsPointInside(e.GetPosition(this))) DropOverlay.Visibility = Visibility.Collapsed; };
        PreviewDrop += OnDropped;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Dialog):
                // The dialog owns the keyboard while it is open; afterwards focus goes back to the list.
                Main.IsEnabled = _model.Dialog is null;
                if (_model.Dialog is null) Dispatcher.BeginInvoke(() => { if (_model.HasItems) FocusResults(); else InputBox.Focus(); }, DispatcherPriority.Input);
                break;
            case nameof(MainViewModel.HasItems):
                InputBox.MaxHeight = _model.HasItems ? 71 : 128; // give the results the room once there are some
                break;
            case nameof(MainViewModel.Sort) or nameof(MainViewModel.SortDescending):
                UpdateSortHeaders();
                break;
            case nameof(MainViewModel.Notification):
                NoticeDetails.IsChecked = false;
                break;
        }
    }

    // ---------- Keyboard ----------

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Escape)
        {
            if (SettingsButton.IsChecked == true) SettingsButton.IsChecked = false;
            else if (_model.Dialog is null && SearchBox.IsKeyboardFocused) { SearchBox.Clear(); FocusResults(); }
            else if (!_model.Escape()) return;
            e.Handled = true;
        }
        else if (_model.Dialog is not null) return;
        else if (e.Key == Key.F && modifiers == ModifierKeys.Control && _model.HasItems) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F5) { _model.RecheckAll.Execute(null); e.Handled = true; }
        else if (e.Key == Key.V && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox) { _model.Paste.Execute(null); e.Handled = true; }
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers is (ModifierKeys.None or ModifierKeys.Control))
        {
            _model.Check.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None && _model.HasItems &&
            InputBox.GetLineIndexFromCharacterIndex(InputBox.CaretIndex) == InputBox.LineCount - 1)
        {
            FocusResults();
            e.Handled = true;
        }
    }

    /// <summary>File shortcuts are attached to the list alone, so they can't fire while text is being edited.</summary>
    private void OnResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or GridViewColumnHeader || (e.OriginalSource is CheckBox && e.Key == Key.Enter)) return;
        var command = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.C, ModifierKeys.Control) => _model.HasLocal ? _model.CopyFiles : _model.CopyPaths,
            (Key.X, ModifierKeys.Control) => _model.CutFiles,
            (Key.Enter, ModifierKeys.None) => _model.Open,
            (Key.Delete, ModifierKeys.None) => _model.Delete,
            _ => null,
        };
        if (command is null) return;
        if (!e.IsRepeat) command.Execute(null);
        e.Handled = true;
    }

    private void FocusResults()
    {
        var item = Results.SelectedItem ?? (Results.Items.Count > 0 ? Results.Items[0] : null);
        if (item is null) { Results.Focus(); return; }
        Results.ScrollIntoView(item);
        if (Results.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem row) row.Focus(); else Results.Focus();
    }

    // ---------- Pasting into the input box ----------

    private static void OnInputCanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        // The text box would refuse a clipboard that holds files rather than text.
        if (e.Command == ApplicationCommands.Paste) (e.CanExecute, e.Handled) = (true, true);
    }

    private void OnInputPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        e.Handled = true;
        var text = ClipboardService.GetFiles() is { } files ? string.Join(Environment.NewLine, files.Paths) : ClipboardService.GetText();
        if (string.IsNullOrEmpty(text)) return;

        var isBatch = InputParser.Parse(text).Entries.Any(entry => entry.Kind != EntryKind.Invalid);
        if (isBatch && InputBox.SelectionLength == 0)
        {
            // A full path can't continue the line the caret is on, so give it a line of its own.
            var caret = InputBox.CaretIndex;
            if (caret > 0 && InputBox.Text[caret - 1] is not ('\n' or '\r')) text = Environment.NewLine + text;
            if (caret < InputBox.Text.Length && InputBox.Text[caret] is not ('\n' or '\r')) text += Environment.NewLine;
        }
        InputBox.SelectedText = text;
        InputBox.CaretIndex = InputBox.SelectionStart + InputBox.SelectionLength;
        InputBox.ScrollToLine(Math.Max(0, InputBox.GetLineIndexFromCharacterIndex(InputBox.CaretIndex)));
        if (isBatch && _model.CheckAfterPaste) _model.SyncFromInput(recheck: false);
    }

    // ---------- Drag and drop ----------

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!files && (!e.Data.GetDataPresent(DataFormats.UnicodeText) || InputBox.IsMouseOver)) return; // let the text box handle text
        e.Effects = _model.Dialog is null ? e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link) : DragDropEffects.None;
        if (e.Effects.HasFlag(DragDropEffects.Copy)) e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        if (e.Effects != DragDropEffects.None) DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnDropped(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        var handled = e.Data.GetDataPresent(DataFormats.FileDrop) || !InputBox.IsMouseOver;
        // The answer defaults to every allowed effect. "Move" would invite the source app to delete its originals.
        if (handled) (e.Effects, e.Handled) = (DragDropEffects.None, true);
        if (_model.Dialog is not null) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _model.AddLines(files);
        else if (!InputBox.IsMouseOver && e.Data.GetData(DataFormats.UnicodeText) is string text) _model.AddLines([text.Trim()]);
        else return;
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : e.AllowedEffects & DragDropEffects.Link;
    }

    private bool IsPointInside(Point p) => p.X > 0 && p.Y > 0 && p.X < ActualWidth && p.Y < ActualHeight;

    // ---------- Results list ----------

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _model.SetSelection(Results.SelectedItems.Cast<ResultItem>().ToList());
        ShowSelectAllState();
    }

    private void ShowSelectAllState()
    {
        _showingSelectAll = true;
        SelectAllBox.IsChecked = Results.SelectedItems.Count == 0 ? false : Results.SelectedItems.Count == Results.Items.Count ? true : null;
        _showingSelectAll = false;
    }

    /// <summary>Uses the state events, not Click, because assistive technology toggles the box without clicking it.</summary>
    private void OnSelectAllToggled(object sender, RoutedEventArgs e)
    {
        if (_showingSelectAll) return;
        if (Results.SelectedItems.Count < Results.Items.Count) Results.SelectAll(); else Results.UnselectAll();
        Dispatcher.BeginInvoke(ShowSelectAllState);
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        for (var d = e.OriginalSource as DependencyObject; d is not null and not ListViewItem; d = VisualTreeHelper.GetParent(d))
            if (d is CheckBox or GridViewColumnHeader || VisualTreeHelper.GetParent(d) is null) return;
        _model.Open.Execute(null);
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Tag: SortColumn column }) _model.SortBy(column);
    }

    private void UpdateSortHeaders()
    {
        foreach (var column in ((GridView)Results.View).Columns)
        {
            if (column.Header is not GridViewColumnHeader { Tag: SortColumn tag } header) continue;
            header.Content = tag.ToString() + (tag != _model.Sort ? "" : _model.SortDescending ? "  ↓" : "  ↑");
        }
    }

    /// <summary>Fits the columns to the width; dates and sizes give way first on small windows.</summary>
    private void OnResultsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        const double check = 40, status = 176, scrollBar = 14;
        var width = Results.ActualWidth;
        double size = width >= 600 ? 84 : 0, modified = width >= 760 ? 150 : 0;
        var flexible = Math.Max(160, width - check - status - size - modified - scrollBar);
        var columns = ((GridView)Results.View).Columns;
        double[] widths = [check, Math.Floor(flexible * 0.45), Math.Floor(flexible * 0.55), status, size, modified];
        for (var i = 0; i < widths.Length; i++) columns[i].Width = widths[i];
    }

    private void OnOpenMenu(object sender, RoutedEventArgs e)
    {
        var button = (ActionButton)sender;
        button.ContextMenu!.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        button.ContextMenu.IsOpen = true;
    }

    // ---------- Window frame ----------

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void OnMaximize(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void UpdateFrame()
    {
        var maximized = WindowState == WindowState.Maximized;
        Root.Margin = new Thickness(maximized ? 7 : 0); // a maximized window extends past the screen by its resize border
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        AutomationNameOf(MaximizeButton, maximized ? "Restore" : "Maximize");
    }

    private static void AutomationNameOf(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    /// <summary>Lets Windows 11 show snap layouts over the custom maximize button.</summary>
    private IntPtr FrameHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int hitTest = 0x84, leave = 0x2A2, buttonDown = 0xA1, buttonUp = 0xA2, maximizeButton = 9;
        switch (message)
        {
            case hitTest:
                var over = IsOverMaximize(lParam);
                if (!over) { MaximizeButton.ClearValue(BackgroundProperty); break; }
                MaximizeButton.SetResourceReference(BackgroundProperty, "Pressed"); // WPF sees no mouse events here
                handled = true;
                return maximizeButton;
            case leave: MaximizeButton.ClearValue(BackgroundProperty); break;
            case buttonDown when wParam == maximizeButton: handled = true; break;
            case buttonUp when wParam == maximizeButton: handled = true; OnMaximize(this, new RoutedEventArgs()); break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaximize(IntPtr lParam)
    {
        if (!MaximizeButton.IsLoaded || PresentationSource.FromVisual(MaximizeButton) is null) return false;
        var packed = unchecked((int)(long)lParam);
        var point = MaximizeButton.PointFromScreen(new Point((short)(packed & 0xFFFF), (short)(packed >> 16)));
        return point.X >= 0 && point.Y >= 0 && point.X < MaximizeButton.ActualWidth && point.Y < MaximizeButton.ActualHeight;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_readyToClose) return;
        if (_model.Operation is not null)
        {
            e.Cancel = true;
            if (!await _model.PrepareToCloseAsync()) return;
            _readyToClose = true;
            Close();
            return;
        }
        _model.StopChecking();
        SaveWindowSize();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_readyToClose) SaveWindowSize();
        base.OnClosed(e);
    }

    private void SaveWindowSize()
    {
        var bounds = RestoreBounds;
        if (bounds is { IsEmpty: false, Width: > 0 }) (_model.Settings.Width, _model.Settings.Height) = (bounds.Width, bounds.Height);
        _model.Settings.Maximized = WindowState == WindowState.Maximized;
        _model.Settings.Save();
    }
}
