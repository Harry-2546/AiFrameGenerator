// The fullscreen crop of PresentCrop.hlsl, enlarged with FSR 1 edge-adaptive spatial upsampling (EASU)
// instead of bilinear filtering. The filter is AMD FidelityFX Super Resolution 1.0.2 (MIT licence, see
// FidelityFX/LICENSE.txt).
#define A_GPU 1
#define A_HLSL 1
#include "ffx_a.h"

Texture2D<float4> Source : register(t0);
Texture2D<uint> OccupiedBar : register(t1);
SamplerState LinearClamp : register(s0);

struct Mapping
{
    float4 Destination;
    float4 Source;
};

cbuffer Settings : register(b0)
{
    Mapping Preferred;
    Mapping Fallback;
    float2 InvSize;
    uint GuardEnabled;
    uint Padding;
};

// Gather centres are kept inside the cropped picture, so the bars around it do not darken its edges.
static float4 Inside;

#define FSR_EASU_F 1
AF4 FsrEasuRF(AF2 p) { return Source.GatherRed(LinearClamp, clamp(p, Inside.xy, Inside.zw)); }
AF4 FsrEasuGF(AF2 p) { return Source.GatherGreen(LinearClamp, clamp(p, Inside.xy, Inside.zw)); }
AF4 FsrEasuBF(AF2 p) { return Source.GatherBlue(LinearClamp, clamp(p, Inside.xy, Inside.zw)); }
#include "ffx_fsr1.h"

float4 main(float4 position : SV_Position) : SV_Target
{
    Mapping map = Preferred;
    if (GuardEnabled != 0 && OccupiedBar.Load(int3(0, 0, 0)) != 0) map = Fallback;
    float2 local = position.xy - map.Destination.xy;
    if (any(local < 0.0) || any(local >= map.Destination.zw)) return float4(0, 0, 0, 1);

    AU4 con0, con1, con2, con3;
    FsrEasuConOffset(con0, con1, con2, con3,
        map.Source.z, map.Source.w,                 // the cropped picture
        1.0 / InvSize.x, 1.0 / InvSize.y,           // the texture it is in
        map.Destination.z, map.Destination.w,       // the size it is shown at
        map.Source.x, map.Source.y);
    Inside = float4((map.Source.xy + 1.0) * InvSize, (map.Source.xy + map.Source.zw - 1.0) * InvSize);
    AF3 color;
    FsrEasuF(color, AU2(local), con0, con1, con2, con3);
    return float4(color, 1);
}
