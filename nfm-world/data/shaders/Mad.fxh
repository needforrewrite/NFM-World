void VS_UnpackParameters(in float4 parameters, out bool getsShadowed, out float alphaOverride, out bool isFullbright, out bool glow)
{
    getsShadowed = parameters.x > 0.0f;
    alphaOverride = parameters.y;
    isFullbright = parameters.z > 0.0f;
    glow = parameters.w > 0.0f;
}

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

float3 StageSpeedRgb(float3 color, float3 snap, float faceFlag)
{
    if (abs(faceFlag - 0.5) < 0.25)
        return color;

    float3 rgb = floor(color * 255.0 + 0.5);
    rgb = clamp(floor(rgb + rgb * (snap * 255.0 / 100.0)), 0.0, 255.0);
    float factor = faceFlag > 0.5 ? 10.89 : 10.86;
    return SpeedPack(rgb * (factor / 255.0));
}

// All components are in the range [0…1], including hue.
float3 rgb2hsv(float3 c)
{
    float4 K = float4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
    float4 p = lerp(float4(c.bg, K.wz), float4(c.gb, K.xy), step(c.b, c.g));
    float4 q = lerp(float4(p.xyw, c.r), float4(c.r, p.yzx), step(p.x, c.r));

    float d = q.x - min(q.w, q.y);
    float e = 1.0e-10;
    return float3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
}

// All components are in the range [0…1], including hue.
float3 hsv2rgb(float3 c)
{
    float4 K = float4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
    float3 p = abs(frac(c.xxx + K.xyz) * 6.0 - K.www);
    return c.z * lerp(K.xxx, clamp(p - K.xxx, 0.0, 1.0), c.y);
}

void VS_ColorCorrect(inout float3 color)
{
    // float3 hsv = rgb2hsv(color);
    // hsv.z *= 0.9;
    // color = hsv2rgb(hsv);
}

// Get uniquely looking random float between 0 and 1 from float input without using bitwise operations (not supported in vs_3_0)
float Random(float input)
{
    return frac(sin(input * 12.9898) * 43758.5453);
}

float VS_GroundDistance(float3 position, float4x4 world, float4 parameters2)
{
    // Measure the authored surface before decal and outline offsets.
    return parameters2.y + parameters2.z * mul(float4(position, 1), world).y;
}

void VS_DecalOffset(
    inout float3 position,
    in float3 normal,
    in float decalOffset
) {
    // DecalOffset is negative to pull away from surface, positive to push into it
    // Multiply by the sign to control direction
    position = position - normal * decalOffset * 0.1;
}

void VS_Expand(
    inout float3 position,
    in float3 acentroid,
    in float randomFloat
) {
    // Translate vertex around centroid by a random factor between -15 and 15 units

    float3 direction = normalize(position - acentroid);
    float3 randomScale = float3(
        15.0 - Random(acentroid.x + randomFloat) * 30.0,
        15.0 - Random(acentroid.y + randomFloat) * 30.0,
        15.0 - Random(acentroid.z + randomFloat) * 30.0
    );
    position = position + direction * randomScale;
}

void VS_Darken(
    inout float3 color,
    in float darken
) {
    float3 hsv = rgb2hsv(color);
    if (hsv.z > darken)
    {
        hsv.z = darken;
        color = hsv2rgb(hsv);
    }
}

void VS_Snap(
    inout float3 color,
    in float3 snapColor
)
{
    color += (color * (snapColor * 255.0 / 100.0));
    // clamp to 1.0
    color = min(color, float3(1.0, 1.0, 1.0));
}

// Two or three stop gradient over a model. `n` is the position in half-bounds from the centre
// (+Z nose, +Y down, +X right); middle.a says there is a third stop, end.a is the FinishShape.
float3 CosmeticGradient(float3 base, float4 middle, float4 end, float3 n)
{
    float shape = floor(end.a + 0.5);
    if (shape == 0.0)
        return base;

    float t = 0.0;
    if (shape == 1.0)
        t = 0.5 - 0.5 * n.z;
    else if (shape == 2.0)
        t = 0.5 + 0.5 * n.x;
    else if (shape == 3.0)
        t = abs(n.x);
    else if (shape == 4.0)
        t = length(n.xz);
    else if (shape == 5.0)
        t = 0.5 + 0.5 * n.y;
    t = saturate(t);

    float3 mid = lerp((base + end.rgb) * 0.5, middle.rgb, middle.a);
    return lerp(lerp(base, mid, saturate(t * 2.0)), end.rgb, saturate(t * 2.0 - 1.0));
}

