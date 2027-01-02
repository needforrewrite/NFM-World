// What every Poly.fx and Line.fx draw of one pass shares. MeshPass.Write fills it once per
// RenderQueue flush, so nothing that varies between draws belongs here.
//
// Both shaders read the same buffer, so the block cannot differ between them. Order the members so
// that no float2 or float3 needs padding before it: std140 and packoffset disagree about it.
#define MESH_PASS_UNIFORMS

cbuffer PassUniforms : register(b1)
{
    // The cascade's light camera in a shadow pass.
    float4x4 View;
    float4x4 Projection;
    float4x4 ViewProj;
    float4x4 LightViewProj0;
    float4x4 LightViewProj1;
    float4x4 LightViewProj2;
    float3 LightDirection;
    float DepthBias; // see Mad.fxh
    float3 CameraPosition;
    float NumCascades;
    float3 SnapColor;
    float FogDistance;
    // Fake reflection: the sky/ground colours a shiny poly's reflected view ray is tinted by.
    float3 SkyColor;
    // log2 of the normalized fog density (see VS_ApplyFog). The log2 is folded on the CPU so the
    // pixel shader pays one exp2 per pixel instead of a log2 + exp2 pair.
    float FogLogDensity;
    float3 GroundColor;
    float HalfThickness;
    float3 FogColor;
    // 1 = aliased pixel-exact (Bresenham-style) lines, 0 = smooth quads.
    float PixelOutlineMask;
    float2 EnvironmentLight;
    // 1 when SV_Position's y runs bottom-up (GL backends), 0 for top-down (D3D).
    float PixelOriginBottomLeft;
    float OutlineClassicCutoffDistance;
    float OutlineFalloffStartDistance;
    float OutlineFalloffCutoffDistance;
    float OutlineFalloffLinearFadeStartDistance;
    float OutlineFalloffLinearFadeStartThickness;
    float OutlineFalloffInverseLinearFadeLength;
};
