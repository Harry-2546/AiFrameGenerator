using InterpolatIt.Timing;

namespace InterpolatIt.Timing.Tests;

/// <summary>
/// A music video of one set in a browser window, at the tile size the app compares (48 x 20 tiles for a 3440 x 1392
/// window): the same wall and table in every shot, people in other places, framing and exposure from shot to shot.
/// The old check found almost none of its cuts; most of the window is the page around the player, and the shots
/// correlate well even within the player.
/// </summary>
public class SceneCutTrackerTests
{
    private const int W = 48, H = 20, PlayerLeft = 9, PlayerTop = 2, PlayerWidth = 31, PlayerHeight = 17;

    private sealed record Person(double X, double HeadY, double HeadRadius, float Hair, double BodyWidth, float Body, double Drift);

    /// <summary>A shot: the wall's brightness, the exposure, how close the camera is (1 = the whole table) and where it
    /// looks, and the people in it.</summary>
    private sealed record Shot(float Wall, float Gain, double Zoom, double CenterX, Person[] People);

    private static Shot NewShot(Random random)
    {
        var people = new Person[random.Next(1, 4)];
        for (int i = 0; i < people.Length; i++)
            people[i] = new Person(X: 3 + random.NextDouble() * (PlayerWidth - 6), HeadY: 4 + random.NextDouble() * 3,
                HeadRadius: 1.6 + random.NextDouble(), Hair: random.NextDouble() < 0.7 ? 0.08f + 0.1f * (float)random.NextDouble() : 0.6f,
                BodyWidth: 2.5 + 2 * random.NextDouble(), Body: 0.25f + 0.5f * (float)random.NextDouble(),
                Drift: (random.NextDouble() - 0.5) * 0.3);
        return new Shot(Wall: 0.36f + 0.12f * (float)random.NextDouble(), Gain: 0.85f + 0.3f * (float)random.NextDouble(),
            Zoom: 0.9 + 0.7 * random.NextDouble(), CenterX: PlayerWidth / 2.0 + (random.NextDouble() - 0.5) * 8, people);
    }

    private static float Soft(double distance, double radius) => (float)Math.Clamp(radius + 0.5 - distance, 0, 1);

    /// <summary>The brightness of the set at (<paramref name="x"/>, <paramref name="y"/>), in tiles of the player when
    /// the camera shows the whole table.</summary>
    private static float SetAt(Shot shot, double x, double y, int frame)
    {
        float v = shot.Wall + 0.05f * (float)(y / PlayerHeight) + 0.03f * (float)Math.Sin(x * 0.35);     // the wall
        if (y >= 13) v = 0.8f - 0.02f * (float)(y - 13);                                               // the table
        foreach (var p in shot.People)
        {
            double px = p.X + p.Drift * frame, bob = 0.15 * Math.Sin(frame * 0.4 + p.X);
            double headY = p.HeadY + bob;
            float body = Soft(Math.Sqrt(Math.Pow((x - px) / p.BodyWidth, 2) + Math.Pow((y - headY - 5.5) / 3.5, 2)) * 3, 3);
            if (y < 13 || body > 0) v += (p.Body - v) * body * (y < 13 ? 1 : 0.6f);
            float head = Soft(Math.Sqrt(Math.Pow(x - px, 2) + Math.Pow(y - headY, 2)), p.HeadRadius);
            v += (p.Hair - v) * head;
        }
        return Math.Clamp(v * shot.Gain, 0, 1);
    }

    /// <summary>The window: a still page (title, thumbnails, text) around the player. The camera has turned
    /// <paramref name="pan"/> tiles of the picture to the right, the last <paramref name="blur"/> of them during this
    /// frame.</summary>
    private static float[] Window(Shot shot, int frame, double pan = 0, double blur = 0, float brightness = 1)
    {
        var window = new float[W * H];
        var page = new Random(11);
        for (int i = 0; i < window.Length; i++) window[i] = 0.06f + (page.NextDouble() < 0.25 ? 0.45f * (float)page.NextDouble() : 0f);
        var grain = new Random(SceneCutDetectorTests.Seed(frame, (int)(shot.Wall * 1000)));
        for (int y = 0; y < PlayerHeight; y++)
            for (int x = 0; x < PlayerWidth; x++)
            {
                // motion blur: the picture averaged over the camera's move during the frame
                double sum = 0, sy = PlayerHeight / 2.0 + (y + 0.5 - PlayerHeight / 2.0) / shot.Zoom;
                for (int k = 0; k < 4; k++)
                    sum += SetAt(shot, shot.CenterX + (x + 0.5 - PlayerWidth / 2.0 + pan - blur * (k + 0.5) / 4) / shot.Zoom, sy, frame);
                float v = Math.Clamp((float)(sum / 4) * brightness, 0, 1);
                window[(PlayerTop + y) * W + PlayerLeft + x] = v + (float)(grain.NextDouble() - 0.5) * 2f / 255f;
            }
        return window;
    }

