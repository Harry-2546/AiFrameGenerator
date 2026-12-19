// An HDR frame (see HdrColor.hlsl) into the overlay's 16-bit scRGB back buffer: the same absolute brightness again.
#include "HdrColor.hlsl"

Texture2D<float4> Source : register(t0);

float4 main(float4 position : SV_Position) : SV_Target
{
    return float4(FrameToScRgb(Source.Load(int3(position.xy, 0)).rgb), 1.0);
}
