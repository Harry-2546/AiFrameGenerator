namespace InterpolatIt.Core.Pipeline;

/// <summary>
/// Works out from DXGI frame statistics which of the overlay's presents reached the screen, and when. The statistics
/// describe only the newest present shown; they are read once per refresh, and what has been shown since the last
/// reading follows from how far their two counters moved on.
/// <para>
/// On the main display that is one present at a time, now and then two. For a second display Windows updates them only
/// every few tenths of a second, by 150 presents and more at once. All of them count: with at most 16 per reading the
/// shown rate of a window there came out as 40 to 140 FPS when it was 200.
/// </para>
/// </summary>
internal sealed class ShownFrames
{
    /// <summary>The latest presents, each at its number modulo the size: more than one update covers.</summary>
    private readonly (uint Id, long Planned, bool Visible)[] _presents = new (uint, long, bool)[512];
    private uint _count, _refresh;
    private double _lastAt = double.NegativeInfinity;

    /// <summary>Seconds of presents that the latest updates covered at once (the longest, fading).</summary>
    public double Span { get; private set; }

    /// <summary>Notes a present: its number, the refresh it is due at, and whether the overlay was visible.</summary>
    public void Presented(uint id, long planned, bool visible) => _presents[id % _presents.Length] = (id, planned, visible);

    /// <summary>Whether the statistics describe another present than at the last <see cref="Read"/>.</summary>
    public bool IsNew(uint presentCount) => presentCount != _count;

    /// <summary>
    /// Adds the times at which presents were shown since the last reading to <paramref name="times"/>, oldest first.
    /// </summary>
    /// <param name="presentCount">Number of the newest present shown.</param>
    /// <param name="presentRefresh">The display's refresh counter when it was shown.</param>
    /// <param name="shownAt">The time of that refresh.</param>
    /// <param name="period">Seconds per refresh.</param>
    /// <returns>The refresh the newest present was planned for, or null when it is not known.</returns>
    public long? Read(uint presentCount, uint presentRefresh, double shownAt, double period, List<double> times)
    {
        // As many as both counters moved on were shown (two presents and one refresh: one of them was replaced).
        uint presents = presentCount - _count, refreshes = presentRefresh - _refresh;
        int shown = _count == 0 ? 1 : (int)Math.Min(Math.Min(presents, refreshes), (uint)_presents.Length);
        _count = presentCount;
        _refresh = presentRefresh;
        var newest = _presents[presentCount % _presents.Length];
        if (presentCount == 0 || newest.Id != presentCount) return null;
        double span = 0;
        for (int back = shown - 1; back >= 0; back--)
        {
            uint id = presentCount - (uint)back;
            var present = _presents[id % _presents.Length];
            if (id == 0 || present.Id != id) continue;
            // As far apart as they were planned: at 120 FPS on a 200 Hz display not every refresh has a new picture.
            double before = (newest.Planned - present.Planned) * period;
            span = Math.Max(span, before + period);
            if (!present.Visible || shownAt - before - _lastAt <= 0.5 * period) continue;
            _lastAt = shownAt - before;
            times.Add(_lastAt);
        }
        Span = Math.Max(span, 0.9 * Span);
        return newest.Planned;
    }
}
