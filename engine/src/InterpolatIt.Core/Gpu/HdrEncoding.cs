namespace InterpolatIt.Core.Gpu;

/// <summary>
/// How frames of an HDR video are kept: BT.2020 primaries with the PQ curve (SMPTE ST 2084) in 10 bits per channel,
/// which is what HDR10 video is made of. 1.0 is 10000 nits. Ten PQ bits hold 41 steps below 0.038 nits, where an 8-bit
/// sRGB picture with a white of 248 nits has black and nothing else, in as much memory as the 8-bit frames take.
/// The same formulas are in Shaders/HdrColor.hlsl.
/// </summary>
public static class HdrEncoding
{
    private const double M1 = 2610.0 / 16384, M2 = 2523.0 / 4096 * 128, C1 = 3424.0 / 4096, C2 = 2413.0 / 4096 * 32, C3 = 2392.0 / 4096 * 32;

    /// <summary>The largest code of a frame's channel.</summary>
    public const int MaxCode = 1023;

    /// <summary>Nits to the PQ code value 0..1.</summary>
    public static double PqEncode(double nits)
    {
        double y = Math.Pow(Math.Clamp(nits / 10000, 0, 1), M1);
        return Math.Pow((C1 + C2 * y) / (1 + C3 * y), M2);
    }

    /// <summary>A PQ code value 0..1 to nits.</summary>
    public static double PqDecode(double code)
    {
        double p = Math.Pow(Math.Clamp(code, 0, 1), 1 / M2);
        return 10000 * Math.Pow(Math.Max(p - C1, 0) / (C2 - C3 * p), 1 / M1);
    }
}
