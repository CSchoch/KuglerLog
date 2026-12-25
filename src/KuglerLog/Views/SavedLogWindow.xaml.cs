using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KuglerLog.Models;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

/// <summary>Shows one or several saved log files. The recording in the main window goes on.</summary>
public partial class SavedLogWindow : Window
{
    private readonly SavedLogViewModel _vm = new();
    private DataDisplayWindow? _dataWindow;
    private TraceWindow? _traceWindow;

    /// <summary>Done when the files are open.</summary>
    internal Task Opened { get; }

    public SavedLogWindow(IReadOnlyList<string> paths)
    {
        InitializeComponent();
        DataContext = _vm;
        if (paths.Count == 1) ((GridView)lvLog.View).Columns.Remove(colFile);
        Closed += (_, _) => _vm.Dispose();
        Opened = _vm.OpenAsync(paths);
    }

    private void LvLog_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        const double border = 16, minimum = 100; // as in the main window
        double others = ((GridView)lvLog.View).Columns.Where(c => c != colText).Sum(c => c.Width);
        colText.Width = Math.Max(minimum, lvLog.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - border);
    }

    // ── Data window ───────────────────────────────────────────────────────────

    private void LvLog_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ShowData();

    private void LvLog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ShowData();
        e.Handled = true;
    }

    private void BtData_Click(object sender, RoutedEventArgs e)
    {
        lvLog.SelectedItem = ((FrameworkElement)sender).DataContext;
        ShowData();
    }

    private void ShowData()
    {
        if (lvLog.SelectedItem is not SavedLogRow { HasData: true } row) return;
        if (_dataWindow is null)
        {
            _dataWindow = new DataDisplayWindow(new DataDisplayViewModel()) { Owner = this, ShowActivated = false };
            _dataWindow.Closed += (_, _) => _dataWindow = null;
            _dataWindow.CurveRequested += (_, name) => ShowTrace(name);
            _dataWindow.Show();
        }
        _dataWindow.ShowEntry(row.Entry);
    }

    private void LvLog_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (lvLog.SelectedItem is not SavedLogRow row) return;
        _dataWindow?.ShowEntry(row.Entry);
        _traceWindow?.ShowRow(row.Row);
    }

    // ── Curves ────────────────────────────────────────────────────────────────

    private void BtTrace_Click(object sender, RoutedEventArgs e) => ShowTrace();

    private void ShowTrace(string? signal = null)
    {
        if (_traceWindow is null)
        {
            _traceWindow = new TraceWindow(async token => await _vm.ReadCurvesAsync(token), isLive: false, _vm.Bookmarks!) { Owner = this };
            _traceWindow.Closed += (_, _) => _traceWindow = null;
            _traceWindow.RowChosen += (_, row) => SelectRow(row);
            _traceWindow.Show();
        }
        _traceWindow.Activate();
        if (signal is not null) _traceWindow.ShowSignal(signal);
    }

    private void SelectRow(int row)
    {
        int index = _vm.IndexOf(row);
        if (index < 0)
        {
            _vm.StatusText = "Der Eintrag ist in der Liste nicht sichtbar. Filter und Suche prüfen.";
            return;
        }
        lvLog.SelectedIndex = index;
        lvLog.ScrollIntoView(_vm.Rows![index]);
    }
}
