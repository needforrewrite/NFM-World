using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

// One instance per prediction race, accessed under the session lock. Times use the GM clock.
public sealed class CollisionReconciler
{
    public const int BufferMs = 180;
    private const int HistorySize = 128;
    private const int ReportAgeMs = 500;
    private const int SequenceWindow = 1024;
    private const int MaxPending = 256;

    private struct Sample
    {
        public long Time;
        public uint Tick;
        public CarFrame Frame;
    }

    private sealed class Player(Guid owner, double moment)
    {
        public readonly Guid Owner = owner;
        public double Moment = moment > 0 ? moment : 1;
        public readonly Sample[] History = new Sample[HistorySize];
        public bool Departed;
        public ulong Generation;
        public ulong Reset;
        public uint Latest;

        public bool Matches(ulong generation, ulong reset) => Generation == generation && Reset == reset;

        public ref Sample At(uint tick) => ref History[tick % HistorySize];

        public bool Has(uint tick) => At(tick).Time != 0 && At(tick).Tick == tick;

        public int Closest(long time)
        {
            var best = -1;
            long distance = CollisionLedger.ToleranceMs + 1;

            for (var i = 0; i < History.Length; ++i)
            {
                var t = History[i].Time;

                if (t == 0)
                    continue;
                var delta = Math.Abs(t - time);

                if (delta >= distance)
                    continue;
                distance = delta;
                best = i;
            }

            return best;
        }
    }

    private sealed class Sequences
    {
        public ulong Generation;
        public ulong Max;
        public readonly ulong[] Seen = new ulong[SequenceWindow];

        public bool Accept(ulong generation, ulong sequence)
        {
            if (Generation != generation)
            {
                Generation = generation;
                Max = 0;
                Array.Clear(Seen);
            }

            ref var previous = ref Seen[sequence % SequenceWindow];

            if (sequence == previous || (Max > sequence && Max - sequence >= SequenceWindow))
                return false;
            previous = sequence;
            Max = Math.Max(Max, sequence);

            return true;
        }
    }

    private readonly record struct Pending(C2S_CollisionReport Report, long Received);

    private readonly Dictionary<Guid, Player> _players = [];
    private readonly Dictionary<Guid, Sequences> _sequences = [];
    private readonly List<Pending> _pending = [];
    private readonly List<C2S_CollisionReport> _recent = [];
    private readonly List<C2S_CollisionReport> _unpaired = [];
    private ulong _nextId;
    public int PendingCount => _pending.Count;

    public void RegisterPlayer(Guid playerId, Guid ownerId, double moment = 0)
    {
        _players.Add(playerId, new Player(ownerId, moment));
        if (!_sequences.ContainsKey(ownerId))
            _sequences.Add(ownerId, new Sequences());
    }

    public void MarkDeparted(Guid playerId) => _players[playerId].Departed = true;

    /// <summary>The player drives another car now.</summary>
    public void SetMoment(Guid playerId, double moment) => _players[playerId].Moment = moment > 0 ? moment : 1;

    public void RecordState(
        Guid playerId,
        uint tick,
        long serverTimeMs,
        ulong senderGeneration,
        ulong senderReset,
        in CarFrame frame
    )
    {
        if (!_players.TryGetValue(playerId, out var player)
            || player.Departed
            || serverTimeMs <= 0
            || senderGeneration == 0
            || !Plausible(frame))
            return;

        if (!player.Matches(senderGeneration, senderReset))
        {
            if (player.Generation != 0
                && (senderGeneration == player.Generation
                    ? senderReset < player.Reset : unchecked((long)(senderGeneration - player.Generation)) < 0))
                return;
            Array.Clear(player.History);
            player.Generation = senderGeneration;
            player.Reset = senderReset;
            player.Latest = tick;
        }

        var delta = TickSequence.SignedDelta(tick, player.Latest);

        if (delta <= -HistorySize || player.Has(tick))
            return;
        if (delta > 0)
            player.Latest = tick;
        player.At(tick) = new Sample { Tick = tick, Time = serverTimeMs, Frame = frame };
    }

