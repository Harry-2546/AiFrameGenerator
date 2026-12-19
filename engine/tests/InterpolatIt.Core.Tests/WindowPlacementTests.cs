using InterpolatIt.Core.Native;

namespace InterpolatIt.Core.Tests;

public class WindowPlacementTests
{
    private static RECT Rect(int left, int top, int width, int height) => new() { Left = left, Top = top, Right = left + width, Bottom = top + height };

    /// <summary>A 1080p display to the left of the main one, as it was measured: the window was 1237 pixels tall.</summary>
    private static readonly RECT Second = Rect(-1920, 130, 1920, 1032);

    [Fact]
    public void A_window_taller_than_the_screen_is_made_to_fit_it()
    {
        var placed = WindowPlacement.Centre(Second, 720, 1237);
        Assert.Equal(Second.Top, placed.Top);
        Assert.Equal(Second.Bottom, placed.Bottom);
        Assert.Equal(720, placed.Width);
        Assert.Equal(-1920 + 600, placed.Left);
    }

    [Fact]
    public void A_window_that_fits_is_centred_at_its_own_size()
    {
        var placed = WindowPlacement.Centre(Second, 720, 900);
        Assert.Equal((-1320, 196, 720, 900), (placed.Left, placed.Top, placed.Width, placed.Height));
    }

    [Theory]
    [InlineData(28, 1237, 130)]      // the title bar 102 pixels above the screen; taller than the screen: the top counts
    [InlineData(100, 900, 130)]
    [InlineData(400, 900, 262)]      // out of the bottom: up until it fits
    [InlineData(200, 900, 200)]      // inside already
    public void A_window_that_sticks_out_is_moved_back(int top, int height, int expected)
    {
        var moved = WindowPlacement.Inside(Second, Rect(-1320, top, 720, height));
        Assert.Equal((-1320, expected, 720, height), (moved.Left, moved.Top, moved.Width, moved.Height));
    }

    [Fact]
    public void Sideways_too()
    {
        Assert.Equal(-1920, WindowPlacement.Inside(Second, Rect(-2000, 200, 720, 500)).Left);
        Assert.Equal(-720, WindowPlacement.Inside(Second, Rect(-300, 200, 720, 500)).Left);
        Assert.Equal(-1920, WindowPlacement.Inside(Second, Rect(-1500, 200, 2400, 500)).Left);
    }

    [Theory]
    [InlineData(-1320, 28, false)]       // as reported: above the top edge
    [InlineData(-1320, 130, true)]
    [InlineData(-1320, 125, true)]       // a few pixels do not matter
    [InlineData(-1320, 1150, false)]     // below the taskbar
    [InlineData(-60, 200, false)]        // a strip of 60 pixels is hard to hit
    [InlineData(-200, 200, true)]        // half outside, as a user may leave it
    public void The_title_bar_has_to_be_within_reach(int left, int top, bool expected)
        => Assert.Equal(expected, WindowPlacement.TitleBarReachable(Second, Rect(left, top, 720, 1237), titleBar: 31));
}
