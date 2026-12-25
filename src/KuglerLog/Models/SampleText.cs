using System.Globalization;

namespace KuglerLog.Models;

/// <summary>A group of samples without its values, which are only read for the signals that are shown.</summary>
/// <param name="Row">Where the values can be read.</param>
/// <param name="Count">Samples in the group.</param>
public sealed record SampleGroup(
    int Row, DateTime First, uint Recording, uint Number, double PeriodMs, IReadOnlyList<TraceSignalInfo> Signals, int Count);

/// <summary>Values of one signal in one group, and where they belong in the curve.</summary>
public readonly record struct SamplePlace(int Row, int Column, int Start, int Count);

/// <summary>
/// Reads the lines of a sample group in the log:
/// "# Trace 3 ab Wert 360 alle 10 ms: Position [mm];Freigabe", then "# 12.5;TRUE" for each sample.
/// </summary>
public static class SampleText
{
    /// <summary>Reads the group that begins in this text, or null if there is none.</summary>
    /// <param name="known">Lists of signals that were found before; most groups have the same.</param>
    public static SampleGroup? ReadGroup(ReadOnlySpan<char> text, int row, DateTime first, Dictionary<string, IReadOnlyList<TraceSignalInfo>> known)
    {
        const string head = "# Trace ", from = " ab Wert ", every = " alle ", unit = " ms: ";
        if (!FindLine(ref text, head, out var line)) return null;
        line = line[head.Length..];
        if (!Take(ref line, from, out var recording) || !Take(ref line, every, out var number) || !Take(ref line, unit, out var period)
            || !uint.TryParse(recording, out uint recordingNumber) || !uint.TryParse(number, out uint firstNumber)
            || !double.TryParse(period, CultureInfo.InvariantCulture, out double periodMs) || !(periodMs > 0) || periodMs > 1e9) return null;

        int count = 0;
        var rest = text;
        while (NextSample(ref rest, out _)) count++;
        if (!NextSample(ref text, out var firstSample)) return null;

        // Only the samples show which signals are TRUE or FALSE
        string signals = $"{line}\n{Bits(firstSample)}";
        if (!known.TryGetValue(signals, out var infos)) known[signals] = infos = ReadSignals(line, firstSample);
        return new SampleGroup(row, first, recordingNumber, firstNumber, periodMs, infos, count);
    }

    /// <summary>Reads one column. A value that is missing or no number becomes NaN.</summary>
    public static void ReadValues(ReadOnlySpan<char> text, int column, Span<float> values)
    {
        values.Fill(float.NaN);
        if (!FindLine(ref text, "# Trace ", out _)) return;
        for (int i = 0; i < values.Length && NextSample(ref text, out var sample); i++)
            values[i] = Value(Field(sample, column));
    }

    private static float Value(ReadOnlySpan<char> field) =>
        field is "TRUE" ? 1 : field is "FALSE" ? 0
        : float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? value
        : float.NaN;

    private static ReadOnlySpan<char> Field(ReadOnlySpan<char> sample, int column)
    {
        for (; column > 0; column--)
        {
            int end = sample.IndexOf(';');
            if (end < 0) return default;
            sample = sample[(end + 1)..];
        }
        int length = sample.IndexOf(';');
        return length < 0 ? sample : sample[..length];
    }

    private static string Bits(ReadOnlySpan<char> sample)
    {
        var bits = new System.Text.StringBuilder();
        foreach (var part in sample.Split(';')) bits.Append(sample[part] is "TRUE" or "FALSE" ? 'b' : 'n');
        return bits.ToString();
    }

    private static List<TraceSignalInfo> ReadSignals(ReadOnlySpan<char> names, ReadOnlySpan<char> firstSample)
    {
        var infos = new List<TraceSignalInfo>();
        foreach (var part in names.Split(';'))
        {
            var name = names[part].Trim();
            string unit = "";
            if (name.EndsWith("]") && name.LastIndexOf(" [") is var start and > 0)
            {
                unit = name[(start + 2)..^1].ToString();
                name = name[..start];
            }
            infos.Add(new TraceSignalInfo(name.ToString(), unit, Field(firstSample, infos.Count) is "TRUE" or "FALSE"));
        }
        return infos;
    }

    /// <summary>Goes behind the first line that starts like this.</summary>
    private static bool FindLine(ref ReadOnlySpan<char> text, string start, out ReadOnlySpan<char> line)
    {
        while (NextLine(ref text, out line))
            if (line.StartsWith(start)) return true;
        return false;
    }

    private static bool NextSample(ref ReadOnlySpan<char> text, out ReadOnlySpan<char> sample)
    {
        if (!NextLine(ref text, out sample) || !sample.StartsWith("# ")) return false;
        sample = sample[2..];
        return true;
    }

    private static bool NextLine(ref ReadOnlySpan<char> text, out ReadOnlySpan<char> line)
    {
        int end = text.IndexOf('\n');
        line = (end < 0 ? text : text[..end]).Trim();
        bool found = !text.IsEmpty;
        text = end < 0 ? default : text[(end + 1)..];
        return found;
    }

    private static bool Take(ref ReadOnlySpan<char> text, string until, out ReadOnlySpan<char> part)
    {
        int end = text.IndexOf(until);
        part = end < 0 ? default : text[..end];
        if (end >= 0) text = text[(end + until.Length)..];
        return end >= 0;
    }
}
