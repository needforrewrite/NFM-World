using System.Globalization;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Backend.AI;

namespace NFMWorldLibrary.Plugins;

/// <summary>A setting an AI declares, copied out so holding it cannot keep the plugin loaded.</summary>
public sealed record AiParameterInfo(string Name, string Description, string[] Values, AiParameterRange? Range, bool CampSpots);

/// <summary>A numeric setting's slider. <see cref="Default"/> is null when the AI declares none.</summary>
public sealed record AiParameterRange(double Min, double Max, double Increment, double? Default)
{
    /// <summary>Null unless both ends are given and make a usable slider.</summary>
    public static AiParameterRange? From(AiParameterAttribute parameter)
        => double.IsFinite(parameter.Min)
           && double.IsFinite(parameter.Max)
           && parameter.Max > parameter.Min
           && double.IsFinite(parameter.Increment)
           && parameter.Increment > 0
            ? new AiParameterRange(
                parameter.Min,
                parameter.Max,
                parameter.Increment,
                double.IsFinite(parameter.Default) ? parameter.Default : null
            )
            : null;

    /// <summary>The text a campaign stores, without the noise binary fractions add.</summary>
    public static string Format(double value)
        => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);
}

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
                    p => new AiParameterInfo(p.Name, p.Description, [.. p.Values], AiParameterRange.From(p), p.CampSpots)
                )
            ];
        }
        catch (Exception ex)
        {
            // Declarations built against another SDK version cannot be read.
            Logging.Warning($"Could not read the settings of AI '{id}': {ex.Message}");

            return [];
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
