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

    /// <summary>Reads samples of one signal into the array. Called from several threads at once.</summary>
    void ReadSamples(ReadOnlySpan<SamplePlace> places, float[] values);

    /// <summary>Time of the PC. Later rows have the same or a later one.</summary>
    DateTime AddedOf(int row);

    /// <summary>Time of the controller, or DateTime.MinValue if the entry has none.</summary>
    DateTime DeviceOf(int row);

    /// <summary>Path of the opened file, empty in the running list.</summary>
    string FileOf(int row);
}

/// <summary>Entries of the list in the main window, and samples that arrived at the same time.</summary>
public sealed class ListRows(IReadOnlyList<LogEntry> entries, IReadOnlyList<TraceSamples>? samples = null) : ITraceRows
{
    /// <summary>The samples follow the entries.</summary>
    public int Count => entries.Count + (samples?.Count ?? 0);
    public IReadOnlyList<string> Sources { get; } = [""];

    // The samples are behind the entries, although they arrived between them
    public DateTime AddedOf(int row) => row < entries.Count ? entries[row].Added : DateTime.MaxValue;
    public DateTime DeviceOf(int row) => entries[row].DeviceTime;
    public string FileOf(int row) => "";

    public void ReadValues(int from, int to, TracePart part)
    {
        for (int row = from; row < to; row++)
        {
            if (row >= entries.Count)
            {
                var group = samples![row - entries.Count];
                part.AddRow(0, group.Arrived, group.First, "", EntryType.Binary);
                part.AddSamples(new SampleGroup(row, group.First, group.Recording, group.Number, group.PeriodMs, group.Signals, group.Count));
                continue;
            }
            var entry = entries[row];
            part.AddRow(0, entry.Added, entry.DeviceTime, entry.RawBytes is null ? entry.Text : "", entry.EntryType);
            foreach (var line in entry.Data.AsSpan().EnumerateLines()) part.AddField(line);
        }
    }

