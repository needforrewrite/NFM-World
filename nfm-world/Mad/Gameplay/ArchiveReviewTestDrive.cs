#if !NFMW_PREVIEW
using System.Text;
using NFMWorld.Accounts;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

internal static class ArchiveReviewTestDrive
{
    internal static async Task OpenAsync(AssetForReview asset, Action returnToQueue, CancellationToken ct)
    {
        using var loading = LoadingWork.Begin("Preparing the test drive…");
        var bytes = RadpackCipher.Plain(await GameSparker.AccountManager.DownloadAssetReviewAsync(asset, ct));
        var reference = $"review/{asset.ContentHash}";
        var content = await Task.Run<(StageLoader? Stage, Rad3d? Car)
                      >(() =>
                      {
                          if (!ContentHashes.TryResolve(asset.ContentHash, out var hash) || ContentHashes.OfAsset(bytes) != hash)
                              throw new InvalidDataException("The downloaded asset does not match the selected submission.");

                          if (asset.Type == "Stage")
                              return (((RadpackStage)Read(bytes, asset.Name, RadpackType.Track)).Stage, null);

                          if (asset.Type != "Car")
                              throw new InvalidDataException("Test drives are available for stages and cars.");

                          var parsedCar = bytes.AsSpan().StartsWith("RAD"u8)
                ? ((RadpackRad3d)Read(bytes, asset.Name, RadpackType.Car)).Rad
                : RadParser.ParseRad(Encoding.UTF8.GetString(bytes), reference);

                          if (CarModelValidator.Validate(parsedCar) is { } error)
                              throw new InvalidDataException(error);

                          return (null, parsedCar);
                      }, ct);
        await LoadingWork.NextFrame;
        ct.ThrowIfCancellationRequested();

        void Back()
        {
            GameSparker.PopPhase();
            returnToQueue();
        }

        if (content.Stage is { } stage)
        {
            var picker = new GaragePhase(MenuHistory.Car, reference, quickSelect: true, stageData: stage);
            picker.CarSelectionCancelled += (_, _) => Back();
            picker.CarSelected += (_, _) => StartRace(picker, MenuHistory.LastPlayed.Car, null, Back);
            GameSparker.PushPhase(picker);
        }
        else if (content.Car is { } car)
        {
            var picker = new StageSelectPhase(back: Back);
            picker.StageSelected += (_, _) => StartRace(picker, reference, car, Back);
            GameSparker.PushPhase(picker);
        }
    }

    private static RadpackAsset Read(byte[] bytes, string name, RadpackType type)
        => RadpackReader.Read(bytes, name, type, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);

    private static void StartRace(BaseStageRenderingPhase picker, string carName, Rad3d? reviewCar, Action back)
    {
        if (picker.StageName is not { } stageName || picker.CurrentStage is null)
            return;

        BaseGamemodeFactory? factory = null;
        LocalRaceHost? host = null;
        string? carKey = null;
        ReviewRacePhase race;

        try
        {
            factory = GamemodeFactory.Create("nfmm/pvp", new Dictionary<string, object> { ["constraint"] = "both" });

            if (reviewCar is not null)
            {
                var key = $"{carName}/{Guid.NewGuid():N}";
                reviewCar.FileName = key;
                BackendGameSparker.dynamic_models.Add(key, (BackendGameSparker.dynamic_models.Count, reviewCar));
                carKey = key;
            }

            var players = FreePlayRoster.Create(carKey ?? carName);
            host = LocalRaceHost.CreateDeferred(stageName, factory, new ClientGamemodeParameters { Players = players });
            race = new ReviewRacePhase(stageName, factory, players, host, picker, carKey) { RememberStage = false };
        }
        catch (Exception ex)
        {
            host?.Dispose();
            factory?.End();
            if (carKey is not null)
                BackendGameSparker.dynamic_models.Remove(carKey);
            Logging.Error($"Could not start the Archive test drive: {ex.Message}");
            GameSparker.MessageWindow.ShowMessage("Test drive unavailable", ex.Message);

            return;
        }

        race.Exited += (_, _) => back();
        GameSparker.SetPhase(race);
    }

    private sealed class ReviewRacePhase(
        string stageName,
        BaseGamemodeFactory factory,
        IReadOnlyList<ClientSidePlayerInfo> players,
        LocalRaceHost host,
        BaseStageRenderingPhase picker,
        string? carKey)
        : RacePhase(stageName, factory, players, host, stageSource: picker)
    {
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing)
                {
                    if (carKey is not null)
                        BackendGameSparker.dynamic_models.Remove(carKey);
                    factory.End();
                }
            }
        }
    }
}
#endif
