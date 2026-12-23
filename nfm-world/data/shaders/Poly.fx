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
bool SpeedColors;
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

// Cosmetic finishes, per paint slot. FinishActive is zero for slots without one; the rest is only
// set when some slot is active.
float4 FinishActive;
float3 FinishCenter;   // model-space bounds of the mesh
float3 FinishHalfSize;
float4 FinishScales;
float4 FinishCoats;    // PaintCoat per slot
float4 FinishStart0;  // rgb, a: replaces the paint colour as the first stop
float4 FinishStart1;
float4 FinishStart2;
float4 FinishStart3;
float4 FinishMiddle0; // rgb, a: has a middle stop
float4 FinishMiddle1;
float4 FinishMiddle2;
float4 FinishMiddle3;
float4 FinishEnd0;    // rgb, a: FinishShape
float4 FinishEnd1;
float4 FinishEnd2;
float4 FinishEnd3;
float4 FinishInk0;    // rgb, a: FinishPattern
float4 FinishInk1;
float4 FinishInk2;
float4 FinishInk3;

float MergeByte(float low, float high)
{
    float result = low;
    float bit = 1.0;
    for (int i = 0; i < 4; i++)
    {
        float highBit = floor(high / bit) - 2.0 * floor(high / (2.0 * bit));
        float lowBit = floor(low / bit) - 2.0 * floor(low / (2.0 * bit));
        result += bit * highBit * (1.0 - lowBit);
        bit *= 2.0;
    }
    return result;
}

// Speed Edition's Plane.d converted paint with an overflowing HSB value and Java's
// byte-packed RGB result; reproduce the channel wrap without integer bit operations.
float3 SpeedPack(float3 rgb)
{
    float3 xi = floor(rgb * 255.0 + 0.5);
    float3 hi = floor(xi / 256.0);
    float3 lo = xi - hi * 256.0;
    return saturate(float3(MergeByte(lo.r, hi.g), MergeByte(lo.g, hi.b), lo.b) / 255.0);
}

struct VertexShaderInput
{
	float3 Position : POSITION0;
	float3 Normal : NORMAL0;
	float3 Color : COLOR0;
	float3 Centroid : POSITION1;
	float DecalOffset : TEXCOORD0;
	float2 Shiny : TEXCOORD1; // x: strength, y: brightness
	float Slot : TEXCOORD2;   // paint slot, -1 if unpainted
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
    float4 Finish : TEXCOORD0;        // xyz: model position from the bounds centre, w: slot or -1
    float2 FinishUv : TEXCOORD1;      // model position projected along the dominant normal axis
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

    float3 local = input.Position - FinishCenter;
    float4 slot = step(abs(input.Slot - float4(0.0, 1.0, 2.0, 3.0)), float4(0.5, 0.5, 0.5, 0.5));
    output.Finish = float4(local, dot(slot, FinishActive) > 0.5 ? input.Slot : -1.0);
    float3 axis = abs(input.Normal);
    output.FinishUv = axis.y >= axis.x && axis.y >= axis.z ? local.xz : (axis.x >= axis.z ? local.zy : local.xy);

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
    output.Lit = SpeedColors
        ? 0.0f
        : (IsFullbright == false && isFullbright == false) ? 1.0f : 0.0f;
    output.Diffuse = ComputePolygonDiffuse(centroidWorld, output.NormalWorld, LightDirection, CameraPosition);
    output.Shiny = input.Shiny;

    if (SpeedColors)
    {
        float3 viewDir = normalize(CameraPosition - output.WorldPos.xyz);
        bool back = dot(output.NormalWorld, viewDir) < 0.0;
        // SE track pieces are stonecold, so they always take the overflowing branch.
        float f1 = back ? 1.0e9 : 10.87;

        float3 snapped = saturate(color + color * (SnapColor * 255.0 / 100.0));
        float3 hsb = rgb2hsv(snapped);
        color = f1 > 1.0e6
            ? float3(1.0, 1.0, 1.0)
            : SpeedPack(hsv2rgb(float3(hsb.x, hsb.y, hsb.z * f1)));
    }

