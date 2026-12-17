namespace NFMWorld.Audio.Voice;

/// <summary>
/// Settings microphone test: captures, processes (gain/RNNoise), encodes and plays the
/// result back locally. Runs its own decode thread (inline per heartbeat on browser, which has no threads); a render heartbeat (SettingsView)
/// auto-stops it when the settings screen goes away, so the mic never stays live unseen.
/// </summary>
public static class MicLoopback
{
    private static readonly Lock Gate = new();
    private static VoiceProcessor? _processor;
    private static VoiceOpusDecoder? _decoder;
    private static IVoiceClip? _clip;
    private static Thread? _thread;
    private static volatile bool _running;
    private static long _heartbeatMs;
    private static bool UseThread => !OperatingSystem.IsBrowser();

    public static bool IsRunning
    {
        get { lock (Gate) return _running; }
    }

    public static void Heartbeat()
    {
        if (UseThread)
        {
            _heartbeatMs = System.Environment.TickCount64;

            return;
        }

        var now = System.Environment.TickCount64;

        lock (Gate)
        {
            if (!_running)
                return;

            if (now - _heartbeatMs > 1500)
            {
                _running = false;
                CleanupLocked();

                return;
            }

            _heartbeatMs = now;
        }

        Step();
    }

    public static bool Start()
    {
        lock (Gate)
        {
            if (_running)
                return true;
            _clip = VoiceService.CreateClip(Guid.Empty);
            _processor = new VoiceProcessor(VoiceCaptureFactory.Create()) { ForceOpen = true };
            _processor.Start();

            if (!_processor.CaptureStarted)
            {
                CleanupLocked();

                return false;
            }

            _decoder = VoiceOpusDecoder.Create();
            _heartbeatMs = System.Environment.TickCount64;
            _running = true;

            if (UseThread)
            {
                _thread = new Thread(Loop) { Name = "MicLoopback", IsBackground = true };
                _thread.Start();
            }

            return true;
        }
    }

    public static void Stop()
    {
        Thread? thread;

        lock (Gate)
        {
            _running = false;
            thread = _thread;
            if (!UseThread)
                CleanupLocked();
        }

        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(500);
    }

    private static void Loop()
    {
        while (_running)
        {
            if (System.Environment.TickCount64 - _heartbeatMs > 1500)
                break;
            if (!Step())
                Thread.Sleep(10);
        }

        lock (Gate)
        {
            _running = false;
            CleanupLocked();
            _thread = null;
        }
    }

    private static bool Step()
    {
        var drained = false;

        while (_processor is not null && _processor.TryDequeue(out var frame))
        {
            drained = true;
            var pcm = new short[VoiceProcessor.FrameSamples];

            try
            {
                _decoder?.Decode(frame.Opus.AsSpan(), pcm.AsSpan(), VoiceProcessor.FrameSamples, false);
            }
            catch (Exception)
            {
                Array.Clear(pcm);
            }

            _clip?.Submit(pcm);
        }

        _clip?.Tick();
        _clip?.SetPosition(null, 0.9f);

        return drained;
    }

    private static void CleanupLocked()
    {
        _processor?.Dispose();
        _processor = null;
        _decoder?.Dispose();
        _decoder = null;
        _clip?.Dispose();
        _clip = null;
    }
}