    [Fact]
    public void Cuts_between_shots_of_one_set_are_found()
    {
        int found = 0, foundByCorrelation = 0, falseCuts = 0;
        for (int clip = 1; clip <= 100; clip++)
        {
            var random = new Random(clip);
            var tracker = new SceneCutTracker();
            var shot = NewShot(random);
            int frame = 0;
            float[] before = Window(shot, frame);
            for (frame = 1; frame <= 30; frame++)
            {
                var next = Window(shot, frame);
                if (tracker.IsCut(before, next, W, H)) falseCuts++;
                before = next;
            }
            var other = Window(NewShot(random), frame);
            if (SceneCutDetector.IsCut(before, other, W, H)) foundByCorrelation++;
            if (tracker.IsCut(before, other, W, H)) found++;
        }
        Assert.Equal(0, falseCuts);
        Assert.True(found >= 95, $"{found} of 100 cuts found");
        Assert.True(foundByCorrelation < 50, $"the correlation over the window found {foundByCorrelation} of 100");     // why
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.5)]
    [InlineData(2.5)]
    [InlineData(3.5)]      // a whip pan: about a ninth of the player per frame
    public void A_pan_that_starts_suddenly_is_not_a_cut(double speed)
    {
        for (int clip = 1; clip <= 30; clip++)
        {
            var tracker = new SceneCutTracker();
            var shot = NewShot(new Random(clip));           // the camera pans along the wall, the table and the people
            float[] before = Window(shot, 0);
            double pan = 0;
            for (int frame = 1; frame <= 50; frame++)
            {
                double step = frame > 30 ? speed : 0;
                pan += step;
                var next = Window(shot, frame, pan, blur: step);
                Assert.False(tracker.IsCut(before, next, W, H), $"clip {clip}, frame {frame}: {tracker.Last}");
                before = next;
            }
        }
    }

    [Fact]
    public void A_flash_or_a_light_switched_on_is_not_a_cut()
    {
        for (int clip = 1; clip <= 30; clip++)
        {
            var tracker = new SceneCutTracker();
            var shot = NewShot(new Random(clip));
            float[] before = Window(shot, 0);
            for (int frame = 1; frame <= 40; frame++)
            {
                float brightness = frame == 25 ? 1.5f : frame >= 32 ? 1.35f : 1f;      // a flash, then the light goes on
                var next = Window(shot, frame, brightness: brightness);
                Assert.False(tracker.IsCut(before, next, W, H), $"clip {clip}, frame {frame}: {tracker.Last}");
                before = next;
            }
        }
    }

    [Fact]
    public void Quick_cuts_are_all_found()
    {
        // Shots of three frames each, as at the climax of a music video.
        int found = 0, cuts = 0;
        for (int clip = 1; clip <= 20; clip++)
        {
            var random = new Random(clip);
            var tracker = new SceneCutTracker();
            var shot = NewShot(random);
            float[] before = Window(shot, 0);
            for (int frame = 1; frame <= 60; frame++)
            {
                bool cut = frame > 30 && frame % 3 == 0;
                if (cut) shot = NewShot(random);
                var next = Window(shot, frame);
                bool detected = tracker.IsCut(before, next, W, H);
                if (cut) { cuts++; if (detected) found++; }
                else Assert.False(detected, $"clip {clip}, frame {frame}: {tracker.Last}");
                before = next;
            }
        }
        Assert.True(found >= 0.95 * cuts, $"{found} of {cuts} cuts found");
    }
}
