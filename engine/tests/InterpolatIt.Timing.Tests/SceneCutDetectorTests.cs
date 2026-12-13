using InterpolatIt.Timing;

namespace InterpolatIt.Timing.Tests;

public class SceneCutDetectorTests
{
    private const int Width = 60, Height = 24;

    /// <summary>A film picture between two black side bars, made of soft shapes that depend on the scene.</summary>
    private static float[] Scene(int scene, float brightness, float shift = 0)
    {
        var random = new Random(scene);
        var waves = Enumerable.Range(0, 8).Select(_ => (Fx: 0.8 * random.NextDouble() - 0.4, Fy: 0.8 * random.NextDouble() - 0.4, P: 6.3 * random.NextDouble())).ToArray();
        var picture = new float[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 11; x < 49; x++)
                picture[y * Width + x] = brightness * (float)(1 + waves.Average(w => Math.Sin((x - shift) * w.Fx + y * w.Fy + w.P)));
        return picture;
    }

    [Theory]
    [InlineData(0.4f)]
    [InlineData(0.05f)]     // a night scene
    [InlineData(0.03f)]
    public void A_cut_is_found_in_bright_and_dark_scenes_with_side_bars(float brightness)
    {
        // Two random soft pictures can resemble each other by chance, so a few of the pairs may pass as one scene.
        int found = Enumerable.Range(1, 400).Count(scene => SceneCutDetector.IsCut(Scene(scene, brightness), Scene(scene + 1, brightness), Width, Height));
        Assert.True(found >= 380, $"{found} of 400 cuts found");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1.5f)]
    [InlineData(4f)]        // a whip pan: 64 pixels of the inference picture between two frames
    public void Motion_is_not_a_cut(float shift)
    {
        for (int scene = 1; scene < 200; scene++)
            Assert.False(SceneCutDetector.IsCut(Scene(scene, 0.05f), Scene(scene, 0.05f, shift), Width, Height), $"scene {scene}");
    }

    [Fact]
    public void A_flash_or_fade_of_the_same_scene_is_not_a_cut()
    {
        Assert.False(SceneCutDetector.IsCut(Scene(3, 0.05f), Scene(3, 0.3f), Width, Height));
        Assert.False(SceneCutDetector.IsCut(Scene(3, 0.05f), Scene(3, 0.02f), Width, Height));
    }

    [Fact]
    public void Black_pictures_are_not_a_cut()
        => Assert.False(SceneCutDetector.IsCut(new float[Width * Height], new float[Width * Height], Width, Height));

    // A browser window: a still page (dark grey with text and thumbnails) around a player that shows the film.
    private const int PageWidth = 107, PageHeight = 43, PlayerLeft = 6, PlayerTop = 3;

    private static float[] Page(int scene, float shift, int frame)
    {
        var page = new float[PageWidth * PageHeight];
        var still = new Random(7);
        for (int i = 0; i < page.Length; i++) page[i] = 0.06f + (still.NextDouble() < 0.3 ? 0.5f * (float)still.NextDouble() : 0f);
        var film = Scene(scene, 0.3f, shift);
        var grain = new Random(Seed(frame, scene));
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                page[(PlayerTop + y) * PageWidth + PlayerLeft + x] = film[y * Width + x] + (float)(grain.NextDouble() - 0.5) * 2f / 255f;
        return page;
    }

    [Fact]
    public void A_cut_in_a_browser_page_is_found_when_only_the_player_is_compared()
    {
        int found = 0, foundOnWholePage = 0, falseCuts = 0;
        for (int scene = 1; scene <= 100; scene++)
        {
            var area = new ActiveArea();
            int frame = 0;
            float[] before = Page(scene, 0, frame);
            for (; frame < 30; frame++)          // the camera pans slowly before the cut
            {
                var next = Page(scene, 0.3f * (frame + 1), frame + 1);
                if (SceneCutDetector.IsCut(before, next, PageWidth, PageHeight, area.Update(before, next, PageWidth, PageHeight))) falseCuts++;
                before = next;
            }
            var cut = Page(scene + 1, 0, frame + 1);
            if (SceneCutDetector.IsCut(before, cut, PageWidth, PageHeight, area.Update(before, cut, PageWidth, PageHeight))) found++;
            if (SceneCutDetector.IsCut(before, cut, PageWidth, PageHeight)) foundOnWholePage++;
        }
        Assert.Equal(0, falseCuts);
        Assert.True(found >= 95, $"{found} of 100 cuts found");
        Assert.True(foundOnWholePage < 50, $"the still page hid only {100 - foundOnWholePage} of 100 cuts");  // why the area is needed
    }

    /// <summary>A seed for each frame whose noise does not follow the one before (nearby seeds give related
    /// sequences).</summary>
    internal static int Seed(int a, int b)
    {
        uint h = unchecked((uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u);
        h ^= h >> 15; h = unchecked(h * 0x2C1B3C6Du); h ^= h >> 12; h = unchecked(h * 0x297A2D39u); h ^= h >> 15;
        return (int)(h & 0x7FFFFFFF);
    }

    private static bool IsPlayer(int i)
        => i % PageWidth - PlayerLeft is >= 0 and < Width && i / PageWidth - PlayerTop is >= 0 and < Height;

    /// <summary>The page is out, the picture between the side bars is in. (The bars may be either: black bars
    /// that stand still are left out, these carry a little noise.)</summary>
    private static void AssertIsThePicture(bool[] found)
    {
        for (int i = 0; i < found.Length; i++)
        {
            bool picture = IsPlayer(i) && i % PageWidth - PlayerLeft is >= 11 and < 49;
            if (!IsPlayer(i)) Assert.False(found[i], $"page tile {i % PageWidth},{i / PageWidth} is in use");
            else if (picture) Assert.True(found[i], $"picture tile {i % PageWidth},{i / PageWidth} is not in use");
        }
    }

    [Fact]
    public void The_active_area_is_the_player_and_waits_until_it_is_known()
    {
        var area = new ActiveArea();
        float[] before = Page(1, 0, 0);
        bool[]? found = null;
        for (int frame = 0; frame < 2 * ActiveArea.WarmUp; frame++)
        {
            var next = Page(1, 0.3f * (frame + 1), frame + 1);
            found = area.Update(before, next, PageWidth, PageHeight);
            if (frame < ActiveArea.WarmUp - 1) Assert.Null(found);
            else Assert.NotNull(found);
            before = next;
        }
        AssertIsThePicture(found!);
    }

    [Fact]
    public void A_page_tile_that_changes_now_and_then_does_not_join_the_area()
    {
        // A hover effect far from the player: it once stretched a rectangle around the player over the whole window.
        var area = new ActiveArea();
        float[] before = Page(1, 0, 0);
        bool[]? found = null;
        for (int frame = 0; frame < 300; frame++)
        {
            var next = Page(1, 0.3f * (frame + 1), frame + 1);
            if (frame % 100 == 50) next[(PageHeight - 2) * PageWidth + PageWidth - 3] += 0.3f;     // pointer over a thumbnail
            found = area.Update(before, next, PageWidth, PageHeight);
            before = next;
        }
        Assert.NotNull(found);
        AssertIsThePicture(found);
    }

    [Fact]
    public void A_paused_video_leaves_the_whole_picture()
    {
        var area = new ActiveArea();
        float[] before = Page(1, 0, 0);
        for (int frame = 0; frame < 100; frame++)
        {
            var next = Page(1, 0.3f * (frame + 1), frame + 1);
            area.Update(before, next, PageWidth, PageHeight);
            before = next;
        }
        bool[]? found = null;
        for (int i = 0; i < 1000; i++) found = area.Update(before, before, PageWidth, PageHeight);
        Assert.Null(found);
    }
}
