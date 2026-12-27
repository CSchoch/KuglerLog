using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PLCScribe.Models;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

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
        _columns = new LogListColumns(lvLog, colText, _vm.Columns, _vm.FindFieldsAsync);
        _columns.FilterCompleted += () => _ = _vm.ApplyFilterAsync();
        _columns.LeftFilter      += FocusEntries;
        _columns.StarClicked     += EditBookmark;
        Closed += (_, _) => _vm.Dispose();
        Opened = _vm.OpenAsync(paths);
    }

    // ── Columns and their filters ─────────────────────────────────────────────

    private readonly LogListColumns _columns;
    internal LogListColumns Columns => _columns;

    private void ColumnMenu_Opened(object sender, RoutedEventArgs e) => _columns.FillMenu(columnMenu);

    private void LvLog_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (LogListColumns.IsInHeader(e.OriginalSource)) return;
        miFilterValue.IsEnabled = _columns.PrepareFilter(e);
        bool isMarked = SelectedPlace is { } place && _vm.Bookmarks.IsSet(place);
        miBookmark.IsEnabled        = lvLog.SelectedItem is not null;
        miBookmark.Header           = isMarked ? "Lesezeichen bearbeiten…" : "Lesezeichen setzen…";
        miDeleteBookmark.Visibility = isMarked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MiFilterValue_Click(object sender, RoutedEventArgs e) => _columns.FilterByValue();

    /// <summary>Gives the focus from a filter box to the selected entry.</summary>
    private void FocusEntries()
    {
        if (lvLog.SelectedIndex < 0 && lvLog.Items.Count > 0) lvLog.SelectedIndex = 0;
        if (lvLog.SelectedIndex < 0) return;
        lvLog.ScrollIntoView(lvLog.SelectedItem);
        lvLog.UpdateLayout();
        (lvLog.ItemContainerGenerator.ContainerFromIndex(lvLog.SelectedIndex) as ListViewItem)?.Focus();
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private BookmarkListWindow? _bookmarkWindow;

    private Bookmark? SelectedPlace => lvLog.SelectedItem is SavedLogRow row ? Bookmark.For(row.Entry, row.Path) : null;

    private void EditBookmark()
    {
        if (!bookmarkEditor.IsOpen && SelectedPlace is { } place) _columns.EditBookmark(bookmarkEditor, _vm.Bookmarks, place);
    }

    private void MiBookmark_Click(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, EditBookmark); // the closing menu would close it again

    private void MiDeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPlace is { } place && _vm.Bookmarks.Remove(place) is not "" and var error)
            _columns.EditBookmark(bookmarkEditor, _vm.Bookmarks, place, error);
    }

    // Later, because the closing window itself moves the focus
    private void BookmarkEditor_Closed(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusEntries);

    private void BtBookmarks_Click(object sender, RoutedEventArgs e)
    {
        if (_bookmarkWindow is null)
        {
            _bookmarkWindow = new BookmarkListWindow(_vm, showFiles: _vm.Log!.Files.Count > 1) { Owner = this };
            _bookmarkWindow.Closed += (_, _) => _bookmarkWindow = null;
            _bookmarkWindow.Chosen += bookmark => SelectIndex(_vm.IndexOf(bookmark));
            _bookmarkWindow.Show();
        }
        _bookmarkWindow.Activate();
    }

    /// <summary>Shows the entry of a bookmark from the main window.</summary>
    internal async Task GoToAsync(Bookmark bookmark)
    {
        await Opened;
        if (_vm.Log is not null) SelectIndex(_vm.IndexOf(bookmark));
    }

    /// <summary>True if this window can show the entry of a bookmark.</summary>
    internal bool Contains(Bookmark bookmark) => _vm.Contains(bookmark);

    // ── Search ────────────────────────────────────────────────────────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            tbSearch.Focus();
            tbSearch.SelectAll();
        }
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control) EditBookmark();
        else if (e.Key == Key.F3) _ = GoToMatchAsync(forward: Keyboard.Modifiers != ModifierKeys.Shift);
        else if (e.Key == Key.Enter && tbSearch.IsKeyboardFocused) _ = GoToMatchAsync(forward: true);
        else if (e.Key == Key.Escape && tbSearch.IsKeyboardFocused && _vm.SearchText != "")
        {
            _vm.SearchText = "";
            _ = _vm.ApplyFilterAsync();
        }
        else return;
        e.Handled = true;
    }

    private void BtNext_Click(object sender, RoutedEventArgs e) => _ = GoToMatchAsync(forward: true);
    private void BtPrevious_Click(object sender, RoutedEventArgs e) => _ = GoToMatchAsync(forward: false);

    private async Task GoToMatchAsync(bool forward)
    {
        if (_vm.SearchText == "")
        {
            tbSearch.Focus();
            return;
        }
        await _vm.CompleteFilterAsync();
        int index = _vm.FindMatch(lvLog.SelectedIndex, forward);
        if (index < 0) return; // the line below the list shows the number of matches
        lvLog.SelectedIndex = index;
        lvLog.ScrollIntoView(lvLog.SelectedItem);
    }

    // ── Data window ───────────────────────────────────────────────────────────

    private void LvLog_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!LogListColumns.IsInHeader(e.OriginalSource)) ShowData();
    }

    private void LvLog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || LogListColumns.IsInHeader(e.OriginalSource)) return;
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
            _traceWindow = new TraceWindow(async token => await _vm.ReadCurvesAsync(token), isLive: false, _vm.Bookmarks) { Owner = this };
            _traceWindow.Closed += (_, _) => _traceWindow = null;
            _traceWindow.RowChosen += (_, row) => SelectRow(row);
            _traceWindow.Show();
        }
        _traceWindow.Activate();
        if (signal is not null) _traceWindow.ShowSignal(signal);
    }

    private void SelectRow(int row) => SelectIndex(_vm.IndexOf(row));

    private void SelectIndex(int index)
    {
        if (index < 0)
        {
            _vm.StatusText = "Der Eintrag ist in der Liste nicht sichtbar. Filter und Suche prüfen.";
            return;
        }
        lvLog.SelectedIndex = index;
        lvLog.ScrollIntoView(_vm.Rows![index]);
    }
}
