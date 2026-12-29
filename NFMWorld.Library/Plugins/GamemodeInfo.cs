using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorldLibrary.Plugins;

/// <summary>Which cars a group of players gets. <paramref name="Cars"/> is a <see cref="GamemodeCars"/> pool.</summary>
public sealed record GamemodeCarRole(string Name, string Cars, string Description);

public sealed record GamemodeSummary(string Description, IReadOnlyList<GamemodeCarRole> CarRoles)
{
    public static readonly GamemodeSummary Empty = new("", []);
}

/// <summary>What <c>[assembly: Gamemode]</c> says about a gamemode, with the numbers in range.</summary>
/// <param name="MinPlayers">People needed to start, not counting bots. Above one the mode is online only.</param>
/// <param name="Teams">Zero without teams, else 2 to <see cref="GamemodeTeams.Max"/>.</param>
/// <param name="Arena">The shipped stage it is always played on, or null when the players choose.</param>
/// <param name="HandsOutCars">It gives players other cars than their own, so a car list has to be downloaded.</param>
/// <param name="PicksCars">It gives everybody a car, so players do not choose one.</param>
public sealed record GamemodeInfo(
    string Name,
    int MinPlayers = 1,
    int Teams = 0,
    string? Arena = null,
    bool HandsOutCars = false,
    bool PicksCars = false
)
{
    public static GamemodeInfo Create(
        string name,
        int minPlayers,
        int teams,
        string? arena = null,
        bool handsOutCars = false,
        bool picksCars = false
    )
        => new(
            name,
            Math.Clamp(minPlayers, 1, MatchGameplayInfo.MaxPlayers),
            teams < 2 ? 0 : Math.Min(teams, GamemodeTeams.Max),
            MultiplayerContentPolicy.IsStockStage(arena) ? arena : null,
            handsOutCars,
            picksCars
        );

    /// <summary>
    /// Reads the attribute out of the assembly's metadata. Nothing is loaded or run, so a server can do
    /// this to an untrusted plugin. Null when it is not a gamemode.
    /// </summary>
    public static GamemodeInfo? Read(byte[] assembly)
    {
        foreach (var (_, values) in ReadAttributes(assembly, nameof(GamemodeAttribute)))
            return Create(
                values.GetValueOrDefault(nameof(GamemodeAttribute.Name)) as string ?? "",
                values.GetValueOrDefault(nameof(GamemodeAttribute.MinPlayers)) as int? ?? 1,
                values.GetValueOrDefault(nameof(GamemodeAttribute.Teams)) as int? ?? 0,
                values.GetValueOrDefault(nameof(GamemodeAttribute.Arena)) as string,
                ReadSummary(assembly).CarRoles.Any(role => role.Cars != GamemodeCars.Any),
                values.GetValueOrDefault(nameof(GamemodeAttribute.PicksCars)) as bool? ?? false
            );

        return null;
    }

    /// <summary>What the menus say about the gamemode, read the same way.</summary>
    public static GamemodeSummary ReadSummary(byte[] assembly)
        => new(
            ReadAttributes(assembly, nameof(GamemodeAttribute))
                .Select(attribute => attribute.Named.GetValueOrDefault(nameof(GamemodeAttribute.Description)) as string)
                .FirstOrDefault()
            ?? "",
            [
                .. ReadAttributes(assembly, nameof(GamemodeCarRoleAttribute))
                .Select(attribute => new GamemodeCarRole(
                        attribute.Fixed.FirstOrDefault() as string ?? "",
                        attribute.Named.GetValueOrDefault(nameof(GamemodeCarRoleAttribute.Cars)) as string
                        ?? GamemodeCars.Any,
                        attribute.Named.GetValueOrDefault(nameof(GamemodeCarRoleAttribute.Description)) as string ?? ""
                    )
                )
            ]
        );

    private static List<(object?[] Fixed, Dictionary<string, object?> Named)> ReadAttributes(byte[] assembly, string type)
    {
        var found = new List<(object?[], Dictionary<string, object?>)>();

        try
        {
            using var pe = new PEReader(new MemoryStream(assembly, writable: false));
            var metadata = pe.GetMetadataReader();

            foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = metadata.GetCustomAttribute(handle);

                if (attribute.Constructor.Kind != HandleKind.MemberReference)
                    continue;

                var parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;

                if (parent.Kind != HandleKind.TypeReference
                    || metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) != type)
                    continue;

                var value = attribute.DecodeValue(new TypeNames());
                found.Add(
                    (
                        [.. value.FixedArguments.Select(argument => argument.Value)],
                        value.NamedArguments.ToDictionary(argument => argument.Name ?? "", argument => argument.Value)
                    )
                );
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            Logging.Info($"Could not read a gamemode's attributes: {ex.Message}");
            found.Clear();
        }

        return found;
    }

    private sealed class TypeNames : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
            => reader.GetString(reader.GetTypeDefinition(handle).Name);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
            => reader.GetString(reader.GetTypeReference(handle).Name);

        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(string type) => type == "System.Type";
    }
}
