using System.Text;
using KuglerLog.Services;
using Xunit;

namespace KuglerLog.Tests.Services;

public sealed class LogLineTests
{
    private static readonly DateTime Time = new(2026, 12, 24, 10, 20, 31, 456);

    [Fact]
    public void Time_is_read_from_the_bytes_of_both_encodings()
    {
        Assert.Equal(Time, LogLine.ReadDateTime(Encoding.UTF8.GetBytes("24.12.2026 10:20:31:456;x"), 1));
        Assert.Equal(Time, LogLine.ReadDateTime(Encoding.Unicode.GetBytes("24.12.2026 10:20:31:456;x"), 2));
        Assert.Null(LogLine.ReadDateTime(Encoding.Unicode.GetBytes("24.12.2026 10:20:31:45Ā"), 2));
        Assert.Null(LogLine.ReadDateTime("24.12."u8, 1));
    }

    [Theory]
    [InlineData("24.12.2026")]
    [InlineData("24-12-2026 10:20:31:456")]
    [InlineData("aa.12.2026 10:20:31:456")]
    [InlineData("31.02.2026 10:20:31:456")]
    [InlineData("01.13.2026 10:20:31:456")]
    [InlineData("24.12.2026 25:20:31:456")]
    [InlineData("24.12.2026 10-20-31-456")]
    public void Other_texts_are_no_time(string text) => Assert.Null(LogLine.ReadDateTime(text));

    [Fact]
    public void Time_without_a_date_gets_the_day_of_its_arrival()
    {
        Assert.Equal(Time.AddSeconds(-1), LogLine.ReadDeviceTime("10:20:30:456", Time, out bool hasDate));
        Assert.False(hasDate);
        Assert.Equal(Time, LogLine.ReadDeviceTime("24.12.2026 10:20:31:456", DateTime.MinValue, out hasDate));
        Assert.True(hasDate);
        Assert.Equal(DateTime.MinValue, LogLine.ReadDeviceTime("", Time, out _));
    }

    [Fact]
    public void Time_around_midnight_belongs_to_the_other_day()
    {
        var midnight = new DateTime(2026, 12, 24);
        Assert.Equal(midnight.AddSeconds(-1), LogLine.ReadDeviceTime("23:59:59:000", midnight.AddSeconds(1), out _));
        Assert.Equal(midnight.AddSeconds(1), LogLine.ReadDeviceTime("00:00:01:000", midnight.AddSeconds(-1), out _));
    }

    [Theory]
    [InlineData("r_NettoWeight: 12.5", "r_NettoWeight", 12.5, false)]
    [InlineData("adw_Time[0] : 7", "adw_Time[0]", 7, false)]
    [InlineData("x: 12,5", "x", 12.5, false)]
    [InlineData("_x: -1E3", "_x", -1000, false)]
    [InlineData("b_Test: TRUE", "b_Test", 1, true)]
    [InlineData("b_Test: false", "b_Test", 0, true)]
    public void Value_is_read(string line, string name, double value, bool isBit)
    {
        Assert.True(LogLine.ReadValue(line, out var foundName, out double foundValue, out bool foundBit));
        Assert.Equal((name, value, isBit), (foundName.ToString(), foundValue, foundBit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12.5")]
    [InlineData("10:20")]
    [InlineData(": 5")]
    [InlineData("str_Test: abc")]
    [InlineData("dt_Test: 24.12.2026 10:20:31")]
    [InlineData("r_Test: NaN")]
    public void Line_without_name_or_number_is_no_value(string line) =>
        Assert.False(LogLine.ReadValue(line, out _, out _, out _));

    [Theory]
    [InlineData("a;b;c", "a|b|c")]
    [InlineData("a;;", "a||")]
    [InlineData("", "")]
    [InlineData("\"a;b\";c", "a;b|c")]
    [InlineData("x;\"er sagt \"\"ja\"\"\"", "x|er sagt \"ja\"")]
    [InlineData("\"Start\" gedrückt;x", "\"Start\" gedrückt|x")] // Delphi
    [InlineData("\"offen;x", "\"offen|x")]
    public void Line_is_split_into_fields(string line, string expected)
    {
        var fields = new LogFields(line);
        var found = new List<string>();
        while (fields.Next(out var field)) found.Add(field.ToString());
        Assert.Equal(expected, string.Join('|', found));
    }
}
