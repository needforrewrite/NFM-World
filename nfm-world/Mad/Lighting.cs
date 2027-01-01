using System.Diagnostics.CodeAnalysis;
using NFMWorld.Graphics;
using NFMWorld.Shaders;
using NFMWorldLibrary;

namespace NFMWorld;

public class Lighting
{
    public IReadOnlyList<Camera> LightCameras;
    public IReadOnlyList<IRenderTarget?> ShadowMaps;

    /// <summary>
    /// Describes the current render pass (shadow cascade or main colour pass).
    /// Replaces the boolean <see cref="IsCreateShadowMap"/> plus cascade-index pattern.
    /// </summary>
    public RenderPass RenderPass { get; }

    [MemberNotNullWhen(true, nameof(CascadeLightCamera))]
    public bool IsCreateShadowMap => RenderPass.IsShadow;

    public int NumCascade => RenderPass.CascadeIndex;

    public int TotalCascades => RenderPass.TotalCascades;

    /// <summary>
    /// New-style constructor using <see cref="RenderPass"/>.
    /// </summary>
    public Lighting(
        IReadOnlyList<Camera> lightCameras,
        IReadOnlyList<IRenderTarget?> shadowMaps,
        RenderPass renderPass
    )
    {
        LightCameras = lightCameras;
        ShadowMaps = shadowMaps;
        RenderPass = renderPass;

        if (renderPass.IsShadow && renderPass.CascadeIndex >= 0)
        {
            CascadeLightCamera = LightCameras[renderPass.CascadeIndex];
        }
    }

    /// <summary>
    /// Legacy constructor. Prefer the <see cref="RenderPass"/>-based overload.
    /// </summary>
    public Lighting(
        IReadOnlyList<Camera> lightCameras,
        IRenderTarget?[] shadowMaps,
        bool isCreateShadowMap = false,
        int numCascade = -1,
        int totalCascades = 3
        )
        : this(
            lightCameras,
            shadowMaps,
            isCreateShadowMap
                ? NFMWorld.RenderPass.Shadow(numCascade, totalCascades)
                : NFMWorld.RenderPass.Main(totalCascades)
        )
    {
    }

    public Camera? CascadeLightCamera;

    // Sets the shadow-related uniforms shared by every shader that samples the cascade shadow
    // maps, using the slots in parameters, resolved once per shader program at
    // Effects.Initialize (see ShadowMapParameters below) rather than by name here per draw.
    internal void SetShadowMapParameters(ICommandBuffer cb, ShadowMapParameters parameters)
    {
        SetShadowUniforms(cb, parameters);
        BindShadowMaps(cb, parameters);
    }

    internal void BindShadowMaps(ICommandBuffer cb, ShadowMapParameters parameters)
    {
        if (ShadowMaps.Count > 0)
            parameters.ShadowMap0.SetValue(cb, ShadowMaps[0]?.ColorTexture, Effects.ShadowMapSampler);
        if (ShadowMaps.Count > 1)
            parameters.ShadowMap1.SetValue(cb, ShadowMaps[1]?.ColorTexture, Effects.ShadowMapSampler);
        if (ShadowMaps.Count > 2)
            parameters.ShadowMap2.SetValue(cb, ShadowMaps[2]?.ColorTexture, Effects.ShadowMapSampler);
    }

    internal void SetShadowUniforms(ICommandBuffer cb, ShadowMapParameters parameters)
    {
        // LightViewProj is the *sampling* half of shadow mapping: the pixel shader uses it to find the
        // texel a world point occupies in the cascade, while the cascade itself was written using the
        // light camera's View and Projection *separately* (Submesh.Render's shadow branch). That split
        // is what makes this the right place to correct the V convention, and the only place - the
        // correction cannot disturb the pass that produced the map.
        //
        // The correction is one sign, and it is needed because the shaders are shared across backends
        // whose framebuffer origins differ. CascadeShadow flips Y for a top-left origin (D3D,
        // Metal, and FNA - whose MojoShader flipped Y in the vertex shader so that its GL targets came
        // out top-down too) and mirrored for a bottom-left one (our GL backends, which have no
        // equivalent flip in the emitted GLSL). Negating the second *column* negates
        // lightingPosition.y, so the shader's own `1 - y` then lands where it should: the OpenGL smoke
        // replays this exact lookup and asserts the depth it finds, so a regression here fails a test
        // rather than quietly shifting every shadow in the world by a mirror.
        var flipShadowSampleV = GameSparker.GraphicsDevice.HasBottomLeftFramebufferOrigin;

        if (LightCameras.Count > 0)
            SetShadowMatrix(
                cb,
                parameters.LightViewProj0,
                ShadowSampleMatrix(LightCameras[0].ViewProjectionMatrix, flipShadowSampleV)
            );
        if (LightCameras.Count > 1)
            SetShadowMatrix(
                cb,
                parameters.LightViewProj1,
                ShadowSampleMatrix(LightCameras[1].ViewProjectionMatrix, flipShadowSampleV)
            );
        if (LightCameras.Count > 2)
            SetShadowMatrix(
                cb,
                parameters.LightViewProj2,
                ShadowSampleMatrix(LightCameras[2].ViewProjectionMatrix, flipShadowSampleV)
            );

        // NumCascades gates shadow-map *sampling* in Mad.fxh's PS_ShadowAmount. It must only be
        // non-zero when the cascade textures are actually bound - a shader sampling an unbound
        // sampler gets D3D11's zero-fill, i.e. "the shadow map is empty, everything is in shadow",
        // halving the brightness of anything inside the light frustum (PS_ApplyShadowing) and
        // flattening the whole scene. It is declared `float` in Mad.fxh, hence
        // FloatEffectParameter: SetUniform copies raw bytes straight into the parameter's value
        // storage with no type conversion, so writing an int would land a denormal and read as 0.
        var usableShadowMaps = 0;

        for (var i = 0; i < ShadowMaps.Count && i < TotalCascades; i++)
        {
            if (ShadowMaps[i] is not null)
            {
                usableShadowMaps++;
            }
        }

        parameters.NumCascades.SetValue(cb, usableShadowMaps);
        parameters.LightDirection.SetValue(cb, World.LightDirection);
    }

