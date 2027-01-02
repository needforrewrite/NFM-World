#if OPENGL
	#define SV_POSITION POSITION
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#else
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#endif

#include "./Mad.fxh"

// Ground.fx for a level, endless stage without water. It must stay free of clip(), which would stop the GPU
// rejecting already covered pixels before shading them.

float4x4 WorldView;
float4x4 WorldViewProj;

float3 FogColor;
float FogDistance;
// log2 of the normalized fog density (see VS_ApplyFog)
float FogLogDensity;
// pulsegrnd()'s current multiplier; the ground vertices are baked once.
float3 Tint;
float Orthographic;

struct VertexShaderOutput
{
    float4 Position : SV_POSITION;
    float4 Color : COLOR0;
    float4 WorldPos : TEXCOORD2;
    float4 ViewPos : TEXCOORD4;
};

VertexShaderOutput VertexShaderFunction(
    float4 Position : POSITION, float4 Color : COLOR0)
{
    VertexShaderOutput output;

    // Just below flush road faces, as in Ground.fx.
    float4 projected = Position;
    projected.y += 2;
    output.Position = mul(projected, WorldViewProj);
    output.Position.z += Orthographic > 0 ? 0.000001 : 0.14 + 0.000001 * output.Position.w;

    output.Color = float4(Color.rgb * Tint, 1.0);
    output.WorldPos = Position;
    output.ViewPos = mul(Position, WorldView);

    return output;
}

float4 PixelShaderFunction(VertexShaderOutput input) : SV_TARGET
{
    float3 diffuse = input.Color.xyz;
    PS_ApplyShadowing(diffuse, float4(input.WorldPos.xyz, 1), float3(0, 1, 0));
    VS_ApplyFog(diffuse, length(input.ViewPos.xyz), FogColor, FogDistance, FogLogDensity);

    return float4(diffuse, 1.0);
}

technique Fullbright
{
    pass Pass0
    {
        VertexShader = compile VS_SHADERMODEL VertexShaderFunction();
        PixelShader = compile PS_SHADERMODEL PixelShaderFunction();
    }
};