    // Ship the UNLIT color; diffuse application + snap + fog happen in PS.
    output.Color = float4(color, min(alphaOverride, Alpha));

	return output;
}

float FinishHash(float2 cell)
{
    return Random(dot(cell, float2(1.0, 7.31)));
}

float FinishNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(FinishHash(i), FinishHash(i + float2(1.0, 0.0)), f.x),
        lerp(FinishHash(i + float2(0.0, 1.0)), FinishHash(i + float2(1.0, 1.0)), f.x),
        f.y
    );
}

// Five-pointed star, negative inside.
float FinishStar(float2 p)
{
    float2 k1 = float2(0.809017, -0.587785);
    float2 k2 = float2(-0.809017, -0.587785);
    p.x = abs(p.x);
    p -= 2.0 * max(dot(k1, p), 0.0) * k1;
    p -= 2.0 * max(dot(k2, p), 0.0) * k2;
    p.x = abs(p.x);
    p.y -= 0.45;
    float2 edge = 0.45 * float2(0.587785, 0.809017) - float2(0.0, 1.0);
    float h = clamp(dot(p, edge) / dot(edge, edge), 0.0, 0.45);
    return length(p - edge * h) * sign(p.y * edge.x - p.x * edge.y);
}

float SparkleHash(float3 cell, float salt)
{
    return Random(dot(cell, float3(1.0, 7.31, 13.77)) + salt);
}

// View-dependent glints from specks of model-space size `size`, each tilted its own way.
float Sparkle(float3 p, float size, float3 normal, float3 halfway, float pixel)
{
    float3 cell = floor(p / size);
    float3 tilt = float3(SparkleHash(cell, 2.0), SparkleHash(cell, 3.0), SparkleHash(cell, 4.0)) - 0.5;
    float3 speck = normalize(normal + tilt * 1.4);
    return pow(saturate(abs(dot(speck, halfway))), 60.0) * saturate(size / pixel - 0.5);
}

