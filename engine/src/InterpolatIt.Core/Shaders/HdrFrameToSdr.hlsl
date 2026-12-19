// An HDR frame (see HdrColor.hlsl) as an 8-bit sRGB picture, for recordings: SDR white becomes 1.0, brighter values
// and colours outside sRGB are clipped (as HdrToSdr.hlsl does for an HDR desktop).
#include "HdrColor.hlsl"

Texture2D<float4> Source : register(t0);

cbuffer Settings : register(b0)
{
    float Scale;        // 80 / SDR white
    float3 Padding;
};

float4 main(float4 position : SV_Position) : SV_Target
{
    return float4(LinearToSrgb(saturate(FrameToScRgb(Source.Load(int3(position.xy, 0)).rgb) * Scale)), 1.0);
}
