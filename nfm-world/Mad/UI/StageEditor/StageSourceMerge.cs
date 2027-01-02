using NFMWorldLibrary;

namespace NFMWorld.UI;

internal static class StageSourceMerge
{
    private const string Layout = "layout";

    public static string WithDefaultName(string source, string name)
    {
        var lines = source.Split('\n');
        const string prefix = "name(";
        var argument = name.Replace(',', '|');

        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = DirectiveLine(lines[i]);

            if (!line.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            if (!string.IsNullOrWhiteSpace(Utility.GetString(prefix, line, 0)))
                return source;

            var raw = lines[i];
            var argumentStart = raw.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
            var argumentEnd = raw.IndexOfAny([',', ')'], argumentStart);
            lines[i] = raw[..argumentStart]
                       + argument
                       + (argumentEnd >= 0 ? raw[argumentEnd..] : raw.EndsWith('\r') ? ")\r" : ")");

            return string.Join('\n', lines);
        }

        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        return $"{prefix}{argument}){newline}{source}";
    }

    public static bool TrySyncTerrain(string draft, string original, string baseline, string edited, out string result)
    {
        static bool TerrainLine(string line) => Key(line) is "scenery" or "island" or "sealevel" or "watergrace" or "watertransparency" or "seabed" or "drowndepth" or "terrain" or "sandmap" or "shallowwater" or "deepwater" or "sandcolor";
        static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');
        result = draft;

        if (!Lines(baseline).Where(l => !TerrainLine(l)).SequenceEqual(Lines(edited).Where(l => !TerrainLine(l))))
            return false;
        if (!Lines(original).Where(TerrainLine).SequenceEqual(Lines(draft).Where(TerrainLine)))
            return false;
        result = Apply(draft, baseline, edited);

        return true;
    }

    public static string Apply(string source, string baseline, string edited)
    {
        if (baseline == edited)
            return source;

        var before = ReadGroups(baseline);
        var after = ReadGroups(edited);
        var changes = new Dictionary<string, List<string>>();

        foreach (var (key, lines) in after)
        {
            if (!before.TryGetValue(key, out var original) || !lines.SequenceEqual(original))
                changes.Add(key, lines);
        }

        foreach (var key in before.Keys)
        {
            if (!after.ContainsKey(key))
                changes.Add(key, []);
        }

        if (changes.Count == 0)
            return source;

        var sourceLines = source.Split('\n');
        var sourceKeys = sourceLines.Select(Key).ToArray();
        var insertAt = Array.IndexOf(sourceKeys, Layout);
        if (insertAt < 0)
            insertAt = sourceLines[^1].Length == 0 ? sourceLines.Length - 1 : sourceLines.Length;

        var cr = source.Contains("\r\n", StringComparison.Ordinal) ? "\r" : "";
        var insertions = new Dictionary<int, List<string>>();

        foreach (var (key, lines) in changes)
        {
            if (lines.Count == 0)
                continue;

            var index = InsertionIndex(sourceKeys, key, insertAt);
            if (!insertions.TryGetValue(index, out var atIndex))
                insertions.Add(index, atIndex = []);
            atIndex.AddRange(lines.Select(line => line + cr));
        }

        var output = new List<string>(sourceLines.Length);

        for (var i = 0; i <= sourceLines.Length; i++)
        {
            if (insertions.TryGetValue(i, out var lines))
                output.AddRange(lines);
            if (i < sourceLines.Length && (sourceKeys[i] is not { } key || !changes.ContainsKey(key)))
                output.Add(sourceLines[i]);
        }

        if (output.Count > 0 && !source.EndsWith('\n'))
            output[^1] = output[^1].TrimEnd('\r');

        return string.Join('\n', output);
    }

    private static int InsertionIndex(string?[] keys, string key, int fallback)
    {
        var existing = Array.LastIndexOf(keys, key);
        var index = existing >= 0 ? existing : fallback;

        // Ground and texture derive a colour for polys. Keep an explicit override after them.

        if (key == "polys")
            return Math.Max(index, Array.FindLastIndex(keys, k => k is "ground" or "texture") + 1);

        if (existing < 0 && (key is "ground" or "texture"))
        {
            var derived = Array.FindIndex(keys, k => k == "polys" || (key == "ground" && k == "texture"));
            if (derived >= 0)
                index = Math.Min(index, derived);
        }

        return index;
    }

    private static Dictionary<string, List<string>> ReadGroups(string text)
    {
        var groups = new Dictionary<string, List<string>>();

        foreach (var raw in text.Split('\n'))
        {
            if (Key(raw) is not { } key)
                continue;

            if (!groups.TryGetValue(key, out var lines))
                groups.Add(key, lines = []);
            lines.Add(raw.TrimEnd('\r'));
        }

        return groups;
    }

    internal static string DirectiveLine(string raw)
    {
        var line = raw.Trim();
        if (line.StartsWith("ds:", StringComparison.Ordinal))
            line = line[3..];
        if (line.StartsWith('?'))
            line = line[1..];

        return line;
    }

    private static string? Key(string raw)
    {
        var line = DirectiveLine(raw);
        var paren = line.IndexOf('(');
        var directive = paren < 0 ? line : line[..paren];

        return directive switch
        {
            "set" or "fset" or "chk" or "fchk" or "fix" or "pile" or "model" or "modeloffset" or "swapRotY"
                or "reverseChkY" or "#editor_group" or "#editor_ungrouped" => Layout,
            "wallmodel" or "maxr" or "maxl" or "maxt" or "maxb" => "walls",
            "xstart" or "ystart" or "zstart" or "xzstart" or "xystart" or "zystart" or "angle" or "startheight" => "starts",
            "distfog" => "fadefrom",
            "disableArrow" => "noarrow",
            "cloudcoverage" => "clouds",
            "name" or "nlaps" or "desc" or "pulsegrnd" or "flameColor1" or "flameColor2" or "flameColor3"
                or "flameSnapDiv" or "sky" or "fog" or "ground" or "polys" or "texture" or "snap" or "clouds"
                or "mountains" or "mountaincoverage" or "fadefrom" or "density" or "lightson" or "lightdir" or "stars"
                or "speedcolors" or "#editor_prefab"
                or "rain" or "snow" or "scenery" or "island" or "sealevel" or "watergrace" or "watertransparency" or "seabed" or "drowndepth" or "terrain" or "sandmap" or "shallowwater" or "deepwater" or "sandcolor"
                or "aerial" or "soundtrack" or "soundtrackremaster" or "soundtrackfreqmul" or "soundtracktempomul"
                or "soundtrackloop"
                or "stats" or "gravity" or "grip" or "powerloss" or "dam" or "lava" or "maxhit" or "recoil" or "rage"
                or "noarrow" or "deathzone" or "campspot" or "#editor_ungrouped_order" => directive,
            _ => null
        };
    }
}
