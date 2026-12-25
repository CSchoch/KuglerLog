using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KuglerLog.Models;
using KuglerLog.ViewModels;

namespace KuglerLog.Views;

public partial class MainWindow : Window
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly MainViewModel _vm;
    private readonly Services.UsbDetectionService _usb = new();

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        _usb.UsbArrived += (_, d) => vm.OnUsbArrived(d);
        _usb.UsbRemoved += (_, d) => vm.OnUsbRemoved(d);

        vm.FilteredEntries.CollectionChanged += (_, e) =>
        {
            CountMissed(e);
            ScrollToNewest();
        };
        vm.IsListInUse = () => !FollowsNewest;

        _allColumns = ((GridView)lvLog.View).Columns.ToList();
        // Also when the user drags another column
        foreach (var column in _allColumns.Where(c => c != colText))
            ((System.ComponentModel.INotifyPropertyChanged)column).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GridViewColumn.ActualWidth)) FitTextColumn();
            };

        _jumpTimeout.Tick += (_, _) => JumpTo("");

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Hook WndProc for USB device change messages
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(_usb.WndProc);
        _ = _vm.FindUsbDriveAsync();
    }

    /// <summary>Warns before entries are lost that could not be written to the log file.</summary>
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        int unsaved = _vm.RetrySave();
        if (unsaved == 0) return;

        var answer = MessageBox.Show(this,
            $"Die Protokolldatei kann nicht geschrieben werden:\n{_vm.LogFilePath}\n\n" +
            $"{unsaved} Einträge sind nicht gespeichert und gehen beim Schließen verloren. Trotzdem schließen?",
            "Kugler Log", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        e.Cancel = answer != MessageBoxResult.Yes;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.Dispose();
    }

    // ── Follow new entries ────────────────────────────────────────────────────

    // As in the Delphi version, the list stays where it is while it has the keyboard focus, which
    // it gets when an entry is clicked. It follows again when another control or window gets the
    // focus. Scrolling up without a click (mouse wheel) stops it too, until the end is reached.
    private bool _scrolledUp;
    private bool _scrollPending;

    // The menus take the focus from the list while they are open, but still belong to it
    private bool _menuHoldsFocus;
    private bool _focusListOnReturn;
    private bool _focusIsNew; // the list got the focus without a click, and no key was pressed yet
    private bool _clicked;

    // A click puts the focus on the right entry itself, also with several selected entries
    private void LvLog_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _clicked    = true;
        _focusIsNew = false;
    }

    private bool ListHasFocus => lvLog.IsKeyboardFocusWithin || _menuHoldsFocus;

    private bool FollowsNewest => !_scrolledUp && !ListHasFocus;

    private void LvLog_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (lvLog.IsKeyboardFocusWithin)
        {
            _focusIsNew = !_clicked;
            return;
        }
        _clicked = false;
        if (lvLog.ContextMenu.IsOpen || columnMenu.IsOpen) _menuHoldsFocus = true;
        else _scrolledUp = false; // the next new entry scrolls to the end
    }

    private void ListMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (!_menuHoldsFocus) return;
        // Later, because the menu itself moves the focus when it closes. WPF would give it to the
        // window if a filter has replaced the entries meanwhile.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            FocusListIfFree();
            _menuHoldsFocus = false;
            if (!ListHasFocus) _scrolledUp = false;
        });
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        // The focus inside the window is remembered while another window is active
        _focusListOnReturn = FocusManager.GetFocusedElement(this) is Visual focused
                             && (focused == lvLog || lvLog.IsAncestorOf(focused));
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // The entry that had the focus may be scrolled out of view, then WPF can't restore it
        if (_focusListOnReturn) Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusListIfFree);
        _focusListOnReturn = false;
    }

    /// <summary>Gives the focus to the list, unless the user has already clicked something else.</summary>
    private void FocusListIfFree()
    {
        if (IsActive && Keyboard.FocusedElement is (null or Window)) lvLog.Focus();
    }

    private void LvLog_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _visibleRows = e.ViewportHeight;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight) HidePaused(); // the newest entry is visible
        if (e.ViewportHeightChange != 0)
        {
            ScrollToNewest(); // window resized
            return;
        }
        bool scrolledByUser = e.ExtentHeightChange == 0 || (e.ExtentHeightChange > 0 && e.VerticalChange < 0);
        if (scrolledByUser && e.VerticalChange != 0)
            _scrolledUp = e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 1;
    }

    /// <summary>Scrolls once after all pending changes, not for every single entry.</summary>
    private void ScrollToNewest()
    {
        if (!FollowsNewest || _scrollPending) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollPending = false;
            if (!FollowsNewest) return;
            HidePaused();
            if (lvLog.Items.Count > 0) lvLog.ScrollIntoView(lvLog.Items[^1]);
        });
    }

    // ── Bar that tells that the list has stopped following ────────────────────

    private int _missed; // new entries below the place where the user reads
    private double _visibleRows;
    private DateTime _firstMissed;

    private void CountMissed(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            if (FollowsNewest || _vm.FilteredEntries.Count <= _visibleRows) return;
            if (_missed++ == 0) _firstMissed = ((LogEntry)e.NewItems![0]!).Added;
        }
        else if (_missed > 0) // another filter, or the list was cleared
        {
            _missed = _vm.FilteredEntries.Count(entry => entry.Added >= _firstMissed);
        }
        else return;

        if (_missed == 0 || _vm.FilteredEntries.Count <= _visibleRows)
        {
            HidePaused();
            return;
        }
        string entries = _missed == 1 ? "1 neuer Eintrag" : $"{_missed.ToString("N0", German)} neue Einträge";
        tbPaused.Text = $"Anzeige angehalten, {entries}. Das Protokoll läuft weiter.";
        if (pausedBar.IsVisible) return;
        pausedBar.Visibility = Visibility.Visible;
        Announce(tbPaused); // only once, not for every entry
    }

    private void HidePaused()
    {
        _missed = 0;
        pausedBar.Visibility = Visibility.Collapsed;
    }

    private void BtNewest_Click(object sender, RoutedEventArgs e)
    {
        btNewest.Focus(); // the list doesn't follow while it has the focus
        _scrolledUp = false;
        ScrollToNewest();
    }

    // ── Shortcuts ─────────────────────────────────────────────────────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            tbSearch.Focus();
            tbSearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && tbSearch.IsKeyboardFocused && _vm.SearchText != "")
        {
            _vm.ClearSearch();
            e.Handled = true;
        }
    }

    /// <summary>Copies the selected rows as they are shown: visible columns, separated by tabs.</summary>
    private void CopySelectedRows()
    {
        if (lvLog.SelectedItems.Count == 0) return;
        var columns  = ((GridView)lvLog.View).Columns.Select(c => (string)c.Header).ToList();
        var selected = lvLog.SelectedItems.Cast<LogEntry>().ToHashSet(); // in the order of the clicks
        var lines    = _vm.FilteredEntries.Where(selected.Contains)
                          .Select(entry => string.Join('\t', columns.Select(c => CellText(entry, c))));
        try
        {
            Clipboard.SetDataObject(string.Join(Environment.NewLine, lines), copy: true);
            _vm.StatusText = selected.Count == 1 ? "1 Zeile kopiert" : $"{selected.Count.ToString("N0", German)} Zeilen kopiert";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _vm.StatusText = "Kopieren nicht möglich, ein anderes Programm verwendet gerade die Zwischenablage. Bitte erneut versuchen.";
        }
    }

    private static string CellText(LogEntry entry, string column) => column switch
    {
        "Hinzugefügt" => entry.AddedFormatted,
        "Zeit"        => entry.DeviceTimeFormatted,
        "Text"        => entry.Text.Replace('\t', ' '),
        "Daten"       => entry.Data.Trim().ReplaceLineEndings("; ").Replace('\t', ' '), // one line for each entry
        _             => entry.EntryTypeLabel
    };

    // ── Typing in the list jumps to an entry ──────────────────────────────────

    // Two seconds without a key start a new search text, as in the Delphi version
    private readonly DispatcherTimer _jumpTimeout = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _jumpText = "";

    private void LvLog_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        JumpTo(_jumpText + e.Text);
        e.Handled = true;
    }

    private void LvLog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            // The focus may be on the list or on another row, for example after a menu or a filter
            if (_focusIsNew || Keyboard.FocusedElement == lvLog) FocusSelectedEntry();
            _focusIsNew = false;
        }

        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopySelectedRows();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && lvLog.SelectedItem is LogEntry selected)
        {
            ShowData(selected);
            e.Handled = true;
            return;
        }

        if (_jumpText == "") return;
        if (e.Key == Key.Space) JumpTo(_jumpText + " "); // the list would select with it
        else if (e.Key == Key.Back) JumpTo(_jumpText[..^1]);
        else if (e.Key == Key.Escape) JumpTo("");
        else return;
        e.Handled = true;
    }

    private void JumpTo(string typed)
    {
        // The first character looks for the next entry, more characters may stay on the current one
        int start = lvLog.SelectedIndex + (_jumpText == "" ? 1 : 0);
        _jumpText = typed;
        _jumpTimeout.Stop();
        jumpBar.Visibility = typed == "" ? Visibility.Collapsed : Visibility.Visible;
        if (typed == "") return;
        _jumpTimeout.Start();

        int index = EntryJump.Find(_vm.FilteredEntries, typed, _vm.SearchScope, Math.Max(0, start));
        tbJump.Text = index >= 0 ? typed : $"{typed}  (nicht gefunden)";
        if (index < 0) return;
        lvLog.SelectedIndex = index;
        lvLog.UpdateLayout(); // the bar takes its space from the list
        FocusSelectedEntry();
    }

    /// <summary>Shows the selected entry and gives it the focus, so the arrow keys start from it.</summary>
    private void FocusSelectedEntry()
    {
        if (lvLog.SelectedIndex < 0) return;
        lvLog.ScrollIntoView(lvLog.SelectedItem);
        lvLog.UpdateLayout();
        (lvLog.ItemContainerGenerator.ContainerFromIndex(lvLog.SelectedIndex) as ListViewItem)?.Focus();
    }

    // ── Hide and show columns (right click on the header) ─────────────────────

    private readonly List<GridViewColumn> _allColumns;

    private void ColumnMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu    = (ContextMenu)sender;
        var visible = ((GridView)lvLog.View).Columns;
        menu.Items.Clear();
        foreach (var column in _allColumns)
        {
            bool isVisible = visible.Contains(column);
            var item = new MenuItem
            {
                Header    = column.Header,
                IsChecked = isVisible,
                IsEnabled = !isVisible || visible.Count > 1 // one column has to stay
            };
            item.Click += (_, _) => ToggleColumn(column);
            menu.Items.Add(item);
        }
    }

    private void ToggleColumn(GridViewColumn column)
    {
        var visible = ((GridView)lvLog.View).Columns;
        if (!visible.Remove(column))
        {
            // Back to its place: behind the nearest visible column that comes before it
            int position = 0;
            foreach (var before in _allColumns.TakeWhile(c => c != column))
                position = Math.Max(position, visible.IndexOf(before) + 1);
            visible.Insert(position, column);
        }
        FitTextColumn();
    }

    // ── Column width ──────────────────────────────────────────────────────────

    private void LvLog_SizeChanged(object sender, SizeChangedEventArgs e) => FitTextColumn();

    /// <summary>Gives the "Text" column the width that the other columns leave.</summary>
    private void FitTextColumn()
    {
        const double border = 16, minimum = 100; // frame of the list and left edge of the rows
        double others = ((GridView)lvLog.View).Columns.Where(c => c != colText).Sum(c => c.ActualWidth);
        double free = lvLog.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - border;
        colText.Width = Math.Max(minimum, free);
    }

    // ── Data window: double-click, Enter or the link in the "Daten" column ───

    private DataDisplayWindow? _dataWindow; // stays open next to the main window

    private void LvLog_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (lvLog.SelectedItem is LogEntry entry) ShowData(entry);
    }

    private void BtData_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not LogEntry entry) return;
        lvLog.SelectedItem = entry; // the button takes the click that would select the row
        FocusSelectedEntry();
        ShowData(entry);
    }

    private void ShowData(LogEntry entry)
    {
        if (_dataWindow is null)
        {
            if (!entry.HasData) return;
            _dataWindow = new DataDisplayWindow(new DataDisplayViewModel())
            {
                Owner         = this,
                ShowActivated = false // the arrow keys stay in the list and show the next entries
            };
            _dataWindow.Closed += (_, _) => _dataWindow = null;
            _dataWindow.CurveRequested += (_, name) => ShowTrace(name);
            _dataWindow.Show();
        }
        _dataWindow.ShowEntry(entry);
    }

    /// <summary>While the data window is open, it follows the selection.</summary>
    private void LvLog_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || e.AddedItems[^1] is not LogEntry entry) return;
        _dataWindow?.ShowEntry(entry);
        if (_traceWindow is not null && _traceEntries.IndexOf(entry) is var row and >= 0) _traceWindow.ShowRow(row);
    }

    // ── Curves of the entries in the list ─────────────────────────────────────

    private TraceWindow? _traceWindow;
    private List<LogEntry> _traceEntries = []; // that the curves were made from

    private void MiTrace_Click(object sender, RoutedEventArgs e) => ShowTrace();

    private void ShowTrace(string? signal = null)
    {
        if (_traceWindow is null)
        {
            _traceWindow = new TraceWindow(ReadCurves, isLive: true, _vm.Bookmarks) { Owner = this };
            _traceWindow.Closed += (_, _) => _traceWindow = null;
            _traceWindow.RowChosen += (_, row) => SelectEntry(_traceEntries[row]);
            _traceWindow.Show();
        }
        _traceWindow.Activate();
        if (signal is not null) _traceWindow.ShowSignal(signal);
    }

    /// <summary>Makes the curves in the background. Returns null if nothing has changed.</summary>
    private async Task<TraceData?> ReadCurves(CancellationToken token)
    {
        var entries = _vm.GetEntries();
        if (_traceEntries.Count == entries.Count && (entries.Count == 0 || _traceEntries[^1] == entries[^1])) return null;
        var data = await Task.Run(() => TraceData.Build(new ListRows(entries), token), token);
        _traceEntries = entries;
        return data;
    }

    private void SelectEntry(LogEntry entry)
    {
        int index = _vm.FilteredEntries.IndexOf(entry);
        if (index < 0)
        {
            _vm.StatusText = "Der Eintrag ist in der Liste nicht sichtbar. Filter und Suche prüfen.";
            return;
        }
        lvLog.SelectedIndex = index;
        lvLog.ScrollIntoView(entry);
        _scrolledUp = true; // stays there although new entries arrive
    }

    // ── Saved logs ────────────────────────────────────────────────────────────

    private void MiOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter      = "Log Dateien (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
            Title       = "Protokolle öffnen",
            Multiselect = true
        };
        string? dir = System.IO.Path.GetDirectoryName(_vm.LogFilePath);
        if (System.IO.Directory.Exists(dir)) ofd.InitialDirectory = dir;
        if (ofd.ShowDialog(this) != true) return;
        // Without an owner, so that it can lie behind the main window
        new SavedLogWindow(ofd.FileNames).Show();
    }

    // ── Log file ──────────────────────────────────────────────────────────────

    private void BtLogFile_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Filter          = "Log Dateien (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
            DefaultExt      = ".txt",
            Title           = "Logdatei auswählen",
            OverwritePrompt = false // an existing file is continued, not overwritten
        };
        string? dir = System.IO.Path.GetDirectoryName(_vm.LogFilePath);
        if (System.IO.Directory.Exists(dir))
        {
            sfd.InitialDirectory = dir;
            sfd.FileName = System.IO.Path.GetFileName(_vm.LogFilePath);
        }
        if (sfd.ShowDialog(this) == true) _vm.LogFilePath = sfd.FileName;
    }

    /// <summary>Tells a screen reader that a text with LiveSetting has changed; WPF doesn't do it itself.</summary>
    private void LiveText_TargetUpdated(object? sender, DataTransferEventArgs e) => Announce((UIElement)e.TargetObject);

    private static void Announce(UIElement text)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        UIElementAutomationPeer.CreatePeerForElement(text)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // ── Toolbar buttons ───────────────────────────────────────────────────────

    private void BtClear_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ListCount == 0) return;
        int visible = _vm.FilteredEntries.Count, hidden = _vm.ListCount - visible;
        string entries = visible.ToString("N0", German) + (visible == 1 ? " Eintrag" : " Einträge");
        if (hidden > 0) entries += $" und {hidden.ToString("N0", German)} ausgeblendete";
        var answer = MessageBox.Show(this,
            $"{entries} aus der Liste entfernen?\n\nIn der Protokolldatei bleibt alles gespeichert.",
            "Liste leeren", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK) _vm.ClearList();
    }

    private void BtExtras_Click(object sender, RoutedEventArgs e)
    {
        extrasMenu.PlacementTarget = btExtras;
        extrasMenu.IsOpen = true;
    }

    // ── Context menu handlers ─────────────────────────────────────────────────

    private static readonly int[] ListRowChoices = [1_000, 5_000, 20_000, 50_000, 100_000, 500_000];

    private void MiListRows_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        miListRows.Items.Clear();
        // The current number may be another one, given by -RowCount
        foreach (int rows in ListRowChoices.Append(_vm.ListRows).Distinct().Order())
        {
            var item = new MenuItem { Header = rows.ToString("N0", German), IsChecked = rows == _vm.ListRows };
            item.Click += (_, _) => _vm.SetListRows(rows);
            miListRows.Items.Add(item);
        }
    }

    private void MiDecoder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DecoderEditorWindow(_vm) { Owner = this };
        dlg.ShowDialog();
    }

    private void MiImport_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter      = "XML Dateien (*.xml)|*.xml|Alle Dateien (*.*)|*.*",
            Title       = "Import",
            Multiselect = true
        };
        if (ofd.ShowDialog(this) != true) return;
        _ = _vm.ImportXmlAsync(ofd.FileNames);
    }
}
