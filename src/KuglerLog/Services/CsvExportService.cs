using System.IO;
using System.Text;
using KuglerLog.Helpers;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// CSV log export with rolling file support.
/// Format as in the Delphi version, one line per entry, always with date and milliseconds:
///   added;deviceTime;text[;data line 1;data line 2;...]
/// Rolling: rotate when file exceeds MaxFileSizeBytes. Keep MaxFileCount files.
/// </summary>
public sealed class CsvExportService
{
    public const long MaxFileSizeBytes = 500L * 1024 * 1024; // 500 MB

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
        long oldLength = stream.Seek(0, SeekOrigin.End);

        var text = new StringBuilder();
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

        // Every line starts with a digit or ';', so in UTF-16 the second byte is zero
        bool isUtf16 = start[1] == 0 || (start[0] == 0xFF && start[1] == 0xFE);
        return isUtf16 ? new UnicodeEncoding(bigEndian: false, byteOrderMark: false) : Encoding.UTF8;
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
        return line.Append("\r\n").ToString();
    }

    private static string EscapeCsvField(string s)
    {
        if (s.Contains(';') || s.Contains('"'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }
}
