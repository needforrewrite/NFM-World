using System.Net.Http;
using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>
/// Stage selection: the shared Sx selector over every playable stage (text, radpack and public
/// archive stages), with this phase owning the 3D preview and its music.
/// </summary>
public class StageSelectPhase : StageSelectionPhase
{
    public event EventHandler<string>? StageSelected;

    /// <summary>Raised by a free-play selector once a stage and its rules are ready.</summary>
    public event EventHandler<FreePlayRequest>? FreePlayRequested;

    private readonly FreePlaySetupState? _freePlaySetup;
    private readonly ContentPicker _gamemodePicker = new();
    private readonly string[] _allStages;
    private readonly IReadOnlyDictionary<string, string> _stageNames;
    private readonly StageSelectState _state = new();
    private readonly StageSelectView.Actions _actions;
    private bool _confirmAfterLoad;
    private string _loadedStage = "";
    private int _floatTick;
    private CancellationTokenSource? _onlineCancellation;
    private int _onlineGeneration;

    public StageSelectPhase(bool freePlay = false, Action? back = null) : base()
    {
        if (freePlay)
        {
            _freePlaySetup = new FreePlaySetupState();
            _state.ConfirmLabel.Value = "NEXT";
        }

        _actions = new StageSelectView.Actions(
            CollectionSelected: SelectCollection,
            StageSelected: SelectStage,
            SearchChanged: OnSearchChanged,
            Confirm: Confirm,
            Back: back ?? GameSparker.ReturnToMainMenu,
            SourceSelected: SetOnlineSource,
            OnlineSearch: query => _ = LoadSavedStagesAsync(query),
            BrowseArchive: () => ArchiveBrowser.Open(
                AssetKind.Stage,
                () =>
                {
                    if (_state.OnlineSource.Value)
                    {
                        StageSelectView.ClearSearch();
                        _state.Search.Value = "";
                        _ = LoadSavedStagesAsync("");
                    }
                    else
                        SetOnlineSource(true);
                }
            )
        );
        _allStages = MenuPreferences.GetStages(VFS);
        _stageNames = MenuPreferences.GetStageNames(VFS);

        if (_allStages.Length == 0)
            throw new DirectoryNotFoundException(
                "No playable stages were found in data/stages. Check that the game assets are installed."
            );

        var collections = _allStages
            .Select(CollectionOf)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _state.Collections.Value = collections;
        _state.BrowserOpen.Value = true;

        // Start somewhere in the middle of the first collection, as the old screen did.
        var collection = collections[new System.Random().Next(0, collections.Length)];
        _state.Collection.Value = collection;
        RefreshStages(loadPreview: true);
    }

    public override DiscordPresence? Presence
    {
        get
        {
            var stageId = _state.Selected.Value.Length > 0 ? _state.Selected.Value : StageName ?? "";
            var stageName = _state.PreviewName.Value.Length > 0
                ? _state.PreviewName.Value
                : DiscordPresenceBuilder.StageName(this);

            return DiscordPresenceBuilder.Stage(
                "stage-select:" + stageId,
                stageName,
                "Free Play",
                stageId,
                stageName
            );
        }
    }

    public override Node? BuildUi()
    {
        var preview = StageSelectView.Preview(_state, _actions);

        if (_freePlaySetup is null)
            return preview;

        return Sx.View(
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children:
            [
                preview,
                FreePlaySetupView.Build(_freePlaySetup, StartFreePlay, CloseFreePlaySetup, BrowseGamemodes),
                _gamemodePicker.Build()
            ]
        );
    }

    internal bool ShowingLoadingOverlay => _state.Busy.Value;

    internal bool FreePlayPanelOpen => _freePlaySetup is { Visible.Value: true };

    protected override void OnStageLoaded()
    {
        base.OnStageLoaded();
        var stage = CurrentStage!.Backend;
        _loadedStage = StageName!;
        _state.PreviewName.Value = _state.Stages.Value.FirstOrDefault(option => option.Id == _loadedStage)?.Label
                                   ?? stage.Name;
        ShowDescription(stage.StageLoader);

        if (_state.Selected.Value != StageName)
        {
            if (!_state.OnlineSource.Value)
            {
                _state.Busy.Value = false;
                _state.ConfirmEnabled.Value = _state.Selected.Value.Length > 0;
            }

            return;
        }

        _state.Busy.Value = false;
        _state.ConfirmEnabled.Value = true;
        _state.Status.Value = "";

        if (_confirmAfterLoad)
        {
            _confirmAfterLoad = false;

            if (_freePlaySetup is not null)
                _freePlaySetup.Open(StageName!, _state.PreviewName.Value);
            else
                StageSelected?.Invoke(this, StageName!);
        }
    }

