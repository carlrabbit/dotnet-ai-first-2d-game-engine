// Instanced transparent effect quads, blended into a linear premultiplied layer that shares the
// opaque depth buffer. Register spaces follow the SDL_GPU convention.

struct Effect
{
    float4 Placement; // xy: projected origin in target pixels, zw: signed crop offset in sprite pixels
    float4 Basis;     // xy: target pixels per sprite +x, zw: target pixels per sprite +y
    float4 Atlas;     // xy: crop size, zw: atlas texel of the crop's top-left
    float4 Params;    // x: atlas layer, y: depth, z: opacity
};

StructuredBuffer<Effect> Effects : register(t0, space0);

cbuffer VertexFrame : register(b0, space1)
{
    float2 Viewport;
    float2 VertexPadding;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float2 Local : TEXCOORD0;
    nointerpolation float4 Atlas : TEXCOORD1;
    nointerpolation float4 Params : TEXCOORD2;
};

VertexOutput VSMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    static const float2 Corners[6] =
    {
        float2(0, 0), float2(1, 0), float2(0, 1),
        float2(0, 1), float2(1, 0), float2(1, 1),
    };
    Effect effect = Effects[instanceId];
    float2 local = Corners[vertexId] * effect.Atlas.xy;
    float2 relative = effect.Placement.zw + local;
    float2 pixel = effect.Placement.xy + relative.x * effect.Basis.xy + relative.y * effect.Basis.zw;

    VertexOutput output;
    output.Position = float4(pixel.x / Viewport.x * 2.0 - 1.0, 1.0 - pixel.y / Viewport.y * 2.0, 0.0, 1.0);
    output.Local = local;
    output.Atlas = effect.Atlas;
    output.Params = effect.Params;
    return output;
}

[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
Texture2DArray<float4> EffectPages : register(t0, space2);
[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
SamplerState EffectSampler : register(s0, space2);

cbuffer FragmentFrame : register(b0, space3)
{
    float2 InverseAtlasSize;
    float2 FragmentPadding;
};

struct FragmentOutput
{
    float4 Color : SV_Target0;
    float Depth : SV_Depth;
};

float3 ToLinear(float3 c)
{
    return select(c <= 0.04045, c / 12.92, pow((c + 0.055) / 1.055, 2.4));
}

FragmentOutput PSMain(VertexOutput input)
{
    float2 texel = clamp(floor(input.Local), float2(0, 0), input.Atlas.xy - 1.0);
    float3 uv = float3((input.Atlas.zw + texel + 0.5) * InverseAtlasSize, input.Params.x);
    float4 color = EffectPages.SampleLevel(EffectSampler, uv, 0);
    float alpha = color.a * input.Params.z;
    if (alpha <= 0.0)
    {
        discard;
    }

    // Straight sRGB in, premultiplied linear out; depth is written by the same path as opaque
    // samples so equal values compare equal, and the pipeline never stores it.
    FragmentOutput output;
    output.Color = float4(ToLinear(color.rgb) * alpha, alpha);
    output.Depth = input.Params.y;
    return output;
}
