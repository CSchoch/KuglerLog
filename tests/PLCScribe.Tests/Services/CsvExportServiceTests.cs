using System.IO;
using System.Text;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using Xunit;

namespace PLCScribe.Tests.Services;

public sealed class CsvExportServiceTests : IDisposable
{
    private const string Header = "# PLCScribe-Protokoll, Format 2\r\n# Hinzugefügt;Zeit;Text;Daten\r\n";
    private static readonly DateTime Time = new(2026, 12, 24, 10, 20, 31, 456);

    private readonly TempFolder _folder = new();
    private readonly CsvExportService _csv;
    private readonly string _log;

    public CsvExportServiceTests()
    {
        _log = _folder.File("Log.txt");
        _csv = new CsvExportService { LogFilePath = _log };
    }

    public void Dispose() => _folder.Dispose();

    private static LogEntry Entry(string text, string data = "", EntryType type = EntryType.Controller,
                                  int dataType = 0, byte[]? bytes = null) =>
        LogEntry.Create(Time, Time, text, data, 2, type, false, dataType, bytes);

    private void Write(params string[] texts) => Assert.True(_csv.Write(texts.Select(t => Entry(t))), _csv.LastError);

    private static string Line(string text) => $"24.12.2026 10:20:31:456;24.12.2026 10:20:31:456;{text}\r\n";

    private string[] Files() => Directory.GetFiles(_folder.Path).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

    private static void SetDay(string path, int daysAgo) => File.SetLastWriteTime(path, DateTime.Now.AddDays(-daysAgo));

    private static string Dated(int daysAgo, string suffix = "") => $"Log_{DateTime.Today.AddDays(-daysAgo):yyyy-MM-dd}{suffix}.txt";

    // ── Format ────────────────────────────────────────────────────────────────

    [Fact]
    public void Samples_are_written_as_rows_of_numbers()
    {
        var samples = new TraceSamples(Time.AddSeconds(-1), 3, 360, 10, [new("Weg", "mm", false), new("Ein", "", true)], [1.5f, 1, -2, 0]);
        Assert.True(_csv.Write([LogEntry.CreateSamples(Time, "Achse 1", samples, false)]));
        Assert.Equal(Header + "24.12.2026 10:20:31:456;24.12.2026 10:20:30:456;Achse 1\r\n    # Art: Steuerung, Binär\r\n"
                     + "    # Trace 3 ab Wert 360 alle 10 ms: Weg [mm];Ein\r\n    # 1.5;TRUE\r\n    # -2;FALSE\r\n", File.ReadAllText(_log));
    }

    [Fact]
    public void New_file_starts_with_a_header_and_is_continued()
    {
        Write("eins");
        Write("zwei", "drei");
        Assert.Equal("\uFEFF" + Header + Line("eins") + Line("zwei") + Line("drei"),
                     Encoding.UTF8.GetString(File.ReadAllBytes(_log)));
        Assert.Equal("", _csv.LastError);
    }