// `pixel` is the model-space size of a screen pixel. Axes: +Z nose, +Y down, +X right.
float3 ApplyFinish(float3 base, float4 finish, float2 uv, float pixel)
{
    float4 slot = step(abs(finish.w - float4(0.0, 1.0, 2.0, 3.0)), float4(0.5, 0.5, 0.5, 0.5));
    float4 start = FinishStart0 * slot.x + FinishStart1 * slot.y + FinishStart2 * slot.z + FinishStart3 * slot.w;
    float4 middle = FinishMiddle0 * slot.x + FinishMiddle1 * slot.y + FinishMiddle2 * slot.z + FinishMiddle3 * slot.w;
    float4 end = FinishEnd0 * slot.x + FinishEnd1 * slot.y + FinishEnd2 * slot.z + FinishEnd3 * slot.w;
    float4 ink = FinishInk0 * slot.x + FinishInk1 * slot.y + FinishInk2 * slot.z + FinishInk3 * slot.w;
    float scale = dot(FinishScales, slot);

    float3 p = finish.xyz;
    float3 n = p / FinishHalfSize;

    float3 color = CosmeticGradient(lerp(base, start.rgb, start.a), middle, end, n);

    float pattern = floor(ink.a + 0.5);
    if (pattern > 0.0)
    {
        float cell = FinishHalfSize.z * 0.2 * scale;
        float2 q = uv / cell;
        float2 staggered = q + float2(frac(floor(q.y) * 0.5), 0.0);
        float2 f = frac(staggered) - 0.5;
        float d = -1.0; // signed distance to the pattern's edge in cells, positive inside

        if (pattern == 1.0) // checker
        {
            float2 c = abs(frac(q * 0.5) * 2.0 - 1.0) - 0.5;
            d = min(abs(c.x), abs(c.y)) * (c.x * c.y < 0.0 ? 1.0 : -1.0);
        }
        else if (pattern == 2.0) // racing stripes
        {
            float x = abs(p.x);
            float width = FinishHalfSize.x * min(scale, 2.5);
            d = min(x - 0.08 * width, 0.34 * width - x) / cell;
        }
        else if (pattern == 3.0) // diagonal stripes
        {
            d = (abs(frac((q.x + q.y) * 0.5) * 2.0 - 1.0) - 0.5) * 0.7;
        }
        else if (pattern == 4.0) // dots
        {
            d = 0.18 + 0.22 * FinishHash(floor(staggered)) - length(f);
        }
        else if (pattern == 5.0) // stars
        {
            d = -FinishStar(float2(f.x, -f.y));
        }
        else if (pattern == 6.0) // hexagons
        {
            float2 tile = float2(1.0, 1.732051);
            float2 a = q - tile * floor(q / tile) - tile * 0.5;
            float2 b = q - tile * 0.5;
            b = b - tile * floor(b / tile) - tile * 0.5;
            float2 h = abs(dot(a, a) < dot(b, b) ? a : b);
            d = max(h.x, dot(h, float2(0.5, 0.866025))) - 0.42;
        }
        else if (pattern == 7.0) // camo
        {
            float shade = FinishNoise(q * 0.8 + 17.0);
            color *= 1.0 - 0.45 * saturate((shade - 0.6) * cell / pixel + 0.5);
            d = (FinishNoise(q * 0.8) + 0.35 * FinishNoise(q * 2.1) - 0.8) * 0.7;
        }
        else if (pattern == 8.0) // flames from the nose
        {
            float along = 0.5 - 0.5 * n.z;
            float lick = (p.x + p.y) / cell * 0.7 + 0.25 * sin(along * 14.0);
            float taper = 1.0 - abs(frac(lick) * 2.0 - 1.0);
            float reach = 0.18 + taper * taper * (0.3 + 0.3 * FinishHash(float2(floor(lick), 0.0)));
            d = (reach * min(scale, 2.0) - along) * 2.0 * FinishHalfSize.z / cell;
        }
        else if (pattern == 9.0) // glitter
        {
            float size = FinishHalfSize.z * 0.022 * scale;
            float h = SparkleHash(floor(p / size), 1.0);
            // Past a pixel per speck, settle on the average coverage instead of shimmering.
            float coverage = lerp(0.45, step(0.55, h), saturate(size / pixel - 0.5));
            color = lerp(color, ink.rgb * (0.7 + 0.5 * frac(h * 7.0)), coverage);
            d = -cell;
        }
        else if (pattern == 10.0) // voronoi: ink seams between shaded cells
        {
            float2 at = q * 0.9;
            float2 home = floor(at);
            float2 within = frac(at);
            float nearest = 8.0;
            float second = 8.0;
            float shade = 0.0;
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    float2 other = float2(x, y);
                    float h = FinishHash(home + other);
                    float2 seed = other + float2(h, frac(h * 57.0)) * 0.8 + 0.1 - within;
                    float distance = length(seed);
                    if (distance < nearest)
                    {
                        second = nearest;
                        nearest = distance;
                        shade = frac(h * 13.0);
                    }
                    else
                        second = min(second, distance);
                }
            }
            color *= 0.7 + 0.5 * shade;
            d = 0.1 - (second - nearest);
        }
        else if (pattern == 13.0) // carbon fibre: 2x2 twill of rounded tows
        {
            float2 weave = q * 4.0;
            float2 tow = floor(weave);
            float across = fmod(abs(tow.x + tow.y), 4.0) < 2.0 ? frac(weave.x) : frac(weave.y);
            float bulge = sin(across * 3.14159);
            float fade = saturate(cell / pixel * 0.25 - 0.5);
            float sheen = fmod(abs(tow.x + tow.y), 4.0) < 2.0 ? 0.55 : 0.25;
            color = lerp(color * 0.45, color * 0.15 + ink.rgb * sheen * bulge, fade);
            d = -cell;
        }
        else // anodized and cel shading depend on the view; see MainPS
        {
            d = -cell;
        }

        color = lerp(color, ink.rgb, saturate(d * cell / pixel + 0.5));
    }

    // Damage darkening caps the HSV value, as VS_Darken did for the first stop.
    return color * min(1.0, Darken / max(max(color.r, color.g), max(color.b, 0.0001)));
}