    private static bool Plausible(in CarFrame frame)
    {
        if (Math.Abs((double)frame.Speed) > 2000 || Math.Abs((double)frame.Power) > 1000 || frame.Damage < 0)
            return false;

        for (var i = 0; i < 4; ++i)
            if (Math.Abs((double)frame.WheelVelocities.Scx[i]) > 2000
                || Math.Abs((double)frame.WheelVelocities.Scy[i]) > 2000
                || Math.Abs((double)frame.WheelVelocities.Scz[i]) > 2000)
                return false;

        return true;
    }

    private static double DistanceSquared(in CarFrame a, in CarFrame b)
    {
        var x = (double)a.CarPosition.X - (double)b.CarPosition.X;
        var y = (double)a.CarPosition.Y - (double)b.CarPosition.Y;
        var z = (double)a.CarPosition.Z - (double)b.CarPosition.Z;

        return x * x + y * y + z * z;
    }

    private static bool MovingPlausibly(Player player, in Sample sample)
    {
        // Catch-up ticks can share a wall-clock timestamp. Bound travel per simulation tick.
        for (uint gap = 1; gap <= 3; gap++)
        {
            var previous = unchecked(sample.Tick - gap);

            if (player.Has(previous))
                return DistanceSquared(sample.Frame, player.At(previous).Frame) <= 400d * gap * 400 * gap;
        }

        return true;
    }

    private bool Validate(in C2S_CollisionReport report, out int aligned)
    {
        aligned = -1;
        var self = _players[report.PlayerId];
        var other = _players[report.OtherId];

        if (self.Departed
            || other.Departed
            || !self.Matches(report.Generation, report.Reset)
            || !other.Matches(report.OtherGeneration, report.OtherReset)
            || !self.Has(report.Tick)
            || !other.Has(report.OtherTick))
            return false;

        ref var anchor = ref self.At(report.Tick);
        var seenAge = anchor.Time - other.At(report.OtherTick).Time;

        if (Math.Abs(report.ServerTimeMs - anchor.Time) > 16 || seenAge is < -48 or > 250)
            return false;
        aligned = other.Closest(anchor.Time);

        if (aligned < 0)
            return false;
        ref var target = ref other.History[aligned];

        return !anchor.Frame.TheBitFlags.Wasted
               && !target.Frame.TheBitFlags.Wasted
               && DistanceSquared(anchor.Frame, target.Frame) <= 2000d * 2000
               && MovingPlausibly(self, anchor)
               && MovingPlausibly(other, target);
    }

    private static bool Opposite(in C2S_CollisionReport a, in C2S_CollisionReport b)
        => a.PlayerId == b.OtherId
           && a.OtherId == b.PlayerId
           && a.Generation == b.OtherGeneration
           && a.OtherGeneration == b.Generation
           && a.Reset == b.OtherReset
           && a.OtherReset == b.Reset;

    public List<S2C_CollisionResolution> Submit(C2S_CollisionReport report, Guid senderId, long nowMs)
    {
        var results = Expire(nowMs);

        if (report.Sequence == 0
            || report.ServerTimeMs < nowMs - ReportAgeMs
            || report.ServerTimeMs > nowMs + 48
            || !_players.TryGetValue(report.PlayerId, out var self)
            || self.Owner != senderId
            || !_players.TryGetValue(report.OtherId, out var other)
            || other.Owner == senderId
            || !Validate(report, out var aligned))
            return results;

        for (var i = _recent.Count - 1; i >= 0; --i)
        {
            var previous = _recent[i];

            if (previous.ServerTimeMs < nowMs - ReportAgeMs - CollisionLedger.ToleranceMs)
                _recent.RemoveAt(i);
            else if (previous.PlayerId == report.PlayerId
                     && previous.OtherId == report.OtherId
                     && previous.Generation == report.Generation
                     && previous.Reset == report.Reset
                     && Math.Abs((long)TickSequence.SignedDelta(report.Tick, previous.Tick)) < Physics.OriginalTicksPerNewTick)
                return results;
        }

        if (!_sequences[senderId].Accept(report.Generation, report.Sequence))
            return results;
        _recent.Add(report);

        var best = -1;
        long distance = CollisionLedger.ToleranceMs + 1;
        var waiting = 0;

        for (var i = 0; i < _pending.Count; ++i)
        {
            var candidate = _pending[i].Report;
            if (candidate.PlayerId == report.PlayerId)
                waiting++;

            if (!Opposite(report, candidate))
                continue;
            var delta = Math.Abs(candidate.ServerTimeMs - report.ServerTimeMs);

            if (delta >= distance)
                continue;
            best = i;
            distance = delta;
        }

        // A counterpart arriving after expiry must not start a second correction in reverse.
        var late = -1;

        for (var i = _unpaired.Count - 1; i >= 0; --i)
        {
            var old = _unpaired[i];

            if (old.ServerTimeMs < nowMs - ReportAgeMs - CollisionLedger.ToleranceMs)
            {
                _unpaired.RemoveAt(i);

                continue;
            }

            if (!Opposite(report, old))
                continue;
            var delta = Math.Abs(old.ServerTimeMs - report.ServerTimeMs);

            if (delta >= distance)
                continue;
            distance = delta;
            late = i;
        }

        if (late >= 0)
            _unpaired.RemoveAt(late);
        else if (best >= 0)
        {
            var paired = _pending[best].Report;
            _pending.RemoveAt(best);
            // Anchor to the earlier impact so the later owner's frame cannot include its response.
            ref var local = ref self.At(report.Tick).Frame;
            ref var remote = ref other.History[aligned].Frame;

            if (paired.ServerTimeMs < report.ServerTimeMs && Validate(paired, out var earlier))
            {
                local = ref self.History[earlier].Frame;
                remote = ref other.At(paired.Tick).Frame;
            }

            var dominant = Dominates(self, local, other, remote);
            var id = ++_nextId;
            results.Add(Confirmation(id, report, dominant, local, remote));
            results.Add(Confirmation(id, paired, !dominant, remote, local));
        }
        else if (_pending.Count < MaxPending && waiting < 64)
            _pending.Add(new Pending(report, nowMs));

        return results;
    }

