using System.Text.Json;
using System.Text.Json.Serialization;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary;

namespace NFMWorld.UI;

internal sealed record StageEditorPreferences(List<string> FavoriteParts)
{
    private const string FilePath = "data/cfg/stage-editor.json";
    public bool ShowGizmo { get; set; } = true;
    public bool SkipMusicFolderWarning { get; set; }

    internal static StageEditorPreferences Load(VirtualFS? fileSystem = null)
    {
        try
        {
            using var file = (fileSystem ?? TheVFS.VFS).OpenReadFromWriteRoot(FilePath);

            if (JsonSerializer.Deserialize(file, StageEditorPreferencesJson.Default.StageEditorPreferences) is
                { FavoriteParts: not null } saved)
                return saved;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Logging.Warning($"Could not read the stage editor preferences: {ex.Message}");
        }

        return new StageEditorPreferences([]);
    }

    internal void Save(VirtualFS? fileSystem = null)
        => (fileSystem ?? TheVFS.VFS).WriteAllBytesAtomic(
            FilePath,
            JsonSerializer.SerializeToUtf8Bytes(this, StageEditorPreferencesJson.Default.StageEditorPreferences)
        );

    internal bool IsFavorite(string part) => FavoriteParts.Contains(part, StringComparer.OrdinalIgnoreCase);

    internal void Toggle(string part)
    {
        if (FavoriteParts.RemoveAll(name => string.Equals(name, part, StringComparison.OrdinalIgnoreCase)) == 0)
            FavoriteParts.Add(part);
    }
}

[JsonSerializable(typeof(StageEditorPreferences))]
internal partial class StageEditorPreferencesJson : JsonSerializerContext;
