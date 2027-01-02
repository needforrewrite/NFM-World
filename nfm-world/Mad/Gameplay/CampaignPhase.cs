using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using SignalsDotnet;

namespace NFMWorld.Gameplay;

/// <summary>A singleplayer campaign: pick an unlocked stage, then race or practice it.</summary>
public sealed class CampaignPhase : StageSelectionPhase
{
    private readonly CampaignDefinition _campaign;
    private readonly CampaignProgress _progress;
    private readonly bool _testDrive;
    private readonly Task<string?> _cars;
    private readonly CampaignState _state = new();
    private readonly CampaignView.Actions _actions;
    private readonly Signal<bool> _showCarPicker = new(false);

    private GarageController? _carPicker;
    private CampaignWin? _pendingWin;
    private bool _reporting;
    private bool _disposed;

    /// <param name="testDrive">Everything is unlocked and nothing is saved, for the editor.</param>
    public CampaignPhase(CampaignDefinition campaign, CampaignProgress progress, bool testDrive = false)
    {
        _testDrive = testDrive;
        _campaign = testDrive
            ? campaign with
            {
                StartingCars = campaign.Roster,
                StartingStages = campaign.Stages.Select(stage => stage.Stage).ToArray()
            }
            : campaign;
        _progress = progress;
        _actions = new CampaignView.Actions(SelectStage, Run);
        _state.Title.Value = _campaign.Name;
        Publish();
        SelectStage(testDrive ? _campaign.Stages[0].Stage : _progress.Frontier(_campaign).Stage);
        _cars = PrepareCarsAsync();
    }

    /// <summary>Downloads the roster's archive cars so their names and pictures resolve.</summary>
    private async Task<string?> PrepareCarsAsync()
    {
        var cars = _campaign.Roster.Where(RadpackReader.IsArchiveId).ToArray();

        if (cars.Length == 0)
            return null;

        var error = await PrepareContentAsync(cars.Select(id => (id, AssetKind.Car)));
        await LoadingWork.NextFrame;

        if (!_disposed)
        {
            Publish();
            _state.Unlocks.Value = string.Join(", ", SelectedStage.UnlocksCars.Select(CarName));
            _state.Status.Value = error ?? "";
        }

        return error;
    }

    private void Save()
    {
        if (!_testDrive)
            _progress.Save();
    }

    public override DiscordPresence? Presence
    {
        get
        {
            var stageId = _state.Selected.Value.Length > 0 ? _state.Selected.Value : StageName ?? "";
            var stageName = DiscordPresenceBuilder.StageName(this);

            return DiscordPresenceBuilder.Stage(
                $"campaign:{_campaign.Id}:{stageId}",
                stageName,
                $"Campaign · {_campaign.Name}",
                stageId,
                stageName
            );
        }
    }

    public override Node BuildUi() => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
        children:
        [
            CampaignView.Build(_state, _actions),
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

    public override void Enter()
    {
        base.Enter();

        // A race resets the World values this preview was loaded with.
        if (_state.Selected.Value.Length > 0 && !IsStageLoading)
            LoadStage(_state.Selected.Value, loadMusic: false, reloadIfLoaded: true);

        ShowWin();
        _ = SendReportsAsync();
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (_carPicker is { } picker)
        {
            picker.KeyPressed(key, imguiWantsKeyboard, keys);

            return;
        }

        if (imguiWantsKeyboard || GameSparker.MessageWindow.IsOpen)
            return;

        switch (key)
        {
            case Key.Up:
                MoveStage(-1);

                break;
            case Key.Down:
                MoveStage(1);

                break;
            case Key.Left:
                MoveAction(-1);

                break;
            case Key.Right:
                MoveAction(1);

                break;
            case Key.Enter:
                Run(_state.Highlighted.Value);

                break;
            case Key.Escape:
                Run(CampaignAction.Back);

                break;
        }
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

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _disposed = true;
            CloseCarPicker();
        }
    }

    private void Publish()
    {
        var unlocked = _progress.UnlockedStages(_campaign);
        var won = _progress.For(_campaign.Id).Won;

        _state.Stages.Value = _campaign.Stages.Select((stage, i) => new CampaignStageRow(
                stage.Stage,
                i + 1,
                stage.Title ?? MenuPreferences.GetStageName(VFS, $"data/stages/{stage.Stage}.txt") ?? stage.Stage,
                unlocked.Contains(stage.Stage),
                won.Contains(stage.Stage)
            )
        ).ToArray();
        _state.CarName.Value = CarName(_progress.Car(_campaign));
    }

    private static string CarName(string id)
        => BackendGameSparker.GetCar(id).Rad is { } car && !string.IsNullOrWhiteSpace(car.Stats.Name)
            ? car.Stats.Name
            : id;

    private CampaignStage SelectedStage
        => _campaign.Stages.First(stage => stage.Stage == _state.Selected.Value);

