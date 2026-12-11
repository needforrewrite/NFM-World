using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld;

public class GameObject : Transform, IRenderable
{
    public IReadOnlyList<GameObject> Children { get; set; } = [];

    public override IReadOnlyList<ITransform> ChildTransforms => Children;

    /// <summary>
    /// Submit draws to the unified render queue. Default implementation recurses into children.
    /// </summary>
    public virtual void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].SubmitDraws(queue, camera, lighting, pass);
        }
    }

    public override void OnBeforeRender(float alpha)
    {
        base.OnBeforeRender(alpha);

        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].OnBeforeRender(alpha);
        }
    }

    public override void GameTick(BackendStage? stage = null)
    {
        base.GameTick(stage);

        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].GameTick(stage);
        }
    }
}
