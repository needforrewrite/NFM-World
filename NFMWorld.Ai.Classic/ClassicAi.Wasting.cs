using FixedMathSharp;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    /// <summary>Below this the bot stops hunting and looks for a ramp.</summary>
    private static readonly fix64 WastingPowerLow = (fix64)75;

    /// <summary>Above this it ignores ramps and keeps hunting.</summary>
    private static readonly fix64 WastingPowerHigh = (fix64)90;

    private bool? _wasting;
    private bool? _racingOnly;
    private BotObjective _objective;

    private bool RacingOnly => _objective is BotObjective.Race or BotObjective.Stunt or BotObjective.Flee
                               || (_racingOnly ??= GamemodeId == "nfmm/pvp"
                                   && !RaceConstraint.From(GamemodeConfig).Wasting);

    /// <summary>Deathmatch, or PvP explicitly configured as a wasting-only race.</summary>
    private bool WastingMode
    {
        get
        {
            if (_objective != BotObjective.Default)
                return _objective == BotObjective.Attack;
            if (_wasting is { } cached)
                return cached;

            var wasting = GamemodeId switch
            {
                "nfmm/deathmatch" => true,
                "nfmm/pvp" => IsWastingPvp(),
                _ => false
            };
            _wasting = wasting;

            return wasting;
        }
    }

    private bool IsWastingPvp()
    {
        var constraint = RaceConstraint.From(GamemodeConfig);

        return !constraint.Racing && constraint.Wasting;
    }
}
