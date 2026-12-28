using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.ViewModels;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests.Views;

public sealed class MainWindowTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _log;

    public MainWindowTests() => _log = _folder.File("Log.txt");

    public void Dispose() => _folder.Dispose();

    private Task Test(Func<MainWindow, MainViewModel, Task> test) => Ui.Run(async () =>
    {
        var vm = new MainViewModel { LogFilePath = _log };
        var window = new MainWindow(vm);
        window.Show();
        window.Activate();
        await Ui.Idle();
        await test(window, vm);
        Ui.Close(window);
    });

    private static async Task AddMessages(MainViewModel vm, int count, string text = "Nr.")
    {
        for (int i = 1; i <= count; i++) vm.AddMessage($"{text} {i}", false);
        await Ui.Idle();
    }

    private static ScrollViewer Scroller(MainWindow window) => Ui.Find<ScrollViewer>(window.lvLog);

    private static bool IsAtEnd(MainWindow window)
    {
        var scroller = Scroller(window);
        return scroller.VerticalOffset + scroller.ViewportHeight >= scroller.ExtentHeight - 1;
    }

    // ── List follows new entries ──────────────────────────────────────────────

    [Fact]
    public Task List_follows_new_entries_until_the_user_scrolls_up() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        Assert.True(IsAtEnd(window));

        Scroller(window).ScrollToVerticalOffset(10);
        await Ui.Idle();
        await AddMessages(vm, 5);
        Assert.Equal(10, Scroller(window).VerticalOffset);
        Assert.True(vm.IsListInUse());

        Scroller(window).ScrollToEnd(); // only the button starts it again
        await Ui.Idle();
        await AddMessages(vm, 5);
        Assert.False(IsAtEnd(window));

        Ui.Click(window.btNewest);
        await Ui.Idle();
        Assert.True(IsAtEnd(window));
        Assert.False(vm.IsListInUse());
        window.Height += 100;
        await Ui.Idle();
        Assert.True(IsAtEnd(window));
    });

    [Fact]
    public Task Clicked_entry_stops_the_list_until_the_button_is_clicked() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        window.lvLog.Focus(); // the focus alone doesn't stop it
        await AddMessages(vm, 1);
        Assert.True(IsAtEnd(window));

        window.lvLog.SelectedIndex = 200;
        await AddMessages(vm, 50);
        Assert.False(IsAtEnd(window));
        window.tbSearch.Focus();
        await AddMessages(vm, 1);
        Assert.False(IsAtEnd(window));

        Ui.Click(window.btNewest);
        await Ui.Idle();
        Assert.True(IsAtEnd(window));

        // A click on the same entry again stops it too, also on a marked search text in it
        window.lvLog.ScrollIntoView(vm.FilteredEntries[^1]);
        vm.HighlightText = "Nr.";
        await Ui.Idle();
        var text = Ui.Find<TextBlock>(window.lvLog, t => t.Inlines.Count > 1);
        text.Inlines.FirstInline.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Assert.True(vm.IsListInUse());
    });

    [Fact]
    public Task Date_and_filter_dont_stop_the_list() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        vm.ShowDate = true;
        await Wait.Until(() => vm.FilteredEntries[0].AddedFormatted.Length == 23, "date");
        await Ui.Idle();
        vm.SearchText = "Nr. 1";
        await Wait.Until(() => vm.FilteredEntries.Count == 111, "search");
        await Ui.Idle();
        vm.ClearSearch();
        await Wait.Until(() => vm.FilteredEntries.Count == 200, "all entries");
        await AddMessages(vm, 1);
        Assert.False(vm.IsListInUse());
        Assert.True(IsAtEnd(window));
    });

    [Fact]
    public Task Menu_gives_the_focus_back_to_the_list() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        window.lvLog.Focus();
        var menu = window.lvLog.ContextMenu!;
        menu.PlacementTarget = window.lvLog;
        menu.IsOpen = true;
        await Wait.Until(() => menu.IsKeyboardFocusWithin, "focus in the menu");
        menu.IsOpen = false;
        await Wait.Until(() => window.lvLog.IsKeyboardFocusWithin, "focus in the list");

        // Without the focus in the list, closing the menu changes nothing
        window.tbSearch.Focus();
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
        await Ui.Idle();
        Assert.True(window.tbSearch.IsKeyboardFocused);
    });

    [Fact]
    public Task List_gets_the_focus_back_when_the_window_is_active_again() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 5);
        window.lvLog.SelectedIndex = 0;
        ((ListViewItem)window.lvLog.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
        var other = new Window { Width = 200, Height = 100 };
        other.Show();
        other.Activate();
        await Wait.Until(() => !window.IsActive, "other window");
        vm.ClearList(); // the entry with the focus is gone
        window.Activate();
        await Wait.Until(() => window.IsActive, "main window");
        await Wait.Until(() => window.lvLog.IsKeyboardFocusWithin, "focus in the list");
        other.Close();
    });

    // ── Line that tells whether the list follows ──────────────────────────────

    [Fact]
    public Task Line_counts_new_entries_while_the_list_is_stopped() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        Assert.Equal("Anzeige folgt den neuesten Einträgen.", window.tbFollow.Text);
        Assert.False(window.btNewest.IsVisible);

        Scroller(window).ScrollToVerticalOffset(10);
        await Ui.Idle();
        Assert.Equal("Anzeige angehalten. Das Protokoll läuft weiter.", window.tbFollow.Text);
        Assert.True(window.btNewest.IsVisible);
        await AddMessages(vm, 1, "neu");
        Assert.Equal("Anzeige angehalten, 1 neuer Eintrag. Das Protokoll läuft weiter.", window.tbFollow.Text);
        await AddMessages(vm, 3, "neu");
        Assert.StartsWith("Anzeige angehalten, 4 neue Einträge.", window.tbFollow.Text);
        Assert.Equal(10, Scroller(window).VerticalOffset);

        Scroller(window).ScrollToEnd(); // now they are visible, but the list stays stopped
        await Ui.Idle();
        Assert.Equal("Anzeige angehalten. Das Protokoll läuft weiter.", window.tbFollow.Text);

        Ui.Click(window.btNewest);
        await AddMessages(vm, 1);
        Assert.True(IsAtEnd(window));
        Assert.Equal("Anzeige folgt den neuesten Einträgen.", window.tbFollow.Text);
        Assert.False(window.btNewest.IsVisible);
    });

    [Fact]
    public Task Line_counts_again_after_a_filter() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        Scroller(window).ScrollToVerticalOffset(10); // so far up that the filter doesn't move the list to its end
        await Ui.Idle();
        await Task.Delay(20); // the new entries get a later time
        await AddMessages(vm, 2, "neu");
        await AddMessages(vm, 100, "anders");
        Assert.Contains("102 neue", window.tbFollow.Text);
        vm.SearchText = "anders";
        await Wait.Until(() => window.tbFollow.Text.Contains("100 neue"), "smaller number");

        // While all entries fit into the window, nothing is missed
        vm.SearchText = "neu";
        await Wait.Until(() => vm.FilteredEntries.Count == 2, "search");
        await AddMessages(vm, 1, "neu");
        Assert.StartsWith("Anzeige angehalten.", window.tbFollow.Text);
    });

    // ── Shortcuts ─────────────────────────────────────────────────────────────

    [Fact]
    public Task Ctrl_f_goes_to_the_search_and_escape_empties_it() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 3);
        window.tbSearch.Text = "Nr. 2";
        await Wait.Until(() => vm.FilteredEntries.Count == 1, "search");
        window.lvLog.Focus();
        Assert.False(Ui.Press(window.lvLog, Key.F));
        Ui.WithCtrl(() => Assert.True(Ui.Press(window.lvLog, Key.F)));
        Assert.True(window.tbSearch.IsKeyboardFocused);
        Assert.Equal("Nr. 2", window.tbSearch.SelectedText);

        Assert.True(Ui.Press(window.tbSearch, Key.Escape));
        Assert.Equal("", window.tbSearch.Text);
        await Wait.Until(() => vm.FilteredEntries.Count == 3, "all entries");
        Assert.False(Ui.Press(window.tbSearch, Key.Escape));
    });

    [Fact]
    public Task Ctrl_c_copies_the_selected_rows() => Test(async (window, vm) =>
    {
        vm.AddMessage("a", false);
        vm.AddMessage("b\tb", true, "x: 1\r\ny: 2\r\n");
        vm.AddMessage("c", false);
        await Ui.Idle();
        var list = window.lvLog;
        Clipboard.SetText("vorher");
        Ui.WithCtrl(() => Assert.True(Ui.Press(list, Key.C))); // nothing selected
        Assert.Equal("vorher", Clipboard.GetText());

        list.SelectedItems.Add(vm.FilteredEntries[1]); // the order of the clicks doesn't matter
        list.SelectedItems.Add(vm.FilteredEntries[0]);
        Ui.WithCtrl(() => Ui.Press(list, Key.C));
        string[] added = vm.FilteredEntries.Select(e => e.AddedFormatted).ToArray();
        Assert.Equal($"{added[0]}\t\ta\t\tProgramm\r\n{added[1]}\t\tb b\tx: 1; y: 2\t{vm.FilteredEntries[1].EntryTypeLabel}",
                     Clipboard.GetText());
        Assert.Equal("2 Zeilen kopiert", vm.StatusText);

        var columns = ((GridView)list.View).Columns;
        while (columns.Count > 1) columns.RemoveAt(columns[0] == window.colText ? 1 : 0);
        list.SelectedIndex = 2;
        Ui.WithCtrl(() => Ui.Press(list, Key.C));
        Assert.Equal("c", Clipboard.GetText()); // only visible columns
        Assert.Equal("1 Zeile kopiert", vm.StatusText);
    });

    [Fact]
    public Task Copying_says_if_another_program_uses_the_clipboard() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 1);
        window.lvLog.SelectedIndex = 0;
        using var opened = new ManualResetEventSlim();
        using var done   = new ManualResetEventSlim();
        IntPtr handle = new WindowInteropHelper(window).Handle;
        var other = new Thread(() =>
        {
            Assert.True(OpenClipboard(handle));
            opened.Set();
            done.Wait();
            CloseClipboard();
        });
        other.Start();
        opened.Wait();
        try { Ui.WithCtrl(() => Ui.Press(window.lvLog, Key.C)); }
        finally { done.Set(); }
        other.Join();
        Assert.StartsWith("Kopieren nicht möglich", vm.StatusText);
    });

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();

    // ── Typing in the list ────────────────────────────────────────────────────

    [Fact]
    public Task Typing_jumps_to_an_entry() => Test(async (window, vm) =>
    {
        foreach (string text in (string[])["Alpha", "Beta 1", "Beta 2", "Gamma"]) vm.AddMessage(text, false);
        await Ui.Idle();
        var list = window.lvLog;

        Assert.False(Ui.Press(list, Key.Back)); // nothing typed yet
        Assert.False(Ui.Type(list, "\r"));
        Assert.True(Ui.Type(list, "b"));
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal(Visibility.Visible, window.jumpBar.Visibility);

        Ui.Type(list, "eta");
        Assert.True(Ui.Press(list, Key.Space));
        Ui.Type(list, "2");
        Assert.Equal(2, list.SelectedIndex);
        Assert.Equal("beta 2", window.tbJump.Text);
        Assert.False(Ui.Press(list, Key.A));

        Ui.Type(list, "x");
        Assert.Equal("beta 2x  (nicht gefunden)", window.tbJump.Text);
        Assert.Equal(2, list.SelectedIndex);
        Assert.True(Ui.Press(list, Key.Back));
        Assert.Equal("beta 2", window.tbJump.Text);

        Assert.True(Ui.Press(list, Key.Escape));
        Assert.Equal(Visibility.Collapsed, window.jumpBar.Visibility);
        Ui.Type(list, "g");
        Assert.Equal(3, list.SelectedIndex);
        await Wait.Until(() => window.jumpBar.Visibility == Visibility.Collapsed, "end of the two seconds");
    });

    [Fact]
    public Task Arrow_keys_start_from_the_selected_entry() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 3);
        window.lvLog.Focus();
        Ui.Press(window.lvLog, Key.Down); // nothing selected
        window.lvLog.SelectedIndex = 1;
        window.lvLog.Focus();
        Ui.Press(window.lvLog, Key.Up);
        Assert.Same(window.lvLog.ItemContainerGenerator.ContainerFromIndex(1), Keyboard.FocusedElement);
    });

    // ── Columns ───────────────────────────────────────────────────────────────

    [Fact]
    public Task Columns_can_be_hidden_and_come_back_to_their_place() => Test(async (window, _) =>
    {
        var columns = ((GridView)window.lvLog.View).Columns;
        string[] all = ["Lesezeichen", "Hinzugefügt", "Zeit", "Text", "Daten", "Typ"];
        string[] Visible() => columns.Select(c => c.Header.ToString()!).ToArray();

        async Task Toggle(string header)
        {
            window.columnMenu.IsOpen = true;
            await Ui.Idle();
            Assert.Equal([.. all, "Werte aus den Daten", "Filterfelder anzeigen"], window.columnMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header));
            var item = Ui.Item(window.columnMenu.Items, header);
            Assert.Equal(Visible().Contains(header), item.IsChecked);
            Assert.Equal(Visible() is not [var last] || last != header, item.IsEnabled); // one has to stay
            if (item.IsEnabled) Ui.Click(item);
            window.columnMenu.IsOpen = false;
            await Ui.Idle();
        }

        Assert.Equal(all, Visible());
        await Toggle("Lesezeichen");
        await Toggle("Zeit");
        await Toggle("Hinzugefügt");
        await Toggle("Daten");
        Assert.Equal(["Text", "Typ"], Visible());
        await Toggle("Text");
        await Toggle("Typ");
        Assert.Equal(["Typ"], Visible());
        await Toggle("Zeit");
        await Toggle("Text");
        await Toggle("Daten");
        await Toggle("Hinzugefügt");
        await Toggle("Lesezeichen");
        Assert.Equal(all, Visible());
    });

    private static TextBox FilterBox(Window window, string column) =>
        Ui.Find<TextBox>(window, t => t.DataContext is LogColumn c && c.Name == column);

    private static async Task AddValues(MainViewModel vm, params int[] values)
    {
        foreach (int value in values)
            vm.AddEntry(LogEntry.Create(DateTime.Now, DateTime.Now, $"Wiegen {value}", $"r_X: {value}\r\n", 3, EntryType.Controller, false));
        await Ui.Idle();
    }

    [Fact]
    public Task Decoded_field_becomes_a_column_with_a_filter() => Test(async (window, vm) =>
    {
        async Task<MenuItem> Fields()
        {
            Ui.Click(window.btExtras);
            window.miColumns.IsSubmenuOpen = true;
            await Ui.Idle();
            return Ui.Item(window.miColumns.Items, "Werte aus den Daten");
        }
        string[] Visible() => ((GridView)window.lvLog.View).Columns.Select(c => c.Header.ToString()!).ToArray();

        Assert.Equal("Noch keine Werte im Format „Name: Wert“", ((MenuItem)(await Fields()).Items[0]!).Header);
        window.extrasMenu.IsOpen = false;
        await AddValues(vm, 5, 15, 25);

        var fields = await Fields();
        fields.IsSubmenuOpen = true; // must not fill the menu again
        await Ui.Idle();
        Assert.Same(fields, Ui.Item(window.miColumns.Items, "Werte aus den Daten"));
        Ui.Click(Ui.Item(fields.Items, "r__X"));
        window.extrasMenu.IsOpen = false;
        await Ui.Idle();
        Assert.Equal(["Lesezeichen", "Hinzugefügt", "Zeit", "Text", "Daten", "r_X", "Typ"], Visible());
        Ui.Find<TextBlock>(window.lvLog, t => t.Text == "25"); // the value in its cell

        FilterBox(window, "r_X").Text = ">10";
        await Wait.Until(() => vm.FilteredEntries.Count == 2, "filter");
        Assert.Equal("2 von 3 Einträgen sichtbar: r_X „>10“", vm.FilterInfo);
        window.lvLog.SelectAll();
        Ui.WithCtrl(() => Ui.Press(window.lvLog, Key.C));
        Assert.Equal("2 Zeilen kopiert", vm.StatusText);

        // A hidden column takes its filter along
        Ui.Click(Ui.Item((await Fields()).Items, "r__X"));
        window.extrasMenu.IsOpen = false;
        await Wait.Until(() => vm.FilteredEntries.Count == 3, "no filter");
        Assert.DoesNotContain("r_X", Visible());
    });

    [Fact]
    public Task Filter_boxes_work_with_the_keyboard_and_can_be_hidden() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 20);
        var box = FilterBox(window, "Text");
        box.Focus();
        Assert.False(Ui.Type(box, "1")); // the box gets the text, the list doesn't jump
        Assert.Equal(Visibility.Collapsed, window.jumpBar.Visibility);
        Assert.False(Ui.Press(box, Key.A));
        box.Text = "Nr. 1";
        Assert.True(Ui.Press(box, Key.Enter)); // at once
        await Wait.Until(() => vm.FilteredEntries.Count == 11, "filter");
        Assert.True(Ui.Press(box, Key.Up)); // selects no entry
        Assert.Equal(-1, window.lvLog.SelectedIndex);
        Ui.DoubleClick(box);
        Assert.False(window.dataPanel.IsVisible);

        Assert.True(Ui.Press(box, Key.Down));
        Assert.Equal(10, window.lvLog.SelectedIndex);
        Assert.False(box.IsKeyboardFocused);
        box.Focus();
        Assert.True(Ui.Press(box, Key.Escape));
        Assert.Equal("", box.Text);
        await Wait.Until(() => vm.FilteredEntries.Count == 20, "all entries");
        Assert.False(Ui.Press(box, Key.Escape));

        box.Text = "2";
        void ToggleBoxes()
        {
            window.columnMenu.IsOpen = true;
            Ui.Click(Ui.Item(window.columnMenu.Items, "Filterfelder anzeigen"));
            window.columnMenu.IsOpen = false;
        }
        ToggleBoxes();
        Assert.False(box.IsVisible);
        Assert.Equal("", box.Text); // no filter works unseen
        ToggleBoxes();
        await Ui.Idle();
        Assert.True(box.IsVisible);
    });

    [Fact]
    public Task Value_of_a_cell_can_be_filtered() => Test(async (window, vm) =>
    {
        await AddValues(vm, 5, 15, 25);
        vm.Columns.AreVisible = false;
        var columns = ((GridView)window.lvLog.View).Columns;
        double X(int column) => columns.Take(column).Sum(c => c.ActualWidth) + 5;
        var entry = vm.FilteredEntries[1];
        var list  = window.Columns;

        Assert.False(list.PrepareFilter(null, 5)); // no entry
        Assert.False(list.PrepareFilter(entry, X(4))); // "Daten" has many values
        Assert.False(list.PrepareFilter(entry, X(0))); // the star
        Assert.False(list.PrepareFilter(entry, 10_000)); // behind the last column
        Ui.Click(window.miFilterValue);
        Assert.False(vm.Columns.AreVisible);

        Assert.True(list.PrepareFilter(entry, X(3)));
        Ui.Click(window.miFilterValue);
        await Wait.Until(() => vm.FilteredEntries.Count == 1, "text");
        Assert.True(vm.Columns.AreVisible);
        Assert.Equal("Wiegen 15", vm.Columns["Text"].FilterText);

        vm.Columns.Clear();
        Assert.True(list.PrepareFilter(entry, -1)); // with the keyboard
        Assert.True(list.PrepareFilter(entry, X(1)));
        Ui.Click(window.miFilterValue);
        Assert.Equal(entry.AddedFormatted[..8], vm.Columns["Hinzugefügt"].FilterText); // the same second
        Assert.True(list.PrepareFilter(entry, X(5)));
        Ui.Click(window.miFilterValue);
        Assert.Equal("Steuerung", vm.Columns["Typ"].FilterText);
        var field = vm.Columns.AddField("r_X");
        Assert.Equal("=15", field.FilterTextFor(entry));
        Assert.Equal("", vm.Columns.AddField("r_Y").FilterTextFor(entry));
    });

    [Fact]
    public Task Menu_finds_the_cell_it_opens_for() => Test(async (window, vm) =>
    {
        await AddValues(vm, 5, 15);
        window.lvLog.SelectedIndex = 1;
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.True(window.miFilterValue.IsEnabled);
        Ui.AnnounceMenu(FilterBox(window, "Text")); // has its own menu
        Assert.True(window.miFilterValue.IsEnabled);
        Ui.Click(window.miFilterValue);
        Assert.Equal("Wiegen 15", vm.Columns["Text"].FilterText);

        vm.SearchText = "15";
        await Wait.Until(() => vm.HighlightText == "15", "mark");
        await Ui.Idle();
        var cell = Ui.Find<TextBlock>(window.lvLog, t => t.Inlines.Count > 1);
        Ui.AnnounceMenu(cell.Inlines.Skip(1).First()); // the marked text; the column depends on the mouse
        Ui.AnnounceMenu(cell);
        Ui.AnnounceMenu(window.lvLog); // below the entries
        Assert.False(window.miFilterValue.IsEnabled);
    });

    [Fact]
    public Task Arrows_go_from_match_to_match() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        Ui.Click(window.btNext); // nothing to search yet
        Assert.True(window.tbSearch.IsKeyboardFocused);
        window.cbOnlyMatches.IsChecked = false;
        window.tbSearch.Text = "Nr. 15";
        Ui.Click(window.btNext);
        Assert.Equal(14, window.lvLog.SelectedIndex);
        Assert.True(vm.IsListInUse());
        Assert.True(Ui.Press(window.tbSearch, Key.F3));
        Assert.Equal(149, window.lvLog.SelectedIndex);
        Assert.True(Ui.Press(window.tbSearch, Key.Enter));
        Assert.Equal(150, window.lvLog.SelectedIndex);
        Ui.Click(window.btPrevious);
        Ui.Click(window.btPrevious);
        Assert.Equal(14, window.lvLog.SelectedIndex);
        Assert.True(window.tbSearch.IsKeyboardFocused); // to go on typing
        window.tbSearch.Text = "fehlt";
        Ui.Click(window.btNext);
        Assert.Equal("„fehlt“ nicht gefunden", vm.StatusText);
        Assert.Equal(14, window.lvLog.SelectedIndex);
    });

    [Fact]
    public Task Marks_do_not_disturb_the_list_while_it_fills_its_rows() => Test(async (window, vm) =>
    {
        vm.OnlyMatches = false;
        await AddMessages(vm, 300, "Achse");
        await AddMessages(vm, 300, "Wiegen");
        vm.SearchText = "Wiegen"; // rows that were shown without a mark get one while scrolling
        await Wait.Until(() => vm.HighlightText == "Wiegen", "search");
        for (int offset = 0; offset < 600; offset += 37)
        {
            Scroller(window).ScrollToVerticalOffset(offset);
            window.UpdateLayout();
        }
        await Ui.Idle();
        Assert.Empty(Ui.Errors);
    });

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    /// <summary>Adds entries with different times, because a bookmark finds its entry by the time.</summary>
    private static async Task AddTimed(MainViewModel vm, int count)
    {
        var now = DateTime.Now;
        for (int i = 1; i <= count; i++)
            vm.AddEntry(LogEntry.Create(now.AddSeconds(i - count), DateTime.MinValue, $"Nr. {i}", "", 0, EntryType.App, false));
        await Ui.Idle();
    }

    private static BookmarkStar Star(MainWindow window, int index)
    {
        window.UpdateLayout();
        return Ui.Find<BookmarkStar>(window.lvLog.ItemContainerGenerator.ContainerFromIndex(index));
    }

    private static T Window<T>() where T : Window => Ui.App.Windows.OfType<T>().Single();

    private string[] SavedBookmarks() => File.ReadLines(_log).Where(l => l.StartsWith(Bookmark.LineStart)).Select(l => l.Split(';')[2]).ToArray();

    [Fact]
    public Task Star_sets_a_bookmark_with_a_comment() => Test(async (window, vm) =>
    {
        Ui.WithCtrl(() => Ui.Press(window.tbSearch, Key.B));
        Assert.Equal("Zuerst einen Eintrag auswählen.", vm.StatusText);
        await AddTimed(vm, 3);
        var star = Star(window, 1);
        Assert.False(star.HasBookmark);
        Assert.Equal("Lesezeichen setzen (Strg+B)", star.ToolTip);

        Ui.Click(star);
        Assert.Equal(1, window.lvLog.SelectedIndex);
        Assert.True(window.bookmarkEditor.IsOpen);
        Assert.True(vm.IsListInUse()); // the list stops
        window.bookmarkEditor.tbComment.Text = "Ventil";
        Ui.Click(window.bookmarkEditor.btSave);
        await Ui.Idle();
        Assert.True(star.HasBookmark);
        Assert.Equal("Ventil", star.ToolTip);
        Assert.False(Star(window, 0).HasBookmark);

        // With the keyboard: the same editor with the comment, and the focus comes back
        window.lvLog.Focus();
        Ui.WithCtrl(() => Assert.True(Ui.Press(window.lvLog, Key.B)));
        Assert.Equal("Ventil", window.bookmarkEditor.tbComment.Text);
        Ui.WithCtrl(() => Ui.Press(window.lvLog, Key.B)); // already open
        window.bookmarkEditor.tbComment.Text = "";
        Ui.Click(window.bookmarkEditor.btSave);
        await Ui.Idle();
        Assert.True(window.lvLog.IsKeyboardFocusWithin);
        Assert.Equal("Lesezeichen ohne Kommentar", star.ToolTip);
        Assert.Equal(["Ventil", ""], SavedBookmarks());

        vm.AddEntry(LogEntry.CreateRaw(DateTime.Now, [1, 2], false));
        vm.FilterBinary = true;
        await Wait.Until(() => vm.FilteredEntries.Count == 4, "raw data");
        window.lvLog.SelectedIndex = 3;
        Ui.Click(Star(window, 3));
        Assert.False(window.bookmarkEditor.IsOpen);
        Assert.StartsWith("Kein Lesezeichen möglich", vm.StatusText);
    });

    [Fact]
    public Task Bookmark_is_set_and_deleted_in_the_menu_of_an_entry() => Test(async (window, vm) =>
    {
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.False(window.miBookmark.IsEnabled);
        Ui.Click(window.miDeleteBookmark);
        await AddTimed(vm, 2);
        window.lvLog.SelectedIndex = 0;
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.Equal("Lesezeichen setzen…", window.miBookmark.Header);
        Assert.Equal(Visibility.Collapsed, window.miDeleteBookmark.Visibility);
        Ui.Click(window.miBookmark);
        await Ui.Idle();
        Ui.Click(window.bookmarkEditor.btSave);

        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.Equal("Lesezeichen bearbeiten…", window.miBookmark.Header);
        Assert.Equal(Visibility.Visible, window.miDeleteBookmark.Visibility);
        using (File.Open(_log, FileMode.Open, FileAccess.Read, FileShare.None)) Ui.Click(window.miDeleteBookmark);
        Assert.True(window.bookmarkEditor.IsOpen); // says why
        Assert.StartsWith("Nicht gespeichert", window.bookmarkEditor.tbError.Text);
        window.bookmarkEditor.IsOpen = false;
        Ui.Click(window.miDeleteBookmark);
        Assert.Empty(vm.Bookmarks.All);
    });

    [Fact]
    public Task Only_bookmarks_can_be_shown() => Test(async (window, vm) =>
    {
        await AddTimed(vm, 5);
        vm.Bookmarks.Set(Bookmark.For(vm.FilteredEntries[1]));
        window.cbOnlyBookmarks.IsChecked = true;
        await Wait.Until(() => vm.FilteredEntries.Count == 1, "filter");
        Assert.Equal("1 von 5 Einträgen sichtbar: nur Lesezeichen", vm.FilterInfo);
        vm.Bookmarks.Set(Bookmark.For(vm.GetEntries()[3]));
        await Wait.Until(() => vm.FilteredEntries.Count == 2, "another bookmark");
        window.btResetFilter.Command.Execute(null);
        await Wait.Until(() => vm.FilteredEntries.Count == 5, "all entries");
        Assert.False(window.cbOnlyBookmarks.IsChecked);
    });

    [Fact]
    public Task Window_lists_the_bookmarks_and_jumps_to_the_entries() => Test(async (window, vm) =>
    {
        await AddTimed(vm, 200);
        var entries = vm.GetEntries();
        int[] marked = [20, 100];
        vm.Bookmarks.Set(Bookmark.For(entries[marked[1]]) with { Comment = "spät" });
        vm.Bookmarks.Set(Bookmark.For(entries[marked[0]]) with { Comment = "früh" });

        Ui.Click(window.miBookmarks);
        var list = Window<BookmarkListWindow>();
        var listVm = (BookmarkListViewModel)list.DataContext;
        await listVm.Loaded;
        await Ui.Idle();
        Ui.Click(window.miBookmarks);
        Assert.Same(list, Window<BookmarkListWindow>());
        Assert.Equal(["früh", "spät"], listVm.Rows.Select(r => r.Comment));
        Assert.DoesNotContain(list.colFile, ((GridView)list.lvBookmarks.View).Columns);
        Assert.Equal("2 Lesezeichen", listVm.StatusText);
        Assert.False(list.btEdit.IsEnabled);
        Ui.WithCtrl(() => Ui.Press(list.lvBookmarks, Key.B)); // nothing selected
        Ui.Click(list.btGoTo);
        Ui.Click(list.btDelete);
        Assert.Equal(2, listVm.Rows.Count);

        // Selecting doesn't jump, a click or Enter does
        listVm.Selected = listVm.Rows[0];
        await Ui.Idle();
        Assert.Equal(-1, window.lvLog.SelectedIndex);
        Ui.MouseUp(list.lvBookmarks); // beside the rows
        Assert.Equal(-1, window.lvLog.SelectedIndex);
        Ui.MouseUp((UIElement)list.lvBookmarks.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.Equal(marked[0], window.lvLog.SelectedIndex);
        listVm.Selected = listVm.Rows[1];
        list.lvBookmarks.Focus();
        Assert.True(Ui.Press(list.lvBookmarks, Key.Enter));
        Assert.Equal(marked[1], window.lvLog.SelectedIndex);

        // Edit and search
        Assert.True(Ui.Press(list.lvBookmarks, Key.F2));
        Assert.False(Ui.Press(list.lvBookmarks, Key.Delete)); // belongs to the text now
        list.bookmarkEditor.tbComment.Text = "später";
        Ui.Click(list.bookmarkEditor.btSave);
        await Ui.Idle();
        Assert.Equal("später", listVm.Selected!.Comment);
        Assert.True(list.lvBookmarks.IsKeyboardFocusWithin);
        Ui.WithCtrl(() => Assert.True(Ui.Press(list.lvBookmarks, Key.F)));
        Assert.True(list.tbSearch.IsKeyboardFocused);
        list.tbSearch.Text = "früh";
        Assert.Equal("1 von 2 Lesezeichen", listVm.StatusText);
        Assert.Null(listVm.Selected); // it is hidden, not deleted
        Assert.True(Ui.Press(list.tbSearch, Key.Escape));
        Assert.Equal(2, listVm.Rows.Count);
        Assert.False(Ui.Press(list.tbSearch, Key.A));

        // Delete
        listVm.Selected = listVm.Rows[0];
        using (File.Open(_log, FileMode.Open, FileAccess.Read, FileShare.None)) Ui.Click(list.btDelete);
        Assert.StartsWith("Nicht gelöscht", listVm.ErrorText);
        list.lvBookmarks.Focus();
        Assert.True(Ui.Press(list.lvBookmarks, Key.Delete));
        Assert.Equal(("", "später"), (listVm.ErrorText, listVm.Selected?.Comment)); // the next one is selected
        Ui.Click(list.btDelete);
        Assert.StartsWith("Noch keine Lesezeichen", listVm.StatusText);
        Assert.True(Ui.Press(list.lvBookmarks, Key.Escape));
        Assert.Empty(Ui.App.Windows.OfType<BookmarkListWindow>());
    });

    [Fact]
    public Task Bookmark_of_an_older_entry_opens_the_log_file() => Test(async (window, vm) =>
    {
        var day = DateTime.Today.AddHours(-1);
        new CsvExportService { LogFilePath = _log }.Write(Enumerable.Range(0, 5).Select(i =>
            LogEntry.Create(day.AddSeconds(i), day.AddSeconds(i), $"alt {i}", "", 2, EntryType.Controller, true)));
        var csv = new CsvExportService { LogFilePath = _log };
        csv.SaveBookmark(new Bookmark(day.AddSeconds(2), day.AddSeconds(2), "vor dem Start"), false);
        csv.SaveBookmark(new Bookmark(day.AddSeconds(3.5), day.AddSeconds(3.5), "dazwischen"), false);
        await AddTimed(vm, 2);
        vm.Bookmarks.Set(Bookmark.For(vm.FilteredEntries[0]) with { Comment = "neu" });

        Ui.Click(window.miBookmarks);
        var list = (BookmarkListViewModel)Window<BookmarkListWindow>().DataContext;
        await list.Loaded;
        Assert.Equal([("alt 2", "vor dem Start"), ("(kein Eintrag zu dieser Zeit)", "dazwischen"), ("Nr. 1", "neu")],
                     list.Rows.Select(r => (r.Text, r.Comment)));

        async Task<SavedLogWindow> GoTo(int row, int expected)
        {
            list.Selected = list.Rows[row];
            Ui.Click(Window<BookmarkListWindow>().btGoTo);
            var log = Window<SavedLogWindow>();
            await log.Opened;
            await Wait.Until(() => log.lvLog.SelectedIndex == expected, $"entry {expected}");
            return log;
        }
        var log = await GoTo(0, 2);
        Assert.Same(log, await GoTo(1, 3)); // the entry before it

        // Both windows follow each other
        var logVm = (SavedLogViewModel)log.DataContext;
        logVm.Bookmarks.Set(logVm.Bookmarks.All.Single(b => b.Comment == "vor dem Start") with { Comment = "geändert" });
        Assert.Equal("geändert", list.Rows[0].Comment);
        vm.Bookmarks.Remove(list.Rows[0].Bookmark);
        Assert.DoesNotContain(logVm.Bookmarks.All, b => b.Comment == "geändert");
        log.Close();
        log = await GoTo(0, 3);
        log.Close();

        // An entry that has left the list is in the file too
        vm.ClearList();
        log = await GoTo(1, 5);
        Assert.Equal("Nr. 1", list.Rows[1].Text);
        log.Close();

        // A moment between two entries of the list
        await AddTimed(vm, 1);
        var last = vm.GetEntries()[0].Added.AddSeconds(1);
        vm.Bookmarks.Set(new Bookmark(last, last));
        list.Selected = list.Rows[^1];
        Ui.Click(Window<BookmarkListWindow>().btGoTo);
        Assert.Equal(0, window.lvLog.SelectedIndex);

        File.Delete(_log);
        list.Selected = list.Rows[0];
        Ui.Click(Window<BookmarkListWindow>().btGoTo);
        Assert.StartsWith("Die Protokolldatei mit diesem Eintrag", vm.StatusText);
    });

    [Fact]
    public Task Bookmarks_of_an_unreadable_file_are_not_lost() => Test(async (window, vm) =>
    {
        await AddTimed(vm, 1);
        vm.Bookmarks.Set(Bookmark.For(vm.FilteredEntries[0]));
        using (File.Open(_log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.StartsWith("Nicht gelesen: Log.txt", await vm.LoadBookmarksAsync());
        Assert.Single(vm.Bookmarks.All);

        // A change while the files are read counts
        var loading = vm.LoadBookmarksAsync();
        vm.Bookmarks.Remove(vm.Bookmarks.All[0]);
        Assert.Equal("", await loading);
        Assert.Empty(vm.Bookmarks.All);
    });

    [Fact]
    public Task Text_column_takes_the_remaining_width() => Test(async (window, _) =>
    {
        window.Width = 700; // Windows makes no window much wider than the screen
        await Ui.Idle();
        double width = window.colText.Width;
        window.Width += 200;
        await Ui.Idle();
        Assert.Equal(width + 200, window.colText.Width, 1.0);
        ((GridView)window.lvLog.View).Columns[1].Width += 50;
        await Ui.Idle();
        Assert.Equal(width + 150, window.colText.Width, 1.0);
        window.Width = window.MinWidth;
        ((GridView)window.lvLog.View).Columns[1].Width = 600;
        await Ui.Idle();
        Assert.Equal(100, window.colText.Width);
    });

    // ── Data below the list ───────────────────────────────────────────────────

    [Fact]
    public Task Link_and_enter_open_the_data_and_leave_the_focus_in_the_list() => Test(async (window, vm) =>
    {
        vm.AddMessage("leer", false);
        vm.AddMessage("a", false, "Daten a");
        await Ui.Idle();
        window.lvLog.UpdateLayout();
        DependencyObject Row(int index) => window.lvLog.ItemContainerGenerator.ContainerFromIndex(index);
        Button Link(int index) => Ui.Find<Button>(Row(index), b => b.Content as string == "Anzeigen");
        Assert.False(Link(0).IsVisible);
        Assert.True(Link(1).IsVisible);

        double height = window.lvLog.ActualHeight;
        Ui.Click(Link(1));
        await Ui.Idle();
        Assert.Equal("Daten a", window.dataPanel.tbData.Text);
        Assert.Equal(1, window.lvLog.SelectedIndex);
        Assert.Same(Row(1), Keyboard.FocusedElement);
        Assert.True(window.lvLog.ActualHeight < height);

        window.lvLog.SelectedIndex = 0;
        Assert.Equal("Keine Daten", window.dataPanel.tbData.Text);

        // Escape gives the space and the focus back to the list
        window.dataPanel.tbData.Focus();
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
        window.dataPanel.tbData.RaiseEvent(escape);
        await Ui.Idle();
        Assert.True(escape.Handled);
        Assert.False(window.dataPanel.IsVisible);
        Assert.Equal(height, window.lvLog.ActualHeight, 1.0);
        Assert.Same(Row(0), Keyboard.FocusedElement);

        window.lvLog.SelectedIndex = 1;
        Assert.False(window.dataPanel.IsVisible);
        Assert.True(Ui.Press(window.lvLog, Key.Enter));
        Assert.True(window.dataPanel.IsVisible);
    });

    [Fact]
    public Task Data_can_move_to_a_window_which_follows_the_selection() => Test(async (window, vm) =>
    {
        vm.AddMessage("leer", false);
        vm.AddMessage("a", false, "Daten a");
        vm.AddMessage("b", false, "Daten b");
        await Ui.Idle();

        Ui.DoubleClick(window.lvLog); // nothing selected
        window.lvLog.SelectedIndex = 0;
        Ui.DoubleClick(window.lvLog); // no data
        Assert.False(window.dataPanel.IsVisible);

        window.lvLog.SelectedIndex = 1;
        Ui.DoubleClick(window.lvLog);
        await Ui.Idle();
        Ui.Click(window.dataPanel.btWindow);
        var data = window.OwnedWindows.OfType<DataDisplayWindow>().Single();
        await Ui.Idle();
        Assert.False(window.dataPanel.IsVisible);
        Assert.True(window.IsActive);
        Assert.Equal("Daten a", data.tbData.Text);
        window.lvLog.SelectedIndex = 2;
        Assert.Equal("Daten b", data.tbData.Text);
        Assert.EndsWith("  b", data.Title);
        Ui.DoubleClick(window.lvLog); // is shown already
        Assert.False(window.dataPanel.IsVisible);

        data.Close();
        Ui.DoubleClick(window.lvLog);
        Assert.True(window.dataPanel.IsVisible);
    });

    // ── Last session ──────────────────────────────────────────────────────────

    [Fact]
    public Task Next_session_looks_like_the_last_one() => Test(async (window, vm) =>
    {
        vm.AddMessage("a", false, "r_X: 1\r\n");
        await Ui.Idle();
        (vm.IpAddress, vm.Port, vm.ShowDate, vm.FilterApp, vm.OnlyMatches) = ("10.0.0.7", "6000", true, false, false);
        window.columnMenu.IsOpen = true;
        Ui.Click(Ui.Item(window.columnMenu.Items, "Typ"));
        var fields = Ui.Item(window.columnMenu.Items, "Werte aus den Daten");
        await Wait.Until(() => fields.Items[0] is MenuItem { Header: "r__X" }, "names");
        Ui.Click((MenuItem)fields.Items[0]!);
        window.columnMenu.IsOpen = false;
        vm.Columns["Text"].FilterText = "Nr";
        vm.Columns["Zeit"].FilterText = "10:20";
        (window.Width, window.Height, window.Left, window.Top) = (700, 400, 20, 30);
        await Ui.Idle();
        var session = new SessionSettings();
        window.SaveTo(session);

        using var nextVm = new MainViewModel();
        nextVm.Restore(session);
        var next = new MainWindow(nextVm);
        next.Restore(session);
        next.Show();
        await Ui.Idle();
        Assert.Equal(("10.0.0.7", "6000", _log), (nextVm.IpAddress, nextVm.Port, nextVm.LogFilePath));
        Assert.Equal((true, false, false, true), (nextVm.ShowDate, nextVm.FilterApp, nextVm.OnlyMatches, nextVm.FilterError));
        Assert.Equal(["Lesezeichen", "Hinzugefügt", "Zeit", "Text", "Daten", "r_X"], ((GridView)next.lvLog.View).Columns.Select(c => c.Header.ToString()));
        Assert.Equal(("Nr", ""), (nextVm.Columns["Text"].FilterText, nextVm.Columns["Zeit"].FilterText)); // a time would hide all new entries
        Assert.Equal((700, 400, 20, 30), (next.Width, next.Height, next.Left, next.Top));
        next.Close();

        // The screen is gone, the window was maximized, and there are no columns that are still known
        session.Window  = new WindowSettings(-90_000, 0, 700, 400, IsMaximized: true);
        session.Columns = [new ColumnSettings("Früher", 100)];
        next = new MainWindow(nextVm);
        next.Restore(session);
        Assert.Equal((WindowState.Maximized, WindowStartupLocation.CenterScreen), (next.WindowState, next.WindowStartupLocation));
        Assert.Equal(6, ((GridView)next.lvLog.View).Columns.Count);
        next.Close();
    });

    [Fact]
    public Task Values_of_the_start_parameters_are_not_saved() => Test((_, _) =>
    {
        using var vm = new MainViewModel();
        vm.ApplyArgs(new AppArgs { Ip = "10.0.0.1", Port = 1, Path = _log });
        var session = new SessionSettings { Ip = "10.0.0.7", Port = "6000" };
        vm.SaveTo(session);
        Assert.Equal(("10.0.0.7", "6000", null), (session.Ip, session.Port, session.LogFile));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Last_addresses_are_offered_at_the_address_box() => Test(async (window, vm) =>
    {
        AppSettings.Update(s => s.Addresses.Clear());
        Ui.Click(window.btAddresses);
        Assert.False(((MenuItem)window.addressMenu.Items[0]!).IsEnabled);
        window.addressMenu.IsOpen = false;

        (vm.IpAddress, vm.Port) = ("127.0.0.1", "1"); // nobody answers there
        await vm.ToggleConnectCommand.ExecuteAsync(null);
        await vm.ToggleConnectCommand.ExecuteAsync(null);
        (vm.IpAddress, vm.Port) = ("10.0.0.1", "5000");
        Assert.False(Ui.Press(window.tbIp, Key.Right));
        Assert.True(Ui.Press(window.tbIp, Key.Down));
        Ui.Click(Ui.Item(window.addressMenu.Items, "127.0.0.1:1"));
        Assert.Equal(("127.0.0.1", "1"), (vm.IpAddress, vm.Port));
        window.addressMenu.IsOpen = false;
    });

    // ── Menus and buttons ─────────────────────────────────────────────────────

    [Fact]
    public Task Toolbar_and_menu_change_the_view_model() => Test(async (window, vm) =>
    {
        window.tbIp.Text = "10.0.0.1";
        window.tbPort.Text = "1234";
        window.tbSearch.Text = "abc";
        window.cbOnlyMatches.IsChecked = false;
        Assert.Equal(("10.0.0.1", "1234", "abc", false), (vm.IpAddress, vm.Port, vm.SearchText, vm.OnlyMatches));

        var menu = window.lvLog.ContextMenu!;
        menu.IsOpen = true;
        await Ui.Idle();
        Assert.False(Ui.Item(menu.Items, "Binär").IsChecked);
        Ui.Item(menu.Items, "Binär").IsChecked = true;
        Ui.Item(menu.Items, "Fehler").IsChecked = false;
        Assert.True(vm.FilterBinary);
        Assert.False(vm.FilterError);
        menu.IsOpen = false;
    });

    [Fact]
    public Task Checkboxes_and_the_reset_button_change_the_filter() => Test(async (window, vm) =>
    {
        vm.AddMessage("abc abc x", false);
        await Ui.Idle();
        CheckBox Box(string name) => Ui.Find<CheckBox>(window, b => b.Content as string == name);
        Assert.False(window.filterBar.IsVisible);
        Assert.True(Box("Steuerung").IsChecked);
        Assert.False(Box("Binär").IsChecked);

        Box("Programm").IsChecked = false;
        await Wait.Until(() => window.tbNoMatch.IsVisible, "hint in the empty list");
        Assert.True(window.filterBar.IsVisible);
        Ui.Find<Button>(window.filterBar).Command.Execute(null);
        await Wait.Until(() => !window.filterBar.IsVisible, "all entries");
        Assert.True(Box("Programm").IsChecked);
        Assert.False(window.tbNoMatch.IsVisible);

        window.tbSearch.Text = "ABC";
        await Wait.Until(() => vm.HighlightText != "", "search");
        await Ui.Idle();
        var text = Ui.Find<TextBlock>(window.lvLog, t => t.Inlines.Count > 1);
        Assert.Equal(["abc", " ", "abc", " x"], text.Inlines.Cast<System.Windows.Documents.Run>().Select(r => r.Text));
    });

    [Fact]
    public Task Wrong_address_disables_the_connect_button() => Test(async (window, _) =>
    {
        var connect = Ui.Find<Button>(window, b => b.Content as string == "Verbinden");
        var error   = Ui.Find<TextBlock>(window, t => t.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path == "InputError");
        Assert.True(connect.IsEnabled);
        Assert.False(error.IsVisible);
        window.tbIp.Text = "192.168.0";
        await Ui.Idle();
        Assert.False(connect.IsEnabled);
        Assert.True(error.IsVisible);
        Assert.StartsWith("Die IP-Adresse ist ungültig.", error.Text);
    });

    [Fact]
    public Task Error_rows_are_marked() => Test(async (window, vm) =>
    {
        vm.AddMessage("gut", isError: false);
        vm.AddMessage("schlecht", isError: true);
        await Ui.Idle();
        ListViewItem Row(int index) => (ListViewItem)window.lvLog.ItemContainerGenerator.ContainerFromIndex(index);
        Assert.NotEqual(window.FindResource("SystemFillColorCriticalBrush"), Row(0).BorderBrush);
        Assert.Equal(window.FindResource("SystemFillColorCriticalBrush"), Row(1).BorderBrush);
    });

    [Fact]
    public Task Extras_button_opens_its_menu() => Test(async (window, vm) =>
    {
        Ui.Click(window.btExtras);
        await Ui.Idle();
        Assert.True(window.extrasMenu.IsOpen);
        Ui.Item(window.extrasMenu.Items, "Datum anzeigen").IsChecked = true;
        Assert.True(vm.ShowDate);
        window.extrasMenu.IsOpen = false;
    });

    [Fact]
    public Task Colours_can_be_changed_while_the_program_runs() => Test(async (window, vm) =>
    {
        vm.AddMessage("a", false);
        window.lvLog.SelectedIndex = 0;
        Color Text() => ((SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush")).Color;
        async Task Choose(string name)
        {
            Ui.Click(Ui.Item(window.miLook.Items, name));
            Ui.Click(window.btExtras);
            await Ui.Idle();
            Assert.Equal(name, window.miLook.Items.Cast<MenuItem>().Single(i => i.IsChecked).Header);
            window.extrasMenu.IsOpen = false;
        }
        await Choose("Dunkel");
        Assert.Equal(Colors.White, Text());
        using (var next = new MainViewModel()) Assert.Equal(Look.Dark, next.Look);
        await Choose("Hell");
        Assert.NotEqual(Colors.White, Text());
        await Choose("Wie in Windows");
    });

    [Fact]
    public Task Clearing_the_list_asks_first() => Test(async (window, vm) =>
    {
        var clear = Ui.Find<Button>(window, b => b.Content as string == "Liste leeren");
        Ui.Click(clear); // nothing to clear, so no question

        vm.AddMessage("a", false);
        string text = await SystemDialog.AnswerMessage(() => Ui.Click(clear), SystemDialog.Cancel);
        Assert.StartsWith("1 Eintrag aus der Liste entfernen?", text);
        Assert.Single(vm.FilteredEntries);

        vm.AddMessage("b", false);
        vm.AddMessage("c", true);
        vm.FilterError = false;
        await Wait.Until(() => vm.FilteredEntries.Count == 2, "filter");
        text = await SystemDialog.AnswerMessage(() => Ui.Click(clear), SystemDialog.Ok);
        Assert.StartsWith("2 Einträge und 1 ausgeblendete aus der Liste entfernen?", text);
        Assert.Equal(0, vm.ListCount);
    });

    [Fact]
    public Task Screen_reader_is_told_about_a_new_state() => Test(async (window, vm) =>
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        var messages = new ConcurrentQueue<string>();
        void OnChanged(object sender, AutomationEventArgs e) => messages.Enqueue(((AutomationElement)sender).Current.Name);
        // Like a real screen reader, not on the UI thread
        await Task.Run(() => Automation.AddAutomationEventHandler(AutomationElementIdentifiers.LiveRegionChangedEvent,
            AutomationElement.FromHandle(handle), TreeScope.Subtree, OnChanged));
        try
        {
            vm.StatusText = "Protokoll kopiert";
            await Wait.Until(() => messages.Contains("Protokoll kopiert"), "message for the screen reader");
        }
        finally { await Task.Run(Automation.RemoveAllEventHandlers); }
    });

    [Fact]
    public Task List_length_can_be_chosen_in_the_menu() => Test(async (window, vm) =>
    {
        vm.SetListRows(3000);
        window.lvLog.ContextMenu!.IsOpen = true;
        window.miListRows.IsSubmenuOpen = true;
        await Ui.Idle();
        var items = window.miListRows.Items.Cast<MenuItem>().ToList();
        Assert.Equal(["1.000", "3.000", "5.000", "20.000", "50.000", "100.000", "500.000"], items.Select(i => (string)i.Header));
        Assert.Equal("3.000", items.Single(i => i.IsChecked).Header);
        Ui.Click(items[3]);
        Assert.Equal(20_000, vm.ListRows);
        window.lvLog.ContextMenu.IsOpen = false;
    });

    [Fact]
    public Task Log_file_can_be_chosen() => Test(async (window, vm) =>
    {
        await SystemDialog.ChooseFile(() => Ui.Click(window.miLogFile), null);
        Assert.Equal(_log, vm.LogFilePath);
        await SystemDialog.ChooseFile(() => Ui.Click(window.miLogFile), _folder.File("Neu.txt"));
        Assert.Equal(_folder.File("Neu.txt"), vm.LogFilePath);

        // The menu shows where the entries are saved
        Ui.Click(window.btExtras);
        await Ui.Idle();
        Ui.Find<TextBlock>(window.miLogFile, t => t.Text == _folder.File("Neu.txt"));
        window.extrasMenu.IsOpen = false;
    });

    [Fact]
    public Task Files_can_be_imported() => Test(async (window, vm) =>
    {
        var item = Ui.Item(window.lvLog.ContextMenu!.Items, "Importieren…");
        string xml = _folder.File("a.xml", SimulatedExport.Create(SimulatedExport.Record("Import", "TOD#1:00:00", "D#2020-01-01")));
        await SystemDialog.ChooseFile(() => Ui.Click(item), null);
        await SystemDialog.ChooseFile(() => Ui.Click(item), xml);
        await Wait.Until(() => vm.FilteredEntries.Count > 0, "import");
        Assert.Equal("Import", vm.FilteredEntries.Single().Text);
    });

    [Fact]
    public Task Decoder_editor_stays_open_beside_the_list() => Test(async (window, vm) =>
    {
        var item = Ui.Item(window.lvLog.ContextMenu!.Items, "Decoder…");
        DecoderEditorWindow Editor() => Ui.App.Windows.OfType<DecoderEditorWindow>().Single();
        Ui.Click(item);
        var editor = Editor();
        Ui.Click(item); // is open already
        Assert.Same(editor, Editor());
        vm.AddMessage("a", false);
        Assert.Single(vm.FilteredEntries);

        // Changes are not lost with the main window
        editor.codeEditor.Text = "neu";
        editor.Close();
        string text = await SystemDialog.AnswerMessage(window.Close, SystemDialog.No);
        Assert.StartsWith("Die Änderungen im Decoder sind nicht gespeichert", text);
        Assert.True(window.IsVisible);
        Assert.Equal("neu", Editor().codeEditor.Text);
        await SystemDialog.AnswerMessage(window.Close, SystemDialog.Yes);
        Assert.False(window.IsVisible);
        Assert.Empty(Ui.App.Windows.OfType<DecoderEditorWindow>());
    });

    // ── Curves and saved logs ─────────────────────────────────────────────────

    private static readonly DateTime Start = new(2026, 12, 24, 10, 0, 0);

    private static LogEntry Entry(int second) => LogEntry.Create(Start.AddSeconds(second), Start.AddSeconds(second),
        $"Nr. {second}", $"r_X: {second}\r\n", 3, EntryType.Controller, true);

    [Fact]
    public Task Curves_and_list_show_the_same_entry() => Test(async (window, vm) =>
    {
        for (int i = 0; i < 10; i++) vm.AddEntry(Entry(i));
        await Wait.Until(() => vm.FilteredEntries.Count == 10, "entries");
        Ui.Click(Ui.Item(window.lvLog.ContextMenu!.Items, "Kurven…"));
        var trace = window.OwnedWindows.OfType<TraceWindow>().Single();
        await trace.FirstRead;
        await Ui.Idle();
        window.lvLog.SelectedIndex = 3;
        Assert.Equal(Start.AddSeconds(3).Ticks, trace.view.Cursor1);

        async Task ClickMessage(int second)
        {
            await Ui.Idle(); // the marks move when curves are added
            var at = new Point(trace.view.PositionOf(Start.AddSeconds(second).Ticks), trace.view.MessageTrack.Top + 5);
            trace.view.BeginDrag(at);
            trace.view.EndDrag(at, second: false);
        }
        await ClickMessage(7);
        Assert.Equal(7, window.lvLog.SelectedIndex);
        vm.SearchText = "Nr. 1";
        await Wait.Until(() => vm.FilteredEntries.Count == 1, "search");
        await ClickMessage(5);
        Assert.StartsWith("Der Eintrag ist in der Liste nicht sichtbar", vm.StatusText);
        vm.SearchText = "";
        await Wait.Until(() => vm.FilteredEntries.Count == 10, "search");

        trace.btSignals.IsChecked = false;
        Ui.Click(trace.btBookmark);
        Ui.Click(trace.bookmarkEditor.btSave);
        Assert.True(Assert.Single(vm.Bookmarks.All).IsFor(vm.FilteredEntries[5]));

        // New values arrive while the window is open
        long end = trace.view.To;
        vm.AddEntry(Entry(60));
        await Wait.Until(() => trace.view.To > end, "new value");

        window.lvLog.SelectedIndex = 2;
        Ui.DoubleClick(window.lvLog);
        await Ui.Idle();
        window.dataPanel.tbData.OpenMenu(1);
        Ui.Click(window.dataPanel.tbData.miCurve);
        Assert.Single(trace.lbValues.Items);
        Ui.Click(window.dataPanel.btWindow);
        await Ui.Idle();
        var data = window.OwnedWindows.OfType<DataDisplayWindow>().Single().tbData;
        data.Focus();
        data.CaretIndex = 1;
        Ui.AnnounceMenu(data, byMouse: false);
        Ui.Click(data.miCurve);
        Assert.Single(trace.lbValues.Items);
        trace.Close();
    });

    [Fact]
    public Task Samples_of_the_controller_are_shown_while_they_arrive() => Test(async (window, vm) =>
    {
        void Receive(uint number) => vm.AddEntry(LogEntry.CreateSamples(DateTime.Now, "Achse 1",
            new TraceSamples(Start.AddMilliseconds(number * 10), 1, number, 10, [new("Weg", "mm", false)], new float[100]), true));

        async Task<TraceWindow> Open()
        {
            Ui.Click(Ui.Item(window.lvLog.ContextMenu!.Items, "Kurven…"));
            var opened = window.OwnedWindows.OfType<TraceWindow>().Single();
            await opened.FirstRead;
            return opened;
        }

        Receive(0);
        var trace = await Open();
        trace.ShowSignal("Weg");
        TraceChoice Weg() => trace.lbValues.Items.Cast<TraceChoice>().Single();
        Assert.Equal(100, Weg().Signal.Count);
        Receive(100); // the list does not change
        await Wait.Until(() => Weg().Signal.Count == 200, "new samples");
        trace.Close();

        trace = await Open(); // nothing new since then
        trace.ShowSignal("Weg");
        Assert.Equal(200, Weg().Signal.Count);
        trace.Close();
    });

    [Fact]
    public Task Saved_logs_are_opened_from_the_menu() => Test(async (window, vm) =>
    {
        new CsvExportService { LogFilePath = _log }.Write([Entry(1), Entry(2)]);
        Ui.Click(window.btExtras);
        var item = Ui.Item(window.extrasMenu.Items, "Protokolle öffnen…");
        window.extrasMenu.IsOpen = false;
        await SystemDialog.ChooseFile(() => Ui.Click(item), null);
        await SystemDialog.ChooseFile(() => Ui.Click(item), _log);
        var saved = Ui.App.Windows.OfType<SavedLogWindow>().Single();
        await saved.Opened;
        Assert.Equal(2, saved.lvLog.Items.Count);
        saved.Close();
    });

    // ── USB and closing ───────────────────────────────────────────────────────

    [Fact]
    public Task Window_notices_a_usb_stick() => Test((window, vm) =>
    {
        IntPtr handle = new WindowInteropHelper(window).Handle, broadcast = Marshal.AllocHGlobal(20);
        Marshal.Copy([20, 2, 0, 1 << 4, 0], 0, broadcast, 5); // a volume with drive E
        SendMessage(handle, 0x0219, 0x8000, broadcast);
        Assert.Equal("Export (E:)", vm.UsbDriveLabel);
        SendMessage(handle, 0x0219, 0x8004, broadcast);
        Assert.Equal("Export", vm.UsbDriveLabel);
        Marshal.FreeHGlobal(broadcast);
        return Task.CompletedTask;
    });

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    [Fact]
    public Task Closing_warns_if_entries_are_not_saved() => Test(async (window, vm) =>
    {
        vm.LogFilePath = _folder.Path; // a folder can't be written
        vm.AddMessage("a", false);
        string text = await SystemDialog.AnswerMessage(window.Close, SystemDialog.No);
        Assert.Contains("2 Einträge sind nicht gespeichert", text);
        Assert.True(window.IsVisible);
        await SystemDialog.AnswerMessage(window.Close, SystemDialog.Yes);
        Assert.False(window.IsVisible);
    });
}
