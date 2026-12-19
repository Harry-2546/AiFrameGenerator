// How frames of an HDR video are kept: as HDR10 does it, BT.2020 primaries with the PQ curve (SMPTE ST 2084),
// 1.0 = 10000 nits. Windows composes a display in HDR in scRGB: linear light, BT.709 primaries, 1.0 = 80 nits,
// with negative values for colours outside BT.709. The same formulas are in Gpu/HdrEncoding.cs.

static const float3x3 Bt709ToBt2020 = float3x3(
    0.627403896, 0.329283038, 0.043313066,
    0.069097289, 0.919540395, 0.011362316,
    0.016391439, 0.088013308, 0.895595253);

static const float3x3 Bt2020ToBt709 = float3x3(
    1.660491002, -0.587641139, -0.072849863,
    -0.124550475, 1.132899897, -0.008349422,
    -0.018150763, -0.100578898, 1.118729661);

static const float PqM1 = 0.1593017578125, PqM2 = 78.84375, PqC1 = 0.8359375, PqC2 = 18.8515625, PqC3 = 18.6875;

float3 PqEncode(float3 nits)
{
    float3 y = pow(saturate(nits / 10000.0), PqM1);
    return pow((PqC1 + PqC2 * y) / (1.0 + PqC3 * y), PqM2);
}

float3 PqDecode(float3 code)
{
    float3 p = pow(saturate(code), 1.0 / PqM2);
    return 10000.0 * pow(max(p - PqC1, 0.0) / (PqC2 - PqC3 * p), 1.0 / PqM1);
}

float3 ScRgbToFrame(float3 scRgb) { return PqEncode(max(mul(Bt709ToBt2020, scRgb), 0.0) * 80.0); }
float3 FrameToScRgb(float3 frame) { return mul(Bt2020ToBt709, PqDecode(frame)) / 80.0; }

float3 LinearToSrgb(float3 v)
{
    float3 low = v * 12.92;
    float3 high = 1.055 * pow(abs(v), 1.0 / 2.4) - 0.055;
    return v <= 0.0031308 ? low : high;
}

// The picture as an SDR display would show it, with SDR white (in nits) at 1.0. Nothing is cut off at the bright end:
// above 0.75 the curve bends, so that detail in highlights stays visible below 1.0.
float3 FrameToSdrLook(float3 frame, float sdrWhite)
{
    float3 v = LinearToSrgb(max(FrameToScRgb(frame), 0.0) * (80.0 / sdrWhite));
    float3 over = max(v - 0.75, 0.0);
    return min(v, 0.75) + 0.25 * over / (over + 0.25);
}
