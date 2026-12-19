namespace InterpolatIt.Timing.Tests;

public sealed class HdrVideoDetectorTests
{
    private const double Frame = 1.0 / 24;

    private static double Feed(HdrVideoDetector detector, double from, int frames, double brighter, double outside)
    {
        for (int i = 0; i < frames; i++) detector.Observe(brighter, outside, from + i * Frame);
        return from + frames * Frame;
    }

    [Theory]
    [InlineData(0.01, 0)]           // highlights above SDR white
    [InlineData(0, 0.001)]          // no highlight, but colours no SDR window has
    public void Hdr_video_is_recognised_within_half_a_second(double brighter, double outside)
    {
        var detector = new HdrVideoDetector();
        double time = Feed(detector, 0, HdrVideoDetector.FramesNeeded - 1, brighter, outside);
        Assert.False(detector.IsHdrVideo);
        Feed(detector, time, 1, brighter, outside);
        Assert.True(detector.IsHdrVideo);
        Assert.True(HdrVideoDetector.FramesNeeded * Frame < 0.5);
    }

    [Fact]
    public void Sdr_content_and_single_odd_frames_stay_sdr()
    {
        var detector = new HdrVideoDetector();
        double time = 0;
        for (int second = 0; second < 120; second++)
        {
            time = Feed(detector, time, 22, 0, 0.00001);
            time = Feed(detector, time, 2, 0.02, 0);         // a flash of something
            Assert.False(detector.IsHdrVideo);
        }
    }

    [Fact]
    public void A_dark_scene_without_any_sign_stays_hdr()
    {
        var detector = new HdrVideoDetector();
        double time = Feed(detector, 0, 24, 0.01, 0);
        time = Feed(detector, time, (int)(24 * (HdrVideoDetector.KeepSeconds - 5)), 0, 0);
        Assert.True(detector.IsHdrVideo);
        time = Feed(detector, time, 1, 0, 0.001);            // one sign, and the time starts again
        Feed(detector, time, (int)(24 * (HdrVideoDetector.KeepSeconds - 5)), 0, 0);
        Assert.True(detector.IsHdrVideo);
    }

    [Fact]
    public void Sdr_content_that_follows_goes_back_to_sdr_and_stays_there()
    {
        var detector = new HdrVideoDetector();
        double time = Feed(detector, 0, 24, 0.01, 0.01);
        time = Feed(detector, time, (int)(24 * (HdrVideoDetector.KeepSeconds + 1)), 0, 0);
        Assert.False(detector.IsHdrVideo);
        time = Feed(detector, time, 2, 0.02, 0);
        Assert.False(detector.IsHdrVideo);
        Feed(detector, time, HdrVideoDetector.FramesNeeded, 0.02, 0);
        Assert.True(detector.IsHdrVideo);
    }

    [Fact]
    public void A_display_that_leaves_hdr_starts_anew()
    {
        var detector = new HdrVideoDetector();
        Feed(detector, 0, 24, 0.01, 0);
        detector.Reset();
        Assert.False(detector.IsHdrVideo);
    }
}
