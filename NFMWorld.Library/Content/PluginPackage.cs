using System.Buffers;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Content;

public static class PluginPackage
{
    /// <summary>Wraps a built plugin assembly; the fixed date keeps one assembly at one content hash.</summary>
    public static byte[] Serialize(AssetKind kind, string name, string? description, byte[] assembly)
    {
        var metadata = new RadpackMetadata
        {
            Name = name,
            Description = description,
            CreationDate = DateTimeOffset.UnixEpoch,
            Type = AssetKinds.ToRadpackType(kind) ?? throw new ArgumentOutOfRangeException(nameof(kind))
        };
        RadpackAsset asset = kind switch
        {
            AssetKind.Ai => new RadpackAiPlugin { Metadata = metadata, Assembly = assembly },
            AssetKind.Gamemode => new RadpackGamemode { Metadata = metadata, Assembly = assembly },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var package = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(asset, package);

        return package.WrittenSpan.ToArray();
    }
}
