using System.Globalization;
using NFMWorldLibrary.Rad;

namespace NFMWorldLibrary;

public sealed record StageCode(string Text, IReadOnlyDictionary<string, Rad3d> Models)
{
    public static StageCode Reconstruct(StageLoader stage)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        writer.WriteLine($"name({stage.Name.Replace(',', '|')})");
        writer.WriteLine($"nlaps({stage.nlaps})");
        for (var i = 0; i < stage.Description.Count; i++)
            writer.WriteLine($"desc({i},{stage.Description[i]})");
        WriteStarts(writer, stage.Starts);
        if (stage.Pulse is { } pulse)
            writer.WriteLine($"pulsegrnd({Number(pulse.A)},{Number(pulse.B)},{Number(pulse.C)})");

        if (stage.FlameColors is { } flames)
        {
            WriteColor(writer, "flameColor1", flames.Outer);
            WriteColor(writer, "flameColor2", flames.Inner);
            writer.WriteLine($"flameSnapDiv({Number(flames.SnapDivX)},{Number(flames.SnapDivY)},{Number(flames.SnapDivZ)})");
        }

        writer.WriteLine();

        foreach (var instruction in stage.EnvironmentInstructions)
        {
            switch (instruction)
            {
                case SnapInstruction snap: WriteColor(writer, "snap", snap.Color); break;
                case SkyInstruction sky: WriteColor(writer, "sky", sky.Color); break;
                case FogInstruction fog: WriteColor(writer, "fog", fog.Color); break;
                case GroundInstruction ground: WriteColor(writer, "ground", ground.Color); break;
                case PolysInstruction polys: WriteColor(writer, "polys", polys.Color); break;
                case TextureInstruction texture: writer.WriteLine($"texture({string.Join(',', texture.Texture)})"); break;
                case CloudsInstruction clouds: writer.WriteLine($"clouds({string.Join(',', clouds.Clouds)})"); break;
            }
        }

        stage.WriteTerrain(writer);
        if (!stage.DrawPolys)
            writer.WriteLine("polys(false)");
        if (!stage.DrawClouds)
            writer.WriteLine("clouds(false)");
        if (stage.CloudCoverage is { } cloudsCoverage)
            writer.WriteLine($"cloudcoverage({Number(cloudsCoverage)})");
        if (!stage.DrawMountains)
            writer.WriteLine("mountains(false)");
        if (stage.MountainSeed is { } seed)
            writer.WriteLine($"mountains({seed})");
        if (stage.MountainCoverage is { } mountainsCoverage)
            writer.WriteLine($"mountaincoverage({Number(mountainsCoverage)})");
        if (stage.FadeFrom is { } fade)
            writer.WriteLine($"fadefrom({fade})");
        if (stage.FogDensity is { } density)
            writer.WriteLine($"density({density / 2})");
        if (stage.DrawStars)
            writer.WriteLine("stars()");
        WriteWeather(writer, stage.RainEnabled ? stage.RainColor ?? StageLoader.DefaultRainColor : null, stage.SnowColor);
        if (stage.SpeedColors)
            writer.WriteLine("speedcolors()");
        if (stage.LightsOn)
            writer.WriteLine("lightson()");
        if (stage.LightDirection is { } light)
            writer.WriteLine($"lightdir({Number(light.X)},{Number(light.Y)},{Number(light.Z)})");

        writer.WriteLine();
        if (stage.Aerial)
            writer.WriteLine("aerial()");
        WriteSoundtrack(writer, "soundtrack", stage.musicPath);
        WriteSoundtrack(writer, "soundtrackremaster", stage.remasteredMusicPath);
        if (stage.musicFreqMul != 1)
            writer.WriteLine($"soundtrackfreqmul({Number(stage.musicFreqMul)})");
        if (stage.musicTempoMul != 1)
            writer.WriteLine($"soundtracktempomul({Number(stage.musicTempoMul)})");
        if (stage.musicLoop is { } loop)
            writer.WriteLine($"soundtrackloop({Number(loop.Start)},{Number(loop.End)})");
        WritePhysics(writer, stage.Physics);
        WriteDeathZones(writer, stage.DeathZones);
        WriteCampSpots(writer, stage.CampSpots);
        foreach (var line in stage.unknownParameters ?? [])
            writer.WriteLine(line);

