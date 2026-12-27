using System.IO;
using System.Text;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using Xunit;

namespace PLCScribe.Tests.Services;

public sealed class SavedLogTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 12, 24, 10, 0, 0, 5);
    private static readonly EntryFilter Everything = new(true, true, true, true, "", []);
    private static CancellationToken None => TestContext.Current.CancellationToken;

    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private static LogEntry Entry(int second, string text, string data = "", EntryType type = EntryType.Controller,
                                  int dataType = 0, byte[]? bytes = null) =>
        LogEntry.Create(Time.AddSeconds(second), type.HasFlag(EntryType.App) ? DateTime.MinValue : Time.AddSeconds(second - 1),
                        text, data, data == "" ? 2 : 3, type, true, dataType, bytes);

    private string Write(string name, params LogEntry[] entries)
    {
        string path = _folder.File(name);
        Assert.True(new CsvExportService { LogFilePath = path }.Write(entries));
        return path;
    }

    private static string[] Texts(SavedLog log) => Enumerable.Range(0, log.Count).Select(i => log.Read(i).Text).ToArray();

    [Fact]
    public async Task Entries_come_back_as_they_were_recorded()
    {
        string path = Write("Log.txt",
            Entry(1, "Start; \"Wiegen\" ü"),
            Entry(2, "Daten", "r_X: 1.5\r\nstr_Y: a;b\r\n", dataType: 7, bytes: [0, 0x48, 3, 0, 0]),
            Entry(3, "Verbindung getrennt", type: EntryType.App | EntryType.Error));
        using var log = await SavedLog.OpenAsync([path], None);

        Assert.Equal(3, log.Count);
        Assert.Empty(log.Errors);
        Assert.Equal("Log.txt", log.FileName(0));
        var first = log.Read(0);
        Assert.Equal("Start; \"Wiegen\" ü", first.Text);
        Assert.Equal("24.12.2026 10:00:01:005", first.AddedFormatted);
        Assert.Equal("24.12.2026 10:00:00:005", first.DeviceTimeFormatted);
        Assert.Equal(EntryType.Controller, first.EntryType);
        Assert.False(first.HasData);

        var data = log.Read(1);
        Assert.Equal("r_X: 1.5\r\nstr_Y: a;b\r\n", data.Data);
        Assert.Equal(7, data.DataType);
        Assert.Equal([0, 0x48, 3], data.DataBytes.ToArray());

        Assert.Equal(EntryType.App | EntryType.Error, log.Read(2).EntryType);
        Assert.Equal(EntryType.App | EntryType.Error, log.TypeOf(2));
        Assert.Equal("", log.Read(2).DeviceTimeFormatted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delphi_log_in_utf16_is_read(bool withByteOrderMark)
    {
        string path = _folder.File("Log.txt");
        File.WriteAllText(path, "24.12.2026 10:00:00:000;09:59:59:000;Tür zu;r_X: 1\r\n24.12.2026 10:00:01:000;;Ende\r\n",
                          new UnicodeEncoding(false, withByteOrderMark));
        using var log = await SavedLog.OpenAsync([path], None);
        Assert.Equal(["Tür zu", "Ende"], Texts(log));
        Assert.Equal("09:59:59:000", log.Read(0).DeviceTimeFormatted);
        Assert.Equal("r_X: 1\r\n", log.Read(0).Data);
    }

    [Fact]
    public async Task Changed_and_damaged_lines_are_shown_as_text()
    {
        string path = _folder.File("Log.txt",
            "Notiz oben\n\n# Kommentar\n24.12.2026 10:00:00:000;;A\n    # Rohdaten Typ 1: ABC\nNotiz\n24.12.2026 10:0");
        using var log = await SavedLog.OpenAsync([path], None);
        Assert.Equal(["Notiz oben", "A", "Notiz", "24.12.2026 10:0"], Texts(log));
        Assert.Equal(log.Read(1).Added, log.Read(2).Added);
        Assert.True(log.Read(1).DataBytes.IsEmpty);
    }

    [Fact]
    public async Task Several_files_are_one_log_in_the_order_of_time()
    {
        string a = Write("A.txt", Entry(1, "a1"), Entry(4, "a4"), Entry(5, "a5"));
        string b = Write("B.txt", Entry(2, "b2"), Entry(3, "b3"), Entry(6, "b6"));
        string c = Write("C.txt", Entry(0, "c0"));
        using var log = await SavedLog.OpenAsync([a, b, c], None);
        Assert.Equal(["c0", "a1", "b2", "b3", "a4", "a5", "b6"], Texts(log));
        Assert.Equal("B.txt", log.FileName(2));
        Assert.Equal(3, log.Sources.Count);
    }

    [Fact]
    public async Task Daily_files_belong_to_the_same_source()
    {
        string[] paths = [Write("Log.txt", Entry(9, "x")), Write("Log_2026-12-23.txt", Entry(1, "y")),
                          Write("Log_2026-12-23_2.txt", Entry(2, "z")), Write("Log_3.txt", Entry(0, "w"))];
        using var log = await SavedLog.OpenAsync(paths, None);
        Assert.Single(log.Sources);
    }

    [Fact]
    public async Task File_that_cannot_be_opened_does_not_stop_the_others()
    {
        string good = Write("Log.txt", Entry(1, "x"));
        using var log = await SavedLog.OpenAsync([_folder.File("fehlt.txt"), good], None);
        Assert.Equal(["fehlt.txt: Datei oder Ordner nicht gefunden"], log.Errors);
        Assert.Equal([good], log.Files);
        Assert.Equal(["x"], Texts(log));
    }

    [Fact]
    public async Task Opening_can_be_cancelled()
    {
        string path = Write("Log.txt", Entry(1, "x"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SavedLog.OpenAsync([path], new CancellationToken(true)));
        File.Delete(path); // not open any more
    }

    [Fact]
    public async Task Recording_goes_on_while_the_file_is_open()
    {
        var csv = new CsvExportService { LogFilePath = _folder.File("Log.txt") };
        csv.Write([Entry(1, "alt")]);
        using var log = await SavedLog.OpenAsync([csv.LogFilePath], None);
        Assert.True(csv.Write([Entry(2, "neu")]), csv.LastError);
        Assert.Equal(["alt"], Texts(log));
        File.Move(csv.LogFilePath, _folder.File("Log_2026-12-24.txt")); // next day
        Assert.Equal(["alt"], Texts(log));
    }

    [Fact]
    public async Task Entry_longer_than_the_reading_buffers_is_complete()
    {
        string text = new('x', 1_500_000);
        string path = _folder.File("Log.txt", $"24.12.2026 10:00:00:000;;{text}\r\n24.12.2026 10:00:01:000;;Ende\r\n");
        using var log = await SavedLog.OpenAsync([path], None);
        Assert.Equal([text, "Ende"], Texts(log));
    }

    [Fact]
    public async Task Unreadable_entry_says_why()
    {
        string path = Write("Log.txt", Entry(1, "x"));
        var log = await SavedLog.OpenAsync([path], None);
        log.Dispose();
        Assert.StartsWith("Eintrag kann nicht gelesen werden", log.Read(0).Text);
    }

    [Fact]
    public async Task File_that_was_shortened_gives_what_is_left()
    {
        string path = Write("Log.txt", Entry(1, "weg"));
        using var log = await SavedLog.OpenAsync([path], None);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) file.SetLength(0);
        Assert.Equal("", log.Read(0).Text);
    }

    [Fact]
    public async Task Filter_finds_rows_in_all_parts()
    {
        var entries = Enumerable.Range(0, 60_000).Select(i => Entry(i, $"Nr. {i}", type: i % 2 == 0 ? EntryType.Controller : EntryType.App));
        string path = Write("Log.txt", entries.ToArray());
        using var log = await SavedLog.OpenAsync([path], None);

        Assert.Null(await log.FilterAsync(Everything, None));
        int[]? first = await log.FilterAsync(Everything with { Search = "Nr. 0" }, None);
        Assert.Equal([0], first!);
        int[]? last = await log.FilterAsync(Everything with { Search = "59999" }, None);
        Assert.Equal([59_999], last!);
        var onlyApp = await log.FilterAsync(Everything with { Controller = false }, None);
        Assert.Equal(30_000, onlyApp!.Length);
        Assert.Equal(onlyApp.Order(), onlyApp);
        int[]? byTime = await log.FilterAsync(Everything with { Controller = false, Search = "10:00:01" }, None);
        Assert.Equal([1], byTime!);
    }

    [Fact]
    public async Task Entries_of_bookmarks_are_found()
    {
        string first = _folder.File("Log.txt"), second = _folder.File("B.txt");
        File.WriteAllText(first, "24.12.2026 10:00:00:000;24.12.2026 09:00:00:000;a\r\n24.12.2026 10:00:00:000;;b\r\n24.12.2026 10:05:00:000;;c\r\n");
        File.WriteAllText(second, "24.12.2026 10:00:00:000;;d\r\n");
        using var log = await SavedLog.OpenAsync([first, second], None);
        var time = new DateTime(2026, 12, 24, 10, 0, 0);
        string TextOf(int row) => row < 0 ? "" : log.Read(row).Text;

        var b       = new Bookmark(time, DateTime.MinValue, "x", first);
        var between = new Bookmark(time.AddMinutes(1), time.AddMinutes(1), "", first);
        Assert.Equal(["b", "", "d", "a"], log.FindRows([b, between, b with { File = second }, new Bookmark(time, time.AddHours(-1))]).Select(TextOf));
        Assert.Equal("b", TextOf(log.FindRowAt(b)));
        Assert.Equal(time, log.AddedOf(log.FindRowAt(between)));
        Assert.Equal(-1, log.FindRowAt(new Bookmark(time.AddDays(-1), time)));

        var marked = Everything with { Marked = new BookmarkSet([b with { File = "" }, between]) };
        Assert.Equal(["b", "d"], (await log.FilterAsync(marked, None))!.Select(TextOf).Order()); // the time is the same in both files
    }

    [Fact]
    public async Task Columns_and_decoded_fields_can_be_filtered()
    {
        string first = _folder.File("Log.txt"), second = _folder.File("B.txt");
        File.WriteAllText(first,
            "24.12.2026 10:00:00:000;24.12.2026 09:00:00:000;Wiegen;r_X: 5;\"s_Y: a;b\"\r\n"
            + "24.12.2026 10:01:00:000;09:01:00:000;Wiegen;r_X: 12,5\r\n"
            + "von Hand geändert r_X: 7\r\n"
            + "24.12.2026 10:02:00:000;;Störung;z: 1\r\n    # Art: Programm, Fehler\r\n"
            + "24.12.2026 10:03:00:000;24.12.2026 10:03:00:000;Achse\r\n"
            + "    # Art: Steuerung, Binär\r\n    # Trace 1 ab Wert 0 alle 10 ms: x\r\n    # 17\r\n");
        File.WriteAllText(second, "24.12.2026 11:00:00:000;;Ende\r\n");
        using var log = await SavedLog.OpenAsync([first, second], None);

        async Task Check(ColumnKind kind, string input, string column, params int[] expected)
        {
            var filter = Everything with { Columns = [ColumnFilter.Create(kind, column, input, out _)!] };
            Assert.Equal((IEnumerable<int>)expected, await log.FilterAsync(filter, None));
        }

        await Check(ColumnKind.Field, ">5", "r_X", 1);
        await Check(ColumnKind.Field, "a;b", "s_Y", 0);
        await Check(ColumnKind.Time, "24.12.2026 9:00-9:30", "", 0, 1);
        await Check(ColumnKind.Added, "10:00", "", 0);
        await Check(ColumnKind.File, "b.txt", "", 5);
        await Check(ColumnKind.Text, "hand", "", 2);
        await Check(ColumnKind.Data, "z", "", 3);
        int[]? sample = await log.FilterAsync(Everything with { Search = "17" }, None);
        Assert.Equal([4], sample!);
        Assert.Equal(["r_X", "s_Y"], (await log.FindFieldsAsync(None)).Order()); // not of errors and samples
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // Delphi
    public async Task Bookmarks_are_read_and_do_not_belong_to_the_entry_above(bool isUtf16)
    {
        string path = Write("Log.txt", Entry(1, "a"), Entry(2, "b"));
        if (isUtf16) File.WriteAllText(path, File.ReadAllText(path), new UnicodeEncoding(false, false));
        // A group of samples, in which every "#" line is a sample
        string group = "24.12.2026 10:00:03:000;24.12.2026 10:00:03:000;Trace\r\n    # Art: Steuerung, Binär\r\n    # Trace 1 ab Wert 0 alle 10 ms: x\r\n    # 1\r\n    # 2\r\n";
        File.AppendAllText(path, group, isUtf16 ? new UnicodeEncoding(false, false) : new UTF8Encoding(false));

        var csv = new CsvExportService { LogFilePath = path };
        string comment = new('ü', 200);
        var first = new Bookmark(Time.AddSeconds(1), Time);
        Assert.Equal("", csv.SaveBookmark(first, false));
        Assert.Equal("", csv.SaveBookmark(first with { Comment = comment }, false));
        Assert.Equal("", csv.SaveBookmark(new Bookmark(Time.AddSeconds(2), Time.AddSeconds(1), "weg"), false));
        Assert.Equal("", csv.SaveBookmark(new Bookmark(Time.AddSeconds(2), Time.AddSeconds(1)), true));
        File.AppendAllText(path, "# Lesezeichen: ?\r\n", isUtf16 ? new UnicodeEncoding(false, false) : new UTF8Encoding(false));

        using var log = await SavedLog.OpenAsync([path], None);
        Assert.Equal(3, log.Count);
        Assert.Equal(new Bookmark(Time.AddSeconds(1), Time, comment, path), Assert.Single(log.Bookmarks));
        Assert.True(log.Bookmarks.Single().IsFor(log.Read(0)));
        Assert.DoesNotContain("Lesezeichen", log.Read(2).Data);
        var data = TraceData.Build(log, None);
        Assert.Equal(2, Assert.Single(data.Signals).Count);
        Assert.Equal((Time.AddSeconds(1), Time, path), (log.AddedOf(0), log.DeviceOf(0), log.FileOf(0)));
    }
}
