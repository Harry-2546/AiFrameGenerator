namespace InterpolatIt.Timing;

/// <summary>
/// Decides whether a window on a display in HDR shows HDR video, from what each captured frame contains that an SDR
/// window cannot: pixels brighter than SDR white, and colours outside BT.709.
/// <para>
/// Brightness alone does not do: in 30 seconds of an HDR video on YouTube no pixel was above SDR white (248 nits),
/// and the shadows of exactly such scenes are what an 8-bit picture loses.
/// </para>
/// <para>
/// HDR video is recognised after several frames and kept for a long time after the last sign of it. A dark or grey
/// scene can do without either sign for a while, and changing over in the middle of it would be seen. SDR content that
/// follows in the same window looks the same either way.
/// </para>
/// </summary>
public sealed class HdrVideoDetector
{
    /// <summary>A frame is a sign of HDR when this share of its pixels is brighter than SDR white or outside BT.709.</summary>
    public const double MinimumShare = 0.0002;

    /// <summary>HDR video begins when this many of the last <see cref="Window"/> frames are such signs.</summary>
    public const int FramesNeeded = 6, Window = 10;

    /// <summary>HDR video ends this many seconds after the last such frame.</summary>
    public const double KeepSeconds = 60;

    private readonly bool[] _recent = new bool[Window];
    private int _next;
    private double _lastSign;

    /// <summary>The window shows HDR video.</summary>
    public bool IsHdrVideo { get; private set; }

    /// <summary>Takes the shares measured in a frame at <paramref name="time"/> (seconds); returns <see cref="IsHdrVideo"/>.</summary>
    public bool Observe(double brighter, double outside, double time)
    {
        bool sign = brighter + outside >= MinimumShare;
        _recent[_next] = sign;
        _next = (_next + 1) % Window;
        if (sign) _lastSign = time;
        if (!IsHdrVideo) IsHdrVideo = sign && _recent.Count(s => s) >= FramesNeeded;
        else if (time - _lastSign > KeepSeconds) Reset();
        return IsHdrVideo;
    }

    /// <summary>Forgets what was seen (the display is no longer in HDR).</summary>
    public void Reset()
    {
        Array.Clear(_recent);
        IsHdrVideo = false;
    }
}
