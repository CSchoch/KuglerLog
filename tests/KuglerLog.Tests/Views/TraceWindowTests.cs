using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KuglerLog.Models;
using KuglerLog.Tests.Support;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

public sealed class TraceWindowTests
{
    private static readonly DateTime Start = new(2026, 12, 24, 10, 0, 0);
    private static long At(double second) => Start.AddSeconds(second).Ticks;

    private static LogEntry Entry(double second, string data = "", bool isError = false) => LogEntry.Create(
        Start.AddSeconds(second), Start.AddSeconds(second), "", data, 3,
        isError ? EntryType.Controller | EntryType.Error : EntryType.Controller, true);

    private static List<LogEntry> Entries(int count) => Enumerable.Range(0, count)
        .Select(i => Entry(i, $"r_X: {i}\r\nr_Y: {i * 100}\r\nb_Z: {(i % 5 == 0 ? "TRUE" : "FALSE")}", i == 20)).ToList();

    private static Task<TraceData?> Read(List<LogEntry> entries) => Task.FromResult<TraceData?>(TraceData.Build(new ListRows([.. entries])));

    private static Task Test(List<LogEntry> entries, Func<TraceWindow, TraceView, Task> test, bool isLive = false) => Ui.Run(async () =>
    {
        var window = new TraceWindow(_ => Read(entries), isLive) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Show();
        window.Activate();
        await window.FirstRead;
        await Ui.Idle();
        await test(window, window.view);
        window.Close();
    });

    private static TraceChoice Choice(TraceWindow window, string name) =>
        window.lbSignals.Items.Cast<TraceChoice>().First(c => c.Label == name);

    [Fact]
    public Task Signals_are_offered_and_selected() => Test(Entries(61), async (window, view) =>
    {
        Assert.True(window.signalList.IsOpen);
        Assert.Contains("Signale…", window.tbHint.Text);
        Assert.Equal(["r_X  (61)", "r_Y  (61)", "b_Z  (61)"], window.lbSignals.Items.Cast<TraceChoice>().Select(c => c.LabelWithCount));

        window.tbSignal.Text = "y";
        Assert.Single(window.lbSignals.Items);
        window.tbSignal.Text = "";
        Assert.False(Ui.Press(window.lbSignals, Key.Space)); // nothing selected
        window.lbSignals.SelectedIndex = 0;
        Assert.True(Ui.Press(window.lbSignals, Key.Space));
        Choice(window, "b_Z").IsSelected = true;
        Choice(window, "r_Y").IsSelected = true;
        Assert.Equal(["r_X", "b_Z", "r_Y"], window.lbValues.Items.Cast<TraceChoice>().Select(c => c.Label));
        Assert.Equal(Visibility.Collapsed, window.tbHint.Visibility);

        view.SetCursors(At(10), At(14));
        var x = Choice(window, "r_X");
        Assert.Equal(("10", "14", "4"), (x.First, x.Second, x.Difference));
        var z = Choice(window, "b_Z");
        Assert.Equal(("TRUE", "FALSE", ""), (z.First, z.Second, z.Difference));
        Assert.Equal("T1  24.12.2026 10:00:10:000     T2  24.12.2026 10:00:14:000     Δt  4,000 s", window.tbCursors.Text);

        // A signal keeps its colour, and a free one is used again
        var color = Choice(window, "r_Y").Pen;
        x.IsSelected = false;
        Assert.Same(color, Choice(window, "r_Y").Pen);
        Assert.Equal(2, window.lbValues.Items.Count);

        RaiseKey(window.tbSignal, Key.A);
        RaiseKey(window.tbSignal, Key.Escape);
        await Ui.Idle();
        Assert.False(window.signalList.IsOpen);
        Assert.True(window.btSignals.IsHitTestVisible);
    });