    private static void SetShadowMatrix(ICommandBuffer cb, Float4x4EffectParameter parameter, Matrix matrix)
    {
        ReadOnlySpan<float> values =
        [
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44
        ];
        parameter.SetValue(cb, values);
    }

    private static Matrix ShadowSampleMatrix(Matrix lightViewProjection, bool flipShadowSampleV)
    {
        if (!flipShadowSampleV)
            return lightViewProjection;

        // Column 1, not row 1: the shaders use row-vector math - mul(worldPos, lightViewProj) - so
        // the y output is the second column. This is the same convention SetUniform's matrix
        // transpose rests on, seen from the other side.
        lightViewProjection.M12 = -lightViewProjection.M12;
        lightViewProjection.M22 = -lightViewProjection.M22;
        lightViewProjection.M32 = -lightViewProjection.M32;
        lightViewProjection.M42 = -lightViewProjection.M42;

        return lightViewProjection;
    }
}

// Resolves the shadow uniforms and textures one shader program declares, against that
// program's own reflection - the same slot model as the generated parameter packs (see
// ShaderParameters.cs in the graphics abstraction). Constructed once per program at
// Effects.Initialize and reused on every draw; the struct holds only the resolved slot
// wrappers, never the reflection itself, so no static reference to a reflection is kept
// and no name is scanned per draw. A slot of -1 means the program does not declare that
// uniform or texture (or the compiler optimized it out) and every write no-ops on it.
internal readonly struct ShadowMapParameters
{
    internal ShadowMapParameters(ShaderReflection reflection)
    {
        LightViewProj0 = new Float4x4EffectParameter(SlotOf(reflection, "LightViewProj0"));
        LightViewProj1 = new Float4x4EffectParameter(SlotOf(reflection, "LightViewProj1"));
        LightViewProj2 = new Float4x4EffectParameter(SlotOf(reflection, "LightViewProj2"));
        NumCascades = new FloatEffectParameter(SlotOf(reflection, "NumCascades"));
        LightDirection = new Float3EffectParameter(SlotOf(reflection, "LightDirection"));
        ShadowMap0 = new TextureEffectParameter(TextureSlotOf(reflection, "ShadowMap0"));
        ShadowMap1 = new TextureEffectParameter(TextureSlotOf(reflection, "ShadowMap1"));
        ShadowMap2 = new TextureEffectParameter(TextureSlotOf(reflection, "ShadowMap2"));
    }

    public Float4x4EffectParameter LightViewProj0 { get; }
    public Float4x4EffectParameter LightViewProj1 { get; }
    public Float4x4EffectParameter LightViewProj2 { get; }
    public FloatEffectParameter NumCascades { get; }
    public Float3EffectParameter LightDirection { get; }
    public TextureEffectParameter ShadowMap0 { get; }
    public TextureEffectParameter ShadowMap1 { get; }
    public TextureEffectParameter ShadowMap2 { get; }

    private static int SlotOf(ShaderReflection reflection, string name)
    {
        foreach (var uniform in reflection.Uniforms)
        {
            if (uniform.Name == name)
                return uniform.Slot;
        }

        return -1;
    }

    private static int TextureSlotOf(ShaderReflection reflection, string name)
    {
        foreach (var texture in reflection.Textures)
        {
            if (texture.Name == name)
                return texture.Slot;
        }

        return -1;
    }
}
