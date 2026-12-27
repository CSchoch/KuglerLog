using System.Globalization;
using System.Text.RegularExpressions;
using PLCScribe.Services;

namespace PLCScribe.Models;

public enum ColumnKind { Added, Time, Text, Data, Type, File, Field }

/// <summary>Parts of an entry that a filter looks at. Saved logs fill it without creating an entry.</summary>
public readonly ref struct FilterRow
{
    public DateTime Added { get; init; }
    public DateTime DeviceTime { get; init; }

    /// <summary>False if the telegram has only a time of day.</summary>
    public bool HasDeviceDate { get; init; }
    public ReadOnlySpan<char> Text { get; init; }

    /// <summary>Decoded data, one line for each field.</summary>
    public ReadOnlySpan<char> Data { get; init; }
    public EntryType Type { get; init; }

    /// <summary>Name of the opened file, empty in the running list.</summary>
    public string File { get; init; }

    public static FilterRow Of(LogEntry e, string file) => new()
    {
        Added = e.Added, DeviceTime = e.DeviceTime, HasDeviceDate = LogEntry.HasDeviceDate(e.TelegramType),
        Text  = e.Text, Data = e.Data, Type = e.EntryType, File = file
    };
}

/// <summary>What the user has typed in the filter box of a column.</summary>
public abstract partial class ColumnFilter(ColumnKind kind)
{
    public const string TimeError   = "Zeit nicht erkannt. Beispiel: 10:20-10:25";
    public const string NumberError = "Zahl nicht erkannt. Beispiel: >100 oder 10-20";

    public ColumnKind Kind => kind;
    public abstract bool Matches(in FilterRow row);

    /// <summary>Reads the text of a filter box. Returns null if it is empty or has an error.</summary>
    /// <param name="column">Name of the column, which is the name of the field for decoded fields.</param>
    /// <param name="error">What is wrong with the text, otherwise empty.</param>
    public static ColumnFilter? Create(ColumnKind kind, string column, string input, out string error)
    {
        error = "";
        input = input.Trim();
        if (input == "") return null;
        ColumnFilter? filter = kind switch
        {
            ColumnKind.Added or ColumnKind.Time => TimeFilter.Read(kind, input),
            ColumnKind.Field                    => FieldFilter.Read(column, input),
            _                                   => new TextFilter(kind, input)
        };
        if (filter is null) error = kind == ColumnKind.Field ? NumberError : TimeError;
        return filter;
    }

    // ── Text ──────────────────────────────────────────────────────────────────

    private sealed class TextFilter(ColumnKind kind, string text) : ColumnFilter(kind)
    {
        public override bool Matches(in FilterRow row) => (Kind switch
        {
            ColumnKind.Text => row.Text,
            ColumnKind.Data => row.Data,
            ColumnKind.Type => LogEntry.TypeLabel(row.Type),
            _               => row.File
        }).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    // ── Time ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// A time, a day or a range. The last part counts completely, so 10:20-10:25 includes 10:25:59.
    /// Without a date it is a time of day, which can also go past midnight.
    /// </summary>
    private sealed partial class TimeFilter(ColumnKind kind, bool isTimeOfDay, long from, long to) : ColumnFilter(kind)
    {
        public override bool Matches(in FilterRow row)
        {
            var time = Kind == ColumnKind.Added ? row.Added : row.DeviceTime;
            if (time == DateTime.MinValue) return false; // the controller has sent none
            long ticks = isTimeOfDay ? time.TimeOfDay.Ticks : time.Ticks;
            return from < to ? ticks >= from && ticks < to : ticks >= from || ticks < to;
        }

        /// <param name="Date">Null if there is only a time of day.</param>
        /// <param name="Length">How long the time lasts: a day, a minute, a second or a millisecond.</param>
        private readonly record struct Moment(DateTime? Date, TimeSpan Start, TimeSpan Length)
        {
            public TimeSpan End => Start + Length;
        }

