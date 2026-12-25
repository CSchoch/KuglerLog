using KuglerLog.Services;

namespace KuglerLog.Models;

/// <summary>Rows of a log from which curves are made.</summary>
public interface ITraceRows
{
    int Count { get; }

    /// <summary>Logs that the rows come from. Values with the same name in different logs are different signals.</summary>
    IReadOnlyList<string> Sources { get; }

    /// <summary>Hands over some rows. Called from several threads at once.</summary>
    void ReadValues(int from, int to, TracePart part);
}

/// <summary>Entries of the list in the main window.</summary>
public sealed class ListRows(IReadOnlyList<LogEntry> entries) : ITraceRows
{
    public int Count => entries.Count;
    public IReadOnlyList<string> Sources { get; } = [""];

    public void ReadValues(int from, int to, TracePart part)
    {
        for (int row = from; row < to; row++)
        {
            var entry = entries[row];
            part.AddRow(0, entry.Added, entry.DeviceTime, entry.RawBytes is null ? entry.Text : "", entry.EntryType);
            foreach (var line in entry.Data.AsSpan().EnumerateLines()) part.AddField(line);
        }
    }
}

/// <summary>Values of some rows, collected by one thread.</summary>
public sealed class TracePart(int firstRow)
{
    internal readonly record struct Row(long Added, long Device, int Source, bool IsError, Break Break);
    internal enum Break : byte { None, Lost, Connected }
    internal sealed class Values(int source, string name)
    {
        public int Source => source;
        public string Name => name;
        public readonly List<int> Rows = [];
        public readonly List<double> Numbers = [];
        public bool IsBit = true;
    }

    internal readonly List<Row> Rows = [];
    internal readonly List<Dictionary<string, Values>> Signals = [];
    internal readonly List<Values> InOrder = [];

    public void AddRow(int source, DateTime added, DateTime device, ReadOnlySpan<char> text, EntryType type)
    {
        var lost = Break.None;
        if (device == DateTime.MinValue) // a message of KuglerLog itself, in old logs without its type
        {
            if (text.StartsWith("Verbindung getrennt") || text.StartsWith("Verbindung beendet")) lost = Break.Lost;
            else if (text.StartsWith("Verbunden mit")) lost = Break.Connected;
        }
        // Raw telegrams stand below the entry they belong to and are no messages of their own
        Rows.Add(new Row(added.Ticks, type.HasFlag(EntryType.Binary) ? -1 : device.Ticks, source, type.HasFlag(EntryType.Error), lost));
    }

    /// <summary>Adds a line such as "r_NettoWeight: 12.5" to the row added last. Other lines are left out.</summary>
    public void AddField(ReadOnlySpan<char> field)
    {
        if (!LogLine.ReadValue(field, out var name, out double value, out bool isBit)) return;
        int source = Rows[^1].Source;
        while (Signals.Count <= source) Signals.Add([]);
        var lookup = Signals[source].GetAlternateLookup<ReadOnlySpan<char>>();
        if (!lookup.TryGetValue(name, out var values))
        {
            values = new Values(source, name.ToString());
            Signals[source].Add(values.Name, values);
            InOrder.Add(values);
        }
        values.Rows.Add(firstRow + Rows.Count - 1);
        values.Numbers.Add(value);
        values.IsBit &= isBit;
    }
}

/// <summary>One named value with everything that was received for it.</summary>
public sealed class TraceSignal(string name, string source, int sourceNumber)
{
    public string Name => name;

    /// <summary>Path of the log without the ending, only if several logs are open.</summary>
    public string Source => source;
    public string Label => source == "" ? name : $"{name} ({System.IO.Path.GetFileName(source)})";
    public bool IsBit { get; internal set; } = true;
    public int Count => Rows.Count;

    internal int SourceNumber => sourceNumber;
    internal readonly List<int> Rows = [];
    internal readonly List<double> Numbers = [];
}

/// <summary>
/// All values of a log with their times. The time is that of the controller. Messages of KuglerLog
/// have none, so their time of arrival is corrected by the difference between the two clocks.
/// </summary>
public sealed class TraceData
{
    private readonly long[] _times;                                   // of each row, 0 = not a message
    private readonly List<(int Row, long Time)>[] _breaks;            // of each source
    private readonly long[] _messageTimes, _errorTimes;               // in order
    private readonly int[] _messageRows, _errorRows;

    public static readonly TraceData Empty = Build(new ListRows([]));

    public IReadOnlyList<TraceSignal> Signals { get; }

    /// <summary>Time of the first and the last message.</summary>
    public long Start { get; }
    public long End { get; }

    public static TraceData Build(ITraceRows rows, CancellationToken token = default)
    {
        var parts = new TracePart[SavedLog.PartCount(rows.Count)];
        SavedLog.ForEachPart(rows.Count, token, (number, from, to) =>
        {
            var part = new TracePart(from);
            rows.ReadValues(from, to, part);
            parts[number] = part;
        });
        return new TraceData(rows, parts);
    }

