using System.Globalization;
using System.Text;

namespace NFMWorldLibrary.StageGeneration;

public static partial class StageGenerator
{
    private const int UpriseLength = 4989, UpriseLow = 3309, UpriseHigh = 1680;
    private const int HalfpipeSpacing = 1960, HalfpipeOffset = 1810, HalfpipeEndSpace = 1400;
    private const int WallMargin = 5000, WallLength = 4800;
    private const int TakeoffLow = 3309, TakeoffOverlay = 740;

    private readonly record struct Rgb(int R, int G, int B);

    private readonly record struct Palette(
        string Name,
        Rgb Sky,
        Rgb Fog,
        Rgb Ground,
        Rgb Polys,
        int FadeFrom,
        int Density,
        bool LightsOn = false,
        bool Stars = false);

    private static readonly Palette[] PaletteData =
    [
        new("day", new(205, 230, 255), new(185, 214, 247), new(214, 202, 174), new(207, 198, 155), 8000, 3),
        new("dusk", new(255, 180, 140), new(230, 170, 160), new(180, 150, 130), new(170, 145, 125), 6500, 4, LightsOn: true),
        new("night", new(20, 28, 60), new(40, 50, 90), new(80, 85, 100), new(70, 75, 90), 5000, 5, LightsOn: true, Stars: true),
        new("desert", new(240, 220, 170), new(225, 200, 150), new(220, 190, 130), new(210, 180, 120), 7000, 2),
        new("ice", new(210, 240, 255), new(200, 225, 240), new(220, 235, 245), new(205, 225, 240), 6000, 4),
        new("forest", new(180, 220, 240), new(190, 220, 210), new(150, 180, 130), new(160, 175, 120), 7000, 3),
        new("sunset", new(250, 150, 120), new(240, 180, 150), new(190, 160, 150), new(180, 150, 140), 6000, 4, LightsOn: true),
        new("volcano", new(90, 70, 70), new(120, 90, 80), new(100, 90, 85), new(90, 80, 75), 5000, 5, LightsOn: true),
    ];

    public static IReadOnlyList<string> Palettes { get; } = Array.AsReadOnly<string>(
        ["auto", .. PaletteData.Select(p => p
            .Name
    )]
    );

    private static void AddPalette(StringBuilder output, StageGenerationOptions options)
    {
        var palette = PaletteData.First(p => p.Name == options.Palette);
        // Keep color choices independent of route planning and scenery placement.
        var rng = new Random(unchecked(options.Seed * 1_000_003 + 29));
        var warmth = rng.Next(-22, 23);
        var light = rng.Next(-12, 13);
        var air = light + rng.Next(-6, 7);
        var terrain = light + rng.Next(-8, 9);
        var airTint = new Rgb(air + warmth, air, air - warmth);
        var terrainTint = new Rgb(terrain + warmth / 2, terrain + rng.Next(-7, 8), terrain - warmth / 2);
        WriteColor("sky", palette.Sky, airTint);
        WriteColor("fog", palette.Fog, airTint);
        WriteColor("ground", palette.Ground, terrainTint);
        WriteColor("polys", palette.Polys, terrainTint);
        output.Append(CultureInfo.InvariantCulture, $"fadefrom({palette.FadeFrom})\ndensity({palette.Density})\n");
        if (palette.Stars)
            output.Append("stars()\n");
        if (palette.LightsOn)
            output.Append("lightson()\n");
        output.Append('\n');

        void WriteColor(string directive, Rgb color, Rgb tint)
        {
            var r = Math.Clamp(color.R + tint.R, 0, 255);
            var g = Math.Clamp(color.G + tint.G, 0, 255);
            var b = Math.Clamp(color.B + tint.B, 0, 255);
            output.Append(CultureInfo.InvariantCulture, $"{directive}({r},{g},{b})\n");
        }
    }

    private readonly record struct Piece(string Model, Point Center, int Yaw, string Tag = "");

    private readonly record struct Segment(Point A, Point B, int Owner)
    {
        public Box Bounds => Box.Between(A, B);
    }

    private readonly record struct Box(int Left, int Near, int Right, int Far)
    {
        public static Box Between(Point a, Point b)
            => new(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z), Math.Max(a.X, b.X), Math.Max(a.Z, b.Z));