float4 MainPS(VertexShaderOutput input) : SV_TARGET
{
    // Outside the branch: derivatives must be taken in uniform control flow (WGSL).
    float pixel = max(length(fwidth(input.Finish.xyz)), 0.0001);
    clip(input.GroundDistance);
    // Paint colour shipped from the vertex shader (c(r,g,b) for a normal poly). The lit
    // `color` below may be darkened by the diffuse/shadow pass; the shine tints from this.
    float3 paint = input.Color.rgb;
    float2 shiny = input.Shiny;
    float coat = 0.0;
    float glitter = 0.0;
    float pattern = 0.0;
    float4 ink = float4(0.0, 0.0, 0.0, 0.0);
    if (input.Finish.w > -0.5)
    {
        paint = ApplyFinish(paint, input.Finish, input.FinishUv, pixel);
        float4 slot = step(abs(input.Finish.w - float4(0.0, 1.0, 2.0, 3.0)), float4(0.5, 0.5, 0.5, 0.5));
        coat = floor(dot(FinishCoats, slot) + 0.5);
        ink = FinishInk0 * slot.x + FinishInk1 * slot.y + FinishInk2 * slot.z + FinishInk3 * slot.w;
        pattern = floor(ink.a + 0.5);
        glitter = pattern == 9.0 ? dot(FinishScales, slot) : 0.0;
        if (pattern == 11.0)
        {
            // The dye shifts towards the second colour at grazing angles.
            float facing = abs(dot(normalize(input.NormalWorld), normalize(CameraPosition - input.WorldPos.xyz)));
            float band = 0.12 * sin(input.Finish.z / FinishHalfSize.z * 4.0 / dot(FinishScales, slot));
            paint = lerp(paint, ink.rgb, smoothstep(0.1, 0.9, 1.0 - facing + band));
        }
        if (coat == 1.0 && shiny.x <= 0.0)
            shiny = float2(1.0, 0.85);
    }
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

        if (pattern == 12.0)
            diff = floor(diff * 2.0 + 0.5) * 0.5;

        // Apply the combined diffuse exactly once, then snap.
        ApplyDiffuseFactor(color, diff, EnvironmentLight);
        VS_Snap(color, SnapColor);
    }

    if (coat == 2.0 || glitter > 0.0 || pattern == 11.0 || pattern == 12.0)
    {
        float3 n = normalize(input.NormalWorld);
        float3 v = normalize(CameraPosition - input.WorldPos.xyz);
        float3 halfway = normalize(v + normalize(float3(0.45, -0.6, 0.65)));
        if (pattern == 11.0)
            color += pow(saturate(abs(dot(n, halfway))), 8.0) * (paint * 0.6 + 0.1);
        if (pattern == 12.0)
        {
            // Hard-edged tones: flat faces get their bands from the height on the car.
            float light = 0.5 * abs(dot(n, halfway)) + 0.5 - 0.5 * input.Finish.y / FinishHalfSize.y;
            float3 shadow = color * 0.55;
            color = light > 0.78 ? lerp(color, ink.rgb, 0.7) : (light > 0.45 ? color : shadow);
        }
        if (coat == 2.0)
        {
            float size = FinishHalfSize.z * 0.014;
            float grain = SparkleHash(floor(input.Finish.xyz / size), 5.0) - 0.5;
            color *= 1.0 + 0.2 * grain * saturate(size / pixel - 0.5);
            color += Sparkle(input.Finish.xyz, size, n, halfway, pixel) * (paint * 0.7 + 0.45);
        }
        if (glitter > 0.0)
        {
            float size = FinishHalfSize.z * 0.022 * glitter;
            color += Sparkle(input.Finish.xyz, size, n, halfway, pixel) * (ink.rgb * 0.7 + 0.6);
        }
        color = saturate(color);
    }

    if (shiny.x > 0.0)
    {
        float shine = max(shiny.x, 0.0);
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
        float bright = max(shiny.y, 0.0);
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
