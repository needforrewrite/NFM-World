namespace NFMWorld.DriverInterface;

/// <summary>Microphone capture producing 48 kHz mono 20 ms frames (960 samples).</summary>
public interface IVoiceCapture
{
    string[] Devices();
    bool Start(string deviceName);
    void Stop();
    bool TryReadFrame(short[] samples960);
}

/// <summary>Thread-safe PCM ring for capture callbacks; drop-oldest on overflow.</summary>
public sealed class PcmRingBuffer
{
    private readonly short[] _buffer;
    private readonly Lock _lock = new();
    private int _head;
    private int _count;

    public PcmRingBuffer(int capacitySamples = 48000)
    {
        _buffer = new short[capacitySamples];
    }

    public void Write(ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            foreach (var sample in samples)
            {
                _buffer[_head] = sample;
                AdvanceLocked();
            }
        }
    }

    public void WriteFloats(ReadOnlySpan<float> samples)
    {
        lock (_lock)
        {
            foreach (var sample in samples)
            {
                var v = Math.Clamp(sample, -1f, 1f);
                _buffer[_head] = (short)(v * 32767f);
                AdvanceLocked();
            }
        }
    }

    private void AdvanceLocked()
    {
        _head = (_head + 1) % _buffer.Length;
        if (_count < _buffer.Length)
            _count++;
    }

    public bool TryReadFrame(short[] destination960)
    {
        lock (_lock)
        {
            if (_count < destination960.Length)
                return false;
            var start = (_head - _count + _buffer.Length) % _buffer.Length;
            for (var i = 0; i < destination960.Length; i++)
                destination960[i] = _buffer[(start + i) % _buffer.Length];
            _count -= destination960.Length;

            return true;
        }
    }
}

/// <summary>No-op capture for builds with no microphone path (preview head, unsupported platforms).</summary>
public sealed class NullVoiceCapture : IVoiceCapture
{
    public string[] Devices() => ["Default microphone"];
    public bool Start(string deviceName) => false;

    public void Stop()
    {
    }

    public bool TryReadFrame(short[] samples960) => false;
}
