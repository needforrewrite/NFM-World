using System.Net.Http;
using System.Text.Json;
using NFMWorld.DriverInterface;
using NFMWorld.Gameplay;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

/// <summary>Picks a stage, car, AI or gamemode, installed or from the Archive.</summary>
internal sealed class ContentPicker
{
    private sealed record Choice(string Id, string Label, string Detail);

    private readonly Signal<AssetKind?> _kind = new(null);
    private readonly Signal<bool> _archive = new(false);
    private readonly Signal<string> _query = new("");
    private readonly Signal<IReadOnlyList<Choice>> _choices = new([]);
    private readonly Signal<string> _status = new("");
    private Action<string, string>? _picked;
    private Func<string, string?>? _refuse;
    private int _generation;
    private bool _busy;

    public bool IsOpen => _kind.Value is not null;

    /// <summary>True while the list offers this car, so its picture is worth rendering.</summary>
    public bool ShowsCar(string id) => _kind.Value == AssetKind.Car && _choices.Value.Any(choice => choice.Id == id);

    /// <param name="refuse">
    /// Why an id cannot be used, or null when it can. Refused installed content is not listed; archive content is
    /// only known once it is downloaded, so its reason is shown.
    /// </param>
    public void Open(
        AssetKind kind,
        Action<string, string> picked,
        bool archive = false,
        Func<string, string?>? refuse = null
    )
    {
        _picked = picked;
        _refuse = refuse;
        _query.Value = "";
        _busy = false;
        _kind.Value = kind;
        SelectSource(archive);
    }

    public void Close()
    {
        _generation++;
        _picked = null;
        _kind.Value = null;
    }

