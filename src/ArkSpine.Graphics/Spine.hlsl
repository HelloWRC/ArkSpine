Texture2D atlas : register(t0);
SamplerState linearClamp : register(s0);

struct PixelInput {
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD;
    float4 light : COLOR0;
    float3 dark : COLOR1;
};

PixelInput Vertex(float2 position : POSITION, float2 uv : TEXCOORD, float4 light : COLOR0, float3 dark : COLOR1) {
    PixelInput output;
    output.position = float4(position, 0, 1);
    output.uv = uv;
    output.light = light;
    output.dark = dark;
    return output;
}

float4 Pixel(PixelInput input) : SV_TARGET {
    // Both the atlas and the composition surface store premultiplied pixels.
    float4 t = atlas.Sample(linearClamp, input.uv);
    float3 color = t.rgb * input.light.rgb + (t.aaa - t.rgb) * input.dark;
    return float4(color, t.a) * input.light.a;
}
