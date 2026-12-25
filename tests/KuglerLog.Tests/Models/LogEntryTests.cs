using KuglerLog.Models;
using Xunit;

namespace KuglerLog.Tests.Models;

public class LogEntryTests
{
    private static readonly DateTime Added  = new(2026, 12, 24, 10, 20, 31, 456);
    private static readonly DateTime Device = new(2026, 12, 24, 10, 20, 31, 440);

    private static LogEntry Create(int telegramType, bool showDate, DateTime? device = null) =>
        LogEntry.Create(Added, device ?? Device, "Text", "Daten", telegramType, EntryType.Controller, showDate);

    [Fact]
    public void Times_are_shown_with_or_without_date()
    {
        var entry = Create(2, showDate: false);
        Assert.Equal("10:20:31:456", entry.AddedFormatted);
        Assert.Equal("10:20:31:440", entry.DeviceTimeFormatted);

        entry = entry.WithDate(true);
        Assert.Equal("24.12.2026 10:20:31:456", entry.AddedFormatted);
        Assert.Equal("24.12.2026 10:20:31:440", entry.DeviceTimeFormatted);
        Assert.Equal(("Text", "Daten", 2), (entry.Text, entry.Data, entry.TelegramType));
    }

    [Theory]
    [InlineData(1, "10:20:31:440")] // these telegrams have no date
    [InlineData(4, "10:20:31:440")]
    [InlineData(2, "24.12.2026 10:20:31:440")]
    [InlineData(3, "24.12.2026 10:20:31:440")]
    public void Device_time_has_a_date_only_if_the_telegram_has_one(int telegramType, string expected)
    {
        var entry = Create(telegramType, showDate: true);
        Assert.Equal(expected, entry.DeviceTimeFormatted);
        Assert.Equal(expected, entry.DeviceTimeFull);
    }

    [Fact]
    public void No_device_time_is_shown_as_empty() =>
        Assert.Equal("", Create(2, true, DateTime.MinValue).DeviceTimeFormatted);

    [Theory]
    [InlineData(EntryType.None, "")]
    [InlineData(EntryType.Controller, "Steuerung")]
    [InlineData(EntryType.App | EntryType.Error, "Programm, Fehler")]
    [InlineData(EntryType.Controller | EntryType.Binary, "Steuerung, Binär")]
    public void Types_have_german_names(EntryType type, string expected) =>
        Assert.Equal(expected, LogEntry.Create(Added, Device, "", "", 0, type, false).EntryTypeLabel);

    [Fact]
    public void Raw_entry_shows_the_telegram_as_hex()
    {
        var entry = LogEntry.CreateRaw(Added, [0x02, 0xAB], showDate: false);
        Assert.Equal("[02][AB]", entry.Text);
        Assert.Equal("Steuerung, Binär", entry.EntryTypeLabel);

        var dated = entry.WithDate(true);
        Assert.Equal("24.12.2026 10:20:31:456", dated.AddedFormatted);
        Assert.Same(entry.RawBytes, dated.RawBytes);
    }
}
