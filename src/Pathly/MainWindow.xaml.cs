using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Pathly.Core.Input;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly;

/// <summary>View concerns only: window frame, keyboard routing, drag and drop, and column layout.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private bool _readyToClose, _showingSelectAll, _arranging, _dialogsLoaded;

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
            var dialog = new OpenFolderDialog { Title = title, AddToRecent = false };
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        };
        model.PickFolders = title =>
        {
            var dialog = new OpenFolderDialog { Title = title, Multiselect = true, AddToRecent = false };
            return dialog.ShowDialog(this) == true ? dialog.FolderNames : [];
        };
        model.PickFiles = () =>
        {
            var dialog = new OpenFileDialog { Title = "Choose files to check", Multiselect = true, DereferenceLinks = false, AddToRecent = false };
            return dialog.ShowDialog(this) == true ? dialog.FileNames : [];
        };
        model.PickTextFile = () =>
        {
            var dialog = new OpenFileDialog { Title = "Import a list of paths", Filter = "Lists of paths|*.txt;*.csv;*.tsv|All files|*.*", AddToRecent = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };
        model.PickSaveFile = (title, extension) =>
        {
            var dialog = new SaveFileDialog { Title = title, FileName = "Pathly list", DefaultExt = extension, Filter = extension == "csv" ? "CSV file|*.csv" : "Text file|*.txt", AddToRecent = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };
        AboutText.Text = $"Pathly {typeof(App).Assembly.GetName().Version!.ToString(3)}. Checked paths are never saved.";
        model.SelectionRequested += items => { Results.Select(items); Results.Focus(); };
        model.PropertyChanged += OnModelChanged;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)!.AddHook(FrameHook);
            HwndSource.FromHwnd(handle)!.AddHook(MessageHook);
            AddClipboardFormatListener(handle);
            model.ApplyShortcut = text =>
            {
                if (GlobalShortcut.TryParse(text, out var modifiers, out var key)) return GlobalShortcut.Register(handle, modifiers, key);
                GlobalShortcut.Unregister(handle);
                return true;
            };
            model.RestoreShortcut();
            ThemeService.ApplyFrame(this);
            IconService.LargeIcons = VisualTreeHelper.GetDpi(this).DpiScaleX > 1;
        };
        // Signing out, or an installer that wants to replace Pathly: Windows would end it in the middle of a file.
        SessionEndingCancelEventHandler waitForFiles = (_, e) => e.Cancel |= _model.Operation is not null;
        Application.Current.SessionEnding += waitForFiles;
        Closed += (_, _) => Application.Current.SessionEnding -= waitForFiles;
        DpiChanged += (_, e) => IconService.LargeIcons = e.NewDpi.DpiScaleX > 1;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            // Menus aren't needed for the first frame.
            Dispatcher.BeginInvoke(() => Results.ContextMenu = Menu("RowMenu"), DispatcherPriority.ApplicationIdle);
        };
        Activated += (_, _) => _model.RefreshCutItems();
        StateChanged += (_, _) => UpdateFrame();
        SizeChanged += (_, _) => FitToWidth();
        UpdateFrame();

        InputBox.PreviewKeyDown += OnInputKeyDown;
        CommandManager.AddPreviewCanExecuteHandler(InputBox, OnInputCanPaste);
        CommandManager.AddPreviewExecutedHandler(InputBox, OnInputPaste);
        QuickAdd.PreviewKeyDown += OnQuickAddKeyDown;
        CommandManager.AddPreviewCanExecuteHandler(QuickAdd, OnInputCanPaste);
        CommandManager.AddPreviewExecutedHandler(QuickAdd, OnQuickAddPaste);
        Results.PreviewKeyDown += OnResultsKeyDown;
        Results.PreviewMouseLeftButtonDown += OnRowPressed;
        Results.PreviewMouseMove += OnRowDragged;
        Results.PreviewMouseLeftButtonUp += OnRowReleased;
        Results.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnColumnResized), handledEventsToo: true);
        Results.AddHandler(MouseDoubleClickEvent, new MouseButtonEventHandler(OnColumnEdgeDoubleClick), handledEventsToo: true);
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
                ShowDialogContent();
                break;
            case nameof(MainViewModel.IsEditorVisible):
                OnEditorToggled();
                break;
            case nameof(MainViewModel.UndoText):
                // The list changed underneath the text box, so its own undo steps no longer fit.
                Dispatcher.BeginInvoke(() => { InputBox.IsUndoEnabled = false; InputBox.IsUndoEnabled = true; }, DispatcherPriority.Input);
                break;
            case nameof(MainViewModel.SelectionText):
                FitToWidth();
                break;
            case null or nameof(MainViewModel.ShowLocation) or nameof(MainViewModel.ShowSize) or nameof(MainViewModel.ShowModified):
                ArrangeColumns();
                break;
            case nameof(MainViewModel.Sort) or nameof(MainViewModel.SortDescending):
                UpdateSortHeaders();
                break;
            case nameof(MainViewModel.Notification):
                // A short explanation of a problem is shown at once; a long one on request.
                NoticeDetails.IsChecked = _model.Notification is { Kind: NoticeKind.Error or NoticeKind.Partial, Details.Count: > 0 and <= 3 };
                break;
        }
    }

    private void ShowDialogContent()
    {
        var dialog = _model.Dialog;
        if (dialog is not null && !_dialogsLoaded)
        {
            _dialogsLoaded = true;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Pathly;component/Themes/Dialogs.xaml", UriKind.Relative) });
        }
        DialogFrame.MaxWidth = dialog?.Width ?? 460;
        DialogHost.Content = dialog;
        // The dialog owns the keyboard while it is open; afterwards focus goes back to the list.
        Main.IsEnabled = dialog is null;
        if (dialog is null) Dispatcher.BeginInvoke(FocusMain, DispatcherPriority.Input);
    }

    private void FocusMain()
    {
        if (_model.Dialog is not null) return;
        if (_model.IsEditorVisible) InputBox.Focus(); else FocusResults();
    }

    private bool _editorWasVisible = true;
    private void OnEditorToggled()
    {
        if (_editorWasVisible == _model.IsEditorVisible) return;
        _editorWasVisible = _model.IsEditorVisible;
        InputBox.Height = _model.HasItems ? 150 : 132;
        // Undo must not step back across the box being emptied and refilled.
        InputBox.IsUndoEnabled = false;
        Dispatcher.BeginInvoke(() =>
        {
            InputBox.IsUndoEnabled = true;
            FocusMain();
            if (_model.IsEditorVisible) { InputBox.CaretIndex = InputBox.Text.Length; InputBox.ScrollToEnd(); }
        }, DispatcherPriority.Input);
    }

    /// <summary>Secondary actions lose their labels first, then the search box gets a row of its own.</summary>
    private void FitToWidth()
    {
        var labels = _model.HasLocal && _model.HasOnline ? 860 : _model.HasSelection ? 740 : 880;
        _model.IsCompact = ActualWidth < labels;
        var narrow = ActualWidth < 760;
        DockPanel.SetDock(SearchRow, narrow ? Dock.Bottom : Dock.Right);
        SearchRow.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
        SearchFrame.Width = narrow ? double.NaN : 200;
        // Every dialog fits the smallest window and uses the room of a larger one.
        Resources["DialogListHeight"] = Math.Clamp(ActualHeight - 310, 110, 440);
        Resources["DetailsHeight"] = Math.Clamp(ActualHeight - 250, 150, 460);
        Resources["SmallListHeight"] = Math.Clamp(ActualHeight - 350, 64, 184);
        Resources["ExtractTextHeight"] = Math.Clamp(ActualHeight * 0.2, 70, 150);
        Resources["ExtractListHeight"] = Math.Clamp(ActualHeight * 0.8 - 250, 80, 380);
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
        else if (e.Key == Key.L && modifiers == ModifierKeys.Control) { _model.ExpandInput.Execute(null); InputBox.Focus(); e.Handled = true; }
        else if (e.Key == Key.F5) { _model.RecheckAll.Execute(null); e.Handled = true; }
        else if (e.Key == Key.V && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox) { _model.Paste.Execute(null); e.Handled = true; }
        // Text boxes undo their own typing first.
        else if (e.Key == Key.Z && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox { CanUndo: true }) { _model.UndoList.Execute(null); e.Handled = true; }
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

    private void OnQuickAddKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && QuickAdd.Text.Length > 0) QuickAdd.Clear();
        else if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(QuickAdd.Text))
        {
            var text = QuickAdd.Text.Trim();
            QuickAdd.Clear();
            _ = _model.AddLines([text], alwaysCheck: true);
        }
        else if (e.Key == Key.Down) FocusResults();
        else return;
        e.Handled = true;
    }

    private async void OnQuickAddPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        e.Handled = true;
        // Whole paths join the list straight away. Anything else is a fragment the user is still typing.
        if (QuickAdd.Text.Length > 0 && (await ClipboardService.ReadAsync())?.Text is { } text && !HoldsPaths(text)) QuickAdd.SelectedText = text.ReplaceLineEndings(" ").Trim();
        else _model.Paste.Execute(null);
    }

    private void OnShortcutKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        _model.SetShortcut(Keyboard.Modifiers, key);
    }

    /// <summary>File shortcuts are attached to the list alone, so they can't fire while text is being edited.</summary>
    private void OnResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or GridViewColumnHeader || (e.OriginalSource is CheckBox && e.Key == Key.Enter)) return;
        var command = (e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers) switch
        {
            (Key.Enter, ModifierKeys.Alt) => _model.ShowDetails,
            (Key.C, ModifierKeys.Control) => _model.HasLocal ? _model.CopyFiles : _model.CopyPaths,
            (Key.C, ModifierKeys.Control | ModifierKeys.Shift) => _model.CopyPaths,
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

    private async void OnInputPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        e.Handled = true;
        if (await ClipboardService.ReadAsync() is not { } content) { _model.ClipboardBusy(); return; }
        var text = content.Files is { } files ? string.Join(Environment.NewLine, files.Paths) : content.Text;
        if (string.IsNullOrEmpty(text)) return;

        var isBatch = HoldsPaths(text);
        if (isBatch && InputBox.SelectionLength == 0 && InputBox.CaretIndex >= InputBox.Text.AsSpan().TrimEnd().Length)
        {
            _ = _model.AddLines([text.Trim('\r', '\n')]);
            return;
        }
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
        if (isBatch && _model.CheckAfterPaste) _ = _model.SubmitAsync(recheck: false);
    }

    /// <summary>Looks at the first lines only, so a huge paste isn't parsed twice.</summary>
    private bool HoldsPaths(string text)
    {
        var end = text.Length > 4096 ? text.LastIndexOf('\n', 4096) : -1;
        return InputParser.Parse(end > 0 ? text[..end] : text, _model.BaseFolder).Entries.Any(entry => entry.Kind != EntryKind.Invalid);
    }

    // ---------- Drag and drop ----------

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!files && (!e.Data.GetDataPresent(DataFormats.UnicodeText) || InputBox.IsMouseOver)) return; // let the text box handle text
        e.Effects = _model.Dialog is null && !_draggingOut ? e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link) : DragDropEffects.None;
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
        if (_model.Dialog is not null || _draggingOut) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = _model.AddLines(files);
        else if (!InputBox.IsMouseOver && e.Data.GetData(DataFormats.UnicodeText) is string text) _ = _model.AddLines([text.Trim()]);
        else return;
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : e.AllowedEffects & DragDropEffects.Link;
    }

    private bool IsPointInside(Point p) => p.X > 0 && p.Y > 0 && p.X < ActualWidth && p.Y < ActualHeight;

    // ---------- Dragging files out ----------

    private Point _pressedAt;
    private ListViewItem? _pressedRow;
    private bool _selectOnRelease, _draggingOut;

    /// <summary>Hands the files to Windows. Replaced by tests, which have no real mouse.</summary>
    internal Func<DataObject, DragDropEffects, DragDropEffects>? StartDrag { get; set; }

    private void OnRowPressed(object sender, MouseButtonEventArgs e)
    {
        (_pressedRow, _selectOnRelease) = (null, false);
        for (var d = e.OriginalSource as DependencyObject; d is not null && d != Results; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is CheckBox or ScrollBar or GridViewColumnHeader) return;
            if (d is ListViewItem row) { _pressedRow = row; break; }
        }
        _pressedAt = e.GetPosition(this);
        // Pressing one of several selected rows may be the start of a drag, so reducing the selection to it waits for the release.
        if (_pressedRow is not { IsSelected: true } || e.ClickCount > 1 || Keyboard.Modifiers != ModifierKeys.None || Results.SelectedItems.Count < 2) return;
        _selectOnRelease = e.Handled = true;
        _pressedRow.Focus();
    }

    private void OnRowDragged(object sender, MouseEventArgs e)
    {
        if (_pressedRow is null || _draggingOut) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _pressedRow = null; return; }
        var moved = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        (_pressedRow, _selectOnRelease) = (null, false);
        if (DragOut()) e.Handled = true;
    }

    private void OnRowReleased(object sender, MouseButtonEventArgs e)
    {
        if (_selectOnRelease && _pressedRow is { } row && Results.ItemContainerGenerator.ItemFromContainer(row) is ResultItem item) Results.Select([item]);
        (_pressedRow, _selectOnRelease) = (null, false);
    }

    /// <summary>Offers the selected files that exist to other programs, for copying only: "move" would let them delete the originals.</summary>
    internal bool DragOut()
    {
        var paths = _model.DraggablePaths();
        if (paths.Count == 0) return false;
        Mouse.Capture(null);
        var left = _model.Selection.Count - paths.Count;
        DragHintText.Text = $"Drop to copy {MainViewModel.Count(paths.Count, "item", "items")}. The originals stay here.{(left > 0 ? $" {left:N0} left out." : "")}";
        DragHint.Visibility = Visibility.Visible;
        _draggingOut = true;
        try { (StartDrag ?? ((data, effects) => DragDrop.DoDragDrop(Results, data, effects)))(ClipboardService.DragData(paths), DragDropEffects.Copy); }
        catch (COMException) { _model.Notify(NoticeKind.Error, "The files couldn’t be dragged. Use “Copy to…” instead."); }
        finally
        {
            _draggingOut = false;
            DragHint.Visibility = DropOverlay.Visibility = Visibility.Collapsed;
        }
        return true;
    }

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

    // ---------- Columns ----------

    private void OnResultsSizeChanged(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) ArrangeColumns(); }

    /// <summary>
    /// Shows the columns there is room for and fits them to the width. The name always gets the most space; dates,
    /// locations and sizes give way on small windows. Widths the user dragged are kept while they fit.
    /// </summary>
    private void ArrangeColumns()
    {
        var width = Results.ActualWidth;
        if (width <= 0 || _arranging) return;
        _arranging = true;
        var settings = _model.Settings;
        List<(GridViewColumn Column, double Width)> shown = [(CheckColumn, 40), (NameColumn, 0)];
        if (settings.ShowLocation && width >= 640) shown.Add((LocationColumn, 0));
        // Without room for the column, the location goes under the name.
        var template = (DataTemplate)Resources[settings.ShowLocation && width < 640 ? "NameAndLocation" : "NameOnly"];
        if (NameColumn.CellTemplate != template)
        {
            NameColumn.CellTemplate = template;
            Resources["RowHeight"] = settings.ShowLocation && width < 640 ? 48.0 : 38.0;
        }
        shown.Add((StatusColumn, width >= 640 ? 172 : 132));
        if (settings.ShowSize && width >= 440) shown.Add((SizeColumn, 84));
        if (settings.ShowModified && width >= 860) shown.Add((ModifiedColumn, 150));

        var room = width - 14; // scroll bar
        var chosen = shown.Select(c => (c.Column, Width: settings.ColumnWidths.GetValueOrDefault(NameOf(c.Column), c.Width))).ToList();
        if (chosen.Sum(c => c.Width > 0 ? c.Width : 140) <= room) shown = chosen;
        var spare = Math.Max(0, room - shown.Sum(c => c.Width));
        bool nameIsFree = shown.Any(c => c.Column == NameColumn && c.Width == 0), locationIsFree = shown.Any(c => c.Column == LocationColumn && c.Width == 0);

        var columns = ((GridView)Results.View).Columns;
        if (!columns.SequenceEqual(shown.Select(c => c.Column)))
        {
            columns.Clear();
            foreach (var (column, _) in shown) columns.Add(column);
        }
        foreach (var (column, fixedWidth) in shown)
            column.Width = Math.Floor(fixedWidth > 0 ? fixedWidth : column == NameColumn ? locationIsFree ? spare * 0.6 : spare : nameIsFree ? spare * 0.4 : spare);
        _arranging = false;
    }

    private static string NameOf(GridViewColumn column) => (column.Header as GridViewColumnHeader)?.Tag?.ToString() ?? "";

    private void OnColumnResized(object sender, DragCompletedEventArgs e)
    {
        if (e.OriginalSource is not Thumb { TemplatedParent: GridViewColumnHeader { Column: { } column } } || e.HorizontalChange == 0) return;
        _model.Settings.ColumnWidths[NameOf(column)] = Math.Max(60, column.ActualWidth);
        _model.Settings.Save();
        ArrangeColumns();
    }

    /// <summary>Double-clicking a column's edge returns it to its automatic width.</summary>
    private void OnColumnEdgeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
        {
            if (d is not Thumb { TemplatedParent: GridViewColumnHeader { Column: { } column } }) continue;
            _model.Settings.ColumnWidths.Remove(NameOf(column));
            _model.Settings.Save();
            Dispatcher.BeginInvoke(ArrangeColumns);
            return;
        }
    }

    // ---------- Menus ----------

    private ContextMenu Menu(string key) => (ContextMenu)FindResource(key);
    private void OnRowMenu(object sender, RoutedEventArgs e) => Open(Menu("RowMenu"), sender, PlacementMode.Top);
    private void OnListMenu(object sender, RoutedEventArgs e) => Open(Menu("ListMenu"), sender, PlacementMode.Bottom);
    private void OnBrowse(object sender, RoutedEventArgs e) => Open(Menu("BrowseMenu"), sender, PlacementMode.Bottom);

    private void Open(ContextMenu menu, object button, PlacementMode placement)
    {
        menu.DataContext = _model;
        menu.PlacementTarget = (UIElement)button;
        menu.Placement = placement;
        menu.IsOpen = true;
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

    private IntPtr MessageHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int clipboardUpdate = 0x31D;
        if (message == clipboardUpdate) Dispatcher.BeginInvoke(_model.OnClipboardChanged, DispatcherPriority.Background);
        else if (message == GlobalShortcut.Message && wParam == GlobalShortcut.Id)
        {
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
            Activate();
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32")] private static extern bool AddClipboardFormatListener(IntPtr window);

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
