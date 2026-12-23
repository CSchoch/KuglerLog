using System.IO;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// CSV log export with rolling file support.
/// Format: addedTime;deviceTime;text;data\r\n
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

                _writer!.Write(entry.AddedFormatted);
                _writer.Write(';');
                _writer.Write(entry.DeviceTimeFormatted);
                _writer.Write(';');
                _writer.Write(EscapeCsvField(entry.Text));
                _writer.Write(';');
                _writer.Write(EscapeCsvField(entry.Data));
                _writer.WriteLine();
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

        // Shift: Log_3→Log_4, Log_2→Log_3, ..., Log.txt→Log_1.txt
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
            System.Text.Encoding.UTF8,
            bufferSize: 4096);
    }

    // ── USB copy ──────────────────────────────────────────────────────────────

    /// <summary>Copies all log files (Log.txt, Log_1.txt … Log_N.txt) to the USB drive.</summary>
    public void CopyToUsb(char driveLetter)
    {
        if (string.IsNullOrEmpty(_logFilePath)) return;

        string dir  = Path.GetDirectoryName(_logFilePath)!;
        string name = Path.GetFileNameWithoutExtension(_logFilePath);
        string ext  = Path.GetExtension(_logFilePath);

        string usbDir = Path.Combine($"{driveLetter}:", Path.GetFileName(dir));
        Directory.CreateDirectory(usbDir);

        CopyIfExists(_logFilePath, Path.Combine(usbDir, Path.GetFileName(_logFilePath)));
        for (int i = 1; i <= _maxFileCount; i++)
        {
            string src = Path.Combine(dir, $"{name}_{i}{ext}");
            string dst = Path.Combine(usbDir, $"{name}_{i}{ext}");
            CopyIfExists(src, dst);
        }
    }

    private static void CopyIfExists(string src, string dst)
    {
        if (File.Exists(src))
            File.Copy(src, dst, overwrite: true);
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

    private static string EscapeCsvField(string s)
    {
        if (s.Contains(';') || s.Contains('"') || s.Contains('\n'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }
}
