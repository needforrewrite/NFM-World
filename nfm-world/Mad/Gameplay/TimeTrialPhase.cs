using System.Reflection;
using NFMWorld.Accounts;
using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;

namespace NFMWorld.Gameplay;

/// <summary>
/// The time-trial hub. One screen chooses a stage, the car whose board is shown, which uploaded
/// ghosts to race, and starts the run. Everything here is host-side: the plugin receives the
/// already-downloaded recordings and never touches the network.
/// </summary>
public sealed class TimeTrialPhase : StageSelectionPhase
{
    private const int MaxGhosts = 9;

    private readonly TimeTrialState _state = new();
    private readonly TimeTrialView.Actions _actions;
    private readonly ArchiveReplayClient _replays = new(ArchiveEndpoint.Url);
    private readonly StageOption[] _stockStages;
    private readonly HashSet<int> _selectedRemote = [];
    private readonly Signal<bool> _showCarPicker = new(false);

    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _boardCancellation;
    private GarageController? _carPicker;
    private int _searchGeneration;
    private int _boardGeneration;
    private StageOption? _selectedStage;
    private Rad3d? _selectedCar;
    private bool _localSelected;
    private bool _disposed;
    private SavedTimeTrial? _localReplay;
    private IReadOnlyList<RemoteLeaderboardEntry> _remoteEntries = [];

