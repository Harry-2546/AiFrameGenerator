// A captured 16-bit scRGB frame into the HDR frame format (see HdrColor.hlsl). Nothing is scaled or clipped except
// light beyond 10000 nits and colours outside BT.2020, which no HDR video has.
#include "HdrColor.hlsl"

Texture2D<float4> Source : register(t0);

float4 main(float4 position : SV_Position) : SV_Target
{
    return float4(ScRgbToFrame(Source.Load(int3(position.xy, 0)).rgb), 1.0);
}
