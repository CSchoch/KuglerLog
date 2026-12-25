using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Models;

public sealed class TraceSamplesTests
{
    private static readonly DateTime Start = new(2026, 12, 25, 10, 20, 31, 90);
    private static long At(double ms) => Start.Ticks + (long)(ms * TimeSpan.TicksPerMillisecond);
    private static CancellationToken None => TestContext.Current.CancellationToken;

    private static readonly TraceSignalInfo[] Signals = [new("Position", "mm", false), new("Freigabe", "", true)];

    /// <summary>Samples with their number as the position.</summary>
    private static TraceSamples Group(double ms, uint number, int count, uint recording = 1, double period = 10) =>
        new(Start.AddMilliseconds(ms), recording, number, period, Signals,
            Enumerable.Range(0, count).SelectMany(i => new float[] { number + i, i % 2 }).ToArray());

    private static TraceData Build(params TraceSamples[] groups) => TraceData.Build(new ListRows([], groups), None);
    private static TraceCurve Position(TraceData data) => data.Curve(data.Signals[0], None);
    private static double[] Times(TraceCurve curve) =>
        Enumerable.Range(0, curve.Count).Select(i => (curve.TimeOf(i) - Start.Ticks) / (double)TimeSpan.TicksPerMillisecond).ToArray();
    private static double[] Values(TraceCurve curve) => Enumerable.Range(0, curve.Count).Select(curve.ValueOf).ToArray();

    // ── Text in the log ───────────────────────────────────────────────────────

    private const string Text = "    # Art: Steuerung, Binär\r\n    # Trace 3 ab Wert 360 alle 0.5 ms: Position [mm];Drehzahl [1/min];Freigabe\r\n"
                                + "    # 12.5;100;TRUE\r\n    # 12.6;-0.25;FALSE\r\n";