    public List<S2C_CollisionResolution> Expire(long nowMs)
    {
        var results = new List<S2C_CollisionResolution>();

        while (_pending.Count > 0 && nowMs - _pending[0].Received > BufferMs)
        {
            var report = _pending[0].Report;
            _pending.RemoveAt(0);
            var self = _players[report.PlayerId];
            var other = _players[report.OtherId];

            if (self.Departed || !self.Matches(report.Generation, report.Reset))
                continue;
            var id = ++_nextId;

            // Re-align at expiry: the other owner's pre-impact state may have arrived after the report.
            if (!Validate(report, out var aligned))
            {
                results.Add(Confirmation(id, report, report.LocalDominant));

                continue;
            }

            ref var local = ref self.At(report.Tick).Frame;
            ref var remote = ref other.History[aligned].Frame;
            var dominant = Dominates(self, local, other, remote);
            _unpaired.Add(report);
            results.Add(Confirmation(id, report, dominant, local, remote));
            results.Add(new S2C_CollisionResolution
            {
                EncounterId = id, PlayerId = report.OtherId, OtherId = report.PlayerId,
                Generation = report.OtherGeneration, OtherGeneration = report.Generation,
                Reset = report.OtherReset, OtherReset = report.Reset, ServerTimeMs = report.ServerTimeMs,
                LocalFrame = remote, OtherFrame = local, LocalDominant = !dominant, HasImpactFrames = true
            });
        }

        return results;
    }

    private static bool Dominates(Player self, in CarFrame local, Player other, in CarFrame remote)
    {
        var delta = Math.Abs((double)local.Power * (double)local.Speed) * self.Moment
                    - Math.Abs((double)remote.Power * (double)remote.Speed) * other.Moment;

        return Math.Abs(delta) > 0.001 ? delta > 0 : self.Moment > other.Moment;
    }

    private static S2C_CollisionResolution Confirmation(
        ulong id,
        in C2S_CollisionReport report,
        bool dominant,
        in CarFrame local,
        in CarFrame remote
    ) => Confirmation(id, report, dominant) with
    {
        LocalFrame = local, OtherFrame = remote, HasImpactFrames = true
    };

    private static S2C_CollisionResolution Confirmation(ulong id, in C2S_CollisionReport report, bool dominant)
        => new()
        {
            EncounterId = id, PlayerId = report.PlayerId, OtherId = report.OtherId,
            Generation = report.Generation, OtherGeneration = report.OtherGeneration,
            Reset = report.Reset, OtherReset = report.OtherReset, ServerTimeMs = report.ServerTimeMs,
            MatchedSequence = report.Sequence, LocalDominant = dominant
        };
}
