namespace InterpolatIt.Timing;

/// <summary>
/// Finds the tiles of a captured window that play the video: those that changed in a fair share of the recent frames.
/// <para>
/// A browser window shows the page around the player (title, recommendations, comments). That part does not change
/// at a cut, and compared as well, it makes two different scenes look alike. A page that stands still keeps exactly
/// the same pixels, while a decoded video changes a little in most frames. The mouse pointer, a hover effect or a
/// thumbnail that plays for a moment changes a tile now and then, which is not enough: one such change used to
/// stretch a rectangle around the player over the whole window.
/// </para>
/// </summary>
public sealed class ActiveArea
{
    /// <summary>A tile changed when its brightness moved by more than half an 8-bit level.</summary>
    private const float Changed = 0.5f / 255f;

    /// <summary>Weight of the newest frame in the running share of changes: a memory of about 10 s of film.</summary>
    private const double Rate = 1.0 / 240;

    /// <summary>A tile plays the video when it changed in at least this share of the recent frames.</summary>
    public const double InUse = 0.05;

    /// <summary>Until this many frames were compared, the whole picture is used.</summary>
    public const int WarmUp = 12;

    /// <summary>Fewer tiles in use than this say too little (a paused video): the whole picture is used.</summary>
    public const int MinimumTiles = 24;

    private double[] _share = [];
    private bool[] _inUse = [];
    private double _startWeight = 1;
    private int _compared;

    /// <summary>Forget what was in use (another size or another window).</summary>
    public void Clear()
    {
        Array.Clear(_share);
        _startWeight = 1;
        _compared = 0;
    }

    /// <summary>
    /// Notes the tiles that changed from <paramref name="before"/> to <paramref name="after"/> and returns which tiles
    /// play the video (true), this change included. Null means the whole picture: not enough is known yet, or too
    /// little changes to tell. The array is reused by the next call.
    /// </summary>
    public bool[]? Update(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, int height)
    {
        int n = width * height;
        if (before.Length < n || after.Length < n) throw new ArgumentException("The pictures do not have the given size.");
        if (_share.Length != n)
        {
            _share = new double[n];
            _inUse = new bool[n];
            Clear();
        }
        _compared++;
        // While the running share is young it still holds the zeros it started from: compare against what it has seen.
        _startWeight *= 1 - Rate;
        double needed = InUse * (1 - _startWeight);
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            _share[i] = (1 - Rate) * _share[i] + (Math.Abs(before[i] - after[i]) > Changed ? Rate : 0);
            _inUse[i] = _share[i] >= needed;
            if (_inUse[i]) count++;
        }
        return _compared < WarmUp || count < MinimumTiles ? null : _inUse;
    }
}
