#if OPENGL
	#define SV_POSITION POSITION
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#else
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#endif

#include "./Mad.fxh"

// Ground.fx's sculpted ground-poly look for a stage without water, paint or regions. It has no clip(), which lets
// the GPU reject covered pixels (the stencil test and the terrain behind) before shading them.

float4x4 WorldView;
float4x4 WorldViewProj;
float3 FogColor;
float FogDistance;
float FogLogDensity;
float3 Tint;

struct VertexShaderOutput
{
    float4 Position : SV_POSITION;
    float4 Color : COLOR0;
    float4 WorldPos : TEXCOORD2;
    float4 ViewPos : TEXCOORD4;
};

VertexShaderOutput VertexShaderFunction(float4 Position : POSITION, float4 Color : COLOR0)
{
    VertexShaderOutput output;
    output.Position = mul(Position, WorldViewProj);

    float3 color = Color.rgb;
    float3 viewPos = mul(Position, WorldView).xyz;
    VS_ColorCorrect(color);
    color *= Tint;
    output.Color = float4(color, 1.0);
    output.WorldPos = Position;
    output.ViewPos = float4(viewPos, 0.0);

    return output;
}

float4 PixelShaderFunction(VertexShaderOutput input) : SV_TARGET
{
    float3 diffuse = input.Color.xyz;
    float3 pos = input.WorldPos.xyz;
    float3 normal = normalize(cross(ddx(pos), ddy(pos)));
    normal *= normal.y > 0 ? -1 : 1;
    diffuse *= saturate(0.55 + dot(normal, float3(-0.3, -0.45, 0.23)));

    float viewLength = length(input.ViewPos.xyz);
    PS_ApplyShadowing(diffuse, float4(input.WorldPos.xyz, 1), float3(0, 1, 0));
    VS_ApplyFog(diffuse, viewLength, FogColor, FogDistance, FogLogDensity);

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
