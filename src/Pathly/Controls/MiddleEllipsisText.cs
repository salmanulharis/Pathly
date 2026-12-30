using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;

namespace Pathly.Controls;

/// <summary>One line of text that is shortened in the middle, so a long name keeps its extension and a long path its last folders.</summary>
public sealed class MiddleEllipsisText : FrameworkElement
{
    private const FrameworkPropertyMetadataOptions Layout = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender;
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(MiddleEllipsisText), new FrameworkPropertyMetadata("", Layout));
    /// <summary>The part of the visible characters taken from the end.</summary>
    public static readonly DependencyProperty TailShareProperty = DependencyProperty.Register(nameof(TailShare), typeof(double), typeof(MiddleEllipsisText), new FrameworkPropertyMetadata(0.4, Layout));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MiddleEllipsisText),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(MiddleEllipsisText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits | Layout));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(MiddleEllipsisText),
        new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.Inherits | Layout));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double TailShare { get => (double)GetValue(TailShareProperty); set => SetValue(TailShareProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        var text = Format(Text ?? "");
        return new Size(Math.Min(Math.Ceiling(text.WidthIncludingTrailingWhitespace), available.Width), text.Height);
    }

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so the tooltip works between letters too
        context.DrawText(Format(Shorten(Text ?? "", TailShare, s => Format(s).WidthIncludingTrailingWhitespace <= ActualWidth + 0.5)), new Point(0, 0));
    }

    /// <summary>The longest shortened form that fits.</summary>
    internal static string Shorten(string text, double tailShare, Func<string, bool> fits)
    {
        if (text.Length < 2 || fits(text)) return text;
        int low = 0, high = Math.Min(text.Length - 1, 600);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (fits(Keep(text, middle, tailShare))) low = middle; else high = middle - 1;
        }
        return Keep(text, low, tailShare);
    }

    private static string Keep(string text, int count, double tailShare)
    {
        var tail = Math.Min(count, (int)Math.Round(count * tailShare));
        var extension = text.Length - text.LastIndexOf('.');
        if (extension is > 1 and <= 8 && count > extension) tail = Math.Max(tail, extension);
        var (head, start) = (count - tail, text.Length - tail);
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--; // never cut an emoji in half
        if (start < text.Length && char.IsLowSurrogate(text[start])) start++;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(start));
    }

    private FormattedText Format(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, Foreground,
        null, TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxLineCount = 1 };

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(MiddleEllipsisText owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => ((MiddleEllipsisText)Owner).Text ?? "";
        protected override string GetClassNameCore() => nameof(MiddleEllipsisText);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override bool IsControlElementCore() => true;
    }
}