    private TraceData(ITraceRows rows, TracePart[] parts)
    {
        int sources = rows.Sources.Count;
        var signals = new Dictionary<(int, string), TraceSignal>();
        var ordered = new List<TraceSignal>();
        foreach (var values in parts.SelectMany(p => p.InOrder))
        {
            if (!signals.TryGetValue((values.Source, values.Name), out var signal))
            {
                signal = new TraceSignal(values.Name, sources > 1 ? rows.Sources[values.Source] : "", values.Source);
                signals.Add((values.Source, values.Name), signal);
                ordered.Add(signal);
            }
            signal.Rows.AddRange(values.Rows);
            signal.Numbers.AddRange(values.Numbers);
            signal.IsBit &= values.IsBit;
        }
        Signals = ordered;

        _times  = new long[rows.Count];
        _breaks = Enumerable.Range(0, sources).Select(_ => new List<(int, long)>()).ToArray();
        var difference = new long[sources]; // clock of the controller minus clock of the PC
        var lastTime   = new long[sources];
        var messages   = new List<int>();
        var errors     = new List<int>();
        int row = 0;
        foreach (var r in parts.SelectMany(p => p.Rows))
        {
            if (r.Device >= 0 && (r.Device > 0 || r.Added > 0))
            {
                if (r.Device > 0) difference[r.Source] = r.Device - r.Added;
                long time = Math.Max(1, r.Added + difference[r.Source]);
                if (r.Break != TracePart.Break.None)
                    // KuglerLog may have been closed before, so the last sign of life counts
                    _breaks[r.Source].Add((row, r.Break == TracePart.Break.Lost ? time : lastTime[r.Source]));
                _times[row] = lastTime[r.Source] = time;
                messages.Add(row);
                if (r.IsError) errors.Add(row);
            }
            row++;
        }
        (_messageTimes, _messageRows) = InOrder(messages);
        (_errorTimes, _errorRows)     = InOrder(errors);
        Start = _messageTimes.Length > 0 ? _messageTimes[0] : 0;
        End   = _messageTimes.Length > 0 ? _messageTimes[^1] : 0;
    }

    private (long[] Times, int[] Rows) InOrder(List<int> rows)
    {
        var numbers = rows.ToArray();
        var times   = Array.ConvertAll(numbers, r => _times[r]);
        for (int i = 1; i < times.Length; i++)
        {
            if (times[i] >= times[i - 1]) continue;
            Array.Sort(times, numbers);
            break;
        }
        return (times, numbers);
    }

    /// <summary>Time of a row, or 0 if it has none.</summary>
    public long TimeOf(int row) => row >= 0 && row < _times.Length ? _times[row] : 0;

    /// <summary>First message, or first error, in a range of time.</summary>
    public (long Time, int Row)? NextMessage(long from, long to, bool onlyErrors)
    {
        var (times, rows) = onlyErrors ? (_errorTimes, _errorRows) : (_messageTimes, _messageRows);
        int index = TraceCurve.FirstAtOrAfter(times, from);
        return index < times.Length && times[index] <= to ? (times[index], rows[index]) : null;
    }

    /// <summary>The message nearest to a time, errors first, if there is one in the given distance.</summary>
    public int? NearestMessage(long time, long distance) =>
        Nearest(_errorTimes, _errorRows, time, distance) ?? Nearest(_messageTimes, _messageRows, time, distance);

    private static int? Nearest(long[] times, int[] rows, long time, long distance)
    {
        int next = TraceCurve.FirstAtOrAfter(times, time);
        int best = next < times.Length && (next == 0 || times[next] - time <= time - times[next - 1]) ? next : next - 1;
        return best >= 0 && Math.Abs(times[best] - time) <= distance ? rows[best] : null;
    }

    public TraceCurve Curve(TraceSignal signal) => new(signal, _times, _breaks[signal.SourceNumber], End);
}

/// <summary>Points of one signal in the order of their time, ready for drawing.</summary>
public sealed class TraceCurve
{
    public TraceSignal Signal { get; }
    public long[] Times { get; }
    public double[] Values { get; }

    /// <summary>
    /// How long each value holds: until the next one, or until the connection was lost.
    /// </summary>
    public long[] Until { get; }

    internal TraceCurve(TraceSignal signal, long[] rowTimes, List<(int Row, long Time)> breaks, long end)
    {
        Signal = signal;
        Values = signal.Numbers.ToArray();
        Times  = signal.Rows.ConvertAll(row => rowTimes[row]).ToArray();
        Until  = new long[Times.Length];

        int next = 0;
        for (int i = 0; i < Times.Length; i++)
        {
            bool isLast = i + 1 == Times.Length;
            while (next < breaks.Count && breaks[next].Row < signal.Rows[i]) next++;
            bool isLost = next < breaks.Count && (isLast || breaks[next].Row < signal.Rows[i + 1]);
            Until[i] = isLost ? breaks[next].Time : isLast ? end : Times[i + 1];
        }

        // The clock of the controller may have been set back
        bool inOrder = true;
        for (int i = 1; i < Times.Length && inOrder; i++) inOrder = Times[i] >= Times[i - 1];
        if (!inOrder)
        {
            var order = Enumerable.Range(0, Times.Length).OrderBy(i => Times[i]).ToArray(); // keeps equal times in order
            Values = Array.ConvertAll(order, i => Values[i]);
            Until  = Array.ConvertAll(order, i => Until[i]);
            Times  = Array.ConvertAll(order, i => Times[i]);
        }
        for (int i = 0; i < Times.Length; i++)
        {
            long limit = i + 1 < Times.Length ? Times[i + 1] : Math.Max(end, Times[i]);
            Until[i] = Math.Clamp(Until[i], Times[i], limit);
        }
    }

    /// <summary>True if the line goes on to the next point.</summary>
    public bool IsJoined(int index) => index + 1 < Times.Length && Until[index] == Times[index + 1];

    /// <summary>Last point at or before a time; -1 if there is none.</summary>
    public int IndexAt(long time) => time == long.MaxValue ? Times.Length - 1 : FirstAtOrAfter(Times, time + 1) - 1;

    /// <summary>Value at a time, or null if none was known then.</summary>
    public double? ValueAt(long time)
    {
        int index = IndexAt(time);
        return index >= 0 && time <= Until[index] ? Values[index] : null;
    }

    internal static int FirstAtOrAfter(long[] times, long time)
    {
        int low = 0, high = times.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (times[middle] < time) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
