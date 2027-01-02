using System.Text.Json;
using System.Buffers;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Validator;

/// <summary>
/// Validates untrusted archive input in a process the server can kill.
///
/// <see cref="TimeTrialSimulator"/> is synchronous and cannot be cancelled mid-call, so running
/// it in the web process would let one crafted replay pin a request thread indefinitely. The
/// archive instead runs this and applies a wall clock of its own.
///
/// Usage: validator tt-info &lt;replay-file&gt;
///        validator tt-keys &lt;replay-file&gt;
///        validator gameplay-keys &lt;Stage|Car&gt; &lt;radpack-file&gt;...
///        validator tt-sim &lt;replay-file&gt; &lt;stageName&gt; &lt;car-name&gt; &lt;stage-radpack&gt; &lt;car-radpack&gt;
///        validator radpack &lt;radpack-file&gt; [asset-kind]
///        validator rad &lt;legacy-rad-file&gt; &lt;asset-kind&gt;
///        validator stock-catalog &lt;output-directory&gt;
///        validator navigation &lt;stage-radpack&gt; &lt;output-file&gt; &lt;content-hash&gt; &lt;models-hash&gt;
///
/// Every command prints one JSON object to stdout and exits non-zero on refusal.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length < 2)
            return Fail("usage: validator <tt-info|tt-stage-titles|tt-sim|radpack|rad|stock-catalog> <path> [stage] [car|kind]");

        try
        {
            if (args[0] == "tt-stage-titles")
                return TimeTrialStageTitles(args[1..]);

            // These read bytes and hash them; neither needs the game's content loaded.
            if (args[0] == "tt-keys")
                return TimeTrialKeys(args[1]);

            if (args[0] == "gameplay-keys" && args.Length > 2)
                return GameplayKeys(args[1], args[2..]);

            BackendGameSparker.Load();

            return args[0] switch
            {
                "tt-info" => TimeTrialInfo(args[1]),
                "tt-sim" => TimeTrialSimulation(
                    args[1],
                    args[2],
                    args[3],
                    args.Length > 4 ? args[4] : null,
                    args.Length > 5 ? args[5] : null
                ),
                "radpack" => Radpack(args[1], args.Length > 2 ? args[2] : null),
                "stage-code" => CompileStageCode(args[1], args[2], args[3], args[4]),
                "rad" => LegacyRad(args[1], args.Length > 2 ? args[2] : null),
                "stock-catalog" => ExportStockCatalog(args[1]),
                "navigation" => BakeNavigation(args[1], args[2], args[3], args[4]),
                _ => Fail($"unknown command {args[0]}")
            };
        }
        catch (Exception ex)
        {
            return Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static int BakeNavigation(string path, string output, string contentHash, string modelsHash)
    {
        var asset = RadpackReader.Read(
            File.ReadAllBytes(path),
            path,
            RadpackType.Track,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        );

        if (asset is not RadpackStage track)
            return Fail("not a stage");

        File.WriteAllBytes(
            output,
            NFMWorldLibrary.Navigation.StockNavigation.BakePublished(
                track.Stage,
                contentHash,
                modelsHash
            )
        );
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true }));

        return 0;
    }

    private static int ExportStockCatalog(string outputDirectory)
    {
        var entries = new List<StockListing>();

        foreach (var package in StockCatalog.Build(AppContext.BaseDirectory, includeTextStages: true)
            .Where(package => package.Kind switch
                     {
                         AssetKind.Car => MultiplayerContentPolicy.IsStockCar(package.Id),
                         AssetKind.Stage => MultiplayerContentPolicy.IsStockStage(package.Id),
                         _ => false
                     })
            .DistinctBy(package => (package.Kind, package.Id)))
        {
            try
            {
                var asset = RadpackReader.Read(
                    package.Bytes,
                    package.Id,
                    AssetKinds.ToRadpackType(package.Kind)!.Value,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                );
                var name = asset switch
                {
                    RadpackRad3d car when CarModelValidator.Validate(car.Rad) is null => car.Rad.Stats.Name,
                    RadpackStage track => track.Stage.Name,
                    _ => null
                };

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                File.WriteAllBytes(Path.Combine(outputDirectory, package.Hash), package.Bytes);
                entries.Add(new StockListing(package.Id, package.Kind, name, package.Hash));
            }
            catch (InvalidDataException ex)
            {
                Logging.Warning($"[Stock] Could not index '{package.Id}': {ex.Message}");
            }
        }

        var stageDirectory = Path.Combine(AppContext.BaseDirectory, "data", "stages");
        var shippedStageIds = Directory.Exists(stageDirectory)
            ? Directory.EnumerateFiles(stageDirectory, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetExtension(path) is ".txt" or ".radpack")
                .Select(path => Path.ChangeExtension(Path.GetRelativePath(stageDirectory, path), null).Replace('\\', '/'))
                .Where(MultiplayerContentPolicy.IsStockStage)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : null;
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, entries, shippedStageIds }));

        return 0;
    }

    private static RadpackAsset ReadTrialAsset(string path, string id, AssetKind kind)
    {
        if (path.StartsWith("stock:", StringComparison.Ordinal))
        {
            var stock = StockCatalog.Find(AppContext.BaseDirectory, kind, id);

            if (stock is null || stock.Hash != path["stock:".Length..])
                throw new InvalidDataException(
                    $"The server's shipped {kind.ToString().ToLowerInvariant()} '{id}' does not match this recording."
                );

            return RadpackSerializer.Deserialize(stock.Bytes);
        }

        return RadpackSerializer.Deserialize(File.ReadAllBytes(path));
    }

    private static int TimeTrialInfo(string path)
    {
        var replay = SavedTimeTrial.Load(File.ReadAllBytes(path));

        if (replay is null)
            return Fail("replay could not be read");

        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    ok = true,
                    tickCount = replay.DemoData.Ticks.Count,
                    checkpointCount = replay.Splits.SplitTimes.Count,
                    replayVersion = replay.Version ?? 0,
                    backendVersion = SavedTimeTrial.CURRENT_VERSION,
                    stageName = replay.StageName,
                    carName = replay.CarName
                }
            )
        );

        // A replay recorded by a different backend is refused before it is simulated: its ticks
        // mean different physics, so the result would not be comparable.
        return (replay.Version ?? 0) == SavedTimeTrial.CURRENT_VERSION ? 0 : 2;
    }

    private static int TimeTrialStageTitles(string[] paths)
    {
        var titles = new string?[paths.Length];

        for (var i = 0; i < paths.Length; i++)
        {
            try
            {
                if (new FileInfo(paths[i]).Length <= RadpackLimits.MaxTimeTrialBytes)
                    titles[i] = SavedTimeTrial.Load(File.ReadAllBytes(paths[i]))?.StageData?.Name;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException)
            {
                Console.Error.WriteLine(ex.Message);
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, titles }));

        return 0;
    }

    private static int TimeTrialSimulation(
        string path,
        string stageName,
        string carName,
        string? stageRadpackPath,
        string? carRadpackPath
    )
    {
        var replay = SavedTimeTrial.Load(File.ReadAllBytes(path));

        if (replay is null)
            return Fail("replay could not be read");

        // Refused before simulating, for the same reason tt-info refuses it: another backend's
        // ticks are different physics, so the result is not comparable with the leaderboard's.

        if ((replay.Version ?? 0) != SavedTimeTrial.CURRENT_VERSION)
            return Fail(
                $"The replay is version {replay.Version ?? 0}, this backend is version {SavedTimeTrial.CURRENT_VERSION}."
            );

        // The stage must come from server-owned content, never from the replay. A
        // replay carries its own StageData and the simulator prefers it, which made the tick
        // count circular: a replay of a stage whose finish is at the start reproduces itself.

        if (stageRadpackPath is null)
            return Fail("No stage asset was supplied to simulate against.");

        var stageAsset = ReadTrialAsset(stageRadpackPath, stageName, AssetKind.Stage);

        if (stageAsset is not RadpackStage track)
            return Fail("The stage asset is not a track.");

        if (carRadpackPath is null)
            return Fail("No car asset was supplied to simulate against.");

        var carAsset = ReadTrialAsset(carRadpackPath, carName, AssetKind.Car);

        if (carAsset is not RadpackRad3d car)
            return Fail("The car asset is not a model.");

        var expectedTicks = replay.DemoData.Ticks.Count;
        var elapsed = TimeTrialSimulator.Run(
            stageName,
            replay,
            carName,
            expectedTicks + 500,
            track.Stage,
            car.Rad
        );

        if (elapsed is null)
            return Fail("simulation did not finish within the tick limit");

        var ok = elapsed == expectedTicks;
        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    ok,
                    elapsedTicks = elapsed.Value,
                    expectedTicks,
                    replayVersion = replay.Version ?? 0
                }
            )
        );

        return ok ? 0 : 3;
    }

    private static int CompileStageCode(string packagePath, string sourcePath, string partsPath, string outputPath)
    {
        if (new FileInfo(packagePath).Length > RadpackLimits.MaxCompressedBytes)
            return Fail("The stored stage exceeds the package size limit.");
        if (RadpackSerializer.Deserialize(File.ReadAllBytes(packagePath)) is not RadpackStage original)
            return Fail("The stored file is not a stage package.");

        var source = File.ReadAllText(sourcePath).ReplaceLineEndings("\n");
        var code = StageCode.Reconstruct(original.Stage);

        if (source.TrimEnd() == code.Text.ReplaceLineEndings("\n").TrimEnd())
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, unchanged = true }));

            return 0;
        }

        var archiveParts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(partsPath)) ?? [];
        var shippedParts = BackendGameSparker.stage_parts.Concat(BackendGameSparker.vendor_stage_parts)
            .Where(part => part is not null)
            .DistinctBy(part => part.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(part => part.FileName, StringComparer.OrdinalIgnoreCase);
        var loadedParts = new Dictionary<string, Rad3d>(StringComparer.OrdinalIgnoreCase);
        StageLoader stage;

        try
        {
            stage = code.Apply(original.Stage, source, ResolvePart);
        }
        catch (StageLoadException ex)
        {
            return Fail($"Line {ex.LineNumber}: {ex.InnerException?.Message ?? ex.Message}");
        }

        if (!string.IsNullOrEmpty(stage.remasteredMusicPath))
            return Fail("Only the original soundtrack can be published to the Archive.");

        if (ValidateStagePhysics(stage.Physics) is { } physicsError)
            return Fail(physicsError);

        var buffer = new ArrayBufferWriter<byte>();
        stage.EmbeddedMusic = original.Stage.EmbeddedMusic;
        RadpackStage package = new RadpackStage() { Metadata = original.Metadata, Stage = stage };
        RadpackSerializer.Serialize(package, buffer);

        if (buffer.WrittenCount > RadpackLimits.MaxCompressedBytes)
            return Fail("The edited stage exceeds the package size limit.");
        using var output = File.Create(outputPath);
        output.Write(buffer.WrittenSpan);
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true }));

        return 0;

        Rad3d? ResolvePart(string name, int offset)
        {
            if (int.TryParse(name, out var id))
            {
                var index = (long)id - offset;

                return index >= 0 && index < BackendGameSparker.stage_parts.Count
                    ? BackendGameSparker.stage_parts[(int)index] : null;
            }

            if (shippedParts.TryGetValue(name, out var shipped))
                return shipped;
            if (loadedParts.TryGetValue(name, out var loaded))
                return loaded;
            if (!RadpackReader.IsArchiveId(name) || !archiveParts.TryGetValue(name.ToLowerInvariant(), out var path))
                return null;

            if (new FileInfo(path).Length > RadpackLimits.MaxCompressedBytes)
                throw new InvalidDataException("A referenced stage piece exceeds the package size limit.");

            var bytes = RadpackCipher.Plain(File.ReadAllBytes(path));
            var part = bytes.AsSpan().StartsWith("RAD"u8)
                ? (RadpackReader.Read(
                    bytes,
                    name,
                    RadpackType.TrackPiece,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                ) as RadpackRad3d)?.Rad
                : RadParser.ParseRad(System.Text.Encoding.UTF8.GetString(bytes), name);

            if (part is null)
                return null;

            part.FileName = name.ToLowerInvariant();
            loadedParts.Add(name, part);

            return part;
        }
    }

    private static int Radpack(string path, string? kindName)
    {
        var data = File.ReadAllBytes(path);

        if (data.Length > RadpackLimits.MaxCompressedBytes)
            return Fail("radpack exceeds the compressed size limit");

        var asset = RadpackSerializer.Deserialize(data, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);

        if (asset is RadpackStage track
            && (!string.IsNullOrEmpty(track.Stage.remasteredMusicPath)
                || track.Stage.EmbeddedMusic?.Keys.Any(path => path != track.Stage.musicPath)
                == true))
            return Fail("Only the original soundtrack can be published to the Archive.");

        // A car is downloaded into every player's race, so its values are checked here: an upload
        // is otherwise only proven to be a well-formed radpack.
        var assetType = AssetKinds.FromRadpackType(asset.Metadata.Type);
        var claimedKind = kindName is null
            ? assetType
            : AssetKinds.TryParseName(kindName, out var claimed) ? claimed : null;

        if (assetType is not { } knownType)
            return Fail("This radpack type cannot be published to the Archive.");
        if (claimedKind is not { } claimedType)
            return Fail("Unknown asset kind.");
        if (claimedType != knownType)
            return Fail($"The asset is a {AssetKinds.Name(knownType)}, not a {AssetKinds.Name(claimedType)}.");
        if (asset is RadpackStage stage && ValidateStagePhysics(stage.Stage.Physics) is { } physicsError)
            return Fail(physicsError);

        if (asset is RadpackRad3d model && ValidateModel(model.Rad, claimedType) is { } invalid)
            return Fail(invalid);

        CampaignReference[] references = [];

        if (asset is RadpackCampaign package)
        {
            var campaign = CampaignDefinition.Parse("campaign", package.Text);

            if (campaign.Bundled)
                return Fail("The campaign has no id.");

            if (CampaignValidator.Validate(campaign) is [var problem, ..])
                return Fail(problem);

            references = [.. CampaignValidator.References(campaign)];

            if (references.FirstOrDefault(r => !CampaignValidator.IsPublishableReference(r)) is { } local)
                return Fail($"{local.Kind} '{local.Id}' must be published to the Archive first.");
        }

        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    ok = true,
                    type = asset.Metadata.Type.ToString(),
                    kind = assetType is { } known ? AssetKinds.Name(known) : null,
                    name = asset.Metadata.Name,
                    references = references.Select(
                        r => new { kind = (byte)r.Kind, hash = r.Id[RadpackReader.ArchivePrefix.Length..].ToLowerInvariant() }
                    )
                }
            )
        );

        return 0;
    }

    /// <summary>
    /// Reads a legacy <c>.rad</c> text model without executing anything. A bare model file carries
    /// no kind of its own, so the uploader's claim is checked against the kinds a model can be.
    /// </summary>
    private static int LegacyRad(string path, string? kindName)
    {
        var data = File.ReadAllBytes(path);

        if (data.Length > RadpackLimits.MaxCompressedBytes)
            return Fail("legacy rad exceeds the size limit");

        if (!AssetKinds.TryParseName(kindName, out var kind) || !AssetKinds.IsLegacyRadKind(kind))
            return Fail("legacy .rad files may only be published as a Car, StagePiece or Wheel.");

        var rad = RadParser.ParseRad(System.Text.Encoding.UTF8.GetString(data), Path.GetFileNameWithoutExtension(path));

        // Same rules as a packed model: a legacy one is published into other players' races too.

        if (ValidateModel(rad, kind) is { } invalid)
            return Fail(invalid);

        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, type = "Rad3d", kind = AssetKinds.Name(kind) }));

        return 0;
    }

    private static string? ValidateStagePhysics(StagePhysics physics)
        => !float.IsFinite(physics.Gravity)
           || !float.IsFinite(physics.Grip)
           || !float.IsFinite(physics.Powerloss)
           || !float.IsFinite(physics.Damage)
           || !float.IsFinite(physics.Lava)
           || !float.IsFinite(physics.MaxHit)
           || !float.IsFinite(physics.Recoil)
           || !float.IsFinite(physics.Rage)
            ? "Stage physics values must be finite numbers."
            : null;

    private static string? ValidateModel(Rad3d rad, byte? kind)
        => kind switch
        {
            AssetKinds.Car => CarModelValidator.Validate(rad),
            AssetKinds.Wheel => WheelModelValidator.Validate(rad),
            AssetKinds.Skin => SkinModelValidator.Validate(rad),
            _ => null
        };

    private static int TimeTrialKeys(string path)
    {
        if (new FileInfo(path).Length > RadpackLimits.MaxTimeTrialBytes)
            return Fail("The replay exceeds the size limit.");

        var replay = SavedTimeTrial.Load(File.ReadAllBytes(path));

        if (replay is null)
            return Fail("replay could not be read");

        if (replay.StageData is not { } stage || replay.CarData is not { } car)
            return Fail("The replay does not carry its stage and car.");

        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    ok = true,
                    stageKey = GameplayIdentity.Stage(stage),
                    carKey = GameplayIdentity.Model(car),
                    stageName = stage.Name,
                    carName = car.Stats.Name,
                    replayVersion = replay.Version ?? 0,
                    runId = replay.RunId,
                    runSeed = replay.RunSeed,
                    ticks = replay.TickCount
                }
            )
        );

        return 0;
    }

    /// <summary>
    /// The gameplay key of each stored radpack of one kind. A file that cannot be read as that
    /// kind reports an error of its own instead of failing the batch.
    /// </summary>
    private static int GameplayKeys(string kindName, string[] paths)
    {
        if (!Enum.TryParse<AssetKind>(kindName, out var kind) || kind is not (AssetKind.Stage or AssetKind.Car))
            return Fail("The kind must be Stage or Car.");

        var type = AssetKinds.ToRadpackType(kind)!.Value;
        var results = new List<object>(paths.Length);

        foreach (var path in paths)
        {
            try
            {
                if (new FileInfo(path).Length > RadpackLimits.MaxCompressedBytes)
                    throw new InvalidDataException("The file exceeds the package size limit.");

                var asset = RadpackReader.Read(
                    File.ReadAllBytes(path),
                    path,
                    type,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                );
                var key = asset switch
                {
                    RadpackStage track => GameplayIdentity.Stage(track.Stage),
                    RadpackRad3d car => GameplayIdentity.Model(car.Rad),
                    _ => null
                };

                results.Add(new { path, key, error = key is null ? "Unsupported asset." : null });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException)
            {
                results.Add(new { path, key = (string?)null, error = ex.Message });
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, keys = results }));

        return 0;
    }

    private static int Fail(string message)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }));

        return 1;
    }
}
