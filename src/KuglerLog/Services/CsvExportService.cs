using System.Globalization;
using System.IO;
using System.Text;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// CSV log export with rolling file support.
/// Format as in the Delphi version, one line per entry, always with date and milliseconds:
///   added;deviceTime;text[;data line 1;data line 2;...]
/// Rolling: rotate when file exceeds MaxFileSizeBytes. Keep MaxFileCount files.
/// </summary>
public sealed class CsvExportService : IDisposable
{
    public const long MaxFileSizeBytes = 500L * 1024 * 1024; // 500 MB

    private string _logFilePath = "";
    private int _maxFileCount = 4;
    private StreamWriter? _writer;
    private readonly object _lock = new();

    public string LogFilePath
    {
        get => _logFilePath;
        set
        {
            lock (_lock)
            {
                if (_logFilePath == value) return;
                _logFilePath = value;
                // Opened by the next Write, so setting a path never creates a file or throws
                CloseWriter();
            }
        }
    }

    public int MaxFileCount
    {
        get => _maxFileCount;
        set => _maxFileCount = Math.Max(1, value);
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>Appends one entry. Returns false if it could not be written.</summary>
    public bool Write(LogEntry entry)
    {
        if (string.IsNullOrEmpty(_logFilePath)) return false;

        lock (_lock)
        {
            try
            {
                EnsureWriter();
                RotateIfNeeded();

                _writer!.Write(FormatLine(entry));
                _writer.Flush();
                return true;
            }
            catch (Exception ex)
            {
                // Reset writer on failure so next call retries
                CloseWriter();
                System.Diagnostics.Debug.WriteLine($"CSV write error: {ex.Message}");
                return false;
            }
        }
    }

    // ── Rotation ──────────────────────────────────────────────────────────────

    private void RotateIfNeeded()
    {
        if (string.IsNullOrEmpty(_logFilePath)) return;

        var fi = new FileInfo(_logFilePath);
        if (!fi.Exists || fi.Length < MaxFileSizeBytes) return;

        _writer?.Dispose(); _writer = null;

        if (_maxFileCount == 1)
        {
            // Only one file is kept, so it starts again from empty
            File.Delete(_logFilePath);
            ReopenWriter();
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

        ReopenWriter();
    }

    // ── Writer lifecycle ──────────────────────────────────────────────────────

    private void EnsureWriter()
    {
        if (_writer is not null) return;
        ReopenWriter();
    }

    private void CloseWriter()
    {
        // Dispose flushes again, which throws if the disk is full or the drive is gone
        try { _writer?.Dispose(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"CSV close error: {ex.Message}"); }
        _writer = null;
    }

    private void ReopenWriter()
    {
        _writer?.Dispose(); _writer = null;
        if (string.IsNullOrEmpty(_logFilePath)) return;

        string? dir = Path.GetDirectoryName(_logFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _writer = new StreamWriter(
            new FileStream(_logFilePath, FileMode.Append, FileAccess.Write, FileShare.Read),
            DetectEncoding(_logFilePath),
            bufferSize: 4096);
    }

    /// <summary>
    /// UTF-8 for new files. The Delphi version wrote UTF-16 without a byte order mark; such a
    /// file is continued in UTF-16, because mixed encodings would make it unreadable.
    /// </summary>
    private static Encoding DetectEncoding(string path)
    {
        if (!File.Exists(path)) return Encoding.UTF8;

        Span<byte> start = stackalloc byte[2];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.ReadAtLeast(start, 2, throwOnEndOfStream: false) < 2) return Encoding.UTF8;

        // Every line starts with a digit or ';', so in UTF-16 the second byte is zero
        bool isUtf16 = start[1] == 0 || (start[0] == 0xFF && start[1] == 0xFE);
        return isUtf16 ? new UnicodeEncoding(bigEndian: false, byteOrderMark: false) : Encoding.UTF8;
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
        from.CopyTo(target, overwrite: true);
    }

    // ── Default path ─────────────────────────────────────────────────────────

    public static string DefaultLogFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "KuglerLog", "Log.txt");

    // ── IDisposable ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        lock (_lock) CloseWriter();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FormatLine(LogEntry entry)
    {
        var c = CultureInfo.InvariantCulture;
        var line = new StringBuilder();
        line.Append(entry.Added.ToString("dd.MM.yyyy HH:mm:ss:fff", c)).Append(';');
        if (entry.DeviceTime != DateTime.MinValue)
            line.Append(entry.DeviceTime.ToString(
                LogEntry.HasDeviceDate(entry.TelegramType) ? "dd.MM.yyyy HH:mm:ss:fff" : "HH:mm:ss:fff", c));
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
