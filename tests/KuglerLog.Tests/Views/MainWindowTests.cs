using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using KuglerLog.ViewModels;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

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

        Scroller(window).ScrollToEnd();
        await Ui.Idle();
        await AddMessages(vm, 5);
        Assert.True(IsAtEnd(window));

        window.Height += 100;
        await Ui.Idle();
        Assert.True(IsAtEnd(window));
    });

    [Fact]
    public Task List_stays_where_it_is_while_it_has_the_focus() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        Ui.MouseDown(window.lvLog);
        window.lvLog.SelectedIndex = 199;
        ((ListViewItem)window.lvLog.ItemContainerGenerator.ContainerFromIndex(199)).Focus();
        Assert.True(window.lvLog.IsKeyboardFocusWithin);
        await AddMessages(vm, 50);
        Assert.False(IsAtEnd(window));

        window.tbSearch.Focus();
        await AddMessages(vm, 1);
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
        await AddMessages(vm, 20);
        Assert.False(IsAtEnd(window)); // the menu belongs to the list

        menu.IsOpen = false;
        await Wait.Until(() => window.lvLog.IsKeyboardFocusWithin, "focus in the list");

        // Without the focus in the list, closing the menu changes nothing
        window.tbSearch.Focus();
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
        await Ui.Idle();
        Assert.True(window.tbSearch.IsKeyboardFocused);
    });

    [Fact]
    public Task Menu_that_loses_the_focus_to_another_control_releases_the_list() => Test(async (window, vm) =>
    {
        await AddMessages(vm, 200);
        window.lvLog.Focus();
        var menu = window.lvLog.ContextMenu!;
        menu.IsOpen = true;
        await Wait.Until(() => menu.IsKeyboardFocusWithin, "focus in the menu");
        menu.IsOpen = false;
        window.tbSearch.Focus();
        await Ui.Idle();
        await AddMessages(vm, 1);
        Assert.True(IsAtEnd(window));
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
        string[] all = ["Hinzugefügt", "Zeit", "Text", "Daten", "Typ"];
        string[] Visible() => columns.Select(c => (string)c.Header).ToArray();

        async Task Toggle(string header)
        {
            window.columnMenu.IsOpen = true;
            await Ui.Idle();
            Assert.Equal(all, window.columnMenu.Items.Cast<MenuItem>().Select(i => (string)i.Header));
            var item = Ui.Item(window.columnMenu.Items, header);
            Assert.Equal(Visible().Contains(header), item.IsChecked);
            Assert.Equal(Visible() is not [var last] || last != header, item.IsEnabled); // one has to stay
            if (item.IsEnabled) Ui.Click(item);
            window.columnMenu.IsOpen = false;
            await Ui.Idle();
        }

        Assert.Equal(all, Visible());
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
        Assert.Equal(all, Visible());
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
        ((GridView)window.lvLog.View).Columns[0].Width += 50;
        await Ui.Idle();
        Assert.Equal(width + 150, window.colText.Width, 1.0);
        window.Width = window.MinWidth;
        ((GridView)window.lvLog.View).Columns[0].Width = 600;
        await Ui.Idle();
        Assert.Equal(100, window.colText.Width);
    });

    // ── Data window ───────────────────────────────────────────────────────────

    private static DataDisplayWindow? DataWindowOf(MainWindow window) =>
        window.OwnedWindows.OfType<DataDisplayWindow>().SingleOrDefault();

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

        Ui.Click(Link(1));
        await Ui.Idle();
        Assert.Equal("Daten a", Ui.Find<TextBox>(DataWindowOf(window)!).Text);
        Assert.Equal(1, window.lvLog.SelectedIndex);
        Assert.True(window.IsActive);
        Assert.Same(Row(1), Keyboard.FocusedElement);

        window.lvLog.SelectedIndex = 0;
        await Ui.Idle();
        Assert.Equal("Keine Daten", Ui.Find<TextBox>(DataWindowOf(window)!).Text);
        DataWindowOf(window)!.Close();

        window.lvLog.SelectedIndex = 1;
        Assert.True(Ui.Press(window.lvLog, Key.Enter));
        Assert.NotNull(DataWindowOf(window));
    });

    [Fact]
    public Task Double_click_opens_the_data_window_which_follows_the_selection() => Test(async (window, vm) =>
    {
        DataDisplayWindow? DataWindow() => DataWindowOf(window);
        vm.AddMessage("leer", false);
        vm.AddMessage("a", false, "Daten a");
        vm.AddMessage("b", false, "Daten b");
        await Ui.Idle();

        Ui.DoubleClick(window.lvLog); // nothing selected
        window.lvLog.SelectedIndex = 0;
        Ui.DoubleClick(window.lvLog); // no data
        Assert.Null(DataWindow());

        window.lvLog.SelectedIndex = 1;
        Ui.DoubleClick(window.lvLog);
        await Ui.Idle();
        Assert.Equal("Daten a", Ui.Find<TextBox>(DataWindow()!).Text);
        window.lvLog.SelectedIndex = 2;
        await Ui.Idle();
        Assert.Equal("Daten b", Ui.Find<TextBox>(DataWindow()!).Text);
        Assert.EndsWith("  b", DataWindow()!.Title);

        DataWindow()!.Close();
        window.lvLog.SelectedIndex = 1;
        Assert.Null(DataWindow());
    });

    // ── Menus and buttons ─────────────────────────────────────────────────────

    [Fact]
    public Task Toolbar_and_menu_change_the_view_model() => Test(async (window, vm) =>
    {
        window.tbIp.Text = "10.0.0.1";
        window.tbPort.Text = "1234";
        window.tbSearch.Text = "abc";
        window.cbSearchScope.SelectedIndex = 3;
        Assert.Equal(("10.0.0.1", "1234", "abc", SearchScope.Text), (vm.IpAddress, vm.Port, vm.SearchText, vm.SearchScope));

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
        Assert.NotEqual(window.FindResource("ErrorBrush"), Row(0).BorderBrush);
        Assert.Equal(window.FindResource("ErrorBrush"), Row(1).BorderBrush);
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
        var button = Ui.Find<Button>(window, b => b.ToolTip as string == "Protokolldatei auswählen");
        await SystemDialog.ChooseFile(() => Ui.Click(button), null);
        Assert.Equal(_log, vm.LogFilePath);
        await SystemDialog.ChooseFile(() => Ui.Click(button), _folder.File("Neu.txt"));
        Assert.Equal(_folder.File("Neu.txt"), vm.LogFilePath);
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
    public Task Decoder_editor_opens_from_the_menu() => Test((window, _) =>
    {
        // The editor blocks until it is closed
        var editor = Ui.App.Dispatcher.InvokeAsync(async () =>
        {
            await Wait.Until(() => window.OwnedWindows.OfType<DecoderEditorWindow>().Any(w => w.IsLoaded), "editor");
            window.OwnedWindows[0].Close();
        });
        Ui.Click(Ui.Item(window.lvLog.ContextMenu!.Items, "Decoder…"));
        Assert.Empty(window.OwnedWindows);
        return editor.Task.Unwrap();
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
        Ui.Click(trace.btSaveBookmark);
        Assert.True(Assert.Single(vm.Bookmarks.All).IsFor(vm.FilteredEntries[5]));

        // New values arrive while the window is open
        long end = trace.view.To;
        vm.AddEntry(Entry(60));
        await Wait.Until(() => trace.view.To > end, "new value");

        window.lvLog.SelectedIndex = 2;
        Ui.DoubleClick(window.lvLog);
        var data = window.OwnedWindows.OfType<DataDisplayWindow>().Single();
        data.OpenMenu(1);
        Ui.Click(data.miCurve);
        Assert.Single(trace.lbValues.Items);
        trace.Close();
        data.Close();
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