// Squared length of an edge seen along the light over its squared length.
float EdgeFlatness(float3 edge, float3 light)
{
    float lengthSq = dot(edge, edge);
    float along = dot(edge, light);
    return lengthSq > 0.0 ? 1.0 - along * along / lengthSq : 1.0;
}

// NFMM's polygon brightness (Plane.d's projf / deltaf + 0.3), as the diffuse factor that
// ApplyDiffuseFactor turns back into it. It is not a dot(n, L): it goes by the first triangle's
// edges, and is clamped by the model's kind. Edges and modes come from PolyShading.Encode.
float PolygonShade(
    in float4 edge0,
    in float4 edge1,
    in float4x4 world,
    in float3 centroidWorld,
    in float3 normalWorld,
    in float3 lightDirection,
    in float3 cameraPosition,
    in float2 environmentLight,
    out float shadowable
)
{
    float mode = edge0.w; // 0 plain, 1 stonecold, 2 stonecold and the same from below, 3 unshadowed
    float3 light = normalize(lightDirection);
    float facing = dot(normalWorld, light);
    bool below = abs(facing) > 0.01
        && sign(facing) != sign(dot(normalWorld, centroidWorld - cameraPosition));
    // The unlit side always lies in its own shadow, and edge-on faces flicker.
    shadowable = !below && abs(facing) >= 0.05 && mode < 2.5 ? 1.0 : 0.0;

    float3 a = mul(float4(edge0.xyz, 0), world).xyz;
    float3 b = mul(float4(edge1.xyz, 0), world).xyz;
    float shade = EdgeFlatness(a, light) * EdgeFlatness(b, light) * EdgeFlatness(b - a, light) + 0.3;

    if (mode < 0.5)
        shade = clamp(shade, 0.6, 1.0);
    else
        shade = max(min(shade, 1.0) * (shade >= 1.27 ? 0.89 : 0.86), 0.37);
    if (edge1.w > 0.0)
        shade = edge1.w;
    if (below && mode < 1.5)
        shade = mode < 0.5 ? 0.6 : 0.32;

    return saturate((shade - environmentLight.x) / max(environmentLight.y, 0.0001));
}

// Applies a diffuse factor to color exactly once (ambient + directional term).
void ApplyDiffuseFactor(
    inout float3 color,
    in float diff,
    in float2 EnvironmentLight
)
{
    color = (EnvironmentLight.x + EnvironmentLight.y * diff) * color;
}

// FogLogDensity is log2 of the fog density, normalized on the CPU (see World.FogLogDensity).
// pow(density, t) is exactly exp2(t * log2(density)), so folding the (uniform) log2 into the
// constant leaves the result unchanged while replacing a per-pixel log2 + exp2 pair with a
// single exp2.
// OpenNFMM thresholds are FadeFrom, then every FadeFrom/2, capped at 16 steps; this is the
// continuous equivalent (n = 2*d/FadeFrom - 1, clamped to [0, 16]).
void VS_ApplyFog(
    inout float3 color,
    in float ViewLength,
    in float3 FogColor,
    in float FogDistance,
    in float FogLogDensity
)
{
	float steps = clamp((ViewLength - FogDistance * 0.5) / (FogDistance * 0.5), 0.0, 16.0);
	float f = exp2(steps * FogLogDensity);

	color = color * float3(f, f, f) + FogColor * float3(1.0 - f, 1.0 - f, 1.0 - f);
}

