using PLCScribe.Models;
using Xunit;

namespace PLCScribe.Tests.Models;

public class EntryFilterTests
{
    private static readonly EntryFilter ShowAll = new(true, true, true, true, "", []);

    private static LogEntry Entry(string text, EntryType type = EntryType.Controller, int hour = 10) =>
        LogEntry.Create(new DateTime(2026, 12, 24, hour, 20, 30), new DateTime(2025, 1, 2, 3, 4, 5), text, "", 2, type, false);

    [Fact]
    public void Entry_is_hidden_if_one_of_its_types_is_off_but_errors_depend_only_on_theirs()
    {
        var controller = Entry("a");
        var binary     = Entry("a", EntryType.Controller | EntryType.Binary);
        var app        = Entry("a", EntryType.App);
        var error      = Entry("a", EntryType.App | EntryType.Error);
        LogEntry[] all = [controller, binary, app, error];

        Assert.All(all, e => Assert.True(ShowAll.Matches(e)));
        Assert.Equal([app, error], all.Where((ShowAll with { Controller = false }).Matches));
        Assert.Equal([controller, app, error], all.Where((ShowAll with { Binary = false }).Matches));
        Assert.Equal([controller, binary, error], all.Where((ShowAll with { App = false }).Matches));
        Assert.Equal([controller, binary, app], all.Where((ShowAll with { Error = false }).Matches));
    }

    [Theory]
    [InlineData("WIEGEN", true)]
    [InlineData("steuer", true)]
    [InlineData("24.12.2026 10:20", true)]
    [InlineData("02.01.2025", true)]
    [InlineData("03:04:05", true)]
    [InlineData("netto: 12", true)] // only in the data
    [InlineData("24.12.2027", false)]
    [InlineData("fehlt", false)]
    public void Search_looks_everywhere_in_the_entry(string search, bool expected)
    {
        var entry = LogEntry.Create(new DateTime(2026, 12, 24, 10, 20, 30), new DateTime(2025, 1, 2, 3, 4, 5), "Wiegen beendet",
                                    "r_Netto: 12.5\r\n", 3, EntryType.Controller, false);
        Assert.Equal(expected, (ShowAll with { Search = search }).Matches(entry));
    }

    [Fact]
    public void Entry_without_a_device_time_is_not_found_by_the_time_zero() =>
        Assert.False((ShowAll with { Search = "00:00:00" }).Matches(
            LogEntry.Create(new DateTime(2026, 12, 24, 10, 20, 30), DateTime.MinValue, "a", "", 0, EntryType.App, false)));

    [Fact]
    public void All_column_filters_have_to_match()
    {
        static ColumnFilter Read(ColumnKind kind, string input) => ColumnFilter.Create(kind, "", input, out _)!;
        LogEntry[] entries = [Entry("Achse 3", hour: 10), Entry("Achse 3", hour: 11), Entry("Achse 4", hour: 10)];
        var filter = ShowAll with { Columns = [Read(ColumnKind.Text, "achse 3"), Read(ColumnKind.Added, "10:00-10:30")] };
        Assert.Equal([entries[0]], entries.Where(filter.Matches));
        Assert.DoesNotContain(entries, (filter with { Search = "Achse 4" }).Matches);

        Assert.True(ShowAll.IsEmpty);
        Assert.False(filter.IsEmpty);
        var byTime = ShowAll with { Columns = [Read(ColumnKind.Added, "10:20")] };
        Assert.False(byTime.IsEmpty);
        Assert.False(byTime.NeedsText);
        Assert.False(filter.NeedsData);
    }

    [Fact]
    public void Only_entries_with_a_bookmark_can_be_shown()
    {
        LogEntry[] entries = [Entry("a", hour: 10), Entry("b", hour: 11), Entry("b", hour: 12)];
        var filter = ShowAll with { Marked = new BookmarkSet([Bookmark.For(entries[0]), Bookmark.For(entries[1])]) };
        Assert.False(filter.IsEmpty);
        Assert.Equal([entries[0], entries[1]], entries.Where(filter.Matches));
        Assert.Equal([entries[1]], entries.Where((filter with { Search = "b" }).Matches));
        var sameTime = LogEntry.Create(entries[0].Added, DateTime.MinValue, "c", "", 0, EntryType.App, false);
        Assert.False(filter.Matches(sameTime));
    }

    [Theory]
    [InlineData("w", 0, 0)]
    [InlineData("w", 1, 2)]
    [InlineData("wiegen s", 1, 0)] // continues at the top
    [InlineData("prog", 0, 1)]
    [InlineData("24.12.2026 12", 0, 2)]
    [InlineData("02.01.", 2, 2)]
    [InlineData("beendet", 0, -1)] // only the start of a column counts
    [InlineData("", 0, -1)]
    public void Typing_in_the_list_finds_the_next_entry(string typed, int start, int expected)
    {
        LogEntry[] entries = [Entry("Wiegen startet", hour: 10), Entry("Start", EntryType.App, 11), Entry("Wiegen beendet", hour: 12)];
        Assert.Equal(expected, EntryJump.Find(entries, typed, start));
    }
}
