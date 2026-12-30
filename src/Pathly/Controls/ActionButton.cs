using System.Windows;
using System.Windows.Controls;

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
    public void Select(IEnumerable<object> items) => SetSelectedItems(items);
}

public static class Ui
{
    /// <summary>Moves keyboard focus to the element when it appears, for dialogs.</summary>
    public static readonly DependencyProperty FocusOnLoadProperty = DependencyProperty.RegisterAttached("FocusOnLoad", typeof(bool), typeof(Ui),
        new PropertyMetadata(false, (d, e) => { if (e.NewValue is true) ((FrameworkElement)d).Loaded += (s, _) => ((FrameworkElement)s).Focus(); }));

    public static void SetFocusOnLoad(DependencyObject d, bool value) => d.SetValue(FocusOnLoadProperty, value);
    public static bool GetFocusOnLoad(DependencyObject d) => (bool)d.GetValue(FocusOnLoadProperty);
}
