using System.Globalization;

namespace PLCScribe.Models;

/// <summary>
/// Represents a single log entry received from the PLC device.
/// All display strings are pre-formatted at construction time for list performance.
/// Immutable record - use factory method to create instances.
/// </summary>
public sealed class LogEntry
{
    public DateTime Added { get; init; }
    public DateTime DeviceTime { get; init; }

    /// <summary>Text column. For raw telegrams the hex text is built on demand to save memory.</summary>
    public string Text { get => RawBytes is null ? _text : ToHex(RawBytes); init => _text = value; }
    private readonly string _text = "";

    /// <summary>Bytes of a telegram as received; set only for entries of type "Binär".</summary>
    public byte[]? RawBytes { get; private init; }

    public string Data { get; init; } = "";

    /// <summary>
    /// Undecoded bytes of a data message and their type number, saved so that the log file can be
    /// decoded again later. Empty for messages without data.
    /// </summary>
    public ReadOnlyMemory<byte> DataBytes { get; private init; }
    public int DataType { get; private init; }

    /// <summary>Samples of a trace; null for all other entries.</summary>
    public TraceSamples? Samples { get; private init; }

    public int TelegramType { get; init; }
    public EntryType EntryType { get; init; }

    public bool IsError => EntryType.HasFlag(EntryType.Error);
    public bool HasData => Data != "";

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
        bool showDate,
        int dataType = 0,
        ReadOnlyMemory<byte> dataBytes = default)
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
            DeviceTimeFormatted = FormatDeviceTime(deviceTime, showDate && HasDeviceDate(telegramType)),
            EntryTypeLabel     = TypeLabel(entryType),
            DataType           = dataType,
            DataBytes          = dataBytes
        };
    }

    /// <summary>Entry that shows a complete telegram as hex bytes. It is not written to the log file.</summary>
    public static LogEntry CreateRaw(DateTime added, byte[] telegram, bool showDate) => new()
    {
        Added          = added,
        RawBytes       = telegram,
        EntryType      = EntryType.Controller | EntryType.Binary,
        AddedFormatted = FormatAdded(added, showDate),
        EntryTypeLabel = TypeLabel(EntryType.Controller | EntryType.Binary)
    };

    /// <summary>Entry for a group of samples. It is written to the log file, but not shown in the list.</summary>
    public static LogEntry CreateSamples(DateTime added, string text, TraceSamples samples, bool showDate) => new()
    {
        Added               = added,
        DeviceTime          = samples.First,
        Text                = text,
        Samples             = samples with { Arrived = added },
        TelegramType        = 3,
        EntryType           = EntryType.Controller | EntryType.Binary,
        AddedFormatted      = FormatAdded(added, showDate),
        DeviceTimeFormatted = FormatDeviceTime(samples.First, showDate),
        EntryTypeLabel      = TypeLabel(EntryType.Controller | EntryType.Binary)
    };

    /// <summary>The same entry with its times formatted with or without date.</summary>
    public LogEntry WithDate(bool showDate) => RawBytes is null
        ? Create(Added, DeviceTime, Text, Data, TelegramType, EntryType, showDate, DataType, DataBytes)
        : CreateRaw(Added, RawBytes, showDate);

    public static string ToHex(ReadOnlySpan<byte> bytes)
    {
        var sb = new System.Text.StringBuilder(bytes.Length * 4);
        foreach (byte b in bytes) sb.Append('[').Append(b.ToString("X2")).Append(']');
        return sb.ToString();
    }

    /// <summary>Time of arrival with date, whatever the "Datum" option says.</summary>
    public string AddedFull => FormatAdded(Added, showDate: true);

    /// <summary>Device time, with a date if the telegram has one, whatever the "Datum" option says.</summary>
    public string DeviceTimeFull => FormatDeviceTime(DeviceTime, HasDeviceDate(TelegramType));

    public static string FormatAdded(DateTime dt, bool showDate) =>
        Format(dt, showDate);

    /// <summary>Telegram types 01 and 04 contain only a time of day, no date.</summary>
    public static bool HasDeviceDate(int telegramType) => telegramType is 2 or 3;

    // DateTime.MinValue = no device time (entry was not created from a parsed telegram)
    public static string FormatDeviceTime(DateTime dt, bool showDate) =>
        dt == DateTime.MinValue ? "" : Format(dt, showDate);

    // Milliseconds after a colon as in the Delphi version, in the list and in the log file
    private static string Format(DateTime dt, bool showDate) =>
        dt.ToString(showDate ? DateTimeFormat : TimeFormat, CultureInfo.InvariantCulture);

    private const string DateTimeFormat = "dd.MM.yyyy HH:mm:ss:fff", TimeFormat = "HH:mm:ss:fff";
    public const int MaxTimeLength = 23;

    /// <summary>Writes a time as the list shows it and returns its length, without creating a string.</summary>
    public static int WriteTime(Span<char> target, DateTime dt, bool showDate)
    {
        dt.TryFormat(target, out int length, showDate ? DateTimeFormat : TimeFormat, CultureInfo.InvariantCulture);
        return length;
    }

    private static readonly string[] TypeLabels = Enumerable.Range(0, 16).Select(i => BuildTypeLabel((EntryType)i)).ToArray();

    /// <summary>Text of the "Typ" column.</summary>
    public static string TypeLabel(EntryType type) => TypeLabels[(int)type & 0xF];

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
