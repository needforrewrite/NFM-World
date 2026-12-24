using NFMWorld.DriverInterface;
#if WEB_AUDIO
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
#endif

namespace NFMWorld.Audio.Voice;

#if WEB_AUDIO
[SupportedOSPlatform("browser")]
public sealed partial class BrowserVoiceCapture : IVoiceCapture
{
    private const string Module = "voice.js";
    private readonly PcmRingBuffer _ring = new();
    private static string[] _devices = ["Default microphone"];
    private static readonly HashSet<BrowserVoiceCapture> Active = [];
    private static int _jsRefCount;

    [JSImport("startCapture", Module)]
    private static partial System.Threading.Tasks.Task<bool> StartCaptureJs(string deviceName);

    [JSImport("stopCapture", Module)]
    private static partial void StopCaptureJs();

    [JSImport("enumerateDevices", Module)]
    private static partial void EnumerateDevicesJs();

    private static bool _enumerationRequested;

    public static void SetDevices(string[] devices)
    {
        var distinct = devices.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length > 0)
            _devices = distinct;
    }

    public static void EnqueueFloats(float[] samples)
    {
        foreach (var capture in Active)
            capture._ring.WriteFloats(samples);
    }

    public string[] Devices()
    {
        if (!_enumerationRequested)
        {
            _enumerationRequested = true;

            try
            {
                EnumerateDevicesJs();
            }
            catch (Exception)
            {
                // JS module not imported (preview head) - cached list stands.
            }
        }

        return _devices.Contains("Default microphone") ? _devices : ["Default microphone", .. _devices];
    }

    public bool Start(string deviceName)
    {
        Active.Add(this);

        if (++_jsRefCount > 1)
            return true;
        _ = StartCaptureJs(deviceName).ContinueWith(
            t =>
            {
                if (t.Status != System.Threading.Tasks.TaskStatus.RanToCompletion || !t.Result)
                    NFMWorldLibrary.Logging.Warning("[Voice] Browser microphone capture failed to start");
            },
            System.Threading.Tasks.TaskScheduler.Default
        );

        return true;
    }

    public void Stop()
    {
        Active.Remove(this);

        if (--_jsRefCount <= 0)
        {
            _jsRefCount = 0;
            StopCaptureJs();
        }
    }

    public bool TryReadFrame(short[] samples960) => _ring.TryReadFrame(samples960);
}
#else
public sealed class BrowserVoiceCapture : IVoiceCapture
{
    public static void EnqueueFloats(float[] samples)
    {
    }

    public static void SetDevices(string[] devices)
    {
    }

    public string[] Devices() => ["Default microphone"];
    public bool Start(string deviceName) => false;

    public void Stop()
    {
    }

    public bool TryReadFrame(short[] samples960) => false;
}
#endif
