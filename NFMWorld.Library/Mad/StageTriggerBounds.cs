using TightPack;

namespace NFMWorldLibrary;

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
public readonly partial record struct StageTriggerBounds(
    [property: TightPackOrder(0), AffectsGameplay] float Width,
    [property: TightPackOrder(1), AffectsGameplay] float Height,
    [property: TightPackOrder(2), AffectsGameplay] float Depth,
    [property: TightPackOrder(3), AffectsGameplay] float OffsetX = 0,
    [property: TightPackOrder(4), AffectsGameplay] float OffsetY = 0,
    [property: TightPackOrder(5), AffectsGameplay] float OffsetZ = 0
)
{
    private const float MaxExtent = 1_000_000;
    internal const int FixHalfDepth = 200;
    internal const float FixRadiusSquared = 30;

    public static readonly StageTriggerBounds CheckpointDefault = new(1400, 900, 120, OffsetY: -350);
    public static readonly StageTriggerBounds FixDefault = new(
        MathF.Sqrt(FixRadiusSquared) * 200,
        MathF.Sqrt(FixRadiusSquared) * 200,
        FixHalfDepth * 2
    );

    public bool IsValid => Width is >= 1 and <= MaxExtent && Height is >= 1 and <= MaxExtent
                           && Depth is >= 1 and <= MaxExtent
                           && MathF.Abs(OffsetX) <= MaxExtent
                           && MathF.Abs(OffsetY) <= MaxExtent
                           && MathF.Abs(OffsetZ) <= MaxExtent;

    public Vector3 HalfSize => new(Width * 0.5f, Height * 0.5f, Depth * 0.5f);
    public Vector3 Offset => new(OffsetX, OffsetY, OffsetZ);
}
