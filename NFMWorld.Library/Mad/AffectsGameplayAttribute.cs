namespace NFMWorldLibrary;

/// <summary>
/// The simulation reads this serialized member, so <see cref="Content.GameplayIdentity"/> includes it in a
/// time trial's key. Two stages or cars that differ in it rank on different boards. Put it on every member
/// whose value can change how a car drives, collides, scores or starts.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AffectsGameplayAttribute : Attribute;

/// <summary>
/// The simulation never reads this serialized member (looks, sound, names, weather, music). It is left out of
/// a time trial's key, so changing it cannot split a board. A serialized member needs exactly one of this or
/// <see cref="AffectsGameplayAttribute"/>; <c>GameplayIdentityTests</c> fails when one has neither.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class NoGameplayEffectAttribute : Attribute;
