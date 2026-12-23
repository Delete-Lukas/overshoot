using Overshoot.App.ViewModels;

namespace Overshoot.Tests;

public class TimeViewportTests
{
    private static TimeViewport Open(double duration)
    {
        var view = new TimeViewport();
        view.Open(duration);
        return view;
    }

    [Fact]
    public void Zoom_keeps_the_time_under_the_mouse_in_place()
    {
        TimeViewport view = Open(100);
        view.Zoom(0.5, 20);
        Assert.Equal(10, view.Start, 9);
        Assert.Equal(60, view.End, 9);
    }

    [Fact]
    public void View_never_leaves_the_flight()
    {
        TimeViewport view = Open(100);
        view.SetRange(40, 60);
        view.Pan(-1000);
        Assert.Equal((0, 20), (view.Start, view.End));
        view.Pan(1000);
        Assert.Equal((80, 100), (view.Start, view.End));
        view.Zoom(1000, 90);
        Assert.Equal((0, 100), (view.Start, view.End));
    }

    [Fact]
    public void Zoom_stops_at_the_smallest_span()
    {
        TimeViewport view = Open(100);
        for (int i = 0; i < 100; i++)
            view.Zoom(0.5, 50);
        Assert.Equal(TimeViewport.SmallestSpan, view.Span, 9);
    }

    [Fact]
    public void Selection_works_in_both_directions_and_stays_inside_the_flight()
    {
        TimeViewport view = Open(10);
        view.Select(8, 3);
        Assert.Equal((3, 8), view.Selection);
        view.Select(5, 99);
        Assert.Equal((5, 10), view.Selection);
        view.Select(4, 4);
        Assert.Null(view.Selection);
    }
}
