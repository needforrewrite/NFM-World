using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class RadpackContentTests
{
    private static byte[] Serialize(RadpackAsset asset)
    {
        var writer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(asset, writer);

        return [.. writer.WrittenSpan];
    }

    private static RadpackMetadata Metadata(string name, RadpackType type)
        => new() { Name = name, CreationDate = DateTimeOffset.UnixEpoch, Type = type };

    [TestMethod]
    public void LegacyStage_RestoresMissingStageCollections()
    {
        const byte legacyMemberCount = 33;
        var bytes = TightPackSerializer.Serialize(new StageLoader());
        var reader = new TightPackReader(bytes);
        Assert.IsTrue(reader.TryReadObjectReferenceHeader(out var memberCount, out _, out var isReference));
        Assert.IsFalse(isReference);
        Assert.IsTrue(memberCount > legacyMemberCount);
        for (var i = 0; i < legacyMemberCount; i++)
            reader.Skip((int)reader.ReadVarUInt32());
        bytes[0] = legacyMemberCount;

        var stage = TightPackSerializer.Deserialize<StageLoader>(bytes.AsSpan(0, reader.Consumed));

        Assert.AreEqual(0, stage.Starts.Count);
        Assert.AreEqual(0, stage.WallCentres.Count);
        Assert.AreEqual(0, stage.Description.Count);
    }

    private static byte[] Texture(RadpackType type = RadpackType.Texture) => Serialize(
        new RadpackTexture
        {
            Metadata = Metadata("paint", type), RawData = [.. Enumerable.Range(0, 4000).Select(i => (byte)(i / 9))]
        }
    );

    private static byte[] Body(byte[] radpack)
    {
        var body = new byte[BitConverter.ToInt32(radpack, 4)];
        Assert.IsTrue(ZstandardDecoder.TryDecompress(radpack.AsSpan(8), body, out var written));
        Assert.AreEqual(body.Length, written);

        return body;
    }

    [TestMethod]
    public void DeflatedRadpacks_StillLoadAndKeepTheirHash()
    {
        using var output = new MemoryStream();
        output.Write([.. "RAD"u8, (byte)RadpackType.Texture]);
        using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(Body(Texture()));
        var old = output.ToArray();

        Assert.HasCount(4000, ((RadpackTexture)RadpackSerializer.Deserialize(old)).RawData);
        Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(old)), ContentHashes.OfAsset(old));
    }

    [TestMethod]
    public void Hash_IgnoresHowTheBodyIsCompressedButNotWhatItIs()
    {
        var bytes = Texture();
        var target = new byte[8000];
        Assert.IsTrue(ZstandardEncoder.TryCompress(Body(bytes), target, out var written, 1, 0));
        byte[] other = [.. bytes.AsSpan(0, 8), .. target.AsSpan(0, written)];
        byte[] otherType = [.. bytes];
        otherType[3]--;

        CollectionAssert.AreNotEqual(bytes, other);
        Assert.AreEqual(ContentHashes.OfAsset(bytes), ContentHashes.OfAsset(other));
        Assert.AreNotEqual(ContentHashes.OfAsset(bytes), ContentHashes.OfAsset(otherType));
    }

    [TestMethod]
    public void RoundTrip_Texture_PreservesKindAndPayload()
    {
        var bytes = Serialize(
            new RadpackTexture
            {
                Metadata = Metadata("paint", RadpackType.Texture),
                RawData = [1, 2, 3, 4],
                TextureFormat = RadTextureFormat.Png
            }
        );

        var asset = RadpackSerializer.Deserialize(bytes, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);

        Assert.AreEqual(RadpackType.Texture, asset.Metadata.Type);
        Assert.IsInstanceOfType<RadpackTexture>(asset);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, ((RadpackTexture)asset).RawData);
    }

    [TestMethod]
    public void RoundTrip_GamemodePackage_PreservesAssembly()
    {
        var assembly = new byte[128];
        assembly[0] = (byte)'M';
        assembly[1] = (byte)'Z';
        BitConverter.GetBytes(0x40).CopyTo(assembly, 0x3C);
        assembly[0x40] = (byte)'P';
        assembly[0x41] = (byte)'E';
        assembly[0x42] = 0;
        assembly[0x43] = 0;

        var bytes = Serialize(
            new RadpackGamemode
            {
                Metadata = Metadata("my-mode", RadpackType.GamemodePackage),
                Assembly = assembly
            }
        );

        var asset = RadpackSerializer.Deserialize(bytes, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);

        Assert.AreEqual(RadpackType.GamemodePackage, asset.Metadata.Type);
        CollectionAssert.AreEqual(assembly, ((RadpackGamemode)asset).Assembly);
    }

    [TestMethod]
    public void Read_DeclaredTypeThatDoesNotMatchPayload_IsRejected()
    {
        var bytes = Serialize(
            new RadpackTexture
            {
                Metadata = Metadata("paint", RadpackType.Texture),
                RawData = [1],
                TextureFormat = RadTextureFormat.Png
            }
        );

        // Texture in the header, but a texture is not a legal body for a car.
        bytes[3] ^= (byte)(RadpackType.Texture ^ RadpackType.Car);

        var ex = Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackReader.Read(
                bytes,
                "paint",
                RadpackType.Car,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            )
        );
        StringAssert.Contains(ex.Message, "Car");
    }

    [TestMethod]
    public void Read_ModelOfAnotherKind_IsRejected()
    {
        var bytes = Serialize(
            new RadpackRad3d
            {
                Metadata = Metadata("thing", RadpackType.Car),
                Rad = new Rad3d([], false, "thing")
            }
        );

        Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackReader.Read(
                bytes,
                "thing",
                RadpackType.TrackPiece,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            )
        );
    }

    [TestMethod]
    public void RoundTrip_Model_KeepsComputedBounds()
    {
        var poly = new Rad3dPoly(
            default,
            null,
            PolyType.Flat,
            null,
            0,
            [new Vector3(-400, 0, 0), new Vector3(400, 0, 0), new Vector3(0, 0, 900)]
        );
        var original = new Rad3d([poly], false, "marker");

        var bytes = Serialize(
            new RadpackRad3d
            {
                Metadata = Metadata("marker", RadpackType.Car),
                Rad = original
            }
        );

        var asset = RadpackSerializer.Deserialize(bytes, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);
        var restored = ((RadpackRad3d)asset).Rad;

        Assert.AreEqual(original.MaxRadius, restored.MaxRadius);
        CollectionAssert.AreEqual(
            original.Polys.SelectMany(p => p.Points).ToArray(),
            restored.Polys.SelectMany(p => p.Points).ToArray()
        );
    }

    [TestMethod]
    public void RoundTrip_Car_PreservesDeclaredClass()
    {
        foreach (var label in new[] { "A", "B", "C-", "BALLER" })
        {
            var original = RadParser.ParseRad($"name(class test)\nclass({label})", "class-test");
            Assert.AreEqual(label, original.Stats.Class);
            var bytes = Serialize(new RadpackRad3d
            {
                Metadata = Metadata("class test", RadpackType.Car),
                Rad = original
            });
            var restored = (RadpackRad3d)RadpackSerializer.Deserialize(
                bytes,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            );
            Assert.AreEqual(label, restored.Rad.Stats.Class);
        }
    }

    [TestMethod]
    public void ParseCar_ClassIsOptionalAndSurvivesSecondStatsBlock()
    {
        Assert.IsNull(RadParser.ParseRad("name(no class)").Stats.Class);
        var rad = RadParser.ParseRad("class(A)\nstats()\nname(recharged)");
        Assert.AreEqual("A", rad.Stats.Class);
        Assert.AreEqual("A", rad.RechargedStats?.Class);
    }

    [TestMethod]
    public void Deserialize_CompressedInputOverTheLimit_IsRejectedBeforeDecompressing()
    {
        var bytes = Serialize(
            new RadpackTexture
            {
                Metadata = Metadata("paint", RadpackType.Texture),
                RawData = new byte[4096],
                TextureFormat = RadTextureFormat.Png
            }
        );

        Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackSerializer.Deserialize(bytes, maxCompressedBytes: 16, RadpackLimits.MaxDecompressedBytes)
        );
    }

    [TestMethod]
    public void GamemodePackage_ThatIsNotAnAssembly_IsRejected()
    {
        var bytes = Serialize(
            new RadpackGamemode
            {
                Metadata = Metadata("not-a-plugin", RadpackType.GamemodePackage),
                Assembly = [1, 2, 3, 4]
            }
        );

        Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackSerializer.Deserialize(
                bytes,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            )
        );
    }
}
