using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Services;

namespace PLCScribe.Views;

/// <summary>The decoded data of an entry. Its menu shows the value under the mouse as a curve.</summary>
public partial class DataText : TextBox
{
    public DataText() => InitializeComponent();

    /// <summary>The user wants to see the value with this name as a curve.</summary>
    public event EventHandler<string>? CurveRequested;

    private string? _clickedName;

    // The menu key has no mouse position, then the line with the cursor counts
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        OpenMenu(e.CursorLeft < 0 ? CaretIndex : GetCharacterIndexFromPoint(Mouse.GetPosition(this), snapToText: true));
        base.OnContextMenuOpening(e);
    }

    /// <summary>Prepares the menu for the line of a character.</summary>
    internal void OpenMenu(int character)
    {
        _clickedName = NameAt(character);
        miCurve.IsEnabled = _clickedName is not null;
        miCurve.Header    = _clickedName is null ? "Als Kurve anzeigen" : $"„{_clickedName.Replace("_", "__")}“ als Kurve anzeigen";
    }

    /// <summary>Name of the value in the line of a character, or null if it is no number and not TRUE or FALSE.</summary>
    internal string? NameAt(int character)
    {
        int line = character < 0 ? -1 : GetLineIndexFromCharacterIndex(character);
        return line >= 0 && LogLine.ReadValue(GetLineText(line), out var name, out _, out _) ? name.ToString() : null;
    }

    private void MiCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_clickedName is not null) CurveRequested?.Invoke(this, _clickedName);
    }
}
