using KuglerLog.Models;
using Xunit;

namespace KuglerLog.Tests.Models;

public class EntryFilterTests
{
    private static readonly EntryFilter ShowAll = new(true, true, true, true, "", SearchScope.All);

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
    [InlineData("WIEGEN", SearchScope.All, true)]
    [InlineData("steuer", SearchScope.All, true)]
    [InlineData("24.12.2026", SearchScope.All, true)]
    [InlineData("02.01.2025", SearchScope.All, true)]
    [InlineData("fehlt", SearchScope.All, false)]
    [InlineData("24.12.2026 10:20", SearchScope.Added, true)]
    [InlineData("02.01.2025", SearchScope.Added, false)]
    [InlineData("03:04:05", SearchScope.Time, true)]
    [InlineData("24.12.2026", SearchScope.Time, false)]
    [InlineData("beendet", SearchScope.Text, true)]
    [InlineData("Steuerung", SearchScope.Text, false)]
    [InlineData("Steuerung", SearchScope.Type, true)]
    [InlineData("Wiegen", SearchScope.Type, false)]
    public void Search_looks_in_the_chosen_column(string search, SearchScope scope, bool expected) =>
        Assert.Equal(expected, (ShowAll with { Search = search, Scope = scope }).Matches(Entry("Wiegen beendet")));

    [Theory]
    [InlineData("w", SearchScope.All, 0, 0)]
    [InlineData("w", SearchScope.All, 1, 2)]
    [InlineData("wiegen s", SearchScope.Text, 1, 0)] // continues at the top
    [InlineData("prog", SearchScope.Type, 0, 1)]
    [InlineData("prog", SearchScope.All, 0, 1)]
    [InlineData("24.12.2026 11", SearchScope.Added, 0, 1)]
    [InlineData("24.12.2026 12", SearchScope.All, 0, 2)]
    [InlineData("02.01.", SearchScope.Time, 1, 1)]
    [InlineData("02.01.", SearchScope.All, 2, 2)]
    [InlineData("steuer", SearchScope.Added, 0, -1)] // letters can't start a time
    [InlineData("steuer", SearchScope.Time, 0, -1)]
    [InlineData("beendet", SearchScope.Text, 0, -1)] // only the start of a column counts
    [InlineData("", SearchScope.Added, 0, -1)]
    public void Typing_in_the_list_finds_the_next_entry(string typed, SearchScope scope, int start, int expected)
    {
        LogEntry[] entries = [Entry("Wiegen startet", hour: 10), Entry("Start", EntryType.App, 11), Entry("Wiegen beendet", hour: 12)];
        Assert.Equal(expected, EntryJump.Find(entries, typed, scope, start));
    }
}
