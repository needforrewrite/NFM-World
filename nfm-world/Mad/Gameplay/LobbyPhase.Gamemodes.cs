using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

public partial class LobbyPhase
{
    private readonly ContentPicker _gamemodePicker = new();

    /// <summary>Archive gamemodes whose download was already tried for a listed game.</summary>
    private readonly HashSet<string> _requestedGamemodes = [];

    private void OnBrowseGamemodes() => _gamemodePicker.Open(
        AssetKind.Gamemode,
        (id, _) =>
        {
            if (_carsActive)
                OnSetGamemode(id);
        },
        archive: true,
        refuse: id => !MultiplayerContentPolicy.IsAcceptedGamemode(id)
            ? "This gamemode has to be published before it can be played online."
            : GamemodeCatalog.Info(id) is null ? "That upload is not a gamemode." : null
    );

    private void OnSetTeam(uint sessionId, Guid playerId, byte team)
    {
        if (CanAct && Lobby.CurrentSession.Value is { State: SessionState.NotStarted } session && session.Id == sessionId)
            Transport.SendPacketToServer(new C2S_SetTeam { SessionId = sessionId, PlayerId = playerId, Team = team });
    }

    /// <summary>Downloads the gamemode of a game the player is looking at, so its rules can be named.</summary>
    private void RequestGamemode(S2C_LobbyState.GameSession session)
    {
        if (!RadpackReader.IsArchiveId(session.Gamemode)
            || ContentCache.IsPrepared(session.Gamemode)
            || !IsMember(session) && Lobby.ViewedSessionId.Value != session.Id
            || !_requestedGamemodes.Add(session.Gamemode))
            return;

        _ = DownloadGamemodeAsync(session.Gamemode);
    }

    private async Task DownloadGamemodeAsync(string id)
    {
        var result = await ContentCache.PrepareAsync(
            GarageController.ContentClient,
            id,
            AssetKind.Gamemode,
            CancellationToken.None
        );
        await LoadingWork.NextFrame;

        if (!result.Ok)
        {
            Logging.Info($"Could not download gamemode {id}: {result.Error}");

            return;
        }

        _configFields.Remove(id);
        if (_carsActive)
            Publish();
    }
}
