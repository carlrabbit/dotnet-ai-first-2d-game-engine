// Instanced, depth-composed sprite quads. Register spaces follow the SDL_GPU convention:
// vertex resources space0, vertex uniforms space1, fragment resources space2, fragment uniforms space3.

struct Sprite
{
    float4 Placement; // xy: projected origin in target pixels, zw: signed crop offset in sprite pixels
    float4 Basis;     // xy: target pixels per sprite +x, zw: target pixels per sprite +y
    float4 Atlas;     // xy: crop size, zw: atlas texel of the crop's top-left
    float4 Depth;     // x: atlas layer, y: depth at q = 0, z: depth per q step, w: 1 when registered
    float4 Recolor;   // xy: material atlas texel of the crop, z: its layer or -1, w: palette offset
};

StructuredBuffer<Sprite> Sprites : register(t0, space0);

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
    nointerpolation float4 Depth : TEXCOORD2;
    nointerpolation float4 Recolor : TEXCOORD3;
    nointerpolation float2 Crop : TEXCOORD4;
};

VertexOutput VSMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    static const float2 Corners[6] =
    {
        float2(0, 0), float2(1, 0), float2(0, 1),
        float2(0, 1), float2(1, 0), float2(1, 1),
    };
    Sprite sprite = Sprites[instanceId];
    // A registered quad is widened by one target pixel: the fragment stage alone decides its coverage.
    float margin = sprite.Depth.w > 0.5 ? 1.0 / sprite.Basis.x : 0.0;
    float2 local = Corners[vertexId] * (sprite.Atlas.xy + 2.0 * margin) - margin;
    float2 relative = sprite.Placement.zw + local;
    float2 pixel = sprite.Placement.xy + relative.x * sprite.Basis.xy + relative.y * sprite.Basis.zw;

    VertexOutput output;
    output.Position = float4(pixel.x / Viewport.x * 2.0 - 1.0, 1.0 - pixel.y / Viewport.y * 2.0, 0.0, 1.0);
    output.Local = local;
    output.Atlas = sprite.Atlas;
    output.Depth = sprite.Depth;
    output.Recolor = sprite.Recolor;
    output.Crop = sprite.Placement.zw;
    return output;
}

[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
Texture2DArray<float4> ColorAtlas : register(t0, space2);
[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
SamplerState ColorSampler : register(s0, space2);
[[vk::combinedImageSampler]] [[vk::binding(1, 2)]]
Texture2DArray<float4> DepthAtlas : register(t1, space2);
[[vk::combinedImageSampler]] [[vk::binding(1, 2)]]
SamplerState DepthSampler : register(s1, space2);
[[vk::combinedImageSampler]] [[vk::binding(2, 2)]]
Texture2DArray<float4> MaterialAtlas : register(t2, space2);
[[vk::combinedImageSampler]] [[vk::binding(2, 2)]]
SamplerState MaterialSampler : register(s2, space2);

// Linear RGB and a tinted flag, indexed by palette offset + dense material id.
[[vk::binding(3, 2)]]
StructuredBuffer<float4> Palettes : register(t3, space2);

cbuffer FragmentFrame : register(b0, space3)
{
    float2 InverseAtlasSize;
    float2 InverseMaterialSize;
    float2 Phase;       // Registered sprites: the frame's sample phase in produced pixels,
    float InverseZoom;  // and produced pixels per target pixel.
    float FragmentPadding;
    float2 HalfViewport;
    float2 ViewportPadding;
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

float3 ToSrgb(float3 c)
{
    return select(c <= 0.0031308, c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055);
}

FragmentOutput PSMain(VertexOutput input)
{
    // Explicit texel selection plus a nearest sampler: packed bytes are never filtered.
    float2 texel;
    if (input.Depth.w > 0.5)
    {
        // One sample position per target pixel, the same for every registered sprite, minus its whole
        // crop origin: neighbours cannot disagree about which of them owns a boundary.
        texel = floor((input.Position.xy - HalfViewport) * InverseZoom + Phase) - input.Crop;
        if (any(texel < 0.0) || any(texel >= input.Atlas.xy))
        {
            discard;
        }
    }
    else
    {
        texel = clamp(floor(input.Local), float2(0, 0), input.Atlas.xy - 1.0);
    }
    float3 uv = float3((input.Atlas.zw + texel + 0.5) * InverseAtlasSize, input.Depth.x);
    float4 color = ColorAtlas.SampleLevel(ColorSampler, uv, 0);
    if (color.a < 0.5)
    {
        discard;
    }

    float4 packed = DepthAtlas.SampleLevel(DepthSampler, uv, 0);
    float q = round(packed.r * 255.0) * 256.0 + round(packed.g * 255.0);

    // Untinted pixels keep their produced bytes: the color is only rewritten for a tinted entry.
    if (input.Recolor.z >= 0.0)
    {
        float3 at = float3((input.Recolor.xy + texel + 0.5) * InverseMaterialSize, input.Recolor.z);
        float4 ids = MaterialAtlas.SampleLevel(MaterialSampler, at, 0);
        uint material = (uint)round(ids.r * 255.0) + (uint)round(ids.g * 255.0) * 256u;
        if (material != 0u)
        {
            float4 tint = Palettes[(uint)input.Recolor.w + material];
            if (tint.a > 0.5)
            {
                color.rgb = ToSrgb(ToLinear(color.rgb) * tint.rgb);
            }
        }
    }

    FragmentOutput output;
    output.Color = color;
    output.Depth = saturate(input.Depth.y + q * input.Depth.z);
    return output;
}
