using KuglerLog.Models;
using KuglerLog.Services;
using Xunit;

namespace KuglerLog.Tests.Services;

public class TraceMonitorTests
{
    private readonly TraceMonitor _monitor = new();

    private (string Text, bool IsError)[] Check(double seconds, uint number, uint recording = 1, string name = "Achse 1") =>
        _monitor.Check(name, new TraceSamples(new DateTime(2026, 12, 25).AddSeconds(seconds), recording, number, 0.5,
                                              [new("Weg", "mm", false), new("Ein", "", true)], new float[200])).ToArray();

    private static readonly (string, bool) Started = ("Trace „Achse 1“ läuft, alle 0,5 ms: Weg, Ein", false);

    [Fact]
    public void Each_recording_is_reported_once()
    {
        Assert.Equal([Started], Check(0, 0));
        Assert.Empty(Check(0.05, 100));
        Assert.Equal([Started], Check(1, 0, recording: 2));
        Assert.Equal([("Trace läuft, alle 0,5 ms: Weg, Ein", false)], Check(2, 0, recording: 2, name: "")); // controller restarted
    }

    [Fact]
    public void Missing_samples_are_reported_once()
    {
        Check(0, 0);
        Assert.Equal([("Trace „Achse 1“ hat Lücken: Die Steuerung konnte nicht alle Werte rechtzeitig senden", true)], Check(0.1, 200));
        Assert.Empty(Check(0.2, 400));
    }

    [Fact]
    public void Wrong_cycle_time_is_reported_once()
    {
        Check(0, 0);
        for (uint n = 100; n < 5000; n += 100) Assert.Empty(Check(n * 0.001, n));
        Assert.Equal([("Trace „Achse 1“: Die Zykluszeit am Baustein passt nicht. Angegeben sind 0,5 ms, gemessen etwa 1 ms", true)],
                     Check(5, 5000));
        Assert.Empty(Check(5.1, 5100));
    }

    [Fact]
    public void Right_cycle_time_is_not_reported()
    {
        Check(0, 0);
        for (uint n = 100; n < 20_000; n += 100) Assert.Empty(Check(n * 0.0005 + 0.003, n));
    }
}
