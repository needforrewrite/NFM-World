using System.Text.Json;
using System.Text.Json.Serialization;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorldLibrary.Plugins;

public sealed record SavedPvpRulePreset(string Name, Dictionary<string, string> Rules)
{
    public Dictionary<string, string> Apply(IReadOnlyList<GamemodeConfigField> fields)
    {
        var rules = GamemodeCatalog.DefaultRules(fields);

        foreach (var field in fields)
        {
            if (!Rules.TryGetValue(field.Name, out var value))

                continue;

            if (field.Name == MultiplayerCarRestriction.RuleName)
                value = MultiplayerCarRestriction.Find(value)?.Id ?? value;

            if (field.Choices.Any(choice => choice.Value == value))
                rules[field.Name] = value;
        }

        return rules;
    }
}

public static class PvpRulePresetConfig
{
    private const string Path = "data/cfg/pvp-rule-presets.json";

    public static IReadOnlyList<SavedPvpRulePreset> Read(VirtualFS? fileSystem = null)
    {
        try
        {
            using var file = (fileSystem ?? TheVFS.VFS).OpenReadFromWriteRoot(Path);
            var presets = JsonSerializer.Deserialize(file, PvpRulePresetJsonContext.Default.ListSavedPvpRulePreset) ?? [];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            return presets.Where(preset => preset?.Rules is not null && IsCustomName(preset.Name) && names.Add(preset.Name))
                .ToArray();
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public static void Write(List<SavedPvpRulePreset> presets, VirtualFS? fileSystem = null)
        => (fileSystem ?? TheVFS.VFS).WriteAllBytesAtomic(
            Path,
            JsonSerializer.SerializeToUtf8Bytes(presets, PvpRulePresetJsonContext.Default.ListSavedPvpRulePreset)
        );

    public static List<SavedPvpRulePreset> WithPreset(
        IReadOnlyList<SavedPvpRulePreset> presets,
        string name,
        string? previousName,
        IReadOnlyList<GamemodeConfigField> fields,
        IReadOnlyDictionary<string, string> rules
    )
    {
        name = name.Trim();

        if (!IsCustomName(name))
            throw new ArgumentException("Use a custom preset name of 1 to 40 characters.");

        var updated = presets.ToList();
        var index = previousName is null ? -1 : updated.FindIndex(preset => SameName(preset.Name, previousName));

        if (previousName is not null && index < 0)
            throw new ArgumentException("Select a saved preset to update.");
        var conflict = updated.FindIndex(preset => SameName(preset.Name, name));

        if (conflict >= 0 && conflict != index)
            throw new ArgumentException("A preset already uses that name.");

        var snapshot = new SavedPvpRulePreset(name, new(rules));
        snapshot = snapshot with { Rules = snapshot.Apply(fields) };
        if (index < 0)
            updated.Add(snapshot);
        else
            updated[index] = snapshot;

        return updated;
    }

    private static bool IsCustomName(string? name)
        => name is { Length: > 0 and <= 40 }
           && name == name.Trim()
           && !name.Any(char.IsControl)
           && !SameName(name, "Custom")
           && !GamemodeCatalog.PvpPresets.Any(preset => SameName(preset.Label, name));

    private static bool SameName(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

[JsonSerializable(typeof(List<SavedPvpRulePreset>))]
internal partial class PvpRulePresetJsonContext : JsonSerializerContext;