float4x4 LightViewProj0;
#if SM6
Texture2D ShadowMap0 : register(t0);
SamplerState ShadowMapSampler0 : register(s0);
#else
texture ShadowMap0;
sampler ShadowMapSampler0 = sampler_state
{
    MipFilter = POINT;
    MinFilter = POINT;
    MagFilter = POINT;
    Texture = <ShadowMap0>;
    AddressU = Clamp;
    AddressV = Clamp;
};
#endif
float4x4 LightViewProj1;
#if SM6
Texture2D ShadowMap1 : register(t1);
SamplerState ShadowMapSampler1 : register(s1);
#else
texture ShadowMap1;
sampler ShadowMapSampler1 = sampler_state
{
    MipFilter = POINT;
    MinFilter = POINT;
    MagFilter = POINT;
    Texture = <ShadowMap1>;
    AddressU = Clamp;
    AddressV = Clamp;
};
#endif
float4x4 LightViewProj2;
#if SM6
Texture2D ShadowMap2 : register(t2);
SamplerState ShadowMapSampler2 : register(s2);
#else
texture ShadowMap2;
sampler ShadowMapSampler2 = sampler_state
{
    MipFilter = POINT;
    MinFilter = POINT;
    MagFilter = POINT;
    Texture = <ShadowMap2>;
    AddressU = Clamp;
    AddressV = Clamp;
};
#endif
// Shadow-map depth bias, in normalized shadow-map depth (range [0..1]).
//   Too small -> shadow acne (shimmering self-shadow on lit faces).
//   Too large -> peter-panning (shadow detaches / slides off its caster).
// Lowered from 0.25, which was ~1/4 of the whole depth range and made shadows
// detached and inaccurate. Tune in the 0.0005 .. 0.003 range; raise only until
// acne disappears, no further.
// NOTE: if DepthBias is also set from host/C# code, that value overrides this
// default — lower it there too.
float DepthBias = 0.0005f;
float NumCascades = 3;
float3 LightDirection;

#if SM6
void applyShadowingSingle(
    in float4 worldPos,
    in float4x4 lightViewProj,
    in Texture2D shadowMapTexture,
    in SamplerState shadowMapSampler,
    out bool isInLight,
    out bool isShadowed
)
{
    isShadowed = false;

    // Find the position of this pixel in light space
    float4 lightingPosition = mul(worldPos, lightViewProj);

    // Find the position in the shadow map for this pixel
    float2 shadowTexCoord = 0.5 * lightingPosition.xy /
                            lightingPosition.w + float2( 0.5, 0.5 );
    shadowTexCoord.y = 1.0f - shadowTexCoord.y;

    // Only apply shadows if we're inside the light's view frustum
    if (shadowTexCoord.x >= 0.0 && shadowTexCoord.x <= 1.0 &&
        shadowTexCoord.y >= 0.0 && shadowTexCoord.y <= 1.0 &&
        lightingPosition.z > 0.0)
    {
        // Get the current depth stored in the shadow map
        float shadowdepth = shadowMapTexture.Sample(shadowMapSampler, shadowTexCoord).r;

        // Calculate the current pixel depth
        // The bias is used to prevent floating point errors that occur when
        // the pixel of the occluder is being drawn
        float ourdepth = (lightingPosition.z / lightingPosition.w);

        // Slope-scaled bias from light-space depth derivatives
        float dzdx = ddx(ourdepth);
        float dzdy = ddy(ourdepth);
        float slopeFactor = sqrt(dzdx * dzdx + dzdy * dzdy);
        float bias = DepthBias + clamp(slopeFactor * 1.0, 0.0, 0.01); // slope-scaled add-on (0 .. 0.01)

        ourdepth -= bias;

        // Check to see if this pixel is in front or behind the value in the shadow map
        if (shadowdepth < ourdepth)
        {
            // This pixel is occluded from the light
            isShadowed = true;
        }

        isInLight = true;
    } else {
        isInLight = false;
    }
}
#else
void applyShadowingSingle(
    in float4 worldPos,
    in float4x4 lightViewProj,
    in sampler shadowMapSampler,
    out bool isInLight,
    out bool isShadowed
)
{
    isShadowed = false;

    // Find the position of this pixel in light space
    float4 lightingPosition = mul(worldPos, lightViewProj);

    // Find the position in the shadow map for this pixel
    float2 shadowTexCoord = 0.5 * lightingPosition.xy /
                            lightingPosition.w + float2( 0.5, 0.5 );
    shadowTexCoord.y = 1.0f - shadowTexCoord.y;

    // Only apply shadows if we're inside the light's view frustum
    if (shadowTexCoord.x >= 0.0 && shadowTexCoord.x <= 1.0 &&
        shadowTexCoord.y >= 0.0 && shadowTexCoord.y <= 1.0 &&
        lightingPosition.z > 0.0)
    {
        // Get the current depth stored in the shadow map
        float shadowdepth = tex2D(shadowMapSampler, shadowTexCoord).r;

        // Calculate the current pixel depth
        // The bias is used to prevent floating point errors that occur when
        // the pixel of the occluder is being drawn
        float ourdepth = (lightingPosition.z / lightingPosition.w);

        // Slope-scaled bias from light-space depth derivatives
        float dzdx = ddx(ourdepth);
        float dzdy = ddy(ourdepth);
        float slopeFactor = sqrt(dzdx * dzdx + dzdy * dzdy);
        float bias = DepthBias + clamp(slopeFactor * 1.0, 0.0, 0.01); // slope-scaled add-on (0 .. 0.01)

        ourdepth -= bias;

        // Check to see if this pixel is in front or behind the value in the shadow map
        if (shadowdepth < ourdepth)
        {
            // This pixel is occluded from the light
            isShadowed = true;
        }

        isInLight = true;
    } else {
        isInLight = false;
    }
}
#endif