    [Theory]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("a \"b\"", "\"a \"\"b\"\"\"")]
    [InlineData("a\r\nb", "a b")]
    public void Special_characters_do_not_break_a_line(string text, string expected)
    {
        Write(text);
        Assert.EndsWith(Header + Line(expected), File.ReadAllText(_log));
    }

    [Fact]
    public void Data_type_and_raw_bytes_are_written_below_the_entry()
    {
        _csv.Write([Entry("Wiegen", "x: 1\r\ny: 2\r\n", dataType: 7, bytes: [0, 0x48, 0x41, 0, 0]),
                    Entry("Leer", dataType: 8, bytes: [0, 0]),
                    Entry("Weg", type: EntryType.App | EntryType.Error)]);
        Assert.EndsWith(Header + Line("Wiegen;x: 1;y: 2") + "    # Rohdaten Typ 7: 004841\r\n"
                        + Line("Leer") + "    # Rohdaten Typ 8: 00\r\n"
                        + Line("Weg") + "    # Art: Programm, Fehler\r\n", File.ReadAllText(_log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Delphi_file_is_continued_in_utf16(bool withByteOrderMark)
    {
        var utf16 = new UnicodeEncoding(false, withByteOrderMark);
        File.WriteAllText(_log, "24.12.2026 alt ü\r\n", utf16);
        Write("neu ü");
        Assert.Equal("24.12.2026 alt ü\r\n" + Line("neu ü"), File.ReadAllText(_log, utf16));
    }

    [Theory]
    [InlineData("cut off")]
    [InlineData("x")] // too short to recognize the encoding
    public void Line_that_was_cut_off_is_ended_first(string rest)
    {
        File.WriteAllText(_log, rest);
        Write("neu");
        Assert.Equal(rest + "\r\n" + Line("neu"), File.ReadAllText(_log));
    }

    [Fact]
    public void Single_byte_of_a_utf16_file_is_not_mistaken_for_a_line_end()
    {
        File.WriteAllBytes(_log, [(byte)'a', 0]);
        Write("neu");
        Assert.Equal("a\r\n" + Line("neu"), File.ReadAllText(_log, Encoding.Unicode));
    }

    // ── Errors ────────────────────────────────────────────────────────────────

    [Fact]
    public void Without_a_file_name_nothing_is_written()
    {
        _csv.LogFilePath = "";
        Assert.False(_csv.Write([Entry("a")]));
        Assert.Equal("Kein Dateiname angegeben", _csv.LastError);
    }

    [Fact]
    public void Missing_folder_is_created()
    {
        _csv.LogFilePath = Path.Combine(_folder.Path, "a", "b", "Log.txt");
        Write("a");
        Assert.True(File.Exists(_csv.LogFilePath));
    }

    [Fact]
    public void Locked_file_is_reported_and_written_once_it_is_free()
    {
        Write("eins");
        using (new FileStream(_log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(_csv.Write([Entry("zwei")]));
            Assert.Equal("Datei wird von einem anderen Programm verwendet", _csv.LastError);

            long start = Environment.TickCount64;
            Assert.False(_csv.Write([Entry("zwei")]));
            Assert.InRange(Environment.TickCount64 - start, 0, 400); // waits only the first time
        }
        Write("zwei");
        Assert.EndsWith(Line("eins") + Line("zwei"), File.ReadAllText(_log));
    }

    [Fact]
    public async Task Waits_briefly_while_a_second_program_writes()
    {
        Write("eins");
        var other = new FileStream(_log, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var write = Task.Run(() => Write("zwei"), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        other.Dispose();
        await write;
    }

    [Fact]
    public void After_a_failed_write_the_file_has_its_old_content()
    {
        Write("eins");
        string before = File.ReadAllText(_log);
        // Another program locks the end of the file, so it can be opened, but not extended
        using (var other = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            other.Lock(other.Length, 1000);
            Assert.False(_csv.Write([Entry("zwei")]));
            Assert.Equal("Datei wird von einem anderen Programm verwendet", _csv.LastError);
            other.Unlock(other.Length, 1000);
        }
        Assert.Equal(before, File.ReadAllText(_log));
    }

    // ── A new file every day ──────────────────────────────────────────────────

    [Fact]
    public void File_of_another_day_gets_its_date_before_the_next_entry()
    {
        Write("gestern");
        SetDay(_log, 1);
        Write("heute");
        Assert.Equal(["Log.txt", Dated(1)], Files());
        Assert.Contains("gestern", File.ReadAllText(_folder.File(Dated(1))));
        Assert.EndsWith(Header + Line("heute"), File.ReadAllText(_log));
    }

    [Fact]
    public void New_day_starts_without_new_entries_too()
    {
        Assert.False(_csv.StartNewDay()); // no file yet
        Write("gestern");
        Assert.False(_csv.StartNewDay()); // still the same day
        SetDay(_log, 1);
        Assert.True(_csv.StartNewDay());
        Assert.False(_csv.StartNewDay());
        Assert.Equal([Dated(1)], Files());
    }

    [Fact]
    public void Second_file_of_a_day_gets_a_number()
    {
        for (int i = 0; i < 3; i++)
        {
            Write("gestern");
            SetDay(_log, 1);
            Assert.True(_csv.StartNewDay());
        }
        Assert.Equal([Dated(1), Dated(1, "_2"), Dated(1, "_3")], Files());
    }

    [Fact]
    public void File_that_can_not_be_renamed_is_continued_and_renamed_later()
    {
        Write("gestern");
        SetDay(_log, 1);
        using (new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Write("heute"); // this changes the date of the file
            Assert.False(_csv.StartNewDay());
        }
        Assert.Equal(["Log.txt"], Files());
        Assert.True(_csv.StartNewDay());
        Assert.Equal([Dated(1)], Files());
    }

    [Fact]
    public void Full_file_is_replaced_on_the_same_day()
    {
        CreateFile("Log.txt", CsvExportService.MaxFileSizeBytes);
        Write("neu");
        Assert.Equal(["Log.txt", Dated(0)], Files());
        Assert.EndsWith(Header + Line("neu"), File.ReadAllText(_log));
    }

    [Fact]
    public void Oldest_files_are_deleted_when_the_space_is_used_up()
    {
        const long full = CsvExportService.MaxFileSizeBytes;
        CreateFile(Dated(4), 1000);
        CreateFile(Dated(3), full);
        CreateFile(Dated(2), full);
        CreateFile(Dated(2, "_2"), 1000);
        CreateFile("Log_2.txt", 1000);        // name of an older version, always the oldest
        CreateFile("Log_Notiz.txt", 1000);    // files of the user
        CreateFile("Log_3.txt", 1000);        // more than -FileCount, so not one of ours
        CreateFile("Log_1_2_3.txt", 1000);
        CreateFile("Log_2020-01-01_x.txt", 1000);
        CreateFile("Log_.txt", 1000);
        CreateFile("Andere.txt", 1000);
        _csv.MaxFileCount = 2; // the current file and one and a half older ones
        Write("gestern");
        SetDay(_log, 1);
        _csv.StartNewDay();

        var files = Files();
        Assert.Contains(Dated(1), files);
        Assert.Contains(Dated(2), files);
        Assert.Contains(Dated(2, "_2"), files);
        Assert.DoesNotContain(Dated(3), files);
        Assert.DoesNotContain(Dated(4), files);
        Assert.DoesNotContain("Log_2.txt", files);
        Assert.Subset(files.ToHashSet(), new HashSet<string>
            { "Log_3.txt", "Log_Notiz.txt", "Log_1_2_3.txt", "Log_2020-01-01_x.txt", "Log_.txt", "Andere.txt" });
    }

    [Fact]
    public void There_is_always_space_for_one_file()
    {
        _csv.MaxFileCount = 0;
        Assert.Equal(1, _csv.MaxFileCount);
    }

    private void CreateFile(string name, long length)
    {
        using var stream = File.Create(_folder.File(name));
        stream.WriteByte((byte)'2');
        stream.SetLength(length);
    }

    // ── USB copy ──────────────────────────────────────────────────────────────

    [Fact]
    public void Usb_copy_contains_all_files_and_skips_unchanged_ones()
    {
        using var stick = new TempFolder();
        Write("gestern");
        SetDay(_log, 1);
        Write("heute");

        string target = _csv.CopyTo(stick.Path);

        Assert.Equal(Path.Combine(stick.Path, Path.GetFileName(_folder.Path)), target);
        string copy = Path.Combine(target, "Log.txt"), older = Path.Combine(target, Dated(1));
        Assert.Equal(File.ReadAllText(_log), File.ReadAllText(copy));
        Assert.Equal(File.GetLastWriteTimeUtc(_log), File.GetLastWriteTimeUtc(copy));

        // Same length and time: the copy is not touched again
        DateTime time = File.GetLastWriteTimeUtc(older);
        string changed = File.ReadAllText(older).Replace("gestern", "GESTERN");
        File.WriteAllText(older, changed, Encoding.UTF8);
        File.SetLastWriteTimeUtc(older, time);
        Write("noch eine");
        _csv.CopyTo(stick.Path);
        Assert.Equal(changed, File.ReadAllText(older));
        Assert.Contains("noch eine", File.ReadAllText(copy));
    }

    [Fact]
    public void Usb_copy_without_a_log_file_creates_only_the_folder()
    {
        using var stick = new TempFolder();
        Assert.Empty(Directory.GetFiles(_csv.CopyTo(stick.Path)));
    }

    [Fact]
    public void Default_file_is_in_the_documents() =>
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), CsvExportService.DefaultLogFilePath());

    [Fact]
    public void Log_of_KuglerLog_is_continued_until_there_is_a_new_folder()
    {
        using var documents = new TempFolder();
        string old = Path.Combine(documents.Path, "KuglerLog", "Log.txt");
        string own = Path.Combine(documents.Path, "PLCScribe", "Log.txt");

        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        Assert.Equal(own, CsvExportService.DefaultLogFilePath(documents.Path)); // the old folder is empty

        File.WriteAllText(old, "");
        Assert.Equal(old, CsvExportService.DefaultLogFilePath(documents.Path));

        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        Assert.Equal(own, CsvExportService.DefaultLogFilePath(documents.Path));
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    private string Mark(DateTime added, string comment = "") => _csv.SaveBookmark(new Bookmark(added, added, comment), isDeleted: false);

    [Fact]
    public void Bookmark_is_added_to_the_file_without_changing_its_day()
    {
        Write("a");
        SetDay(_log, 1);
        var changed = File.GetLastWriteTimeUtc(_log);
        Assert.Equal("", Mark(Time, "Ventil; zu"));
        Assert.Equal(changed, File.GetLastWriteTimeUtc(_log));
        Assert.Equal(Header + Line("a") + "# Lesezeichen: 24.12.2026 10:20:31:456;24.12.2026 10:20:31:456;Ventil; zu\r\n", File.ReadAllText(_log));
        Assert.True(_csv.StartNewDay()); // it is still the file of yesterday
    }

    [Fact]
    public void Bookmark_goes_to_the_file_of_its_entry()
    {
        void WriteAt(DateTime time) => Assert.True(_csv.Write([LogEntry.Create(time, time, "x", "", 2, EntryType.Controller, true)]));
        WriteAt(Time);
        SetDay(_log, 1);
        Assert.True(_csv.StartNewDay());
        string older = _folder.File(Dated(1));
        Assert.Equal("", Mark(Time, "gleich nach Mitternacht")); // there is no new file yet
        WriteAt(Time.AddDays(1));
        Assert.Equal("", Mark(Time.AddHours(1), "alt"));
        Assert.Equal("", Mark(Time.AddDays(1), "neu"));
        Assert.Equal("", Mark(Time.AddDays(-9), "davor"));

        Assert.Equal(["gleich nach Mitternacht", "alt"], Comments(older));
        Assert.Equal(["neu", "davor"], Comments(_log));

        Assert.Equal([older, _log], _csv.GetFiles());
        Assert.Equal(older, _csv.FindFile(Time.AddHours(1)));
        Assert.Equal(_log, _csv.FindFile(Time.AddDays(2)));
        Assert.Null(_csv.FindFile(Time.AddDays(-9))); // deleted long ago
        using (File.Open(_log, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Null(_csv.FindFile(Time.AddDays(2)));
        Assert.Empty(new CsvExportService().GetFiles());

        static string[] Comments(string path) =>
            File.ReadLines(path).Where(l => l.StartsWith("# Lesezeichen")).Select(l => l.Split(';')[2]).ToArray();
    }

    [Fact]
    public void Bookmark_that_cannot_be_saved_gives_the_reason()
    {
        Assert.Equal("Datei oder Ordner nicht gefunden", Mark(Time));
        File.WriteAllText(_log, "Notiz\r\n"); // no entry
        Assert.Equal("", Mark(Time));
        using (new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal("Datei wird von einem anderen Programm verwendet", Mark(Time));
        _csv.LogFilePath = "";
        Assert.Equal("Kein Dateiname angegeben", Mark(Time));
    }
}
