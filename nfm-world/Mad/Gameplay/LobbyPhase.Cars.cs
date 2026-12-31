using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using TightPack;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;

namespace NFMWorld.Gameplay;

public partial class LobbyPhase
{
    private sealed record CarDetails(
        string Name,
        string? Class,
        CarColorSlot[] Colors,
        long? RetryAt = null,
        int RetryDelayMs = 0);

    private readonly Dictionary<string, CarDetails> _carDetails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Signal<bool> _showCarPicker = new(false);
    private CancellationTokenSource _carCancellation = new();
    private CancellationTokenSource? _copyCancellation;
    private bool _resolvingCars;
    private bool _carsActive;
    private long _nextCarRetryCheck;
    private long _carAction;
    private GarageController? _carPicker;
    private (string? Gamemode, string? Restriction) _pickerRules;

    /// <summary>The bot the open picker chooses for, or null when it is the player's own car.</summary>
    private (uint SessionId, Guid BotId)? _pickerBot;

    private Node BuildLobbyUi() => Sx.View(
        style: () => Sx.Styles(position: Position.Absolute, left: 0, top: 0, right: 0, bottom: 0),
        children: [UI.Routes.LobbyView.Build(Actions, BuildStagePreview()),
            _gamemodePicker.Build(),
            Sx.Show(
                () => _showCarPicker.Value,
                () => Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: 0,
                        top: 0,
                        right: 0,
                        bottom: 0,
                        zIndex: 3000,
                        backgroundColor: new Color(3, 8, 20, 255)
                    ),
                    children: [_carPicker!.BuildUi()]
                )
            )]
    );

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (!imguiWantsKeyboard && key == Key.Escape && _stagePreview.Value is not null)
            CloseStagePreview();
        else if (!imguiWantsKeyboard && key == Key.Escape && _gamemodePicker.IsOpen)
            _gamemodePicker.Close();
        else
            _carPicker?.KeyPressed(key, imguiWantsKeyboard, keys);
    }

    public override void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
        => _carPicker?.KeyRepeated(key, imguiWantsKeyboard, keys);

    public override void MouseReleased(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseReleased(x, y, imguiWantsMouse, button, buttons, ctrlKey, shiftKey, altKey);
        if (button == MouseButton.Primary)
            _carPicker?.FinishPaintInteraction();
    }

    public override void Render(NFMWorld.Graphics.ICommandBuffer cb, float alpha)
    {
        base.Render(cb, alpha);
        _carPicker?.RenderThumbnails(cb);
        _stagePreview.Value?.Render(cb, alpha);
    }

    public override void Exit()
    {
        _carsActive = false;
        _carCancellation.Cancel();
        CloseCarPicker();
        CloseStagePreview();
        base.Exit();
    }

    internal override Action<NFMWorldLibrary.Cosmetics.CosmeticItem>? CustomizeItem
        => _carsActive
           && Lobby.Connected.Value
           && _stagePreview.Value is null
           && !_gamemodePicker.IsOpen
           && _pickerBot is null
           && !UI.Routes.LobbyView.GamemodePicksCars()
            ? item =>
            {
                if (_carPicker is { } picker)
                    picker.CustomizeWith(item);
                else
                    OpenCarPicker(item);
            }
    : null;

    private static byte[] WornCosmetics(string identity) => TightPackSerializer.Serialize(CarCosmeticsStore.Get(identity));

    private async void OpenCarPicker(
        NFMWorldLibrary.Cosmetics.CosmeticItem? customize = null,
        (uint SessionId, Guid BotId)? bot = null
    )
    {
        if (!_carsActive || _carPicker is not null || UI.Routes.LobbyView.GamemodePicksCars())
            return;

        var savedIdentity = bot is { } target ? BotCar(target) : MenuHistory.LastPlayed.Car;

        if (savedIdentity is null)
            return;

        if (bot is null)
            OnSetReady(false);

        CancelCarAction();
        var action = _carAction;
        var cancellation = _carCancellation.Token;
        var restriction = CarPickerRestriction();
        var rules = CarPickerRules();
        var gamemode = rules.Gamemode;
        var identity = restriction?.ResolveSavedCar(savedIdentity) ?? savedIdentity;
        var originalColors = CarPaint.SavedColors(identity);
        var originalWheels = CarWheels.Get(identity);
        var originalCosmetics = WornCosmetics(identity);
        var previewIdentity = restriction is not null && !restriction.Allows(identity)
            ? restriction.PickBotCar() : identity;

        if (previewIdentity is null)
        {
            SetStatus("No eligible cars are installed for this game.");

            return;
        }

        Rad3d? rad;
        RoleCarFilter? filter = null;
        IReadOnlyList<(string Role, RoleCarFilter Filter)> roles = [];
        using var loading = LoadingWork.Begin("Loading car picker...");

        try
        {
            // Its roles are in the plugin. Nothing is filtered when it cannot be downloaded.
            if (gamemode is not null && RadpackReader.IsArchiveId(gamemode))
            {
                await Task.Run(
                    () => ContentCache.PrepareAsync(GarageController.ContentClient, gamemode, AssetKind.Gamemode, cancellation),
                    cancellation
                );
                await LoadingWork.NextFrame;
            }

            if (gamemode is not null)
            {
                var summary = GamemodeCatalog.Summary(gamemode);
                filter = RoleCarFilter.Create(summary, restriction, ReadCarAsync);
                roles = RoleCarFilter.ForRoles(summary, restriction, ReadCarAsync);
            }

            rad = await ReadLobbyCarAsync(previewIdentity, cancellation);
            await LoadingWork.NextFrame;

            if (filter is not null && !filter.Allows(previewIdentity, rad) && filter.FirstShipped() is { } suitable)
            {
                rad = await ReadLobbyCarAsync(suitable, cancellation);
                await LoadingWork.NextFrame;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (!cancellation.IsCancellationRequested && action == _carAction)
                SetStatus($"Could not load the selected car: {ex.Message}");
            rad = null;
        }

        if (cancellation.IsCancellationRequested || action != _carAction)
            return;

        if (CarPickerRules() != rules)
        {
            OpenCarPicker(customize, bot);

            return;
        }

        if (bot is { } listed && BotCar(listed) is null)
            return;

        var current = rad is not null && BackendCar.IsDrivable(rad)
            ? new BackendCar(
                CarPaint.CreateInstance(rad, skin: bot is null ? CarCosmeticsStore.Get(rad.FileName).Skin : null),
                0,
                0,
                0,
                true
            )
            : null;

        if (restriction is not null && current is null)
        {
            SetStatus("Could not load an eligible car for this game.");

            return;
        }

        _carPicker = new GarageController(
            new ObservableUnlimitedArray<BackendCar>(),
            current,
            quickSelect: true,
            confirmLabel: "Select car",
            getSelectionError: CarSelectionError,
            carRestriction: restriction,
            roleFilter: filter,
            gamemodeName: gamemode is null ? "" : GamemodeCatalog.DisplayName(gamemode),
            roles: roles,
            ownCar: bot is null
        );
        _pickerRules = rules;
        _pickerBot = bot;
        _carPicker.CarSelected += (_, _) =>
        {
            var selected = _carPicker?.CurrentIdentity();
            CloseCarPicker();

            if (bot is not { } chosenFor)
                IdentityChanged();
            else if (selected is not null)
                SetBotCar(chosenFor, selected);
        };
        _carPicker.CarSelectionCancelled += (_, _) =>
        {
            CloseCarPicker();
            if (bot is null
                && _carsActive
                && (!originalColors.SequenceEqual(CarPaint.SavedColors(identity))
                    || !Equals(originalWheels, CarWheels.Get(identity))
                    || !originalCosmetics.AsSpan().SequenceEqual(WornCosmetics(identity))))
                IdentityChanged();
        };
        _carPicker.Enter();
        if (customize is not null)
            _carPicker.CustomizeWith(customize);
        _showCarPicker.Value = true;
    }

    private void CloseCarPicker()
    {
        CancelCarAction();
        _showCarPicker.Value = false;
        _carPicker?.End();
        _carPicker = null;
        _pickerRules = default;
        _pickerBot = null;
    }

    private void RefreshCarPickerRestriction()
    {
        if (_carPicker is null)
            return;

        var bot = _pickerBot;
        var botGone = bot is { } target && BotCar(target) is null;

        if (!botGone && _pickerRules == CarPickerRules())
            return;

        CloseCarPicker();
        if (!botGone)
            OpenCarPicker(bot: bot);
    }

    /// <summary>The car of a bot this player can change, or null when it is not theirs to change (any more).</summary>
    private string? BotCar((uint SessionId, Guid BotId) target)
    {
        if (!CanManageGame(target.SessionId))
            return null;

        foreach (var session in _activeSessions)
        {
            if (session.Id != target.SessionId)
                continue;

            foreach (var bot in session.Bots.Values)
                if (bot.Id == target.BotId)
                    return bot.CarName;
        }

        return null;
    }

    private void SetBotCar((uint SessionId, Guid BotId) target, string car)
    {
        if (BotCar(target) is null)
            SetStatus("That bot's car can no longer be changed.");
        else
            Transport.SendPacketToServer(
                new C2S_SetBotCar { SessionId = target.SessionId, BotId = target.BotId, CarName = car }
            );
    }

    /// <summary>
    /// What the picker's choice depends on. By id: a list restriction carries a HashSet, so record equality
    /// cannot see two resolutions of the same list as equal and would reopen the picker on every state packet.
    /// </summary>
    private static (string? Gamemode, string? Restriction) CarPickerRules()
        => (Lobby.Page.Value == UiState.LobbyPage.Create
            ? Lobby.SelectedGamemode.Value
                : Lobby.CurrentSession.Value?.Gamemode,
            CarPickerRestriction()?.Id);

    private static MultiplayerCarRestriction? CarPickerRestriction()
    {
        var restrictionId = Lobby.Page.Value == UiState.LobbyPage.Create
            ? Lobby.GamemodeConfig.Value.GetValueOrDefault(MultiplayerCarRestriction.RuleName)
            : Lobby.CurrentSession.Value?.Settings.FirstOrDefault(setting =>
                setting.Field?.Name == MultiplayerCarRestriction.RuleName)?.RawValue;

        var restriction = MultiplayerCarRestriction.Find(restrictionId);

        return restriction is { Collection: not null } or { Cars: not null } ? restriction : null;
    }

    private static string? CarSelectionError(string car)
    {
        if (!MultiplayerContentPolicy.IsAcceptedCar(car))
            return "Pick a stock or published car for multiplayer.";

        return CarPickerRestriction() is { } restriction && !restriction.Allows(car)
            ? $"Pick an eligible car for this game ({restriction.Label})."
            : null;
    }

    private void CancelCarAction()
    {
        _carAction++;
        _copyCancellation?.Cancel();
        _copyCancellation?.Dispose();
        _copyCancellation = null;
    }

    private void IdentityChanged()
    {
        if (CanAct)
            SendUpdatePlayerIdentity();
        var index = _players.FindIndex(p => p.Id == _player.Id);

        if (index < 0)
            return;
        var player = _players[index];
        player.CarName = MenuHistory.LastPlayed.Car;
        player.CarColors = CarPaint.SavedColors(player.CarName);
        player.Wheels = CarWheels.Get(player.CarName);
        player.Cosmetics = CarCosmeticsStore.Get(player.CarName);
        _players[index] = player;
        Publish();
    }

    private string CarLabel(string identity)
        => _carDetails.TryGetValue(identity, out var details)
            ? string.IsNullOrWhiteSpace(details.Class) ? details.Name : $"{details.Name} · Class {details.Class}"
            : "Loading car...";

    private IReadOnlyList<Color> PlayerColors(ServerSidePlayerInfo player)
        => PlayerColors(player.CarName, player.CarColors);

    private IReadOnlyList<Color> PlayerColors(string carName, IReadOnlyList<Color3?>? overrides)
        => _carDetails.TryGetValue(carName, out var details)
            ? EffectiveColors(details, overrides).Select(slot => ToColor(slot.Color)).ToArray()
            : [];

    private static CarColorSlot[] EffectiveColors(CarDetails details, IReadOnlyList<Color3?>? overrides)
        => [.. details.Colors.Select(slot => new CarColorSlot(
                slot.Slot,
                overrides is not null && slot.Slot < overrides.Count && overrides[slot.Slot] is { } color
                    ? CarPaint.ClampBodyColor(color) : slot.Color
            )
        )];

    private IEnumerable<string> LobbyCarIdentities()
        => _players.Select(player => player.CarName)
            .Concat(_activeSessions.SelectMany(session => session.Bots.Values.Select(bot => bot.CarName)))
            .Concat(_activeSessions.SelectMany(session => session.FinalStandings.Select(standing => standing.CarName)))
            .Where(identity => !string.IsNullOrEmpty(identity));

    private void ResolvePlayerCars()
    {
        var identities = LobbyCarIdentities().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var identity in _carDetails.Keys.Where(id => !identities.Contains(id)).ToArray())
            _carDetails.Remove(identity);

        if (!_carsActive || _resolvingCars)
            return;

        var now = System.Environment.TickCount64;
        if (identities.Any(id => NeedsCarDetails(id, now)))
            _ = ResolvePlayerCarsAsync(_carCancellation.Token);
    }

    private bool NeedsCarDetails(string identity, long now)
        => !_carDetails.TryGetValue(identity, out var details) || details.RetryAt <= now;

    private void RetryUnavailableCars()
    {
        var now = System.Environment.TickCount64;

        if (!_carsActive || _resolvingCars || now < _nextCarRetryCheck)
            return;

        _nextCarRetryCheck = now + 1_000;
        if (_carDetails.Values.Any(details => details.RetryAt <= now))
            ResolvePlayerCars();
    }

    private async Task ResolvePlayerCarsAsync(CancellationToken cancellation)
    {
        _resolvingCars = true;

        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var now = System.Environment.TickCount64;
                var identity = LobbyCarIdentities().FirstOrDefault(id => NeedsCarDetails(id, now));

                if (identity is null)
                    break;

                _carDetails.TryGetValue(identity, out var previous);
                using var loading = previous is null ? LoadingWork.Begin("Loading player cars...") : null;
                CarDetails? details = null;

                try
                {
                    var rad = await ReadLobbyCarAsync(identity, cancellation);
                    if (rad is not null)
                        details = new CarDetails(rad.Stats.Name, rad.Stats.Class, CarPaint.Slots(rad).ToArray());
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (previous is null)
                        Logging.Warning($"Could not read lobby car '{identity}': {ex.Message}");
                }

                await LoadingWork.NextFrame;

                if (cancellation.IsCancellationRequested)
                    return;

                if (!ReferenceEquals(previous, _carDetails.GetValueOrDefault(identity))
                    || !LobbyCarIdentities().Contains(identity, StringComparer.OrdinalIgnoreCase))
                    continue;

                var failed = details is null;

                if (failed && MultiplayerContentPolicy.IsCanonicalArchiveId(identity))
                {
                    var retryDelay = previous is null ? 5_000 : Math.Min(previous.RetryDelayMs * 2, 60_000);
                    details = new CarDetails(
                        "Unavailable car",
                        null,
                        [],
                        System.Environment.TickCount64 + retryDelay,
                        retryDelay
                    );
                }

                _carDetails[identity] = details ?? new CarDetails("Unavailable car", null, []);
                if (!failed || previous is null)
                    Publish();
            }
        }
        finally
        {
            await LoadingWork.NextFrame;
            _resolvingCars = false;
            if (_carsActive)
                ResolvePlayerCars();
        }
    }

    private static Task<Rad3d?> ReadLobbyCarAsync(string identity, CancellationToken cancellation)
    {
        var loaded = BackendGameSparker.FindLoadedCar(identity);

        return loaded is not null
            ? Task.FromResult(loaded)
            : Task.Run(() => ReadCarAsync(identity, cancellation), cancellation);
    }

    /// <summary>Downloads a car when needed and decodes it, on the calling thread.</summary>
    private static async Task<Rad3d?> ReadCarAsync(string identity, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        if (!MultiplayerContentPolicy.IsAcceptedCar(identity))
            return null;

        if (RadpackReader.IsArchiveId(identity))
        {
            var prepared = await ContentCache.PrepareAsync(
                GarageController.ContentClient,
                identity,
                AssetKind.Car,
                cancellation
            );

            if (!prepared.Ok)
                throw new InvalidDataException(prepared.Error);
        }

        cancellation.ThrowIfCancellationRequested();
        var rad = RadpackReader.TryReadModel(identity, RadpackType.Car, out var error);

        if (error is not null)
            throw new InvalidDataException(error);

        return rad;
    }

    private async void CopyPlayerCar(Guid playerId, bool colorsOnly)
    {
        if (!_carsActive || _carPicker is not null || playerId == _player.Id)
            return;
        var source = _players.FirstOrDefault(p => p.Id == playerId);

        if (source.Id != playerId)
            return;

        if (!colorsOnly && UI.Routes.LobbyView.GamemodePicksCars())
        {
            SetStatus("This gamemode picks everyone's car.");

            return;
        }

        CancelCarAction();
        var action = _carAction;
        var destination = MenuHistory.LastPlayed.Car;
        var copyCancellation = CancellationTokenSource.CreateLinkedTokenSource(_carCancellation.Token);
        _copyCancellation = copyCancellation;
        var cancellation = copyCancellation.Token;
        var sourceColors = source.CarColors?.ToArray();
        using var loading = LoadingWork.Begin(colorsOnly ? "Copying car colors..." : "Loading car...");

        try
        {
            var sourceRad = await ReadLobbyCarAsync(source.CarName, cancellation);
            await LoadingWork.NextFrame;

            if (cancellation.IsCancellationRequested || action != _carAction)
                return;
            var destinationRad = colorsOnly ? await ReadLobbyCarAsync(destination, cancellation) : sourceRad;
            await LoadingWork.NextFrame;

            if (cancellation.IsCancellationRequested || action != _carAction)
                return;

            if (sourceRad is null || destinationRad is null || !BackendCar.IsDrivable(destinationRad))
            {
                SetStatus("That car could not be loaded.");

                return;
            }

            _carDetails[source.CarName] = new CarDetails(
                sourceRad.Stats.Name,
                sourceRad.Stats.Class,
                CarPaint.Slots(sourceRad).ToArray()
            );

            if (colorsOnly)
            {
                var details = new CarDetails(
                    sourceRad.Stats.Name,
                    sourceRad.Stats.Class,
                    CarPaint.Slots(sourceRad).ToArray()
                );
                var colors = EffectiveColors(details, sourceColors);
                var copied = CarColorCopy.Match(CarPaint.Slots(destinationRad), colors);
                foreach (var slot in copied)
                    CarPaint.Set(destination, slot.Slot, slot.Color);
                CarPaint.Flush();

                if (copied.Count == 0)
                {
                    SetStatus("These cars have no matching color channels.");

                    return;
                }

                CarThumbnails.Invalidate(destination);
            }
            else
            {
                if (CarSelectionError(source.CarName) is { } error)
                {
                    SetStatus(error);

                    return;
                }

                MenuHistory.Remember(car: source.CarName);
            }

            IdentityChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (!cancellation.IsCancellationRequested && action == _carAction)
                SetStatus($"Could not copy the car{(colorsOnly ? " colors" : "")}: {ex.Message}");
        }
        finally
        {
            await LoadingWork.NextFrame;

            if (ReferenceEquals(_copyCancellation, copyCancellation))
            {
                _copyCancellation = null;
                copyCancellation.Dispose();
            }
        }
    }
}
