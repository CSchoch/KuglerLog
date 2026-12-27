using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class DataDisplayWindow : Window
{
    private readonly DataDisplayViewModel _vm;

    public DataDisplayWindow(DataDisplayViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
    }

    public void ShowEntry(LogEntry entry) => _vm.Show(entry);

    /// <summary>The user wants to see the value with this name as a curve.</summary>
    public event EventHandler<string>? CurveRequested;

    private string? _clickedName;

    // The menu key has no mouse position, then the line with the cursor counts
    private void TbData_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        OpenMenu(e.CursorLeft < 0 ? tbData.CaretIndex
                                  : tbData.GetCharacterIndexFromPoint(Mouse.GetPosition(tbData), snapToText: true));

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
        int line = character < 0 ? -1 : tbData.GetLineIndexFromCharacterIndex(character);
        return line >= 0 && LogLine.ReadValue(tbData.GetLineText(line), out var name, out _, out _) ? name.ToString() : null;
    }

    private void MiCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_clickedName is not null) CurveRequested?.Invoke(this, _clickedName);
    }
}
