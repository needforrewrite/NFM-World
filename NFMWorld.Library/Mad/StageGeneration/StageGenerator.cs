using System.Runtime.InteropServices;

namespace NFMWorldLibrary.StageGeneration;

public enum StageGenerationSize
{
    Small,
    Medium,
    Large
}

public sealed record StageGenerationOptions(
    int Seed,
    StageGenerationSize Size = StageGenerationSize.Medium,
    string Palette = "auto",
    int Laps = 3,
    int Checkpoints = 4,
    int? Ramps = null,
    int BigRamps = 2,
    int RoadGaps = 1,
    int RaisedPairs = 1,
    int TwisterPairs = 1,
    int Rollercoasters = 1,
    int FixSections = 1,
    bool Walls = true,
    int Scenery = 10
);

public static partial class StageGenerator
{
    private const int RoadLength = 5600, TurnReach = 1750, BlendLength = 1120;
    private static readonly Point[] Directions = [new(0, 1), new(1, 0), new(0, -1), new(-1, 0)];
    private static readonly Point[] Diagonals = [new(1, 1), new(1, -1), new(-1, 1), new(-1, -1)];
    private static readonly string[] SmallRamps = ["sramp22", "ramp30", "cramp35"];
    private static readonly string[] VariedRamps = [.. SmallRamps, "speedramp", "launchpad"];

    private enum Surface
    {
        Road,
        Dirt,
        Halfpipe
    }

    private enum Feature
    {
        Gap,
        Coaster,
        Raised,
        Twister
    }

    private readonly record struct Run(int Direction, int Length);

    private readonly record struct Slot(int Id, int Run, int Direction);

    private readonly record struct Road(
        string Model,
        Surface Back,
        Surface Front,
        bool BlendBefore = false,
        bool BlendAfter = false);

    private readonly record struct SpanFeature(Feature Kind, int Start, int Length, string? Model = null);

    private sealed record Plan(
        Slot[] Ordered,
        Road[] Roads,
        SpanFeature[] Features,
        Dictionary<int, string> Ramps,
        Dictionary<int, string> BigRamps,
        HashSet<int> Bumps,
        HashSet<int> Checkpoints);

