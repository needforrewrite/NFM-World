using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>
/// The time-trial hub. One screen chooses a stage, the car whose board is shown, which uploaded
/// ghosts to race, and starts the run. Everything here is host-side: the plugin receives the
/// already-downloaded recordings and never touches the network.
/// </summary>
public sealed class TimeTrialPhase : BaseStageRenderingPhase
{
    private const int MaxGhosts = 5;

    private readonly TimeTrialState _state = new();
    private readonly TimeTrialView.Actions _actions;
    private readonly ArchiveReplayClient _replays = new(ArchiveEndpoint.Url);
    private readonly string[] _localStages;
    private readonly IReadOnlyDictionary<string, string> _stageNames;
    private readonly List<TimeTrialCarOption> _cars;
    private readonly AroundStageCamera _aroundStageCamera = new();
    private readonly Dictionary<string, string?> _stageHashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _carHashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _selectedRemote = [];

    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _boardCancellation;
    private int _searchGeneration;
    private int _boardGeneration;
    private string _loadedStage = "";
    private string _selectedStage = "";
    private string _selectedCar = "";
    private string? _pendingPlay;
    private bool _starting;
    private bool _localSelected;
    private bool _watching;
    private bool _disposed;
    private bool _initialized;
    private SavedTimeTrial? _localReplay;
    private IReadOnlyList<RemoteLeaderboardEntry> _remoteEntries = [];

