namespace KuglerLog.Models;

/// <summary>
/// Represents a single log entry received from the PLC device.
/// All display strings are pre-formatted at construction time for list performance.
/// Immutable record - use factory method to create instances.
/// </summary>
public sealed class LogEntry
{
    public DateTime Added { get; init; }
    public DateTime DeviceTime { get; init; }
    public string Text { get; init; } = "";
    public string Data { get; init; } = "";
    public int TelegramType { get; init; }
    public EntryType EntryType { get; init; }

    // Pre-formatted display strings (set at construction, never recomputed per render)
    public string AddedFormatted { get; init; } = "";
    public string DeviceTimeFormatted { get; init; } = "";
    public string EntryTypeLabel { get; init; } = "";

    public static LogEntry Create(
        DateTime added,
        DateTime deviceTime,
        string text,
        string data,
        int telegramType,
        EntryType entryType,
        bool showDate)
    {
        return new LogEntry
        {
            Added              = added,
            DeviceTime         = deviceTime,
            Text               = text,
            Data               = data,
            TelegramType       = telegramType,
            EntryType          = entryType,
            AddedFormatted     = FormatAdded(added, showDate),
            DeviceTimeFormatted = FormatDeviceTime(deviceTime, showDate),
            EntryTypeLabel     = BuildTypeLabel(entryType)
        };
    }

    public static string FormatAdded(DateTime dt, bool showDate) =>
        showDate ? dt.ToString("dd.MM.yyyy HH:mm:ss") : dt.ToString("HH:mm:ss");

    // DateTime.MinValue = no device time (entry was not created from a parsed telegram)
    public static string FormatDeviceTime(DateTime dt, bool showDate) =>
        dt == DateTime.MinValue ? "" :
        showDate ? dt.ToString("dd.MM.yyyy HH:mm:ss.fff") : dt.ToString("HH:mm:ss.fff");

    private static string BuildTypeLabel(EntryType type)
    {
        if (type == EntryType.None) return "";
        var parts = new List<string>(4);
        if (type.HasFlag(EntryType.Controller)) parts.Add("Steuerung");
        if (type.HasFlag(EntryType.Binary))     parts.Add("Binär");
        if (type.HasFlag(EntryType.App))        parts.Add("Programm");
        if (type.HasFlag(EntryType.Error))      parts.Add("Fehler");
        return string.Join(", ", parts);
    }
}
