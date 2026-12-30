using JetBrains.Annotations;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorld.Gamemode.Sumo;

[assembly: Gamemode(
    Name = "Team Sumo",
    Description = "Two teams on a floating platform that keeps shrinking. Knock the other team off.",
    Arena = SumoRules.Arena,
    Teams = 2
)]
[assembly: GamemodeCarRole("Everyone", Description = "5x health")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "interval", Type = typeof(int), Label = "Shrinks every (seconds)", Description =
    "How long until the platform loses its outer ring.")]
[assembly: GamemodeConfigPropertyOption("interval", Label = "20", Value = "20")]
[assembly: GamemodeConfigPropertyOption("interval", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("interval", Label = "60", Value = "60")]

namespace NFMWorld.Gamemode.TeamSumo;

[UsedImplicitly]
public class TeamSumoServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : SumoServerRules(parameters, context, gamemodeId, config);

[UsedImplicitly]
public class TeamSumoGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : SumoClientRules(parameters, context, gamemodeId, config);
