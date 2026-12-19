// Is there HDR content in a captured scRGB frame? Counts, over a grid of its pixels, those that an SDR window cannot
// contain: brighter than SDR white, or with a colour outside BT.709 (a negative channel).
Texture2D<float4> Source : register(t0);
RWTexture2D<uint> Counts : register(u0);    // [0] brighter, [1] outside BT.709, [2] pixels looked at

cbuffer Settings : register(b0)
{
    uint2 Size;         // the picture
    uint2 Offset;       // of the grid, different from frame to frame
    uint Step;          // pixels between two grid points
    float Bright;       // scRGB value above which a channel is brighter than SDR white
    float OutsideFloor; // a channel below -(floor + share x brightest channel) is outside BT.709
    float OutsideShare;
};

groupshared uint Brighter[64], Outside[64], Seen[64];

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex)
{
    uint2 p = id.xy * Step + Offset;
    bool inside = all(p < Size);
    float3 c = inside ? Source.Load(int3(p, 0)).rgb : 0.0;
    float most = max(c.r, max(c.g, c.b)), least = min(c.r, min(c.g, c.b));
    Brighter[lane] = inside && most > Bright ? 1 : 0;
    Outside[lane] = inside && least < -(OutsideFloor + OutsideShare * max(most, 0.0)) ? 1 : 0;
    Seen[lane] = inside ? 1 : 0;
    GroupMemoryBarrierWithGroupSync();
    if (lane != 0) return;
    uint3 sum = 0;
    for (uint i = 0; i < 64; i++) sum += uint3(Brighter[i], Outside[i], Seen[i]);
    if (sum.x != 0) InterlockedAdd(Counts[uint2(0, 0)], sum.x);
    if (sum.y != 0) InterlockedAdd(Counts[uint2(1, 0)], sum.y);
    InterlockedAdd(Counts[uint2(2, 0)], sum.z);
}