    public Node Build() => EditorControls.Modal(
        () => IsOpen,
        () => EditorControls.DialogPanel(
            () =>
            [
                EditorControls.DialogTitle("CHOOSE " + (_kind.Value?.ToString().ToUpperInvariant() ?? ""), ""),
                Sx.View(
                    style: () => Sx.Styles(flexShrink: 0),
                    children:
                    [
                        MenuTab.Create(
                            () => "INSTALLED",
                            () => !_archive.Value,
                            () => SelectSource(false),
                            name: () => "Picker installed"
                        ),
                        MenuTab.Create(
                            () => "ARCHIVE",
                            () => _archive.Value,
                            () => SelectSource(true),
                            name: () => "Picker archive"
                        )
                    ]
                ),
                Sx.TextInput(
                    style: () => Sx.Styles(
                        flexShrink: 0,
                        height: 30,
                        paddingTop: 6,
                        paddingBottom: 6,
                        paddingLeft: 10,
                        paddingRight: 10,
                        backgroundColor: Theme.Surface,
                        borderRadius: 4
                    ),
                    text: () => _query.Value,
                    onchange: text => _query.Value = text,
                    placeholder: () => _archive.Value ? "Search or paste an archive ID, then Enter" : "Filter",
                    onsubmit: _ =>
                    {
                        if (_archive.Value)
                            SelectSource(true);
                    },
                    textStyle: () => Sx.TextStyles(fontSize: 12)
                ),
                Sx.Text(
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                    style: () => Sx.WrappingText(fontSize: 11, foregroundColor: Theme.Warning),
                    text: () => _status.Value
                ),
                Sx.View(
                    name: () => "Picker list",
                    style: () => Sx.Styles(
                        height: 360,
                        flexShrink: 1,
                        minHeight: 0,
                        flexDirection: FlexDirection.Column,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexDirection: FlexDirection.Column,
                            gapRow: 3
                        ),
                        children: [Sx.For(() => Visible(), (choice, _) => Row(choice))]
                    )
                ),
                CampaignControls.Command("CANCEL", Close, "Picker cancel")
            ],
            style: () => Sx.Styles(width: 520)
        ),
        name: () => "Content picker",
        style: () => Sx.Styles(zIndex: 1100)
    );

    private Choice[] Visible()
    {
        var all = _choices.Value;
        var query = _archive.Value ? "" : _query.Value.Trim();

        return
        [
            .. all.Where(choice => choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                                   || choice.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            )
        ];
    }

    private Node Row(Choice choice) => CampaignControls.Pressable(
        () => _ = PickAsync(choice),
        hot => CampaignControls.Toggled(false, hot, 7).Over(
            Sx.Styles(
                width: 100.Percent(),
                minHeight: 42,
                flexShrink: 0,
                alignItems: Align.Center,
                gapColumn: 12,
                paddingTop: 4,
                paddingBottom: 4,
                paddingLeft: 10,
                paddingRight: 10
            )
        ),
        "Picker choice " + choice.Id,
        // Archive cars have no model until they are downloaded.
        _kind.Value == AssetKind.Car && !RadpackReader.IsArchiveId(choice.Id)
            ? Sx.View(
                style: () => Sx.Styles(width: 80, flexShrink: 0, flexDirection: FlexDirection.Column),
                children: GarageView.CarThumbnail(choice.Id)
            )
            : null,
        Sx.View(
            style: () => Sx.Styles(flexGrow: 1, width: 0, minWidth: 0, flexDirection: FlexDirection.Column, gapRow: 1),
            children:
            [
                CampaignControls.Paragraph(choice.Label, 13, Theme.TextPrimary),
                choice.Detail.Length > 0 ? CampaignControls.Paragraph(choice.Detail) : null
            ]
        )
    );

    private void SelectSource(bool archive)
    {
        if (_kind.Value is not { } kind)
            return;

        _archive.Value = archive;
        _status.Value = "";
        _choices.Value = [];
        _generation++;

        if (archive)
            _ = SearchAsync(kind);
        else
            _choices.Value = [.. Installed(kind).Where(choice => _refuse?.Invoke(choice.Id) is null)];
    }

    private static Choice[] Installed(AssetKind kind) => kind switch
    {
        AssetKind.Stage =>
        [
            .. MenuPreferences.GetStages(VFS)
            .Where(id => !RadpackReader.IsArchiveId(id))
            .Select(id => new Choice(id, MenuPreferences.GetStageName(VFS, $"data/stages/{id}.txt") is { } name ? name : id, id))
        ],
        AssetKind.Car =>
        [
            .. BackendGameSparker.cars.Values.SelectMany(cars => cars)
            .Where(BackendCar.IsDrivable)
            .Select(car => new Choice(car.FileName, car.Stats.Name, car.FileName))
        ],
        AssetKind.Ai => [.. AiCatalog.Installed("ais", "ai.dll").Select(id => new Choice(id, id, ""))],
        AssetKind.Gamemode =>
        [
            .. AiCatalog.Installed("gamemodes", "gamemode.dll")
            .Where(id => id != "nfmm/timetrial")
            .Select(id => new Choice(id, GamemodeCatalog.DisplayName(id), id))
        ],
        _ => []
    };

    private async Task SearchAsync(AssetKind kind)
    {
        var generation = _generation;
        _status.Value = "Searching...";

        try
        {
            using var client = new ArchiveContentClient(ArchiveEndpoint.Url);
            var kindName = AssetKinds.Name((byte)kind);
            IReadOnlyList<RemoteAsset> assets;

            // Unlisted uploads are in no search result; their ID is the only way to pick them.
            if (ContentHashes.TryResolve(_query.Value, out var hash))
                assets = await client.MetadataAsync(hash, CancellationToken.None) is { } asset && asset.Type == kindName
                    ? [asset]
                    : [];
            else
                assets = (await client.SearchAsync(_query.Value, kindName, 100, null, CancellationToken.None)).Items;

            await LoadingWork.NextFrame;

            if (generation != _generation)
                return;

            _choices.Value =
            [
                .. assets.Select(asset => new Choice(
                        RadpackReader.ArchivePrefix + asset.ContentHash,
                        asset.Name,
                        asset.AuthorByline ?? ""
                    )
                )
            ];
            _status.Value = assets.Count == 0 ? "Nothing matched." : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            await LoadingWork.NextFrame;

            if (generation == _generation)
                _status.Value = "Could not search the Archive: " + ex.Message;
        }
    }

    private async Task PickAsync(Choice choice)
    {
        if (_busy || _kind.Value is not { } kind || _picked is not { } picked)
            return;

        // Archive picks are downloaded first: names and AI settings come from the asset.
        if (RadpackReader.IsArchiveId(choice.Id))
        {
            _busy = true;
            _status.Value = "Downloading...";
            var generation = _generation;
            using var client = new ArchiveContentClient(ArchiveEndpoint.Url);
            var result = await ContentCache.PrepareAsync(client, choice.Id, kind, CancellationToken.None);
            await LoadingWork.NextFrame;

            if (generation != _generation)
                return;

            _busy = false;

            if (!result.Ok)
            {
                _status.Value = result.Error ?? "Could not download the asset.";

                return;
            }

            if (_refuse?.Invoke(choice.Id) is { } reason)
            {
                _status.Value = reason;

                return;
            }
        }

        Close();
        picked(choice.Id, choice.Label);
    }
}
