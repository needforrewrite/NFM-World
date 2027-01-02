using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>Fills MeshPass.fxh's block, which every Poly.fx and Line.fx pipeline reads.</summary>
internal static class MeshPass
{
    /// <summary>
    /// Writes the values shared by the mesh and line draws that follow, until the next call. Leaves a pipeline bound
    /// that the caller is expected to replace.
    /// </summary>
    public static void Write(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (lighting?.IsCreateShadowMap == true)
        {
            // The shadow map holds the depths the sun sees, and the main pass looks them up with the same camera's
            // LightViewProj. The view camera here would leave no shadows at all.
            var light = lighting.CascadeLightCamera!;
            cb.SetPipeline(Effects.PolyShadowPipeline);
            Effects.PolyShadowParameters.View.SetValue(cb, light.ViewMatrix);
            Effects.PolyShadowParameters.Projection.SetValue(cb, light.ProjectionMatrix);

            return;
        }

        // Line.fx has the same block, so Poly's slots fill it for both.
        var p = Effects.PolyParameters;
        cb.SetPipeline(Effects.PolyPipeline);
        p.View.SetValue(cb, camera.ViewMatrix);
        p.Projection.SetValue(cb, camera.ProjectionMatrix);
        p.ViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.CameraPosition.SetValue(cb, camera.Position);
        p.SnapColor.SetValue(cb, World.Snap);
        p.SkyColor.SetValue(cb, World.Sky.Snap(World.Snap));
        p.GroundColor.SetValue(cb, World.GroundColor.Snap(World.Snap));
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.EnvironmentLight.SetValue(cb, new Vector2(World.BlackPoint, World.WhitePoint));
        p.LightDirection.SetValue(cb, World.LightDirection);

        // The shader's own default (0.0005) is an order of magnitude too large for the light cameras' depth range
        // (Near 50 / Far 1000000 normalizes to ~d/1e6, so 0.0005 already means ~500 world units of occlusion) and
        // leaves almost everything lit.
        p.DepthBias.SetValue(cb, 0.00005f);

        if (lighting is not null)
            lighting.SetShadowUniforms(cb, Effects.PolyShadowMapParameters);
        else
            p.NumCascades.SetValue(cb, 0f);

        p.HalfThickness.SetValue(cb, World.OutlineThickness);
        p.PixelOutlineMask.SetValue(cb, World.PixelOutlines ? 1f : 0f);
        p.PixelOriginBottomLeft.SetValue(cb, GameSparker.GraphicsDevice.HasBottomLeftFramebufferOrigin ? 1f : 0f);
        p.OutlineClassicCutoffDistance.SetValue(cb, World.OutlineClassicCutoffDistance);
        p.OutlineFalloffStartDistance.SetValue(cb, World.OutlineFalloffStartDistance);
        var (cutoffDistance, linearFadeStartDistance, linearFadeStartThickness, inverseLinearFadeLength) =
            GetOutlineFalloffCutoffParameters();
        p.OutlineFalloffCutoffDistance.SetValue(cb, cutoffDistance);
        p.OutlineFalloffLinearFadeStartDistance.SetValue(cb, linearFadeStartDistance);
        p.OutlineFalloffLinearFadeStartThickness.SetValue(cb, linearFadeStartThickness);
        p.OutlineFalloffInverseLinearFadeLength.SetValue(cb, inverseLinearFadeLength);
    }

    private static (
        float CutoffDistance,
        float LinearFadeStartDistance,
        float LinearFadeStartThickness,
        float InverseLinearFadeLength
        ) GetOutlineFalloffCutoffParameters()
    {
        const float epsilon = 0.0001f;
        var outlineThickness = MathF.Max(World.OutlineThickness, 0f);
        var falloffStartDistance = MathF.Max(World.OutlineFalloffStartDistance, epsilon);
        var minimumVisibleThickness = MathF.Max(World.OutlineMinimumVisibleThickness, epsilon);

        // Inverse-depth sizing reaches the minimum at this width-dependent depth. Replace
        // its final section with a linear fade so it reaches zero without a hard pop.
        var cutoffDistance = falloffStartDistance * outlineThickness / minimumVisibleThickness;
        var linearFadeStartDistance = MathF.Max(
            falloffStartDistance,
            cutoffDistance - MathF.Max(World.OutlineLinearFadeDistance, 0f)
        );
        var linearFadeLength = MathF.Max(cutoffDistance - linearFadeStartDistance, epsilon);
        var linearFadeStartThickness = outlineThickness * MathF.Min(1f, falloffStartDistance / linearFadeStartDistance);

        return (
            cutoffDistance,
            linearFadeStartDistance,
            linearFadeStartThickness,
            1f / linearFadeLength
        );
    }
}
