using Concentus.Enums;
using Concentus.Structs;
using OpusApplicationManaged = Concentus.Enums.OpusApplication;

namespace NFMWorld.Audio.Voice;

/// <summary>
/// Voice Opus codec: native libopus via Opus.Net (uwx/Opus.net, per-RID binaries incl.
/// browser-wasm static archive) when it loads, managed Concentus otherwise. The music
/// track encoder stays on Concentus - it needs the Ogg muxer, this is the realtime path.
/// Native state is not thread-safe; each instance is used from one thread only.
/// </summary>
public sealed class VoiceOpusEncoder : IDisposable
{
    private global::Opus.Encoder? _native;
    private OpusEncoder? _managed;

    private VoiceOpusEncoder()
    {
    }

    public bool IsNative => _native is not null;

    public static VoiceOpusEncoder Create()
    {
        var encoder = new VoiceOpusEncoder();

        try
        {
            var native = new global::Opus.Encoder(48000, 1, global::Opus.OpusApplication.Voip);
            native.SetBitrate(24000);
            encoder._native = native;

            return encoder;
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or BadImageFormatException
            or EntryPointNotFoundException
            or TypeInitializationException
            or global::Opus.OpusException)
        {
            // No usable native libopus on this platform/build: managed fallback below.
        }

#pragma warning disable CS0618
        encoder._managed = new OpusEncoder(48000, 1, OpusApplicationManaged.OPUS_APPLICATION_VOIP);
#pragma warning restore CS0618
        encoder._managed.Bitrate = 24000;

        return encoder;
    }

    public int Encode(ReadOnlySpan<short> pcm, int frameSize, Span<byte> output, int maxBytes)
    {
        if (_native is not null)
            return _native.Encode(pcm[..frameSize], output[..maxBytes]);

        return _managed!.Encode(pcm, frameSize, output, maxBytes);
    }

    public void Dispose()
    {
        _native?.Dispose();
        _native = null;
        _managed?.Dispose();
        _managed = null;
    }
}

public sealed class VoiceOpusDecoder : IDisposable
{
    private global::Opus.Decoder? _native;
    private OpusDecoder? _managed;

    private VoiceOpusDecoder()
    {
    }

    public bool IsNative => _native is not null;

    public static VoiceOpusDecoder Create()
    {
        var decoder = new VoiceOpusDecoder();

        try
        {
            decoder._native = new global::Opus.Decoder(48000, 1);

            return decoder;
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or BadImageFormatException
            or EntryPointNotFoundException
            or TypeInitializationException
            or global::Opus.OpusException)
        {
        }

#pragma warning disable CS0618
        decoder._managed = new OpusDecoder(48000, 1);
#pragma warning restore CS0618

        return decoder;
    }

    /// <returns>Samples decoded per channel; an empty packet is packet-loss concealment.</returns>
    public int Decode(ReadOnlySpan<byte> packet, Span<short> pcm, int frameSize, bool fec)
    {
        if (_native is not null)
            return _native.Decode(packet, pcm[..frameSize], fec);

        return _managed!.Decode(packet, pcm, frameSize, fec);
    }

    public void Dispose()
    {
        _native?.Dispose();
        _native = null;
        _managed?.Dispose();
        _managed = null;
    }
}
