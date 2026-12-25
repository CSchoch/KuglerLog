using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

public sealed class TraceScaleTests
{
    [Fact]
    public void Time_steps_are_round()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(2).Ticks, TraceScale.TimeStep(TimeSpan.FromMilliseconds(10).Ticks, 5));
        Assert.Equal(TimeSpan.FromMinutes(15).Ticks, TraceScale.TimeStep(TimeSpan.FromHours(2).Ticks, 8));
        Assert.True(TraceScale.TimeStep(TimeSpan.FromDays(100_000).Ticks, 5) > TimeSpan.FromDays(365).Ticks);
    }

    [Fact]
    public void Time_labels_show_what_the_step_needs()
    {
        long time = new DateTime(2026, 12, 24, 10, 20, 30, 456).Ticks;
        Assert.Equal("24.12.2026", TraceScale.TimeLabel(time, TimeSpan.TicksPerDay));
        Assert.Equal("10:20:30", TraceScale.TimeLabel(time, TimeSpan.TicksPerSecond));
        Assert.Equal("10:20:30,456", TraceScale.TimeLabel(time, TimeSpan.TicksPerMillisecond));
    }

    [Theory]
    [InlineData(10, 10, 1)]
    [InlineData(10, 6, 2)]
    [InlineData(10, 3, 5)]
    [InlineData(0.9, 1, 1)]
    [InlineData(300, 5, 100)]
    public void Value_steps_are_round(double range, int count, double step) => Assert.Equal(step, TraceScale.Step(range, count), 9);

    [Theory]
    [InlineData(12, 1, "12")]
    [InlineData(12.5, 0.5, "12,5")]
    [InlineData(-1e-17, 0.1, "0,0")]
    [InlineData(2e9, 5e8, "2E+09")]
    public void Value_labels_have_the_decimals_of_the_step(double value, double step, string text) =>
        Assert.Equal(text, TraceScale.ValueLabel(value, step));

    [Theory]
    [InlineData(null, false, "–")]
    [InlineData(1.0, true, "TRUE")]
    [InlineData(0.0, true, "FALSE")]
    [InlineData(4294967295.0, false, "4294967295")]
    [InlineData(12.3999996185303, false, "12,4")]
    public void Values_are_readable(double? value, bool isBit, string text) => Assert.Equal(text, TraceScale.Value(value, isBit));

    [Theory]
    [InlineData(15, "15,000 s")]
    [InlineData(-0.5, "−0,500 s")]
    [InlineData(3723.25, "1:02:03,250")]
    [InlineData(90000, "1 T. 1:00:00,000")]
    public void Durations_are_readable(double seconds, string text) =>
        Assert.Equal(text, TraceScale.Duration((long)(seconds * TimeSpan.TicksPerSecond)));
}
