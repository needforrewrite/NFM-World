using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace NFMWorldLibrary.Util;

public enum FrameProfilePhase
{
    Frame,
    Input,
    UiUpdate,
    Simulation,
    AsyncWork,
    Scene,
    UiRender,
    ShapeFlush,
    ImGui,
    Submit,
    Present,
    Ai,
    Physics,
    Layout,
    PostLayout,
    UiPaint,
    ScenePrepare,
    ShadowCollect,
    ShadowFlush,
    MainCollect,
    MainFlush,
    MeshMainSubmit,
    ShadowBindings,
    ThumbnailBake,
    RewardPreview
}

// Main-thread CPU timings. Nested phases are inclusive and must not be added together.
public static class FrameProfile
{
    private const int PhaseCount = (int)FrameProfilePhase.RewardPreview + 1;
    private static long[,]? _samples;
    private static long[,]? _allocationSamples;
    private static int[,]? _calls;
    private static readonly long[] Current = new long[PhaseCount];
    private static readonly long[] Allocations = new long[PhaseCount];
    private static readonly int[] Calls = new int[PhaseCount];
    private static int _frames;
    private static int _generation;
    private static long _frameStart;
    private static long _allocationStart;
    private static long _allocated;
    private static bool _inFrame;
    public static bool Enabled { get; private set; }

    public static void Start(int frames = 600)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, 10000);
        _samples = new long[frames, PhaseCount];
        _calls = new int[frames, PhaseCount];
        _allocationSamples = new long[frames, PhaseCount];
        _frames = 0;
        _allocated = 0;
        _inFrame = false;
        _generation++;
        Enabled = true;
    }

    public static void BeginFrame()
    {
        if (!Enabled)
            return;
        Array.Clear(Current);
        Array.Clear(Calls);
        Array.Clear(Allocations);
        _inFrame = true;
        _allocationStart = GC.GetAllocatedBytesForCurrentThread();
        _frameStart = Stopwatch.GetTimestamp();
    }

    public static void EndFrame()
    {
        if (!_inFrame)
            return;
        Current[(int)FrameProfilePhase.Frame] = Stopwatch.GetTimestamp() - _frameStart;
        Calls[(int)FrameProfilePhase.Frame] = 1;
        Allocations[(int)FrameProfilePhase.Frame] = GC.GetAllocatedBytesForCurrentThread() - _allocationStart;
        _allocated += Allocations[(int)FrameProfilePhase.Frame];

        for (var i = 0; i < PhaseCount; i++)
        {
            _samples![_frames, i] = Current[i];
            _calls![_frames, i] = Calls[i];
            _allocationSamples![_frames, i] = Allocations[i];
        }

        _frames++;
        _inFrame = false;
        if (_frames == _samples!.GetLength(0))
            Enabled = false;
    }

    public static Scope Measure(FrameProfilePhase phase) => new(phase);

    public readonly struct Scope : IDisposable
    {
        private readonly FrameProfilePhase _phase;
        private readonly long _start;
        private readonly int _capture;
        private readonly bool _active;
        private readonly long _allocation;

        internal Scope(FrameProfilePhase phase)
        {
            _phase = phase;
            _capture = _generation;
            _active = _inFrame;
            _start = _active ? Stopwatch.GetTimestamp() : 0;
            _allocation = _active ? GC.GetAllocatedBytesForCurrentThread() : 0;
        }

        public void Dispose()
        {
            if (!_active || !_inFrame || _capture != _generation)
                return;
            var index = (int)_phase;
            Current[index] += Stopwatch.GetTimestamp() - _start;
            Calls[index]++;
            Allocations[index] += GC.GetAllocatedBytesForCurrentThread() - _allocation;
        }
    }

    public static string Report()
    {
        var result = new StringBuilder();
        result.Append(
            CultureInfo.InvariantCulture,
            $"frames={_frames},capturing={Enabled},allocated_bytes_per_frame={(_frames == 0 ? 0 : _allocated / _frames)}\n"
        );
        result.AppendLine("phase,calls,mean_ms_per_frame,min_ms,p50_ms,p95_ms,max_ms,allocated_bytes_per_frame");

        if (_frames == 0)
            return result.ToString();
        var values = new double[_frames];

        for (var phase = 0; phase < PhaseCount; phase++)
        {
            long calls = 0;
            long allocated = 0;
            double sum = 0;

            for (var frame = 0; frame < _frames; frame++)
            {
                values[frame] = _samples![frame, phase] * (1000d / Stopwatch.Frequency);
                sum += values[frame];
                calls += _calls![frame, phase];
                allocated += _allocationSamples![frame, phase];
            }

            Array.Sort(values);
            result.Append(
                CultureInfo.InvariantCulture,
                $"{(FrameProfilePhase)phase},{calls},{sum / _frames:F4},{values[0]:F4},{values[(_frames - 1) / 2]:F4},{values[(int)((_frames - 1) * 0.95)]:F4},{values[^1]:F4},{allocated / _frames}\n"
            );
        }

        return result.ToString();
    }
}
