namespace NFMWorld.Audio.Voice;

public readonly record struct JitterPop(byte[]? Opus, bool IsPlc);

/// <summary>Per-speaker sequencing: drops late/duplicate frames, yields PLC for gaps, resyncs after 3.</summary>
public sealed class VoiceJitterBuffer
{
    private readonly Dictionary<ushort, byte[]> _frames = [];
    private ushort _nextSeq;
    private bool _hasNext;
    private long _nextPlayMs;
    private long _firstArrivalMs;
    private bool _primed;
    private int _missingStreak;

    public const int FrameMs = 20;
    public const int LateDropMs = 200;

    public void Push(ushort seq, byte[] opus, long nowMs)
    {
        if (!_hasNext)
        {
            _nextSeq = seq;
            _hasNext = true;
            _nextPlayMs = nowMs + 60;
            _firstArrivalMs = nowMs;
        }

        var ahead = (short)(seq - _nextSeq);

        if (ahead < 0)
        {
            // Behind the playhead with an empty buffer: the sender resumed behind our
            // PLC-advanced expectation (or restarted). Resync to it rather than dropping
            // every following frame forever - both sides advance at the same rate, so
            // the gap would never close on its own.
            if (_frames.Count == 0)
            {
                _nextSeq = seq;
                _nextPlayMs = nowMs + 60;
                _firstArrivalMs = nowMs;
                _primed = false;
                _missingStreak = 0;
                _frames[seq] = opus;
            }

            return;
        }

        if (_frames.ContainsKey(seq))
            return;
        var expectedMs = _nextPlayMs + ahead * FrameMs;

        if (nowMs > expectedMs + LateDropMs)
        {
            if (_frames.Count == 0)
            {
                // Nothing queued to protect: resync the playhead to this frame.
                _nextSeq = seq;
                _nextPlayMs = nowMs + 60;
                _firstArrivalMs = nowMs;
                _primed = false;
                _missingStreak = 0;
                _frames[seq] = opus;
            }

            return;
        }

        _frames[seq] = opus;
    }

    public bool TryPop(long nowMs, out JitterPop pop)
    {
        pop = default;

        if (!_hasNext)
            return false;

        if (!_primed)
        {
            if (_frames.Count >= 3 || nowMs - _firstArrivalMs >= 60)
                _primed = true;
            else
                return false;
        }

        if (nowMs < _nextPlayMs)
            return false;

        if (_frames.TryGetValue(_nextSeq, out var opus))
        {
            _frames.Remove(_nextSeq);
            _nextSeq = unchecked((ushort)(_nextSeq + 1));
            _nextPlayMs += FrameMs;
            _missingStreak = 0;
            pop = new JitterPop(opus, false);

            return true;
        }

        // Nothing buffered ahead: stall instead of advancing the playhead into the
        // void with PLC. Advancing here is what desyncs the sequence space when the
        // sender pauses (its sequence only counts transmitted frames).
        if (_frames.Count == 0)
            return false;

        _missingStreak++;

        if (_missingStreak > 3 && _frames.Count > 0)
        {
            var oldest = _frames.Keys.MinBy(seq => (short)(seq - _nextSeq));
            _nextSeq = oldest;
            _nextPlayMs = nowMs;
            _missingStreak = 0;

            return false;
        }

        _nextSeq = unchecked((ushort)(_nextSeq + 1));
        _nextPlayMs += FrameMs;
        pop = new JitterPop(null, true);

        return true;
    }
}
