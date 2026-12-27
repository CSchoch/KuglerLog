using System.Globalization;
using PLCScribe.Models;

namespace PLCScribe.Services;

/// <summary>
/// Reads the lines that <see cref="CsvExportService"/>, version 2.0.0 and the Delphi version have written.
/// </summary>
public static class LogLine
{
    public const int DateTimeLength = 23; // 24.12.2026 10:20:31:456
    private const int TimeLength    = 12; //            10:20:31:456

    /// <summary>
    /// Reads "24.12.2026 10:20:31:456" from the raw bytes of a file. The step is 1 for UTF-8 and
    /// 2 for UTF-16. Returns null if there is no such time.
    /// </summary>
    public static DateTime? ReadDateTime(ReadOnlySpan<byte> line, int step)
    {
        if (line.Length < DateTimeLength * step) return null;
        Span<char> text = stackalloc char[DateTimeLength];
        for (int i = 0; i < DateTimeLength; i++)
        {
            if (step == 2 && line[i * 2 + 1] != 0) return null;
            text[i] = (char)line[i * step];
        }
        return ReadDateTime(text);
    }

    public static DateTime? ReadDateTime(ReadOnlySpan<char> s)
    {
        if (s.Length < DateTimeLength || s[2] != '.' || s[5] != '.' || s[10] != ' ') return null;
        if (!Number(s, 0, 2, out int day) || !Number(s, 3, 2, out int month) || !Number(s, 6, 4, out int year)) return null;
        if (ReadTime(s[11..]) is not { } time || year < 1 || month is < 1 or > 12) return null;
        return day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) + time : null;
    }

    public static TimeSpan? ReadTime(ReadOnlySpan<char> s)
    {
        if (s.Length < TimeLength || s[2] != ':' || s[5] != ':' || s[8] != ':') return null;
        return Number(s, 0, 2, out int hour) && Number(s, 3, 2, out int minute) && Number(s, 6, 2, out int second)
               && Number(s, 9, 3, out int ms) && hour < 24 && minute < 60 && second < 60
            ? new TimeSpan(0, hour, minute, second, ms) : null;
    }

    private static bool Number(ReadOnlySpan<char> s, int start, int count, out int value)
    {
        value = 0;
        foreach (char c in s.Slice(start, count))
        {
            if (!char.IsAsciiDigit(c)) return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    /// <summary>
    /// Time of the controller. A telegram without a date gets the date of its arrival, or the day
    /// before or after if it was sent around midnight.
    /// </summary>
    public static DateTime ReadDeviceTime(ReadOnlySpan<char> field, DateTime added, out bool hasDate)
    {
        hasDate = true;
        if (ReadDateTime(field) is { } full) return full;
        hasDate = false;
        if (ReadTime(field) is not { } time) return DateTime.MinValue;
        var device = added.Date + time;
        if (device - added > TimeSpan.FromHours(12) && added.Year > 1) return device.AddDays(-1);
        if (added - device > TimeSpan.FromHours(12)) return device.AddDays(1);
        return device;
    }

    /// <summary>Splits a decoded data line such as "r_NettoWeight: 12.5" into the name and a number.</summary>
    public static bool ReadValue(ReadOnlySpan<char> field, out ReadOnlySpan<char> name, out double value, out bool isBit)
    {
        value = 0;
        isBit = false;
        if (!DataFields.Read(field, out name, out var text)) return false;
        if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) { value = 1; return isBit = true; }
        if (text.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return isBit = true;
        return ReadNumber(text, out value);
    }

    /// <summary>Reads a number with a decimal point or a decimal comma.</summary>
    public static bool ReadNumber(ReadOnlySpan<char> text, out double value)
    {
        // C# scripts write numbers in the language of Windows, so with a comma in German
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.TryParse(text, NumberStyles.Float, GermanNumbers, out value)) return false;
        return double.IsFinite(value);
    }

    private static readonly CultureInfo GermanNumbers = CultureInfo.GetCultureInfo("de-DE");
}

/// <summary>Goes through the fields of a line that are separated by semicolons.</summary>
public ref struct LogFields(ReadOnlySpan<char> line)
{
    private ReadOnlySpan<char> _rest = line;
    private bool _done;

    public bool Next(out ReadOnlySpan<char> field)
    {
        field = default;
        if (_done) return false;

        if (_rest.StartsWith("\"") && EndOfQuotes(_rest) is var end and > 0)
        {
            field = _rest[1..end];
            if (field.Contains('"')) field = field.ToString().Replace("\"\"", "\"");
            Advance(end + 1);
            return true;
        }
        int separator = _rest.IndexOf(';');
        if (separator < 0) separator = _rest.Length;
        field = _rest[..separator];
        Advance(separator);
        return true;
    }

    private void Advance(int separator)
    {
        _done = separator >= _rest.Length;
        _rest = _done ? default : _rest[(separator + 1)..];
    }

    /// <summary>
    /// Position of the closing quotation mark. The Delphi version didn't use them, so a text that
    /// only starts with one is an ordinary text; then the result is -1.
    /// </summary>
    private static int EndOfQuotes(ReadOnlySpan<char> s)
    {
        for (int i = 1; i < s.Length; i++)
        {
            if (s[i] != '"') continue;
            if (i + 1 < s.Length && s[i + 1] == '"') i++;
            else return i + 1 == s.Length || s[i + 1] == ';' ? i : -1;
        }
        return -1;
    }
}
