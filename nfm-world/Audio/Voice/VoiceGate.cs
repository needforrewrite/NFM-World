namespace NFMWorld.Audio.Voice;

public enum VoiceActivationMode
{
    PushToTalk = 0,
    VoiceActivity = 1,
    AlwaysOpen = 2
}

/// <summary>Pure gate state for one activation mode; unit-tested without audio devices.</summary>
public sealed class VoiceGate
{
    public const int FrameSamples = 960;

    public int HangoverFrames;
    public int TailFrames;
    public short[]? PreRoll;
    public bool HasPreRoll;

    public static float RmsSamples(ReadOnlySpan<short> frame)
    {
        if (frame.IsEmpty)
            return 0;
        double sum = 0;

        foreach (var s in frame)
        {
            var v = s / 32768.0;
            sum += v * v;
        }

        return (float)Math.Sqrt(sum / frame.Length);
    }

    /// <returns>Number of frames to encode now (0, 1, or 2 when a pre-roll lands first).</returns>
    public int Decide(VoiceActivationMode mode, bool pttHeld, float rms, float threshold, short[] currentFrame)
    {
        switch (mode)
        {
            case VoiceActivationMode.AlwaysOpen:

                return 1;
            case VoiceActivationMode.PushToTalk:
                if (pttHeld)
                    TailFrames = 2;
                var tx = pttHeld || TailFrames > 0;
                if (!pttHeld && TailFrames > 0)
                    TailFrames--;

                return tx ? 1 : 0;
            default:
                if (rms >= threshold)
                    HangoverFrames = 8;
                var open = HangoverFrames > 0;
                if (HangoverFrames > 0)
                    HangoverFrames--;

                if (!open)
                {
                    PreRoll ??= new short[FrameSamples];
                    Array.Copy(currentFrame, PreRoll, FrameSamples);
                    HasPreRoll = true;

                    return 0;
                }

                var count = HasPreRoll ? 2 : 1;
                HasPreRoll = false;

                return count;
        }
    }
}
