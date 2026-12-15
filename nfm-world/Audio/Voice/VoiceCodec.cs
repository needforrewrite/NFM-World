using System.Runtime.InteropServices;
using Concentus.Enums;
using Concentus.Structs;

namespace NFMWorld.Audio.Voice;

/// <summary>
/// Voice Opus codec: native libopus (the `libopus` package's per-RID binaries) when it
/// loads, managed Concentus otherwise (browser-wasm has no native archive). The music
/// track encoder stays on Concentus - it needs the Ogg muxer, this is the realtime path.
/// </summary>
public sealed unsafe class VoiceOpusEncoder : IDisposable
{
    private const int ApplicationVoip = 2048;
    private const int SetBitrateRequest = 4002;

    private IntPtr _native;
    private OpusEncoder? _managed;

    private VoiceOpusEncoder()
    {
    }

    public bool IsNative => _native != IntPtr.Zero;

    public static VoiceOpusEncoder Create()
    {
        var encoder = new VoiceOpusEncoder();

        try
        {
            var state = NativeOpus.opus_encoder_create(48000, 1, ApplicationVoip, out var error);

            if (state != IntPtr.Zero && error == 0)
            {
                NativeOpus.opus_encoder_ctl(state, SetBitrateRequest, 24000);
                encoder._native = state;

                return encoder;
            }

            if (state != IntPtr.Zero)
                NativeOpus.opus_encoder_destroy(state);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            // No usable native libopus on this platform/build: managed fallback below.
        }

#pragma warning disable CS0618
        encoder._managed = new OpusEncoder(48000, 1, OpusApplication.OPUS_APPLICATION_VOIP);
#pragma warning restore CS0618
        encoder._managed.Bitrate = 24000;

        return encoder;
    }

    public int Encode(ReadOnlySpan<short> pcm, int frameSize, Span<byte> output, int maxBytes)
    {
        if (_native != IntPtr.Zero)
        {
            fixed (short* inPtr = pcm)

            fixed (byte* outPtr = output)
            {
                return NativeOpus.opus_encode(_native, inPtr, frameSize, outPtr, maxBytes);
            }
        }

        return _managed!.Encode(pcm, frameSize, output, maxBytes);
    }

    public void Dispose()
    {
        if (_native != IntPtr.Zero)
        {
            NativeOpus.opus_encoder_destroy(_native);
            _native = IntPtr.Zero;
        }

        _managed?.Dispose();
        _managed = null;
    }
}

public sealed unsafe class VoiceOpusDecoder : IDisposable
{
    private IntPtr _native;
    private OpusDecoder? _managed;

    private VoiceOpusDecoder()
    {
    }

    public bool IsNative => _native != IntPtr.Zero;

    public static VoiceOpusDecoder Create()
    {
        var decoder = new VoiceOpusDecoder();

        try
        {
            var state = NativeOpus.opus_decoder_create(48000, 1, out var error);

            if (state != IntPtr.Zero && error == 0)
            {
                decoder._native = state;

                return decoder;
            }

            if (state != IntPtr.Zero)
                NativeOpus.opus_decoder_destroy(state);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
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
        if (_native != IntPtr.Zero)
        {
            fixed (byte* inPtr = packet)

            fixed (short* outPtr = pcm)
            {
                return NativeOpus.opus_decode(
                    _native,
                    packet.IsEmpty ? null : inPtr,
                    packet.Length,
                    outPtr,
                    frameSize,
                    fec ? 1 : 0
                );
            }
        }

        return _managed!.Decode(packet, pcm, frameSize, fec);
    }

    public void Dispose()
    {
        if (_native != IntPtr.Zero)
        {
            NativeOpus.opus_decoder_destroy(_native);
            _native = IntPtr.Zero;
        }

        _managed?.Dispose();
        _managed = null;
    }
}

internal static unsafe class NativeOpus
{
    static NativeOpus()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(NativeOpus).Assembly, ResolveOpus);
        }
        catch (InvalidOperationException)
        {
            // Another resolver owns this assembly; default probing still applies.
        }
    }

    // The libopus package copies binaries into runtimes/{rid}/native (or flat beside the
    // exe for RID publishes), which default probing does not reach for Content assets.
    private static IntPtr ResolveOpus(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != "opus")
            return IntPtr.Zero;
        var names = OperatingSystem.IsWindows()
            ? new[] { "opus.dll", "libopus.dll" }
            : OperatingSystem.IsMacOS()
                ? new[] { "libopus.dylib", "opus.dylib" }
                : new[] { "libopus.so", "opus.so" };
        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            _ => "x64"
        };
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var rids = OperatingSystem.IsLinux()
            ? new[] { $"linux-{arch}", $"linux-musl-{arch}" }
            : new[] { $"{os}-{arch}" };
        var root = AppContext.BaseDirectory;

        foreach (var name in names)
        {
            if (NativeLibrary.TryLoad(Path.Combine(root, name), out var handle))
                return handle;

            foreach (var rid in rids)
            {
                if (NativeLibrary.TryLoad(Path.Combine(root, "runtimes", rid, "native", name), out handle))
                    return handle;
            }
        }

        return IntPtr.Zero;
    }

    [DllImport("opus", EntryPoint = "opus_encoder_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr opus_encoder_create(int samplingRate, int channels, int application, out int error);

    [DllImport("opus", EntryPoint = "opus_encode", CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_encode(IntPtr state, short* pcm, int frameSize, byte* data, int maxDataBytes);

    [DllImport("opus", EntryPoint = "opus_encoder_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void opus_encoder_destroy(IntPtr state);

    [DllImport("opus", EntryPoint = "opus_decoder_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr opus_decoder_create(int samplingRate, int channels, out int error);

    [DllImport("opus", EntryPoint = "opus_decode", CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_decode(IntPtr state, byte* data, int len, short* pcm, int frameSize, int fec);

    [DllImport("opus", EntryPoint = "opus_decoder_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void opus_decoder_destroy(IntPtr state);

    // Variadic in C; called here with a single int argument (OPUS_SET_BITRATE_REQUEST).
    [DllImport("opus", EntryPoint = "opus_encoder_ctl", CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_encoder_ctl(IntPtr state, int request, int value);
}
