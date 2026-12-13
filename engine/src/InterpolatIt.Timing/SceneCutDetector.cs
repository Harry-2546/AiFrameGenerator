namespace InterpolatIt.Timing;

/// <summary>
/// Tells a scene cut from motion by comparing small brightness pictures of two frames (one value per tile, 0 to 1).
/// <para>
/// Black bars around the film are left out, because they are the same in every scene and make any two look alike.
/// What remains is compared by correlation, which also works in dark scenes. Small shifts are tried so that a fast
/// pan still matches. A cut between two similarly arranged dark scenes shows in the brightness instead.
/// </para>
/// <para>
/// In a window that shows more than the video (a browser page), only the tiles that play it are compared (see
/// <see cref="ActiveArea"/>): the rest stays the same at a cut and would make the two scenes look alike.
/// </para>
/// </summary>
public static class SceneCutDetector
{
    /// <summary>Correlation below this is a different scene.</summary>
    private const double Unrelated = 0.55;

    /// <summary>Correlation below this is a different scene if the brightness changed as well.</summary>
    private const double Doubtful = 0.75;

    /// <summary>Share of the light that moved or changed, above which the brightness counts as changed.</summary>
    private const double BrightnessChange = 0.30;

    /// <summary>Darker than about three 8-bit levels: a black bar.</summary>
    private const float Black = 0.012f;

    /// <summary>Brighter than this a tile may be clipped: a flash that burns out the highlights changes its brightness
    /// by less than the rest.</summary>
    private const float Clipped = 0.97f;

    /// <summary>Keeps compression noise in an (almost) uniform picture from looking like structure.</summary>
    private const double Noise = 4e-6;

    private const int ShiftX = 4, ShiftY = 2, MinimumTiles = 6;

    /// <param name="area">The tiles that play the video (see <see cref="ActiveArea"/>); empty for the whole picture.</param>
    public static bool IsCut(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, int height,
        ReadOnlySpan<bool> area = default)
    {
        if (!Measure(before, after, width, height, area, out var box, out double difference, out double light))
            return false;                                                               // (almost) black
        double needed = difference > BrightnessChange * light ? Doubtful : Unrelated;
        // Among many shifts one can fit two soft pictures by chance, while a real pan fits well.
        return !Fits(before, after, width, area, box, needed, Doubtful, skipClipped: false);
    }

    /// <summary>
    /// Whether <paramref name="after"/> is <paramref name="before"/> moved by a few tiles or made brighter or darker,
    /// so closely that the correlation reaches <paramref name="needed"/> (1 for the same picture). A cut between two
    /// different shots of one set can correlate well, but not this well. Tiles that may be clipped are left out.
    /// </summary>
    public static bool LooksMoved(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, int height,
        ReadOnlySpan<bool> area, double needed)
        => Measure(before, after, width, height, area, out var box, out _, out _)
           && Fits(before, after, width, area, box, needed, needed, skipClipped: true);

    /// <summary>The rectangle of tiles to compare (in the area and not black in both pictures), with how much
    /// the brightness changed in it. False when it is too small: an (almost) black picture.</summary>
    private static bool Measure(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, int height,
        ReadOnlySpan<bool> area, out (int Left, int Top, int Right, int Bottom) box, out double difference, out double light)
    {
        if (width <= 0 || height <= 0 || before.Length < width * height || after.Length < width * height
            || !area.IsEmpty && area.Length < width * height)
            throw new ArgumentException("The pictures do not have the given size.");

        int left = width, right = -1, top = height, bottom = -1;
        difference = light = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (!area.IsEmpty && !area[i]) continue;
                float a = before[i], b = after[i];
                difference += Math.Abs(a - b);
                light += a + b;
                if (Math.Max(a, b) <= Black) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        box = (left, top, right, bottom);
        return right - left + 1 >= MinimumTiles && bottom - top + 1 >= MinimumTiles;
    }

    /// <summary>Whether some shift of up to a few tiles makes the pictures correlate: unshifted at least
    /// <paramref name="first"/>, shifted at least <paramref name="shifted"/>. Ordinary motion passes at once.</summary>
    private static bool Fits(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width, ReadOnlySpan<bool> area,
        (int Left, int Top, int Right, int Bottom) box, double first, double shifted, bool skipClipped)
    {
        for (int distance = 0; distance <= ShiftX + ShiftY; distance++)
        {
            double needed = distance == 0 ? first : shifted;
            for (int dy = -Math.Min(distance, ShiftY); dy <= Math.Min(distance, ShiftY); dy++)
            {
                int dx = distance - Math.Abs(dy);
                if (dx > ShiftX) continue;
                if (Correlation(before, after, width, area, box, dx, dy, skipClipped) >= needed) return true;
                if (dx > 0 && Correlation(before, after, width, area, box, -dx, dy, skipClipped) >= needed) return true;
            }
        }
        return false;
    }

    private static double Correlation(ReadOnlySpan<float> before, ReadOnlySpan<float> after, int width,
        ReadOnlySpan<bool> area, (int Left, int Top, int Right, int Bottom) box, int dx, int dy, bool skipClipped)
    {
        int x0 = Math.Max(box.Left, box.Left - dx), x1 = Math.Min(box.Right, box.Right - dx);
        int y0 = Math.Max(box.Top, box.Top - dy), y1 = Math.Min(box.Bottom, box.Bottom - dy);
        if (x1 - x0 < 1 || y1 - y0 < 1) return -1;
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        int n = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int i = y * width + x, j = (y + dy) * width + x + dx;
                if (!area.IsEmpty && !(area[i] && area[j])) continue;
                double a = before[i], b = after[j];
                if (skipClipped && (a >= Clipped || b >= Clipped)) continue;
                sa += a; sb += b;
                saa += a * a; sbb += b * b; sab += a * b;
                n++;
            }
        if (n < 4) return -1;
        double va = Math.Max(0, saa / n - sa / n * (sa / n)), vb = Math.Max(0, sbb / n - sb / n * (sb / n));
        return (sab / n - sa / n * (sb / n) + Noise) / (Math.Sqrt(va * vb) + Noise);
    }
}
