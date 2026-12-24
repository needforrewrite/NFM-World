using NFMWorldLibrary.Backend;

namespace NFMWorld;

/// <summary>A cosmetic effect owned by one <see cref="CarVisual"/>.</summary>
public abstract class CarEffect : IDisposable
{
    /// <summary>Called once per client tick (63 Hz), after the visual's pose and wasted flag are current.</summary>
    public abstract void GameTick(BackendStage? stage);

    /// <summary>Queues draws for the main pass.</summary>
    public abstract void Submit(RenderQueue queue);

    /// <summary>True for a wreck effect that draws instead of the stock fire.</summary>
    public virtual bool ReplacesFlames => false;

    /// <summary>The car was repaired or re-placed: drop everything in flight.</summary>
    public virtual void Reset()
    {
    }

    public virtual void Dispose()
    {
    }
}
