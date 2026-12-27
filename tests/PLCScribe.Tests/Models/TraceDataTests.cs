using System.IO;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using Xunit;

namespace PLCScribe.Tests.Models;

public sealed class TraceDataTests
{
    private static readonly DateTime Start = new(2026, 12, 24, 10, 0, 0);
    private static readonly TimeSpan Difference = TimeSpan.FromMinutes(-3); // clock of the controller
    private static long At(double second) => (Start + Difference).AddSeconds(second).Ticks;

    private static LogEntry Data(double second, string data) =>
        LogEntry.Create(Start.AddSeconds(second), Start.AddSeconds(second) + Difference, "Wiegen", data, 3, EntryType.Controller, true);

    private static LogEntry App(double second, string text, bool isError = false) =>
        LogEntry.Create(Start.AddSeconds(second), DateTime.MinValue, text, "", 0, isError ? EntryType.App | EntryType.Error : EntryType.App, true);

    private static TraceData Build(params LogEntry[] entries) => TraceData.Build(new ListRows(entries), TestContext.Current.CancellationToken);
    private static PointCurve Curve(TraceData data, string name) => (PointCurve)data.Curve(data.Signals.First(s => s.Name == name));

    [Fact]
    public void Values_become_signals_in_the_order_of_the_message()
    {
        var data = Build(Data(0, "r_X: 1.5\r\nb_Y: TRUE\r\nstr_Z: abc\r\n"), Data(1, "r_X: 2\r\nb_Y: FALSE\r\n"));
        Assert.Equal(["r_X", "b_Y"], data.Signals.Select(s => s.Label));
        Assert.Equal([false, true], data.Signals.Select(s => s.IsBit));
        Assert.Equal(2, data.Signals[0].Count);
        var curve = Curve(data, "r_X");
        Assert.Equal([At(0), At(1)], curve.Times);
        Assert.Equal([1.5, 2], curve.Values);
    }

    [Fact]
    public void Value_holds_until_the_next_one_and_the_last_until_the_end()
    {
        var data = Build(Data(0, "x: 1"), Data(2, "x: 2"), App(5, "Meldung"));
        var curve = Curve(data, "x");
        Assert.Null(curve.ValueAt(At(-1)));
        Assert.Equal(1, curve.ValueAt(At(1.9)));
        Assert.Equal(2, curve.ValueAt(At(2)));
        Assert.Equal(2, curve.ValueAt(At(5))); // the time of the message is corrected to the clock of the controller
        Assert.Null(curve.ValueAt(At(6)));
        Assert.Equal(1, curve.IndexAt(long.MaxValue));
        Assert.True(curve.IsJoined(0));
        Assert.False(curve.IsJoined(1));
    }

    [Fact]
    public void Value_is_unknown_after_the_connection_was_lost()
    {
        var data = Build(App(0, "Verbunden mit 1.2.3.4:5000"), Data(1, "x: 1"), App(3, "Verbindung getrennt: Fehler", true),
                         App(8, "Verbunden mit 1.2.3.4:5000"), Data(9, "x: 2"), Data(10, "x: 3"), App(11, "Verbindung beendet"), App(12, "Ende"));
        var curve = Curve(data, "x");
        Assert.Equal([At(3), At(10), At(11)], curve.Until);
        Assert.Equal([false, true, false], Enumerable.Range(0, 3).Select(curve.IsJoined));
        Assert.Null(curve.ValueAt(At(5)));
    }

    [Fact]
    public void After_a_restart_the_value_holds_only_until_the_last_message_before()
    {
        var data = Build(Data(1, "x: 1"), App(2, "Meldung"), App(100, "Verbunden mit 1.2.3.4:5000"), Data(101, "x: 2"));
        Assert.Equal(At(2), Curve(data, "x").Until[0]);
    }

    [Fact]
    public void Message_before_the_first_one_of_the_controller_is_corrected_too()
    {
        var data = Build(App(0, "Verbunden mit 1.2.3.4:5000"), Data(1, "x: 1"), Data(2, "x: 2"));
        Assert.Equal((At(0), At(2)), (data.Start, data.End));
    }

