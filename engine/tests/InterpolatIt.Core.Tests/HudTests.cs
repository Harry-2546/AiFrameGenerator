using InterpolatIt.Core.Presentation;

namespace InterpolatIt.Core.Tests;

public class HudTests
{
    private static string Text(HudRun[][] lines) => string.Join("\n", lines.Select(line => string.Concat(line.Select(run => run.Text))));

    [Theory]
    [InlineData(23.976, 200, 199.6, true, "24 → 200 FPS")]
    [InlineData(59.94, 144, 143.8, true, "60 → 144 FPS")]
    [InlineData(24, 24, 24, false, "24 FPS")]           // no frames are added: nothing to compare
    [InlineData(0, 0, 0, true, "- → - FPS")]            // not known yet is not zero
    public void The_small_readout_shows_the_source_and_what_reaches_the_screen(double source, double target, double actual, bool generating, string expected)
        => Assert.Equal(expected, Text(Hud.CompactLine(source, target, actual, generating)));

    [Theory]
    [InlineData(200, 199, Hud.Green)]
    [InlineData(200, 185, Hud.Yellow)]
    [InlineData(200, 100, Hud.Red)]
    [InlineData(200, 0, Hud.Dim)]
    [InlineData(0, 60, Hud.Dim)]
    public void Its_colour_says_whether_the_target_is_met(double target, double actual, uint expected)
        => Assert.Equal(expected, Hud.CompactLine(24, target, actual, generating: true)[0][^1].Color);

    [Theory]
    [InlineData(HudCorner.TopLeft, true, 16, 16)]
    [InlineData(HudCorner.TopRight, true, 1920 - 156 - 16, 16)]
    [InlineData(HudCorner.BottomLeft, true, 16, 1080 - 30 - 16)]
    [InlineData(HudCorner.BottomRight, true, 1920 - 156 - 16, 1080 - 30 - 16)]
    [InlineData(HudCorner.TopLeft, false, 16, 48)]          // clear of a title bar
    [InlineData(HudCorner.BottomLeft, false, 16, 1080 - 30 - 16)]
    public void It_sits_in_the_chosen_corner(HudCorner corner, bool fullscreen, int x, int y)
        => Assert.Equal((x, y), Hud.Place(corner, 1920, 1080, 156, 30, scale: 2, fullscreen));

    [Fact]
    public void It_stays_inside_a_tiny_picture()
    {
        foreach (var corner in Enum.GetValues<HudCorner>())
        {
            var (x, y) = Hud.Place(corner, 160, 40, 156, 30, scale: 2, fullscreen: false);
            Assert.InRange(x, 0, 4);
            Assert.InRange(y, 0, 10);
        }
        Assert.Equal((0, 0), Hud.Place(HudCorner.BottomRight, 50, 20, 156, 30, scale: 2, fullscreen: false));
    }

    [Theory]
    [InlineData(96u, 1080, 2)]
    [InlineData(96u, 2160, 3)]
    [InlineData(144u, 1080, 3)]
    [InlineData(192u, 2160, 4)]
    [InlineData(384u, 2160, 6)]
    public void The_text_grows_with_the_display(uint dpi, int height, int expected) => Assert.Equal(expected, Hud.ScaleFor(dpi, height));
}
