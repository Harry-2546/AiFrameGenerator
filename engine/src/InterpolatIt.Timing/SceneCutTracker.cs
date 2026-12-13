namespace InterpolatIt.Timing;

/// <summary>
/// Decides for each used frame whether a scene cut separates it from the frame used before, and keeps what that
/// takes: the tiles that play the video (<see cref="ActiveArea"/>) and how much its picture changed lately.
/// <para>
/// Two rules find a cut. <see cref="SceneCutDetector"/> finds two pictures that do not correlate. That misses a cut
/// between two shots of one set (the same wall behind other people): their brightness pictures are arranged alike
/// and correlate at about 0.5 to 0.85. Such a cut still shows as a sudden change of most of the video at once, many
/// times larger than the change between the frames before it, that no small shift or change of brightness explains.
/// (Measured on a music video in a browser window, 47 s with 24 cuts, all of one set: at the cuts 46 to 79 % of the
/// video's tiles changed strongly, by 21 to 60 levels on average and at least 9 times the usual change; between the
/// other frames at most 7 %, 4.2 levels and 2.8 times. The correlation rule alone found 8 of the cuts, and over the
/// whole window 1.)
/// </para>
/// </summary>
public sealed class SceneCutTracker
{
    /// <summary>A tile changed strongly above this (an 8-bit level is about 0.004).</summary>
    private const float Strong = 12f / 255f;

    /// <summary>At a cut at least this share of the video's tiles changes strongly (a third of the least seen at a cut
    /// of the music video, three times the most between its other frames; two close shots of people in the same
    /// places change less)...</summary>
    public const double CutShare = 0.20;

    /// <summary>...its brightness by this much on average...</summary>
    public const double CutChange = 8.0 / 255;

    /// <summary>...and by this many times the usual change of the frames just before (the median of the last
    /// <see cref="History"/>, so that up to three cuts among them do not raise it, while fast motion that starts
    /// suddenly raises it within a few frames).</summary>
    public const double Spike = 4;

    /// <summary>
    /// Unless the picture is the same one moved or brightened: a pan, a flash. (Measured on the music video: its
    /// cuts correlate at most 0.87 at any shift tried; its frames moved by 0.5 to 3.5 tiles with motion blur at
    /// least 0.97.)
    /// </summary>
    public const double SamePicture = 0.92;

    public const int History = 7;
    private const int MinimumHistory = 4;

    private readonly ActiveArea _area = new();
    private readonly double[] _recent = new double[History];
    private readonly double[] _sorted = new double[History];
    private int _recentCount, _recentNext;

    /// <summary>Forget everything (another size or another window).</summary>
    public void Clear()
    {
        _area.Clear();
        _recentCount = _recentNext = 0;
    }

    /// <summary>What the last call compared and found, for diagnostics.</summary>
    public CutCheck Last { get; private set; }

    public bool IsCut(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, int height)
    {
        bool[]? area = _area.Update(before, after, width, height);
        bool unrelated = SceneCutDetector.IsCut(before, after, width, height, area);

        double change = 0;
        int strong = 0, tiles = 0;
        for (int i = 0; i < width * height; i++)
        {
            if (area is not null && !area[i]) continue;
            float d = Math.Abs(before[i] - after[i]);
            change += d;
            if (d > Strong) strong++;
            tiles++;
        }
        change /= Math.Max(1, tiles);
        double share = (double)strong / Math.Max(1, tiles);
        double usual = Usual();

        bool sudden = _recentCount >= MinimumHistory && share >= CutShare && change >= CutChange
                      && change >= Spike * (usual + 1.0 / 255)
                      && !SceneCutDetector.LooksMoved(before, after, width, height, area, SamePicture);
        bool cut = unrelated || sudden;

        _recent[_recentNext] = change;
        _recentNext = (_recentNext + 1) % History;
        _recentCount = Math.Min(History, _recentCount + 1);
        Last = new CutCheck(cut, unrelated, sudden, tiles, share, change, usual);
        return cut;
    }

    /// <summary>The median change between the recent frames.</summary>
    private double Usual()
    {
        if (_recentCount == 0) return 0;
        Array.Copy(_recent, _sorted, _recentCount);
        Array.Sort(_sorted, 0, _recentCount);
        return _recentCount % 2 == 1
            ? _sorted[_recentCount / 2]
            : 0.5 * (_sorted[_recentCount / 2 - 1] + _sorted[_recentCount / 2]);
    }
}

/// <summary>One decision of <see cref="SceneCutTracker"/>: whether it found a cut, by which rule, over how many tiles,
/// the share of them that changed strongly, the mean change and the usual one before it.</summary>
public readonly record struct CutCheck(bool Cut, bool Unrelated, bool Sudden, int Tiles, double Share, double Change, double Usual);
