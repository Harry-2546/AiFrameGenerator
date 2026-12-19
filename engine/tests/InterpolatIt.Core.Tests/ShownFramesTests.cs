using InterpolatIt.Core.Pipeline;

namespace InterpolatIt.Core.Tests;

public class ShownFramesTests
{
    private const double Period = 0.005;        // 200 Hz

    /// <summary>The rate at which the times follow each other.</summary>
    private static double Rate(List<double> times) => (times.Count - 1) / (times[^1] - times[0]);

    [Fact]
    public void On_the_main_display_every_present_is_counted_as_it_is_shown()
    {
        var frames = new ShownFrames();
        var times = new List<double>();
        for (uint i = 1; i <= 400; i++)
        {
            frames.Presented(i, planned: i, visible: true);
            if (i % 10 == 9) continue;                  // now and then a reading covers two presents
            Assert.Equal(i, frames.Read(i, 1000 + i, i * Period, Period, times));
        }
        Assert.Equal(400, times.Count);
        Assert.Equal(200, Rate(times), 6);
        Assert.True(frames.Span <= 2.001 * Period);
    }

    [Theory]
    [InlineData(152, 200)]      // measured on a 165 Hz display next to a 200 Hz one: 152 presents in one update
    [InlineData(40, 200)]
    [InlineData(150, 120)]      // a fixed output rate leaves refreshes without a new picture
    [InlineData(90, 100)]
    public void On_a_second_display_all_presents_of_an_update_are_counted(int batch, int fps)
    {
        var frames = new ShownFrames();
        var times = new List<double>();
        uint id = 0;
        long planned = 0;
        for (int update = 0; update < 5; update++)
        {
            for (int i = 0; i < batch; i++) frames.Presented(++id, planned = (long)Math.Floor(id * 200.0 / fps), visible: true);
            Assert.True(frames.IsNew(id));
            frames.Read(id, (uint)planned, planned * Period, Period, times);
            Assert.False(frames.IsNew(id));
        }
        Assert.Equal(4 * batch + 1, times.Count);       // nothing is known about what was shown before the first reading
        Assert.Equal(fps, Rate(times), 0.02 * fps);
        Assert.Equal(times.Order(), times);
        Assert.InRange(frames.Span, 0.9 * batch / fps, 1.1 * batch / fps);
    }

    [Fact]
    public void Of_two_presents_in_one_refresh_one_was_replaced()
    {
        var frames = new ShownFrames();
        var times = new List<double>();
        frames.Presented(1, 10, true);
        frames.Read(1, 10, 10 * Period, Period, times);
        frames.Presented(2, 11, true);
        frames.Presented(3, 11, true);
        frames.Read(3, 11, 11 * Period, Period, times);
        Assert.Equal([10 * Period, 11 * Period], times);
    }

    [Fact]
    public void Presents_behind_the_window_are_not_shown_frames_and_a_pause_does_not_count()
    {
        var frames = new ShownFrames();
        var times = new List<double>();
        frames.Presented(1, 10, visible: false);
        Assert.Equal(10, frames.Read(1, 10, 10 * Period, Period, times));
        Assert.Empty(times);
        frames.Presented(2, 11, visible: true);
        frames.Read(2, 11, 11 * Period, Period, times);
        frames.Presented(3, 811, visible: true);        // four seconds later
        frames.Read(3, 811, 811 * Period, Period, times);
        Assert.Equal([11 * Period, 811 * Period], times);
    }

    [Fact]
    public void Statistics_about_a_present_that_is_not_known_say_nothing()
    {
        var frames = new ShownFrames();
        var times = new List<double>();
        Assert.Null(frames.Read(77, 10, 1, Period, times));
        Assert.Empty(times);
    }

    [Theory]
    [InlineData(200, 165, 165)]     // Windows draws a slower second display at the rate of the fastest
    [InlineData(144, 60, 60)]
    [InlineData(200, 200, 200)]
    [InlineData(59.94, 59, 59.94)]  // Windows gives whole numbers
    [InlineData(23.976, 23, 23.976)]
    [InlineData(231, 240, 231)]     // a variable refresh rate below the set one
    [InlineData(200, 0, 200)]       // unknown
    public void A_window_shows_no_more_than_its_own_display(double measuredHz, int displayHz, double expected)
    {
        var stats = new EngineStats { RefreshHz = measuredHz, DisplayHz = displayHz, TargetFps = measuredHz };
        Assert.Equal(expected, stats.VisibleRefreshHz);
        Assert.Equal(expected, stats.VisibleTargetFps);
    }

    [Fact]
    public void A_fixed_rate_the_display_can_show_stays_the_target()
        => Assert.Equal(120, new EngineStats { RefreshHz = 200, DisplayHz = 165, TargetFps = 120 }.VisibleTargetFps);
}