    [Fact]
    public void Newest_time_is_that_of_the_last_arrivals()
    {
        LogEntry Entry(int second, int device) =>
            LogEntry.Create(Start.AddSeconds(second), Start.AddSeconds(device), "", "x: 1", 3, EntryType.Controller, true);
        long Newest(params LogEntry[] entries) => Build(entries).Newest;
        Assert.Equal(Start.AddSeconds(3601).Ticks, Newest(Entry(0, 3600), Entry(1, 3601), Entry(2, 3599))); // sent again
        Assert.Equal(Start.AddSeconds(21).Ticks, Newest(Entry(0, 3600), Entry(1, 3601), Entry(20, 20), Entry(21, 21))); // set back

        var group = LogEntry.CreateSamples(Start.AddSeconds(22), "",
            new TraceSamples(Start.AddSeconds(20), 1, 0, 1000, [new TraceSignalInfo("x", "", false)], [1, 2]), true).Samples!;
        var data = TraceData.Build(new ListRows([Entry(0, 3600)], [group]), TestContext.Current.CancellationToken);
        Assert.Equal((Start.AddSeconds(22).Ticks, Start.AddSeconds(3600).Ticks), (data.Newest, data.End));
    }

    [Fact]
    public void Messages_are_corrected_by_the_samples_if_the_controller_sends_nothing_else()
    {
        TraceSamples Group(uint number, double arrived) => LogEntry.CreateSamples(Start.AddSeconds(arrived), "",
            new TraceSamples(Start.AddSeconds(number) + Difference, 1, number, 1000, [new TraceSignalInfo("x", "", false)], [1, 2]), true).Samples!;
        // The first group has waited in the controller
        var rows = new ListRows([App(0, "Verbunden mit 1.2.3.4:5000"), App(5, "Meldung")], [Group(0, 5), Group(2, 5), Group(4, 6)]);
        var data = TraceData.Build(rows, TestContext.Current.CancellationToken);
        Assert.Equal((At(0), At(6)), (data.Start, data.End));
    }

    [Fact]
    public void Clock_that_was_set_back_gives_an_ordered_curve()
    {
        LogEntry Entry(int second, int device, string data) =>
            LogEntry.Create(Start.AddSeconds(second), Start.AddSeconds(device), "", data, 3, EntryType.Controller, true);
        var data = Build(Entry(0, 10, "x: 1"), Entry(1, 11, "x: 2"), Entry(2, 5, "x: 3"));
        var curve = Curve(data, "x");
        Assert.Equal([3, 1, 2], curve.Values);
        Assert.Equal(curve.Times.Order(), curve.Times);
        Assert.Equal(Start.AddSeconds(5).Ticks, data.Start);
        Assert.Equal(Start.AddSeconds(11).Ticks, data.End);
    }

    [Fact]
    public void Messages_and_errors_are_found_by_time()
    {
        var raw  = LogEntry.CreateRaw(Start.AddSeconds(2), [1, 2], true);
        var data = Build(Data(0, "x: 1"), Data(2, ""), raw, App(4, "Fehler", true), App(5, "Meldung"));
        Assert.Equal((At(2), 1), data.NextMessage(At(1), At(9), onlyErrors: false));
        Assert.Equal((At(4), 3), data.NextMessage(At(1), At(9), onlyErrors: true));
        Assert.Null(data.NextMessage(At(5.5), At(9), onlyErrors: false));
        Assert.Null(data.NextMessage(At(2.5), At(3), onlyErrors: false));

        long second = TimeSpan.TicksPerSecond;
        Assert.Equal(1, data.NearestMessage(At(2.2), second));
        Assert.Equal(1, data.NearestMessage(At(1.8), second));
        Assert.Equal(3, data.NearestMessage(At(4.9), second)); // errors first
        Assert.Equal(4, data.NearestMessage(At(5.5), second));
        Assert.Null(data.NearestMessage(At(9), second));
        Assert.Equal(0, data.TimeOf(2)); // raw bytes
        Assert.Equal(0, data.TimeOf(-1));
        Assert.Equal(0, data.TimeOf(99));
    }

    [Fact]
    public void Empty_log_has_no_signals()
    {
        Assert.Empty(TraceData.Empty.Signals);
        Assert.Equal(0, TraceData.Empty.End);
        Assert.Null(TraceData.Empty.NearestMessage(5, 5));
    }

