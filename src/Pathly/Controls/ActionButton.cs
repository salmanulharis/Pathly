using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pathly.Controls;

/// <summary>A button with an icon and a label that can be hidden when space is short.</summary>
public sealed class ActionButton : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(ActionButton));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(ActionButton));
    public static readonly DependencyProperty ShowLabelProperty = DependencyProperty.Register(nameof(ShowLabel), typeof(bool), typeof(ActionButton), new PropertyMetadata(true));

    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool ShowLabel { get => (bool)GetValue(ShowLabelProperty); set => SetValue(ShowLabelProperty, value); }
}

public sealed class ResultsList : ListView
{
    /// <summary>Selects many items as one change; adding to SelectedItems one by one is quadratic.</summary>
    public void Select(IEnumerable<object> items)
    {
        UnselectAll(); // quick, whereas WPF takes rows out of a large selection one by one, searching for each
        SetSelectedItems(items);
    }

    // WPF selects just the focused row whenever focus moves within the list and the keyboard was used last, even if a
    // screen reader or a closing menu moved it. That silently dropped the rest of a multiple selection. Only a
    // navigation key should do that, so other focus changes are stopped before ListBox sees them.
    private bool _handlingKey;

    static ResultsList() => EventManager.RegisterClassHandler(typeof(ListViewItem), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, e) =>
    {
        if (ItemsControlFromItemContainer((ListViewItem)sender) is ResultsList list && !list._handlingKey && !NavigationKeys.Any(Keyboard.IsKeyDown)) e.Handled = true;
    }));

    private static readonly Key[] NavigationKeys = [Key.Up, Key.Down, Key.PageUp, Key.PageDown, Key.Home, Key.End];

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _handlingKey = true;
        try { base.OnKeyDown(e); }
        finally { _handlingKey = false; }
    }
}

public static class Ui
{
    /// <summary>Moves keyboard focus to the element when it appears, for dialogs.</summary>
    public static readonly DependencyProperty FocusOnLoadProperty = DependencyProperty.RegisterAttached("FocusOnLoad", typeof(bool), typeof(Ui),
        new PropertyMetadata(false, (d, e) =>
        {
            if (e.NewValue is not true) return;
            var element = (FrameworkElement)d;
            if (element.IsLoaded) Focus(); else element.Loaded += (_, _) => Focus();
            void Focus()
            {
                element.Focus();
                (element as TextBox)?.SelectAll(); // typing or pasting replaces what was filled in
            }
        }));

    public static void SetFocusOnLoad(DependencyObject d, bool value) => d.SetValue(FocusOnLoadProperty, value);
    public static bool GetFocusOnLoad(DependencyObject d) => (bool)d.GetValue(FocusOnLoadProperty);
}
