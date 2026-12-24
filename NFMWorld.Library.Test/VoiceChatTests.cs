using NFMWorld.Audio.Voice;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class VoiceChatTests
{
    [TestMethod]
    public void VoiceFramePackets_RoundTrip_PreservesFields()
    {
        var c2s = new C2S_VoiceFrame { Sequence = 7, Opus = [1, 2, 3, 4] };
        var c2sBack = TightPackSerializer.Deserialize<C2S_VoiceFrame>(TightPackSerializer.Serialize(c2s));
        Assert.AreEqual((ushort)7, c2sBack.Sequence);
        CollectionAssert.AreEqual(c2s.Opus, c2sBack.Opus);

        var speaker = Guid.NewGuid();
        var s2c = new S2C_VoiceFrame { SpeakerId = speaker, Sequence = 9, Opus = [9, 8, 7] };
        var s2cBack = TightPackSerializer.Deserialize<S2C_VoiceFrame>(TightPackSerializer.Serialize(s2c));
        Assert.AreEqual(speaker, s2cBack.SpeakerId);
        Assert.AreEqual((ushort)9, s2cBack.Sequence);
        CollectionAssert.AreEqual(s2c.Opus, s2cBack.Opus);

        var mute = new S2C_VoiceServerMute { Muted = true };
        var muteBack = TightPackSerializer.Deserialize<S2C_VoiceServerMute>(TightPackSerializer.Serialize(mute));
        Assert.IsTrue(muteBack.Muted);
    }

    [TestMethod]
    public void JitterBuffer_GapYieldsPlc_AndDuplicateDropped()
    {
        var jitter = new VoiceJitterBuffer();
        jitter.Push(1, [1], 1000);
        jitter.Push(2, [2], 1000);
        jitter.Push(4, [4], 1000);

        Assert.IsTrue(jitter.TryPop(1060, out var p1));
        CollectionAssert.AreEqual(new byte[] { 1 }, p1.Opus);
        Assert.IsTrue(jitter.TryPop(1080, out var p2));
        CollectionAssert.AreEqual(new byte[] { 2 }, p2.Opus);
        Assert.IsTrue(jitter.TryPop(1100, out var p3));
        Assert.IsTrue(p3.IsPlc);
        Assert.IsTrue(jitter.TryPop(1120, out var p4));
        CollectionAssert.AreEqual(new byte[] { 4 }, p4.Opus);

        // A replayed old sequence arriving into an empty buffer resyncs to it
        // (played once) instead of being dropped forever.
        jitter.Push(2, [2], 1130);
        Assert.IsFalse(jitter.TryPop(1140, out _));
        Assert.IsTrue(jitter.TryPop(1190, out var p5));
        CollectionAssert.AreEqual(new byte[] { 2 }, p5.Opus);
    }

    [TestMethod]
    public void JitterBuffer_SilenceStallsPlayhead_ResumeStillAligns()
    {
        var jitter = new VoiceJitterBuffer();
        jitter.Push(1, [1], 1000);
        jitter.Push(2, [2], 1000);
        jitter.Push(3, [3], 1000);
        Assert.IsTrue(jitter.TryPop(1060, out _));
        Assert.IsTrue(jitter.TryPop(1080, out _));
        Assert.IsTrue(jitter.TryPop(1100, out _));

        // Silence: with nothing buffered the playhead stalls instead of PLC-advancing
        // past the sequence the sender will send when it resumes.
        Assert.IsFalse(jitter.TryPop(1120, out _));
        Assert.IsFalse(jitter.TryPop(2000, out _));

        // Sender resumes much later at its next sequence: late against the stalled
        // playhead, so it resyncs and plays.
        jitter.Push(4, [4], 2000);
        Assert.IsTrue(jitter.TryPop(2060, out var p4));
        CollectionAssert.AreEqual(new byte[] { 4 }, p4.Opus);
    }

    [TestMethod]
    public void JitterBuffer_LateFrameAfterGap_ResyncsToNewest()
    {
        var jitter = new VoiceJitterBuffer();
        jitter.Push(1, [1], 0);
        Assert.IsTrue(jitter.TryPop(60, out var p1));
        CollectionAssert.AreEqual(new byte[] { 1 }, p1.Opus);

        // 920 ms late against an empty queue: the playhead resyncs instead of
        // dropping the speaker until the sequence repaired itself.
        jitter.Push(2, [2], 1000);
        Assert.IsFalse(jitter.TryPop(1000, out _));
        Assert.IsTrue(jitter.TryPop(1060, out var p2));
        CollectionAssert.AreEqual(new byte[] { 2 }, p2.Opus);
    }

    private static short[] ConstantFrame(double amplitude)
    {
        var frame = new short[VoiceGate.FrameSamples];
        var value = (short)(amplitude * 32767);
        Array.Fill(frame, value);

        return frame;
    }

    [TestMethod]
    public void VoiceGate_VoiceActivity_ThresholdAndHangover()
    {
        var gate = new VoiceGate();
        var loud = ConstantFrame(0.10);
        var quiet = ConstantFrame(0.005);

        // Quiet never opens on its own (but is held as pre-roll).
        Assert.AreEqual(0, gate.Decide(VoiceActivationMode.VoiceActivity, false, VoiceGate.RmsSamples(quiet), 0.03f, quiet));

        // Loud opens, and the held quiet frame goes out first as pre-roll.
        Assert.AreEqual(2, gate.Decide(VoiceActivationMode.VoiceActivity, false, VoiceGate.RmsSamples(loud), 0.03f, loud));

        // Hangover: the gate stays open for seven further quiet frames, then closes.
        for (var i = 0; i < 7; i++)
            Assert.AreEqual(
                1,
                gate.Decide(VoiceActivationMode.VoiceActivity, false, VoiceGate.RmsSamples(quiet), 0.03f, quiet),
                $"hangover frame {i}"
            );
        Assert.AreEqual(0, gate.Decide(VoiceActivationMode.VoiceActivity, false, VoiceGate.RmsSamples(quiet), 0.03f, quiet));
    }

    [TestMethod]
    public void VoiceGate_PushToTalk_ReleaseTail()
    {
        var gate = new VoiceGate();
        var frame = ConstantFrame(0.1);
        Assert.AreEqual(0, gate.Decide(VoiceActivationMode.PushToTalk, false, 0.1f, 0.03f, frame));
        Assert.AreEqual(1, gate.Decide(VoiceActivationMode.PushToTalk, true, 0.1f, 0.03f, frame));
        Assert.AreEqual(1, gate.Decide(VoiceActivationMode.PushToTalk, false, 0.1f, 0.03f, frame));
        Assert.AreEqual(1, gate.Decide(VoiceActivationMode.PushToTalk, false, 0.1f, 0.03f, frame));
        Assert.AreEqual(0, gate.Decide(VoiceActivationMode.PushToTalk, false, 0.1f, 0.03f, frame));
    }

    [TestMethod]
    public void OpusRoundTrip_Sine_PreservesLengthAndLevel()
    {
        var pcm = new short[VoiceGate.FrameSamples];
        for (var i = 0; i < pcm.Length; i++)
            pcm[i] = (short)(0.5 * 32767 * Math.Sin(2 * Math.PI * 440 * i / 48000.0));

        using var encoder = VoiceOpusEncoder.Create();
        Assert.IsTrue(encoder.IsNative, "desktop voice codec should be native libopus, not the managed fallback");
        Span<byte> packet = stackalloc byte[512];
        var packetLength = encoder.Encode(pcm.AsSpan(), VoiceGate.FrameSamples, packet, 512);
        Assert.IsTrue(packetLength > 0 && packetLength <= 512);

        using var decoder = VoiceOpusDecoder.Create();
        Assert.IsTrue(decoder.IsNative);
        var decoded = new short[VoiceGate.FrameSamples];
        var decodedLength = decoder.Decode(packet[..packetLength], decoded.AsSpan(), VoiceGate.FrameSamples, false);
        Assert.AreEqual(VoiceGate.FrameSamples, decodedLength);

        var inRms = VoiceGate.RmsSamples(pcm);
        var outRms = VoiceGate.RmsSamples(decoded);
        Assert.IsTrue(Math.Abs(outRms - inRms) <= 0.5 * inRms, $"in {inRms} out {outRms}");
    }
}