    private static void RaiseKey(UIElement element, Key key) => element.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });

    [Fact]
    public Task More_than_eight_signals_get_dashed_lines() =>
        Test([Entry(0, string.Join("\r\n", Enumerable.Range(0, 10).Select(i => $"x{i}: 1"))), Entry(1)], (window, _) =>
        {
            for (int i = 0; i < 10; i++) window.ShowSignal($"x{i}");
            var pens = window.lbValues.Items.Cast<TraceChoice>().Select(c => c.Pen!).ToList();
            Assert.Equal(((SolidColorBrush)pens[0].Brush).Color, ((SolidColorBrush)pens[8].Brush).Color);
            Assert.Empty(pens[7].DashStyle.Dashes);
            Assert.NotEmpty(pens[8].DashStyle.Dashes);
            return Task.CompletedTask;
        });

    [Fact]
    public Task Log_without_values_says_so() => Test([Entry(0, "str_X: abc")], (window, view) =>
    {
        Assert.StartsWith("Keine Werte gefunden", window.tbHint.Text);
        Assert.False(window.btSave.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Empty_log_can_be_clicked() => Test([], (window, view) =>
    {
        Assert.Equal("", window.tbCursors.Text);
        MouseButton(view, Mouse.MouseDownEvent);
        MouseButton(view, Mouse.MouseUpEvent);
        return Task.CompletedTask;
    });

    private static void MouseButton(UIElement element, RoutedEvent mouseEvent) => element.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = mouseEvent });

    [Fact]
    public Task View_is_zoomed_and_moved() => Test(Entries(61), async (window, view) =>
    {
        window.ShowSignal("r_X");
        long from = view.From, to = view.To;
        Assert.True(from < At(0) && to > At(60));

        view.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent });
        Assert.True(view.To - view.From < to - from);
        view.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent });

        view.Zoom(0.5, At(30));
        Assert.Equal((to - from) / 2.0, view.To - view.From, 10_000.0);
        long before = view.From;
        view.BeginDrag(new Point(300, 50));
        view.DragTo(new Point(301, 50)); // not moved yet
        Assert.Equal(before, view.From);
        view.DragTo(new Point(250, 50));
        Assert.True(view.From > before);
        view.EndDrag(new Point(250, 50), false);

        view.Zoom(1e-9, At(30));
        Assert.Equal(TimeSpan.FromMilliseconds(10).Ticks, view.To - view.From);
        await Ui.Idle(); // draws milliseconds
        view.Zoom(1e12, At(30));
        await Ui.Idle();
        view.SetRange(At(1_000_000), At(1_000_060));
        Assert.True(view.From < At(61)); // some of the data stays visible

        Ui.Click(Ui.Find<Button>(window, b => b.Content is "_Alles zeigen"));
        Assert.Equal((from, to), (view.From, view.To));
    });

    [Fact]
    public Task Cursors_are_moved_with_the_mouse() => Test(Entries(61), (window, view) =>
    {
        window.ShowSignal("r_X");
        view.SetCursors(At(20), At(40));
        double y = 50, first = view.PositionOf(At(20)), second = view.PositionOf(At(40)), target = view.PositionOf(At(30));

        view.BeginDrag(new Point(first, y));
        view.DragTo(new Point(target + 1, y)); // snaps to the point
        view.EndDrag(new Point(target + 1, y), false);
        Assert.Equal((At(30), At(40)), (view.Cursor1, view.Cursor2));

        view.BeginDrag(new Point(second, y));
        view.DragTo(new Point(view.PositionOf(At(50)), y));
        view.EndDrag(new Point(0, y), false);
        Assert.Equal((At(30), At(50)), (view.Cursor1, view.Cursor2));

        // A click without moving puts a cursor there
        void Click(double x, bool shift)
        {
            view.BeginDrag(new Point(x, y));
            view.EndDrag(new Point(x, y), shift);
        }
        Click(view.PositionOf(At(10)), false);
        Click(view.PositionOf(At(12)), true);
        Click(5, false); // beside the curves
        Assert.Equal((At(10), At(12)), (view.Cursor1, view.Cursor2));

        // Both on the same place: the direction decides which one is taken
        view.SetCursors(At(10), At(10));
        Click(view.PositionOf(At(10)) + 2, false);
        view.Zoom(0.2, At(50));
        Ui.Click(window.btCursors);
        Assert.InRange(view.Cursor1, view.From, view.Cursor2);
        Assert.InRange(view.Cursor2, view.Cursor1, view.To);

        // Through the events of the mouse
        MouseButton(view, Mouse.MouseDownEvent);
        view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent });
        MouseButton(view, Mouse.MouseUpEvent);
        view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent });
        return Task.CompletedTask;
    });

    [Fact]
    public Task Keys_move_the_view_and_the_cursors() => Test(Entries(61), (window, view) =>
    {
        window.ShowSignal("r_X");
        view.SetCursors(At(20), At(40));
        Assert.True(view.HandleKey(Key.Right, ModifierKeys.Control));
        Assert.True(view.HandleKey(Key.Left, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal((At(21), At(39)), (view.Cursor1, view.Cursor2));

        view.HandleKey(Key.Add, ModifierKeys.None);
        long from = view.From;
        view.HandleKey(Key.Right, ModifierKeys.None);
        Assert.True(view.From > from);
        view.HandleKey(Key.Left, ModifierKeys.None);
        view.HandleKey(Key.Subtract, ModifierKeys.None);

        view.SetRange(At(50), At(55));
        view.HandleKey(Key.Left, ModifierKeys.Control); // the view follows the cursor
        Assert.InRange(At(20), view.From, view.To);
        view.SetCursors(At(0), At(40));
        view.HandleKey(Key.Left, ModifierKeys.Control); // there is no point before
        Assert.Equal(At(0), view.Cursor1);

        RaiseKey(view, Key.Home);
        Assert.True(view.From < At(0) && view.To > At(60));
        Assert.False(view.HandleKey(Key.F5, ModifierKeys.None));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Message_is_chosen_by_its_mark() => Test(Entries(61), (window, view) =>
    {
        int? row = null;
        window.RowChosen += (_, r) => row = r;
        var at = new Point(view.PositionOf(At(20)) + 2, view.MessageTrack.Top + 5);
        view.BeginDrag(at);
        view.EndDrag(at, false);
        Assert.Equal(20, row);
        Assert.Equal(At(20), view.Cursor1);

        view.SetRange(At(50), At(55));
        window.ShowRow(10);
        Assert.Equal(At(10), view.Cursor1);
        Assert.InRange(At(10), view.From, view.To);
        window.ShowRow(-1);
        Assert.Equal(At(10), view.Cursor1);
        return Task.CompletedTask;
    });

    /// <summary>Number of pixels in the colour of a signal.</summary>
    private static int Pixels(FrameworkElement element, Color color, Func<int, int, bool>? where = null)
    {
        int width = (int)element.ActualWidth, height = (int)element.ActualHeight;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        int wanted = color.R << 16 | color.G << 8 | color.B, count = 0;
        for (int i = 0; i < pixels.Length; i++)
            if ((pixels[i] & 0xFFFFFF) == wanted && where?.Invoke(i % width, i / width) != false) count++;
        return count;
    }

    [Fact]
    public Task Curves_are_drawn_separately_or_together()
    {
        var entries = Entries(61);
        entries.RemoveRange(30, 20);
        entries.Insert(30, LogEntry.Create(Start.AddSeconds(30), DateTime.MinValue, "Verbindung getrennt", "", 0, EntryType.App, true));
        return Test(entries, async (window, view) =>
        {
            foreach (string name in (string[])["r_X", "r_Y", "b_Z"]) window.ShowSignal(name);
            window.btSignals.IsChecked = false;
            await Ui.Idle();
            var colors = window.lbValues.Items.Cast<TraceChoice>().Select(c => ((SolidColorBrush)c.Pen!.Brush).Color).ToList();
            foreach (var color in colors) Assert.True(Pixels(view, color) > 100);

            // Nothing is drawn while the connection was lost
            double left = view.PositionOf(At(31)), right = view.PositionOf(At(49));
            Assert.Equal(0, Pixels(view, colors[0], (x, y) => x > left && x < right));

            window.rbOverlay.IsChecked = true;
            await Ui.Idle();
            foreach (var color in colors) Assert.True(Pixels(view, color) > 100);
        });
    }

    [Fact]
    public Task Many_points_and_equal_values_are_drawn()
    {
        var entries = Enumerable.Range(0, 20_000)
            .Select(i => Entry(i * 0.001, $"r_X: {Math.Sin(i) * 1e9}\r\nr_Same: 5\r\nr_Zero: 0\r\nr_Tiny: {(i % 2) * 1e-9:F12}".Replace(',', '.'))).ToList();
        return Test(entries, async (window, view) =>
        {
            foreach (string name in (string[])["r_X", "r_Same", "r_Zero", "r_Tiny"]) window.ShowSignal(name);
            await Ui.Idle();
            foreach (TraceChoice choice in window.lbValues.Items)
                Assert.True(Pixels(view, ((SolidColorBrush)choice.Pen!.Brush).Color) > 100, choice.Label);
            view.SetRange(At(-20), At(-9)); // nothing there
            await Ui.Idle();
        });
    }

    [Fact]
    public Task Running_list_adds_new_values()
    {
        var entries = Entries(30);
        return Test(entries, async (window, view) =>
        {
            window.ShowSignal("r_X");
            window.ShowSignal("r_New"); // appears as soon as there is a value
            Assert.Single(window.lbValues.Items);
            long to = view.To;
            entries.Add(Entry(100, "r_New: 1"));
            await Wait.Until(() => window.lbValues.Items.Count == 2, "new value");
            Assert.True(view.To > to); // everything was visible and still is

            view.SetRange(At(90), view.To);
            to = view.To;
            entries.Add(Entry(105));
            await Wait.Until(() => view.To > to, "following the end");

            view.SetRange(At(10), At(20));
            entries.Clear();
            entries.Add(Entry(110, "r_Y: 1"));
            await Wait.Until(() => window.lbSignals.Items.Count == 3, "values that have left the list");
            Assert.Equal(0, Choice(window, "r_X").Signal.Count);
            Assert.Equal("–", Choice(window, "r_X").First);
        }, isLive: true);
    }

    [Fact]
    public Task Visible_range_is_saved_as_a_picture_or_a_table() => Test(Entries(61), async (window, view) =>
    {
        using var folder = new TempFolder();
        window.ShowSignal("r_X");
        window.btSignals.IsChecked = false;
        await Ui.Idle();
        await SystemDialog.ChooseFile(() => Ui.Click(window.btSave), null);

        string picture = folder.File("Kurven.png");
        await SystemDialog.ChooseFile(() => Ui.Click(window.btSave), picture);
        using (var file = File.OpenRead(picture))
            Assert.True(BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).PixelWidth > 1000);

        string table = folder.File("Kurven.csv");
        await SystemDialog.ChooseFile(() => Ui.Click(window.btSave), table);
        Assert.Equal(62, File.ReadAllLines(table).Length);

        using (new FileStream(table, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            string message = await SystemDialog.AnswerMessage(() => window.SaveTo(table), SystemDialog.OnlyOk);
            Assert.StartsWith("Datei wird von einem anderen Programm verwendet", message);
        }
    });

    [Fact]
    public Task Window_can_be_closed_while_values_are_read() => Ui.Run(async () =>
    {
        var reading = new TaskCompletionSource<TraceData?>();
        var window = new TraceWindow(_ => reading.Task, isLive: true);
        window.Show();
        window.Close();
        reading.SetResult(null);
        await window.FirstRead;

        window = new TraceWindow(token => Task.Delay(-1, token).ContinueWith<TraceData?>(_ => throw new IOException()), isLive: true);
        window.Show();
        window.Close();
        await window.FirstRead;
    });
}
