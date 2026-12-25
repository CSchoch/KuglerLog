using KuglerLog.Models;
using Xunit;

namespace KuglerLog.Tests.Models;

public sealed class BookmarkTests
{
    private static readonly DateTime Time = new(2026, 12, 24, 10, 0, 0, 5);

    [Fact]
    public void Line_is_read_again()
    {
        var bookmark = new Bookmark(Time.AddTicks(77), Time.AddSeconds(-3), " a; b\r\nc ", "Log.txt");
        string line = bookmark.ToLine(isDeleted: false);
        Assert.Equal("# Lesezeichen: 24.12.2026 10:00:00:005;24.12.2026 09:59:57:005;a; b c", line);
        Assert.Equal(bookmark, Bookmark.Read(line, "Log.txt", out bool isDeleted));
        Assert.False(isDeleted);

        line = bookmark.ToLine(isDeleted: true);
        Assert.Equal("# Lesezeichen gelöscht: 24.12.2026 10:00:00:005;24.12.2026 09:59:57:005;", line);
        Assert.True(Bookmark.Read(line, "Log.txt", out isDeleted)!.IsSamePlace(bookmark));
        Assert.True(isDeleted);
        Assert.Equal("x y", (bookmark with { Comment = "x\ny " }).Comment);
    }

    [Theory]
    [InlineData("# Lesezeichen: gestern;;x")]
    [InlineData("# Lesezeichenliste")]
    [InlineData("# Art: Programm")]
    public void Other_lines_are_no_bookmarks(string line) => Assert.Null(Bookmark.Read(line, "", out _));

    [Fact]
    public void Line_that_was_shortened_by_hand_is_read() =>
        Assert.Equal(new Bookmark(Time, DateTime.MinValue), Bookmark.Read("# Lesezeichen: 24.12.2026 10:00:00:005", "", out _));

    [Fact]
    public void Entry_is_recognized_by_both_times()
    {
        var entry = LogEntry.Create(Time.AddTicks(9), Time.AddTicks(8), "", "", 2, EntryType.Controller, false);
        Assert.True(new Bookmark(Time, Time).IsFor(entry));
        Assert.False(new Bookmark(Time, DateTime.MinValue).IsFor(entry));
        Assert.False(new Bookmark(Time.AddMilliseconds(1), Time).IsFor(entry));
    }
}
