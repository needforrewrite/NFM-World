#if OPENGL
	#define SV_POSITION POSITION
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#else
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#endif

#include "./Mad.fxh"

float4x4 WorldView;
float4x4 WorldViewProj;

float3 FogColor;
float FogDistance;
// pulsegrnd()'s current multiplier; the ground vertices are baked once.
float3 Tint;
float4 LandBounds;
float4 BorderBounds;
float4 TerrainStyle; // mode, water Y, time, orthographic
float3 ShallowWater;
float3 DeepWater;
float3 SandColor;
float WaterAlpha;
float WaterDepthBase;
// log2 of the normalized fog density (see VS_ApplyFog)
float FogLogDensity;

struct VertexShaderOutput
{
    float4 Position : SV_POSITION; // Vertex position in screen space
    float4 Color : COLOR0; // Vertex color
    float4 WorldPos : TEXCOORD2;
    float4 ViewPos : TEXCOORD4;
};

VertexShaderOutput VertexShaderFunction(
    float4 Position : POSITION, float4 Color : COLOR0)
{
    VertexShaderOutput output;
    float depth = Position.y - TerrainStyle.y;
    if (TerrainStyle.x >= 2 && TerrainStyle.x != 5)
        Position.y = TerrainStyle.y;
    float4 projected = Position;
    // Keep the visual soil just below flush road faces without moving collision.
    bool offsetSoil = TerrainStyle.x == 0 || TerrainStyle.x == 1 || TerrainStyle.x == -4 || TerrainStyle.x == -8 || (TerrainStyle.x == -2 && TerrainStyle.z > 0);
    if (offsetSoil)
        projected.y += 2;
    output.Position = mul(projected, WorldViewProj);
    if (TerrainStyle.x == -3)
        output.Position.z -= 0.000001 * output.Position.w;
    if (offsetSoil)
    {
        float soilDepthBias = TerrainStyle.x == -8 ? 0.24 : 0.14;
        output.Position.z += TerrainStyle.w > 0 ? 0.000001 : soilDepthBias + 0.000001 * output.Position.w;
    }

    float3 color = Color.rgb;
    float3 viewPos = mul(Position, WorldView).xyz;
    float viewChannel = ((TerrainStyle.x <= -2 && TerrainStyle.x != -8) || TerrainStyle.x == 5) ? Color.a : depth;
    output.ViewPos = float4(viewPos, viewChannel);
    // VS_ApplyFog(color, viewPos, FogColor, FogDistance, FogLogDensity);
    VS_ColorCorrect(color);
    color *= Tint;

    output.Color = float4(color, TerrainStyle.x >= 2 ? WaterAlpha : 1.0);

    // Save the vertices postion in world space (for shadow mapping)
    output.WorldPos = Position;

    return output;
}

float WaterHash(float2 p)
{
    float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float3 BeachColor(float2 pos, float weight, float3 grass)
{
    if (weight <= 0) return grass;
    float2 uv = float2(0.8 * pos.x + 0.6 * pos.y, 0.8 * pos.y - 0.6 * pos.x) / 820;
    float nearest = 10;
    float shade = 0;
    for (int j = -1; j <= 1; j++)
    for (int i = -1; i <= 1; i++)
    {
        float2 cell = floor(uv) + float2(i, j);
        float2 jitter = float2(WaterHash(cell), WaterHash(cell + 17)) - 0.5;
        float2 d = abs(uv - cell - 0.5 - jitter * 0.62);
        float radius = max(max(d.x, d.y), (d.x + d.y) * 0.7071);
        if (radius < nearest)
        {
            nearest = radius;
            shade = WaterHash(cell + 41);
        }
    }
    float inset = step(nearest, 0.33 + shade * 0.12);
    float edge = 0.29 + nearest * 0.36 - shade * 0.18 - inset * 0.06;
    float3 sand = SandColor * Tint * (0.93 + 0.1 * shade + 0.04 * inset);
    if (TerrainStyle.x == -5) clip(edge - weight);
    return lerp(grass, sand, step(edge, weight));
}

float WaterNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float a = WaterHash(i);
    float b = WaterHash(i + float2(1, 0));
    float c = WaterHash(i + float2(0, 1));
    float d = WaterHash(i + 1);
    return f.x + f.y < 1 ? a + (b - a) * f.x + (c - a) * f.y
                         : d + (c - d) * (1 - f.x) + (b - d) * (1 - f.y);
}

