using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PLCScribe.Models;
using PLCScribe.Tests.Support;
using PLCScribe.Views;
using Xunit;

namespace PLCScribe.Tests.Views;

public sealed class TraceWindowTests
{
    private static readonly DateTime Start = new(2026, 12, 24, 10, 0, 0);
    private static long At(double second) => Start.AddSeconds(second).Ticks;

    private static LogEntry Entry(double second, string data = "", bool isError = false) => LogEntry.Create(
        Start.AddSeconds(second), Start.AddSeconds(second), "", data, 3,
        isError ? EntryType.Controller | EntryType.Error : EntryType.Controller, true);

    private static List<LogEntry> Entries(int count) => Enumerable.Range(0, count)
        .Select(i => Entry(i, $"r_X: {i}\r\nr_Y: {(60 - i) * 100}\r\nb_Z: {(i % 5 == 0 ? "TRUE" : "FALSE")}", i == 20)).ToList();

    private static Task<TraceData?> Read(List<LogEntry> entries) => Task.FromResult<TraceData?>(TraceData.Build(new ListRows([.. entries])));

    private static BookmarkList NoBookmarks() => new((_, _) => "");

    private static Task Test(List<LogEntry> entries, Func<TraceWindow, TraceView, Task> test, bool isLive = false,
                             BookmarkList? bookmarks = null) => Ui.Run(async () =>
    {
        TraceWindow.ResetLook();
        var window = new TraceWindow(_ => Read(entries), isLive, bookmarks ?? NoBookmarks()) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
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
        Assert.Equal("t1  24.12.2026 10:00:10:000     t2  24.12.2026 10:00:14:000     Δt  4,000 s", window.tbCursors.Text);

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

        Ui.Click(Ui.Find<Button>(window, b => b.Content is "Alles _zeigen"));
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
            Assert.Equal(0, Pixels(view, colors[0], (x, y) => x > left && x < right && !view.Legend.Any(l => l.Area.Contains(x, y))));

            int height = (int)view.Diagram.Height;
            window.btTracks.IsChecked = true;
            Ui.Click(window.btTracks);
            await Ui.Idle();
            Assert.True(view.Diagram.Height < height);
            foreach (var color in colors) Assert.True(Pixels(view, color) > 100);

            window.miCommon.IsChecked = window.miLight.IsChecked = true;
            window.miPoints.IsChecked = false;
            Ui.Click(window.miLight);
            await Ui.Idle();
            Assert.Equal(view.ScaleOf(0), view.ScaleOf(1));
            var light = window.lbValues.Items.Cast<TraceChoice>().Select(c => ((SolidColorBrush)c.Pen!.Brush).Color).ToList();
            Assert.NotEqual(colors, light);
            foreach (var color in light) Assert.True(Pixels(view, color) > 100);
            TraceWindow.ResetLook();
        });
    }

    [Fact]
    public Task Selected_signal_has_the_axis() => Test(Entries(61), async (window, view) =>
    {
        foreach (string name in (string[])["b_Z", "r_X", "r_Y"]) window.ShowSignal(name);
        await Ui.Idle();
        Assert.Equal(0, window.lbValues.SelectedIndex);
        Assert.Equal(1, view.AxisCurve); // TRUE and FALSE need no axis
        Assert.Equal(("-4,5", "64,5", ""), (Choice(window, "r_X").Low, Choice(window, "r_X").High, Choice(window, "b_Z").Low));

        var name3 = view.Legend.First(l => l.Curve == 2).Area;
        var at = new Point(name3.X + 5, name3.Y + 5);
        Assert.Same(Cursors.Hand, view.CursorAt(at));
        Click(view, at);
        Assert.Equal((2, 2), (window.lbValues.SelectedIndex, view.AxisCurve));

        // A click on a curve selects it too: at 30 s, r_X and r_Y have the same height, so its own scale is needed
        view.SetScale(2, -100_000, 100_000);
        var (low, high) = view.ScaleOf(1);
        Click(view, new Point(view.PositionOf(At(30)) + 3, view.Diagram.Bottom - (30 - low) / (high - low) * view.Diagram.Height));
        Assert.Equal(1, window.lbValues.SelectedIndex);
        Click(view, new Point(view.PositionOf(At(15)), view.Diagram.Top + 3)); // no curve there
        Assert.Equal(1, window.lbValues.SelectedIndex);

        RaiseKey(window.lbValues, Key.A);
        RaiseKey(window.lbValues, Key.Delete);
        Assert.Equal(["b_Z", "r_Y"], window.lbValues.Items.Cast<TraceChoice>().Select(c => c.Label));
        window.lbValues.SelectedIndex = -1;
        RaiseKey(window.lbValues, Key.Delete);
        Assert.Equal(2, window.lbValues.Items.Count);
        await Ui.Idle();
    });

    private static void Click(TraceView view, Point at)
    {
        view.BeginDrag(at);
        view.EndDrag(at, second: false);
    }

    [Fact]
    public Task Values_are_zoomed_and_scaled_automatically() => Test(Entries(61), async (window, view) =>
    {
        window.ShowSignal("r_X");
        window.ShowSignal("r_Y");
        await Ui.Idle();
        var all = view.ScaleOf(0);
        var other = view.ScaleOf(1);

        // Wheel on the axis: the value under the mouse stays
        var middle = new Point(20, view.Diagram.Top + view.Diagram.Height / 2);
        view.TurnWheel(middle, up: true, ModifierKeys.None);
        var zoomed = view.ScaleOf(0);
        Assert.Equal((all.High - all.Low) * 0.8, zoomed.High - zoomed.Low, 6);
        Assert.Equal((all.High + all.Low) / 2, (zoomed.High + zoomed.Low) / 2, 6);
        Assert.Equal(other, view.ScaleOf(1));
        Assert.InRange(window.valueBar.To - window.valueBar.From, 0.79, 0.81);
        Ui.Click(Ui.Find<Button>(window, b => b.Content is "Zoom z_urück"));
        Assert.Equal(all, view.ScaleOf(0));
        view.ZoomBack(); // nothing left to go back to

        // The bar beside the diagram
        window.valueBar.BeginDrag(18);
        window.valueBar.DragTo(18 + (window.valueBar.ActualHeight - 36) / 2);
        window.valueBar.EndDrag();
        Assert.Equal((all.High + all.Low) / 2, view.ScaleOf(0).Low, 3);
        view.SetScale(0, 5, 5); // no range
        view.SetScale(0, double.NegativeInfinity, 5);
        Assert.Equal((all.High + all.Low) / 2, view.ScaleOf(0).Low, 3);
        Ui.Click(Ui.Find<Button>(window, b => b.Content is "_Autoskalierung"));
        Assert.Equal(all, view.ScaleOf(0));

        // The bar below it
        window.timeBar.BeginDrag(18);
        window.timeBar.DragTo(18 + (window.timeBar.ActualWidth - 36) / 2);
        window.timeBar.EndDrag();
        Assert.InRange(view.From, At(29.9), At(30.1));

        // With Shift the wheel moves the view
        long from = view.From;
        view.TurnWheel(new Point(300, 50), up: true, ModifierKeys.Shift);
        Assert.True(view.From < from);
        view.TurnWheel(new Point(300, 50), up: false, ModifierKeys.Shift);
        Assert.Equal(from, view.From);
    });

    [Fact]
    public Task Frame_zooms_into_its_part() => Test(Entries(61), async (window, view) =>
    {
        window.ShowSignal("r_X");
        window.ShowSignal("b_Z");
        await Ui.Idle();
        var before = (view.From, view.To, view.ScaleOf(0));
        var area = view.Diagram;
        double left = view.PositionOf(At(20)), right = view.PositionOf(At(40));

        void Frame(Point from, Point to)
        {
            view.BeginDrag(from, frame: true);
            view.DragTo(to);
            view.EndDrag(to, second: false);
        }
        Frame(new Point(left, area.Top + area.Height / 4), new Point(right, area.Top + area.Height / 2));
        Assert.InRange(view.From, At(19.9), At(20.1));
        Assert.InRange(view.To, At(39.9), At(40.1));
        var (low, high) = before.Item3;
        Assert.Equal((low + high) / 2, view.ScaleOf(0).Low, 3);
        Assert.Equal(low + (high - low) * 0.75, view.ScaleOf(0).High, 3);
        Assert.True(view.HandleKey(Key.Z, ModifierKeys.Control));
        Assert.Equal(before, (view.From, view.To, view.ScaleOf(0)));

        Frame(new Point(right, area.Top + 50), new Point(left, area.Top + 52)); // flat: only the time
        Assert.InRange(view.From, At(19.9), At(20.1));
        view.ZoomBack();
        Frame(new Point(left, area.Bottom + 10), new Point(right, area.Bottom + 25)); // in the track of a bit
        Assert.InRange(view.From, At(19.9), At(20.1));
        view.ZoomBack();

        Frame(new Point(left, area.Top + 50), new Point(left + 1, area.Top + 90)); // too narrow
        Frame(new Point(2, area.Top + 50), new Point(30, area.Top + 90));          // beside the diagram
        Assert.Equal(before.From, view.From);
    });

    [Fact]
    public Task Only_bits_need_no_value_bar() => Test(Entries(61), async (window, view) =>
    {
        window.ShowSignal("b_Z");
        await Ui.Idle();
        Assert.False(window.valueBar.IsEnabled);
        window.valueBar.BeginDrag(18);
        window.valueBar.DragTo(60);
        Assert.Equal(-1, view.AxisCurve);
        Assert.Equal("", Choice(window, "b_Z").Low);
    });

    [Fact]
    public Task Many_points_and_equal_values_are_drawn()
    {
        var entries = Enumerable.Range(0, 20_000)
            .Select(i => Entry(i * 0.001, $"r_X: {Math.Sin(i) * 1e9}\r\nr_Same: 5\r\nr_Zero: 0\r\nr_Tiny: {(i % 2) * 1e-9:F12}".Replace(',', '.'))).ToList();
        return Test(entries, async (window, view) =>
        {
            foreach (string name in (string[])["r_X", "r_Same", "r_Zero", "r_Tiny"]) window.ShowSignal(name);
            view.InTracks = true; // otherwise the first one covers the others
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
        }, isLive: true, NoBookmarks());
    }

    [Fact]
    public Task Endless_trace_is_stopped_and_started()
    {
        var entries = Entries(200);
        return Test(entries, async (window, view) =>
        {
            window.ShowSignal("r_X");
            Assert.Equal(Visibility.Visible, window.endless.Visibility);
            Assert.Equal("Endlostrace läuft", window.tbState.Text);
            window.cbWindow.SelectedIndex = 2; // 1 min
            Assert.Equal(TimeSpan.TicksPerMinute, view.To - view.From);
            Assert.Equal(At(202), view.To); // a bit of room for the newest value

            entries.Add(Entry(230, "r_X: 5"));
            await Wait.Until(() => view.To == At(233), "running along");
            Assert.Equal(TimeSpan.TicksPerMinute, view.To - view.From);

            Ui.Click(window.btStop);
            Assert.Equal(("Endlostrace angehalten", false), (window.tbState.Text, window.btStop.IsEnabled));
            entries.Add(Entry(300, "r_X: 6"));
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            Assert.Equal(At(233), view.To);

            Ui.Click(window.btStart);
            await Wait.Until(() => view.To == At(303), "running again");
            Assert.True(window.btStop.IsEnabled);
            window.cbWindow.SelectedIndex = 0;
            Assert.True(view.From < At(0));
        }, isLive: true, NoBookmarks());
    }

    [Fact]
    public Task View_goes_back_with_the_clock_of_the_controller()
    {
        var entries = Entries(200);
        return Test(entries, async (window, view) =>
        {
            window.ShowSignal("r_X");
            window.cbWindow.SelectedIndex = 2; // 1 min
            Assert.Equal(At(202), view.To);
            entries.Add(LogEntry.Create(Start.AddSeconds(230), Start.AddSeconds(100), "", "r_X: 5", 3, EntryType.Controller, true));
            await Wait.Until(() => view.To == At(103), "the time that was set back");
        }, isLive: true, NoBookmarks());
    }

    [Fact]
    public Task Samples_are_read_when_they_are_shown() => Ui.Run(async () =>
    {
        TraceSamples Samples(int number) => new(Start.AddSeconds(number / 100), 1, (uint)number, 10,
            [new("Position", "mm", false), new("Freigabe", "", true)],
            Enumerable.Range(0, 20_000).SelectMany(i => new[] { i % 1000 == 999 ? float.NaN : MathF.Sin(i * 0.01f), i % 2 }).ToArray());
        var samples = new List<TraceSamples> { Samples(0) };
        TraceWindow.ResetLook();
        var window = new TraceWindow(_ => Task.FromResult<TraceData?>(TraceData.Build(new ListRows([], [.. samples]))), isLive: true, NoBookmarks());
        window.Show();
        await window.FirstRead;
        window.ShowSignal("Position");
        window.ShowSignal("Freigabe");
        window.btSignals.IsChecked = false;
        await window.Loading;
        await Ui.Idle();
        Assert.Equal("Position [mm]", Choice(window, "Position [mm]").Label);
        foreach (TraceChoice choice in window.lbValues.Items)
            Assert.True(Pixels(window.view, ((SolidColorBrush)choice.Pen!.Brush).Color) > 100, choice.Label);
        window.view.SetRange(At(9.9), At(10.1)); // single points with an invalid one between them
        await Ui.Idle();
        window.view.ShowAll();

        long end = window.view.To;
        samples.Add(Samples(20_000));
        await Wait.Until(() => window.view.To > end, "new samples");
        samples.Clear();
        await Wait.Until(() => Choice(window, "Position [mm]").Signal.Count == 0, "samples that are gone");
        window.Close();
    });

    private sealed class LostRows : ITraceRows
    {
        public int Count => 1;
        public IReadOnlyList<string> Sources { get; } = [""];
        public void ReadValues(int from, int to, TracePart part)
        {
            part.AddRow(0, Start, Start, "", EntryType.Binary);
            part.AddSamples(new SampleGroup(0, Start, 1, 0, 10, [new("x", "", false)], 100));
        }
        public void ReadSamples(ReadOnlySpan<SamplePlace> places, float[] values) => throw new IOException();
        public DateTime AddedOf(int row) => Start;
        public DateTime DeviceOf(int row) => Start;
        public string FileOf(int row) => "";
    }

    [Fact]
    public Task Samples_that_cannot_be_read_are_reported() => Ui.Run(async () =>
    {
        var window = new TraceWindow(_ => Task.FromResult<TraceData?>(TraceData.Build(new LostRows())), isLive: false, NoBookmarks());
        window.Show();
        await window.FirstRead;
        window.ShowSignal("x");
        await window.Loading;
        Assert.StartsWith("Werte können nicht gelesen werden", window.tbHint.Text);
        Assert.Equal(Visibility.Visible, window.tbHint.Visibility);
        window.Close();
    });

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
        var window = new TraceWindow(_ => reading.Task, isLive: true, NoBookmarks());
        window.Show();
        window.Close();
        reading.SetResult(null);
        await window.FirstRead;

        window = new TraceWindow(token => Task.Delay(-1, token).ContinueWith<TraceData?>(_ => throw new IOException()), isLive: true, NoBookmarks());
        window.Show();
        window.Close();
        await window.FirstRead;
    });

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private static Point Star(TraceView view, long time) => new(view.PositionOf(time), view.BookmarkTrack.Top + 10);

    [Fact]
    public async Task Bookmarks_are_shown_and_clicked()
    {
        var first  = new Bookmark(Start.AddSeconds(10), Start.AddSeconds(10), "Pumpe läuft an");
        var bookmarks = new BookmarkList((_, _) => "", [first, new Bookmark(Start.AddSeconds(30.5), Start.AddSeconds(30.5))]);
        await Test(Entries(61), async (window, view) =>
        {
            window.ShowSignal("r_X");
            await Ui.Idle();
            Assert.Equal(20, view.BookmarkTrack.Height);
            Assert.Equal(view.MessageTrack.Bottom, view.BookmarkTrack.Top);

            var rows = new List<int>();
            view.MessageClicked += (_, row) => rows.Add(row);
            Click(view, Star(view, At(10)));
            Assert.Equal(At(10), view.Cursor1);
            Click(view, Star(view, At(30.5))); // between two messages
            Assert.Equal(At(30.5), view.Cursor1);
            Assert.Equal([10], rows);

            Assert.Same(Cursors.Hand, view.CursorAt(Star(view, At(10))));
            Assert.Null(view.BookmarkAt(Star(view, At(20))));
            view.ShowTip(Star(view, At(10)));
            Assert.Equal("24.12.2026 10:00:10:000\nPumpe läuft an", view.Tip);
            view.ShowTip(Star(view, At(30.5)));
            Assert.Equal("24.12.2026 10:00:30:500", view.Tip);
            view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            Assert.Equal("", view.Tip);

            bookmarks.Remove(first);
            bookmarks.Remove(bookmarks.All[0]);
            await Ui.Idle();
            Assert.Equal(0, view.BookmarkTrack.Height);
        }, bookmarks: bookmarks);
    }

    [Fact]
    public async Task Bookmark_is_set_changed_and_deleted_at_the_cursor()
    {
        string error = "";
        var saved = new List<string>();
        var bookmarks = new BookmarkList((b, isDeleted) =>
        {
            if (error == "") saved.Add(b.ToLine(isDeleted));
            return error;
        });
        await Test(Entries(61), async (window, view) =>
        {
            window.btSignals.IsChecked = false;
            view.SetCursors(At(10), At(14));
            Ui.Click(window.btBookmark);
            Assert.True(window.bookmarkEditor.IsOpen);
            Assert.Equal("24.12.2026 10:00:10:000", window.bookmarkEditor.tbTime.Text);
            Assert.Equal(Visibility.Collapsed, window.bookmarkEditor.btDelete.Visibility);
            Assert.Equal(Visibility.Collapsed, window.bookmarkEditor.tbError.Visibility);

            // The window stays open with the text if saving fails
            window.bookmarkEditor.tbComment.Text = " Ventil; zu ";
            error = "Zugriff verweigert";
            Ui.Click(window.bookmarkEditor.btSave);
            Assert.True(window.bookmarkEditor.IsOpen);
            Assert.Equal("Nicht gespeichert: Zugriff verweigert", window.bookmarkEditor.tbError.Text);
            Assert.Equal(Visibility.Visible, window.bookmarkEditor.tbError.Visibility);
            error = "";
            Ui.Click(window.bookmarkEditor.btSave);
            Assert.False(window.bookmarkEditor.IsOpen);

            Ui.Click(window.btBookmark);
            Assert.Equal("Ventil; zu", window.bookmarkEditor.tbComment.Text);
            window.bookmarkEditor.tbComment.Text = "Ventil offen";
            Ui.Click(window.bookmarkEditor.btSave);
            Assert.Equal("Ventil offen", Assert.Single(bookmarks.All).Comment);

            Ui.Click(window.btBookmark);
            RaiseKey(window.bookmarkEditor.tbComment, Key.A);
            RaiseKey(window.bookmarkEditor.tbComment, Key.Escape);
            Assert.False(window.bookmarkEditor.IsOpen);

            Ui.WithCtrl(() => RaiseKey(view, Key.B));
            Assert.True(window.bookmarkEditor.IsOpen);
            Ui.WithCtrl(() => RaiseKey(view, Key.B)); // already open
            Ui.Click(window.bookmarkEditor.btDelete);
            Assert.Empty(bookmarks.All);
            await Ui.Idle();
            RaiseKey(view, Key.B); // without Ctrl
            Assert.False(window.bookmarkEditor.IsOpen);

            const string place = "24.12.2026 10:00:10:000;24.12.2026 10:00:10:000;";
            Assert.Equal([$"# Lesezeichen: {place}Ventil; zu", $"# Lesezeichen: {place}Ventil offen", $"# Lesezeichen gelöscht: {place}"], saved);
        }, bookmarks: bookmarks);
    }

    [Fact]
    public async Task Bookmark_is_set_and_deleted_in_the_menu()
    {
        string error = "";
        var bookmarks = new BookmarkList((_, _) => error);
        await Test(Entries(61), async (window, view) =>
        {
            window.btSignals.IsChecked = false;
            window.ShowSignal("r_X");
            view.SetRange(At(20), At(24)); // so that there is room between the messages
            await Ui.Idle();
            window.PrepareMenu(new Point(view.PositionOf(At(21.5)), 50));
            Assert.Equal("Lesezeichen setzen…", window.miBookmark.Header);
            Assert.Equal(Visibility.Collapsed, window.miDeleteBookmark.Visibility);
            Ui.Click(window.miBookmark);
            await Ui.Idle();
            Ui.Click(window.bookmarkEditor.btSave);
            var bookmark = Assert.Single(bookmarks.All);
            Assert.InRange((bookmark.Added - Start).TotalSeconds, 21.49, 21.51);
            await Ui.Idle();

            window.PrepareMenu(Star(view, bookmark.Device.Ticks));
            Assert.Equal("Lesezeichen bearbeiten…", window.miBookmark.Header);
            Assert.Equal(Visibility.Visible, window.miDeleteBookmark.Visibility);
            error = "Zugriff verweigert";
            Ui.Click(window.miDeleteBookmark);
            Assert.True(window.bookmarkEditor.IsOpen);
            Assert.EndsWith(error, window.bookmarkEditor.tbError.Text);
            window.bookmarkEditor.IsOpen = false;
            error = "";
            Ui.Click(window.miDeleteBookmark);
            Assert.Empty(bookmarks.All);

            // Opened with the keyboard: at the cursor t1
            view.SetCursors(At(22), At(23));
            view.RaiseEvent(MenuOpening(view));
            Ui.Click(window.miBookmark);
            await Ui.Idle();
            Assert.Equal("24.12.2026 10:00:22:000", window.bookmarkEditor.tbTime.Text);
        }, bookmarks: bookmarks);
    }

    private static RoutedEventArgs MenuOpening(TraceView view)
    {
        // Windows creates it; there is no public constructor
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        return (RoutedEventArgs)typeof(ContextMenuEventArgs).GetConstructor(hidden, [typeof(object), typeof(bool), typeof(double), typeof(double)])!
            .Invoke([view, true, -1.0, -1.0]);
    }

    [Fact]
    public Task Empty_log_has_no_place_for_a_bookmark() => Test([], (window, view) =>
    {
        window.PrepareMenu(new Point(-1, -1));
        Assert.False(window.miBookmark.IsEnabled);
        Ui.Click(window.btBookmark);
        Assert.False(window.bookmarkEditor.IsOpen);
        return Task.CompletedTask;
    });
}
