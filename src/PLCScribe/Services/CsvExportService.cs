using System.Globalization;
using System.IO;
using System.Text;
using PLCScribe.Helpers;
using PLCScribe.Models;

namespace PLCScribe.Services;

/// <summary>
/// CSV log export with rolling file support.
/// One line per entry as in the Delphi version, always with date and milliseconds:
///   added;deviceTime;text[;data line 1;data line 2;...]
/// Lines starting with '#' (after spaces) hold what does not fit in there. They belong to the entry above:
///   # Art: Programm, Fehler        entry type, only if it is not just "Steuerung"
///   # Rohdaten Typ 7: 0000484103   type and bytes of a data message, without the zeros at the end
///   # Trace 3 ab Wert 360 …         samples of a trace, see TraceFormat
/// Bookmarks are added at the end when they are set, so they name their entry by its times; the last line counts:
///   # Lesezeichen: added;deviceTime;comment
/// Entry lines always start with a digit, so the two can't be confused.
/// A new file starts every day, and when the file exceeds MaxFileSizeBytes.
/// </summary>
public sealed class CsvExportService
{
    public const long MaxFileSizeBytes = 500L * 1024 * 1024; // 500 MB

    private const string Header = "# PLCScribe-Protokoll, Format 2\r\n# Hinzugefügt;Zeit;Text;Daten\r\n";
    public const int DefaultFileCount = 4;
    private const string DetailPrefix = "    # ";

    private string _logFilePath = "";
    private int _maxFileCount = DefaultFileCount;
    private readonly object _lock = new();

    public string LogFilePath
    {
        get => _logFilePath;
        set { lock (_lock) { _logFilePath = value; _pendingDay = null; } }
    }