float4 PixelShaderFunction(VertexShaderOutput input) : SV_TARGET
{
    float3 diffuse = input.Color.xyz;
    float3 pos = input.WorldPos.xyz;
    if (LandBounds.x < LandBounds.z && TerrainStyle.x != 3)
        clip(min(pos.xz - LandBounds.xy, LandBounds.zw - pos.xz) + 0.01);
    if (TerrainStyle.x == 5)
    {
        float footprint = length(fwidth(pos.xz));
        float foamTime = TerrainStyle.z;
        float2 foamUv = pos.xz / 900;
        float2 foamDrift = float2(cos(foamTime * 0.2), sin(foamTime * 0.2));
        float foamSwell = WaterNoise(foamUv + foamDrift * 1.4);
        float2 foamFlow = float2(foamUv.x * 0.8 - foamUv.y * 0.6, foamUv.x * 0.6 + foamUv.y * 0.8);
        float foamRipple = WaterNoise(foamFlow * float2(1.7, 5.2) + foamSwell * 1.8 - foamDrift.yx * 3);
        float foamDetail = 1 - smoothstep(25, 180, footprint);
        float foamWave = (foamSwell - 0.5) + (foamRipple - 0.5) * foamDetail;
        float foamSurge = sin(foamTime * 1.8 + foamSwell * 4);
        float foamAcross = saturate(input.ViewPos.w);
        float foamEdge = saturate(1 - abs(foamAcross * 2 - 1));
        float foamAbove = TerrainStyle.y - pos.y;
        float foamWallFade = 1 - smoothstep(16, 72, foamAbove);
        float foamMask = (foamEdge * (0.72 + 0.28 * foamSurge) + foamWave * 0.9) * foamWallFade;
        clip(foamMask - 0.24);
        float3 foamColor = lerp(ShallowWater, float3(1, 1, 1), 0.84);
        float foamSheen = saturate((foamRipple + foamSwell - 0.72) * 1.4);
        diffuse = lerp(foamColor, float3(1, 1, 1), saturate(0.18 + foamSheen * 0.72));
    }
    else if (TerrainStyle.x >= 2)
    {
        float footprint = length(fwidth(pos.xz));
        float2 coast = max(max(LandBounds.xy - pos.xz, pos.xz - LandBounds.zw), 0);
        float depth = TerrainStyle.x == 4 ? 1000 : TerrainStyle.x == 3 ? length(coast) * 0.18 + WaterDepthBase : input.ViewPos.w;
        clip(depth - 0.01);
        float t = TerrainStyle.z;
        float2 uv = pos.xz / 900;
        float2 drift = float2(cos(t * 0.2), sin(t * 0.2));
        float swell = WaterNoise(uv + drift * 1.4);
        float2 crossFlow = float2(uv.x * 0.8 - uv.y * 0.6, uv.x * 0.6 + uv.y * 0.8);
        float ripple = WaterNoise(crossFlow * float2(1.7, 5.2) + swell * 1.8 - drift.yx * 3);
        float detail = 1 - smoothstep(25, 180, footprint);
        float wave = (swell - 0.5) + (ripple - 0.5) * detail;
        float band = floor(saturate((depth + wave * 110) / 850) * 6 + 0.5) / 6;
        diffuse = lerp(ShallowWater, DeepWater, band);
        diffuse += (step(0.28, wave) - step(wave, -0.28)) * 0.035;

        float surge = sin(t * 1.8 + swell * 4);
        float2 borderCoast = max(max(BorderBounds.xy - pos.xz, pos.xz - BorderBounds.zw), 0);
        float borderDepth = BorderBounds.x < BorderBounds.z ? length(borderCoast) * 0.18 : 100000;
        float shore = (TerrainStyle.x == 3 ? borderDepth : depth) - 12 * surge - 28 * wave;
        float wash = step(shore, 30);
        float crest = step(abs(shore - 64 - surge * 9), 9);
        float foam = max(wash, crest * step(0.42, ripple) * detail);
        if (BorderBounds.x < BorderBounds.z && TerrainStyle.x == 2 && borderCoast.x + borderCoast.y > 0.001)
        {
            float borderShore = borderDepth - 12 * surge - 28 * wave;
            float borderWash = step(borderShore, 30);
            float borderCrest = step(abs(borderShore - 64 - surge * 9), 9);
            foam = max(foam, max(borderWash, borderCrest * step(0.42, ripple) * detail));
        }
        float highlights = step(0.82, ripple + 0.16 * wave) * detail;
        float3 whitewater = lerp(ShallowWater, float3(1, 1, 1), 0.84);
        diffuse = lerp(diffuse, whitewater, max(foam, highlights * 0.32));
    }
    else if (TerrainStyle.x != 0 && TerrainStyle.x != -8)
    {
        float3 normal = normalize(cross(ddx(pos), ddy(pos)));
        if (TerrainStyle.x == -1 || TerrainStyle.x == -5)
            clip(TerrainStyle.y - pos.y);
        if (TerrainStyle.x == -6)
            diffuse = SandColor * Tint * (0.94 + 0.06 * WaterHash(floor(pos.xz / 820)));
        else if (TerrainStyle.x <= -4)
        {
            float paint = (input.ViewPos.w * 255 - 128) / 127;
            float bank = step(TerrainStyle.y - pos.y, 100) * 0.8 * saturate(1 + paint);
            diffuse = BeachColor(pos.xz, saturate(paint), lerp(diffuse, float3(0.87, 0.74, 0.49), bank));
        }
        else if (TerrainStyle.x <= -2)
            diffuse = BeachColor(pos.xz, input.ViewPos.w, diffuse);
        else
            diffuse = lerp(diffuse, float3(0.87, 0.74, 0.49), step(TerrainStyle.y - pos.y, 100) * 0.8);
        normal *= normal.y > 0 ? -1 : 1;
        diffuse *= saturate(0.55 + dot(normal, float3(-0.3, -0.45, 0.23)));
    }

    float viewLength = length(input.ViewPos.xyz);
    PS_ApplyShadowing(diffuse, float4(input.WorldPos.xyz, 1), float3(0, 1, 0));
    VS_ApplyFog(diffuse, viewLength, FogColor, FogDistance, FogLogDensity);

    return float4(diffuse, input.Color.w);
}

// Technique definition for use in C#
technique Fullbright
{
    pass Pass0
    {
        VertexShader = compile VS_SHADERMODEL VertexShaderFunction();
        PixelShader = compile PS_SHADERMODEL PixelShaderFunction();
    }
};
