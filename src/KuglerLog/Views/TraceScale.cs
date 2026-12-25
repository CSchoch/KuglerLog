using System.Globalization;

namespace KuglerLog.Views;

/// <summary>Round steps and texts for the axes of the curves.</summary>
public static class TraceScale
{
    private const long Ms = TimeSpan.TicksPerMillisecond, Second = TimeSpan.TicksPerSecond, Minute = TimeSpan.TicksPerMinute,
                       Hour = TimeSpan.TicksPerHour, Day = TimeSpan.TicksPerDay;

    private static readonly long[] TimeSteps =
    [
        Ms, 2 * Ms, 5 * Ms, 10 * Ms, 20 * Ms, 50 * Ms, 100 * Ms, 200 * Ms, 500 * Ms,
        Second, 2 * Second, 5 * Second, 10 * Second, 15 * Second, 30 * Second,
        Minute, 2 * Minute, 5 * Minute, 10 * Minute, 15 * Minute, 30 * Minute,
        Hour, 2 * Hour, 3 * Hour, 6 * Hour, 12 * Hour, Day, 2 * Day, 5 * Day, 10 * Day, 30 * Day, 100 * Day, 365 * Day
    ];

    /// <summary>Smallest round step of which at most "count" fit into the range.</summary>
    public static long TimeStep(long range, int count)
    {
        foreach (long step in TimeSteps)
            if (range / step <= count) return step;
        return range / Math.Max(1, count) + 1;
    }

    /// <summary>Time below the axis, with milliseconds only if the steps need them.</summary>
    public static string TimeLabel(long time, long step) => new DateTime(time).ToString(
        step >= Day ? "dd.MM.yyyy" : step >= Second ? "HH:mm:ss" : "HH:mm:ss,fff", CultureInfo.InvariantCulture);

    /// <summary>Round step (1, 2 or 5 with zeros) of which at most "count" fit into the range.</summary>
    public static double Step(double range, int count)
    {
        double raw = range / Math.Max(1, count);
        double power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double factor = raw / power;
        return power * (factor <= 1 ? 1 : factor <= 2 ? 2 : factor <= 5 ? 5 : 10);
    }

    /// <summary>Value beside the axis, with as many decimals as the step needs.</summary>
    public static string ValueLabel(double value, double step)
    {
        if (Math.Abs(value) < step / 1000) value = 0; // no "-0" from rounding
        if (Math.Abs(value) >= 1e7 || step < 1e-6) return value.ToString("G5", German);
        int decimals = Math.Max(0, (int)-Math.Floor(Math.Log10(step) + 1e-9));
        return value.ToString("F" + decimals, German);
    }

    /// <summary>Value at a cursor, without the decimals that a REAL does not really have.</summary>
    public static string Value(double? value, bool isBit) => value is not { } v ? "–"
        : isBit ? (v != 0 ? "TRUE" : "FALSE")
        : v == Math.Truncate(v) && Math.Abs(v) < 1e15 ? v.ToString("F0", German)
        : v.ToString("G7", German);

    public static string Duration(long ticks)
    {
        string sign = ticks < 0 ? "−" : "";
        var time = new TimeSpan(Math.Abs(ticks));
        return time.TotalMinutes < 1 ? sign + time.TotalSeconds.ToString("F3", German) + " s"
             : time.TotalDays < 1    ? sign + time.ToString(@"h\:mm\:ss\,fff", CultureInfo.InvariantCulture)
                                     : sign + time.ToString(@"d\ \T\.\ h\:mm\:ss\,fff", CultureInfo.InvariantCulture);
    }

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
}