    /// <summary>Space for the log, as a number of full files of MaxFileSizeBytes.</summary>
    public int MaxFileCount
    {
        get => _maxFileCount;
        set => _maxFileCount = Math.Max(1, value);
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>Reason why the last write failed; empty if it worked.</summary>
    public string LastError { get; private set; } = "";

    /// <summary>
    /// Appends entries. The file is open only while writing, so other programs and a second
    /// PLCScribe can use it too. Returns false if the entries could not be written.
    /// </summary>
    public bool Write(IEnumerable<LogEntry> entries)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(_logFilePath))
            {
                LastError = "Kein Dateiname angegeben";
                return false;
            }
            try
            {
                Append(entries);
                LastError = "";
                return true;
            }
            catch (Exception ex)
            {
                LastError = FileErrorText.Describe(ex);
                return false;
            }
        }
    }

    /// <summary>Appends one line per entry. After an error the file has its old content again.</summary>
    private void Append(IEnumerable<LogEntry> entries)
    {
        string? dir = Path.GetDirectoryName(_logFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        RotateIfNeeded();

        using var stream = OpenLogFile(_logFilePath, FileMode.OpenOrCreate, waits: LastError == "");
        var text = new StringBuilder();
        if (stream.Length == 0) text.Append(Header);
        foreach (var entry in entries) text.Append(FormatLine(entry));
        AppendText(stream, text);
    }

    private static void AppendText(FileStream stream, StringBuilder text)
    {
        var encoding = DetectEncoding(stream);
        long oldLength = stream.Length;
        if (oldLength > 0 && !EndsWithNewLine(stream, encoding)) text.Insert(0, "\r\n"); // cut off by a power failure
        stream.Seek(0, SeekOrigin.End);
        try
        {
            if (oldLength == 0) stream.Write(encoding.GetPreamble());
            stream.Write(encoding.GetBytes(text.ToString()));
            stream.Flush();
        }
        catch
        {
            stream.SetLength(oldLength); // no half lines, the entries are written again later
            throw;
        }
    }

    /// <summary>Opens the file, waiting briefly if another PLCScribe is writing to it right now.</summary>
    /// <param name="waits">False after an earlier failure, so a file that stays locked does not slow down the program.</param>
    private static FileStream OpenLogFile(string path, FileMode mode, bool waits)
    {
        long giveUpAt = Environment.TickCount64 + 500;
        while (true)
        {
            try
            {
                return new FileStream(path, mode, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0);
            }
            catch (IOException ex) when (FileErrorText.IsInUse(ex) && waits && Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(Random.Shared.Next(1, 10)); // random, so two programs do not keep colliding
            }
        }
    }

    /// <summary>
    /// UTF-8 for new files. The Delphi version wrote UTF-16 without a byte order mark; such a
    /// file is continued in UTF-16, because mixed encodings would make it unreadable.
    /// </summary>
    private static Encoding DetectEncoding(FileStream stream)
    {
        Span<byte> start = stackalloc byte[2];
        if (stream.ReadAtLeast(start, 2, throwOnEndOfStream: false) < 2) return Encoding.UTF8;

        // Every line starts with an ASCII character, so in UTF-16 the second byte is zero
        bool isUtf16 = start[1] == 0 || (start[0] == 0xFF && start[1] == 0xFE);
        return isUtf16 ? new UnicodeEncoding(bigEndian: false, byteOrderMark: false) : Encoding.UTF8;
    }

    private static bool EndsWithNewLine(FileStream stream, Encoding encoding)
    {
        byte[] newLine = encoding.GetBytes("\n");
        if (stream.Length < newLine.Length) return false;
        stream.Seek(-newLine.Length, SeekOrigin.End);
        var end = new byte[newLine.Length];
        stream.ReadExactly(end);
        return end.AsSpan().SequenceEqual(newLine);
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Adds a bookmark to the file that contains its entry, or a line that it was deleted.
    /// Returns the reason if that failed, otherwise an empty text.
    /// </summary>
    public string SaveBookmark(Bookmark bookmark, bool isDeleted)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(_logFilePath)) return "Kein Dateiname angegeben";
            try
            {
                using var stream = OpenLogFile(FileOf(bookmark.Added), FileMode.Open, waits: true);
                var changed = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
                AppendText(stream, new StringBuilder(bookmark.ToLine(isDeleted)).Append("\r\n"));
                File.SetLastWriteTimeUtc(stream.SafeFileHandle, changed); // tells the day of the entries, see DayOf
                return "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return FileErrorText.Describe(ex);
            }
        }
    }

    /// <summary>All parts of the log that exist, oldest first.</summary>
    public IReadOnlyList<string> GetFiles()
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(_logFilePath)) return [];
            var files = OlderFiles().Select(f => f.Path).ToList();
            if (File.Exists(_logFilePath)) files.Add(Path.GetFullPath(_logFilePath));
            return files;
        }
    }

    /// <summary>File with the entries of this time, or null if it doesn't exist any more.</summary>
    public string? FindFile(DateTime added)
    {
        lock (_lock)
        {
            try { return FileOf(added) is var path && File.Exists(path) && FirstTime(path) <= added ? path : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>The newest part of the log that begins before this time.</summary>
    private string FileOf(DateTime added)
    {
        return GetFiles().LastOrDefault(path => FirstTime(path) <= added) ?? _logFilePath;
    }

    private static DateTime? FirstTime(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var encoding = DetectEncoding(stream);
        stream.Position = 0;
        using var reader = new StreamReader(stream, encoding);
        for (int i = 0; i < 100 && reader.ReadLine() is { } line; i++) // the header and lines damaged by hand
            if (LogLine.ReadDateTime(line) is { } time) return time;
        return null;
    }

    // ── Rotation ──────────────────────────────────────────────────────────────

    // Day of the entries in a file that could not be renamed yet, because another program has it open
    private DateTime? _pendingDay;

    /// <summary>
    /// Starts a new file if the current one is from another day. Called from time to time, so that
    /// the file of the last day gets its final name even if no new entries arrive.
    /// Returns true if a new day has started.
    /// </summary>
    public bool StartNewDay()
    {
        lock (_lock)
        {
            var file = new FileInfo(_logFilePath);
            return file.Exists && file.Length > 0 && DayOf(file) != DateTime.Today && Rotate(file);
        }
    }

    private void RotateIfNeeded()
    {
        var file = new FileInfo(_logFilePath);
        if (!file.Exists || file.Length == 0) _pendingDay = null;
        else if (file.Length >= MaxFileSizeBytes || DayOf(file) != DateTime.Today) Rotate(file);
    }

    private DateTime DayOf(FileInfo file) => _pendingDay ?? file.LastWriteTime.Date;

    /// <summary>
    /// Renames the current file to "Log_2026-12-24.txt", with "_2", "_3" … for more files of that
    /// day. If that is not possible now, the file is continued and it is tried again later, because
    /// recording is more important than the name.
    /// </summary>
    private bool Rotate(FileInfo file)
    {
        var day = DayOf(file);
        int part = OlderFiles().Where(f => f.Day == day).Select(f => f.Part).DefaultIfEmpty(0).Max() + 1;
        string name = $"{Path.GetFileNameWithoutExtension(file.Name)}_{day:yyyy-MM-dd}";
        if (part > 1) name += $"_{part}";
        try
        {
            File.Move(file.FullName, Path.Combine(file.DirectoryName!, name + file.Extension));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _pendingDay = day;
            return false;
        }
        _pendingDay = null;
        DeleteOldFiles();
        return true;
    }

    /// <summary>
    /// Deletes the oldest files when the log needs more space than MaxFileCount full files, plus
    /// half a file so that the last days are kept even if that is 1. The number of files doesn't
    /// matter, so small daily files are kept for a long time.
    /// </summary>
    private void DeleteOldFiles()
    {
        long total = 0;
        foreach (var (path, _, _) in OlderFiles().AsEnumerable().Reverse())
        {
            total += new FileInfo(path).Length;
            // One full file less, because the current file needs space too
            if (total <= MaxFileSizeBytes * (_maxFileCount - 1) + MaxFileSizeBytes / 2) continue;
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next time */ }
        }
    }

    /// <summary>
    /// The older parts of the log, oldest first. Up to version 2.0.0 they were named Log_2.txt,
    /// Log_3.txt …, with the highest number for the oldest.
    /// </summary>
    private List<(string Path, DateTime Day, int Part)> OlderFiles()
    {
        string current = Path.GetFullPath(_logFilePath);
        string dir     = Path.GetDirectoryName(current)!;
        string prefix  = Path.GetFileNameWithoutExtension(current) + "_";
        string ext     = Path.GetExtension(current);
        var files = new List<(string Path, DateTime Day, int Part)>();
        if (!Directory.Exists(dir)) return files;

        foreach (string path in Directory.EnumerateFiles(dir))
        {
            string name = Path.GetFileName(path);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                || name.Length <= prefix.Length + ext.Length) continue;

            string[] parts = name[prefix.Length..^ext.Length].Split('_');
            int number = 1;
            if (parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out number)) continue;
            if (parts.Length <= 2 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                                            DateTimeStyles.None, out var day))
                files.Add((path, day, number));
            else if (parts.Length == 1 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out number)
                     && number >= 2 && number <= _maxFileCount)
                files.Add((path, DateTime.MinValue, -number));
        }
        return files.OrderBy(f => f.Day).ThenBy(f => f.Part).ToList();
    }

    // ── USB copy ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Copies the log file and its older parts to a USB drive and returns the
    /// target folder. Files that are already there unchanged are skipped. Can take a while and
    /// throws if the drive is full, write-protected or gone.
    /// </summary>
    public string CopyToUsb(char driveLetter) => CopyTo($@"{driveLetter}:\");

    internal string CopyTo(string targetRoot)
    {
        string source = Path.GetFullPath(_logFilePath);
        string dir    = Path.GetDirectoryName(source)!;
        string target = Path.Combine(targetRoot, Path.GetFileName(dir));
        Directory.CreateDirectory(target);

        CopyIfChanged(source, Path.Combine(target, Path.GetFileName(source)));
        foreach (var (path, _, _) in OlderFiles())
            CopyIfChanged(path, Path.Combine(target, Path.GetFileName(path)));
        return target;
    }

    private static void CopyIfChanged(string source, string target)
    {
        var from = new FileInfo(source);
        var to   = new FileInfo(target);
        if (!from.Exists) return;
        // FAT drives store times in steps of 2 seconds
        if (to.Exists && to.Length == from.Length
            && (to.LastWriteTimeUtc - from.LastWriteTimeUtc).Duration() <= TimeSpan.FromSeconds(2)) return;

        // Unlike CopyTo, this lets new entries be written to the log file during the copy
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var output = new FileStream(target, FileMode.Create, FileAccess.Write))
            input.CopyTo(output);
        File.SetLastWriteTimeUtc(target, from.LastWriteTimeUtc);
    }

    // ── Default path ─────────────────────────────────────────────────────────

    public static string DefaultLogFilePath() =>
        DefaultLogFilePath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    /// <summary>
    /// Up to 2.1.0 the program was called KuglerLog. A log in its folder is continued there, so that
    /// the files of all days stay together, unless there is already a folder with the new name.
    /// </summary>
    internal static string DefaultLogFilePath(string documents)
    {
        string path = Path.Combine(documents, "PLCScribe", "Log.txt");
        string old  = Path.Combine(documents, "KuglerLog", "Log.txt");
        return !Directory.Exists(Path.GetDirectoryName(path)) && File.Exists(old) ? old : path;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FormatLine(LogEntry entry)
    {
        var line = new StringBuilder();
        line.Append(entry.AddedFull).Append(';').Append(entry.DeviceTimeFull);
        line.Append(';').Append(EscapeCsvField(entry.Text.ReplaceLineEndings(" ")));

        string data = entry.Data.ReplaceLineEndings("\n").TrimEnd('\n');
        if (data != "")
            foreach (string part in data.Split('\n')) line.Append(';').Append(EscapeCsvField(part));
        line.Append("\r\n");

        if (entry.EntryType != EntryType.Controller)
            line.Append(DetailPrefix).Append("Art: ").Append(entry.EntryTypeLabel).Append("\r\n");
        if (entry.Samples is not null) TraceFormat.AppendLog(line, entry.Samples, DetailPrefix);
        if (!entry.DataBytes.IsEmpty)
        {
            var bytes = entry.DataBytes.Span;
            int length = Math.Max(1, bytes.LastIndexOfAnyExcept((byte)0) + 1);
            line.Append(DetailPrefix).Append("Rohdaten Typ ").Append(entry.DataType).Append(": ")
                .Append(Convert.ToHexString(bytes[..length])).Append("\r\n");
        }
        return line.ToString();
    }

    private static string EscapeCsvField(string s)
    {
        if (s.Contains(';') || s.Contains('"'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }
}
