using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Backend.AI;

namespace NFMWorldLibrary.Plugins;

/// <summary>A setting an AI declares, copied out so holding it cannot keep the plugin loaded.</summary>
public sealed record AiParameterInfo(string Name, string Description, string[] Values);

public static class AiCatalog
{
    /// <summary>Empty when the AI is missing, broken or declares nothing.</summary>
    public static IReadOnlyList<AiParameterInfo> Parameters(string id)
    {
        AiPlugin? plugin;

        try
        {
            plugin = AiPlugin.Load(
                id,
                PluginPaths.For("ais", id, "ai.dll"),
                PluginPaths.PackageFor("ais", id, "ai.radpack")
            );
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not load AI '{id}': {ex.Message}");

            return [];
        }

        if (plugin is null)
            return [];

        try
        {
            return
            [
                .. plugin.Parameters.Select(
                    p => new AiParameterInfo(p.Name, p.Description, p.Values.Split('|', StringSplitOptions.RemoveEmptyEntries))
                )
            ];
        }
        finally
        {
            plugin.Unload();
        }
    }

    /// <summary>Ids of the plugins installed under <c>data/{kind}</c>.</summary>
    public static IReadOnlyList<string> Installed(string kind, string fileName)
    {
        var root = $"data/{kind}/";

        return
        [
            .. TheVFS.VFS.EnumerateFiles(root, fileName, SearchOption.AllDirectories)
            .Select(path => path.Replace('\\', '/')[root.Length..^(fileName.Length + 1)])
            .Order(StringComparer.Ordinal)
        ];
    }
}
