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
using PLCScribe.Models;
using PLCScribe.ViewModels;

namespace PLCScribe.Views;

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

        _columns = new LogListColumns(lvLog, colText, vm.Columns, () => Task.FromResult(vm.FieldNames));
        _columns.FilterCompleted += () => _ = vm.ApplyFilterAsync();
        _columns.LeftFilter      += FocusEntries;
        _columns.StarClicked     += EditBookmark;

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

    /// <summary>Warns before changes in the decoder are lost, or entries that could not be written to the log file.</summary>
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!MayLoseDecoder())
        {
            e.Cancel = true;
            return;
        }
        int unsaved = _vm.RetrySave();
        if (unsaved == 0) return;

        var answer = MessageBox.Show(this,
            $"Die Protokolldatei kann nicht geschrieben werden:\n{_vm.LogFilePath}\n\n" +
            $"{unsaved} Einträge sind nicht gespeichert und gehen beim Schließen verloren. Trotzdem schließen?",
            "PLCScribe", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        e.Cancel = answer != MessageBoxResult.Yes;
    }

    // ── Last session ──────────────────────────────────────────────────────────

    /// <summary>Looks like the last session: address, filters, columns and place of the window.</summary>
    public void Restore(Services.SessionSettings session)
    {
        _columns.Restore(session.Columns);
        if (session.Window is not { } place) return;
        Width  = place.Width;
        Height = place.Height;
        // The screen may be gone
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                               SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (screens.Contains(place.Left + 50, place.Top) && screens.Contains(place.Left + 150, place.Top + 100))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (place.Left, place.Top);
        }
        if (place.IsMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Notes everything for the next session. Only while the window is still there.</summary>
    public void SaveTo(Services.SessionSettings session)
    {
        _vm.SaveTo(session);
        session.Columns = _columns.Save();
        var place = RestoreBounds; // without being minimized or maximized
        session.Window = new(place.Left, place.Top, place.Width, place.Height, WindowState == WindowState.Maximized);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _decoderEditor?.Close();
        _vm.Dispose();
    }

    // ── Follow new entries ────────────────────────────────────────────────────

    // The list stops as soon as the user reads in it: a click on an entry, moving to one with the
    // keyboard, or scrolling up. Only "Zu den neuesten" lets it follow the new entries again.
    private bool _stopped;
    private bool _scrollPending;

    private bool FollowsNewest => !_stopped;

    private void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        ShowFollowState();
        Announce(tbFollow);
    }

    // The menus take the focus from the list while they are open
    private bool _menuHoldsFocus;
    private bool _focusListOnReturn;
    private bool _focusIsNew; // the list got the focus without a click, and no key was pressed yet
    private bool _clicked;

    private void LvLog_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A click puts the focus on the right entry itself, also with several selected entries
        _clicked    = true;
        _focusIsNew = false;

        // Also for an entry that is selected already. A marked search text is not a control itself.
        var clicked = e.OriginalSource as DependencyObject;
        while (clicked is FrameworkContentElement part) clicked = part.Parent;
        if (clicked is not null && ItemsControl.ContainerFromElement(lvLog, clicked) is ListViewItem) Stop();
    }

    private void LvLog_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (lvLog.IsKeyboardFocusWithin)
        {
            _focusIsNew = !_clicked;
            return;
        }
        _clicked = false;
        if (lvLog.ContextMenu.IsOpen || columnMenu.IsOpen) _menuHoldsFocus = true;
    }

    private void ListMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (!_menuHoldsFocus) return;
        _menuHoldsFocus = false;
        // Later, because the menu itself moves the focus when it closes. WPF would give it to the
        // window if a filter has replaced the entries meanwhile.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusListIfFree);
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
        if (e.OriginalSource is not ScrollViewer { TemplatedParent: ListView }) return; // a filter box scrolls its text
        _visibleRows = e.ViewportHeight;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight) ClearMissed(); // the newest entry is visible
        if (e.ViewportHeightChange != 0)
        {
            ScrollToNewest(); // window resized
            return;
        }
        // The program itself only scrolls down, or up when the list has become shorter
        if (e.VerticalChange < 0 && e.ExtentHeightChange >= 0
            && e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 1) Stop();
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
            if (lvLog.Items.Count > 0) lvLog.ScrollIntoView(lvLog.Items[^1]);
        });
    }

    // ── Line below the list: does it follow the new entries? ──────────────────

    private int _missed; // entries that arrived below the place where the user reads
    private double _visibleRows;
    private DateTime _firstMissed;

    private void CountMissed(NotifyCollectionChangedEventArgs e)
    {
        bool allVisible = _vm.FilteredEntries.Count <= _visibleRows;
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            if (FollowsNewest || allVisible) return;
            if (_missed++ == 0) _firstMissed = ((LogEntry)e.NewItems![0]!).Added;
        }
        else if (_missed > 0) // another filter, or the list was cleared
        {
            _missed = allVisible ? 0 : _vm.FilteredEntries.Count(entry => entry.Added >= _firstMissed);
        }
        else return;
        ShowFollowState();
    }

    private void ClearMissed()
    {
        if (_missed == 0) return;
        _missed = 0;
        ShowFollowState();
    }

    // The line is always there. If it appeared with the first click, it would cover the last entry.
    private void ShowFollowState()
    {
        string entries = _missed switch
        {
            0 => "",
            1 => ", 1 neuer Eintrag",
            _ => $", {_missed.ToString("N0", German)} neue Einträge"
        };
        tbFollow.Text       = _stopped ? $"Anzeige angehalten{entries}. Das Protokoll läuft weiter." : "Anzeige folgt den neuesten Einträgen.";
        btNewest.Visibility = _stopped ? Visibility.Visible : Visibility.Hidden;
    }

    private void BtNewest_Click(object sender, RoutedEventArgs e)
    {
        _stopped = false;
        _missed  = 0;
        ShowFollowState();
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
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            EditBookmark();
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            GoToMatch(forward: Keyboard.Modifiers != ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && tbSearch.IsKeyboardFocused)
        {
            GoToMatch(forward: true);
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
        var columns  = _columns.VisibleColumns.ToList();
        var selected = lvLog.SelectedItems.Cast<LogEntry>().ToHashSet(); // in the order of the clicks
        var lines    = _vm.FilteredEntries.Where(selected.Contains)
                          .Select(entry => string.Join('\t', columns.Select(c => c.CellText(entry).Replace('\t', ' '))));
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

    // ── Typing in the list jumps to an entry ──────────────────────────────────

    // Two seconds without a key start a new search text, as in the Delphi version
    private readonly DispatcherTimer _jumpTimeout = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _jumpText = "";

    private void LvLog_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (LogListColumns.IsInHeader(e.OriginalSource)) return;
        if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        JumpTo(_jumpText + e.Text);
        e.Handled = true;
    }

    private void LvLog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (LogListColumns.IsInHeader(e.OriginalSource)) return;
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

        int index = EntryJump.Find(_vm.FilteredEntries, typed, Math.Max(0, start));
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

    // ── Columns and their filters ─────────────────────────────────────────────

    private readonly LogListColumns _columns;
    internal LogListColumns Columns => _columns;

    private void ColumnMenu_Opened(object sender, RoutedEventArgs e) => _columns.FillMenu(columnMenu);

    private void MiColumns_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource == miColumns) _columns.FillMenu(miColumns); // not for the submenu in it
    }

    private void LvLog_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (LogListColumns.IsInHeader(e.OriginalSource)) return;
        miFilterValue.IsEnabled = _columns.PrepareFilter(e);
        bool isMarked = lvLog.SelectedItem is LogEntry entry && _vm.Marks.Find(entry) is not null;
        miBookmark.IsEnabled        = lvLog.SelectedItem is not null;
        miBookmark.Header           = isMarked ? "Lesezeichen bearbeiten…" : "Lesezeichen setzen…";
        miDeleteBookmark.Visibility = isMarked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MiFilterValue_Click(object sender, RoutedEventArgs e) => _columns.FilterByValue();

    /// <summary>Gives the focus from a filter box to the selected entry.</summary>
    private void FocusEntries()
    {
        if (lvLog.SelectedIndex < 0 && lvLog.Items.Count > 0) lvLog.SelectedIndex = lvLog.Items.Count - 1; // the newest one
        FocusSelectedEntry();
    }

    // ── Next and previous match ───────────────────────────────────────────────

    private void BtNext_Click(object sender, RoutedEventArgs e) => GoToMatch(forward: true);
    private void BtPrevious_Click(object sender, RoutedEventArgs e) => GoToMatch(forward: false);

    private void GoToMatch(bool forward)
    {
        if (_vm.SearchText == "")
        {
            tbSearch.Focus();
            return;
        }
        int index = _vm.FindMatch(lvLog.SelectedIndex, forward);
        _vm.StatusText = index < 0 ? $"„{_vm.SearchText}“ nicht gefunden" : "";
        if (index < 0) return;
        lvLog.SelectedIndex = index;
        lvLog.ScrollIntoView(lvLog.SelectedItem);
        Stop(); // also if the entry was selected already
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private BookmarkListWindow? _bookmarkWindow;
    private SavedLogWindow? _bookmarkLog; // shows entries that are not in the list any more
    private string _bookmarkLogPath = "";

    private void EditBookmark()
    {
        if (bookmarkEditor.IsOpen) return;
        if (lvLog.SelectedItem is not LogEntry entry) _vm.StatusText = "Zuerst einen Eintrag auswählen.";
        else if (entry.RawBytes is not null) _vm.StatusText = "Kein Lesezeichen möglich, denn Rohdaten stehen nicht in der Protokolldatei.";
        else
        {
            Stop(); // the list must not move below the editor
            _columns.EditBookmark(bookmarkEditor, _vm.Bookmarks, Bookmark.For(entry));
        }
    }

    private void MiBookmark_Click(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, EditBookmark); // the closing menu would close it again

    private void MiDeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (lvLog.SelectedItem is LogEntry entry && _vm.Bookmarks.Remove(Bookmark.For(entry)) is not "" and var error)
            _columns.EditBookmark(bookmarkEditor, _vm.Bookmarks, Bookmark.For(entry), error);
    }

    // Later, because the closing window itself moves the focus
    private void BookmarkEditor_Closed(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusListIfFree);

    private void MiBookmarks_Click(object sender, RoutedEventArgs e)
    {
        if (_bookmarkWindow is null)
        {
            _bookmarkWindow = new BookmarkListWindow(_vm, showFiles: false) { Owner = this };
            _bookmarkWindow.Closed += (_, _) => _bookmarkWindow = null;
            _bookmarkWindow.Chosen += GoTo;
            _bookmarkWindow.Show();
        }
        _bookmarkWindow.Activate();
    }

    /// <summary>Shows the entry of a bookmark in the list, or in its log file if it has left the list.</summary>
    private void GoTo(Bookmark bookmark)
    {
        if (_vm.FindEntry(bookmark) is { } entry) SelectEntry(entry);
        else if (_vm.FindLogFile(bookmark) is not { } path) _vm.StatusText = "Die Protokolldatei mit diesem Eintrag ist nicht mehr vorhanden.";
        else
        {
            // Opened again if the entry was written after opening
            if (_bookmarkLog is null || _bookmarkLogPath != path || !_bookmarkLog.Contains(bookmark))
            {
                var window = _bookmarkLog = new SavedLogWindow([path]);
                _bookmarkLogPath = path;
                window.Closed += (_, _) =>
                {
                    if (_bookmarkLog == window) _bookmarkLog = null;
                };
                window.Show();
            }
            _bookmarkLog.Activate();
            _ = _bookmarkLog.GoToAsync(bookmark);
        }
    }

    // ── Data below the list: double-click, Enter or the link in the "Daten" column ───

    private void LvLog_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!LogListColumns.IsInHeader(e.OriginalSource) && lvLog.SelectedItem is LogEntry entry) ShowData(entry);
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
        dataPanel.Open(entry);
        lvLog.UpdateLayout(); // the panel takes its space from the list
        lvLog.ScrollIntoView(entry);
    }

    private void DataPanel_CurveRequested(object? sender, string name) => ShowTrace(name);

    private void DataPanel_Closed(object? sender, EventArgs e) => FocusEntries();

    /// <summary>While the data are shown, they follow the selection.</summary>
    private void LvLog_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || e.AddedItems[^1] is not LogEntry entry) return;
        Stop();
        dataPanel.Follow(entry);
        if (_traceWindow is not null && _traceEntries.IndexOf(entry) is var row and >= 0) _traceWindow.ShowRow(row);
    }

    // ── Curves of the entries in the list ─────────────────────────────────────

    private TraceWindow? _traceWindow;
    private List<LogEntry> _traceEntries = []; // that the curves were made from
    private List<TraceSamples> _traceSamples = [];

    private void MiTrace_Click(object sender, RoutedEventArgs e) => ShowTrace();

    private void ShowTrace(string? signal = null)
    {
        if (_traceWindow is null)
        {
            (_traceEntries, _traceSamples) = ([], []); // the new window has no curves yet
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
        var samples = _vm.GetSamples();
        if (IsSame(_traceEntries, entries) && IsSame(_traceSamples, samples)) return null;
        var data = await Task.Run(() => TraceData.Build(new ListRows(entries, samples), token), token);
        (_traceEntries, _traceSamples) = (entries, samples);
        return data;
    }

    private static bool IsSame<T>(List<T> old, List<T> now) where T : class =>
        old.Count == now.Count && (now.Count == 0 || ReferenceEquals(old[^1], now[^1]));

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
        Stop(); // also if the entry was selected already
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

    private void MiLogFile_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Filter          = "Log Dateien (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
            DefaultExt      = ".txt",
            Title           = "Protokolldatei auswählen",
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
        foreach (MenuItem item in miLook.Items) item.IsChecked = (Services.Look)item.Tag == _vm.Look;
        extrasMenu.PlacementTarget = btExtras;
        extrasMenu.IsOpen = true;
    }

    private void MiStart_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowStart(this);

    // ── Last addresses ────────────────────────────────────────────────────────

    private void BtAddresses_Click(object sender, RoutedEventArgs e) => ShowAddresses();

    private void TbIp_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down) return;
        ShowAddresses();
        e.Handled = true;
    }

    private void ShowAddresses()
    {
        addressMenu.Items.Clear();
        foreach (string address in Services.AppSettings.Load().Addresses)
        {
            var item = new MenuItem { Header = address };
            item.Click += (_, _) => _vm.UseAddress(address);
            addressMenu.Items.Add(item);
        }
        if (addressMenu.Items.Count == 0) addressMenu.Items.Add(new MenuItem { Header = "Noch keine Adressen", IsEnabled = false });
        addressMenu.PlacementTarget = tbIp;
        addressMenu.IsOpen = true;
    }

    private void MiLook_Click(object sender, RoutedEventArgs e)
    {
        var look = (Services.Look)((MenuItem)sender).Tag;
        App.SetLook(look);
        _vm.SetLook(look);
        // The list gets a new scroll bar and would start at the oldest entry
        if (lvLog.SelectedItem is { } selected) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => lvLog.ScrollIntoView(selected));
    }

    // ── Context menu handlers ─────────────────────────────────────────────────

    private static readonly int[] ListRowChoices = [1_000, 5_000, 20_000, 50_000, 100_000, 500_000];

    private void MiListRows_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        miListRows.Items.Clear();
        // The current number may be another one, given by -RowCount
        foreach (int rows in ListRowChoices.Append(_vm.ListRows).Distinct().Order())
        {
            var item = new MenuItem { Header = rows.ToString("N0", German), IsCheckable = true, IsChecked = rows == _vm.ListRows };
            item.Click += (_, _) => _vm.SetListRows(rows);
            miListRows.Items.Add(item);
        }
    }

    private DecoderEditorWindow? _decoderEditor;

    private void MiDecoder_Click(object sender, RoutedEventArgs e) => ShowDecoderEditor();

    private void ShowDecoderEditor()
    {
        if (_decoderEditor is null)
        {
            // Without an owner, so that it can lie behind the main window
            _decoderEditor = new DecoderEditorWindow(_vm);
            _decoderEditor.Closed += (_, _) => _decoderEditor = null;
            _decoderEditor.Show();
        }
        _decoderEditor.Activate();
    }

    /// <summary>Asks if the decoder has changes that are not saved. Shows them if the user wants to keep them.</summary>
    private bool MayLoseDecoder()
    {
        if ((_decoderEditor?.Draft ?? _vm.DecoderDraft) is not { IsChanged: true }) return true;
        var answer = MessageBox.Show(this,
            "Die Änderungen im Decoder sind nicht gespeichert und gehen beim Schließen verloren. Trotzdem schließen?",
            "PLCScribe", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) return true;
        ShowDecoderEditor();
        return false;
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
