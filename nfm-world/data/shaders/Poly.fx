#if OPENGL
	#define SV_POSITION POSITION
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#else
	#define VS_SHADERMODEL vs_3_0
	#define PS_SHADERMODEL ps_3_0
#endif

#include "./Mad.fxh"

float4x4 View;
float4x4 Projection;
float4x4 ViewProj;
float3 SnapColor;
bool IsFullbright;
bool UseBaseColor;
float3 BaseColor;
// Fake reflection: the sky/ground colours a shiny poly's reflected view ray is tinted by.
float3 SkyColor;
float3 GroundColor;
float3 FogColor;
float FogDistance;
// log2 of the normalized fog density (see VS_ApplyFog). The log2 is folded on the CPU so the
// pixel shader pays one exp2 per pixel instead of a log2 + exp2 pair.
float FogLogDensity;
float2 EnvironmentLight;
float3 CameraPosition;
float Alpha;


// Damage
bool Expand;
float RandomFloat;
float Darken; // set below 1.0f to adjust brightness

struct VertexShaderInput
{
	float3 Position : POSITION0;
	float3 Normal : NORMAL0;
	float3 Color : COLOR0;
	float3 Centroid : POSITION1;
	float DecalOffset : TEXCOORD0;
	float2 Shiny : TEXCOORD1; // x: strength, y: brightness
};

struct VertexShaderOutput
{
	float4 Position : SV_POSITION;
	float4 Color : COLOR0;
    float4 WorldPos : TEXCOORD2;
    float GetsShadowed : TEXCOORD3;
    float3 NormalWorld : TEXCOORD4;   // world-space face normal
    float ViewLength : TEXCOORD5;     // length of the view-space position for fog calculations
    float Lit : TEXCOORD6;            // 1 = apply diffuse/snap, 0 = fullbright
    float Diffuse : TEXCOORD7;        // pre-computed in VS, consumed in PS
    float GroundDistance : TEXCOORD8;
    nointerpolation float2 Shiny : TEXCOORD9; // x: strength, y: brightness
};

VertexShaderOutput MainVS(
    in VertexShaderInput input,
    // instance parameters
    in float4x4 world : TEXCOORD3,
    in float4 parameters : TEXCOORD7,
    in float4 parameters2 : TEXCOORD8
)
{
    bool getsShadowed;
    float alphaOverride;
    bool isFullbright;
    bool glow;
    VS_UnpackParameters(parameters, getsShadowed, alphaOverride, isFullbright, glow);

	VertexShaderOutput output = (VertexShaderOutput)0;

    float3 position = input.Position;
    output.GroundDistance = VS_GroundDistance(position, world, parameters2);

    VS_DecalOffset(position, input.Normal, input.DecalOffset);

    if (Expand == true)
    {
        VS_Expand(position, input.Centroid, RandomFloat);
    }

    // Save the vertices postion in world space (for shadow mapping)
    output.WorldPos = mul(float4(position, 1), world);
    output.GetsShadowed = getsShadowed;

    float4 viewPos = mul(output.WorldPos, View);
    // Fog is measured from the view-space position. Interpolating it from the vertex shader is
    // equivalent to re-deriving it from the interpolated WorldPos in the pixel shader (View is
    // affine), but costs one varying instead of a 4x4 multiply per pixel.
    output.ViewLength = length(viewPos);

	float3 color = input.Color;

    // Apply base color
    color = lerp(color, BaseColor, UseBaseColor ? 1.0 : 0.0);

    output.Position = mul(viewPos, Projection);
    
    // Nudge polys away from the camera so outlines render on top of the geometry they outline
    // We used to nudge the outline towards instead, but that was introducing ever so slight Z-fighting with unrelated geometry so let's try the other way around
    output.Position.z += Projection._44 == 0 ? 0.1 : 0.0000002;
    
    if (Darken < 1.0f)
    {
        VS_Darken(color, Darken);
    }

    // Geometric diffuse is computed here (VS, per-face). Snap, fog and the
    // shadow-map darkening are applied per-pixel (see MainPS) so the geometric
    // diffuse and the shadow map fold into a single darkening pass.
    output.NormalWorld = normalize(mul(float4(input.Normal, 0), world).xyz);
    float3 centroidWorld = mul(float4(input.Centroid, 1), world).xyz;
    output.Lit = (IsFullbright == false && isFullbright == false) ? 1.0f : 0.0f;
    output.Diffuse = ComputePolygonDiffuse(centroidWorld, output.NormalWorld, LightDirection, CameraPosition);
    output.Shiny = input.Shiny;

    // Ship the UNLIT color; diffuse application + snap + fog happen in PS.
    output.Color = float4(color, min(alphaOverride, Alpha));

	return output;
}

