using NFMWorld.DriverInterface;

namespace NFMWorld.Audio.Voice;

public static class VoiceCaptureFactory
{
    public static IVoiceCapture Create()
    {
#if NFMW_PREVIEW

        return new NullVoiceCapture();
#elif WEB_AUDIO

        return new BrowserVoiceCapture();
#else

        return new NFMWorld.Platform.SDL3.SdlVoiceCapture();
#endif
    }
}