    [Fact]
    public void Group_is_read_from_the_log()
    {
        var known = new Dictionary<string, IReadOnlyList<TraceSignalInfo>>();
        var group = SampleText.ReadGroup(Text, 5, Start, known)!;
        Assert.Equal((5, Start, 3u, 360u, 0.5, 2), (group.Row, group.First, group.Recording, group.Number, group.PeriodMs, group.Count));
        Assert.Equal([new("Position", "mm", false), new("Drehzahl", "1/min", false), new("Freigabe", "", true)], group.Signals);
        Assert.Same(group.Signals, SampleText.ReadGroup(Text, 6, Start, known)!.Signals);

        var values = new float[3];
        SampleText.ReadValues(Text, 1, values);
        Assert.Equal([100, -0.25f, float.NaN], values);
        SampleText.ReadValues(Text, 2, values);
        Assert.Equal([1, 0, float.NaN], values);
        SampleText.ReadValues(Text, 9, values);
        Assert.All(values, v => Assert.True(float.IsNaN(v)));
        SampleText.ReadValues("nichts", 0, values);
        Assert.All(values, v => Assert.True(float.IsNaN(v)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# Art: Steuerung")]
    [InlineData("# Trace 3")]
    [InlineData("# Trace 3 ab Wert 1 alle 10 ms: a")]            // no samples
    [InlineData("# Trace x ab Wert 1 alle 10 ms: a\n# 1")]
    [InlineData("# Trace 3 ab Wert -1 alle 10 ms: a\n# 1")]
    [InlineData("# Trace 3 ab Wert 1 alle 0 ms: a\n# 1")]
    [InlineData("# Trace 3 ab Wert 1 alle NaN ms: a\n# 1")]
    public void Damaged_group_is_left_out(string text) => Assert.Null(SampleText.ReadGroup(text, 0, Start, []));

    [Fact]
    public async Task Saved_log_gives_the_same_curve()
    {
        using var folder = new TempFolder();
        string path = folder.File("Log.txt",
            "25.12.2026 10:20:31:000;25.12.2026 10:20:31:080;Meldung;x: 1\r\n"
            + "25.12.2026 10:20:31:456;25.12.2026 10:20:31:090;Achse 1\r\n" + Text
            + "25.12.2026 10:20:31:500;25.12.2026 10:20:31:091;Achse 1\r\n" + Text.Replace("360", "362").Replace("12.5", "NaN")
            + "25.12.2026 10:20:31:600;25.12.2026 10:20:31:092;Achse 1\r\n    # Art: Steuerung, Binär\r\n    # Trace 3\r\n");
        using var log = await SavedLog.OpenAsync([path], None);
        Assert.True(log.HasBinary);
        Assert.Equal(4, log.Count);
        Assert.StartsWith("Trace 3 ab Wert 360 alle 0.5 ms: Position [mm];Drehzahl [1/min];Freigabe\r\n12.5;100;TRUE\r\n", log.Read(1).Data);

        var data = TraceData.Build(log, None);
        Assert.Equal(["x", "Position [mm]", "Drehzahl [1/min]", "Freigabe"], data.Signals.Select(s => s.Label));
        Assert.Equal([false, true, true, true], data.Signals.Select(s => s.IsSampled));
        Assert.Equal([true, false], [data.Signals[3].IsBit, data.Signals[1].IsBit]);
        var position = await data.CurveAsync(data.Signals[1], None);
        Assert.Equal([12.5f, 12.6f, double.NaN, 12.6f], Values(position));
        Assert.Equal([0, 0.5, 1, 1.5], Times(position));
        Assert.True(position.IsFine);
        Assert.Null(position.ValueAt(At(1.2)));
        Assert.Equal((12.5f, 12.6f), (position.Low, position.High));
        Assert.Null(data.NextMessage(At(-1), At(100), onlyErrors: false)); // groups are no messages
    }

    // ── Times ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Samples_are_counted_so_that_jitter_of_the_groups_does_not_matter()
    {
        var curve = Position(Build(Group(0, 0, 3), Group(33, 3, 3), Group(58, 6, 2)));
        Assert.Equal([0, 10, 20, 30, 40, 50, 60, 70], Times(curve));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Values(curve));
        Assert.True(Enumerable.Range(0, 7).All(curve.IsJoined));
        Assert.False(curve.IsJoined(7));
        Assert.Equal(At(80), curve.UntilOf(7));
        Assert.False(curve.IsFine);
        Assert.Equal(At(80), Build(Group(0, 0, 8)).End);
    }

    [Fact]
    public void Clock_is_used_again_if_the_count_has_drifted()
    {
        var ahead = Position(Build(Group(0, 0, 3), Group(60, 3, 2)));
        Assert.Equal([0, 10, 20, 60, 70], Times(ahead));
        Assert.True(ahead.IsJoined(2)); // no sample is missing
        var behind = Position(Build(Group(0, 0, 5), Group(25, 5, 2)));
        Assert.Equal([0, 10, 20, 25, 25, 25, 35], Times(behind));
        Assert.Equal(5, behind.IndexAt(At(26)));
        Assert.Equal(At(25), behind.UntilOf(3));
    }

    [Fact]
    public void Missing_group_leaves_a_gap()
    {
        var curve = Position(Build(Group(0, 0, 3), Group(60, 6, 3), Group(200, 0, 2, recording: 2)));
        Assert.Equal([0, 10, 20, 60, 70, 80, 200, 210], Times(curve));
        Assert.False(curve.IsJoined(2));
        Assert.False(curve.IsJoined(5));
        Assert.Equal(2, curve.ValueAt(At(30)));
        Assert.Null(curve.ValueAt(At(31)));
        Assert.Null(curve.ValueAt(At(-1)));
        Assert.Equal(-1, curve.IndexAt(At(-1)));
        Assert.Equal(7, curve.IndexAt(long.MaxValue));
        Assert.Equal(3, curve.FirstVisible(At(31)));
    }

    [Fact]
    public void Clock_that_was_set_back_gives_an_ordered_curve()
    {
        var curve = Position(Build(Group(5000, 0, 2), Group(0, 2, 2)));
        Assert.Equal([0, 10, 5000, 5010], Times(curve));
        Assert.Equal([2, 3, 0, 1], Values(curve));
        Assert.False(curve.IsJoined(1));
    }

    [Fact]
    public void Every_time_finds_its_sample()
    {
        var curve = Position(Build(Group(0, 0, 3000, period: 0.3)));
        for (int i = 0; i < curve.Count; i++)
        {
            Assert.Equal(i, curve.IndexAt(curve.TimeOf(i)));
            Assert.Equal(i - 1, curve.IndexAt(curve.TimeOf(i) - 1));
        }
    }

    [Fact]
    public void Extremes_are_the_same_as_when_every_value_is_looked_at()
    {
        var random = new Random(1);
        var values = Enumerable.Range(0, 2000).Select(i => i is > 600 and < 1200 ? float.NaN : random.NextSingle()).ToArray();
        var curve = Position(Build(new TraceSamples(Start, 1, 0, 1, [new("x", "", false)], values)));
        foreach (var (from, to) in new[] { (0, 1999), (3, 4), (5, 5), (100, 700), (255, 256), (256, 511), (300, 1900), (700, 1100), (9, 8) })
        {
            var part = from > to ? [] : values[from..(to + 1)].Where(v => !float.IsNaN(v)).Select(v => (double)v).DefaultIfEmpty(double.NaN).ToArray();
            var (low, high) = curve.Extremes(from, to);
            if (part.Length == 0 || double.IsNaN(part[0])) Assert.True(low > high);
            else Assert.Equal((part.Min(), part.Max()), (low, high));
        }
    }

    [Fact]
    public void Same_name_in_a_message_is_another_signal()
    {
        var entry = LogEntry.Create(Start, Start, "", "Position: 5", 3, EntryType.Controller, true);
        var samples = new TraceSamples(Start, 1, 0, 10, [new("Position", "", false)], [1, float.PositiveInfinity]);
        var data = TraceData.Build(new ListRows([entry], [samples]), None);
        Assert.Equal([false, true], data.Signals.Select(s => s.IsSampled));
        Assert.Equal([1, double.NaN], Values(data.Curve(data.Signals[1], None)));
        Assert.NotEqual(data.Signals[0].Key, data.Signals[1].Key);
    }

    [Fact]
    public void Table_has_more_decimals_for_a_fast_cycle()
    {
        using var folder = new TempFolder();
        string path = folder.File("Kurven.csv");
        var curve = Position(Build(new TraceSamples(Start, 1, 0, 0.5, [new("x", "mm", false)], [1.1f, float.NaN, 3])));
        TraceExportService.WriteTable(path, [curve], At(0), At(5));
        Assert.Equal(["Zeit;x [mm]", "25.12.2026 10:20:31,090000;1,1", "25.12.2026 10:20:31,090500;", "25.12.2026 10:20:31,091000;3"],
                     System.IO.File.ReadAllLines(path));
    }
}
