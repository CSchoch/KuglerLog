using PLCScribe.Models;
using Xunit;

namespace PLCScribe.Tests.Models;

public class ColumnFilterTests
{
    private static FilterRow Row(string text = "Wiegen beendet", string data = "", DateTime? added = null, DateTime? device = null) => new()
    {
        Added = added ?? new DateTime(2026, 12, 24, 10, 20, 30), DeviceTime = device ?? DateTime.MinValue,
        Text = text, Data = data, Type = EntryType.Controller, File = "Log_2026-12-24.txt"
    };

    private static ColumnFilter Read(ColumnKind kind, string input, string column = "")
    {
        var filter = ColumnFilter.Create(kind, column, input, out string error);
        Assert.Equal("", error);
        return filter!;
    }

    [Theory]
    [InlineData("10:20", "10:20:00.000", true)]
    [InlineData("10:20", "10:20:59.999", true)]
    [InlineData("10:20", "10:21:00.000", false)]
    [InlineData(" 10:20 - 10:25 ", "10:25:59.999", true)] // the last minute counts completely
    [InlineData("10:20-10:25", "10:26:00.000", false)]
    [InlineData("10:20–10:25", "10:19:59.999", false)]
    [InlineData("8:05-9:00", "08:05:00.000", true)]
    [InlineData("10:20:30", "10:20:30.500", true)]
    [InlineData("10:20:30", "10:20:31.000", false)]
    [InlineData("10:20:30:500-10:20:30:600", "10:20:30.600", true)] // as the list shows it
    [InlineData("10:20:30.500", "10:20:30.501", false)]
    [InlineData("23:50-00:10", "00:05:00.000", true)] // past midnight
    [InlineData("23:50-00:10", "23:55:00.000", true)]
    [InlineData("23:50-00:10", "12:00:00.000", false)]
    [InlineData("10:20-", "23:59:59.999", true)]
    [InlineData("10:20-", "10:19:00.000", false)]
    [InlineData("-10:20", "10:20:59.000", true)]
    [InlineData("-10:20", "10:21:00.000", false)]
    [InlineData("24.12.2026", "10:00:00.000", true)]
    [InlineData("24.12.26", "10:00:00.000", true)]
    [InlineData("25.12.2026", "10:00:00.000", false)]
    [InlineData("24.12.2026-25.12.2026", "23:59:59.999", true)]
    [InlineData("25.12.2026-", "10:00:00.000", false)]
    [InlineData("-25.12.2026", "10:00:00.000", true)]
    [InlineData("24.12.2026 10:20-10:25", "10:25:00.000", true)] // the date counts for both
    [InlineData("24.12.2026 10:20-10:25", "10:26:00.000", false)]
    [InlineData("10:20-24.12.2026 10:25", "10:19:00.000", false)]
    [InlineData("24.12.2026 23:50-00:10", "23:55:00.000", true)]
    [InlineData("23.12.2026 23:50-00:10", "00:05:00.000", true)]
    public void Time_can_be_a_moment_or_a_range(string input, string time, bool expected)
    {
        var at = new DateTime(2026, 12, 24) + TimeSpan.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, Read(ColumnKind.Added, input).Matches(Row(added: at)));
        Assert.Equal(expected, Read(ColumnKind.Time, input).Matches(Row(device: at)));
        Assert.False(Read(ColumnKind.Time, input).Matches(Row(added: at))); // the controller has sent no time
    }

    [Theory]
    [InlineData("10")]
    [InlineData("10:2")]
    [InlineData("24:00")]
    [InlineData("10:60")]
    [InlineData("10:20:60")]
    [InlineData("abc")]
    [InlineData("-")]
    [InlineData("10:20-abc")]
    [InlineData("abc-10:20")]
    [InlineData("-abc")]
    [InlineData("10:20-10:25-10:30")]
    [InlineData("31.02.2026")]
    [InlineData("25.12.2026-24.12.2026")]
    public void Wrong_time_is_reported(string input)
    {
        Assert.Null(ColumnFilter.Create(ColumnKind.Added, "Hinzugefügt", input, out string error));
        Assert.Equal("Zeit nicht erkannt. Beispiel: 10:20-10:25", error);
    }

    [Theory]
    [InlineData(">100", "100,5", true)]
    [InlineData(">100", "100", false)]
    [InlineData("> 100.4", "100.5", true)]
    [InlineData(">=100", "100", true)]
    [InlineData("<5", "-12.5", true)]
    [InlineData("<5", "5", false)]
    [InlineData("<=5", "5", true)]
    [InlineData("=0", "0.0", true)]
    [InlineData("=0", "10", false)]
    [InlineData("=1,5", "1.5", true)]
    [InlineData("=true", "TRUE", true)]
    [InlineData("=TRUE", "TRUE x", false)]
    [InlineData("10-20", "15", true)]
    [InlineData("10-20", "20", true)]
    [InlineData("10 - 20,5", "20.6", false)]
    [InlineData("20-10", "15", true)]
    [InlineData("-5--1", "-3", true)]
    [InlineData("-5-1", "0", true)]
    [InlineData("10-20", "Teil 10-20", true)] // no number, so it is looked for as text
    [InlineData("10-20", "Teil 15", false)]
    [InlineData(">1", "abc", false)]
    [InlineData("ru", "TRUE", true)]
    [InlineData("12", "0.125", true)] // without a sign it is a text
    [InlineData("13", "0.125", false)]
    public void Field_is_compared_as_a_number_or_searched_as_text(string input, string value, bool expected) =>
        Assert.Equal(expected, Read(ColumnKind.Field, input, "r_X").Matches(Row(data: $"r_XY: 15\r\nr_X: {value}\r\nb: r_X")));

    [Fact]
    public void Entry_without_the_field_does_not_match()
    {
        Assert.False(Read(ColumnKind.Field, "<5", "r_X").Matches(Row()));
        Assert.False(Read(ColumnKind.Field, "<5", "r_X").Matches(Row(data: "Text mit r_X\r\nx: r_X")));
    }

    [Theory]
    [InlineData(">")]
    [InlineData("=")]
    [InlineData("<abc")]
    [InlineData(">= x")]
    public void Wrong_number_is_reported(string input)
    {
        Assert.Null(ColumnFilter.Create(ColumnKind.Field, "r_X", input, out string error));
        Assert.Equal("Zahl nicht erkannt. Beispiel: >100 oder 10-20", error);
    }

    [Theory]
    [InlineData(ColumnKind.Text, "BEENDET", true)]
    [InlineData(ColumnKind.Text, "steuerung", false)]
    [InlineData(ColumnKind.Data, "x: 1", true)]
    [InlineData(ColumnKind.Data, "beendet", false)]
    [InlineData(ColumnKind.Type, "steuer", true)]
    [InlineData(ColumnKind.Type, "Fehler", false)]
    [InlineData(ColumnKind.File, "12-24", true)]
    [InlineData(ColumnKind.File, "12-25", false)]
    public void Other_columns_look_for_a_text(ColumnKind kind, string input, bool expected) =>
        Assert.Equal(expected, Read(kind, input).Matches(Row(data: "r_X: 1")));

    [Fact]
    public void Empty_box_is_no_filter()
    {
        Assert.Null(ColumnFilter.Create(ColumnKind.Added, "", "  ", out string error));
        Assert.Equal("", error);
    }

    [Fact]
    public void Field_names_are_collected()
    {
        var names = new HashSet<string>();
        DataFields.AddNames($"r_X: 1\r\n _b : TRUE\n10:20:30\r\nohne Wert\r\n{new string('a', 81)}: 1\r\nr_X: 2", names);
        Assert.Equal(["_b", "r_X"], names.Order(StringComparer.Ordinal));
        DataFields.AddNames(string.Join('\n', Enumerable.Range(0, 2000).Select(i => $"x{i}: 1")), names);
        Assert.Equal(1000, names.Count);
    }
}
