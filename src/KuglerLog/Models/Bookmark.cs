using KuglerLog.Services;

namespace KuglerLog.Models;

/// <summary>
/// A marked entry or a marked moment between two entries, with an optional comment. In the log it is a line:
/// "# Lesezeichen: added;deviceTime;comment". The times are written as in the lines of the entries.
/// </summary>
/// <param name="Added">Time of the PC, the first column of the log.</param>
/// <param name="Device">Time of the controller; DateTime.MinValue for a message of KuglerLog, which has none.</param>
/// <param name="File">Path of the opened log that it belongs to; empty in the running list.</param>
public sealed record Bookmark(DateTime Added, DateTime Device, string Comment = "", string File = "")
{
    private const string Set = "# Lesezeichen: ", Deleted = "# Lesezeichen gelöscht: ";

    /// <summary>Start of every line about a bookmark.</summary>
    public const string LineStart = "# Lesezeichen";

    // The log has no parts of milliseconds, so a bookmark would not find its entry again
    public DateTime Added { get; } = ToMilliseconds(Added);
    public DateTime Device { get; } = ToMilliseconds(Device);
    public string Comment { get; init => field = ToOneLine(value); } = ToOneLine(Comment);

    private static string ToOneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private static DateTime ToMilliseconds(DateTime time) => new(time.Ticks - time.Ticks % TimeSpan.TicksPerMillisecond);

    public bool IsSamePlace(Bookmark other) => Added == other.Added && Device == other.Device && File == other.File;

    /// <summary>True if this entry is marked.</summary>
    public bool IsFor(LogEntry entry) => Added == ToMilliseconds(entry.Added) && Device == ToMilliseconds(entry.DeviceTime);

    public string ToLine(bool isDeleted) =>
        $"{(isDeleted ? Deleted : Set)}{LogEntry.FormatAdded(Added, true)};{LogEntry.FormatDeviceTime(Device, true)};{(isDeleted ? "" : Comment)}";

    /// <summary>Reads a line of the log, or returns null if it is none about a bookmark.</summary>
    public static Bookmark? Read(string line, string file, out bool isDeleted)
    {
        isDeleted = line.StartsWith(Deleted);
        if (!isDeleted && !line.StartsWith(Set)) return null;
        string[] fields = line[(isDeleted ? Deleted : Set).Length..].Split(';', 3);
        if (LogLine.ReadDateTime(fields[0]) is not { } added) return null;
        var device = fields.Length > 1 ? LogLine.ReadDateTime(fields[1]) : null;
        return new Bookmark(added, device ?? DateTime.MinValue, fields.Length > 2 ? fields[2] : "", file);
    }
}

/// <summary>Bookmarks of the running list or of opened logs. Each change is saved at once.</summary>
/// <param name="save">Saves a bookmark, or that it was deleted. Returns the reason if that failed, otherwise an empty text.</param>
public sealed class BookmarkList(Func<Bookmark, bool, string> save, IEnumerable<Bookmark>? saved = null)
{
    private readonly List<Bookmark> _all = [.. saved ?? []];

    public IReadOnlyList<Bookmark> All => _all;

    public event EventHandler? Changed;

    /// <summary>Adds a bookmark or changes the comment of the one at this place. Returns the reason if that failed.</summary>
    public string Set(Bookmark bookmark) => Change(bookmark, isDeleted: false);

    public string Remove(Bookmark bookmark) => Change(bookmark, isDeleted: true);

    private string Change(Bookmark bookmark, bool isDeleted)
    {
        string error = save(bookmark, isDeleted);
        if (error != "") return error;
        _all.RemoveAll(b => b.IsSamePlace(bookmark));
        if (!isDeleted) _all.Add(bookmark);
        Changed?.Invoke(this, EventArgs.Empty);
        return "";
    }
}
