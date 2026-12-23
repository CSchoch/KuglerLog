using System.Globalization;
using System.Text;
using KuglerLog.Helpers;
using PType = KuglerLog.Services.PascalScript.PType;

namespace KuglerLog.Services;

/// <summary>Functions available to Pascal decoder scripts, with the behaviour of the Delphi version.</summary>
internal static class PascalLibrary
{
    internal sealed record Function(PType Result, PType[] Parameters, Func<object?[], object?> Run)
    {
        /// <summary>Number of parameters without default value.</summary>
        public int Required { get; init; } = Parameters.Length;
    }

    /// <summary>Day 0 of the PLC, as Delphi TDateTime (1991-12-31).</summary>
    private static readonly double PlcEpoch = new DateTime(1991, 12, 31).ToOADate();
    private const double MsPerDay = 86_400_000;

    internal static readonly Dictionary<string, Function> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        // ── PLC data ──────────────────────────────────────────────────────────
        ["BytesToLongInt"] = FromData(PType.Integer, (d, i) => (long)ByteHelper.ReadInt32LE(d, i)),
        ["BytesToShort"] = FromData(PType.SmallInt, (d, i) => (long)ByteHelper.ReadInt16LE(d, i)),
        ["BytesToInt64"] = FromData(PType.Int64, (d, i) => ByteHelper.ReadInt64LE(d, i)),
        ["BytesToWord"] = FromData(PType.Word, (d, i) => (long)ByteHelper.ReadUInt16LE(d, i)),
        ["BytesToLongWord"] = FromData(PType.Cardinal, (d, i) => (long)ByteHelper.ReadUInt32LE(d, i)),
        ["GetBool"] = FromData(PType.Bool, (d, i) => d[i] == 1),
        ["GetWord"] = FromData(PType.Word, (d, i) => (long)ByteHelper.GetWord(d, i)),
        ["GetDWord"] = FromData(PType.Cardinal, (d, i) => (long)ByteHelper.GetDWord(d, i)),
        ["GetSint"] = FromData(PType.ShortInt, (d, i) => (long)ByteHelper.GetSint(d, i)),
        ["GetUSint"] = FromData(PType.Byte, (d, i) => (long)d[i]),
        ["GetInt"] = FromData(PType.SmallInt, (d, i) => (long)ByteHelper.GetInt(d, i)),
        ["GetUInt"] = FromData(PType.Word, (d, i) => (long)ByteHelper.GetUInt(d, i)),
        ["GetDInt"] = FromData(PType.Integer, (d, i) => (long)ByteHelper.GetDInt(d, i)),
        ["GetUDInt"] = FromData(PType.Cardinal, (d, i) => (long)ByteHelper.GetUDInt(d, i)),
        ["GetReal"] = FromData(PType.Single, (d, i) => (double)ByteHelper.GetReal(d, i)),
        ["GetLReal"] = FromData(PType.Float, (d, i) => ByteHelper.GetLReal(d, i)),
        ["GetTime"] = FromData(PType.Cardinal, (d, i) => (long)ByteHelper.GetTime(d, i)),
        ["GetDateTime"] = FromData(PType.Float, (d, i) => PlcDateTime(ByteHelper.ReadInt32LE(d, i + 4), ByteHelper.ReadInt32LE(d, i))),
        ["GetDate"] = FromData(PType.Float, (d, i) => PlcDateTime(ByteHelper.ReadInt32LE(d, i), 0)),
        ["GetTimeOfDay"] = FromData(PType.Float, (d, i) => PlcDateTime(0, ByteHelper.ReadInt32LE(d, i))),
        ["GetString"] = new(PType.Text, [PType.Bytes, PType.Int64, PType.Int64],
            a => ByteHelper.GetString((byte[])a[0]!, ToIndex(a[1]), ToIndex(a[2]))),
        ["SimotionTimeToString"] = new(PType.Text, [PType.Int64], a => ByteHelper.SimotionTimeToString((uint)(long)a[0]!)),