    private readonly record struct Point(int X, int Z)
    {
        public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Z + b.Z);
        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Z - b.Z);
        public static Point operator *(Point a, int scale) => new(a.X * scale, a.Z * scale);
    }

    private static int Normalize(int angle) => ((angle + 180) % 360 + 360) % 360 - 180;

    private static Point Rotate(Point p, int angle) => Normalize(angle) switch
    {
        0 => p,
        90 => new(-p.Z, p.X),
        -90 => new(p.Z, -p.X),
        -180 => new(-p.X, -p.Z),
        _ => throw new ArgumentOutOfRangeException(nameof(angle)),
    };

    public static string Generate(StageGenerationOptions options, CancellationToken cancellationToken = default)
    {
        var (low, high, minSlots, dirtMin, halfpipeMax) = options.Size switch
        {
            StageGenerationSize.Small => (15, 17, 30, 4, 3),
            StageGenerationSize.Medium => (18, 22, 36, 5, 3),
            StageGenerationSize.Large => (34, 44, 70, 8, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(options.Size)),
        };

        if (!Palettes.Contains(options.Palette))
            throw new ArgumentException("Choose a known stage palette.", nameof(options.Palette));
        Check(options.Laps, 1, 99, nameof(options.Laps));
        Check(options.Checkpoints, 0, 20, nameof(options.Checkpoints));
        if (options.Ramps is { } ramps)
            Check(ramps, 0, 24, nameof(options.Ramps));
        Check(options.Scenery, 0, 100, nameof(options.Scenery));
        Check(options.BigRamps, 0, 8, nameof(options.BigRamps));
        Check(options.RoadGaps, 0, 8, nameof(options.RoadGaps));
        Check(options.RaisedPairs, 0, 8, nameof(options.RaisedPairs));
        Check(options.TwisterPairs, 0, 8, nameof(options.TwisterPairs));
        Check(options.Rollercoasters, 0, 8, nameof(options.Rollercoasters));
        Check(options.FixSections, 0, 8, nameof(options.FixSections));

        var large = options.Size == StageGenerationSize.Large;
        var minimumRamps = options.Ramps is { } target ? Math.Min(target, 3) : large ? 6 : 2;
        var roadNeeded = 4
                         + 6 * options.RaisedPairs
                         + 2 * options.TwisterPairs
                         + 2 * Math.Min(minimumRamps, 3)
                         + 2 * options.BigRamps
                         + 4 * options.RoadGaps
                         + 7 * options.Rollercoasters;
        minSlots = Math.Max(
            minSlots,
            Math.Max(
                roadNeeded + 2 * dirtMin + 4,
                options.Checkpoints + (options.Ramps ?? minimumRamps) + 6
            )
        );
        low = Math.Max(low, (minSlots - 1) / 2);
        high = Math.Max(high, low + 2);
        var rng = new Random(options.Seed);
        if (options.Palette == "auto")
            options = options with { Palette = Palettes[new Random(unchecked(options.Seed * 397 + 17)).Next(1, Palettes.Count)] };

        for (var attempt = 0; attempt < 1200; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var runs = TraceBoundary(GrowPath(rng, rng.Next(low, high + 1)));

            if (runs is null || runs.Sum(run => run.Length) < minSlots || !HasRoom(runs, options))
                continue;

            var slots = BuildSlots(runs);
            var desiredRamps = options.Ramps ?? (large ? (slots.Length + 9) / 10 : 2);
            var ordered = new Slot[slots.Length];
            var roads = new Road[slots.Length];

            for (var layout = 0; layout < 192; layout++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var start = rng.Next(slots.Length);
                slots.AsSpan(start).CopyTo(ordered);
                slots.AsSpan(0, start).CopyTo(ordered.AsSpan(slots.Length - start));
                var zones = AllocateZones(rng, slots.Length, dirtMin, halfpipeMax, roadNeeded);
                var halfpipeExit = zones[0] + zones[1] + zones[2] - 1;
                var halfpipeEntry = halfpipeExit + 1 + zones[3];

                if ((ordered[halfpipeExit].Direction ^ 2) != ordered[halfpipeEntry].Direction)
                    continue;
                SetSurfaces(ordered, zones, roads);
                var plan = PlanFeatures(rng, ordered, roads, options, desiredRamps, minimumRamps);

                if (plan is not null && Render(rng, options, runs, plan) is { } text)
                    return text;
            }
        }

        throw new InvalidOperationException("Could not fit the requested features. Try a different seed or fewer features.");
    }

    private static void Check(int number, int min, int max, string field)
    {
        if (number < min || number > max)
            throw new ArgumentOutOfRangeException(field, $"Enter a value from {min} to {max}.");
    }

    private static HashSet<Point> GrowPath(Random rng, int count)
    {
        var current = new Point();
        var cells = new HashSet<Point> { current };
        Point? previous = null;
        var direction = rng.Next(4);

        bool TryStep(int heading)
        {
            var next = current + Directions[heading];

            if (cells.Contains(next))
                return false;

            foreach (var delta in Directions)
            {
                var adjacent = next + delta;

                if (adjacent != current && cells.Contains(adjacent))
                    return false;
            }

            foreach (var delta in Diagonals)
            {
                var adjacent = next + delta;

                if (adjacent != previous && cells.Contains(adjacent))
                    return false;
            }

            cells.Add(next);
            previous = current;
            current = next;

            return true;
        }

        while (cells.Count < count)
        {
            if (previous is not null && rng.NextDouble() < 0.85)
                direction = (direction + (rng.Next(2) == 0 ? 1 : 3)) & 3;
            var length = Math.Min(rng.Next(2, 7), count - cells.Count);

            if (TryStep(direction))
            {
                for (var i = 1; i < length && TryStep(direction); i++)
                {
                }

                continue;
            }

            var fallback = 0;
            while (fallback < 4 && !TryStep(fallback))
                fallback++;

            if (fallback == 4)
                break;
            direction = fallback;
        }

        return cells;
    }

    private static Run[]? TraceBoundary(HashSet<Point> cells)
    {
        var edges = new Dictionary<Point, int>();

        foreach (var cell in cells)
        {
            var (x, z) = cell;

            if (!AddEdge(new(x, z - 1), cell, 1)
                || !AddEdge(new(x + 1, z), new(x + 1, z), 0)
                || !AddEdge(new(x, z + 1), new(x + 1, z + 1), 3)
                || !AddEdge(new(x - 1, z), new(x, z + 1), 2))
                return null;
        }

        bool AddEdge(Point adjacent, Point start, int direction) => cells.Contains(adjacent) || edges.TryAdd(start, direction);

        var origin = edges.Keys.MinBy(p => (p.X, p.Z));
        var current = origin;
        var runs = new List<Run>();
        var traversed = 0;

        do
        {
            if (++traversed > edges.Count || !edges.TryGetValue(current, out var direction))
                return null;
            if (runs.Count != 0 && runs[^1].Direction == direction)
                runs[^1] = runs[^1] with { Length = runs[^1].Length + 1 };
            else
                runs.Add(new(direction, 1));
            current += Directions[direction];
        } while (current != origin);

        if (traversed != edges.Count)
            return null;

        if (runs.Count > 1 && runs[0].Direction == runs[^1].Direction)
        {
            runs[0] = runs[0] with { Length = runs[0].Length + runs[^1].Length };
            runs.RemoveAt(runs.Count - 1);
        }

        // Each bend adds the same distance to both of its incident straights.
        var balance = new Point();
        foreach (var run in runs)
            balance += Directions[run.Direction];

        return runs.Count >= 8 && balance == default ? [.. runs] : null;
    }

    private static bool HasRoom(Run[] runs, StageGenerationOptions options)
    {
        Span<int> raisedRuns = stackalloc int[4];
        var protectedSlots = 0;

        foreach (var run in runs)
        {
            if (run.Length >= 3)
                raisedRuns[run.Direction]++;
            if (run.Length >= 5)
                protectedSlots += run.Length;
        }

        return Math.Min(raisedRuns[0], raisedRuns[2]) + Math.Min(raisedRuns[1], raisedRuns[3]) >= options.RaisedPairs
               && protectedSlots >= 5 * options.RoadGaps + 7 * options.Rollercoasters
               && (options.Rollercoasters == 0 || runs.Any(run => run.Length >= 7));
    }

    private static Slot[] BuildSlots(Run[] runs)
    {
        var slots = new Slot[runs.Sum(run => run.Length)];
        var id = 0;
        for (var run = 0; run < runs.Length; run++)
        for (var i = 0; i < runs[run].Length; i++, id++)
            slots[id] = new(id, run, runs[run].Direction);

        return slots;
    }

    private static int[] AllocateZones(Random rng, int total, int dirtMin, int halfpipeMax, int roadNeeded)
    {
        var start = rng.Next(1, roadNeeded);
        int[] zones = [start, dirtMin, 2, roadNeeded - start, 2, dirtMin];
        Span<double> weights = [Weight(.5, 1), Weight(1.2, 2), Weight(.15, .35),
            Weight(.5, 1), Weight(.15, .35), Weight(1.2, 2)];
        var sum = 0d;
        foreach (var weight in weights)
            sum += weight;

        for (var extra = total - roadNeeded - 2 * dirtMin - 4; extra > 0; extra--)
        {
            var draw = rng.NextDouble() * sum;
            var zone = 0;
            for (; zone < 5 && draw >= weights[zone]; zone++)
                draw -= weights[zone];
            if (zone is 2 or 4 && zones[zone] >= halfpipeMax)
                zone = rng.Next(2) * 3;
            zones[zone]++;
        }

        return zones;
        double Weight(double min, double max) => min + rng.NextDouble() * (max - min);
    }

    private static void SetSurfaces(Slot[] ordered, int[] zones, Road[] roads)
    {
        var i = 0;
        void Add(string model, Surface back, Surface front, bool before = false, bool after = false)
            => roads[ordered[i++].Id] = new(model, back, front, before, after);

        void Fill(int count, string model, Surface surface)
        {
            for (var j = 0; j < count; j++)
                Add(model, surface, surface);
        }

        Add("sroad", Surface.Road, Surface.Road);
        Fill(zones[0] - 1, "road", Surface.Road);
        Add("roblend", Surface.Road, Surface.Dirt);
        Fill(zones[1] - 2, "offroad", Surface.Dirt);
        Add("noblend", Surface.Dirt, Surface.Halfpipe);
        Fill(zones[2] - 1, "nroad", Surface.Halfpipe);
        Add("nroad", Surface.Halfpipe, Surface.Halfpipe, after: true);
        Fill(zones[3], "road", Surface.Road);
        Add("nroad", Surface.Halfpipe, Surface.Halfpipe, before: true);
        Fill(zones[4] - 1, "nroad", Surface.Halfpipe);
        Add("noblend", Surface.Halfpipe, Surface.Dirt);
        Fill(zones[5] - 2, "offroad", Surface.Dirt);
        Add("roblend", Surface.Dirt, Surface.Road);
    }

    private static Plan? PlanFeatures(
        Random rng,
        Slot[] ordered,
        Road[] roads,
        StageGenerationOptions options,
        int desiredRamps,
        int minimumRamps
    )
    {
        var n = ordered.Length;
        var blocked = new bool[n];
        var features = new List<SpanFeature>();
        string Model(int i) => roads[ordered[i].Id].Model;

        bool Free(int start, int end, string? model = null)
        {
            if (start < 1 || end >= n || ordered[end].Run != ordered[start].Run)
                return false;

            for (var i = start; i <= end; i++)
                if (blocked[i] || (model is not null && Model(i) != model))
                    return false;

            return true;
        }

        void Reserve(Feature kind, int start, int length, int buffer = 0, string? model = null)
        {
            features.Add(new(kind, start, length, model));
            Array.Fill(blocked, true, start - buffer, length + 2 * buffer);
        }

        bool Place(Feature kind, int count, int buffer, int minLength, int maxLength)
        {
            if (count == 0)
                return true;
            var candidates = new List<(int Start, int Length)>();
            for (var start = 1 + buffer; start <= n - minLength - buffer; start++)
            for (var length = minLength; length <= maxLength; length++)
                if (Free(start - buffer, start + length - 1 + buffer, "road"))
                    candidates.Add((start, length));
            rng.Shuffle(CollectionsMarshal.AsSpan(candidates));

            foreach (var (start, length) in candidates)
            {
                if (!Free(start - buffer, start + length - 1 + buffer))
                    continue;
                Reserve(kind, start, length, buffer, kind == Feature.Coaster ? $"roll{rng.Next(1, 7)}" : null);

                if (--count == 0)
                    return true;
            }

            return false;
        }

        if (!Place(Feature.Coaster, options.Rollercoasters, 1, 5, 5)
            || !Place(Feature.Gap, options.RoadGaps, 1, 3, 4))
            return null;

        if (options.RaisedPairs > 0)
        {
            var straights = new List<(int Start, int End)>();

            for (var start = 1; start < n;)
            {
                var end = start;
                while (Free(end, end, "road") && ordered[end].Run == ordered[start].Run)
                    end++;
                if (end - start >= 3)
                    straights.Add((start, end));
                start = Math.Max(start + 1, end);
            }

            rng.Shuffle(CollectionsMarshal.AsSpan(straights));

            for (var pair = 0; pair < options.RaisedPairs; pair++)
            {
                var found = false;

                for (var i = 0; i < straights.Count && !found; i++)

                for (var j = i + 1; j < straights.Count; j++)
                {
                    var first = straights[i];
                    var second = straights[j];

                    if ((ordered[first.Start].Direction ^ 2) != ordered[second.Start].Direction)
                        continue;
                    Rise(first);
                    Rise(second);
                    straights.RemoveAt(j);
                    straights.RemoveAt(i);
                    found = true;

                    break;
                }

                if (!found)
                    return null;
            }

            void Rise((int Start, int End) span)
            {
                var length = rng.Next(3, Math.Min(4, span.End - span.Start) + 1);
                Reserve(Feature.Raised, rng.Next(span.Start, span.End - length + 1), length);
            }
        }

        if (!Place(Feature.Twister, options.TwisterPairs, 0, 2, 2))
            return null;

        var checkpointRoads = new List<int>();
        var dirt = new List<int>();
        var bigCandidates = new List<(int Index, int Runout, string Model)>();

        for (var i = 1; i < n; i++)
        {
            if (blocked[i])
                continue;

            switch (Model(i))
            {
                case "road":
                    if (options.BigRamps > 0 && Free(i, i + 2))
                        bigCandidates.Add((i, 2, "takeoff"));

                    break;
                case "offroad":
                    dirt.Add(i);
                    if (options.BigRamps > 0 && Free(i, i + 1))
                        bigCandidates.Add((i, 1, "offramp"));

                    break;
                case "nroad":

                    break;
                default:

                    continue;
            }

            checkpointRoads.Add(i);
        }

        if (checkpointRoads.Count < options.Checkpoints + minimumRamps + options.BigRamps)
            return null;

        var bigRamps = new Dictionary<int, string>();
        rng.Shuffle(CollectionsMarshal.AsSpan(bigCandidates));

        for (var b = 0; b < options.BigRamps; b++)
        {
            var preferred = b % 2 == 0 ? "takeoff" : "offramp";
            var pick = bigCandidates.FindIndex(c => c.Model == preferred && Free(c.Index, c.Index + c.Runout));
            if (pick < 0)
                pick = bigCandidates.FindIndex(c => Free(c.Index, c.Index + c.Runout));

            if (pick < 0)
                return null;
            var (index, rest, model) = bigCandidates[pick];
            bigRamps.Add(index, model);
            Array.Fill(blocked, true, index, rest + 1);
        }

        var rampCandidates = checkpointRoads.Where(i => Model(i) is "road" or "offroad" && Free(i, i + 1)).ToList();
        var rampBudget = Math.Min(desiredRamps, checkpointRoads.Count - options.Checkpoints - options.BigRamps);
        var rampIndices = Spread(rng, rampCandidates, bigRamps.Keys, n, rampBudget);

        if (rampIndices.Count < minimumRamps)
            return null;
        var ramps = new Dictionary<int, string>();
        var rampModels = options.Size == StageGenerationSize.Large ? SmallRamps : VariedRamps;

        foreach (var index in rampIndices)
        {
            ramps.Add(index, Model(index) == "offroad" ? "offbump" : rampModels[rng.Next(rampModels.Length)]);
            blocked[index] = blocked[index + 1] = true;
        }

        var checkpoints = new HashSet<int>();

        for (var i = 1; i <= options.Checkpoints; i++)
        {
            var target = (double)n * i / (options.Checkpoints + 1);
            checkpoints.Add(
                checkpointRoads.Where(c => !ramps.ContainsKey(c)
                                           && !bigRamps.ContainsKey(c)
                                           && !checkpoints.Contains(c)
            ).MinBy(c => Math.Abs(c - target))
            );
        }

        var bumpRate = options.Size == StageGenerationSize.Large ? 40 : 30;
        var bumps = Spread(
            rng,
            dirt.Where(i => !blocked[i] && !checkpoints.Contains(i)).ToList(),
            ramps.Keys.Concat(bigRamps.Keys),
            n,
            (dirt.Count * bumpRate + 99) / 100
        );

        return new(ordered, roads, [.. features], ramps, bigRamps, [.. bumps], checkpoints);
    }

    private static List<int> Spread(Random rng, List<int> candidates, IEnumerable<int> anchors, int size, int count)
    {
        int Distance(int a, int b) => Math.Min(Math.Abs(a - b), size - Math.Abs(a - b));
        rng.Shuffle(CollectionsMarshal.AsSpan(candidates));
        var scores = new int[candidates.Count];
        Array.Fill(scores, size);
        foreach (var anchor in anchors)
            for (var i = 0; i < scores.Length; i++)
                scores[i] = Math.Min(scores[i], Distance(candidates[i], anchor));
        var result = new List<int>();

        while (result.Count < count)
        {
            var best = -1;
            for (var i = 0; i < scores.Length; i++)
                if (scores[i] >= 0 && (best < 0 || scores[i] > scores[best]))
                    best = i;

            if (best < 0)
                break;
            var pick = candidates[best];
            result.Add(pick);

            for (var i = 0; i < scores.Length; i++)
            {
                var distance = Distance(pick, candidates[i]);
                scores[i] = distance < 2 ? -1 : Math.Min(scores[i], distance);
            }
        }

        return result;
    }
}
