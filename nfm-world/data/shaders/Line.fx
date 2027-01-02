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
float RoadMode; // 0 other lines, 1 road, 2 Speed Edition road
bool IsFullbright;
bool UseBaseColor;
float3 BaseColor;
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

// Charged line blink
float ChargedBlinkAmount;
// Monotonic seconds clock for model-defined blinkenlights.
float BlinkTime;

// Cosmetic outline colour. a: active. The rest is only set when it is.
float4 OutlineBase;
float4 OutlineMiddle;
float4 OutlineEnd;
float3 OutlineCenter;
float3 OutlineHalfSize;

float HalfThickness;
float2 Resolution;

// Distant outline modes are sent as independent numeric masks. Keeping this path
// branchless avoids inconsistent dynamic-branch behavior on the FNA/Metal shader path.
float DistantOutlineDistanceFalloffWithCutoffMask;
float DistantOutlineClassicCutoffMask;
float DistantOutlineDistanceFalloffMask;

float OutlineClassicCutoffDistance;
float OutlineFalloffStartDistance;
float OutlineFalloffCutoffDistance;
float OutlineFalloffLinearFadeStartDistance;
float OutlineFalloffLinearFadeStartThickness;
float OutlineFalloffInverseLinearFadeLength;

// 1 = aliased pixel-exact (Bresenham-style) lines, 0 = smooth quads.
float PixelOutlineMask;
// 1 when SV_Position's y runs bottom-up (GL backends), 0 for top-down (D3D).
float PixelOriginBottomLeft;

struct VertexShaderInput
{
	float3 PositionA : POSITION0;
	float3 PositionB : POSITION1;
	float Side : TEXCOORD0; // +/-1 for endpoint A, +/-2 for endpoint B
	float3 Normal : NORMAL0;
	float4 Color : COLOR0;
	float3 Centroid : POSITION2;
	float DecalOffset : TEXCOORD1;
	float4 ShadeEdge0 : TEXCOORD9;  // see PolygonShade
	float4 ShadeEdge1 : TEXCOORD10;
	float4 Blink : TEXCOORD2;       // x: on, y: off, z: phase, w: second on; x <= 0 = off
	float Blink2 : TEXCOORD11;      // second off
};

struct VertexShaderOutput
{
	float4 Position : SV_POSITION;
	float4 Color : COLOR0;
    // Flat: interpolating even a constant across these thin quads is noisy enough to move pixels.
    nointerpolation float4 LinePixels : TEXCOORD0; // window-pixel endpoints A.xy, B.xy, same space as SV_Position
    nointerpolation float PixelWidth : TEXCOORD1;  // pixel line width
    float4 WorldPos : TEXCOORD2;
    float GetsShadowed : TEXCOORD3;
    float3 NormalWorld : TEXCOORD4;   // world-space face normal
    float ViewLength : TEXCOORD5;     // length of the view-space position for fog calculations
    float Lit : TEXCOORD6;            // 1 = apply diffuse/snap, 0 = fullbright/glow
    float Diffuse : TEXCOORD7;        // pre-computed in VS, consumed in PS
    float GroundDistance : TEXCOORD8;
    float3 Local : TEXCOORD9;         // model position from the bounds centre
    nointerpolation float BlinkActive : TEXCOORD10; // 1 = model-defined blink owns this line's colour
};