        // ── Numbers ───────────────────────────────────────────────────────────
        ["IntToStr"] = new(PType.Text, [PType.Int64], a => ((long)a[0]!).ToString(CultureInfo.InvariantCulture)),
        ["IntToHex"] = new(PType.Text, [PType.Int64, PType.Int64],
            a => ((long)a[0]!).ToString("X" + Math.Clamp((long)a[1]!, 1, 16), CultureInfo.InvariantCulture)),
        ["StrToInt"] = new(PType.Integer, [PType.Text], a => ParseInt32((string)a[0]!) ?? -1), // as in Pascal Script
        ["StrToIntDef"] = new(PType.Integer, [PType.Text, PType.Integer], a => ParseInt32((string)a[0]!) ?? (long)a[1]!),
        ["StrToInt64"] = new(PType.Int64, [PType.Text], a => ParseInt((string)a[0]!)
            ?? throw new PascalScriptException($"'{a[0]}' ist keine ganze Zahl")),
        ["StrToInt64Def"] = new(PType.Int64, [PType.Text, PType.Int64], a => ParseInt((string)a[0]!) ?? (long)a[1]!),
        ["Int64ToStr"] = new(PType.Text, [PType.Int64], a => ((long)a[0]!).ToString(CultureInfo.InvariantCulture)),
        // Pascal Script always uses a point and 12 decimals, regardless of the Windows settings
        ["FloatToStr"] = new(PType.Text, [PType.Float], a => FloatToStr((double)a[0]!)),
        ["StrToFloat"] = new(PType.Float, [PType.Text], a =>
            double.TryParse((string)a[0]!, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v
                : throw new PascalScriptException($"'{a[0]}' ist keine Zahl")),
        ["Round"] = new(PType.Integer, [PType.Float], a => (long)(int)ToInt64(Math.Round((double)a[0]!, MidpointRounding.ToEven))),
        ["Trunc"] = new(PType.Integer, [PType.Float], a => (long)(int)ToInt64(Math.Truncate((double)a[0]!))),
        ["Int"] = new(PType.Float, [PType.Float], a => Math.Truncate((double)a[0]!)),
        ["Frac"] = new(PType.Float, [PType.Float], a => (double)a[0]! - Math.Truncate((double)a[0]!)),
        ["Sqrt"] = new(PType.Float, [PType.Float], a => Math.Sqrt((double)a[0]!)),
        ["Sin"] = new(PType.Float, [PType.Float], a => Math.Sin((double)a[0]!)),
        ["Cos"] = new(PType.Float, [PType.Float], a => Math.Cos((double)a[0]!)),

        // ── Strings ───────────────────────────────────────────────────────────
        ["Copy"] = new(PType.Text, [PType.Text, PType.Int64, PType.Int64], a => Copy((string)a[0]!, (long)a[1]!, (long)a[2]!)),
        ["Pos"] = new(PType.Integer, [PType.Text, PType.Text],
            a => (string)a[0]! == "" ? 0L : ((string)a[1]!).IndexOf((string)a[0]!, StringComparison.Ordinal) + 1L),
        ["UpperCase"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).ToUpperInvariant()),
        ["AnsiUpperCase"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).ToUpperInvariant()),
        ["LowerCase"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).ToLowerInvariant()),
        ["AnsiLowerCase"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).ToLowerInvariant()),
        ["Trim"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).Trim(Blanks)),
        ["TrimLeft"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).TrimStart(Blanks)),
        ["TrimRight"] = new(PType.Text, [PType.Text], a => ((string)a[0]!).TrimEnd(Blanks)),
        ["StringOfChar"] = new(PType.Text, [PType.Text, PType.Int64],
            a => Repeat((string)a[0]!, a[1])),

        ["PadL"] = new(PType.Text, [PType.Text, PType.Int64], a => ((string)a[0]!).PadLeft(ToLength(a[1]))),
        ["PadR"] = new(PType.Text, [PType.Text, PType.Int64], a => ((string)a[0]!).PadRight(ToLength(a[1]))),
        ["PadZ"] = new(PType.Text, [PType.Text, PType.Int64], a => ((string)a[0]!).PadLeft(ToLength(a[1]), '0')),
        ["Replicate"] = new(PType.Text, [PType.Text, PType.Int64], a => Repeat((string)a[0]!, a[1])),

        // ── Date and time ─────────────────────────────────────────────────────
        ["DateTimeToStr"] = new(PType.Text, [PType.Float], a => FormatDate((double)a[0]!, DateTimeToStr)),
        ["DateToStr"] = new(PType.Text, [PType.Float], a => FormatDate((double)a[0]!, d => d.ToString("d", CultureInfo.CurrentCulture))),
        ["TimeToStr"] = new(PType.Text, [PType.Float], a => FormatDate((double)a[0]!, d => d.ToString("T", CultureInfo.CurrentCulture))),
        ["FormatDateTime"] = new(PType.Text, [PType.Text, PType.Float],
            a => FormatDate((double)a[1]!, d => FormatDateTime((string)a[0]!, d))),
        ["Now"] = new(PType.Float, [], _ => DateTime.Now.ToOADate()),
        ["Date"] = new(PType.Float, [], _ => DateTime.Today.ToOADate()),
        ["Time"] = new(PType.Float, [], _ => DateTime.Now.TimeOfDay.TotalDays),
        ["DayOfWeek"] = new(PType.Word, [PType.Float], a => ToInt64(Math.Floor((double)a[0]!) + 6) % 7 + 1),
        ["EncodeDate"] = new(PType.Float, [PType.Int64, PType.Int64, PType.Int64], a => EncodeDate(a)),
        ["EncodeTime"] = new(PType.Float, [PType.Int64, PType.Int64, PType.Int64, PType.Int64],
            a => (((long)a[0]! * 60 + (long)a[1]!) * 60_000 + (long)a[2]! * 1000 + (long)a[3]!) / MsPerDay)
    };

    private static readonly char[] Blanks = Enumerable.Range(0, 33).Select(c => (char)c).ToArray();

    private static Function FromData(PType result, Func<byte[], int, object?> read) =>
        new(result, [PType.Bytes, PType.Int64], a => read((byte[])a[0]!, ToIndex(a[1])));

    private static int ToIndex(object? value) =>
        (long)value! is >= 0 and <= 10_000_000 and var index ? (int)index
            : throw new PascalScriptException($"Ungültige Position {value} in den Daten");

    private static int ToLength(object? value) => (int)Math.Clamp((long)value!, 0, 1_000_000);

    private static string Repeat(string s, object? count) => s == "" ? "" : new string(s[0], ToLength(count));

    private static double PlcDateTime(int days, int ms) => days == 0 && ms == 0 ? 0 : PlcEpoch + days + ms / MsPerDay;

    private static long ToInt64(double value) => value is > -9.2e18 and < 9.2e18 ? (long)value
        : throw new PascalScriptException("Zahl ist zu groß");

    private static string FloatToStr(double value)
    {
        // Going through decimal hides the digits beyond the precision of a double
        var c = CultureInfo.InvariantCulture;
        return Math.Abs(value) < 1e27
            ? decimal.Parse(value.ToString("G17", c), NumberStyles.Float, c).ToString("F12", c)
            : value.ToString("F12", c);
    }

    private static long? ParseInt32(string s) => ParseInt(s) is >= int.MinValue and <= int.MaxValue and var number ? number : null;

    private static long? ParseInt(string s)
    {
        s = s.Trim();
        return s.StartsWith('$')
            ? long.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long hex) ? hex : null
            : long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? number : null;
    }

    private static string Copy(string s, long start, long count)
    {
        start = Math.Max(start, 1) - 1;
        return start >= s.Length || count <= 0 ? "" : s.Substring((int)start, (int)Math.Min(count, s.Length - start));
    }

    private static object EncodeDate(object?[] a)
    {
        try { return new DateTime((int)(long)a[0]!, (int)(long)a[1]!, (int)(long)a[2]!).ToOADate(); }
        catch (ArgumentOutOfRangeException) { throw new PascalScriptException("Ungültiges Datum"); }
    }

    private static string FormatDate(double value, Func<DateTime, string> format)
    {
        // Arbitrary PLC bytes can give any number; show that instead of failing the whole text
        try { return format(DateTime.FromOADate(value)); }
        catch (ArgumentException) { return "(ungültiges Datum)"; }
    }

    // Like Delphi, leaves out the time at midnight
    private static string DateTimeToStr(DateTime d) =>
        d.TimeOfDay == TimeSpan.Zero ? d.ToString("d", CultureInfo.CurrentCulture)
            : d.ToString("d", CultureInfo.CurrentCulture) + " " + d.ToString("T", CultureInfo.CurrentCulture);

    /// <summary>Delphi format letters: d m y h n s z; m directly after h means minutes.</summary>
    private static string FormatDateTime(string format, DateTime d)
    {
        var result = new StringBuilder();
        char previous = '\0';
        for (int i = 0; i < format.Length;)
        {
            char c = char.ToLowerInvariant(format[i]);
            if (c is '"' or '\'')
            {
                int end = format.IndexOf(format[i], i + 1);
                if (end < 0) end = format.Length;
                result.Append(format, i + 1, end - i - 1);
                i = Math.Min(end + 1, format.Length);
                continue;
            }
            int length = 1;
            while (i + length < format.Length && char.ToLowerInvariant(format[i + length]) == c) length++;
            char net = c switch
            {
                'd' => 'd', 'y' => 'y', 'h' => 'H', 'n' => 'm', 's' => 's', 'z' => 'f',
                'm' => previous == 'h' ? 'm' : 'M',
                '/' => '/', ':' => ':',
                _ => '\0'
            };
            if (net == '\0') result.Append(format, i, length);
            else if (net == 'f') result.Append(length >= 3 ? d.Millisecond.ToString("000") : d.Millisecond.ToString());
            else result.Append(d.ToString(length == 1 ? "%" + net : new string(net, Math.Min(length, 4)),
                                             CultureInfo.CurrentCulture));
            if (net is not ('\0' or '/' or ':')) previous = c;
            i += length;
        }
        return result.ToString();
    }
}

