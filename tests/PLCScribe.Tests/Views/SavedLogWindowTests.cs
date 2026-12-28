using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using PLCScribe.ViewModels;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests.Views;

public sealed class SavedLogWindowTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 24, 10, 0, 0);
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private string Write(string name, int count)
    {
        string path = _folder.File(name);
        new CsvExportService { LogFilePath = path }.Write(Enumerable.Range(0, count).Select(i => LogEntry.Create(
            Start.AddSeconds(i), i % 10 == 9 ? DateTime.MinValue : Start.AddSeconds(i), $"Nr. {i}", i % 2 == 0 ? $"r_X: {i}\r\n" : "", 3,
            i % 10 == 9 ? EntryType.App | EntryType.Error : EntryType.Controller, true)));
        return path;
    }

    private static Task Test(IReadOnlyList<string> paths, Func<SavedLogWindow, SavedLogViewModel, Task> test) => Ui.Run(async () =>
    {
        var window = new SavedLogWindow(paths);
        window.Show();
        window.Activate();
        await window.Opened;
        await Ui.Idle();
        await test(window, (SavedLogViewModel)window.DataContext);
        window.Close();
    });

    private static T Window<T>() where T : Window => Ui.App.Windows.OfType<T>().Single();

    [Fact]
    public Task One_file_is_shown_without_the_file_column() => Test([Write("Log.txt", 1000)], async (window, vm) =>
    {
        Assert.Equal("PLCScribe – Log.txt", window.Title);
        Assert.Equal("1.000 Einträge", vm.StatusText);
        Assert.Equal(1000, window.lvLog.Items.Count);
        Assert.DoesNotContain(window.colFile, ((GridView)window.lvLog.View).Columns);
        var row = (SavedLogRow)window.lvLog.Items[9]!;
        Assert.Equal(("Nr. 9", "Programm, Fehler", true, false, "24.12.2026 10:00:09:000", ""),
                     (row.Text, row.EntryTypeLabel, row.IsError, row.HasData, row.AddedFormatted, row.DeviceTimeFormatted));
        window.lvLog.ScrollIntoView(window.lvLog.Items[999]);
        await Ui.Idle();
        Assert.NotNull(window.lvLog.ItemContainerGenerator.ContainerFromIndex(999));
    });

    [Fact]
    public Task Several_files_show_where_an_entry_comes_from() => Test([Write("A.txt", 1), Write("B.txt", 1), _folder.File("C.txt")], (window, vm) =>
    {
        Assert.Equal("PLCScribe – 3 Protokolle", window.Title);
        Assert.Contains(window.colFile, ((GridView)window.lvLog.View).Columns);
        Assert.Equal(["A.txt", "B.txt"], window.lvLog.Items.Cast<SavedLogRow>().Select(r => r.File));
        Assert.Equal("Nicht geöffnet: C.txt: Datei oder Ordner nicht gefunden", vm.ErrorText);
        Assert.True(window.btTrace.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Missing_file_leaves_an_empty_window() => Test([_folder.File("C.txt")], (window, vm) =>
    {
        Assert.False(window.btTrace.IsEnabled);
        Assert.Equal(-1, vm.FindMatch(-1, forward: true));
        Assert.Equal("0 Einträge", vm.StatusText);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Search_and_filter_shorten_the_list() => Test([Write("Log.txt", 100)], async (window, vm) =>
    {
        window.tbSearch.Text = "Nr. 1";
        await Wait.Until(() => vm.StatusText == "11 von 100 Einträgen", "search");
        window.tbSearch.Text = "r_X: 98"; // only in the data
        await Wait.Until(() => window.lvLog.Items.Count == 1, "data");
        window.tbSearch.Text = "";
        vm.FilterError = false;
        await Wait.Until(() => window.lvLog.Items.Count == 90, "filter");
        Assert.Equal(-1, vm.IndexOf(9));
        Assert.Equal(9, vm.IndexOf(10));
        vm.FilterController = false;
        await Wait.Until(() => window.lvLog.Items.Count == 0, "filter");
        vm.FilterController = vm.FilterError = true;
        vm.FilterApp = false; // hides no errors, and the file has nothing else from the program
        await Wait.Until(() => window.lvLog.Items.Count == 100, "filter");
    });

    [Fact]
    public Task Columns_and_decoded_fields_have_filters() => Test([Write("A.txt", 100), Write("B.txt", 10)], async (window, vm) =>
    {
        Assert.False(window.btResetFilter.IsEnabled);
        window.columnMenu.IsOpen = true;
        var fields = Ui.Item(window.columnMenu.Items, "Werte aus den Daten");
        await Wait.Until(() => fields.Items[0] is MenuItem { Header: "r__X" }, "names");
        Ui.Click((MenuItem)fields.Items[0]!);
        window.columnMenu.IsOpen = false;
        await Ui.Idle();
        Assert.Contains("r_X", ((GridView)window.lvLog.View).Columns.Select(c => c.Header.ToString()));

        var box = Ui.Find<TextBox>(window, b => b.DataContext is LogColumn { Name: "r_X" });
        box.Focus();
        box.Text = "10-20";
        Assert.True(Ui.Press(box, Key.Enter));
        await Wait.Until(() => vm.StatusText == "6 von 110 Einträgen", "field");
        await Ui.Idle();
        Ui.Find<TextBlock>(window.lvLog, b => b.Text == "14");
        Ui.DoubleClick(box);
        Assert.False(window.dataPanel.IsVisible);
        Assert.True(Ui.Press(box, Key.Down));
        Assert.Equal(0, window.lvLog.SelectedIndex);

        window.tbSearch.Text = "fehlt";
        await Wait.Until(() => window.lvLog.Items.Count == 0, "nothing found");
        Assert.True(Ui.Press(box, Key.Down)); // nowhere to go
        Ui.Click(window.btNext);
        Assert.Equal(-1, window.lvLog.SelectedIndex);
        window.btResetFilter.Command.Execute(null);
        await Wait.Until(() => vm.StatusText == "110 Einträge", "reset");
        Assert.Equal("", box.Text);
        Assert.False(window.btResetFilter.IsEnabled);

        Ui.Click(window.miFilterValue); // no cell yet
        window.lvLog.SelectedIndex = 0;
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.True(window.miFilterValue.IsEnabled);
        Ui.AnnounceMenu(window.lvLog); // below the entries
        Assert.False(window.miFilterValue.IsEnabled);
        Assert.True(window.Columns.PrepareFilter(window.lvLog.Items[0], 40));
        Ui.Click(window.miFilterValue);
        await Wait.Until(() => vm.StatusText == "2 von 110 Einträgen", "same second");
        vm.Columns.Clear();
        vm.Columns["Datei"].FilterText = "b.";
        await Wait.Until(() => vm.StatusText == "10 von 110 Einträgen", "file");
        Assert.Equal("B.txt", vm.Columns["Datei"].FilterTextFor(((SavedLogRow)window.lvLog.Items[0]!).Entry, "B.txt"));
    });

    [Fact]
    public Task Arrows_go_from_match_to_match() => Test([Write("Log.txt", 100)], async (window, vm) =>
    {
        async Task Go(Action action, int expected)
        {
            action();
            await Wait.Until(() => window.lvLog.SelectedIndex == expected, $"entry {expected}");
        }

        Ui.Click(window.btNext); // nothing to search yet
        Assert.True(window.tbSearch.IsKeyboardFocused);
        window.cbOnlyMatches.IsChecked = false;
        window.tbSearch.Text = "Nr. 1";
        await Go(() => Ui.Press(window.tbSearch, Key.Enter), 1);
        Assert.Equal("100 Einträge, 11 Treffer", vm.StatusText);
        Assert.Equal("Nr. 1", vm.HighlightText);
        await Go(() => Ui.Press(window.lvLog, Key.F3), 10);
        await Go(() => Ui.Click(window.btPrevious), 1);
        await Go(() => Ui.Click(window.btPrevious), 19); // continues at the other end
        await Go(() => Ui.Click(window.btNext), 1);
        await Go(() => window.lvLog.SelectedIndex = 50, 50);
        await Go(() => Ui.Click(window.btPrevious), 19); // from an entry that is no match
        window.lvLog.SelectedIndex = 5;
        await Go(() => Ui.Click(window.btNext), 10);
        window.lvLog.SelectedIndex = -1;
        await Go(() => Ui.Click(window.btPrevious), 19);

        vm.Columns["Text"].FilterText = "9"; // Nr. 9, 19, 29 …
        await Wait.Until(() => vm.StatusText == "19 von 100 Einträgen, 1 Treffer", "filter");
        window.lvLog.SelectedIndex = 0;
        await Go(() => Ui.Click(window.btNext), 1);
        vm.Columns.Clear();

        window.cbOnlyMatches.IsChecked = true;
        await Wait.Until(() => vm.StatusText == "11 von 100 Einträgen", "only matches");
        window.lvLog.SelectedIndex = -1;
        await Go(() => Ui.Click(window.btNext), 0);
        await Go(() => Ui.Click(window.btPrevious), 10);
        await Go(() => Ui.Click(window.btNext), 0);

        window.tbSearch.Focus();
        Assert.True(Ui.Press(window.tbSearch, Key.Escape));
        await Wait.Until(() => vm.StatusText == "100 Einträge", "all entries");
        window.lvLog.Focus();
        Ui.WithCtrl(() => Assert.True(Ui.Press(window.lvLog, Key.F)));
        Assert.True(window.tbSearch.IsKeyboardFocused);
    });

    [Fact]
    public Task Groups_of_samples_are_hidden_at_first() => Test([_folder.File("Log.txt",
        "24.12.2026 10:00:00:000;;Meldung\r\n24.12.2026 10:00:01:000;24.12.2026 10:00:01:000;Achse\r\n"
        + "    # Art: Steuerung, Binär\r\n    # Trace 1 ab Wert 0 alle 10 ms: x\r\n    # 1\r\n")], async (window, vm) =>
    {
        Assert.Equal(Visibility.Visible, window.cbBinary.Visibility);
        Assert.Single(window.lvLog.Items);
        vm.FilterBinary = true;
        await Wait.Until(() => window.lvLog.Items.Count == 2, "groups");
    });

    [Fact]
    public Task Data_below_the_list_follow_the_selection() => Test([Write("Log.txt", 20)], async (window, _) =>
    {
        Ui.DoubleClick(window.lvLog); // nothing selected
        window.lvLog.SelectedIndex = 1; // no data
        Assert.False(Ui.Press(window.lvLog, Key.A));
        Assert.True(Ui.Press(window.lvLog, Key.Enter));
        Assert.False(window.dataPanel.IsVisible);

        Ui.Click(Ui.Find<Button>(window.lvLog, b => b is not BookmarkStar && b.DataContext is SavedLogRow { Row: 2 }));
        Assert.Equal(2, window.lvLog.SelectedIndex);
        await Ui.Idle();
        var data = window.dataPanel.tbData;
        Assert.True(data.IsVisible);
        Assert.Equal("r_X: 2\r\n", data.Text);
        window.lvLog.SelectedIndex = 4;
        Assert.Equal("r_X: 4\r\n", data.Text);
        Ui.DoubleClick(window.lvLog);
        Ui.Click(window.dataPanel.btClose);
        Assert.False(window.dataPanel.IsVisible);
        Assert.Same(window.lvLog.ItemContainerGenerator.ContainerFromIndex(4), Keyboard.FocusedElement);
    });

    [Fact]
    public Task Value_in_the_data_can_be_shown_as_a_curve() => Test([Write("Log.txt", 20)], async (window, vm) =>
    {
        window.lvLog.SelectedIndex = 2;
        Ui.DoubleClick(window.lvLog);
        var data = window.dataPanel.tbData;
        await Ui.Idle();
        Assert.Null(data.NameAt(-1));
        Ui.Click(data.miCurve); // no line was clicked
        data.OpenMenu(3);
        Assert.Equal("„r__X“ als Kurve anzeigen", data.miCurve.Header);
        data.OpenMenu(-1);
        Assert.False(data.miCurve.IsEnabled);
        data.OpenMenu(3);
        Ui.Click(data.miCurve);

        var trace = Window<TraceWindow>();
        await trace.FirstRead;
        Assert.Single(trace.lbValues.Items);
        window.lvLog.SelectedIndex = 5;
        Assert.Equal(Start.AddSeconds(5).Ticks, trace.view.Cursor1);

        // A click on a message in the curves selects it in the list
        async Task ClickMessage(int second)
        {
            await Ui.Idle(); // the marks move when curves are added
            var at = new Point(trace.view.PositionOf(Start.AddSeconds(second).Ticks), trace.view.MessageTrack.Top + 5);
            trace.view.BeginDrag(at);
            trace.view.EndDrag(at, second: false);
        }
        await ClickMessage(8);
        Assert.Equal(8, window.lvLog.SelectedIndex);

        vm.FilterController = false;
        await Wait.Until(() => window.lvLog.Items.Count == 2, "filter");
        await ClickMessage(8);
        Assert.StartsWith("Der Eintrag ist in der Liste nicht sichtbar", vm.StatusText);

        // A bookmark is in the file at once and still there when the curves are opened again
        trace.btSignals.IsChecked = false;
        Ui.Click(trace.btBookmark);
        trace.bookmarkEditor.tbComment.Text = "Ventil";
        Ui.Click(trace.bookmarkEditor.btSave);
        Assert.EndsWith(";Ventil", File.ReadLines(vm.Bookmarks.All[0].File).Last());

        trace.Close();
        Ui.Click(window.btTrace);
        Assert.NotSame(trace, Window<TraceWindow>());
        await Window<TraceWindow>().FirstRead;
        await Ui.Idle();
        Assert.Equal(20, Window<TraceWindow>().view.BookmarkTrack.Height);
    });

    [Fact]
    public Task Bookmarks_can_be_set_listed_and_filtered() => Test([Write("A.txt", 20), Write("B.txt", 20)], async (window, vm) =>
    {
        BookmarkStar Star(int index) => Ui.Find<BookmarkStar>(window.lvLog.ItemContainerGenerator.ContainerFromIndex(index));
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.False(window.miBookmark.IsEnabled);
        Ui.WithCtrl(() => Ui.Press(window.lvLog, Key.B)); // nothing selected
        Assert.False(window.bookmarkEditor.IsOpen);

        // The entries of both files have the same times
        Assert.Equal(["A.txt", "B.txt"], new[] { 4, 5 }.Select(i => ((SavedLogRow)window.lvLog.Items[i]!).File).Order());
        Ui.Click(Star(4));
        window.bookmarkEditor.tbComment.Text = "Ventil";
        Ui.Click(window.bookmarkEditor.btSave);
        await Ui.Idle();
        Assert.True(Star(4).HasBookmark);
        Assert.False(Star(5).HasBookmark);
        Assert.True(window.lvLog.IsKeyboardFocusWithin);

        window.lvLog.SelectedIndex = 10;
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Ui.Click(window.miBookmark);
        await Ui.Idle();
        Ui.Click(window.bookmarkEditor.btSave);

        Ui.Click(window.btBookmarks);
        Ui.Click(window.btBookmarks);
        var list = Window<BookmarkListWindow>();
        var rows = (BookmarkListViewModel)list.DataContext;
        await rows.Loaded;
        Assert.Contains(list.colFile, ((GridView)list.lvBookmarks.View).Columns);
        Assert.Equal([((SavedLogRow)window.lvLog.Items[4]!).File, ((SavedLogRow)window.lvLog.Items[10]!).File], rows.Rows.Select(r => r.File));
        rows.Selected = rows.Rows[0];
        Ui.Click(list.btGoTo);
        Assert.Equal(4, window.lvLog.SelectedIndex);
        list.Close();

        window.cbOnlyBookmarks.IsChecked = true;
        await Wait.Until(() => vm.StatusText == "4 von 40 Einträgen", "filter"); // the time is the same in both files
        window.lvLog.SelectedItem = window.lvLog.Items.Cast<SavedLogRow>().Single(r => vm.Marks.Find(r.Entry, r.Path) is { Comment: "Ventil" });
        Ui.AnnounceMenu(window.lvLog, byMouse: false);
        Assert.Equal("Lesezeichen bearbeiten…", window.miBookmark.Header);
        Ui.Click(window.miDeleteBookmark);
        await Wait.Until(() => vm.StatusText == "2 von 40 Einträgen", "deleted");
        window.btResetFilter.Command.Execute(null);
        await Wait.Until(() => vm.StatusText == "40 Einträge", "reset");
        Assert.False(window.cbOnlyBookmarks.IsChecked);

        // Without an entry of its own, a bookmark leads to the visible one before it
        vm.Columns["Text"].FilterText = "Nr. 3";
        await Wait.Until(() => vm.StatusText == "2 von 40 Einträgen", "text");
        string file = vm.Log!.Files[0];
        Assert.Equal(1, vm.IndexOf(new Bookmark(Start.AddSeconds(7.5), Start, "", file)));
        Assert.Equal(-1, vm.IndexOf(new Bookmark(Start.AddSeconds(1.5), Start, "", file)));
        Assert.Equal(-1, vm.IndexOf(new Bookmark(Start.AddSeconds(-1), Start, "", file)));
        Assert.Equal(-1, vm.IndexOf(new Bookmark(Start.AddSeconds(5), Start.AddSeconds(5), "", file))); // hidden
    });

    [Fact]
    public Task Bookmark_that_cannot_be_deleted_opens_the_editor() => Test([Write("Log.txt", 3)], (window, vm) =>
    {
        window.lvLog.SelectedIndex = 1;
        var row = (SavedLogRow)window.lvLog.SelectedItem;
        Assert.Equal("", vm.Bookmarks.Set(Bookmark.For(row.Entry, row.Path)));
        File.SetAttributes(row.Path, FileAttributes.ReadOnly);
        try { Ui.Click(window.miDeleteBookmark); }
        finally { File.SetAttributes(row.Path, FileAttributes.Normal); }
        Assert.True(window.bookmarkEditor.IsOpen);
        Assert.StartsWith("Nicht gespeichert", window.bookmarkEditor.tbError.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Window_can_be_closed_while_it_opens() => Ui.Run(async () =>
    {
        var window = new SavedLogWindow([Write("Log.txt", 1000)]);
        window.Show();
        window.Close();
        await window.Opened;
        Assert.Null(((SavedLogViewModel)window.DataContext).Rows);
    });

    [Fact]
    public Task Search_reports_a_file_that_has_gone() => Test([Write("Log.txt", 10)], async (window, vm) =>
    {
        vm.Log!.Dispose(); // as if the USB stick was removed
        Assert.Empty(await vm.FindFieldsAsync());
        window.tbSearch.Text = "x";
        await Wait.Until(() => vm.StatusText.StartsWith("Suche nicht möglich"), "error");
        Ui.Click(window.btTrace);
        var trace = Window<TraceWindow>();
        await trace.FirstRead;
        Assert.StartsWith("Werte können nicht gelesen werden", trace.tbHint.Text);
    });
}
