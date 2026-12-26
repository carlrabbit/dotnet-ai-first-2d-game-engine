// Places the linear premultiplied effect layer over the opaque result and writes straight-alpha
// sRGB. A pixel no effect touched is copied byte for byte.

struct VertexOutput
{
    float4 Position : SV_Position;
};

VertexOutput VSMain(uint vertexId : SV_VertexID)
{
    // One triangle covering the target.
    VertexOutput output;
    output.Position = float4(vertexId == 1 ? 3.0 : -1.0, vertexId == 2 ? 3.0 : -1.0, 0.0, 1.0);
    return output;
}

[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
Texture2D<float4> Opaque : register(t0, space2);
[[vk::combinedImageSampler]] [[vk::binding(0, 2)]]
SamplerState OpaqueSampler : register(s0, space2);
[[vk::combinedImageSampler]] [[vk::binding(1, 2)]]
Texture2D<float4> Layer : register(t1, space2);
[[vk::combinedImageSampler]] [[vk::binding(1, 2)]]
SamplerState LayerSampler : register(s1, space2);

cbuffer FragmentFrame : register(b0, space3)
{
    float2 InverseTargetSize;
    float2 FragmentPadding;
};

float3 ToLinear(float3 c)
{
    return select(c <= 0.04045, c / 12.92, pow((c + 0.055) / 1.055, 2.4));
}

float3 ToSrgb(float3 c)
{
    return select(c <= 0.0031308, c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055);
}

float4 PSMain(VertexOutput input) : SV_Target0
{
    float2 uv = input.Position.xy * InverseTargetSize;
    float4 opaque = Opaque.SampleLevel(OpaqueSampler, uv, 0);
    float4 layer = Layer.SampleLevel(LayerSampler, uv, 0);
    if (layer.a <= 0.0)
    {
        return opaque;
    }

    float rest = (1.0 - layer.a) * opaque.a;
    float alpha = layer.a + rest;
    float3 color = (layer.rgb + ToLinear(opaque.rgb) * rest) / alpha;
    return float4(ToSrgb(saturate(color)), alpha);
}
