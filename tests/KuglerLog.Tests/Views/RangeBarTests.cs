using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KuglerLog.Tests.Support;
using KuglerLog.Views;
using Xunit;

namespace KuglerLog.Tests.Views;

public sealed class RangeBarTests
{
    private static Task Test(Orientation orientation, Action<RangeBar> test) => Ui.Run(async () =>
    {
        // 236 pixels: 200 for the range and 18 for each arrow
        bool vertical = orientation == Orientation.Vertical;
        var bar = new RangeBar { Orientation = orientation, Width = vertical ? 18 : 236, Height = vertical ? 236 : 18 };
        var window = new Window { Content = bar, SizeToContent = SizeToContent.WidthAndHeight };
        window.Show();
        await Ui.Idle();
        test(bar);
        window.Close();
    });

    private static (double, double) Drag(RangeBar bar, double from, double to)
    {
        bar.BeginDrag(from);
        bar.DragTo(to);
        bar.EndDrag();
        return (Math.Round(bar.From, 3), Math.Round(bar.To, 3));
    }

    [Theory]
    [InlineData(Orientation.Horizontal)]
    [InlineData(Orientation.Vertical)]
    public Task Brackets_and_line_are_dragged(Orientation orientation) => Test(orientation, bar =>
    {
        int changes = 0;
        bar.Changed += (_, _) => changes++;
        Assert.Equal((0.25, 1), Drag(bar, 18, 68));
        Assert.Equal((0.25, 0.75), Drag(bar, 218, 168));
        Assert.Equal((0.35, 0.85), Drag(bar, 118, 138));
        Assert.Equal((0.5, 1), Drag(bar, 118, 500));      // not beyond the end
        Assert.Equal((0.5, 0.5), Drag(bar, 218, 20));     // brackets don't cross
        Assert.True(changes >= 5);
        bar.DragTo(100);                                  // no longer dragged
        Assert.Equal(0.5, bar.From, 3);
    });

    [Fact]
    public Task Arrows_and_free_places_move_the_part() => Test(Orientation.Horizontal, bar =>
    {
        bar.Show(0.4, 0.6);
        Assert.Equal((0.38, 0.58), Drag(bar, 5, 5));
        Assert.Equal((0.4, 0.6), Drag(bar, 230, 230));
        Assert.Equal((0.8, 1), Drag(bar, 210, 210));
    });

    [Fact]
    public Task Mouse_events_reach_the_bar() => Test(Orientation.Horizontal, bar =>
    {
        void Button(RoutedEvent mouse) => bar.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = mouse });
        void Move() => bar.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent });
        Move();
        Button(Mouse.MouseDownEvent);
        Move();
        Button(Mouse.MouseUpEvent);
        double from = bar.From;
        bar.DragTo(200);
        Assert.Equal(from, bar.From);
    });
}