        writer.WriteLine();
        var models = new Dictionary<string, Rad3d>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<Rad3d, string>(ReferenceEqualityComparer.Instance);
        var placement = new StagePlacementWriter(writer, swapYAndRotation: false, reverseCheckpointY: false);
        placement.SetModelOffset(stage.indexOffset);
        var walls = stage.wallDefs ?? [];
        var border = stage.BorderModel ?? stage.pieces.FirstOrDefault(piece => piece.IsWall).Object;

        if (border != null)
        {
            var id = string.IsNullOrWhiteSpace(border.FileName) ? "nfmm/thewall" : border.FileName;
            models[id] = border;
            if (id != "nfmm/thewall")
                writer.WriteLine($"wallmodel({id})");
        }

        foreach (var piece in stage.pieces)
        {
            if (piece.IsWall && walls.Count != 0)
                continue;

            if (piece.Type == PiecePlacementType.Pile)
            {
                placement.Write(piece);

                continue;
            }

            var original = piece.Object.PaintSource ?? piece.Object;

            if (!names.TryGetValue(original, out var name))
            {
                name = original.FileName;
                if (string.IsNullOrWhiteSpace(name)
                    || name.StartsWith("packed-piece-", StringComparison.OrdinalIgnoreCase)
                    || name.AsSpan().IndexOfAny(',', '(', ')') >= 0
                    || name.Any(char.IsControl)
                    || int.TryParse(name, out _)
                    || models.TryGetValue(name, out var other) && other != original)
                    name = $"packed-piece-{models.Count + 1}";
                models[name] = original;
                names.Add(original, name);
            }

            placement.Write(piece with { TextSource = null }, name);
        }

        foreach (var wall in walls)
        {
            var directive = wall.Direction switch
            {
                WallDirection.Right => "maxr",
                WallDirection.Left => "maxl",
                WallDirection.Top => "maxt",
                WallDirection.Bottom => "maxb",
                _ => throw new InvalidDataException("Unknown stage wall direction.")
            };
            writer.WriteLine($"{directive}({wall.Count},{wall.Position},{wall.Offset})");
        }

