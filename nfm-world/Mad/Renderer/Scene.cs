using NFMWorld.Graphics;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld;

public class Scene : IDisposable
{
    private readonly IGraphicsDevice _graphicsDevice;
    private Camera _camera;
    private readonly IReadOnlyList<Camera> _lightCameras;
    public readonly List<GameObject> Objects;
    private readonly RenderQueue _renderQueue;
    private bool _disposed;

    public Camera ActiveCamera
    {
        get => _camera;
        set => _camera = value;
    }

    public Scene(
        IGraphicsDevice graphicsDevice,
        IEnumerable<GameObject> objects,
        Camera camera,
        IReadOnlyList<Camera> lightCameras
    )
    {
        _graphicsDevice = graphicsDevice;
        _camera = camera;
        _lightCameras = lightCameras;
        Objects = [.. objects];
        _renderQueue = new RenderQueue(graphicsDevice);
    }

    /// <summary>
    /// Records this scene's draws into <paramref name="cb"/> - the single command buffer the
    /// caller acquired for this frame (see <see cref="IGraphicsDevice.AcquireCommandBuffer"/>'s
    /// "one at a time" rule; this method itself never acquires or submits one).
    /// </summary>
    public void Render(ICommandBuffer cb, float alpha, bool useShadowMapping, bool clearRenderBuffer = true)
    {
        using (FrameProfile.Measure(FrameProfilePhase.ScenePrepare))
        {
            _renderQueue.Clear();
            _camera.OnBeforeRender(alpha);

            foreach (var lightCamera in _lightCameras)
                lightCamera.OnBeforeRender(alpha);

            foreach (var renderable in Objects)
                renderable.OnBeforeRender(alpha);
        }

        // TODO(Milestone 5 Stage B follow-up): the old code set BlendState.Opaque/
        // DepthStencilState.Default here as scene-wide defaults before each render element applied
        // its own state. The new IPipelineState model bakes blend/depth/rasterizer state into each
        // pipeline at creation time instead (see PipelineDesc), so there's no equivalent "set a
        // default, let each draw override it" call on ICommandBuffer - each render element's own
        // pipeline is now the single source of truth for its blend/depth state.

        var totalCascades = Math.Min(_lightCameras.Count, GameSparker.NumCascades);

        if (useShadowMapping && totalCascades > 0)
        {
            for (var i = 0; i < totalCascades; i++)
            {
                var shadowTarget = i < GameSparker.ShadowRenderTargets.Count ? GameSparker.ShadowRenderTargets[i] : null;

                if (shadowTarget is null)
                    continue;

                cb.SetRenderTarget(shadowTarget);
                cb.SetViewport(new Viewport(0, 0, GameSparker.ShadowResolution, GameSparker.ShadowResolution));
                cb.SetScissorRect(new ScissorRect(0, 0, GameSparker.ShadowResolution, GameSparker.ShadowResolution));
                cb.Clear(ClearOptions.Color | ClearOptions.Depth, new ColorRgba(1f, 1f, 1f, 1f));
                RenderInternal(cb, RenderPass.Shadow(i, totalCascades));
            }

            cb.SetRenderTarget(null);
            cb.SetViewport(new Viewport(0, 0, _graphicsDevice.Swapchain.Width, _graphicsDevice.Swapchain.Height));
            GameSparker.Game.SetFullScreenScissor(cb);
        }

        // All stencil bits set: nothing covers the ground or sky yet (see Effects.GroundVisible).
        if (clearRenderBuffer)
        {
            // The sky draws last and only over uncovered pixels, so the background has to be cleared to its colour
            // here (it used to clear the target itself, which would wipe the scene once drawn last).
            var sky = false;

            foreach (var obj in Objects)
                sky |= obj is ClientStageRenderer { sky: not null };

            var background = sky
                ? Sky.BackgroundColor
                : new Vector3(Color.CornflowerBlue.R, Color.CornflowerBlue.G, Color.CornflowerBlue.B) / 255f;

            cb.Clear(
                ClearOptions.Color | ClearOptions.Depth | ClearOptions.Stencil,
                new ColorRgba(background.X, background.Y, background.Z),
                stencil: 0xFF
            );
        }

        // TODO(Milestone 5 Stage B follow-up): the old code force-set all 16 sampler slots to
        // PointClamp here as a scene-wide default. ICommandBuffer has no equivalent global
        // sampler-state call - samplers are bound per-draw via SetShaderResource(slot, texture,
        // sampler) instead, so this becomes each render element's own responsibility once it binds
        // a texture (none of Line.fx's consumers do yet).

        RenderInternal(cb, RenderPass.Main(totalCascades));
    }

    private void RenderInternal(ICommandBuffer cb, RenderPass pass)
    {
        var lighting = new Lighting(_lightCameras, GameSparker.ShadowRenderTargets, pass);

        _renderQueue.Clear(beginFrame: false);

        _renderQueue.Begin(_camera, lighting);

        using (FrameProfile.Measure(pass.IsShadow ? FrameProfilePhase.ShadowCollect : FrameProfilePhase.MainCollect))
        {
            foreach (var obj in Objects)
                obj.SubmitDraws(_renderQueue, _camera, lighting, pass);
        }

        using (FrameProfile.Measure(pass.IsShadow ? FrameProfilePhase.ShadowFlush : FrameProfilePhase.MainFlush))
            _renderQueue.Flush(cb);
    }

    public void OnBeforeUpdate()
    {
        _camera.OnBeforeGameTick();

        foreach (var lightCamera in _lightCameras)
        {
            lightCamera.OnBeforeGameTick();
        }
    }

    public void GameTick(BackendStage currentStage)
    {
        foreach (var obj in Objects)
        {
            obj.GameTick(currentStage);
        }
    }

    #region IDisposable

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _renderQueue.Dispose();
        GC.SuppressFinalize(this);
    }

    #endregion
}
