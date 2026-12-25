using System.IO;
using System.Text;
using KuglerLog.Models;
using KuglerLog.Services;
using KuglerLog.Tests.Support;
using Xunit;

namespace KuglerLog.Tests.Services;

public class TraceFormatTests
{
    private static readonly DateTime Time = new(2026, 12, 25, 10, 20, 31, 90);

    /// <summary>Made by running the code of AddDebugTrace.scl; Add_Debug_Trace of B&amp;R makes the same bytes.</summary>
    private static readonly byte[] FromController = Convert.FromHexString(
        "4B54010301000000000000001027000002003C000008506F736974696F6E026D6D0008447265687A61686C05312F6D696E010846726569676162650000004841000000800000803F9A994941000080BE00000000");

    private static string Log(TraceSamples samples)
    {
        var text = new StringBuilder();
        TraceFormat.AppendLog(text, samples, "# ");
        return text.ToString();
    }

    [Fact]
    public void Group_of_a_controller_is_read()
    {
        Assert.True(TraceFormat.IsTrace(-2, FromController));
        var samples = TraceFormat.Read(Time, FromController);
        Assert.Equal((Time, 1u, 0u, 10.0, 2), (samples.First, samples.Recording, samples.Number, samples.PeriodMs, samples.Count));
        Assert.Equal([new("Position", "mm", false), new("Drehzahl", "1/min", false), new("Freigabe", "", true)], samples.Signals);
        Assert.Equal([12.5f, 0, 1, 12.6f, -0.25f, 0], samples.Values);
    }

    [Fact]
    public void Log_has_one_line_for_each_sample() =>
        Assert.Equal("# Trace 1 ab Wert 0 alle 10 ms: Position [mm];Drehzahl [1/min];Freigabe\r\n"
                     + "# 12.5;0;TRUE\r\n# 12.6;-0.25;FALSE\r\n", Log(TraceFormat.Read(Time, FromController)));

    [Fact]
    public async Task Group_of_a_controller_becomes_a_curve_of_the_saved_log()
    {
        using var folder = new TempFolder();
        string path = folder.File("Log.txt");
        var samples = TraceFormat.Read(Time, FromController);
        Assert.True(new CsvExportService { LogFilePath = path }.Write([LogEntry.CreateSamples(Time.AddSeconds(1), "Achse 1", samples, false)]));

        var token = TestContext.Current.CancellationToken;
        using var log = await SavedLog.OpenAsync([path], token);
        var data = TraceData.Build(log, token);
        Assert.Equal(["Position [mm]", "Drehzahl [1/min]", "Freigabe"], data.Signals.Select(s => s.Label));
        var curve = data.Curve(data.Signals[0], token);
        Assert.Equal([12.5f, 12.6f], Enumerable.Range(0, curve.Count).Select(i => (float)curve.ValueOf(i)));
        Assert.Equal([Time, Time.AddMilliseconds(10)], Enumerable.Range(0, curve.Count).Select(i => new DateTime(curve.TimeOf(i))));
    }

    [Fact]
    public void Short_cycle_and_special_characters_are_written()
    {
        var data = Telegram.TraceData(3, 360, 500, 1);
        data[22] = (byte)';';
        data[24] = (byte)'\n';
        Assert.Equal("# Trace 3 ab Wert 360 alle 0.5 ms: ,e [m]\r\n# 1\r\n", Log(TraceFormat.Read(Time, data)));
    }

    [Fact]
    public void Own_data_with_the_same_type_is_no_trace()
    {
        Assert.False(TraceFormat.IsTrace(-2, [1, 2, 3]));
        Assert.False(TraceFormat.IsTrace(7, FromController));
    }

    [Theory]
    [InlineData(2, 2, "Trace-Format 2 ist unbekannt, KuglerLog ist zu alt")]
    [InlineData(3, 0, "Trace-Daten sind beschädigt")]     // no signals
    [InlineData(3, 9, "Trace-Daten sind beschädigt")]     // more signals than there are
    [InlineData(16, 200, "Trace-Daten sind beschädigt")]  // more samples than there are
    [InlineData(18, 1, "Trace-Daten sind beschädigt")]    // samples inside the names
    public void Damaged_data_is_refused(int position, byte value, string message)
    {
        var data = Telegram.TraceData(1, 0, 10_000, 1, 2);
        data[position] = value;
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => TraceFormat.Read(Time, data)).Message);
    }
}