    [Fact]
    public async Task Values_of_saved_logs_are_the_same_and_separate_for_each_machine()
    {
        using var folder = new TempFolder();
        string Write(string name, params LogEntry[] entries)
        {
            string path = folder.File(name);
            new CsvExportService { LogFilePath = path }.Write(entries);
            return path;
        }
        string a = Write("A.txt", App(0, "Verbunden mit 1"), Data(1, "x: 1"), App(2, "Verbindung getrennt", true), Data(5, "x: 2"));
        string b = Write("B.txt", Data(1, "x: 7"), Data(6, "x: 8"));
        File.AppendAllText(b, "Notiz\r\n");
        using var log = await SavedLog.OpenAsync([a, b], TestContext.Current.CancellationToken);
        var data = TraceData.Build(log, TestContext.Current.CancellationToken);
        Assert.Equal(["x (A)", "x (B)"], data.Signals.Select(s => s.Label).Order());
        var curveA = (PointCurve)data.Curve(data.Signals.First(s => s.Label == "x (A)"), TestContext.Current.CancellationToken);
        var curveB = (PointCurve)data.Curve(data.Signals.First(s => s.Label == "x (B)"), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], curveA.Values);
        Assert.False(curveA.IsJoined(0));
        Assert.True(curveB.IsJoined(0)); // the other machine stayed connected
    }

    [Fact]
    public void Long_log_is_put_together_from_its_parts()
    {
        var data = Build(Enumerable.Range(0, 120_000).Select(i => Data(i, $"x: {i}")).ToArray());
        var curve = Curve(data, "x");
        Assert.Equal(Enumerable.Range(0, 120_000).Select(i => (double)i), curve.Values);
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private static long Place(double second) => Start.AddSeconds(second).Ticks;

    [Fact]
    public void Bookmark_finds_its_place_again()
    {
        // The clock of the controller is an hour ahead
        LogEntry Ahead(int second) => LogEntry.Create(Start.AddSeconds(second), Start.AddSeconds(second + 3600), "", "", 2, EntryType.Controller, true);
        LogEntry raw = LogEntry.CreateRaw(Start.AddSeconds(20), [1], true);
        var data = Build(Ahead(0), App(10, "Verbindung getrennt"), raw, Ahead(20), Ahead(30), raw);
        long second = TimeSpan.TicksPerSecond;

        var entry = data.BookmarkAt(Place(3620) + second / 2, second);
        Assert.Equal((Start.AddSeconds(20), Start.AddSeconds(3620)), (entry.Added, entry.Device));
        Assert.Equal(Place(3620), data.TimeOf(entry));

        var message = data.BookmarkAt(Place(3610), second); // of PLCScribe, without a time of the controller
        Assert.Equal((Start.AddSeconds(10), DateTime.MinValue), (message.Added, message.Device));
        Assert.Equal(Place(3610), data.TimeOf(message));

        var between = data.BookmarkAt(Place(3624), second);
        Assert.Equal((Start.AddSeconds(24), Start.AddSeconds(3624)), (between.Added, between.Device));
        Assert.Equal(Place(3624), data.TimeOf(between));

        Assert.Equal(Start.AddSeconds(30), data.BookmarkAt(Place(9999), 0).Added); // only within the log
        Assert.Equal(Place(3640), data.TimeOf(new Bookmark(Start.AddSeconds(40), DateTime.MinValue))); // its entry has gone
        Assert.Equal(Place(40), TraceData.Empty.TimeOf(new Bookmark(Start.AddSeconds(40), DateTime.MinValue)));
    }

    [Fact]
    public void Bookmark_between_samples_needs_no_message()
    {
        var samples = new TraceSamples(Start, 1, 0, 1000, [new TraceSignalInfo("x", "", false)], [1, 2, 3]);
        var data = TraceData.Build(new ListRows([], [samples]), TestContext.Current.CancellationToken);
        Assert.Equal(Start.AddSeconds(1.5), data.BookmarkAt(Place(1) + TimeSpan.TicksPerSecond / 2, 100).Device);
        Assert.Equal(Place(1), data.TimeOf(new Bookmark(Start.AddSeconds(1), DateTime.MinValue)));
    }
}
