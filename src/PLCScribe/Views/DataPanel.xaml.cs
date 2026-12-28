using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Models;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

/// <summary>
/// Shows the data of the selected entry below the list, or in a window of its own. It is in a row
/// of a grid and gives the space back to the list while it is closed.
/// </summary>
public partial class DataPanel : UserControl
{
    private readonly DataDisplayViewModel _vm = new();
    private DataDisplayWindow? _window; // stays open next to the list
    private GridLength _height = new(1, GridUnitType.Star);

    public DataPanel()
    {
        InitializeComponent();
        DataContext = _vm;
        tbData.CurveRequested += (_, name) => CurveRequested?.Invoke(this, name);
    }

    /// <summary>The user wants to see the value with this name as a curve.</summary>
    public event EventHandler<string>? CurveRequested;

    /// <summary>The user has closed the panel, and the focus has to go somewhere else.</summary>
    public event EventHandler? Closed;

    private bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>Shows the data of an entry. Opens the panel, unless the data are shown somewhere already.</summary>
    public void Open(LogEntry entry)
    {
        if (!IsOpen && _window is null)
        {
            if (!entry.HasData) return;
            SetOpen(true);
        }
        _vm.Show(entry);
    }

    /// <summary>Shows another entry if the panel or the window is open.</summary>
    public void Follow(LogEntry entry)
    {
        if (IsOpen || _window is not null) _vm.Show(entry);
    }

    private void SetOpen(bool isOpen)
    {
        var row = ((Grid)Parent).RowDefinitions[Grid.GetRow(this)];
        if (!isOpen) _height = row.Height; // the user may have moved the line above
        Visibility    = isOpen ? Visibility.Visible : Visibility.Collapsed;
        row.Height    = isOpen ? _height : new GridLength(0);
        row.MinHeight = isOpen ? 70 : 0;
    }

    private void BtClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Close()
    {
        SetOpen(false);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }

    /// <summary>Moves the data from the panel to a window. After closing it, the panel is used again.</summary>
    private void BtWindow_Click(object sender, RoutedEventArgs e)
    {
        _window = new DataDisplayWindow(_vm)
        {
            Owner         = Window.GetWindow(this),
            ShowActivated = false // the arrow keys stay in the list and show the next entries
        };
        _window.Closed += (_, _) => _window = null;
        _window.tbData.CurveRequested += (_, name) => CurveRequested?.Invoke(this, name);
        _window.Show();
        Close();
    }
}
