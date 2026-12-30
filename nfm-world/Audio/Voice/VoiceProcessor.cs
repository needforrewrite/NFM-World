using System.Collections.Concurrent;
using NFMWorld.DriverInterface;
using NFMWorld.UI;
using Rnnoise;

namespace NFMWorld.Audio.Voice;

/// <summary>Capture thread: gain, RNNoise, activation gate, Opus encode. Never touches a transport.</summary>
public sealed class VoiceProcessor : IDisposable
{
    public const int FrameSamples = 960;
    public const int SampleRate = 48000;

    private readonly IVoiceCapture _capture;
    private readonly VoiceGate _gate = new();
    private readonly ConcurrentQueue<(ushort Sequence, byte[] Opus)> _outgoing = new();
    private readonly float[] _floatFrame = new float[FrameSamples];
    private Thread? _thread;
    private bool _started;
    private readonly short[] _inlineFrame = new short[FrameSamples];
    private VoiceOpusEncoder? _encoder;
    private Denoiser? _denoiser;
    private bool _denoiseUnavailable;
    private ushort _sequence;
    private readonly short[] _preRollFrame = new short[FrameSamples];
    private ushort _preRollSequence;
    private bool _hasPreRoll;
    private volatile bool _running;
    private volatile bool _pushToTalkHeld;
    private volatile bool _forceOpen;
    private volatile bool _serverMuted;

    public VoiceProcessor(IVoiceCapture capture)
    {
        _capture = capture;
    }

    public bool PushToTalkHeld
    {
        get => _pushToTalkHeld;
        set => _pushToTalkHeld = value;
    }

    public bool ServerMuted
    {
        get => _serverMuted;
        set => _serverMuted = value;
    }

    /// <summary>Mic-test mode: encode every frame regardless of activation mode, enabled gate or server mute.</summary>
    public bool ForceOpen
    {
        get => _forceOpen;
        set => _forceOpen = value;
    }

    public bool CaptureStarted { get; private set; }

    public static VoiceOpusEncoder CreateEncoder() => VoiceOpusEncoder.Create();

    public static float Rms(ReadOnlySpan<short> frame) => VoiceGate.RmsSamples(frame);

    // Wasm has no threads (Thread.Start throws PlatformNotSupportedException); there capture
    // arrives via JS on the main thread, so frames are processed inline from Pump/TryDequeue.
    private static bool UseThread => !OperatingSystem.IsBrowser();

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        _encoder = CreateEncoder();
        CaptureStarted = _capture.Start(SettingsMenu.VoiceDevice);
        if (!CaptureStarted)
            NFMWorldLibrary.Logging.Warning("[Voice] Microphone capture did not start; voice transmit disabled");
        _running = true;

        if (UseThread)
        {
            _thread = new Thread(Run) { Name = "VoiceProcessor", IsBackground = true };
            _thread.Start();
        }
    }

    public void Pump()
    {
        if (UseThread || !_running)
            return;
        while (_capture.TryReadFrame(_inlineFrame))
            ProcessFrame(_inlineFrame);
    }

    public bool TryDequeue(out (ushort Sequence, byte[] Opus) frame)
    {
        Pump();

        return _outgoing.TryDequeue(out frame);
    }

    public string[] CaptureDevices() => _capture.Devices();

    public void Dispose()
    {
        _running = false;
        _started = false;
        _thread?.Join(500);
        _thread = null;
        _denoiser?.Dispose();
        _denoiser = null;
        _encoder?.Dispose();
        _encoder = null;
        _capture.Stop();
        if (_capture is IDisposable disposable)
            disposable.Dispose();
    }

    private void Run()
    {
        var frame = new short[FrameSamples];

        while (_running)
        {
            if (!_capture.TryReadFrame(frame))
            {
                Thread.Sleep(5);

                continue;
            }

            ProcessFrame(frame);
        }
    }

    private void ProcessFrame(short[] frame)
    {
        // Sequence space is capture time, not transmitted frames: it advances for
        // every captured frame even while the gate is closed, so the receiver's
        // PLC-advanced playhead stays aligned with what we send after a pause.
        var sequence = _sequence++;

        if (!_forceOpen && (!SettingsMenu.VoiceEnabled || _serverMuted))
        {
            _gate.HangoverFrames = 0;
            _gate.TailFrames = 0;
            _gate.HasPreRoll = false;
            _hasPreRoll = false;

            return;
        }

        var gain = SettingsMenu.VoiceGain;

        if (Math.Abs(gain - 1f) > 0.001f)
        {
            for (var i = 0; i < frame.Length; i++)
                frame[i] = (short)Math.Clamp(frame[i] * gain, short.MinValue, short.MaxValue);
        }

        var denoise = SettingsMenu.VoiceDenoise
                      && !_denoiseUnavailable
                      && (_forceOpen
                          || SettingsMenu.VoiceMode != VoiceActivationMode.PushToTalk
                          || _pushToTalkHeld
                          || _gate.TailFrames > 0);
        if (denoise)
            Denoise(frame);
        var rms = Rms(frame);
        var toEncode = _forceOpen ? 1 : _gate.Decide(
            SettingsMenu.VoiceMode,
            _pushToTalkHeld,
            rms,
            SettingsMenu.VoiceVadThreshold,
            frame
        );
        if (toEncode == 2 && _hasPreRoll)
            EncodeAndEnqueue(_preRollFrame, _preRollSequence);
        if (toEncode >= 1)
            EncodeAndEnqueue(frame, sequence);

        if (toEncode == 0)
        {
            Array.Copy(frame, _preRollFrame, FrameSamples);
            _preRollSequence = sequence;
            _hasPreRoll = true;
        }
    }

    private void Denoise(short[] frame)
    {
        try
        {
            _denoiser ??= new Denoiser();
            var half = Denoiser.FrameSize;

            if (half <= 0 || half * 2 != FrameSamples)
            {
                _denoiseUnavailable = true;

                return;
            }

            for (var i = 0; i < FrameSamples; i++)
                _floatFrame[i] = frame[i] / 32768f;
            _denoiser.ProcessFrameInPlace(_floatFrame.AsSpan(0, half));
            _denoiser.ProcessFrameInPlace(_floatFrame.AsSpan(half, half));

            for (var i = 0; i < FrameSamples; i++)
            {
                var clamped = Math.Clamp(_floatFrame[i], -1f, 1f);
                frame[i] = (short)(clamped * 32767f);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or InvalidOperationException or BadImageFormatException)
        {
            _denoiseUnavailable = true;
            NFMWorldLibrary.Logging.Warning($"[Voice] RNNoise unavailable, continuing without denoise: {ex.Message}");
        }
    }

    private void EncodeAndEnqueue(short[] pcm, ushort sequence)
    {
        Span<byte> buffer = stackalloc byte[512];
        var length = _encoder!.Encode(pcm.AsSpan(0, FrameSamples), FrameSamples, buffer, 512);

        if (length <= 0)
            return;
        _outgoing.Enqueue((sequence, buffer[..length].ToArray()));
    }
}
