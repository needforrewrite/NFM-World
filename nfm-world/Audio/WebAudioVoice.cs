#if WEB_AUDIO
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace NFMWorld.Audio;

[SupportedOSPlatform("browser")]
public static partial class WebAudioBackend
{
    private const string VoiceModule = "audio.js";

    [JSImport("startVoiceFrame", VoiceModule)]
    internal static partial void StartVoiceFrame(int voiceId, byte[] pcmInt16Le, double delaySeconds);

    [JSImport("setVoicePosition", VoiceModule)]
    internal static partial void SetVoicePosition(int voiceId, double x, double y, double z, double gain);

    [JSImport("setVoiceGain", VoiceModule)]
    internal static partial void SetVoiceGain(int voiceId, double gain);

    [JSImport("stopVoice", VoiceModule)]
    internal static partial void StopVoice(int voiceId);
}
#else
namespace NFMWorld.Audio;

public static partial class WebAudioBackend
{
    internal static void StartVoiceFrame(int voiceId, byte[] pcmInt16Le, double delaySeconds)
    {
    }

    internal static void SetVoicePosition(int voiceId, double x, double y, double z, double gain)
    {
    }

    internal static void SetVoiceGain(int voiceId, double gain)
    {
    }

    internal static void StopVoice(int voiceId)
    {
    }
}
#endif
