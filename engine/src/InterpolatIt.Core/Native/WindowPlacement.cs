namespace InterpolatIt.Core.Native;

/// <summary>Where a window goes so that it can be used: its title bar has to be on the screen. All in physical pixels.</summary>
public static class WindowPlacement
{
    /// <summary>A window of the given size in the middle of a work area, made smaller where it would not fit.</summary>
    public static RECT Centre(RECT work, int width, int height)
    {
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        int left = work.Left + (work.Width - width) / 2, top = work.Top + (work.Height - height) / 2;
        return new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    /// <summary>
    /// A window that sticks out of a work area, moved back into it. When it is larger than the area, its top left
    /// corner is what counts: without the title bar a window can be neither moved nor closed.
    /// </summary>
    public static RECT Inside(RECT work, RECT window)
    {
        int left = Math.Max(work.Left, Math.Min(window.Left, work.Right - window.Width));
        int top = Math.Max(work.Top, Math.Min(window.Top, work.Bottom - window.Height));
        return new RECT { Left = left, Top = top, Right = left + window.Width, Bottom = top + window.Height };
    }

    /// <summary>The title bar (the top <paramref name="titleBar"/> pixels) is in the work area, with enough of its
    /// width to take hold of.</summary>
    public static bool TitleBarReachable(RECT work, RECT window, int titleBar)
        => window.Top >= work.Top - titleBar / 4 && window.Top + titleBar <= work.Bottom
           && Math.Min(window.Right, work.Right) - Math.Max(window.Left, work.Left) >= Math.Min(4 * titleBar, window.Width);
}
