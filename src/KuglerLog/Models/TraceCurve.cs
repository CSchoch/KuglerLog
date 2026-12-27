namespace KuglerLog.Models;

/// <summary>Points of one signal in the order of their time, ready for drawing.</summary>
public abstract class TraceCurve(TraceSignal signal)
{
    private const int BlockSize = 256;
    private (double Low, double High)[] _blocks = []; // so that a wide view need not look at every point

    public TraceSignal Signal => signal;
    public abstract int Count { get; }
    public abstract long TimeOf(int index);

    /// <summary>NaN if the controller sent no valid number.</summary>
    public abstract double ValueOf(int index);

    /// <summary>How long the value holds: until the next one, or until it became unknown.</summary>
    public abstract long UntilOf(int index);

    /// <summary>Last point at or before a time; -1 if there is none.</summary>
    public abstract int IndexAt(long time);

    /// <summary>True if times need more than milliseconds.</summary>
    public virtual bool IsFine => false;

    /// <summary>Smallest and largest value of the whole curve; 0 if there is none.</summary>
    public double Low { get; private set; }
    public double High { get; private set; }

    /// <summary>True if the line goes on to the next point.</summary>
    public bool IsJoined(int index) => index + 1 < Count && UntilOf(index) == TimeOf(index + 1);

    /// <summary>Value at a time, or null if none was known then.</summary>
    public double? ValueAt(long time)
    {
        int index = IndexAt(time);
        return index >= 0 && time <= UntilOf(index) && ValueOf(index) is var value && !double.IsNaN(value) ? value : null;
    }

    /// <summary>First point that is still valid at a time, or the first one after it.</summary>
    public int FirstVisible(long time)
    {
        int index = IndexAt(time);
        return index >= 0 && UntilOf(index) >= time ? index : index + 1;
    }

    protected void FindExtremes()
    {
        var blocks = new (double, double)[(Count + BlockSize - 1) / BlockSize];
        for (int i = 0; i < blocks.Length; i++)
            blocks[i] = Look(i * BlockSize, Math.Min(Count, (i + 1) * BlockSize) - 1, (double.MaxValue, double.MinValue));
        _blocks = blocks;
        var (low, high) = Extremes(0, Count - 1);
        if (low <= high) (Low, High) = (low, high);
    }

    /// <summary>Smallest and largest value from one point to another; low is above high if there is none.</summary>
    public (double Low, double High) Extremes(int first, int last)
    {
        var found = (Low: double.MaxValue, High: double.MinValue);
        int block = (first + BlockSize - 1) / BlockSize, end = (last + 1) / BlockSize;
        if (block >= end) return Look(first, last, found);
        found = Look(first, block * BlockSize - 1, found);
        for (int i = block; i < end; i++)
            found = (Math.Min(found.Low, _blocks[i].Low), Math.Max(found.High, _blocks[i].High));
        return Look(end * BlockSize, last, found);
    }

    private (double Low, double High) Look(int first, int last, (double Low, double High) found)
    {
        for (int i = first; i <= last; i++)
        {
            double value = ValueOf(i);
            if (value < found.Low)  found.Low  = value; // false for NaN
            if (value > found.High) found.High = value;
        }
        return found;
    }
}

/// <summary>Values from messages, which may arrive at any time.</summary>
public sealed class PointCurve : TraceCurve
{
    public long[] Times { get; }
    public double[] Values { get; }

    /// <summary>
    /// How long each value holds: until the next one, or until the connection was lost.
    /// </summary>
    public long[] Until { get; }

    public override int Count => Times.Length;
    public override long TimeOf(int index) => Times[index];
    public override double ValueOf(int index) => Values[index];
    public override long UntilOf(int index) => Until[index];

    internal PointCurve(TraceSignal signal, long[] rowTimes, List<(int Row, long Time)> breaks, long end) : base(signal)
    {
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
        FindExtremes();
    }

    public override int IndexAt(long time) => time == long.MaxValue ? Times.Length - 1 : FirstAtOrAfter(Times, time + 1) - 1;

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

/// <summary>
/// Samples in a fixed cycle. A whole day in a cycle of 10 ms has 8.6 million, so only the values are
/// kept, and the times follow from the start of each run without a gap.
/// </summary>
public sealed class SampleCurve : TraceCurve
{
    /// <summary>Period in ticks; First is the index of its first value.</summary>
    private readonly record struct Run(long Start, double Period, int First, int Count)
    {
        public long TimeOf(int number) => Start + (long)(number * Period);
    }

