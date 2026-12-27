using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PLCScribe.Helpers;

/// <summary>Shows a text in a TextBlock and marks the places where the search text occurs.</summary>
public static class SearchHighlight
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(SearchHighlight), new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty SearchProperty = DependencyProperty.RegisterAttached(
        "Search", typeof(string), typeof(SearchHighlight), new PropertyMetadata("", OnChanged));

    public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string value) => o.SetValue(TextProperty, value);
    public static string GetSearch(DependencyObject o) => (string)o.GetValue(SearchProperty);
    public static void SetSearch(DependencyObject o, string value) => o.SetValue(SearchProperty, value);

    private static readonly Brush Marker = CreateMarker();

    private static Brush CreateMarker()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD9, 0x5A));
        brush.Freeze();
        return brush;
    }

    private static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var block = (TextBlock)o;
        string text = GetText(o) ?? "", search = GetSearch(o) ?? "";
        int match = search == "" ? -1 : text.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        if (match < 0)
        {
            block.Text = text; // much cheaper than parts, and true for most rows
            return;
        }

        // The first access to Inlines lays out the whole window at once if the block was shown before,
        // but not if it has to be measured anyway. While the list fills its rows, that would fail.
        block.InvalidateMeasure();
        block.Inlines.Clear();
        int position = 0;
        for (; match >= 0; match = text.IndexOf(search, position, StringComparison.OrdinalIgnoreCase))
        {
            if (match > position) block.Inlines.Add(new Run(text[position..match]));
            var run = new Run(text.Substring(match, search.Length));
            // Colours that also work in a selected row and with high contrast
            run.Background = SystemParameters.HighContrast ? SystemColors.HighlightBrush     : Marker;
            run.Foreground = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Brushes.Black;
            block.Inlines.Add(run);
            position = match + search.Length;
        }
        if (position < text.Length) block.Inlines.Add(new Run(text[position..]));
    }
}