        return new StageCode(writer.ToString(), models);
    }

    public StageLoader Apply(StageLoader original, string text, Func<string, int, Rad3d?> resolveModel)
    {
        var lines = text.Split('\n');
        var baseline = Text.Split('\n');
        var edited = StageLoader.FromLines(
            original.Path,
            lines,
            (name, offset) => Models.GetValueOrDefault(name) ?? resolveModel(name, offset)
        );

        // Stock and embedded models may have transforms whose exact fixed-point values are not in the text format.
        if (Directives(lines, IsLayoutDirective).SequenceEqual(Directives(baseline, IsLayoutDirective)))
        {
            edited.pieces = original.pieces;
            edited.walls = original.walls;
            edited.wallDefs = original.wallDefs ?? [];
            edited.WallCentres = original.WallCentres;
            (edited.maxr, edited.maxl, edited.maxt, edited.maxb) = (original.maxr, original.maxl, original.maxt, original.maxb);
        }

        (edited.Sx, edited.Sz, edited.Ncx, edited.Ncz) = (original.Sx, original.Sz, original.Ncx, original.Ncz);

        if (Directives(lines, IsMusicDirective).SequenceEqual(Directives(baseline, IsMusicDirective)))
        {
            edited.musicPath = original.musicPath;
            edited.remasteredMusicPath = original.remasteredMusicPath;
            edited.musicFreqMul = original.musicFreqMul;
            edited.musicTempoMul = original.musicTempoMul;
            edited.musicLoop = original.musicLoop;
        }

        return edited;
    }

    private static IEnumerable<string> Directives(IEnumerable<string> lines, Func<string, bool> matches)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("ds:", StringComparison.Ordinal))
                line = line[3..];
            if (line.StartsWith('?'))
                line = line[1..];
            var open = line.IndexOf('(');
            var name = open < 0 ? line : line[..open];

            if (matches(name) || matches("amodel2") && line.StartsWith("//- ", StringComparison.Ordinal))
                yield return line;
        }
    }

    private static bool IsLayoutDirective(string name)
        => name is "set" or "fset" or "chk" or "fchk" or "fix" or "model" or "pile" or "amodel" or "amodel2"
            or "wallmodel" or "maxr" or "maxl" or "maxt" or "maxb" or "modeloffset" or "swapRotY" or "reverseChkY";

    private static bool IsMusicDirective(string name)
        => name is "soundtrack" or "soundtrackremaster" or "soundtrackfreqmul" or "soundtracktempomul" or "soundtrackloop";

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void WriteColor(TextWriter writer, string directive, Color3 color)
        => writer.WriteLine($"{directive}({color.R},{color.G},{color.B})");

    public static void WriteWeather(TextWriter writer, Color3? rainColor, Color3? snowColor)
    {
        WriteWeatherColor(writer, "rain", rainColor, StageLoader.DefaultRainColor);
        WriteWeatherColor(writer, "snow", snowColor, StageLoader.DefaultSnowColor);
    }

    private static void WriteWeatherColor(TextWriter writer, string directive, Color3? color, Color3 defaultColor)
    {
        if (color is not { } enabledColor)
            return;
        if (enabledColor == defaultColor)
            writer.WriteLine($"{directive}()");
        else
            WriteColor(writer, directive, enabledColor);
    }

    public static void WriteStarts(TextWriter writer, IEnumerable<StageStart> starts)
    {
        foreach (var start in starts)
        {
            if (start.PlayerCount == 0 && start.Axis == StartAxis.Y && start.Values.Length == 1)
            {
                writer.WriteLine($"startheight({Number(250f - start.Values[0])})");

                continue;
            }

            var directive = start.Axis switch
            {
                StartAxis.X => "xstart", StartAxis.Z => "zstart", StartAxis.Y => "ystart",
                StartAxis.Yaw => "xzstart", StartAxis.Pitch => "xystart", _ => "zystart"
            };
            writer.WriteLine($"{directive}({start.PlayerCount},{string.Join(',', start.Values.Select(value => Number(value)))})");
        }
    }

    private static void WriteSoundtrack(TextWriter writer, string directive, string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash > 0 && slash < path.Length - 1)
            writer.WriteLine($"{directive}({path[..slash]},{path[(slash + 1)..]})");
    }

    public static void WriteDeathZones(TextWriter writer, IEnumerable<DeathZone> zones)
    {
        foreach (var zone in zones)
        {
            var color = zone.FireColor is { } fire
                ? $",{fire.R},{fire.G},{fire.B}"
                : "";
            writer.WriteLine(
                $"deathzone({zone.X},{zone.Y},{zone.Z},{zone.Radius},{zone.Height},{zone.Damage},{zone.IntervalTicks},{(zone.Fire ? 1 : 0)},{zone.FireParticles}{color})"
            );
        }
    }

    public static void WriteCampSpots(TextWriter writer, IEnumerable<CampSpot> spots)
    {
        foreach (var spot in spots)
            writer.WriteLine(
                $"{CampSpot.Directive}{spot.Id},{spot.Checkpoint},{spot.X},{spot.Z},{spot.AreaX},{spot.AreaZ},{spot.AreaRadius})"
            );
    }

    private static void WritePhysics(TextWriter writer, StagePhysics physics)
    {
        var defaults = new StagePhysics();
        if (physics.RechargedStats)
            writer.WriteLine("stats()");
        if (physics.Gravity != defaults.Gravity)
            writer.WriteLine($"gravity({Number(physics.Gravity)})");
        if (physics.Grip != defaults.Grip)
            writer.WriteLine($"grip({Number(physics.Grip)})");
        if (physics.Powerloss != defaults.Powerloss)
            writer.WriteLine($"powerloss({Number(physics.Powerloss)})");
        if (physics.Damage != defaults.Damage)
            writer.WriteLine($"dam({Number(physics.Damage)})");
        if (physics.Lava != defaults.Lava)
            writer.WriteLine($"lava({Number(physics.Lava)})");
        if (physics.MaxHit != defaults.MaxHit)
            writer.WriteLine($"maxhit({Number(physics.MaxHit / defaults.MaxHit)})");
        if (physics.Recoil != defaults.Recoil)
            writer.WriteLine($"recoil({Number(physics.Recoil)})");
        if (physics.Rage != defaults.Rage)
            writer.WriteLine($"rage({Number(physics.Rage)})");
        if (physics.NoArrow)
            writer.WriteLine("noarrow()");
    }
}