        public static TimeFilter? Read(ColumnKind kind, string input)
        {
            var parts = input.Split('-', '–');
            if (parts.Length > 2) return null;
            Moment? first = ReadMoment(parts[0]), last = parts.Length == 1 ? first : ReadMoment(parts[1]);
            bool isOpen = parts.Length == 2 && (string.IsNullOrWhiteSpace(parts[0]) != string.IsNullOrWhiteSpace(parts[1]));
            if (!isOpen && (first is null || last is null) || first is null && last is null) return null;

            if (first?.Date is null && last?.Date is null)
                return new TimeFilter(kind, true, first?.Start.Ticks ?? 0, last?.End.Ticks ?? TimeSpan.TicksPerDay);

            // A date that is given once counts for both
            var firstDate = first?.Date ?? last?.Date;
            var lastDate  = last?.Date  ?? first?.Date;
            var from = first is null ? DateTime.MinValue : firstDate!.Value + first.Value.Start;
            var to   = last  is null ? DateTime.MaxValue : lastDate!.Value  + last.Value.End;
            if (to <= from && last?.Date is null) to = to.AddDays(1);
            return to <= from ? null : new TimeFilter(kind, false, from.Ticks, to.Ticks);
        }

        private static Moment? ReadMoment(string text)
        {
            if (Pattern().Match(text.Trim()) is not { Success: true, Length: > 0 } match) return null;
            DateTime? date = null;
            if (match.Groups["date"].Success)
            {
                if (!DateTime.TryParseExact(match.Groups["date"].Value, ["d.M.yyyy", "d.M.yy"], CultureInfo.InvariantCulture,
                                            DateTimeStyles.None, out var day) || day.Year is < 2 or > 9998) return null;
                date = day;
            }
            if (!match.Groups["hour"].Success) return new Moment(date, TimeSpan.Zero, TimeSpan.FromDays(1));

            int hour = Number("hour"), minute = Number("minute"), second = Number("second");
            if (hour > 23 || minute > 59 || second > 59) return null;
            return new Moment(date, new TimeSpan(0, hour, minute, second, Number("ms")),
                              match.Groups["ms"].Success       ? TimeSpan.FromMilliseconds(1)
                              : match.Groups["second"].Success ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1));

            int Number(string part) => match.Groups[part].Success ? int.Parse(match.Groups[part].Value) : 0;
        }

        [GeneratedRegex(@"^(?<date>[0-9]{1,2}\.[0-9]{1,2}\.([0-9]{4}|[0-9]{2}))?(^|$|\s+)((?<hour>[0-9]{1,2}):(?<minute>[0-9]{2})(:(?<second>[0-9]{2})([:.,](?<ms>[0-9]{3}))?)?)?$")]
        private static partial Regex Pattern();
    }

    // ── Decoded field ─────────────────────────────────────────────────────────

    /// <summary>Compares a decoded field with a number, or looks for a text in it.</summary>
    private sealed partial class FieldFilter(string field, string text, bool isWhole, Func<double, bool>? compare) : ColumnFilter(ColumnKind.Field)
    {
        public override bool Matches(in FilterRow row)
        {
            if (!DataFields.Find(row.Data, field, out var value)) return false;
            if (compare is not null && LogLine.ReadNumber(value, out double number)) return compare(number);
            return isWhole ? value.Equals(text, StringComparison.OrdinalIgnoreCase)
                           : text != "" && value.Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        public static FieldFilter? Read(string field, string input)
        {
            if (Range().Match(input) is { Success: true } range
                && LogLine.ReadNumber(range.Groups[1].ValueSpan, out double low) && LogLine.ReadNumber(range.Groups[2].ValueSpan, out double high))
            {
                if (low > high) (low, high) = (high, low);
                return new FieldFilter(field, input, false, x => x >= low && x <= high); // a value that is no number can contain it
            }

            string sign = Sign().Match(input).Value;
            if (sign == "") return new FieldFilter(field, input, false, null);
            string rest = input[sign.Length..].Trim();
            bool isNumber = LogLine.ReadNumber(rest, out double limit);
            if (sign == "=") return rest == "" ? null : new FieldFilter(field, rest, true, isNumber ? x => x == limit : null);
            if (!isNumber) return null;
            return new FieldFilter(field, "", false, sign switch
            {
                ">"  => x => x > limit,
                "<"  => x => x < limit,
                ">=" => x => x >= limit,
                _    => x => x <= limit
            });
        }

        [GeneratedRegex(@"^([+-]?[0-9]+(?:[.,][0-9]+)?)\s*[-–]\s*([+-]?[0-9]+(?:[.,][0-9]+)?)$")]
        private static partial Regex Range();

        [GeneratedRegex("^([<>]=?|=)")]
        private static partial Regex Sign();
    }
}
