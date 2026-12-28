using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace PLCScribe.Views;

/// <summary>
/// Makes the colours of a script lighter on a dark background. The colour definitions of the
/// editor, for example dark blue for keywords, are made for a white one.
/// </summary>
internal sealed class DarkCodeColors(TextEditor editor) : IVisualLineTransformer
{
    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        if (editor.Background is not SolidColorBrush { Color: var back } || Brightness(back) > 0.5) return;
        foreach (var element in elements)
            if (element.TextRunProperties.ForegroundBrush is SolidColorBrush brush)
                element.TextRunProperties.SetForegroundBrush(new SolidColorBrush(ForDark(brush.Color)));
    }

    private static double Brightness(Color c) => (0.3 * c.R + 0.59 * c.G + 0.11 * c.B) / 255;

    /// <summary>Mixes a colour with white until it is bright enough to read.</summary>
    internal static Color ForDark(Color c)
    {
        const double wanted = 0.65;
        double brightness = Brightness(c);
        if (brightness >= wanted) return c;
        double white = (wanted - brightness) / (1 - brightness);
        return Color.FromArgb(c.A, Mix(c.R), Mix(c.G), Mix(c.B));

        byte Mix(byte part) => (byte)Math.Round(part + (255 - part) * white);
    }
}