float4 MainPS(VertexShaderOutput input) : SV_TARGET
{
    clip(input.GroundDistance);
    // Paint colour shipped from the vertex shader (c(r,g,b) for a normal poly). The lit
    // `color` below may be darkened by the diffuse/shadow pass; the shine tints from this.
    float3 paint = input.Color.rgb;
    float3 color = paint;
    float  alpha = input.Color.a;

    if (input.Lit > 0.0)
    {
        // Pre-computed in vertex shader (per-face value, same for all pixels).
        float diff = input.Diffuse;

        // Shadow map: if occluded, force the SAME factor to its minimum.
        // This is what stops pixels being shadowed twice.
        if (input.GetsShadowed > 0.0 && PS_IsShadowed(input.WorldPos, input.NormalWorld))
        {
            diff = 0.0;
        }

        // Apply the combined diffuse exactly once, then snap.
        ApplyDiffuseFactor(color, diff, EnvironmentLight);
        VS_Snap(color, SnapColor);
    }

    if (input.Shiny.x > 0.0)
    {
        float shine = max(input.Shiny.x, 0.0);
        float3 n = normalize(input.NormalWorld);
        float3 v = normalize(CameraPosition - input.WorldPos.xyz);
        // Mirror copies and fs(±1) polygons can carry a reversed normal. Shade the side the
        // camera actually sees so every shiny poly responds the same way.
        if (dot(n, v) < 0.0)
            n = -n;
        float3 r = reflect(-v, n);

        // Fake reflection. The stage's own sky is often dark and low-contrast (a chrome
        // car on a dark map reflected almost nothing), so use a bright studio gradient
        // with a hint of the stage tint instead of sampling it directly.
        // Up is -Y in this engine.
        float up = saturate(-r.y);
        float3 reflection = lerp(
            float3(0.08, 0.08, 0.10),
            float3(0.92, 0.96, 1.0),
            smoothstep(0.0, 0.5, up)
        );
        reflection += SkyColor * 0.12;
        reflection = lerp(reflection, GroundColor, saturate(r.y * 4.0) * 0.15);

        // Hard horizon band: the part that reads as chrome rather than gloss paint.
        float horizon = 1.0 - saturate(abs(r.y) * 8.0);
        reflection = lerp(reflection, float3(1.0, 1.0, 1.0), horizon * 0.85);

        // Fixed world-space studio lights. The stage light is often vertical, and a
        // vertical-only gradient makes Y rotation invisible - these give the highlight
        // somewhere to sweep as the car yaws.
        float3 studioLight = normalize(float3(0.45, -0.6, 0.65));
        float3 studioLight2 = normalize(float3(-0.7, -0.25, 0.55));
        float3 l = studioLight;

        float softbox = pow(saturate(dot(r, l)), 6.0) * 1.4
                      + pow(saturate(dot(r, studioLight2)), 10.0) * 0.8;
        reflection += softbox * float3(1.0, 0.98, 0.94);

        // Sun glint along the reflected ray.
        float glint = pow(saturate(dot(r, l)), 32.0);
        reflection += glint * 1.1;

        // Coloured chrome: brightness from the reflection, hue from c(r,g,b).
        float envLum = dot(reflection, float3(0.299, 0.587, 0.114));
        float3 chrome = saturate(paint * (0.5 + envLum * 1.25) + reflection * 0.12);

        // A view rim keeps the shine readable at every rotation, not only when the
        // reflected ray happens to catch the horizon.
        float rim = pow(1.0 - saturate(dot(n, v)), 2.0);
        chrome += rim * 0.35 * saturate(paint * 1.5 + 0.25);

        float3 h = normalize(v + l);
        float spec = pow(saturate(dot(n, h)), 24.0);
        chrome += spec * saturate(paint * 1.4 + 0.3) * (0.9 * shine);

        // Brightness darkens the body while leaving the reflection mostly readable.
        float bright = max(input.Shiny.y, 0.0);
        float fresnel = pow(1.0 - saturate(dot(n, v)), 3.0);
        color = lerp(color * bright, chrome * (0.65 + 0.35 * bright), saturate((0.5 + 0.5 * fresnel) * shine));
    }

    // Fog was applied last in the original vertex shader (always). The view-space position is
    // interpolated from the vertex shader, so there is no View multiply to do per pixel.
    VS_ApplyFog(color, input.ViewLength, FogColor, FogDistance, FogLogDensity);
    VS_ColorCorrect(color);

	return float4(color, alpha);
}

struct CreateShadowMap_VSOut
{
    float4 Position : SV_POSITION;
    float Depth     : TEXCOORD0;
};

// Transforms the model into light space an renders out the depth of the object
CreateShadowMap_VSOut CreateShadowMapVS(
    in VertexShaderInput input,
    float4x4 world : TEXCOORD3
)
{
    CreateShadowMap_VSOut output = (CreateShadowMap_VSOut)0;

    output.Position = mul(mul(mul(float4(input.Position, 1), world), View), Projection);
    output.Depth = output.Position.z / output.Position.w;
    return output;
}

// Saves the depth value out to the 32bit floating point texture.
//
// SV_TARGET, not the legacy "COLOR" this used to carry, and the difference is not cosmetic: the GL
// backends take the emitted GLSL's output location from this semantic, and spirv-cross numbers
// "COLOR" as location 1 while SV_TARGET is location 0. The cascade render target has only
// COLOR_ATTACHMENT0, and the GL command buffer names it as the sole draw buffer
// (GlCommandBuffer.SetRenderTarget), so this shader's output was written to a location nothing was
// reading and the whole pass was silently discarded - leaving the cascade at its white clear, which
// is what "the shadow map is just white" always was.
float4 CreateShadowMapPS(CreateShadowMap_VSOut input) : SV_TARGET
{
    return float4(input.Depth, input.Depth, input.Depth, 1.0);
}


technique CreateShadowMap
{
    pass Pass1
    {
        VertexShader = compile vs_2_0 CreateShadowMapVS();
        PixelShader = compile ps_2_0 CreateShadowMapPS();
    }
}

technique Basic
{
	pass P0
	{
		VertexShader = compile VS_SHADERMODEL MainVS();
		PixelShader = compile PS_SHADERMODEL MainPS();
	}
};
