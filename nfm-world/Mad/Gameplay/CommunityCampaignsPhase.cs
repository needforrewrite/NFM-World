using System.Net.Http;
using System.Text.Json;
using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

/// <summary>SINGLEPLAYER → COMMUNITY: play local, saved and published campaigns.</summary>
public sealed class CommunityCampaignsPhase : BasePhase
{
    private const int PageSize = 30;

    private readonly CommunityState _state = new();
    private readonly ArchiveContentClient _content = new(ArchiveEndpoint.Url);
    private int _generation;
    private int? _cursor;
    private bool _disposed;

    public CommunityCampaignsPhase() => SelectTab(CommunityTab.Local);

    public override DiscordPresence? Presence
        => DiscordPresenceBuilder.Simple("community-campaigns", "Community Campaigns", "Browsing campaigns");

    public override Node BuildUi() => CommunityCampaignsView.Build(
        _state,
        new CommunityCampaignsView.Actions(
            Back: GameSparker.ReturnToMainMenu,
            SelectTab: SelectTab,
            Search: () => _ = LoadOnlineAsync(more: false),
            LoadMore: () => _ = LoadOnlineAsync(more: true),
            Play: row => _ = PlayAsync(row)
        )
    );

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (imguiWantsKeyboard || GameSparker.MessageWindow.IsOpen)
            return;

        if (key == Key.Escape)
        {
            GameSparker.ReturnToMainMenu();

            return;
        }

        if (FocusManager.FocusedNode is TextInput)
            return;

        var rows = _state.Rows.Value;

        if (key is Key.Up or Key.Down && rows.Count > 0)
            _state.Cursor.Value = Math.Clamp(_state.Cursor.Value + (key == Key.Up ? -1 : 1), 0, rows.Count - 1);
        else if (key == Key.Enter && _state.Cursor.Value < rows.Count)
            _ = PlayAsync(rows[_state.Cursor.Value]);
    }

    public override void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (key is Key.Up or Key.Down)
            KeyPressed(key, imguiWantsKeyboard, keys);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
            return;

        _disposed = true;
        _content.Dispose();
    }

    private void SelectTab(CommunityTab tab)
    {
        _generation++;
        _state.Tab.Value = tab;
        _state.Rows.Value = [];
        _state.Cursor.Value = 0;
        _state.Status.Value = "";
        _state.Busy.Value = false;
        _state.HasMore.Value = false;

        switch (tab)
        {
            case CommunityTab.Local:
                _state.Rows.Value = [.. CampaignDefinition.LocalFiles().Select(LocalRow)];

                break;
            case CommunityTab.Saved:
                _ = LoadSavedAsync();

                break;
            case CommunityTab.Online:
                _ = LoadOnlineAsync(more: false);

                break;
        }
    }

    private static CommunityCampaignRow LocalRow(string file)
    {
        try
        {
            var campaign = CampaignDefinition.LoadLocal(file);

            return new CommunityCampaignRow(
                file,
                campaign.Name.Length > 0 ? campaign.Name : file,
                $"{campaign.Stages.Count} stage(s)  ·  {file}.txt"
            );
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new CommunityCampaignRow(file, file, ex.Message);
        }
    }

    private static CommunityCampaignRow ArchiveRow(RemoteAsset asset)
        => new(
            RadpackReader.ArchivePrefix + asset.ContentHash,
            asset.Name,
            asset.AuthorByline is { } author ? $"By {author}" : "Archive"
        );

    private async Task LoadSavedAsync()
    {
        var account = GameSparker.AccountManager;

        if (!account.LoggedIn)
        {
            _state.Status.Value = "Sign in to see saved campaigns.";

            return;
        }

        var generation = _generation;
        _state.Busy.Value = true;

        try
        {
            var saved = await account.ListSavedAssetsAsync(AssetKind.Campaign, CancellationToken.None);
            await LoadingWork.NextFrame;

            if (_disposed || generation != _generation)
                return;

            _state.Rows.Value = [.. saved.Select(entry => ArchiveRow(entry.Asset))];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            await LoadingWork.NextFrame;

            if (!_disposed && generation == _generation)
                _state.Status.Value = "Could not load your saved campaigns: " + ex.Message;
        }

        if (!_disposed && generation == _generation)
            _state.Busy.Value = false;
    }

    private async Task LoadOnlineAsync(bool more)
    {
        if (_disposed || (more && _state.Busy.Value))
            return;

        var generation = ++_generation;
        _state.Busy.Value = true;
        _state.Status.Value = "";

        if (!more)
        {
            _state.Rows.Value = [];
            _state.Cursor.Value = 0;
            _cursor = null;
        }

        try
        {
            var page = await _content.SearchAsync(_state.Query.Value, "Campaign", PageSize, _cursor, CancellationToken.None);
            await LoadingWork.NextFrame;

            if (_disposed || generation != _generation)
                return;

            _cursor = page.NextCursor;
            _state.HasMore.Value = page.NextCursor is not null;
            _state.Rows.Value = [.. _state.Rows.Value, .. page.Items.Select(ArchiveRow)];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            await LoadingWork.NextFrame;

            if (!_disposed && generation == _generation)
                _state.Status.Value = "Could not search the Archive: " + ex.Message;
        }

        if (!_disposed && generation == _generation)
            _state.Busy.Value = false;
    }

    private async Task PlayAsync(CommunityCampaignRow row)
    {
        if (_state.Busy.Value)
            return;

        _state.Busy.Value = true;
        _state.Status.Value = "";

        try
        {
            CampaignDefinition? campaign;
            string? error;

            if (RadpackReader.IsArchiveId(row.Id))
            {
                using var loading = LoadingWork.Begin("Loading campaign...");
                var prepared = await ContentCache.PrepareAsync(_content, row.Id, AssetKind.Campaign, CancellationToken.None);
                await LoadingWork.NextFrame;

                if (_disposed)
                    return;

                error = prepared.Error;
                campaign = prepared.Ok ? RadpackReader.TryReadCampaign(row.Id, out error) : null;
            }
            else
            {
                campaign = CampaignDefinition.LoadLocal(row.Id);
                error = CampaignValidator.Validate(campaign).FirstOrDefault();
            }

            if (campaign is null || error is not null)
                _state.Status.Value = error ?? "The campaign could not be read.";
            else
                GameSparker.PushPhase(new CampaignPhase(campaign, CampaignProgress.Load()));
        }
        catch (Exception ex)
        {
            Logging.Error($"Could not open the campaign: {ex}");
            _state.Status.Value = "Could not open the campaign: " + ex.Message;
        }
        finally
        {
            _state.Busy.Value = false;
        }
    }
}
