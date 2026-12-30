using System.Buffers;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test.Anticheat;

[TestClass]
[DoNotParallelize]
public class RadpackCipherTests
{
    private readonly IServerAnticheat _previous = AnticheatRuntime.Server;

    [TestInitialize]
    public void Install() => AnticheatRuntime.Server = new FakeGuard();

    [TestCleanup]
    public void Restore() => AnticheatRuntime.Server = _previous;

    private static byte[] Campaign()
    {
        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(
            new RadpackCampaign
            {
                Metadata = new RadpackMetadata
                {
                    Name = "secret", CreationDate = DateTimeOffset.UnixEpoch, Type = RadpackType.Campaign
                },
                Text = new string('a', 4000)
            },
            buffer
        );

        return buffer.WrittenSpan.ToArray();
    }

    [TestMethod]
    public void SealedPackage_ReadsAsThePlainOne()
    {
        var plain = Campaign();
        var sealedBytes = RadpackCipher.Seal(plain);

        Assert.AreEqual(plain.Length + RadpackCipher.Overhead, sealedBytes.Length);
        CollectionAssert.AreEqual(plain, RadpackCipher.Plain(sealedBytes));
        Assert.AreSame(plain, RadpackCipher.Plain(plain));
        Assert.AreEqual(4000, ((RadpackCampaign)RadpackSerializer.Deserialize(sealedBytes)).Text.Length);
        Assert.IsTrue(
            ContentCache.TryDecode(
                sealedBytes,
                ContentHashes.Of(plain),
                RadpackType.Campaign,
                out var error
            ),
            error
        );
    }

    [TestMethod]
    public void SealedPackage_IsRefusedWhenChangedOrWhenTheBuildHasNoKey()
    {
        var sealedBytes = RadpackCipher.Seal(Campaign());
        var changed = sealedBytes.ToArray();
        changed[^1] ^= 1;

        Assert.ThrowsExactly<InvalidDataException>(() => RadpackSerializer.Deserialize(changed));

        AnticheatRuntime.Server = new FakeGuard(replaySeed: 10);
        Assert.ThrowsExactly<InvalidDataException>(() => RadpackSerializer.Deserialize(sealedBytes));
    }
}
