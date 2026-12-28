using PLCScribe.Services;

namespace PLCScribe.Models;

/// <summary>
/// A marked entry or a marked moment between two entries, with an optional comment. In the log it is a line:
/// "# Lesezeichen: added;deviceTime;comment". The times are written as in the lines of the entries.
/// </summary>
/// <param name="Added">Time of the PC, the first column of the log.</param>
/// <param name="Device">Time of the controller; DateTime.MinValue for a message of PLCScribe, which has none.</param>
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

    public static Bookmark For(LogEntry entry, string file = "") => new(entry.Added, entry.DeviceTime, "", file);

    /// <summary>The same for all bookmarks at one place, whatever their comment is.</summary>
    public Bookmark Place() => this with { Comment = "" };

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

/// <summary>Bookmarks at one moment, to look up many entries quickly, also in the background.</summary>
public sealed class BookmarkSet(IEnumerable<Bookmark> bookmarks)
{
    private readonly ILookup<long, Bookmark> _byTime = bookmarks.ToLookup(b => b.Added.Ticks);

    /// <summary>False if no entry that arrived at this time has a bookmark.</summary>
    public bool Contains(DateTime added) => _byTime.Contains(Milliseconds(added));

    /// <param name="file">Path of the file with the entry. Empty if it doesn't matter, as in a bookmark of the running list.</param>
    public Bookmark? Find(DateTime added, DateTime device, string file = "")
    {
        foreach (var bookmark in _byTime[Milliseconds(added)])
            if (bookmark.Device.Ticks == Milliseconds(device) && (file == "" || bookmark.File == "" || bookmark.File == file)) return bookmark;
        return null;
    }

    public Bookmark? Find(LogEntry entry, string file = "") => Find(entry.Added, entry.DeviceTime, file);

    private static long Milliseconds(DateTime time) => time.Ticks - time.Ticks % TimeSpan.TicksPerMillisecond;
}

/// <summary>Bookmarks of the running list or of opened logs. Each change is saved at once.</summary>
/// <param name="save">Saves a bookmark, or that it was deleted. Returns the reason if that failed, otherwise an empty text.</param>
public sealed class BookmarkList(Func<Bookmark, bool, string> save, IEnumerable<Bookmark>? saved = null)
{
    private readonly List<Bookmark> _all = [.. saved ?? []];

    public IReadOnlyList<Bookmark> All => _all;

    public event EventHandler? Changed;

    /// <summary>Counts the changes, to notice one while the bookmarks are read in the background.</summary>
    public int Version { get; private set; }

    public bool IsSet(Bookmark bookmark) => _all.Exists(bookmark.IsSamePlace);

    /// <summary>Takes over what the log files contain, without saving it again.</summary>
    public void Load(IEnumerable<Bookmark> saved)
    {
        _all.Clear();
        _all.AddRange(saved);
        Report();
    }

    /// <summary>Adds a bookmark or changes the comment of the one at this place. Returns the reason if that failed.</summary>
    public string Set(Bookmark bookmark) => Change(bookmark, isDeleted: false);

    public string Remove(Bookmark bookmark) => Change(bookmark, isDeleted: true);

    private string Change(Bookmark bookmark, bool isDeleted)
    {
        string error = save(bookmark, isDeleted);
        if (error != "") return error;
        Apply(bookmark, isDeleted);
        Saved?.Invoke(this, bookmark, isDeleted);
        return "";
    }

    /// <summary>A list has saved a change. The same log can be open in another window, which then follows.</summary>
    public static event Action<BookmarkList, Bookmark, bool>? Saved;

    /// <summary>Takes over a change that another list has saved.</summary>
    public void Apply(Bookmark bookmark, bool isDeleted)
    {
        _all.RemoveAll(b => b.IsSamePlace(bookmark));
        if (!isDeleted) _all.Add(bookmark);
        Report();
    }

    private void Report()
    {
        Version++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
