using System.Text.Json.Serialization;
using TightPack;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Rad;

[TightPackable(GenerateType.VersionTolerant), TightPackAllowSerialize]
[PluginVisible]
public readonly partial record struct Rad3dBoxDef(
    [property: JsonPropertyName("xy"), TightPackOrder(0), PluginVisible, AffectsGameplay]
    int Xy,
    [property: JsonPropertyName("zy"), TightPackOrder(1), PluginVisible, AffectsGameplay]
    int Zy,
    [property: JsonPropertyName("rad"), TightPackOrder(2), PluginVisible, AffectsGameplay]
    f64Vector3 Radius,
    [property: JsonPropertyName("t"), TightPackOrder(3), PluginVisible, AffectsGameplay]
    f64Vector3 Translation,
    [property: JsonPropertyName("skid"), TightPackOrder(4), PluginVisible, AffectsGameplay]
    SurfaceType SurfaceType,
    [property: JsonPropertyName("damage"), TightPackOrder(5), PluginVisible, AffectsGameplay]
    int Damage,
    [property: JsonPropertyName("notwall"), TightPackOrder(6), PluginVisible, AffectsGameplay]
    bool NotWall,
    [property: JsonPropertyName("c"), TightPackOrder(7), PluginVisible, NoGameplayEffect]
    Color3 Color,
    // ReSharper disable once InconsistentNaming
    [property: JsonIgnore, TightPackOrder(8), AffectsGameplay]
    float _deprecated_TractionMultiplier = 1f,
    [property: JsonPropertyName("gripmul"), TightPackOrder(9), PluginVisible, AffectsGameplay]
    fix64? TractionMultiplier = null
);