    private void SelectStage(string id)
    {
        if (_state.Working.Value || _state.Selected.Value == id || !_progress.UnlockedStages(_campaign).Contains(id))
            return;

        _state.Selected.Value = id;
        var stage = SelectedStage;
        _state.Opponents.Value = stage.Ai.Opponents;
        _state.Unlocks.Value = string.Join(", ", stage.UnlocksCars.Select(CarName));
        _state.Status.Value = "";
        LoadStage(id, loadMusic: false, reloadIfLoaded: true);
    }

    private void MoveStage(int step)
    {
        var rows = _state.Stages.Value.Where(row => row.Unlocked).ToArray();
        var index = Array.FindIndex(rows, row => row.Id == _state.Selected.Value) + step;

        if (index >= 0 && index < rows.Length)
            SelectStage(rows[index].Id);
    }

    private void MoveAction(int step)
    {
        var count = Enum.GetValues<CampaignAction>().Length;
        _state.Highlighted.Value = (CampaignAction)(((int)_state.Highlighted.Value + step + count) % count);
    }

    private void Run(CampaignAction action)
    {
        if (action == CampaignAction.Back)
        {
            GameSparker.ReturnToMainMenu();

            return;
        }

        if (_state.Working.Value)
            return;

        switch (action)
        {
            case CampaignAction.Play:
                _ = StartRaceAsync(practice: false);

                break;
            case CampaignAction.Practice:
                _ = StartRaceAsync(practice: true);

                break;
            case CampaignAction.ChangeCar:
                _ = OpenCarPickerAsync();

                break;
            case CampaignAction.NewRun:
                ConfirmNewRun();

                break;
        }
    }

    private void ConfirmNewRun()
        => GameSparker.MessageWindow.ShowYesNo(
            "New run",
            "Restart the campaign? Unlocked stages and cars in this campaign reset.",
            result =>
            {
                if (result != MessageWindow.MessageResult.Yes || _disposed)
                    return;

                _progress.NewRun(_campaign.Id);
                Save();
                Publish();
                _state.Selected.Value = "";
                SelectStage(_progress.Frontier(_campaign).Stage);
            }
        );

