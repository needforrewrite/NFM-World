using NFMWorld.Discord;
using NFMWorld.UI;
using NFMWorldLibrary;

namespace NFMWorld;

public partial class WorldGame
{
    private DiscordPresenceHost? _discordPresence;

    partial void InitializeDiscordPresence()
    {
        _discordPresence = new DiscordPresenceHost();
    }

    partial void UpdateDiscordPresence()
    {
        _discordPresence?.Update(GameSparker.CurrentPhase, SettingsMenu.DiscordRichPresence);
    }

    partial void DisposeDiscordPresence()
    {
        _discordPresence?.Dispose();
        _discordPresence = null;
    }
}