    protected override void OnStageLoadFailed(Exception error)
    {
        _state.DescriptionLines.Value = [];
        _state.Busy.Value = false;
        _state.ConfirmEnabled.Value = false;
        _state.Status.Value = "Could not load the stage: " + error.Message;
        _confirmAfterLoad = false;
    }

    /// <summary>The loaded stage's briefing, or nothing when every line is blank.</summary>
    private void ShowDescription(StageLoader loader)
    {
        var lines = loader.Description;
        _state.DescriptionLines.Value = lines.Any(line => !string.IsNullOrWhiteSpace(line)) ? [.. lines] : [];
        _floatTick = 0;
        _state.DescriptionFloat.Value = 0;
    }

    private string StageLabel(string stageId)
    {
        if (_stageNames.TryGetValue(stageId, out var name))
            return name;

        var slash = stageId.LastIndexOf('/');

        return slash < 0 ? stageId : stageId[(slash + 1)..];
    }

    private void SetOnlineSource(bool online)
    {
        if (_state.OnlineSource.Value == online)
            return;

        _onlineCancellation?.Cancel();
        _onlineGeneration++;
        _confirmAfterLoad = false;

        _state.OnlineSource.Value = online;
        _state.BrowsingCollections.Value = false;
        _state.Search.Value = "";
        StageSelectView.ClearSearch();
        _state.Busy.Value = false;
        _state.Status.Value = "";
        _state.Restriction.Value = "";
        _state.Selected.Value = "";
        _state.ConfirmEnabled.Value = false;
        _state.Stages.Value = [];

        if (online)
        {
            _ = LoadSavedStagesAsync("");

            return;
        }

        if (_state.Collections.Value.Count > 0 && !_state.Collections.Value.Contains(_state.Collection.Value))
            _state.Collection.Value = _state.Collections.Value[0];
        RefreshStages(loadPreview: true);
    }

    private async Task LoadSavedStagesAsync(string query)
    {
        using var loading = LoadingWork.Begin("Loading saved stages...");
        _onlineCancellation?.Cancel();
        _onlineCancellation?.Dispose();
        var cancellation = _onlineCancellation = new CancellationTokenSource();
        var generation = ++_onlineGeneration;
        _state.Busy.Value = true;
        _state.Status.Value = "";

        try
        {
            var options = await SavedStageOptions.LoadAsync(
                query,
                _state,
                () => _ = LoadSavedStagesAsync(_state.Search.Value),
                cancellation.Token
            );
            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            _state.Stages.Value = options;

            if (string.IsNullOrWhiteSpace(query) && !options.Any(option => option.Id == _state.Selected.Value))
            {
                _confirmAfterLoad = false;
                _state.Selected.Value = "";
                _state.ConfirmEnabled.Value = false;
            }

            _state.Status.Value = SavedStageOptions.Status;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            _state.Stages.Value = [];
            _state.Status.Value = "Could not load your saved stages.";
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (generation == _onlineGeneration)
                _state.Busy.Value = false;
        }
    }

    private void SelectCollection(string collection)
    {
        if (_state.OnlineSource.Value || _state.Collection.Value == collection)
            return;

        _state.Collection.Value = collection;
        RefreshStages(loadPreview: true);
    }

    private void OnSearchChanged(string query)
    {
        _state.Search.Value = query;
        RefreshStages(loadPreview: false);
    }

    private void SelectStage(string stageId)
    {
        var option = _state.Stages.Value.FirstOrDefault(stage => stage.Id == stageId);

        if (option is null)
            return;

        _state.Selected.Value = stageId;
        _state.ConfirmEnabled.Value = true;
        _state.Status.Value = "";

        if (stageId == _loadedStage && !IsStageLoading)
            return;
        _state.DescriptionLines.Value = [];

        if (RadpackReader.IsArchiveId(stageId))
        {
            // Archive stages have to be downloaded and verified before the preview can read them.
            PrepareStage(stageId, confirmAfter: false);

            return;
        }

        _confirmAfterLoad = false;
        _state.Busy.Value = true;
        _state.ConfirmEnabled.Value = false;
        LoadStage(stageId, loadMusic: false, reloadIfLoaded: true);
        // ApplyValues re-applies the stage's fadefrom() every frame, so override it after that.
        if (CurrentStage != null)
            CurrentStage.FadeFromOverride = 9999999;
    }

