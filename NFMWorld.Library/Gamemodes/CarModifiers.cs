using NFMWorld.PluginSystem;
using TightPack;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>
/// What a gamemode changes about one player's car on top of its own stats. Every client has to apply
/// the same modifiers to the same car, because each one works out its own side of a collision.
/// </summary>
/// <param name="Health">Multiplies the damage the car can take.</param>
/// <param name="Strength">Multiplies the damage it deals, without raising what it takes in return.</param>
/// <param name="Invulnerable">Nothing but drowning wastes it.</param>
/// <param name="FullPower">Its power never drops.</param>
/// <param name="Knockback">Multiplies how far it shoves cars it hits, and the damage that comes from the shove.</param>
[TightPackable, PluginVisible(Visible.IncludingAllMembersOfType)]
[method: PluginVisible]
public sealed partial record CarModifiers(
    float Health = 1,
    float Strength = 1,
    bool Invulnerable = false,
    bool FullPower = false,
    float Knockback = 1
)
{
    public static readonly CarModifiers None = new();

    internal CarStats Apply(CarStats stats)
    {
        if (Health == 1 && Strength == 1 && Knockback == 1)
            return stats;

        var strength = (fix64)Strength;
        var knockback = (fix64)Knockback;

        return stats with
        {
            Maxmag = (int)Math.Clamp(stats.Maxmag * (double)Health, 1, int.MaxValue),
            Moment = stats.Moment * strength,
            Push = stats.Push * knockback,
            Revpush = stats.Revpush * knockback / strength,
            Lift = (int)(stats.Lift * Knockback),
            Revlift = (int)(stats.Revlift * Knockback)
        };
    }
}