    public TimeTrialPhase()
    {
        _state.MaxGhosts.Value = MaxGhosts;
        _stockStages = GetStockStages();
        var cars = BackendGameSparker.cars[Collection.NFMM]
            .Where(car => BackendCar.IsDrivable(car) && IsStockCar(car.FileName));
        SelectCar(
            cars.FirstOrDefault(car => car.FileName == MenuHistory.LastPlayed.Car)
            ?? cars.FirstOrDefault(car => car.FileName == MenuHistory.DefaultCar)
            ?? cars.FirstOrDefault()
        );

        _actions = new TimeTrialView.Actions(
            Picker: new StageSelectView.Actions(
                CollectionSelected: SelectCollection,
                StageSelected: SelectStage,
                SearchChanged: OnSearchChanged,
                Confirm: () => _state.Picker.BrowserOpen.Value = false,
                Back: GameSparker.ReturnToMainMenu,
                SourceSelected: SelectSource,
                OnlineSearch: query => _ = LoadSavedStagesAsync(query),
                BrowseArchive: () => ArchiveBrowser.Open(
                    AssetKind.Stage,
                    () =>
                    {
                        if (_state.Picker.OnlineSource.Value)
                            _ = LoadSavedStagesAsync(_state.Picker.Search.Value);
                        else
                            SelectSource(true);
                    }
                )
            ),
            ChangeCar: OpenCarPicker,
            ToggleGhost: ToggleGhost,
            WatchGhost: id => _ = WatchAsync(id),
            Play: Play,
            Back: GameSparker.ReturnToMainMenu
        );

        _state.Picker.Collections.Value = _stockStages.Select(stage => CollectionOf(stage.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var stage = _stockStages.FirstOrDefault(stage => stage.Id == MenuHistory.LastPlayed.Stage)
                    ?? _stockStages.FirstOrDefault(stage => stage.Id == MenuHistory.DefaultStage)
                    ?? _stockStages.FirstOrDefault();

        if (stage is not null)
        {
            _state.Picker.Collection.Value = CollectionOf(stage.Id);
            RefreshStageList();
            SelectStage(stage.Id);
        }
        else
            SelectSource(true);
    }

    public override DiscordPresence? Presence
    {
        get
        {
            var stageId = _state.Picker.Selected.Value;
            var stageName = _state.StageName.Value.Length > 0
                ? _state.StageName.Value
                : DiscordPresenceBuilder.DisplayName(stageId);
            var car = _state.CarName.Value;
            var state = string.IsNullOrWhiteSpace(car) ? "Time Trial" : $"Time Trial · {car}";

            return DiscordPresenceBuilder.Stage(
                $"time-trials:{stageId}:{car}",
                stageName,
                state,
                stageId,
                stageName
            );
        }
    }

    public override Node BuildUi() => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
        children:
        [
            TimeTrialView.Build(_state, _actions),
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
                        backgroundColor: new Color(3, 8, 20)
                    ),
                    children: [_carPicker!.BuildUi()]
                )
            )
        ]
    );

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (_carPicker is { } picker)
            picker.KeyPressed(key, imguiWantsKeyboard, keys);
        else if (!imguiWantsKeyboard)
            TimeTrialView.HandleKey(_state, _actions, key);
    }

    public override void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (_carPicker is { } picker)
            picker.KeyRepeated(key, imguiWantsKeyboard, keys);
        else if (key is Key.Up or Key.Down or Key.Left or Key.Right)
            KeyPressed(key, imguiWantsKeyboard, keys);
    }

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
    }

    protected override void OnStageLoaded()
    {
        base.OnStageLoaded();
        var stage = CurrentStage!;
        _state.StageLoading.Value = false;
        _state.StageReady.Value = stage.Backend.Checkpoints.Count > 0;
        _state.Laps.Value = stage.Backend.Nlaps;
        if (_selectedStage is { } option
            && (!RadpackReader.IsArchiveId(option.Id) || string.IsNullOrWhiteSpace(option.Label))
            && !string.IsNullOrWhiteSpace(stage.Backend.Name))
            _state.StageName.Value = stage.Backend.Name;

        if (!_state.StageReady.Value)
            _state.Status.Value = "This stage has no checkpoints.";
        _ = RefreshBoardAsync();
    }

    protected override void OnStageLoadFailed(Exception error)
    {
        _state.StageLoading.Value = false;
        _state.Status.Value = "Could not load the stage. Select it to retry.";
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _disposed = true;
            CloseCarPicker();
            _searchGeneration++;
            _boardGeneration++;
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _searchCancellation = null;
            _boardCancellation?.Cancel();
            _boardCancellation?.Dispose();
            _boardCancellation = null;
            _replays.Dispose();
        }
    }

    private static StageOption[] GetStockStages()
    {
        const string prefix = "data/stages/";
        var files = typeof(StockCatalog).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "NfmwTimeTrialStages")?.Value;

        return [.. (files ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.Replace('\\', '/'))
            .Where(VFS.FileExists)
            .Select(path => new StageOption(
                    path[prefix.Length..path.LastIndexOf('.')],
                    (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        ? MenuPreferences.GetStageName(VFS, path)
                    : (RadpackReader.TryRead(path, RadpackType.Track, out _) as RadpackStage)?.Stage.Name)
                    ?? Path.GetFileNameWithoutExtension(path)
                )
            )
            .DistinctBy(stage => stage.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(stage => stage.Id, Comparer<string>.Create(NaturalCompare.CompareNatural))];
    }

    private static bool IsStockCar(string id)
        => MultiplayerContentPolicy.IsStockCar(id)
           && BackendGameSparker.CarRads.Contains(id["nfmm/".Length..], StringComparer.OrdinalIgnoreCase);

    private void RefreshStageList()
    {
        var query = _state.Picker.Search.Value.Trim();
        _state.Picker.Stages.Value = _stockStages.Where(stage =>
            CollectionOf(stage.Id) == _state.Picker.Collection.Value
            && (stage.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                || stage.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
        ).ToArray();
    }

    private void SelectCollection(string collection)
    {
        if (_state.Picker.OnlineSource.Value || _state.Picker.Collection.Value == collection || _state.Working.Value)
            return;

        _state.Picker.Collection.Value = collection;
        RefreshStageList();
        if (_state.Picker.Stages.Value.FirstOrDefault() is { } stage)
            SelectStage(stage.Id);
    }

    private void OnSearchChanged(string query)
    {
        _state.Picker.Search.Value = query;
        if (!_state.Picker.OnlineSource.Value)
            RefreshStageList();
    }

    private void SelectSource(bool online)
    {
        if (_state.Picker.OnlineSource.Value == online)
            return;

        _searchCancellation?.Cancel();
        _searchGeneration++;
        _state.Picker.OnlineSource.Value = online;
        _state.Picker.Search.Value = "";
        StageSelectView.ClearSearch();
        _state.Picker.Busy.Value = false;
        _state.Picker.Status.Value = "";
        _state.Picker.Stages.Value = [];

        if (online)
            _ = LoadSavedStagesAsync("");
        else
        {
            RefreshStageList();
            if (_state.Picker.Stages.Value.All(stage => stage.Id != _state.Picker.Selected.Value)
                && _state.Picker.Stages.Value.FirstOrDefault() is { } stage)
                SelectStage(stage.Id);
        }
    }

    private async Task LoadSavedStagesAsync(string query)
    {
        if (!_state.Picker.OnlineSource.Value)
            return;

        using var loading = LoadingWork.Begin("Loading saved stages...");
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        var cancellation = _searchCancellation = new CancellationTokenSource();
        var generation = ++_searchGeneration;
        _state.Picker.Busy.Value = true;
        _state.Picker.Status.Value = "";

        try
        {
            var stages = await SavedStageOptions.LoadAsync(
                query,
                _state.Picker,
                refresh: null,
                cancellation.Token
            );
            await LoadingWork.NextFrame;

            if (generation != _searchGeneration)
                return;

            _state.Picker.Stages.Value = stages;
            _state.Picker.Status.Value = SavedStageOptions.Status;
            if (_selectedStage is null && _state.Picker.Stages.Value.FirstOrDefault() is { } first)
                SelectStage(first.Id);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            await LoadingWork.NextFrame;
            if (generation == _searchGeneration)
                _state.Picker.Status.Value = "Could not reach the Archive. Try again.";
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (generation == _searchGeneration)
                _state.Picker.Busy.Value = false;
        }
    }

    private void SelectStage(string stage)
    {
        if (_state.Working.Value || _state.Picker.Stages.Value.FirstOrDefault(option => option.Id == stage) is not { } option)
            return;

        if (stage == _selectedStage?.Id && (_state.StageLoading.Value || _state.Laps.Value > 0))
            return;

        _selectedStage = option;
        _state.Picker.Selected.Value = stage;
        _state.StageName.Value = option.Label;
        _state.StageAuthor.Value = option.Subtitle ?? "";
        _state.Status.Value = "";
        _state.Laps.Value = 0;
        _state.StageReady.Value = false;
        _state.StageLoading.Value = true;
        ClearBoard();
        LoadStage(stage, loadMusic: false, reloadIfLoaded: true);
    }

    private void SelectCar(Rad3d? car)
    {
        if (_selectedCar?.FileName == car?.FileName)
            return;

        _selectedCar = car;
        _state.CarName.Value = car is null ? "" : string.IsNullOrWhiteSpace(car.Stats.Name) ? car.FileName : car.Stats.Name;

        if (_state.StageReady.Value)
        {
            _state.Status.Value = "";
            _ = RefreshBoardAsync();
        }
    }

    private void OpenCarPicker()
    {
        if (_state.Working.Value || _carPicker is not null)
            return;

        FocusManager.ClearFocus();
        var current = _selectedCar is { } car ? new BackendCar(
            CarPaint.CreateInstance(car, skin: CarCosmeticsStore.Get(car.FileName).Skin),
            0,
            0,
            0,
            true
        ) : null;
        _carPicker = new GarageController(
            [],
            current,
            quickSelect: true,
            confirmLabel: "Select car",
            carFilter: id => IsStockCar(id) || RadpackReader.IsArchiveId(id)
        );
        _carPicker.CarSelected += (_, selected) =>
        {
            SelectCar(BackendGameSparker.GetCar(selected.FileName).Rad ?? selected);
            CloseCarPicker();
        };
        _carPicker.CarSelectionCancelled += (_, _) => CloseCarPicker();
        _carPicker.Enter();
        _showCarPicker.Value = true;
    }

    private void CloseCarPicker()
    {
        if (_carPicker is null)
            return;

        FocusManager.ClearFocus();
        _showCarPicker.Value = false;
        _carPicker.End();
        _carPicker = null;
    }

    private void ClearBoard()
    {
        _boardGeneration++;
        _boardCancellation?.Cancel();
        _boardCancellation?.Dispose();
        _boardCancellation = null;
        _state.BoardBusy.Value = false;
        _state.BoardStatus.Value = "";
        _state.Ghosts.Value = [];
        _state.SelectedGhosts.Value = 0;
        _remoteEntries = [];
        _localReplay = null;
        _selectedRemote.Clear();
        _localSelected = false;
    }

    private async Task RefreshBoardAsync()
    {
        ClearBoard();

        if (!_state.StageReady.Value
            || CurrentStage is not { } preview
            || _selectedStage is not { Id: var stage }
            || _selectedCar is not { FileName: var car } model)
            return;

        var generation = _boardGeneration;
        var cancellation = _boardCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        _state.BoardBusy.Value = true;

        try
        {
            var (local, stageKey, carKey) = await Task.Run(() => (
                SavedTimeTrial.Load(car, stage),
                GameplayIdentity.Stage(preview.Backend.StageLoader),
                GameplayIdentity.Model(model)
            ), token);
            await LoadingWork.NextFrame;

            if (generation != _boardGeneration)
                return;

            // An older recording's inputs no longer reproduce, so it cannot stand in as "Your best".
            var currentBest = local is not null
                              && local.TickCount > 0
                              && SavedTimeTrial.IsRanked(local.Version ?? 0);
            _localReplay = currentBest ? local : null;
            _localSelected = _localReplay is not null;
            PublishRows();

            var remote = await _replays.LeaderboardAsync(stageKey, carKey, 10, token);
            await LoadingWork.NextFrame;

            if (generation != _boardGeneration)
                return;

            _remoteEntries = remote;
            if (remote.FirstOrDefault(entry => !IsOwnUpload(entry)) is { } first)
                _selectedRemote.Add(first.Id);
            PublishRows();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
            or IOException or InvalidDataException)
        {
            await LoadingWork.NextFrame;

            if (generation == _boardGeneration)
            {
                // The archive's 400 explains an out-of-date build; other failures stay generic.
                _state.BoardStatus.Value = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest }
                    ? ex.Message
                    : "Leaderboard unavailable.";
            }
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (generation == _boardGeneration)
                _state.BoardBusy.Value = false;
        }
    }

    private void PublishRows()
    {
        var rows = new List<TimeTrialGhostRow>();

        if (_localReplay is not null)
            rows.Add(
                new TimeTrialGhostRow(
                    -1,
                    "Your best",
                    _localReplay.TickCount,
                    _localSelected,
                    Local: true
                )
            );

        for (var i = 0; i < _remoteEntries.Count; i++)
        {
            var entry = _remoteEntries[i];

            if (IsOwnUpload(entry))
                continue;
            rows.Add(
                new TimeTrialGhostRow(
                    entry.Id,
                    entry.Username,
                    entry.TotalTicks,
                    _selectedRemote.Contains(entry.Id),
                    Rank: i + 1
                )
            );
        }

        _state.Ghosts.Value = rows;
        _state.WorldRecord.Value = _remoteEntries.Count > 0 ? _remoteEntries[0].TotalTicks : null;
        _state.SelectedGhosts.Value = (_localSelected ? 1 : 0) + _selectedRemote.Count;
    }

    /// <summary>The player's own upload of the run they already hold locally is not a second ghost.</summary>
    private bool IsOwnUpload(RemoteLeaderboardEntry entry)
        => _localReplay is { } local
           && TimeTrialIdentity.IsOwnBestUpload(
               GameSparker.AccountManager.ActiveAccount?.Username,
               local.TickCount,
               entry.Username,
               entry.TotalTicks
           );

    private void ToggleGhost(int id)
    {
        if (_state.Working.Value || _state.Ghosts.Value.All(ghost => ghost.Id != id))
            return;

        _state.Status.Value = "";

        if (id == -1)
        {
            _localSelected = !_localSelected;
        }
        else if (!_selectedRemote.Add(id))
        {
            _selectedRemote.Remove(id);
        }

        if ((_localSelected ? 1 : 0) + _selectedRemote.Count > MaxGhosts)
        {
            if (id == -1)
                _localSelected = false;
            else
                _selectedRemote.Remove(id);
            _state.Status.Value = $"Race up to {MaxGhosts} ghosts at once.";
        }

        PublishRows();
    }

    private void Play()
    {
        if (_state.CanRace && _selectedStage is { } stage && _selectedCar is { } car)
            _ = StartRaceAsync(stage.Id, car.FileName);
    }

    private async Task StartRaceAsync(string stage, string identity)
    {
        using var loading = LoadingWork.Begin("Preparing ghosts…");
        _state.Working.Value = true;
        _state.Status.Value = "";

        try
        {
            var ghosts = new List<SavedTimeTrial>();
            var names = new List<string>();

            foreach (var entry in _remoteEntries.Where(entry => _selectedRemote.Contains(entry.Id) && !IsOwnUpload(entry)))
            {
                try
                {
                    var bytes = await _replays.DownloadAsync(entry.Id, RadpackLimits.MaxTimeTrialBytes, CancellationToken.None);
                    var replay = await Task.Run(() => SavedTimeTrial.Load(bytes));
                    await LoadingWork.NextFrame;

                    if (_disposed)
                        return;

                    if (replay is null || !SavedTimeTrial.IsRanked(replay.Version ?? 0))
                        throw new InvalidDataException("that replay is not this build's physics version.");

                    ghosts.Add(replay);
                    names.Add(entry.Username);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
                {
                    await LoadingWork.NextFrame;
                    if (!_disposed)
                        _state.Status.Value = $"Could not load {entry.Username}'s ghost: {ex.Message}";

                    return;
                }
            }

            var worn = ghosts.Select(ghost => ghost.Cosmetics)
                .Append(_localSelected ? _localReplay?.Cosmetics : null)
                .Append(CarCosmeticsStore.Get(identity))
                .ToArray();
            await WheelPrefetch.PrepareAsync(worn);
            await SkinPrefetch.PrepareAsync(worn);
            await LoadingWork.NextFrame;

            if (_disposed)
                return;

            var config = new Dictionary<string, object>
            {
                // The gamemode re-reads the local best each run, so a restart after a finish
                // shows the improved run instead of the copy the hub loaded when it opened.
                ["localBest"] = _localSelected,
                ["ghosts"] = ghosts.ToArray(),
                ["ghostNames"] = names.ToArray()
            };
            var factory = GamemodeFactory.Create("nfmm/timetrial", config);
            ClientSidePlayerInfo[] players =
            [
                new("MadPlayer", identity, default, false, true)
                {
                    CarColors = CarPaint.SavedColors(identity), Wheels = CarWheels.Get(identity),
                    Cosmetics = CarCosmeticsStore.Get(identity)
                }
            ];

            LocalRaceHost host;

            try
            {
                host = LocalRaceHost.CreateDeferred(stage, factory, new ClientGamemodeParameters { Players = players });
            }
            catch
            {
                factory.End();

                throw;
            }

            MenuHistory.Remember(stage, identity);
            var race = new RacePhase(stage, factory, players, host, stageSource: this);
            race.Exited += (_, _) => GameSparker.PopGroup(PhaseManager.Groups.Event);
            GameSparker.Phases.ReplaceGroup(race, PhaseManager.Groups.Event);
        }
        catch (Exception ex)
        {
            _state.Status.Value = "Could not start the race: " + ex.Message;
        }
        finally
        {
            _state.Working.Value = false;
        }
    }

    private async Task WatchAsync(int id)
    {
        if (_state.Working.Value || _state.Ghosts.Value.All(ghost => ghost.Id != id))
            return;

        using var loading = LoadingWork.Begin("Loading the replay…");
        _state.Working.Value = true;
        _state.Status.Value = "";

        try
        {
            SavedTimeTrial? replay;

            if (id == -1)
                replay = _localReplay;
            else
            {
                var bytes = await _replays.DownloadAsync(id, RadpackLimits.MaxTimeTrialBytes, CancellationToken.None);
                replay = await Task.Run(() => SavedTimeTrial.Load(bytes));
            }

            await LoadingWork.NextFrame;

            if (_disposed)
                return;

            if (replay is null)
            {
                _state.Status.Value = "That recording could not be read.";

                return;
            }

            if (!SavedTimeTrial.IsPlayable(replay.Version ?? 0))
            {
                _state.Status.Value = "That recording uses a replay format this build cannot play.";

                return;
            }

            await SkinPrefetch.PrepareAsync([replay.Cosmetics]);
            await LoadingWork.NextFrame;

            if (_disposed)
                return;

            GameSparker.PushPhase(new ReplayViewerPhase(replay), PhaseManager.Groups.Event);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            await LoadingWork.NextFrame;
            if (!_disposed)
                _state.Status.Value = "Could not load the replay: " + ex.Message;
        }
        finally
        {
            _state.Working.Value = false;
        }
    }
}
