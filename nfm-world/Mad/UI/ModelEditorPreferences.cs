using System.Text.Json;
using System.Text.Json.Serialization;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary;

namespace NFMWorld.UI;

internal sealed record ModelEditorPreferences(bool ReverseCameraDrag)
{
    private const string FilePath = "data/cfg/model-editor.json";

    internal static ModelEditorPreferences Load(VirtualFS? fileSystem = null)
    {
        try
        {
            using var file = (fileSystem ?? TheVFS.VFS).OpenReadFromWriteRoot(FilePath);

            if (JsonSerializer.Deserialize(file, ModelEditorPreferencesJson.Default.ModelEditorPreferences) is
                { } saved)
                return saved;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Logging.Warning($"Could not read the model editor preferences: {ex.Message}");
        }

        return new ModelEditorPreferences(false);
    }

    internal void Save(VirtualFS? fileSystem = null)
        => (fileSystem ?? TheVFS.VFS).WriteAllBytesAtomic(
            FilePath,
            JsonSerializer.SerializeToUtf8Bytes(this, ModelEditorPreferencesJson.Default.ModelEditorPreferences)
        );
}

[JsonSerializable(typeof(ModelEditorPreferences))]
internal partial class ModelEditorPreferencesJson : JsonSerializerContext;