    public TimeTrialPhase() : base()
    {
        _state.MaxGhosts.Value = MaxGhosts;
        _localStages = MenuPreferences.GetStages(VFS);
        _stageNames = MenuPreferences.GetStageNames(VFS);
        _cars = BackendGameSparker.cars.Values
            .SelectMany(cars => cars)
            .Where(car => BackendCar.IsDrivable(car))
            .GroupBy(car => car.FileName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Select(car => new TimeTrialCarOption(
                    car.FileName,
                    string.IsNullOrWhiteSpace(car.Stats.Name) ? car.FileName : car.Stats.Name
                )
            )
            .OrderBy(car => car.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _state.Cars.Value = _cars;

        var rememberedStage = MenuHistory.Stage;
        _selectedStage = _localStages.Contains(rememberedStage, StringComparer.OrdinalIgnoreCase)
            ? rememberedStage
            : _localStages.FirstOrDefault() ?? "";
        _selectedCar = MenuHistory.Car?.FileName is { } remembered
                       && _cars.Any(car => car.Id.Equals(remembered, StringComparison.OrdinalIgnoreCase))
            ? remembered
            : _cars.FirstOrDefault()?.Id ?? "";

        _state.SelectedStage.Value = _selectedStage;
        _state.SelectedCar.Value = _selectedCar;
        _state.CarName.Value = _cars.FirstOrDefault(car => car.Id == _selectedCar)?.Label ?? _selectedCar;
        UpdateStageHeading();

        _actions = new TimeTrialView.Actions(
            StageSelected: SelectStage,
            SearchChanged: OnSearchChanged,
            OnlineSearch: query => _ = SearchOnlineAsync(query),
            SourceSelected: SelectSource,
            CarSelected: SelectCar,
            ToggleGhost: ToggleGhost,
            WatchGhost: id => _ = WatchAsync(id),
            Play: Play,
            Back: GameSparker.ReturnToMainMenu
        );

        RefreshStageList();
        _initialized = true;

        if (!string.IsNullOrEmpty(_selectedStage))
            LoadStage(_selectedStage, loadMusic: false, reloadIfLoaded: true);
    }

    public override Node BuildUi() => TimeTrialView.Build(_state, _actions);

    public override void GameTick()
    {
        base.GameTick();

        if (CurrentStage != null)
            _aroundStageCamera.AroundStage(Camera, CurrentStage.Backend);
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (!imguiWantsKeyboard)
            TimeTrialView.HandleKey(_state, _actions, key);
    }

    public override void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (key is Key.Up or Key.Down or Key.Left or Key.Right)
            KeyPressed(key, imguiWantsKeyboard, keys);
    }

    protected override void OnStageLoaded()
    {
        if (!_initialized)

            return;

        CurrentStage!.FadeFromOverride = 9999999;
        _aroundStageCamera.Reset();
        _aroundStageCamera.AroundStage(Camera, CurrentStage.Backend);
        _loadedStage = StageName!;
        _state.Busy.Value = false;
        UpdateStageHeading();
        _ = RefreshBoardAsync();

        if (_pendingPlay == StageName)
        {
            _pendingPlay = null;
            Play();
        }
    }

    protected override void OnStageLoadFailed(Exception error)
    {
        _state.Busy.Value = false;
        _state.Status.Value = "Could not load the stage: " + error.Message;
        _pendingPlay = null;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _disposed = true;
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

    // ── Stage / car selection ─────────────────────────────────────────

    private void RefreshStageList()
    {
        var query = _state.Search.Value.Trim();
        var stages = _localStages
            .Where(id => query.Length == 0
                         || StageLabel(id).Contains(query, StringComparison.OrdinalIgnoreCase)
                         || id.Contains(query, StringComparison.OrdinalIgnoreCase)
            )
            .Select(id => new TimeTrialStageOption(id, StageLabel(id)))
            .ToArray();

        _state.Stages.Value = stages;

        if (stages.Length > 0 && !stages.Any(stage => stage.Id == _selectedStage))
            _state.SelectedStage.Value = _selectedStage;
    }

    private string StageLabel(string id)
        => _stageNames.TryGetValue(id, out var name) ? name : id;

    private void UpdateStageHeading()
    {
        _state.SelectedStage.Value = _selectedStage;
        _state.StageName.Value = string.IsNullOrEmpty(_selectedStage) ? "TIME TRIALS" : StageLabel(_selectedStage);
        _state.StageHint.Value = "One board per car. Only ghosts of the same car are raced.";
    }

    private void OnSearchChanged(string query)
    {
        _state.Search.Value = query;

        if (_state.OnlineSource.Value)

            return;

        RefreshStageList();
    }

    private void SelectSource(bool online)
    {
        if (_state.OnlineSource.Value == online)

            return;

        _searchCancellation?.Cancel();
        _searchGeneration++;
        _state.OnlineSource.Value = online;
        _state.Search.Value = "";
        _state.Busy.Value = false;
        _state.Status.Value = "";

        if (online)
        {
            _ = SearchOnlineAsync("");

            return;
        }

        RefreshStageList();

        if (!_localStages.Contains(_selectedStage, StringComparer.OrdinalIgnoreCase)
            && _localStages.FirstOrDefault() is { } local)
        {
            SelectStage(local);

            return;
        }

        if (!string.IsNullOrEmpty(_selectedStage) && _selectedStage != _loadedStage)
            SelectStage(_selectedStage);
    }

    private async Task SearchOnlineAsync(string query)
    {
        using var loading = LoadingWork.Begin("Searching the archive…");
        _searchCancellation?.Cancel();
        var cancellation = _searchCancellation = new CancellationTokenSource();
        var generation = ++_searchGeneration;
        _state.Busy.Value = true;
        _state.Status.Value = "";

        try
        {
            var page = await GarageController.ContentClient.SearchAsync(query, "Stage", 40, null, cancellation.Token);
            await LoadingWork.NextFrame;

            if (generation != _searchGeneration)

                return;

            _state.Stages.Value = page.Items
                .Where(item => item.Eligible)
                .Select(item => new TimeTrialStageOption(
                        RadpackReader.ArchivePrefix + item.ContentHash.ToLowerInvariant(),
                        item.Name,
                        item.AuthorByline
                    )
                )
                .ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            await LoadingWork.NextFrame;

            if (generation != _searchGeneration)

                return;

            _state.Stages.Value = [];
            _state.Status.Value = "Could not search the archive: " + ex.Message;
        }
        finally
        {
            await LoadingWork.NextFrame;

            if (generation == _searchGeneration)
                _state.Busy.Value = false;
        }
    }

    private void SelectStage(string stage)
    {
        if (string.IsNullOrEmpty(stage))

            return;

        if (stage == _selectedStage && stage == _loadedStage)
        {
            _ = RefreshBoardAsync();

            return;
        }

        _selectedStage = stage;
        _state.SelectedStage.Value = stage;
        _state.Status.Value = "";
        UpdateStageHeading();

        _state.Busy.Value = true;
        LoadStage(stage, loadMusic: false, reloadIfLoaded: true);
        _ = RefreshBoardAsync();
    }

    private void SelectCar(string carId)
    {
        if (_selectedCar == carId)

            return;

        _selectedCar = carId;
        _state.SelectedCar.Value = carId;
        _state.CarName.Value = _cars.FirstOrDefault(car => car.Id == carId)?.Label ?? carId;
        _ = RefreshBoardAsync();
    }

    // ── Board ─────────────────────────────────────────────────────────

    private async Task RefreshBoardAsync()
    {
        var stage = _selectedStage;
        var car = _selectedCar;

        if (string.IsNullOrEmpty(stage) || string.IsNullOrEmpty(car))

            return;

        var generation = ++_boardGeneration;
        _boardCancellation?.Cancel();
        _boardCancellation?.Dispose();
        var cancellation = _boardCancellation = new CancellationTokenSource();
        _state.BoardBusy.Value = true;
        _state.BoardStatus.Value = "";
        _state.Status.Value = "";
        _state.HasBoard.Value = false;
        _state.Ghosts.Value = [];
        _remoteEntries = [];
        _localReplay = null;
        _selectedRemote.Clear();
        _localSelected = false;

        var stageHash = await HashAsync(stage, AssetKind.Stage, cancellation.Token);
        var carHash = await HashAsync(car, AssetKind.Car, cancellation.Token);

        if (cancellation.IsCancellationRequested || generation != _boardGeneration)

            return;

        try
        {
            var local = await Task.Run(() => SavedTimeTrial.Load(car, stage), cancellation.Token);

            if (cancellation.IsCancellationRequested || generation != _boardGeneration)

                return;

            _localReplay = local is not null && local.TickCount > 0 && SavedTimeTrial.IsPlayable(local.Version ?? 0)
                ? local
                : null;
            _localSelected = _localReplay is not null;

            if (stageHash is null || carHash is null)
            {
                _state.BoardStatus.Value =
                    "This stage or car has no published identity, so there is no online board. Race your local best or pick published content.";
                _state.HasBoard.Value = false;
                PublishRows();

                return;
            }

            var remote = await _replays.LeaderboardAsync(stageHash, carHash, 10, cancellation.Token);
            await LoadingWork.NextFrame;

            if (cancellation.IsCancellationRequested || generation != _boardGeneration)

                return;

            _remoteEntries = remote;

            if (remote.Count > 0)
                _selectedRemote.Add(remote[0].Id);

            _state.HasBoard.Value = true;
            PublishRows();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException
            or System.Text.Json.JsonException or IOException)
        {
            await LoadingWork.NextFrame;

            if (cancellation.IsCancellationRequested || generation != _boardGeneration)

                return;

            _state.BoardStatus.Value = "Could not load the board: " + ex.Message;
            _state.HasBoard.Value = false;
            PublishRows();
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
                    null,
                    _localSelected,
                    Local: true
                )
            );

        for (var i = 0; i < _remoteEntries.Count; i++)
        {
            var entry = _remoteEntries[i];
            rows.Add(
                new TimeTrialGhostRow(
                    entry.Id,
                    entry.Username,
                    entry.TotalTicks,
                    entry.CreatedAt,
                    _selectedRemote.Contains(entry.Id)
                )
            );
        }

        _state.Ghosts.Value = rows;
        _state.SelectedGhosts.Value = (_localSelected ? 1 : 0) + _selectedRemote.Count;
    }

    private void ToggleGhost(int id)
    {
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

    private async Task<string?> HashAsync(string identity, AssetKind kind, CancellationToken ct)
    {
        var cache = kind == AssetKind.Stage ? _stageHashes : _carHashes;

        if (cache.TryGetValue(identity, out var cached))

            return cached;

        if (ContentHashes.TryResolve(identity, out var hash))

            return cache[identity] = hash;

        try
        {
            var resolved = await Task.Run(
                () => StockCatalog.Find(AppContext.BaseDirectory, kind, identity)?.Hash,
                ct
            );
            cache[identity] = resolved;

            return resolved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            cache[identity] = null;

            return null;
        }
    }

    // ── Race / watch ──────────────────────────────────────────────────

    private void Play()
    {
        if (_starting)

            return;

        if (_state.BoardBusy.Value && !_state.HasBoard.Value)
        {
            _state.Status.Value = "Wait for the board to finish loading.";

            return;
        }

        if (string.IsNullOrEmpty(_selectedStage) || string.IsNullOrEmpty(_selectedCar))
        {
            _state.Status.Value = "Pick a stage and a car first.";

            return;
        }

        if (_selectedStage != _loadedStage || IsStageLoading)
        {
            _pendingPlay = _selectedStage;
            _state.Busy.Value = true;
            _state.Status.Value = "Loading the stage…";

            if (!IsStageLoading)
                LoadStage(_selectedStage, loadMusic: false, reloadIfLoaded: true);

            return;
        }

        if (CurrentStage?.Backend.Checkpoints.Count is not > 0)
        {
            _state.Status.Value = "This stage has no checkpoints, so a time trial cannot be scored.";

            return;
        }

        _ = StartRaceAsync();
    }

    private async Task StartRaceAsync()
    {
        _starting = true;
        using var loading = LoadingWork.Begin("Preparing ghosts…");
        _state.Busy.Value = true;
        _state.Status.Value = "";

        try
        {
            var ghosts = new List<SavedTimeTrial>();
            var names = new List<string>();

            if (_localSelected && _localReplay is not null)
            {
                ghosts.Add(_localReplay);
                names.Add("Your best");
            }

            foreach (var entry in _remoteEntries.Where(entry => _selectedRemote.Contains(entry.Id)))
            {
                try
                {
                    var bytes = await _replays.DownloadAsync(entry.Id, RadpackLimits.MaxTimeTrialBytes, CancellationToken.None);
                    var replay = await Task.Run(() => SavedTimeTrial.Load(bytes));

                    if (replay is null || (replay.Version ?? 0) != SavedTimeTrial.CURRENT_VERSION)

                        throw new InvalidDataException("that replay is not this build's physics version.");

                    ghosts.Add(replay);
                    names.Add(entry.Username);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
                {
                    _state.Status.Value = $"Could not load {entry.Username}'s ghost: {ex.Message}";

                    return;
                }
            }

            if (_disposed)

                return;

            var config = new Dictionary<string, object>
            {
                ["ghosts"] = ghosts.ToArray(),
                ["ghostNames"] = names.ToArray()
            };
            var factory = GamemodeFactory.Create("nfmm/timetrial", config);
            var identity = _selectedCar;
            ClientSidePlayerInfo[] players =
            [
                new("MadPlayer", identity, default, false, true)
                {
                    CarColors = CarPaint.SavedColors(identity), Wheels = CarWheels.Get(identity)
                }
            ];

            LocalRaceHost host;

            try
            {
                host = LocalRaceHost.CreateDeferred(_selectedStage, factory, new ClientGamemodeParameters { Players = players });
            }
            catch
            {
                factory.End();

                throw;
            }

            MenuHistory.Remember(_selectedStage, identity);
            var race = new RacePhase(_selectedStage, factory, players, host, stageSource: this);
            race.Exited += (_, _) => GameSparker.PopGroup(PhaseManager.Groups.Event);
            GameSparker.Phases.ReplaceGroup(race, PhaseManager.Groups.Event);
        }
        catch (Exception ex)
        {
            _state.Status.Value = "Could not start the race: " + ex.Message;
        }
        finally
        {
            _starting = false;
            _state.Busy.Value = false;
        }
    }

    private async Task WatchAsync(int id)
    {
        if (_watching)

            return;

        _watching = true;
        using var loading = LoadingWork.Begin("Loading the replay…");
        _state.Busy.Value = true;
        _state.Status.Value = "";

        try
        {
            SavedTimeTrial? replay;

            if (id == -1)
                replay = _localReplay ?? await Task.Run(() => SavedTimeTrial.Load(_selectedCar, _selectedStage));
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

            GameSparker.PushPhase(new ReplayViewerPhase(replay), PhaseManager.Groups.Event);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            _state.Status.Value = "Could not load the replay: " + ex.Message;
        }
        finally
        {
            _watching = false;

            if (!_disposed)
                _state.Busy.Value = false;
        }
    }
}