    /// <summary>Prepares a public stage, then previews it or starts the race when asked.</summary>
    private void PrepareStage(string stageId, bool confirmAfter)
    {
        _confirmAfterLoad = confirmAfter;
        _state.Busy.Value = true;
        _state.ConfirmEnabled.Value = false;
        _state.Status.Value = "";
        _state.Selected.Value = stageId;
        _state.DescriptionLines.Value = [];
        LoadStage(stageId, loadMusic: false, reloadIfLoaded: true);
    }

    private void Confirm()
    {
        if (!_state.ConfirmEnabled.Value || IsStageLoading)
            return;

        var selected = _state.Selected.Value;

        if (string.IsNullOrEmpty(selected))
        {
            _state.Status.Value = "Pick a stage first.";

            return;
        }

        if (selected != _loadedStage)
        {
            PrepareStage(selected, confirmAfter: true);

            return;
        }

        if (_freePlaySetup is not null)
        {
            _freePlaySetup.Open(selected, _state.PreviewName.Value);

            return;
        }

        StageSelected?.Invoke(this, selected);
    }

    private void BrowseGamemodes()
        => _gamemodePicker.Open(
            AssetKind.Gamemode,
            (id, _) => _freePlaySetup?.SelectGamemode(id),
            archive: true,
            refuse: GamemodeCatalog.SingleplayerRefusal
        );

    private void StartFreePlay()
    {
        if (_gamemodePicker.IsOpen)
            return;

        if (_freePlaySetup is not { Visible.Value: true } setup)
            return;

        var request = new FreePlayRequest(
            GamemodeCatalog.Info(setup.Gamemode.Value)?.Arena ?? setup.StageName.Value,
            setup.Gamemode.Value,
            setup.BuildConfig(),
            setup.BotCount.Value
        );
        setup.Close();
        FreePlayRequested?.Invoke(this, request);
    }

    private void CloseFreePlaySetup()
    {
        _gamemodePicker.Close();
        _freePlaySetup?.Close();
        FocusManager.ClearFocus();
    }

    private void RefreshStages(bool loadPreview)
    {
        if (_state.OnlineSource.Value)
            return;

        var query = _state.Search.Value.Trim();
        var stages = _allStages
            .Where(id => string.Equals(CollectionOf(id), _state.Collection.Value, StringComparison.OrdinalIgnoreCase))
            .Where(id => query.Length == 0
                         || StageLabel(id).Contains(query, StringComparison.OrdinalIgnoreCase)
                         || id.Contains(query, StringComparison.OrdinalIgnoreCase)
            )
            .Select(id => new StageOption(id, StageLabel(id)))
            .ToArray();

        _state.Stages.Value = stages;

        if (!loadPreview)
            return;

        if (stages.Length == 0)
        {
            _state.Selected.Value = "";
            _state.ConfirmEnabled.Value = false;

            return;
        }

        var selected = stages.Any(stage => stage.Id == _state.Selected.Value)
            ? _state.Selected.Value
            : stages[0].Id;
        _state.Selected.Value = selected;
        _state.ConfirmEnabled.Value = true;

        if (selected != _loadedStage || IsStageLoading)
            SelectStage(selected);
    }

    public override void GameTick()
    {
        base.GameTick();

        if (_state.DescriptionLines.Value.Count == 0)
            return;

        // A slow bob; the briefing is meant to hover over the course, not sit on it.
        _floatTick++;
        _state.DescriptionFloat.Value = MathF.Sin(_floatTick * 0.03f) * 3f;
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (imguiWantsKeyboard)
            return;

        if (_freePlaySetup is { Visible.Value: true })
        {
            if (key == Key.Escape && _gamemodePicker.IsOpen)
                _gamemodePicker.Close();
            else if (key == Key.Escape)
                CloseFreePlaySetup();
            else if (key == Key.Enter
                     && !FocusManager.IsEditingText
                     && (FocusManager.FocusedNode is null
                         || FocusManager.FocusedNode is Component { Name: FreePlaySetupView.StartButtonName }))
                StartFreePlay();

            return;
        }

        StageSelectView.HandlePreviewKey(_state, _actions, key);
    }

    public override void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (key is Key.Up or Key.Down or Key.Left or Key.Right)
            KeyPressed(key, imguiWantsKeyboard, keys);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _onlineGeneration++;
            _onlineCancellation?.Cancel();
            _onlineCancellation?.Dispose();
            _onlineCancellation = null;
        }
    }
}
