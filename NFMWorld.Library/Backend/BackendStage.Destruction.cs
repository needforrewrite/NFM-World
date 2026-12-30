using NFMWorldLibrary.Multiplayer;

namespace NFMWorldLibrary.Backend;

public partial class BackendStage
{
    private readonly Dictionary<int, StageObject> _destructibles = [];
    private readonly Dictionary<int, f64Vector3> _breakVelocities = [];
    public event Action<int, StageImpact>? ObjectHit;
    public event Action<StageObject, f64Vector3, bool>? ObjectBroken;
    public event Action<StageObject, bool>? ObjectDamaged;
    public event Action? DestructionReset;

    private void InitializeDestructibles()
    {
        for (var i = 0; i < Pieces.Count; i++)

            if (Pieces[i] is StageObject { Durability: > 0 } obj)
            {
                obj.DestructionId = i;
                _destructibles.Add(i, obj);
            }
    }

    public StageObject? GetDestructible(int id) => _destructibles.GetValueOrDefault(id);

    public static int ImpactDamage(f64Vector3 impulse)
    {
        var speed = (double)impulse.LengthNoOverflow();

        return (int)Math.Clamp((speed - 20) * 2, 0, 100_000);
    }

    /// <summary>
    /// Breaks every arena tile whose centre is farther than <paramref name="radius"/> from the origin along
    /// either axis. A tile is a piece with the largest possible <c>maxmag</c>, which cars cannot damage.
    /// </summary>
    [NFMWorld.PluginSystem.PluginVisible]
    public void CollapseArena(int radius)
    {
        foreach (var (id, obj) in _destructibles)

            if (obj is { Durability: int.MaxValue, IsDestroyed: false } && IsBeyond(obj, radius))
                ApplyPieceState(new StagePieceState { PieceId = id, Damage = int.MaxValue });
    }

    /// <summary>Marks the tiles <see cref="CollapseArena"/> would break at this radius; 0 clears every mark.</summary>
    public void WarnArena(int radius)
    {
        foreach (var obj in _destructibles.Values)
            obj.AboutToCollapse = radius > 0 && obj.Durability == int.MaxValue && IsBeyond(obj, radius);
    }

    private static bool IsBeyond(StageObject tile, int radius)
        => fix64.Max(fix64.Abs(tile.Position.X), fix64.Abs(tile.Position.Z)) > (fix64)radius;

    public void ReportObjectHit(int carIndex, StageImpact impact)
    {
        if (GetDestructible(impact.PieceId) is { Durability: int.MaxValue })
            return;
        if (ObjectHit is { } report)
            report(carIndex, impact);
        else
            DamageObject(impact);
    }

    public StagePieceState? DamageObject(StageImpact impact)
    {
        if (GetDestructible(impact.PieceId) is not { IsDestroyed: false } obj)
            return null;
        var damage = ImpactDamage(impact.Impulse);

        if (damage == 0)
            return null;
        var totalDamage = (int)Math.Min((long)obj.Damage + damage, obj.Durability);
        var direction = impact.Impulse / impact.Impulse.LengthNoOverflow();
        var state = new StagePieceState
        {
            PieceId = impact.PieceId,
            Damage = totalDamage,
            Velocity = impact.Velocity,
            Deformation = obj.Deformation + direction * (totalDamage - obj.Damage)
        };
        ApplyPieceState(state);

        return state;
    }

    public void ApplyPieceState(StagePieceState state, bool shatter = true)
    {
        if (GetDestructible(state.PieceId) is not { IsDestroyed: false } obj)
            return;
        if (state.Damage <= obj.Damage)
            return;
        obj.Damage = Math.Clamp(state.Damage, 0, obj.Durability);
        obj.Deformation = state.Deformation;

        if (!obj.IsDestroyed)
        {
            ObjectDamaged?.Invoke(obj, shatter);

            return;
        }

        _breakVelocities[state.PieceId] = state.Velocity;
        Pieces.Remove(obj);
        _navigation?.InvalidateAround(obj.Position.X, obj.Position.Z);
        ObjectBroken?.Invoke(obj, state.Velocity, shatter);
    }

    public IEnumerable<StagePieceState> CaptureDestruction()
    {
        foreach (var (id, obj) in _destructibles)

            if (obj.Damage > 0)

                yield return new StagePieceState
                {
                    PieceId = id, Damage = obj.Damage, Velocity = _breakVelocities.GetValueOrDefault(id),
                    Deformation = obj.Deformation
                };
    }

    public void ResetDestruction()
    {
        foreach (var (id, obj) in _destructibles.OrderBy(entry => entry.Key))
        {
            if (obj.IsDestroyed)
                Pieces.Insert(Math.Min(id, Pieces.Count), obj);
            obj.Damage = 0;
            obj.Deformation = default;
            obj.AboutToCollapse = false;
        }

        _breakVelocities.Clear();
        _navigation?.InvalidateAll();
        DestructionReset?.Invoke();
    }
}
