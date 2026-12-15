extern alias SDL3New;
using System.Runtime.InteropServices;
using NFMWorld.DriverInterface;
using SDL3New::SDL3;

namespace NFMWorld.Platform.SDL3;

/// <summary>Desktop microphone capture over SDL3 recording devices. Audio subsystem is inited lazily here, never at window creation.</summary>
public sealed class SdlVoiceCapture : IVoiceCapture, IDisposable
{
    private readonly PcmRingBuffer _ring = new();
    private SDL.SDL_AudioStreamCallback? _callback;
    private GCHandle _selfHandle;
    private IntPtr _stream;
    private bool _audioInited;
    private bool _started;

    public string[] Devices()
    {
        try
        {
            EnsureAudio();
            var ids = RecordingDeviceIds();

            if (ids.Length == 0)
                return ["Default microphone"];

            return ["Default microphone", .. DisplayNames(ids)];
        }
        catch (Exception ex)
        {
            NFMWorldLibrary.Logging.Warning($"[Voice] SDL recording device enumeration failed: {ex.Message}");

            return ["Default microphone"];
        }
    }

    public bool Start(string deviceName)
    {
        if (_started)
            return true;

        try
        {
            EnsureAudio();
            var ids = RecordingDeviceIds();
            // SDL_AUDIO_DEVICE_DEFAULT_RECORDING (0xFFFFFFFF is the default playback device:
            // opening it as a stream fires callbacks but never delivers capture data).
            var deviceId = 0xFFFFFFFEu;

            if (!string.IsNullOrEmpty(deviceName) && deviceName != "Default microphone")
            {
                var names = DisplayNames(ids);

                for (var i = 0; i < ids.Length; i++)
                {
                    if (names[i] == deviceName)
                    {
                        deviceId = ids[i];

                        break;
                    }
                }
            }

            var spec = new SDL.SDL_AudioSpec
            {
                format = SDL.SDL_AudioFormat.SDL_AUDIO_S16LE,
                channels = 1,
                freq = 48000
            };
            _callback = OnAudioAvailable;
            _selfHandle = GCHandle.Alloc(this);
            _stream = SDL.SDL_OpenAudioDeviceStream(deviceId, ref spec, _callback, GCHandle.ToIntPtr(_selfHandle));

            if (_stream == IntPtr.Zero)
            {
                NFMWorldLibrary.Logging.Warning($"[Voice] SDL_OpenAudioDeviceStream failed: {SDL.SDL_GetError()}");
                _selfHandle.Free();
                _callback = null;

                return false;
            }

            SDL.SDL_ResumeAudioStreamDevice(_stream);
            _started = true;

            return true;
        }
        catch (Exception ex)
        {
            NFMWorldLibrary.Logging.Warning($"[Voice] Capture start failed: {ex.Message}");

            return false;
        }
    }

    public void Stop()
    {
        if (_stream != IntPtr.Zero)
        {
            SDL.SDL_DestroyAudioStream(_stream);
            _stream = IntPtr.Zero;
        }

        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
        _callback = null;
        _started = false;

        if (_audioInited)
        {
            SDL.SDL_QuitSubSystem(SDL.SDL_InitFlags.SDL_INIT_AUDIO);
            _audioInited = false;
        }
    }

    public bool TryReadFrame(short[] samples960) => _ring.TryReadFrame(samples960);

    public void Dispose() => Stop();

    private void EnsureAudio()
    {
        if (_audioInited)
            return;

        if (!SDL.SDL_InitSubSystem(SDL.SDL_InitFlags.SDL_INIT_AUDIO))
            throw new InvalidOperationException($"SDL_InitSubSystem(AUDIO) failed: {SDL.SDL_GetError()}");
        _audioInited = true;
    }

    // Some drivers report identical names for distinct devices; number later duplicates
    // so the settings picker (and name-based matching in Start) can tell them apart.
    private static string[] DisplayNames(uint[] ids)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new string[ids.Length];

        for (var i = 0; i < ids.Length; i++)
        {
            var raw = SDL.SDL_GetAudioDeviceName(ids[i]);

            if (seen.TryGetValue(raw, out var count))
            {
                seen[raw] = count + 1;
                names[i] = raw + " (" + (count + 1) + ")";
            }
            else
            {
                seen[raw] = 1;
                names[i] = raw;
            }
        }

        return names;
    }

    private static uint[] RecordingDeviceIds()
    {
        var ptr = SDL.SDL_GetAudioRecordingDevices(out var count);

        if (ptr == IntPtr.Zero || count <= 0)
            return [];
        var bytes = new byte[count * 4];
        Marshal.Copy(ptr, bytes, 0, bytes.Length);
        SDL.SDL_free(ptr);
        var ids = new uint[count];
        for (var i = 0; i < count; i++)
            ids[i] = BitConverter.ToUInt32(bytes, i * 4);

        return ids;
    }

    private static void OnAudioAvailable(IntPtr userdata, IntPtr stream, int additionalAmount, int totalAmount)
    {
        try
        {
            var self = (SdlVoiceCapture)GCHandle.FromIntPtr(userdata).Target!;
            var available = SDL.SDL_GetAudioStreamAvailable(stream);

            if (available <= 0)
                return;
            var bytes = new byte[available];
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            int read;

            try
            {
                read = SDL.SDL_GetAudioStreamData(stream, handle.AddrOfPinnedObject(), available);
            }
            finally
            {
                handle.Free();
            }

            if (read <= 0)
                return;
            var samples = new short[read / 2];
            Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
            self._ring.Write(samples);
        }
        catch
        {
            // Callback thread must never throw into SDL.
        }
    }
}