void CalculateDistantOutline(
    float viewDepth,
    out float renderedHalfThickness,
    out float hideLine
)
{
    // Falloff keeps the requested width through the start distance, then follows inverse-depth sizing.
    float referenceDepth = max(OutlineFalloffStartDistance, 0.0001);
    float inverseDepthThickness = HalfThickness * min(1.0, referenceDepth / max(viewDepth, 0.0001));

    // The cutoff mode transitions from inverse-depth sizing to a short linear fade to zero.
    // Values involving divisions are precomputed on the CPU.
    float linearFadeAmount = saturate(
        (OutlineFalloffCutoffDistance - viewDepth) * OutlineFalloffInverseLinearFadeLength);
    float linearFadeThickness = OutlineFalloffLinearFadeStartThickness * linearFadeAmount;
    float linearFadeRegionMask = saturate(sign(viewDepth - OutlineFalloffLinearFadeStartDistance));
    float cutoffThickness = lerp(inverseDepthThickness, linearFadeThickness, linearFadeRegionMask);
    float falloffThickness = lerp(
        inverseDepthThickness,
        cutoffThickness,
        DistantOutlineDistanceFalloffWithCutoffMask);
    float falloffMode = DistantOutlineDistanceFalloffMask +
                        DistantOutlineDistanceFalloffWithCutoffMask;

    renderedHalfThickness = lerp(HalfThickness, falloffThickness, falloffMode);

    // Hide quads in the vertex shader rather than paying for pixel-shader discard.
    float pastClassicCutoff = saturate(sign(viewDepth - OutlineClassicCutoffDistance));
    float pastFalloffCutoff = saturate(sign(viewDepth - OutlineFalloffCutoffDistance));
    float distanceCutoffHidden = DistantOutlineDistanceFalloffWithCutoffMask * pastFalloffCutoff;
    float classicHidden = DistantOutlineClassicCutoffMask * pastClassicCutoff;
    hideLine = max(classicHidden, distanceCutoffHidden);
}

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

    // Distance behavior uses the line centroid and camera-space depth rather than an endpoint or radial distance.
    float3 worldCentroid = mul(float4(input.Centroid, 1), world).xyz;
    float viewDepth = -mul(float4(worldCentroid, 1), View).z;

    float renderedHalfThickness;
    float hideLine;
    CalculateDistantOutline(viewDepth, renderedHalfThickness, hideLine);

    bool blinking = input.Blink.x > 0.0;
    bool blinkLit = false;
    if (blinking)
    {
        float on = input.Blink.x;
        float off = input.Blink.y;
        float phase = input.Blink.z;
        float on2 = input.Blink.w;
        float off2 = input.Blink2;
        bool secondPulse = on2 > 0.0;
        float period = max(on + off + (secondPulse ? on2 + off2 : 0.0), 0.0001);
        float local = fmod(BlinkTime + phase, period);
        local = local < 0.0 ? local + period : local;
        blinkLit = local < on || (secondPulse && local >= on + off && local < on + off + on2);
    }

    bool speedRoad = !blinking && RoadMode > 1.5 && abs(input.Color.a - 0.25) > 0.01;
    if (speedRoad && (FogDistance <= 4000.0 || distance(worldCentroid, CameraPosition) > 3000.0))
        hideLine = 1.0;

    // Both endpoints get the same displacement as the quad vertices, so the pixel-outline
    // test in MainPS runs along the line the quad was actually built around.
    float3 positionA = input.PositionA;
    float3 positionB = input.PositionB;
    VS_DecalOffset(positionA, input.Normal, input.DecalOffset);
    VS_DecalOffset(positionB, input.Normal, input.DecalOffset);

    if (Expand == true)
    {
        VS_Expand(positionA, input.Centroid, RandomFloat);
        VS_Expand(positionB, input.Centroid, RandomFloat);
    }

    // Decode Side: abs > 1.5 means endpoint B, sign gives offset direction
    bool isEndpointB = abs(input.Side) > 1.5;
    output.GroundDistance = VS_GroundDistance(isEndpointB ? input.PositionB : input.PositionA, world, parameters2);
    float3 position = isEndpointB ? positionB : positionA;
    output.Local = position - OutlineCenter;
    float sideSign = sign(input.Side);

    // Save the vertices position in world space (for shadow mapping)
    output.WorldPos = mul(float4(position, 1), world);
    output.GetsShadowed = getsShadowed;

    float4 viewPos = mul(output.WorldPos, View);
    // Fog is measured from the view-space position. Interpolating it from the vertex shader is
    // equivalent to re-deriving it from the interpolated WorldPos in the pixel shader (View is
    // affine), but costs one varying instead of a 4x4 multiply per pixel.
    output.ViewLength = length(viewPos);

    // A pixel line's single row can sit inside an adjacent face that is nearer at that pixel's
    // center, hiding it. Pull it along the view ray (screen position unchanged) by a few pixels'
    // worth of depth: a slope-scaled bias for faces up to ~75 degrees off the view direction.
    float pixelFootprint = -viewPos.z * 2.0 / (Resolution.y * abs(Projection._22));
    if (RoadMode < 0.5)
        viewPos.xyz *= 1.0 - PixelOutlineMask * 4.0 * pixelFootprint / max(length(viewPos.xyz), 0.0001);

    // Transform both endpoints to clip space for screen-space line direction
    float4 clipA = mul(mul(float4(positionA, 1), world), ViewProj);
    float4 clipB = mul(mul(float4(positionB, 1), world), ViewProj);

    float2 screenA = Resolution * clipA.xy / clipA.w;
    float2 screenB = Resolution * clipB.xy / clipB.w;

    // Guard against NaN from normalize((0,0)) when endpoints project to the
    // same screen pixel (near-degenerate lines). Fallback to horizontal.
    float2 delta = screenB - screenA;
    float deltaLenSq = dot(delta, delta);
    float2 dir = deltaLenSq < 0.0001 ? float2(1, 0) : normalize(delta);
    float2 normal = float2(-dir.y, dir.x);

    // Screen-space offset for line thickness
    float4 clipPos = mul(viewPos, Projection);
    // Pixel outlines: the quad is only a carrier that fully covers every pixel MainPS keeps
    // (so MSAA can't soften it), extended past both ends for the same reason.
    float pixelWidth = max(1.0, floor(2.0 * renderedHalfThickness + 0.5));
    float quadHalfThickness = lerp(renderedHalfThickness, pixelWidth * 0.5 + 1.5, PixelOutlineMask);
    float endSign = isEndpointB ? 1.0 : -1.0;
    float2 offsetPixels = normal * quadHalfThickness * sideSign + dir * endSign * 1.5 * PixelOutlineMask;
    float2 offset = offsetPixels / Resolution * 2.0;

    // Endpoints behind the camera don't project; clip the segment to the near side first.
    const float nearW = 0.0001;
    float4 nearA = clipA.w < nearW ? lerp(clipA, clipB, (nearW - clipA.w) / (clipB.w - clipA.w)) : clipA;
    float4 nearB = clipB.w < nearW ? lerp(clipB, clipA, (nearW - clipB.w) / (clipA.w - clipB.w)) : clipB;
    float2 ndcToPixels = Resolution * float2(0.5, lerp(-0.5, 0.5, PixelOriginBottomLeft));
    output.LinePixels = float4(
        nearA.xy / nearA.w * ndcToPixels + Resolution * 0.5,
        nearB.xy / nearB.w * ndcToPixels + Resolution * 0.5);
    output.PixelWidth = pixelWidth;

    float3 color = input.Color.rgb;
    if (RoadMode > 0.5 && !speedRoad && !blinking)
        color = max(color - 10.0 / 255.0, 0.0);

    // Apply base color
    color = lerp(color, BaseColor, UseBaseColor && !blinking ? 1.0 : 0.0);

    output.Position = clipPos + float4(offset * clipPos.w, 0, 0);

    if (RoadMode > 0.5)
    {
        // Follow the road plane across the quad, one depth step ahead of its fill.
        float3 roadNormal = mul(mul(float4(input.Normal, 0), world), View).xyz;
        float2 rayOffset = offset / float2(Projection._11, Projection._22);
        float tilt = dot(roadNormal.xy, rayOffset);
        float fillOffset = PolygonDepthOffset(Projection._44);
        float planeOffset = 0.0;
        if (Projection._44 == 0)
        {
            float facing = dot(roadNormal, viewPos.xyz);
            if (abs(facing) > 0.0001)
                planeOffset = (Projection._43 + fillOffset) * tilt * clipPos.w / facing;
        }
        else if (abs(roadNormal.z) > 0.0001)
            planeOffset = -Projection._33 * tilt / roadNormal.z;

        output.Position.z += fillOffset + planeOffset - 0.00000006 * clipPos.w;
    }

    // Collapse hidden line quads outside clip space without a pixel-shader discard.
    output.Position = lerp(output.Position, float4(2.0, 2.0, 0.0, 1.0), hideLine);

    if (Darken < 1.0f)
    {
        VS_Darken(color, Darken);
    }

    if (glow == true)
    {
        color = color * 1.6;
        // clamp to 1.0
        color = min(color, float3(1.0, 1.0, 1.0));
    }

    if (speedRoad)
    {
        float3 face = StageSpeedRgb(color, SnapColor, input.Color.a);
        color = max(face - 10.0 / 255.0, 0.0);
    }

    // Geometric diffuse is computed here (VS, per-face). Snap, charged-blink
    // and fog are applied per-pixel (see MainPS) so the geometric diffuse and
    // the shadow map fold into one darkening pass.
    output.NormalWorld = normalize(mul(float4(input.Normal, 0), world).xyz);
    output.Lit = (!speedRoad && !IsFullbright && !isFullbright && !glow) ? 1.0f : 0.0f;
    float shadowable;
    output.Diffuse = PolygonShade(input.ShadeEdge0, input.ShadeEdge1, world, worldCentroid, output.NormalWorld,
        LightDirection, CameraPosition, EnvironmentLight, shadowable);
    output.GetsShadowed *= shadowable;

    // Ship the UNLIT color; diffuse application + snap + fog happen in PS.
    output.Color = float4(color, min(alphaOverride, Alpha));
    output.BlinkActive = blinking ? (blinkLit ? 2.0 : 1.0) : 0.0;

	return output;
}

