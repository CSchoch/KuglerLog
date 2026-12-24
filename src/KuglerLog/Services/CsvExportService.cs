using System.IO;
using System.Text;
using KuglerLog.Helpers;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// CSV log export with rolling file support.
/// One line per entry as in the Delphi version, always with date and milliseconds:
///   added;deviceTime;text[;data line 1;data line 2;...]
/// Lines starting with '#' (after spaces) hold what does not fit in there. They belong to the entry above:
///   # Art: Programm, Fehler        entry type, only if it is not just "Steuerung"
///   # Rohdaten Typ 7: 0000484103   type and bytes of a data message, without the zeros at the end
/// Entry lines always start with a digit, so the two can't be confused.
/// Rolling: rotate when file exceeds MaxFileSizeBytes. Keep MaxFileCount files.
/// </summary>
public sealed class CsvExportService
{
    public const long MaxFileSizeBytes = 500L * 1024 * 1024; // 500 MB

    private const string Header = "# KuglerLog-Protokoll, Format 2\r\n# Hinzugefügt;Zeit;Text;Daten\r\n";
    private const string DetailPrefix = "    # ";

    private string _logFilePath = "";
    private int _maxFileCount = 4;
    private readonly object _lock = new();

    public string LogFilePath
    {
        get => _logFilePath;
        set { lock (_lock) _logFilePath = value; }
    }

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
    /// KuglerLog can use it too. Returns false if the entries could not be written.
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

        using var stream = OpenLogFile();
        var encoding = DetectEncoding(stream);
        long oldLength = stream.Length;

        var text = new StringBuilder();
        if (oldLength == 0) text.Append(Header);
        else if (!EndsWithNewLine(stream, encoding)) text.Append("\r\n"); // cut off by a power failure
        stream.Seek(0, SeekOrigin.End);
        foreach (var entry in entries) text.Append(FormatLine(entry));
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

    /// <summary>Opens the file, waiting briefly if another KuglerLog is writing to it right now.</summary>
    private FileStream OpenLogFile()
    {
        long giveUpAt = Environment.TickCount64 + 500;
        while (true)
        {
            try
            {
                return new FileStream(_logFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
                                      bufferSize: 0);
            }
            // No waiting after an earlier failure, so a file that stays locked does not slow down the program
            catch (IOException ex) when (FileErrorText.IsInUse(ex) && LastError == ""
                                       && Environment.TickCount64 < giveUpAt)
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

    // ── Rotation ──────────────────────────────────────────────────────────────

    private void RotateIfNeeded()
    {
        var fi = new FileInfo(_logFilePath);
        if (!fi.Exists || fi.Length < MaxFileSizeBytes) return;

        if (_maxFileCount == 1)
        {
            // Only one file is kept, so it starts again from empty
            File.Delete(_logFilePath);
            return;
        }

        // Shift: Log_3→Log_4, Log_2→Log_3, Log.txt→Log_2.txt
        string dir  = Path.GetDirectoryName(_logFilePath)!;
        string name = Path.GetFileNameWithoutExtension(_logFilePath);
        string ext  = Path.GetExtension(_logFilePath);

        // Delete oldest
        string oldest = Path.Combine(dir, $"{name}_{_maxFileCount}{ext}");
        if (File.Exists(oldest)) File.Delete(oldest);

        // Shift remaining
        for (int i = _maxFileCount - 1; i >= 1; i--)
        {
            string src = i == 1
                ? _logFilePath
                : Path.Combine(dir, $"{name}_{i}{ext}");
            string dst = Path.Combine(dir, $"{name}_{i + 1}{ext}");
            if (File.Exists(src)) File.Move(src, dst);
        }
    }

    // ── USB copy ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Copies the log file and its older parts (Log_2.txt …) to a USB drive and returns the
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

        string name = Path.GetFileNameWithoutExtension(source);
        string ext  = Path.GetExtension(source);
        CopyIfChanged(source, Path.Combine(target, name + ext));
        for (int i = 2; i <= _maxFileCount; i++)
            CopyIfChanged(Path.Combine(dir, $"{name}_{i}{ext}"), Path.Combine(target, $"{name}_{i}{ext}"));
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
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "KuglerLog", "Log.txt");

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
