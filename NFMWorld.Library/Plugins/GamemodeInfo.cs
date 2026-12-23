using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorldLibrary.Plugins;

/// <summary>What <c>[assembly: Gamemode]</c> says about a gamemode, with the numbers in range.</summary>
/// <param name="MinPlayers">People needed to start, not counting bots. Above one the mode is online only.</param>
/// <param name="Teams">Zero without teams, else 2 to <see cref="GamemodeTeams.Max"/>.</param>
public sealed record GamemodeInfo(string Name, int MinPlayers = 1, int Teams = 0)
{
    public static GamemodeInfo Create(string name, int minPlayers, int teams)
        => new(
            name,
            Math.Clamp(minPlayers, 1, MatchGameplayInfo.MaxPlayers),
            teams < 2 ? 0 : Math.Min(teams, GamemodeTeams.Max)
        );

    /// <summary>
    /// Reads the attribute out of the assembly's metadata. Nothing is loaded or run, so a server can do
    /// this to an untrusted plugin. Null when it is not a gamemode.
    /// </summary>
    public static GamemodeInfo? Read(byte[] assembly)
    {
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
                    || metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name)
                    != nameof(GamemodeAttribute))
                    continue;

                var values = attribute.DecodeValue(new TypeNames()).NamedArguments
                    .ToDictionary(argument => argument.Name ?? "", argument => argument.Value);

                return Create(
                    values.GetValueOrDefault(nameof(GamemodeAttribute.Name)) as string ?? "",
                    values.GetValueOrDefault(nameof(GamemodeAttribute.MinPlayers)) as int? ?? 1,
                    values.GetValueOrDefault(nameof(GamemodeAttribute.Teams)) as int? ?? 0
                );
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            Logging.Info($"Could not read a gamemode's attributes: {ex.Message}");
        }

        return null;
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