    private readonly float[] _values;
    private readonly Run[] _runs;
    private readonly long[] _starts;
    private readonly long[] _ends; // of each run; where the next one begins if they are joined

    public override int Count => _values.Length;
    public override double ValueOf(int index) => _values[index];
    public override bool IsFine { get; }

    /// <param name="values">Values of all groups in the order in which the signal has them.</param>
    internal SampleCurve(TraceSignal signal, float[] values) : base(signal)
    {
        var runs   = new List<Run>();
        var joined = new HashSet<long>(); // starts of runs that follow the one before without a gap
        SampleGroup? before = null;
        int first = 0;
        foreach (var (group, _) in signal.Samples)
        {
            double period = group.PeriodMs * TimeSpan.TicksPerMillisecond;
            bool follows = before is not null && before.Recording == group.Recording && before.PeriodMs == group.PeriodMs
                           && before.Number + (uint)before.Count == group.Number;
            long start = group.First.Ticks;
            if (follows)
            {
                // The time of a group is only exact to the cycle in which it was read, the samples are counted
                long expected = runs[^1].TimeOf(runs[^1].Count);
                if (Math.Abs(start - expected) <= Math.Max(20 * TimeSpan.TicksPerMillisecond, 2 * period))
                    runs[^1] = runs[^1] with { Count = runs[^1].Count + group.Count };
                else
                {
                    follows = Math.Abs(start - expected) < TimeSpan.TicksPerSecond; // otherwise the clock was set
                    if (follows) joined.Add(start);
                    runs.Add(new Run(start, period, first, group.Count));
                }
            }
            else runs.Add(new Run(start, period, first, group.Count));
            first += group.Count;
            before = group;
        }

        bool inOrder = true;
        for (int i = 1; i < runs.Count && inOrder; i++) inOrder = runs[i].Start >= runs[i - 1].Start;
        if (!inOrder)
        {
            var sorted = new float[values.Length];
            int next = 0;
            runs = runs.OrderBy(r => r.Start).ToList();
            for (int i = 0; i < runs.Count; i++)
            {
                Array.Copy(values, runs[i].First, sorted, next, runs[i].Count);
                runs[i] = runs[i] with { First = next };
                next += runs[i].Count;
            }
            values = sorted;
        }

        _values = values;
        _runs   = [.. runs];
        _starts = Array.ConvertAll(_runs, r => r.Start);
        _ends   = new long[_runs.Length];
        for (int i = 0; i < _runs.Length; i++)
        {
            long end = _runs[i].TimeOf(_runs[i].Count);
            bool isLast = i + 1 == _runs.Length;
            _ends[i] = !isLast && (_starts[i + 1] < end || joined.Contains(_starts[i + 1])) ? _starts[i + 1] : end;
            IsFine |= _runs[i].Period % TimeSpan.TicksPerMillisecond != 0;
        }
        FindExtremes();
    }

    private int RunOf(int index)
    {
        int low = 0, high = _runs.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) >>> 1;
            if (_runs[middle].First <= index) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    public override long TimeOf(int index)
    {
        int run = RunOf(index);
        return Math.Min(_runs[run].TimeOf(index - _runs[run].First), _ends[run]);
    }

    public override long UntilOf(int index)
    {
        int run = RunOf(index), next = index + 1 - _runs[run].First;
        return next == _runs[run].Count ? _ends[run] : Math.Min(_runs[run].TimeOf(next), _ends[run]);
    }

    public override int IndexAt(long time)
    {
        int number = time == long.MaxValue ? _runs.Length - 1 : PointCurve.FirstAtOrAfter(_starts, time + 1) - 1;
        if (number < 0) return -1;
        var run = _runs[number];
        int index = (int)Math.Clamp((time - run.Start) / run.Period, 0, run.Count - 1);
        // Rounding of the times may move the result by one
        if (index + 1 < run.Count && run.TimeOf(index + 1) <= time) index++;
        else if (index > 0 && run.TimeOf(index) > time) index--;
        return run.First + index;
    }
}