        public Box Union(Box b) => new(
            Math.Min(Left, b.Left),
            Math.Min(Near, b.Near),
            Math.Max(Right, b.Right),
            Math.Max(Far, b.Far)
        );

        public Box Expand(int margin) => new(Left - margin, Near - margin, Right + margin, Far + margin);
        public bool Overlaps(Box b) => Left < b.Right && Right > b.Left && Near < b.Far && Far > b.Near;
        public bool Touches(Box b) => Left <= b.Right && Right >= b.Left && Near <= b.Far && Far >= b.Near;

        public long DistanceSquared(Point p)
        {
            var x = (long)p.X - Math.Clamp(p.X, Left, Right);
            var z = (long)p.Z - Math.Clamp(p.Z, Near, Far);

            return x * x + z * z;
        }

        public Box Place(Point at, int yaw) => Between(at + Rotate(new(Left, Near), yaw), at + Rotate(new(Right, Far), yaw));
    }

    private static string? Render(Random rng, StageGenerationOptions options, Run[] runs, Plan plan)
    {
        var ordered = plan.Ordered;
        var size = ordered.Length;
        var routeIndices = new int[size];
        for (var i = 0; i < size; i++)
            routeIndices[ordered[i].Id] = i;
        var features = plan.Features.ToDictionary(feature => feature.Start);
        var occupied = new bool[size];
        foreach (var feature in plan.Features)
            Array.Fill(occupied, true, feature.Start, feature.Length);

        var firstDir = ordered[0].Direction;
        int Heading(int direction) => (direction - firstDir + 4) & 3;
        var centers = new Point[size];
        var blends = new Point[size];
        var bends = new Point[runs.Length];
        var segments = new List<Segment>(size + 2);
        var featurePieces = new List<Piece> ?[size];
        var cursor = new Point();
        var slotId = 0;

        for (var run = 0; run < runs.Length; run++)
        {
            bends[run] = cursor;
            var direction = Heading(runs[run].Direction);
            var forward = Directions[direction];
            var yaw = Normalize(-90 * direction);
            cursor += forward * TurnReach;

            for (var end = slotId + runs[run].Length; slotId < end;)
            {
                var index = routeIndices[slotId];

                if (features.TryGetValue(index, out var feature) && feature.Kind == Feature.Raised)
                {
                    var length = 2 * UpriseLength + (feature.Length - 2) * RoadLength;
                    var exit = cursor + forward * length;
                    var pieces = new List<Piece> { new("uprise", cursor + forward * UpriseLow, yaw, "p") };
                    for (var j = 0; j < feature.Length - 2; j++)
                        pieces.Add(new("riseroad", cursor + forward * (UpriseLength + j * RoadLength + RoadLength / 2), yaw));
                    pieces.Add(new("uprise", exit - forward * (UpriseLength - UpriseHigh), Normalize(yaw + 180), "p"));
                    featurePieces[index] = pieces;
                    segments.Add(new(cursor, exit, index));
                    cursor = exit;
                    slotId += feature.Length;

                    continue;
                }

                var road = plan.Roads[slotId++];
                if (road.BlendBefore)
                    Blend();
                centers[index] = cursor + forward * (RoadLength / 2);
                var next = cursor + forward * RoadLength;
                segments.Add(new(cursor, next, index));
                cursor = next;
                if (road.BlendAfter)
                    Blend();

                void Blend()
                {
                    blends[index] = cursor + forward * (BlendLength / 2);
                    var blendEnd = cursor + forward * BlendLength;
                    segments.Add(new(cursor, blendEnd, index));
                    cursor = blendEnd;
                }
            }

            cursor += forward * TurnReach;
        }

        if (cursor != default)
            return null;

        var turnPieces = new Piece?[size];
        var obstacles = new List<Box>();

        for (var i = 0; i < size; i++)
        {
            var next = ordered[(i + 1) % size];

            if (next.Run == ordered[i].Run)
                continue;
            var back = Heading(ordered[i].Direction) ^ 2;
            var front = Heading(next.Direction);
            var mask = (1 << back) | (1 << front);
            var yaw =
                mask switch { 6 => 0, 3 => 90, 9 => -180, 12 => -90, _ => throw new InvalidOperationException("Invalid circuit bend.") };
            var surface = plan.Roads[ordered[i].Id];
            var model = (surface.BlendAfter ? Surface.Road : surface.Front) switch
            {
                Surface.Halfpipe => "nturn", Surface.Dirt => "offturn", _ => "turn",
            };
            var center = bends[next.Run];
            turnPieces[i] = new(model, center, yaw, "pt");
            obstacles.Add(new Box(-1200, -1750, 1750, 1200).Place(center, yaw));
        }

        var halfpipes = new List<Piece> ?[size];

        for (var i = 0; i < size;)
        {
            if (plan.Roads[ordered[i].Id].Model != "nroad")
            {
                i++;

                continue;
            }

            var end = i + 1;
            while (end < size && ordered[end].Run == ordered[i].Run && plan.Roads[ordered[end].Id].Model == "nroad")
                end++;
            var length = (end - i) * RoadLength;
            var count = Math.Max(2, (length - 2 * HalfpipeEndSpace) / HalfpipeSpacing + 1);
            var direction = Heading(ordered[i].Direction);
            var forward = Directions[direction];
            var lateral = Rotate(new(1, 0), -90 * direction);
            var mid = centers[i] + forward * ((length - RoadLength) / 2);
            var side = rng.Next(2) == 0 ? -1 : 1;
            var chain = new List<Piece>(count);
            var boxes = new List<Box>(count);

            for (var attempt = 0; attempt < 2; attempt++, side = -side)
            {
                chain.Clear();
                boxes.Clear();
                var yaw = Normalize(90 - 90 * direction + (side > 0 ? 180 : 0));

                for (var part = 0; part < count; part++)
                {
                    var center = mid
                                 + forward * ((2 * part - count + 1) * HalfpipeSpacing / 2)
                                 + lateral * (side * HalfpipeOffset);
                    var footprint = new Box(-1400, -1586, 1400, 1700).Place(center, yaw);

                    if (obstacles.Any(footprint.Overlaps)
                        || segments.Any(
                            s => (s.Owner < i || s.Owner >= end) && footprint.Touches(s.Bounds)
                        ))
                        break;
                    chain.Add(new("halfpipe", center, yaw, part == 0 || part == count - 1 ? "ph" : ""));
                    boxes.Add(footprint);
                }

                if (chain.Count == count)
                    break;
            }

            if (chain.Count != count)
                return null;
            halfpipes[i] = chain;
            obstacles.AddRange(boxes);
            i = end;
        }

        foreach (var feature in plan.Features)
        {
            if (feature.Kind == Feature.Raised)
                continue;
            var direction = Heading(ordered[feature.Start].Direction);
            var forward = Directions[direction];
            var yaw = Normalize(-90 * direction);
            var reverse = Normalize(yaw + 180);
            var start = centers[feature.Start] - forward * (RoadLength / 2);
            var end = start + forward * (RoadLength * feature.Length);

            switch (feature.Kind)
            {
                case Feature.Gap:
                    featurePieces[feature.Start] =
                    [
                        new("roadend", start, reverse, "p"),
                        new("takeoff", start + forward * TakeoffLow, yaw, "pr"),
                        new("takeoff", end - forward * TakeoffLow, reverse, "p"),
                        new("roadend", end, yaw, "p"),
                    ];

                    break;
                case Feature.Coaster:
                    var entry = start + forward * UpriseLow;
                    var roll = entry + forward * 5091;
                    featurePieces[feature.Start] =
                    [
                        new("uphill", entry, yaw, "p"),
                        new(feature.Model!, roll, yaw, "p"),
                        new(feature.Model!, roll + forward * RoadLength, yaw, "p"),
                        new(feature.Model!, roll + forward * (2 * RoadLength), yaw, "p"),
                        new("uphill", end - forward * UpriseLow, reverse, "p"),
                    ];

                    break;
                case Feature.Twister:
                    const int offset = 1562, width = 2595, along = 2818, angle = 31;
                    var side = rng.Next(2) == 0 ? -1 : 1;

                    bool Fits(int candidateSide)
                    {
                        var lateral = candidateSide * offset;
                        var box = new Box(lateral - width, 500, lateral + width, 2 * RoadLength - 500).Place(start, yaw);

                        if (obstacles.Any(box.Overlaps)
                            || segments.Any(s => s.Owner != feature.Start
                                                 && s.Owner != feature.Start + 1
                                                 && s.A != start
                                                 && s.B != start
                                                 && s.A != end
                                                 && s.B != end
                                                 && box.Touches(s.Bounds)
                            ))
                            return false;
                        obstacles.Add(box);

                        return true;
                    }

                    if (!Fits(side))
                    {
                        side = -side;

                        if (!Fits(side))
                            return null;
                    }

                    var axis = start + Rotate(new(side * offset, 0), yaw);
                    featurePieces[feature.Start] =
                    [
                        new(side < 0 ? "twister1" : "twister2", axis + forward * along, Normalize(yaw - side * angle), "p"),
                        new(
                            side < 0 ? "twister2" : "twister1",
                            axis + forward * (2 * RoadLength - along),
                            Normalize(yaw + side * angle),
                            "p"
                        ),
                    ];

                    break;
            }
        }

        var origin = centers[0];
        var output = new StringBuilder();
        output.Append(CultureInfo.InvariantCulture, $"name(Generated Circuit {options.Seed})\nnlaps({options.Laps})\n");
        AddPalette(output, options);

        for (var i = 0; i < size; i++)
        {
            if (featurePieces[i] is { } pieces)
                foreach (var piece in pieces)
                    AddPiece(output, origin, piece);

            if (!occupied[i])
            {
                var slot = ordered[i];
                var road = plan.Roads[slot.Id];
                var direction = Heading(slot.Direction);
                var yaw = Normalize(-90 * direction);
                var reverse = Normalize(yaw + 180);
                var center = centers[i];
                if (road.BlendBefore)
                    AddPiece(output, origin, new("rnblend", blends[i], reverse, "p"));
                var roadYaw = road.Model switch
                {
                    "roblend" when road.Back == Surface.Road => reverse,
                    "noblend" when road.Front != Surface.Halfpipe => reverse,
                    _ => yaw,
                };
                AddPiece(output, origin, new(plan.Bumps.Contains(i) ? "bumproad" : road.Model, center, roadYaw, "p"));
                if (plan.Ramps.TryGetValue(i, out var ramp))
                    AddPiece(output, origin, new(ramp, center, yaw, "pr"));
                if (plan.BigRamps.TryGetValue(i, out var bigRamp))
                    AddPiece(
                        output,
                        origin,
                        new(bigRamp, bigRamp == "takeoff" ? center + Directions[direction] * TakeoffOverlay : center, yaw, "pr")
                    );

                if (plan.Checkpoints.Contains(i))
                {
                    var point = center - origin;
                    output.Append(
                        CultureInfo.InvariantCulture,
                        $"chk(nfmm/{(road.Back == Surface.Dirt ? "offcheckpoint" : "checkpoint")},{point.X},{point.Z},{yaw})\n"
                    );
                }

                if (halfpipes[i] is { } chain)
                    foreach (var pipe in chain)
                        AddPiece(output, origin, pipe);
                if (road.BlendAfter)
                    AddPiece(output, origin, new("rnblend", blends[i], yaw, "p"));
            }

            if (turnPieces[i] is { } turn)
                AddPiece(output, origin, turn);
        }

        var bounds = Box.Between(origin, origin);
        foreach (var box in obstacles)
            bounds = bounds.Union(box);
        foreach (var segment in segments)
            bounds = bounds.Union(segment.Bounds);

        if (options.FixSections > 0)
        {
            var fixBounds = AddFixSections(output, origin, bounds, rng, options.FixSections);
            obstacles.Add(fixBounds);
            bounds = bounds.Union(fixBounds);
        }

        if (options.Walls)
            AddWalls(output, origin, bounds);
        AddScenery(output, origin, bounds, obstacles, segments, rng, options.Scenery);

        return output.ToString();
    }

    private static void AddPiece(StringBuilder output, Point origin, Piece piece)
    {
        var p = piece.Center - origin;
        output.Append(CultureInfo.InvariantCulture, $"set(nfmm/{piece.Model},{p.X},{p.Z},{piece.Yaw}){piece.Tag}\n");
    }

    private static Box AddFixSections(StringBuilder output, Point origin, Box bounds, Random rng, int count)
    {
        var (cursor, direction) = rng.Next(4) switch
        {
            0 => (new Point(bounds.Left, bounds.Far + 5000), 1),
            1 => (new Point(bounds.Right, bounds.Near - 5000), 3),
            2 => (new Point(bounds.Right + 5000, bounds.Near), 0),
            _ => (new Point(bounds.Left - 5000, bounds.Far), 2),
        };
        var forward = Directions[direction];
        var yaw = Normalize(-90 * direction);
        var reverse = Normalize(yaw + 180);
        var start = cursor;
        var end = cursor;

        for (var i = 0; i < count; i++)
        {
            var roads = rng.Next(3, 6);
            end = cursor + forward * (roads * RoadLength);
            for (var j = 0; j < roads; j++)
                AddPiece(output, origin, new("road", cursor + forward * (j * RoadLength + RoadLength / 2), yaw));
            AddPiece(output, origin, new("roadend", cursor, yaw, "po"));
            AddPiece(output, origin, new("roadend", end, reverse, "po"));
            AddHoop(cursor + forward * (RoadLength / 2), forward, yaw);
            if (roads >= 4)
                AddHoop(end - forward * (RoadLength / 2), forward * -1, reverse);
            cursor = end + forward * (2 * 1650 + 5000);
        }

        return Box.Between(start, end).Expand(3500);

        void AddHoop(Point ramp, Point facing, int angle)
        {
            AddPiece(output, origin, new("ramp30", ramp, angle, "pr"));
            var hoop = ramp + facing * 3800 - origin;
            output.Append(CultureInfo.InvariantCulture, $"fix(nfmm/fixpoint,{hoop.X},{hoop.Z},-1400,{angle})\n");
        }
    }

    private static void AddWalls(StringBuilder output, Point origin, Box bounds)
    {
        var walls = bounds.Expand(WallMargin);
        var x = walls.Left - origin.X;
        var z = walls.Near - origin.Z;
        var width = (walls.Right - walls.Left + WallLength - 1) / WallLength;
        var depth = (walls.Far - walls.Near + WallLength - 1) / WallLength;
        output.Append("wallmodel(nfmm/thewall)\n");
        output.Append(CultureInfo.InvariantCulture, $"maxr({depth},{walls.Right - origin.X},{z + WallLength / 2})\n");
        output.Append(CultureInfo.InvariantCulture, $"maxl({depth},{x},{z + WallLength / 2})\n");
        output.Append(CultureInfo.InvariantCulture, $"maxt({width},{walls.Far - origin.Z},{x + WallLength / 2})\n");
        output.Append(CultureInfo.InvariantCulture, $"maxb({width},{z},{x + WallLength / 2})\n");
    }

    private static void AddScenery(
        StringBuilder output,
        Point origin,
        Box bounds,
        List<Box> obstacles,
        List<Segment> segments,
        Random rng,
        int count
    )
    {
        if (count == 0)
            return;
        var area = bounds.Expand(WallMargin - 1800);
        var start = Box.Between(origin, origin);
        var trees = new List<Box>(count);

        for (var attempt = 0; trees.Count < count && attempt < count * 200; attempt++)
        {
            var p = new Point(rng.Next(area.Left, area.Right + 1), rng.Next(area.Near, area.Far + 1));
            var point = Box.Between(p, p);
            var footprint = point.Expand(600);

            if (start.DistanceSquared(p) < 4500L * 4500
                || obstacles.Any(footprint.Overlaps)
                || segments.Any(s => s.Bounds.DistanceSquared(p) < 2400L * 2400)
                || trees.Any(t => t.DistanceSquared(p) < 1400L * 1400))
                continue;
            trees.Add(point);
            AddPiece(output, origin, new($"tree{rng.Next(1, 9)}", p, Normalize(90 * rng.Next(4))));
        }
    }
}