    private async Task OpenCarPickerAsync()
    {
        _state.Working.Value = true;
        var error = await _cars;
        await LoadingWork.NextFrame;
        _state.Working.Value = false;

        if (_disposed || _carPicker is not null)
            return;

        if (error is not null)
        {
            _state.Status.Value = error;

            return;
        }

        FocusManager.ClearFocus();
        var id = _progress.Car(_campaign);
        var unlocked = _progress.UnlockedCars(_campaign);
        var current = BackendGameSparker.GetCar(id).Rad is { } car
            ? new BackendCar(CarPaint.CreateInstance(car, skin: CarCosmeticsStore.Get(id).Skin), 0, 0, 0, true)
            : null;
        // The picker records its choice as the menu car; the campaign keeps its own.
        var menuCar = MenuHistory.LastPlayed.Car;

        _carPicker = new GarageController(
            [],
            current,
            quickSelect: true,
            confirmLabel: "Select car",
            carFilter: unlocked.Contains,
            pool: unlocked.Any(RadpackReader.IsArchiveId)
                ? [.. _campaign.Roster.Where(unlocked.Contains).Select(car => BackendGameSparker.GetCar(car).Rad).OfType<Rad3d>()]
                : null
        );
        _carPicker.CarSelected += (_, selected) =>
        {
            MenuHistory.Remember(car: menuCar);

            if (unlocked.Contains(selected.FileName))
            {
                _progress.For(_campaign.Id).Car = selected.FileName;
                Save();
                _state.CarName.Value = CarName(selected.FileName);
            }

            CloseCarPicker();
        };
        _carPicker.CarSelectionCancelled += (_, _) =>
        {
            MenuHistory.Remember(car: menuCar);
            CloseCarPicker();
        };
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

    private async Task StartRaceAsync(bool practice)
    {
        using var loading = LoadingWork.Begin("Loading the race…");
        _state.Working.Value = true;
        _state.Status.Value = "";

        try
        {
            var stage = SelectedStage;
            var car = _progress.Car(_campaign);

            List<(string, AssetKind)> content = [(stage.Stage, AssetKind.Stage)];

            if (!practice)
                content.Add((stage.Gamemode, AssetKind.Gamemode));

            if (await _cars is { } missingCar)
            {
                _state.Status.Value = missingCar;

                return;
            }

            await WheelPrefetch.PrepareAsync([CarCosmeticsStore.Get(car)]);
            await SkinPrefetch.PrepareAsync([CarCosmeticsStore.Get(car)]);
            await LoadingWork.NextFrame;

            if (_disposed)
                return;

            ClientSidePlayerInfo[] players = [FreePlayRoster.Player(car)];

            if (!practice)
            {
                var frontier = _testDrive ? stage : _progress.Frontier(_campaign);
                var lineup = CampaignLineup.Create(_campaign, stage, frontier, car, System.Random.Shared);
                players =
                [
                    .. players,
                    .. lineup.Select(entry => FreePlayRoster.Bot(entry.Car, entry.Name, stage.Drivers.For(entry.Car)))
                ];

                content.AddRange(players.Where(player => player.Ai is not null).Select(player => (player.Ai!.Id, AssetKind.Ai)));
            }

            if (await PrepareContentAsync(content) is { } error)
            {
                _state.Status.Value = error;

                return;
            }

            await LoadingWork.NextFrame;

            if (_disposed)
                return;

            var factory = practice
                ? GamemodeFactory.Create(
                    "nfmm/timetrial",
                    new Dictionary<string, object>
                    {
                        ["localBest"] = true,
                        ["ghosts"] = Array.Empty<SavedTimeTrial>(),
                        ["ghostNames"] = Array.Empty<string>()
                    }
                )
                : GamemodeFactory.Create(
                    stage.Gamemode,
                    stage.Config.ToDictionary(entry => entry.Key, object (entry) => entry.Value)
                );

            LocalRaceHost host;

            try
            {
                host = LocalRaceHost.CreateDeferred(stage.Stage, factory, new ClientGamemodeParameters { Players = players });
            }
            catch
            {
                factory.End();

                throw;
            }

            var race = new RacePhase(stage.Stage, factory, players, host);
            race.Exited += (_, _) => GameSparker.PopGroup(PhaseManager.Groups.Event);

            if (!practice && !_testDrive)
                race.ClientWon += () => RecordWin(stage.Stage, car, race.ClientKills);

            GameSparker.PushPhase(race, PhaseManager.Groups.Event);
        }
        catch (Exception ex)
        {
            Logging.Error($"Could not start the campaign race: {ex}");
            _state.Status.Value = "Could not start the race: " + ex.Message;
        }
        finally
        {
            _state.Working.Value = false;
        }
    }

    /// <summary>Downloads the archive assets among <paramref name="content"/>. Returns the reason when one is unavailable.</summary>
    private static async Task<string?> PrepareContentAsync(IEnumerable<(string Id, AssetKind Kind)> content)
    {
        var assets = content.Where(asset => RadpackReader.IsArchiveId(asset.Id)).Distinct().ToArray();

        if (assets.Length == 0)
            return null;

        using var client = new ArchiveContentClient(ArchiveEndpoint.Url);

        foreach (var (id, kind) in assets)
        {
            var result = await ContentCache.PrepareAsync(client, id, kind, CancellationToken.None);

            if (!result.Ok)
                return $"Could not download a campaign {kind.ToString().ToLowerInvariant()}: {result.Error}";
        }

        return null;
    }

    private void RecordWin(string stageId, string car, int kills)
    {
        var win = _progress.RecordWin(_campaign, stageId, car, kills);

        if (win.CompletedRun && _campaign.Bundled && GameSparker.AccountManager.ActiveAccount is { } account)
            _progress.Pending.Add(
                new PendingReport(
                    _campaign.Id,
                    _progress.For(_campaign.Id).RunId,
                    account.Username,
                    _progress.RunFeats(_campaign)
                )
            );

        Save();

        if (win.CompletedRun || win.Stages.Length > 0 || win.Cars.Length > 0)
            _pendingWin = win;
    }

    private void ShowWin()
    {
        if (_pendingWin is not { } win)
            return;

        _pendingWin = null;
        Publish();

        var lines = new List<string>();

        if (win.CompletedRun)
        {
            lines.Add($"{_campaign.Name} complete!");

            if (_campaign.Bundled && GameSparker.AccountManager.ActiveAccount is null)
                lines.Add("Sign in to earn campaign rewards.");
        }

        foreach (var id in win.Stages)
        {
            if (_state.Stages.Value.FirstOrDefault(row => row.Id == id) is { } row)
                lines.Add($"Stage {row.Number} is now unlocked!");
        }

        lines.AddRange(win.Cars.Select(car => $"{CarName(car)} has been unlocked!"));
        GameSparker.MessageWindow.ShowMessage("You won!", string.Join("\n", lines));
        SelectStage(_progress.Frontier(_campaign).Stage);
    }

    private async Task SendReportsAsync()
    {
        var manager = GameSparker.AccountManager;

        if (_testDrive || _reporting || manager.ActiveAccount is not { Username: var username })
            return;

        _reporting = true;

        try
        {
            foreach (var report in _progress.Pending.Where(report => report.Account == username).ToArray())
            {
                if (manager.ActiveAccount?.Username != username
                    || !await manager.ReportCampaignAsync(report.Campaign, report.RunId, report.Feats, CancellationToken.None))
                    return;

                await LoadingWork.NextFrame;
                _progress.Pending.Remove(report);
                _progress.Save();
                await Accounts.CosmeticInventory.RefreshAsync(manager);
            }
        }
        finally
        {
            _reporting = false;
        }
    }
}