/// <summary>The parts of Delphi's TStringList that decoder scripts can use.</summary>
internal sealed class ScriptStringList
{
    private readonly List<string> _items = [];

    public char Delimiter { get; set; } = ',';
    public int Count => _items.Count;

    public string this[long index]
    {
        get => _items[Check(index, _items.Count)];
        set => _items[Check(index, _items.Count)] = value;
    }

    public string Text
    {
        get => string.Concat(_items.Select(i => i + "\r\n"));
        set
        {
            _items.Clear();
            var lines = value.ReplaceLineEndings("\n").Split('\n');
            _items.AddRange(lines[^1] == "" ? lines[..^1] : lines);
        }
    }

    public long Add(string item) { _items.Add(item); return _items.Count - 1; }
    public long IndexOf(string item) => _items.FindIndex(i => i.Equals(item, StringComparison.CurrentCultureIgnoreCase));
    public void Clear() => _items.Clear();
    public void Delete(long index) => _items.RemoveAt(Check(index, _items.Count));
    public void Insert(long index, string item) => _items.Insert(Check(index, _items.Count + 1), item);

    public string GetDelimited(char delimiter) => string.Join(delimiter, _items.Select(i =>
        (i == "" && _items.Count == 1) || i.Any(c => c <= ' ' || c == '"' || c == delimiter) ? $"\"{i.Replace("\"", "\"\"")}\"" : i));

    /// <summary>Splits like Delphi: blanks separate items as well, unless they are in quotes.</summary>
    public void SetDelimited(string text, char delimiter)
    {
        _items.Clear();
        int i = 0;
        SkipBlanks();
        while (i < text.Length)
        {
            var item = new StringBuilder();
            if (text[i] == '"')
            {
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '"' && (++i >= text.Length || text[i] != '"')) break;
                    item.Append(text[i]);
                }
            }
            else
            {
                while (i < text.Length && text[i] > ' ' && text[i] != delimiter) item.Append(text[i++]);
            }
            _items.Add(item.ToString());
            SkipBlanks();
            if (i < text.Length && text[i] == delimiter)
            {
                i++;
                if (i == text.Length) _items.Add("");
                SkipBlanks();
            }
        }

        void SkipBlanks() { while (i < text.Length && text[i] <= ' ') i++; }
    }

    private static int Check(long index, int count) => index >= 0 && index < count ? (int)index
        : throw new PascalScriptException($"Index {index} liegt außerhalb der Liste ({count} Einträge)");
}