// DDA with pixel-center sampling: the same pixels Bresenham lights, bar exact .5 ties.
float PixelOutlineCoverage(float4 linePixels, float width, float2 fragPos)
{
    float2 frag = floor(fragPos);
    float2 a = linePixels.xy;
    float2 b = linePixels.zw;
    float2 d = b - a;

    // Swizzle so .x is the major axis.
    bool yMajor = abs(d.y) > abs(d.x);
    frag = yMajor ? frag.yx : frag;
    a = yMajor ? a.yx : a;
    b = yMajor ? b.yx : b;
    d = yMajor ? d.yx : d;

    float a0 = floor(a.x);
    float b0 = floor(b.x);
    float inSpan = (frag.x >= min(a0, b0) && frag.x <= max(a0, b0)) ? 1.0 : 0.0;

    float slope = abs(d.x) > 0.0001 ? d.y / d.x : 0.0;
    float lineMinor = a.y + (frag.x + 0.5 - a.x) * slope;

    float below = floor((width - 1.0) * 0.5);
    float off = frag.y - floor(lineMinor) + below;
    float inWidth = (off >= 0.0 && off < width) ? 1.0 : 0.0;

    return inSpan * inWidth;
}

float4 MainPS(VertexShaderOutput input) : SV_TARGET
{
    clip(input.GroundDistance);
    float keep = PixelOutlineCoverage(input.LinePixels, input.PixelWidth, input.Position.xy);
    clip(lerp(1.0, keep - 0.5, PixelOutlineMask));

    float3 color = input.Color.rgb;
    float  alpha = input.Color.a;

    if (input.BlinkActive < 0.5 && OutlineBase.a > 0.5)
    {
        color = CosmeticGradient(OutlineBase.rgb, OutlineMiddle, OutlineEnd, input.Local / OutlineHalfSize);
        color *= min(1.0, Darken / max(max(color.r, color.g), max(color.b, 0.0001)));
    }

    if (input.Lit > 0.0)
    {
        // Pre-computed in vertex shader (per-face value, same for all pixels).
        float diff = input.Diffuse;

        if (input.GetsShadowed > 0.0)
            diff *= 1.0 - PS_ShadowAmount(input.WorldPos, input.NormalWorld);

        // Same order as Poly.fx.
        VS_Snap(color, SnapColor);
        ApplyDiffuseFactor(color, diff, EnvironmentLight);
    }

    if (input.BlinkActive > 0.5)
        color = input.BlinkActive > 1.5 ? input.Color.rgb : float3(0.0, 0.0, 0.0);

    // Charged line blink overrides the color (matches original ordering), unless a model-defined blink owns the line.
    if (input.BlinkActive < 0.5 && ChargedBlinkAmount > 0.0f)
    {
        color.r = (25.5 * ChargedBlinkAmount) / 255.0;
        color.g = (128.0 + 12.8 * ChargedBlinkAmount) / 255.0;
        color.b = 1.0;
    }

    // Fog was applied last in the original vertex shader (always). The view-space position is
    // interpolated from the vertex shader, so there is no View multiply to do per pixel.
    VS_ApplyFog(color, input.ViewLength, FogColor, FogDistance, FogLogDensity);
    VS_ColorCorrect(color);

	return float4(color, alpha);
}

technique Basic
{
	pass P0
	{
		VertexShader = compile VS_SHADERMODEL MainVS();
		PixelShader = compile PS_SHADERMODEL MainPS();
	}
};
