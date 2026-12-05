using System.Runtime.InteropServices;

namespace NFMWorld.Audio;

internal sealed class MusicLoudness
{
    private const double LoudnessOffset = 0.691;
    private static readonly double AbsoluteGate = Math.Pow(10, (-70 + LoudnessOffset) / 10);
    private static readonly double TargetEnergy = Math.Pow(10, (-15 + LoudnessOffset) / 10);
    private static readonly double PeakCeiling = Math.Pow(10, -2.0 / 20);
    private static readonly double MinGain = Math.Pow(10, -6.0 / 20);
    private static readonly double MaxBoost = Math.Pow(10, 12.0 / 20);

    private readonly int _framesPerStep;
    private readonly Channel[] _channels;
    private readonly List<double> _blocks = [];
    private readonly double[] _steps = new double[4];
    private int _stepIndex;
    private int _completedSteps;
    private int _stepFrames;
    private double _stepEnergy;
    private double _peak;

    public MusicLoudness(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        _framesPerStep = Math.Max(1, (sampleRate + 5) / 10);
        _channels = new Channel[channels];
        var (shelf, highPass) = KWeighting(Math.Max(4000, sampleRate));

        for (var i = 0; i < channels; i++)
        {
            double weight = channels switch
            {
                4 when i >= 2 => 1.41,
                5 when i >= 3 => 1.41,
                6 when i == 3 => 0,
                6 when i >= 4 => 1.41,
                _ => 1
            };
            _channels[i] = new Channel(shelf, highPass, weight);
        }
    }

    public void AddPcm16(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);

        for (var frame = 0; frame <= samples.Length - _channels.Length; frame += _channels.Length)
        {
            double energy = 0;
            for (var channel = 0; channel < _channels.Length; channel++)
                energy += SampleEnergy(samples[frame + channel] / 32768.0, channel);
            AddFrame(energy);
        }
    }

    public void AddFloatPcm(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, float>(pcm);

        for (var frame = 0; frame <= samples.Length - _channels.Length; frame += _channels.Length)
        {
            double energy = 0;

            for (var channel = 0; channel < _channels.Length; channel++)
            {
                var sample = samples[frame + channel];
                energy += SampleEnergy(float.IsFinite(sample) ? sample : 0, channel);
            }

            AddFrame(energy);
        }
    }

    private double SampleEnergy(double sample, int channel)
    {
        _peak = Math.Max(_peak, Math.Abs(sample));

        return _channels[channel].Measure(sample);
    }

    private void AddFrame(double energy)
    {
        _stepEnergy += energy;

        if (++_stepFrames != _framesPerStep)
            return;

        // Four 100 ms steps make a 400 ms block with 75% overlap.
        _steps[_stepIndex] = _stepEnergy;
        _stepIndex = (_stepIndex + 1) % _steps.Length;
        _stepEnergy = 0;
        _stepFrames = 0;
        _completedSteps++;

        if (_completedSteps < _steps.Length)
            return;

        double mean = (_steps[0] + _steps[1] + _steps[2] + _steps[3]) / (4 * _framesPerStep);
        if (mean > AbsoluteGate)
            _blocks.Add(mean);
    }

    public float GetGain()
    {
        if (_peak == 0)
            return 1f;

        var peakGain = PeakCeiling / _peak;
        double energy;

        if (_blocks.Count == 0)
        {
            if (_completedSteps >= _steps.Length)
                return (float)Math.Min(1, peakGain);
            energy = (_steps.Sum() + _stepEnergy) / (_completedSteps * _framesPerStep + _stepFrames);

            if (energy <= AbsoluteGate)
                return (float)Math.Min(1, peakGain);
        }
        else
        {
            double relativeGate = _blocks.Average() * 0.1;
            double gatedEnergy = 0;
            int gatedCount = 0;

            foreach (var block in _blocks)
            {
                if (block <= relativeGate)
                    continue;
                gatedEnergy += block;
                gatedCount++;
            }

            energy = gatedEnergy / gatedCount;
        }

        var loudnessGain = Math.Clamp(Math.Sqrt(TargetEnergy / energy), MinGain, MaxBoost);

        return (float)Math.Min(loudnessGain, peakGain);
    }

    // Sample-rate-adjusted BS.1770 K weighting.
    private static (Filter Shelf, Filter HighPass) KWeighting(int sampleRate)
    {
        const double shelfQ = 0.7071752369554196;
        var shelfGain = Math.Pow(10, 3.999843853973347 / 20);
        var intermediateGain = Math.Pow(shelfGain, 0.4996667741545416);
        var shelfK = Math.Tan(Math.PI * 1681.974450955533 / sampleRate);
        var shelfSquare = shelfK * shelfK;
        var shelfDamping = shelfK / shelfQ;
        var shelfScale = 1 + shelfDamping + shelfSquare;
        var shelf = new Filter(
            (shelfGain + intermediateGain * shelfDamping + shelfSquare) / shelfScale,
            2 * (shelfSquare - shelfGain) / shelfScale,
            (shelfGain - intermediateGain * shelfDamping + shelfSquare) / shelfScale,
            2 * (shelfSquare - 1) / shelfScale,
            (1 - shelfDamping + shelfSquare) / shelfScale
        );

        const double highPassQ = 0.5003270373238773;
        var highPassK = Math.Tan(Math.PI * 38.13547087602444 / sampleRate);
        var highPassSquare = highPassK * highPassK;
        var highPassDamping = highPassK / highPassQ;
        var highPassScale = 1 + highPassDamping + highPassSquare;
        var highPass = new Filter(
            1,
            -2,
            1,
            2 * (highPassSquare - 1) / highPassScale,
            (1 - highPassDamping + highPassSquare) / highPassScale
        );

        return (shelf, highPass);
    }

    private struct Filter(double b0, double b1, double b2, double a1, double a2)
    {
        private double _delay1;
        private double _delay2;

        public double Apply(double input)
        {
            var output = b0 * input + _delay1;
            _delay1 = b1 * input - a1 * output + _delay2;
            _delay2 = b2 * input - a2 * output;

            return output;
        }
    }

    private struct Channel(Filter shelf, Filter highPass, double weight)
    {
        public double Measure(double sample)
        {
            var weighted = highPass.Apply(shelf.Apply(sample));

            return weight * weighted * weighted;
        }
    }
}
