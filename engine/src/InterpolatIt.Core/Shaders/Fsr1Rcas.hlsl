// FSR 1 robust contrast-adaptive sharpening (RCAS) of a whole picture, at its own size.
// The filter is AMD FidelityFX Super Resolution 1.0.2 (MIT licence, see FidelityFX/LICENSE.txt).
#define A_GPU 1
#define A_HLSL 1
#include "ffx_a.h"

Texture2D<float4> Source : register(t0);

cbuffer Settings : register(b0)
{
    float Sharpness;    // 0 = none, 1 = the strongest FSR allows, up to 2 = its change made twice as large
    int2 Last;          // the picture's last pixel
    float Padding;
};

#define FSR_RCAS_F 1
AF4 FsrRcasLoadF(ASU2 p) { return Source.Load(int3(clamp(p, int2(0, 0), Last), 0)); }
void FsrRcasInputF(inout AF1 r, inout AF1 g, inout AF1 b) {}
#include "ffx_fsr1.h"

float4 main(float4 position : SV_Position) : SV_Target
{
    AU4 con = AU4(asuint(min(Sharpness, 1.0)), 0, 0, 0);
    float4 color = float4(0, 0, 0, 1);
    FsrRcasF(color.r, color.g, color.b, AU2(position.xy), con);
    // Beyond FSR's own limit (its weights cannot grow further without dividing by zero) the change it made is
    // enlarged instead. That is outside what FSR is designed for: halos and noise grow with it.
    if (Sharpness > 1.0)
    {
        float3 original = FsrRcasLoadF(ASU2(position.xy)).rgb;
        color.rgb = saturate(original + (color.rgb - original) * Sharpness);
    }
    return color;
}
