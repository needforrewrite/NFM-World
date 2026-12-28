using System.Buffers;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageMusicLoopTests
{
    private const string Baseline = "soundtrack(rar1,song)\n";
    private const string Looped = Baseline + "soundtrackloop(12.5,95.25)\n";

    private static StageLoader Load(string source) => StageLoader.FromLines("test", source.Split('\n'));

    [TestMethod]
    public void LoopSurvivesPackagingAndTheEditor()
    {
        var expected = new MusicLoop(12.5, 95.25);
        var stage = Load(Looped);
        Assert.AreEqual(expected, stage.musicLoop);

        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(new RadpackStage
        {
            Metadata = new RadpackMetadata { Name = "test", CreationDate = default, Type = RadpackType.Track },
            Stage = stage
        }, buffer);
        var packed = ((RadpackStage)RadpackSerializer.Deserialize(buffer.WrittenSpan)).Stage;
        Assert.AreEqual(expected, packed.musicLoop);
        Assert.AreEqual(expected, Load(StageCode.Reconstruct(packed).Text).musicLoop);

        var merged = StageSourceMerge.Apply(Baseline, Baseline, Looped);
        Assert.AreEqual(expected, Load(merged).musicLoop);
        Assert.IsNull(Load(StageSourceMerge.Apply(merged, Looped, Baseline)).musicLoop);
    }

    [TestMethod]
    [DataRow("5,5")]
    [DataRow("-1,3")]
    [DataRow("9,4")]
    [DataRow("1")]
    [DataRow("a,b")]
    public void InvalidLoopIsIgnored(string times) => Assert.IsNull(Load($"{Baseline}soundtrackloop({times})").musicLoop);

    [TestMethod]
    public void LoopDoesNotChangeTheGameplayKey()
        => Assert.AreEqual(GameplayIdentity.Stage(Load(Baseline)), GameplayIdentity.Stage(Load(Looped)));
}
