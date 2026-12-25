using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using KuglerLog.ViewModels;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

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
        Assert.Equal("Kugler Log – Log.txt", window.Title);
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
        Assert.Equal("Kugler Log – 3 Protokolle", window.Title);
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
        Assert.Equal("0 Einträge", vm.StatusText);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Search_and_filter_shorten_the_list() => Test([Write("Log.txt", 100)], async (window, vm) =>
    {
        window.tbSearch.Text = "Nr. 1";
        await Wait.Until(() => vm.StatusText == "11 von 100 Einträgen", "search");
        window.cbSearchScope.SelectedIndex = (int)SearchScope.Type;
        await Wait.Until(() => window.lvLog.Items.Count == 0, "scope");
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
    public Task Data_window_follows_the_selection() => Test([Write("Log.txt", 20)], async (window, _) =>
    {
        Ui.DoubleClick(window.lvLog); // nothing selected
        window.lvLog.SelectedIndex = 1; // no data
        Assert.False(Ui.Press(window.lvLog, Key.A));
        Assert.True(Ui.Press(window.lvLog, Key.Enter));
        Assert.Empty(Ui.App.Windows.OfType<DataDisplayWindow>());

        Ui.Click(Ui.Find<Button>(window.lvLog, b => b.DataContext is SavedLogRow { Row: 2 }));
        Assert.Equal(2, window.lvLog.SelectedIndex);
        var data = Window<DataDisplayWindow>();
        Assert.Equal("r_X: 2\r\n", data.tbData.Text);
        window.lvLog.SelectedIndex = 4;
        Assert.Equal("r_X: 4\r\n", data.tbData.Text);
        Ui.DoubleClick(window.lvLog);
        await Ui.Idle();
        data.Close();
        Ui.DoubleClick(window.lvLog);
        Assert.NotSame(data, Window<DataDisplayWindow>());
    });

    [Fact]
    public Task Value_in_the_data_window_can_be_shown_as_a_curve() => Test([Write("Log.txt", 20)], async (window, vm) =>
    {
        window.lvLog.SelectedIndex = 2;
        Ui.DoubleClick(window.lvLog);
        var data = Window<DataDisplayWindow>();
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
        trace.tbComment.Text = "Ventil";
        Ui.Click(trace.btSaveBookmark);
        Assert.EndsWith(";Ventil", File.ReadLines(vm.Bookmarks!.All[0].File).Last());

        trace.Close();
        Ui.Click(window.btTrace);
        Assert.NotSame(trace, Window<TraceWindow>());
        await Window<TraceWindow>().FirstRead;
        await Ui.Idle();
        Assert.Equal(20, Window<TraceWindow>().view.BookmarkTrack.Height);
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
        window.tbSearch.Text = "x";
        await Wait.Until(() => vm.StatusText.StartsWith("Suche nicht möglich"), "error");
        Ui.Click(window.btTrace);
        var trace = Window<TraceWindow>();
        await trace.FirstRead;
        Assert.StartsWith("Werte können nicht gelesen werden", trace.tbHint.Text);
    });
}
