using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using SignalsDotnet;
using static NFMWorld.UI.Components.CampaignControls;

namespace NFMWorld.Gameplay;

public sealed partial class CampaignEditorPhase
{
    private readonly Signal<bool> _showPublish = new(false);

    private void Publish()
    {
        if (!CheckValid())
            return;

        if (CampaignValidator.References(_draft).All(CampaignValidator.IsPublishableReference))
            OpenCampaignPublishing();
        else
            _showPublish.Value = true;
    }

    private void OpenCampaignPublishing()
        => _publishDialog.Open(
            AssetKind.Campaign,
            _draft.Name,
            publication => ArchivePublisher.PublishCampaignAsync(_draft, publication),
            name => ArchivePublisher.ExportLocalCampaign(_draft, name)
        );

    private Node PublishList() => EditorControls.Modal(
        () => _showPublish.Value,
        () => EditorControls.DialogPanel(
            () =>
            [
                EditorControls.DialogTitle("PUBLISH THESE FIRST", "A campaign downloads what it uses from the Archive."),
                Sx.View(
                    name: () => "Campaign unpublished",
                    style: () => Sx.Styles(
                        maxHeight: 340,
                        minHeight: 0,
                        flexDirection: FlexDirection.Column,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: (Func<object?>)(() =>
                    {
                        _ = _revision.Value;

                        return Column(
                            CampaignValidator.References(_draft)
                                .Where(reference => !CampaignValidator.IsPublishableReference(reference))
                                .Select(UnpublishedRow)
                        );
                    })
                ),
                Flow(
                    [
                        Command(
                            "CONTINUE",
                            () =>
                            {
                                if (!CampaignValidator.References(_draft).All(CampaignValidator.IsPublishableReference))
                                    return;

                                _showPublish.Value = false;
                                OpenCampaignPublishing();
                            },
                            primary: true
                        ),
                        Command("CLOSE", () => _showPublish.Value = false)
                    ]
                )
            ],
            style: () => Sx.Styles(width: 640)
        )
    );

    private Node UnpublishedRow(CampaignReference reference)
    {
        var plugin = reference.Kind is AssetKind.Ai or AssetKind.Gamemode;

        return Column(
            [
                Line(
                    reference.Kind.ToString(),
                    Value(Shorten(reference.Id)),
                    plugin
                        ?
                        [
                            Command("OPEN WEBSITE", () => GameSparker.AccountManager.OpenUploadPage()),
                            Command(
                                "REPLACE",
                                () => _picker.Open(reference.Kind, (id, _) => Substitute(reference, id), archive: true)
                            )
                        ]
                        : [Command("PUBLISH", () => PublishReference(reference))]
                ),
                plugin ? Paragraph("Upload it on the website, then pick it from the Archive with REPLACE.") : null
            ]
        );
    }

    private void PublishReference(CampaignReference reference)
    {
        if (reference.Kind == AssetKind.Car)
        {
            if (ReadUserCar(reference.Id) is not { } car)
            {
                _status.Value = $"Could not read {reference.Id}.";

                return;
            }

            _publishDialog.Open(
                AssetKind.Car,
                car.Stats.Name,
                async publication => Adopt(reference, await ArchivePublisher.PublishModelAsync(car, AssetKind.Car, publication))
            );

            return;
        }

        StageLoader stage;

        try
        {
            stage = new StageLoader(reference.Id);
        }
        catch (Exception ex)
        {
            _status.Value = $"Could not load {reference.Id}: {ex.Message}";

            return;
        }

        _publishDialog.Open(
            AssetKind.Stage,
            stage.Name,
            async publication => Adopt(reference, await ArchivePublisher.PublishStageAsync(stage, publication))
        );
    }

    /// <summary>A fresh copy: publishing renames the model, which the garage's instance must not be.</summary>
    private static Rad3d? ReadUserCar(string id)
    {
        if (!id.StartsWith("user/", StringComparison.Ordinal))
            return null;

        var path = $"data/models/user/cars/{id["user/".Length..]}";

        try
        {
            if (VFS.FileExists(path + ".radpack"))
                return (RadpackReader.Read(path + ".radpack", RadpackType.Car) as RadpackRad3d)?.Rad;

            return VFS.FileExists(path + ".rad") ? RadParser.ParseRad(VFS.ReadAllText(path + ".rad"), id) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            Logging.Warning($"Could not read {path}: {ex.Message}");

            return null;
        }
    }

    private AssetUploadResult Adopt(CampaignReference reference, AssetUploadResult result)
    {
        if (result.ContentHash is { } hash)
            _ = AdoptAsync(reference, RadpackReader.ArchivePrefix + hash.ToLowerInvariant());

        return result;
    }

    private async Task AdoptAsync(CampaignReference reference, string id)
    {
        await LoadingWork.NextFrame;

        if (_disposed)
            return;

        Substitute(reference, id);
        await PrepareReferencesAsync(_draft);
    }

    /// <summary>Replaces one local car, stage, AI or gamemode everywhere the draft names it.</summary>
    private void Substitute(CampaignReference reference, string id)
    {
        var (kind, old) = reference;
        string Car(string value) => kind == AssetKind.Car && value == old ? id : value;
        string Stage(string value) => kind == AssetKind.Stage && value == old ? id : value;
        string Ai(string value) => kind == AssetKind.Ai && value == old ? id : value;

        Change(
            _draft with
            {
                Roster = [.. _draft.Roster.Select(Car)],
                AiExcluded = [.. _draft.AiExcluded.Select(Car)],
                StartingCars = [.. _draft.StartingCars.Select(Car)],
                StartingStages = [.. _draft.StartingStages.Select(Stage)],
                Stages =
                [
                    .. _draft.Stages.Select(stage => stage with
                        {
                            Stage = Stage(stage.Stage),
                            Gamemode = kind == AssetKind.Gamemode && stage.Gamemode == old ? id : stage.Gamemode,
                            UnlocksStages = [.. stage.UnlocksStages.Select(Stage)],
                            UnlocksCars = [.. stage.UnlocksCars.Select(Car)],
                            Ai = stage.Ai with
                            {
                                Boss = stage.Ai.Boss is { } boss ? Car(boss) : null,
                                Guaranteed = [.. stage.Ai.Guaranteed.Select(Car)],
                                Weakest = Car(stage.Ai.Weakest),
                                Strongest = Car(stage.Ai.Strongest)
                            },
                            Drivers = stage.Drivers with
                            {
                                Id = Ai(stage.Drivers.Id),
                                CarIds = stage.Drivers.CarIds.ToDictionary(p => Car(p.Key), p => Ai(p.Value)),
                                CarParameters = stage.Drivers.CarParameters.ToDictionary(p => Car(p.Key), p => p.Value)
                            }
                        }
                    )
                ]
            }
        );
    }
}
