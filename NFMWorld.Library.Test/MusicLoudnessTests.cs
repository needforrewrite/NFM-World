using System.Runtime.InteropServices;
using NFMWorld.Audio;

namespace NFMWorld.Library.Test;

[TestClass]
public sealed class MusicLoudnessTests
{
    private const int SampleRate = 48000;

    [TestMethod]
    public void LoudAndQuietMastersReachTheSameLevel()
    {
        var loud = Measure(Tone(0.28f));
        var quiet = Measure(Tone(0.07f));

        Assert.IsTrue(loud < 1f && quiet > 1f);
        Assert.AreEqual(0.28f * loud, 0.07f * quiet, 0.0002f);
    }

    [TestMethod]
    public void LoudnessCutsStopAtSixDecibelsUnlessPeaksNeedMoreHeadroom()
    {
        var audio = Tone(0.9f);
        Assert.AreEqual(Math.Pow(10, -6.0 / 20), Measure(audio), 0.0002);

        audio[^1] = 2f;
        Assert.AreEqual(Math.Pow(10, -2.0 / 20), Measure(audio) * 2, 0.0002);
    }

    [TestMethod]
    public void LongSilentIntrosDoNotBoostTheTrack()
    {
        var audio = Tone(0.12f);
        var withSilence = new float[SampleRate * 4 + audio.Length];
        audio.CopyTo(withSilence, SampleRate * 4);

        var differenceDb = 20 * Math.Log10(Measure(withSilence) / Measure(audio));
        Assert.AreEqual(0.0, differenceDb, 0.4);
        Assert.AreEqual(1f, Measure(new float[SampleRate]));
    }

    [TestMethod]
    public void APeakLimitsGainEvenWhenTheRestOfTheTrackIsQuiet()
    {
        var audio = Tone(0.025f);
        audio[^1] = 0.98f;

        Assert.AreEqual(Math.Pow(10, -2.0 / 20), Measure(audio) * 0.98, 0.0002);
    }

    [TestMethod]
    public void Pcm16AndChunkedBrowserSamplesProduceTheSameGain()
    {
        var audio = Tone(0.18f);
        var pcm16 = audio.Select(sample => (short)(sample * 32768)).ToArray();
        var loudness = new MusicLoudness(SampleRate, 2);
        loudness.AddPcm16(MemoryMarshal.AsBytes(pcm16.AsSpan()));

        var chunked = new MusicLoudness(SampleRate, 2);
        chunked.AddFloatPcm(MemoryMarshal.AsBytes(audio.AsSpan(0, 32768)));
        chunked.AddFloatPcm(MemoryMarshal.AsBytes(audio.AsSpan(32768)));

        Assert.AreEqual(loudness.GetGain(), chunked.GetGain(), 0.0002f);
    }

    private static float Measure(float[] samples)
    {
        var loudness = new MusicLoudness(SampleRate, 2);
        loudness.AddFloatPcm(MemoryMarshal.AsBytes(samples.AsSpan()));

        return loudness.GetGain();
    }

    private static float[] Tone(float amplitude)
    {
        var samples = new float[SampleRate * 4];
        for (var i = 0; i < samples.Length; i += 2)
            samples[i] = samples[i + 1] = amplitude * MathF.Sin(2 * MathF.PI * 1000 * (i / 2) / SampleRate);

        return samples;
    }
}
