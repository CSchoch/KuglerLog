using PLCScribe.Models;
using Xunit;

namespace PLCScribe.Tests.Models;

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
    public void Set_finds_the_bookmark_of_an_entry()
    {
        var a = new Bookmark(Time, Time, "a", "A.txt");
        var b = new Bookmark(Time, Time, "b", "B.txt");
        var set = new BookmarkSet([a, b, new Bookmark(Time, DateTime.MinValue)]);
        var entry = LogEntry.Create(Time.AddTicks(9), Time.AddTicks(8), "", "", 2, EntryType.Controller, false);
        Assert.Equal(a, set.Find(entry));
        Assert.Equal(b, set.Find(entry, "B.txt"));
        Assert.Null(set.Find(entry, "C.txt"));
        Assert.Equal("x", new BookmarkSet([a with { File = "", Comment = "x" }]).Find(entry, "A.txt")?.Comment); // from the running list
        Assert.Contains("Comment = a", a.ToString());
        Assert.Null(set.Find(Time, Time.AddSeconds(1)));
        Assert.True(set.Contains(Time.AddTicks(1)));
        Assert.False(set.Contains(Time.AddMilliseconds(1)));
    }

    [Fact]
    public void List_tells_about_changes_and_saves_only_its_own()
    {
        var saved = new List<string>();
        string error = "";
        var list = new BookmarkList((b, isDeleted) => { saved.Add(b.ToLine(isDeleted)); return error; });
        int changes = 0;
        list.Changed += (_, _) => changes++;
        var bookmark = new Bookmark(Time, Time, "a");

        list.Load([bookmark]);
        list.Apply(bookmark with { Comment = "b" }, isDeleted: false);
        Assert.Equal("b", Assert.Single(list.All).Comment);
        Assert.True(list.IsSet(bookmark.Place()));
        list.Apply(bookmark, isDeleted: true);
        Assert.Empty(list.All);
        Assert.Empty(saved);
        Assert.Equal((3, 3), (changes, list.Version));

        error = "voll";
        Assert.Equal("voll", list.Set(bookmark));
        Assert.False(list.IsSet(bookmark));
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Entry_is_recognized_by_both_times()
    {
        var entry = LogEntry.Create(Time.AddTicks(9), Time.AddTicks(8), "", "", 2, EntryType.Controller, false);
        Assert.True(new Bookmark(Time, Time).IsFor(entry));
        Assert.False(new Bookmark(Time, DateTime.MinValue).IsFor(entry));
        Assert.False(new Bookmark(Time.AddMilliseconds(1), Time).IsFor(entry));
    }
}