    public void ReadSamples(ReadOnlySpan<SamplePlace> places, float[] values)
    {
        foreach (var place in places)
        {
            var group = samples![place.Row - entries.Count];
            for (int i = 0; i < place.Count; i++)
            {
                float value = group.Values[i * group.Signals.Count + place.Column];
                values[place.Start + i] = float.IsFinite(value) ? value : float.NaN;
            }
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
    internal readonly List<(int Source, long Added, SampleGroup Group)> Samples = [];

    /// <summary>Adds a group of samples to the row added last.</summary>
    public void AddSamples(SampleGroup group) => Samples.Add((Rows[^1].Source, Rows[^1].Added, group));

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

/// <summary>One named value with everything that was received for it, or a signal that was sampled.</summary>
public sealed class TraceSignal(string name, string source, int sourceNumber, bool isSampled = false)
{
    public string Name => name;
    public string Unit { get; internal set; } = "";

    /// <summary>True if the controller has sampled it in a fixed cycle.</summary>
    public bool IsSampled => isSampled;

    /// <summary>The same for the same signal after new entries have been read.</summary>
    public (string, string, bool) Key => (source, name, isSampled);

    /// <summary>Path of the log without the ending, only if several logs are open.</summary>
    public string Source => source;
    public string Label => name + (Unit == "" ? "" : $" [{Unit}]") + (source == "" ? "" : $" ({System.IO.Path.GetFileName(source)})");
    public bool IsBit { get; internal set; } = true;
    public int Count => Rows.Count + SampleCount;

    internal int SourceNumber => sourceNumber;
    internal readonly List<int> Rows = [];
    internal readonly List<double> Numbers = [];
    internal readonly List<(SampleGroup Group, int Column)> Samples = [];
    internal int SampleCount;
}

/// <summary>
/// All values of a log with their times. The time is that of the controller. Messages of KuglerLog
/// have none, so their time of arrival is corrected by the difference between the two clocks.
/// </summary>
public sealed class TraceData
{
    private readonly ITraceRows _rows;
    private readonly long[] _times;                                   // of each row, 0 = not a message
    private readonly List<(int Row, long Time)>[] _breaks;            // of each source
    private readonly long[] _messageTimes, _errorTimes;               // in order
    private readonly int[] _messageRows, _errorRows;

    public static readonly TraceData Empty = Build(new ListRows([]));

    public IReadOnlyList<TraceSignal> Signals { get; }

    /// <summary>Time of the first and the last message or sample.</summary>
    public long Start { get; }
    public long End { get; }

    /// <summary>Latest time of what arrived last. Lies before the end if the clock of the controller was set back.</summary>
    public long Newest { get; }

    // Messages that the controller sends again arrive in another order, so a single one is not enough
    private const long NewestSpan = 10 * TimeSpan.TicksPerSecond;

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
        _rows = rows;
        int sources = rows.Sources.Count;
        var signals = new Dictionary<(int, string, bool), TraceSignal>();
        var ordered = new List<TraceSignal>();
        foreach (var values in parts.SelectMany(p => p.InOrder))
        {
            var signal = Find(values.Source, values.Name, isSampled: false);
            signal.Rows.AddRange(values.Rows);
            signal.Numbers.AddRange(values.Numbers);
            signal.IsBit &= values.IsBit;
        }
        var difference = new long?[sources]; // clock of the controller minus clock of the PC
        long newestFrom = parts.SelectMany(p => p.Rows).Select(r => r.Added).DefaultIfEmpty().Max() - NewestSpan;
        long firstSample = long.MaxValue, lastSample = 0;
        foreach (var (source, added, group) in parts.SelectMany(p => p.Samples))
        {
            firstSample = Math.Min(firstSample, group.First.Ticks);
            long end    = group.First.Ticks + (long)(group.Count * group.PeriodMs * TimeSpan.TicksPerMillisecond);
            lastSample  = Math.Max(lastSample, end);
            if (added >= newestFrom) Newest = Math.Max(Newest, end);
            // Groups may have waited in the controller, so the one that arrived fastest counts
            if (added > 0) difference[source] = Math.Max(difference[source] ?? long.MinValue, end - added);
            for (int column = 0; column < group.Signals.Count; column++)
            {
                var info = group.Signals[column];
                var signal = Find(source, info.Name, isSampled: true);
                signal.Samples.Add((group, column));
                signal.SampleCount += group.Count;
                signal.IsBit &= info.IsBit;
                if (info.Unit != "") signal.Unit = info.Unit;
            }
        }
        Signals = ordered;

        _times  = new long[rows.Count];
        _breaks = Enumerable.Range(0, sources).Select(_ => new List<(int, long)>()).ToArray();
        var lastTime   = new long[sources];
        var messages   = new List<int>();
        var errors     = new List<int>();
        int row = 0;
        // For messages before the first one of the controller, for example that the connection was made
        var isKnown = new bool[sources];
        foreach (var r in parts.SelectMany(p => p.Rows))
        {
            if (r.Device <= 0 || isKnown[r.Source]) continue;
            isKnown[r.Source] = true;
            difference[r.Source] = r.Device - r.Added;
            if (Array.TrueForAll(isKnown, k => k)) break;
        }
        foreach (var r in parts.SelectMany(p => p.Rows))
        {
            if (r.Device >= 0 && (r.Device > 0 || r.Added > 0))
            {
                if (r.Device > 0) difference[r.Source] = r.Device - r.Added;
                long time = Math.Max(1, r.Added + (difference[r.Source] ?? 0));
                if (r.Break != TracePart.Break.None)
                    // KuglerLog may have been closed before, so the last sign of life counts
                    _breaks[r.Source].Add((row, r.Break == TracePart.Break.Lost ? time : lastTime[r.Source]));
                _times[row] = lastTime[r.Source] = time;
                if (r.Added >= newestFrom) Newest = Math.Max(Newest, time);
                messages.Add(row);
                if (r.IsError) errors.Add(row);
            }
            row++;
        }
        (_messageTimes, _messageRows) = InOrder(messages);
        (_errorTimes, _errorRows)     = InOrder(errors);
        bool hasMessages = _messageTimes.Length > 0;
        if (!hasMessages && lastSample == 0) return;
        Start = Math.Min(hasMessages ? _messageTimes[0] : long.MaxValue, firstSample);
        End   = Math.Max(hasMessages ? _messageTimes[^1] : 0, lastSample);

        TraceSignal Find(int source, string name, bool isSampled)
        {
            if (signals.TryGetValue((source, name, isSampled), out var signal)) return signal;
            signal = new TraceSignal(name, sources > 1 ? rows.Sources[source] : "", source, isSampled);
            signals.Add((source, name, isSampled), signal);
            ordered.Add(signal);
            return signal;
        }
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
        int index = PointCurve.FirstAtOrAfter(times, from);
        return index < times.Length && times[index] <= to ? (times[index], rows[index]) : null;
    }

    /// <summary>The message nearest to a time, errors first, if there is one in the given distance.</summary>
    public int? NearestMessage(long time, long distance) =>
        Nearest(_errorTimes, _errorRows, time, distance) ?? Nearest(_messageTimes, _messageRows, time, distance);

    private static int? Nearest(long[] times, int[] rows, long time, long distance)
    {
        int next = PointCurve.FirstAtOrAfter(times, time);
        int best = next < times.Length && (next == 0 || times[next] - time <= time - times[next - 1]) ? next : next - 1;
        return best >= 0 && Math.Abs(times[best] - time) <= distance ? rows[best] : null;
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    /// <summary>
    /// New bookmark for the message nearest to a time, or for the time itself if there is no message
    /// in the given distance.
    /// </summary>
    public Bookmark BookmarkAt(long time, long distance)
    {
        time = Math.Clamp(time, Start, End);
        if ((NearestMessage(time, 0) ?? NearestMessage(time, distance)) is { } row)
            return new Bookmark(_rows.AddedOf(row), _rows.DeviceOf(row), "", _rows.FileOf(row));
        if (Nearest(_messageTimes, _messageRows, time, long.MaxValue) is not { } near)
            return new Bookmark(new DateTime(time), new DateTime(time), "", _rows.FileOf(0));
        long added = _rows.AddedOf(near).Ticks + time - _times[near];
        return new Bookmark(new DateTime(Math.Max(0, added)), new DateTime(time), "", _rows.FileOf(near));
    }

    /// <summary>Place of a bookmark on the time axis.</summary>
    public long TimeOf(Bookmark bookmark)
    {
        if (bookmark.Device > DateTime.MinValue) return bookmark.Device.Ticks;

        // A message of KuglerLog: its time was corrected by the difference between the two clocks
        int from = 0, to = _times.Length;
        while (from < to)
        {
            int middle = (from + to) / 2;
            if (_rows.AddedOf(middle) < bookmark.Added) from = middle + 1;
            else to = middle;
        }
        int row = from;
        while (row < _times.Length && !IsNear(row)) row++;
        if (row == _times.Length)
            for (row = from - 1; row >= 0 && !IsNear(row);) row--;
        return bookmark.Added.Ticks + (row < 0 ? 0 : _times[row] - _rows.AddedOf(row).Ticks);

        bool IsNear(int candidate) => _times[candidate] > 0 && _rows.FileOf(candidate) == bookmark.File;
    }

    /// <summary>Points of a signal. Samples may have to be read from the file first, so for them use CurveAsync.</summary>
    public TraceCurve Curve(TraceSignal signal, CancellationToken token = default)
    {
        if (!signal.IsSampled) return new PointCurve(signal, _times, _breaks[signal.SourceNumber], End);

        var places = new SamplePlace[signal.Samples.Count];
        int start = 0;
        for (int i = 0; i < places.Length; i++)
        {
            var (group, column) = signal.Samples[i];
            places[i] = new SamplePlace(group.Row, column, start, group.Count);
            start += group.Count;
        }
        var values = new float[start];
        const int together = 500;
        Parallel.For(0, (places.Length + together - 1) / together, new ParallelOptions { CancellationToken = token }, part =>
            _rows.ReadSamples(places.AsSpan(part * together, Math.Min(together, places.Length - part * together)), values));
        return new SampleCurve(signal, values);
    }

    public Task<TraceCurve> CurveAsync(TraceSignal signal, CancellationToken token) => Task.Run(() => Curve(signal, token), token);
}