bool PS_IsShadowed(
    in float4 worldPos,
    in float3 faceNormal
)
{
    if (NumCascades > 0)
    {
        // How much does this surface face the light?
        // LightDirection points TOWARD the light (e.g. (0,1,0) = light above).
        // A dot product near 0 means the surface is parallel to the light rays
        // — these are the surfaces that flicker. Skip shadowing for them.
        float NdotL = abs(dot(faceNormal, LightDirection));

        // Threshold below which we consider the surface too parallel to shadow reliably.
        // 0.1 ≈ surfaces within ~84° of the light direction are excluded.
        if (NdotL >= 0.05)
        {
            bool isInLight0 = false;
            bool isShadowed0 = false;
            #if SM6
            applyShadowingSingle(worldPos, LightViewProj0, ShadowMap0, ShadowMapSampler0, isInLight0, isShadowed0);
            #else
            applyShadowingSingle(worldPos, LightViewProj0, ShadowMapSampler0, isInLight0, isShadowed0);
            #endif
            if (isInLight0) return isShadowed0;

            if (NumCascades > 1)
            {
                bool isInLight1 = false;
                bool isShadowed1 = false;
                #if SM6
                applyShadowingSingle(worldPos, LightViewProj1, ShadowMap1, ShadowMapSampler1, isInLight1, isShadowed1);
                #else
                applyShadowingSingle(worldPos, LightViewProj1, ShadowMapSampler1, isInLight1, isShadowed1);
                #endif
                if (isInLight1) return isShadowed1;

                if (NumCascades > 2)
                {
                    bool isInLight2 = false;
                    bool isShadowed2 = false;
                    #if SM6
                    applyShadowingSingle(worldPos, LightViewProj2, ShadowMap2, ShadowMapSampler2, isInLight2, isShadowed2);
                    #else
                    applyShadowingSingle(worldPos, LightViewProj2, ShadowMapSampler2, isInLight2, isShadowed2);
                    #endif
                    if (isInLight2) return isShadowed2;
                }
            }
        }
    }

    return false;
}

// Legacy path for fullbright shaders (terrain) with no diffuse term: darken
// the color once where the pixel is shadowed. Used by Ground.fx / Mountains.fx.
void PS_ApplyShadowing(
    inout float3 diffuse,
    in float4 worldPos,
    in float3 faceNormal
)
{
    if (PS_IsShadowed(worldPos, faceNormal))
    {
        diffuse = diffuse * float3(0.5, 0.5, 0.5);
    }
}
