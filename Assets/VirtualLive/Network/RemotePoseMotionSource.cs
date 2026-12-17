using System;
using UnityEngine;
using VirtualLive.Input;

namespace VirtualLive.Network
{
    /// <summary>Counters of a <see cref="RemotePoseMotionSource"/> since it started or since <see cref="RemotePoseMotionSource.ResetStats"/>.</summary>
    public struct RemotePoseStats
    {
        /// <summary>Valid pose packets that reached the buffer's door (filled, late and duplicate ones included).</summary>
        public int Received;

        /// <summary>Thrown away: malformed bytes, duplicates (same sequence or same t1) and the oldest packet when the buffer was full.</summary>
        public int Discarded;

        /// <summary>Arrived after the playout time had passed their t1, so they were never shown.</summary>
        public int Late;

        /// <summary>Packets the operator's cleanup made up (filled flag). Not buffered: the remote cleanup fills on its own.</summary>
        public int Filled;

        /// <summary>Arrived with a lower sequence than one already received (wrap-aware). Buffered in place if not late.</summary>
        public int Reordered;

        /// <summary>Mean number of buffered packets ahead of the playout time, sampled at every read after the first packet.</summary>
        public double DepthAverage;

        /// <summary>Largest number of buffered packets ahead of the playout time at a read.</summary>
        public int DepthMax;

        /// <summary>Buffered packets ahead of the playout time at the last read (0 before the first).</summary>
        public int Depth;

        /// <summary>
        /// Sequence numbers jumped over when a packet raised the highest sequence (a gap of k adds k).
        /// Packets that later fill a gap count as <see cref="Reordered"/>, so lost ≈ Skipped − Reordered.
        /// </summary>
        public int Skipped;

        /// <summary>t5 of the newest valid packet (<see cref="MotionClock"/> seconds), 0 before the first.</summary>
        public double LastArrivalTime;

        /// <summary>t5 − t1 of the newest non-filled packet: operator receive to remote arrival, seconds.</summary>
        public double LastTransit;

        /// <summary>Smallest t5 − t1 over the last <see cref="RemotePoseMotionSource.TransitWindow"/> packets; the jitter buffer waits this plus the playout delay.</summary>
        public double TransitFloor;
    }

    /// <summary>
    /// The remote stage's motion input (ARCHITECTURE.md "원격 포즈"): pose packets go in through
    /// <see cref="Push"/> from any thread with their arrival time (t5), wait in a fixed jitter buffer
    /// ordered by the operator's t1, and come out as one interpolated frame per read at a playout
    /// time that runs <see cref="EffectivePlayoutDelay"/> behind the fastest recent arrival. Frames
    /// keep the operator's clock for t0 and t1, so the stage's latency display measures operator
    /// receive → remote render. Knows nothing about Photon Fusion. No allocation per packet or read
    /// and no exceptions because of the input (invariant 5).
    /// </summary>
    public sealed class RemotePoseMotionSource : IMotionSource
    {
        public const string DefaultSourceId = "remote";

        /// <summary>Packets buffered at once: about two seconds at 30 fps.</summary>
        public const int Capacity = 64;

        /// <summary>Packets whose transit (t5 − t1) the floor is taken over.</summary>
        public const int TransitWindow = 64;

        /// <summary>Frame interval assumed until packets show the real one.</summary>
        public const double DefaultFrameInterval = 1.0 / 30.0;

        /// <summary>The automatic playout delay is this many frame intervals.</summary>
        public const double AutoDelayFrames = 2.0;

        /// <summary>No usable packet for this long means <see cref="MotionSourceStatus.Stalled"/> (same as the UDP adapters).</summary>
        public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(0.25);

        /// <summary>
        /// How fast the playout lag may grow (playback slows to 90%) or shrink (speeds up to 102%)
        /// toward its target when the transit floor or the delay changes. Growing is the safe side
        /// (fewer late packets), so it is allowed to be faster.
        /// </summary>
        public const double LagGrowRate = 0.10, LagShrinkRate = 0.02;

        const double FrameIntervalSmoothing = 0.1;
        const double MaxFrameInterval = 0.5;

        public string SourceId { get; }

        public TimeSpan StallTimeout { get; }

        /// <summary>
        /// Target delay in seconds on top of the transit floor. 0 or less (the default) means
        /// automatic: <see cref="AutoDelayFrames"/> × <see cref="FrameInterval"/>. Changing it moves
        /// the playout gradually (<see cref="LagGrowRate"/>, <see cref="LagShrinkRate"/>), never by a jump.
        /// </summary>
        public double PlayoutDelay
        {
            get { lock (_gate) return _playoutDelay; }
            set { lock (_gate) _playoutDelay = value; }
        }

        /// <summary>The delay in use: <see cref="PlayoutDelay"/> when set, otherwise the automatic one.</summary>
        public double EffectivePlayoutDelay
        {
            get { lock (_gate) return EffectiveDelay(); }
        }

        /// <summary>Operator frame interval estimated from consecutive packets' t1, starting at <see cref="DefaultFrameInterval"/>.</summary>
        public double FrameInterval
        {
            get { lock (_gate) return _frameInterval; }
        }

        /// <summary>
        /// Seconds the playout time runs behind the clock now: transit floor + playout delay once
        /// settled, up to one more playout delay right after an underrun.
        /// </summary>
        public double PlayoutLag
        {
            get { lock (_gate) return _lag; }
        }

        /// <summary>
        /// Optional receive-side impairment. When set, pushed packets go through it and are
        /// delivered to the buffer at their impaired arrival time on the next read or status check.
        /// </summary>
        public PacketImpairment Impairment
        {
            get { lock (_gate) return _impairment; }
            set { lock (_gate) _impairment = value; }
        }

        /// <summary>The operator's input source state carried by the newest packet.</summary>
        public MotionSourceStatus OperatorStatus
        {
            get { lock (_gate) return _operatorStatus; }
        }

        /// <summary>The operator's input source ID carried by the newest packet (frames read here carry <see cref="SourceId"/>).</summary>
        public string OperatorSourceId
        {
            get { lock (_gate) return _operatorSourceId; }
        }

        public RemotePoseStats Stats
        {
            get
            {
                lock (_gate)
                {
                    var s = _stats;
                    s.DepthAverage = _depthSamples > 0 ? _depthSum / (double)_depthSamples : 0;
                    s.TransitFloor = _transitFloor;
                    return s;
                }
            }
        }

        readonly Func<double> _clock;
        readonly object _gate = new object();

        // Buffer: frames in slots, _order lists the used slots by ascending t1.
        readonly MotionFrame[] _slots = new MotionFrame[Capacity];
        readonly uint[] _sequence = new uint[Capacity];
        readonly double[] _time = new double[Capacity];
        readonly int[] _order = new int[Capacity];
        readonly int[] _free = new int[Capacity];
        int _count;
        int _freeCount;
        MotionFrame _scratch = new MotionFrame();
        readonly byte[] _impairedPacket = new byte[PosePacketCodec.MaxPacketSize];

        readonly double[] _transit = new double[TransitWindow];
        int _transitCount, _transitNext;
        double _transitFloor;

        double _playoutDelay;
        double _frameInterval = DefaultFrameInterval;
        bool _hasHighest;
        uint _highestSequence;
        double _highestTime;

        bool _hasPlayout, _started;
        double _playout, _lag, _lastReadNow;
        int _lastA = -1, _lastB = -1;
        uint _lastASequence, _lastBSequence;
        double _lastWeight;

        double _lastUsableArrival;
        bool _hasUsable, _disposed;
        MotionSourceStatus _operatorStatus = MotionSourceStatus.Waiting;
        string _operatorSourceId = string.Empty;
        PacketImpairment _impairment;
        RemotePoseStats _stats;
        long _depthSum;
        int _depthSamples;

        static readonly Func<double> MotionClockSeconds = () => MotionClock.Seconds;

        /// <param name="sourceId">ID written into every frame read (default <see cref="DefaultSourceId"/>).</param>
        /// <param name="stallTimeout">See <see cref="StallTimeout"/>.</param>
        /// <param name="clock">Seconds on the same clock as t5 and the operator's t1; defaults to <see cref="MotionClock.Seconds"/>. Tests pass a fake clock.</param>
        public RemotePoseMotionSource(string sourceId = DefaultSourceId, TimeSpan? stallTimeout = null, Func<double> clock = null)
        {
            SourceId = sourceId ?? DefaultSourceId;
            StallTimeout = stallTimeout ?? DefaultStallTimeout;
            _clock = clock ?? MotionClockSeconds;
            for (var i = 0; i < Capacity; i++)
            {
                _slots[i] = new MotionFrame();
                _free[i] = Capacity - 1 - i;
            }
            _freeCount = Capacity;
        }

        public MotionSourceStatus Status
        {
            get
            {
                lock (_gate)
                {
                    if (_disposed) return MotionSourceStatus.Stopped;
                    var now = _clock();
                    PumpImpairment(now);
                    if (!_hasUsable) return MotionSourceStatus.Waiting;
                    return now - _lastUsableArrival > StallTimeout.TotalSeconds
                        ? MotionSourceStatus.Stalled
                        : MotionSourceStatus.Receiving;
                }
            }
        }

        /// <summary>
        /// Hands over one pose packet that arrived at <paramref name="arrivalTime"/> (t5,
        /// <see cref="MotionClock"/> seconds). Any thread. Does not keep <paramref name="packet"/>.
        /// With an <see cref="Impairment"/> the packet is only scheduled and this returns true unless
        /// it was lost. Otherwise returns true when the packet entered the buffer.
        /// </summary>
        public bool Push(ReadOnlySpan<byte> packet, double arrivalTime)
        {
            lock (_gate)
            {
                if (_disposed) return false;
                if (_impairment != null) return _impairment.Submit(packet, arrivalTime);
                return Accept(packet, arrivalTime);
            }
        }

        /// <summary>
        /// Writes the pose at the current playout time: the two buffered packets around it mixed
        /// (rotations slerped, hips, confidence, blend shapes and times linear), or the newest packet
        /// once when the playout time has passed it. Never extrapolates. Returns false and leaves
        /// <paramref name="destination"/> untouched when the buffer has nothing at or before the
        /// playout time, or nothing changed since the previous read; cleanup then holds or fills.
        /// </summary>
        public bool TryReadLatest(MotionFrame destination)
        {
            if (destination == null) return false;
            lock (_gate)
            {
                if (_disposed) return false;
                var now = _clock();
                PumpImpairment(now);
                if (!_hasUsable) return false;

                AdvancePlayout(now);
                // Drop packets the playout time has left behind, keeping the one just before it.
                while (_count >= 2 && _time[_order[1]] <= _playout) RemoveOldest();

                var hasA = _count > 0 && _time[_order[0]] <= _playout;
                SampleDepth(hasA ? _count - 1 : _count);
                if (!hasA) return false;

                var a = _order[0];
                if (_count >= 2)
                {
                    var b = _order[1];
                    var w = (_playout - _time[a]) / (_time[b] - _time[a]);
                    if (IsLastOutput(a, b, w)) return false;
                    Interpolate(_slots[a], _slots[b], w, _time[a], _time[b], destination);
                    destination.Sequence = w < 0.5 ? _sequence[a] : _sequence[b];
                    RememberOutput(a, b, w);
                    return true;
                }

                // Only the newest packet is left and the playout time has passed it: show it once.
                if (IsLastOutput(a, -1, 0)) return false;
                destination.CopyFrom(_slots[a]);
                destination.SourceId = SourceId;
                destination.IsFilled = false;
                RememberOutput(a, -1, 0);
                return true;
            }
        }

        /// <summary>Zeroes <see cref="Stats"/> counters and depth samples (the transit floor stays).</summary>
        public void ResetStats()
        {
            lock (_gate)
            {
                var last = _stats.LastArrivalTime;
                var transit = _stats.LastTransit;
                var depth = _stats.Depth;
                _stats = default;
                _stats.LastArrivalTime = last;
                _stats.LastTransit = transit;
                _stats.Depth = depth;
                _depthSum = 0;
                _depthSamples = 0;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                while (_count > 0) RemoveOldest();
            }
        }

        // ---- receive ----

        bool Accept(ReadOnlySpan<byte> packet, double arrivalTime)
        {
            // The codec allocates a string only when the ID differs from the destination's; every
            // slot frame shares the last ID, so that happens only when the operator's input changes.
            _scratch.SourceId = _operatorSourceId;
            if (!IsFinite(arrivalTime) || !PosePacketCodec.TryRead(packet, _scratch, out var sequence, out var status))
            {
                _stats.Discarded++;
                return false;
            }
            _stats.Received++;
            _stats.LastArrivalTime = arrivalTime;
            _operatorStatus = status;
            _operatorSourceId = _scratch.SourceId;

            // A filled frame repeats the last real frame's t1 and pose: it tells nothing new and its
            // transit would be wrong. The remote cleanup fills dropouts itself.
            if (_scratch.IsFilled)
            {
                _stats.Filled++;
                return false;
            }

            var t1 = _scratch.ReceiveTime;
            _hasUsable = true;
            _lastUsableArrival = arrivalTime;
            AddTransit(arrivalTime - t1);

            if (_hasHighest && (int)(sequence - _highestSequence) < 0)
            {
                _stats.Reordered++;
            }
            else
            {
                if (_hasHighest)
                {
                    var gap = (int)(sequence - _highestSequence) - 1;
                    if (gap > 0) _stats.Skipped += gap;
                }
                if (_hasHighest && sequence == _highestSequence + 1)
                {
                    var interval = t1 - _highestTime;
                    if (interval > 0 && interval < MaxFrameInterval)
                        _frameInterval += (interval - _frameInterval) * FrameIntervalSmoothing;
                }
                _hasHighest = true;
                _highestSequence = sequence;
                _highestTime = t1;
            }

            if (_hasPlayout && t1 <= _playout)
            {
                _stats.Late++;
                return false;
            }

            var insertAt = _count;
            for (var k = 0; k < _count; k++)
            {
                var slot = _order[k];
                if (_sequence[slot] == sequence || _time[slot] == t1)
                {
                    _stats.Discarded++; // duplicate
                    return false;
                }
                if (insertAt == _count && _time[slot] > t1) insertAt = k;
            }

            if (_freeCount == 0)
            {
                // Full: the oldest goes. At 30 fps this only happens with about two seconds buffered.
                _stats.Discarded++;
                RemoveOldest();
                insertAt--;
                if (insertAt < 0) insertAt = 0;
            }

            var free = _free[--_freeCount];
            (_slots[free], _scratch) = (_scratch, _slots[free]);
            _sequence[free] = sequence;
            _time[free] = t1;
            for (var k = _count; k > insertAt; k--) _order[k] = _order[k - 1];
            _order[insertAt] = free;
            _count++;
            return true;
        }

        void PumpImpairment(double now)
        {
            if (_impairment == null) return;
            while (_impairment.TryDequeue(now, _impairedPacket, out var length, out var arrival))
                Accept(new ReadOnlySpan<byte>(_impairedPacket, 0, length), arrival);
        }

        void RemoveOldest()
        {
            var slot = _order[0];
            for (var k = 1; k < _count; k++) _order[k - 1] = _order[k];
            _count--;
            _free[_freeCount++] = slot;
        }

        void AddTransit(double transit)
        {
            if (!IsFinite(transit)) return;
            _stats.LastTransit = transit;
            _transit[_transitNext] = transit;
            _transitNext = (_transitNext + 1) % TransitWindow;
            if (_transitCount < TransitWindow) _transitCount++;
            var min = double.MaxValue;
            for (var i = 0; i < _transitCount; i++)
                if (_transit[i] < min) min = _transit[i];
            _transitFloor = min;
        }

        // ---- playout ----

        double EffectiveDelay() => _playoutDelay > 0 ? _playoutDelay : AutoDelayFrames * _frameInterval;

        void AdvancePlayout(double now)
        {
            var target = _transitFloor + EffectiveDelay();
            if (!_started)
            {
                // Nothing shown yet: wait exactly the target.
                _lag = target;
            }
            else
            {
                var dt = now - _lastReadNow;
                if (dt > 0)
                {
                    if (_lag < target) _lag = Math.Min(target, _lag + dt * LagGrowRate);
                    else if (_lag > target) _lag = Math.Max(target, _lag - dt * LagShrinkRate);
                }
            }
            // Short underrun (a lost packet whose neighbour has not arrived yet): hold the playout at
            // the newest packet instead of running past it, so the next packet continues from there
            // instead of catching up in one read. The lag may grow by at most one playout delay; a
            // longer gap lets the playout run on and cleanup fills and blends it.
            if (_started && _count > 0)
            {
                var hold = now - _time[_order[_count - 1]];
                if (hold > _lag) _lag = Math.Min(hold, Math.Max(_lag, target + EffectiveDelay()));
            }
            _lastReadNow = now;
            var playout = now - _lag;
            if (!_hasPlayout || playout > _playout) _playout = playout; // never runs backward
            _hasPlayout = true;
        }

        void SampleDepth(int depth)
        {
            _depthSum += depth;
            _depthSamples++;
            _stats.Depth = depth;
            if (depth > _stats.DepthMax) _stats.DepthMax = depth;
        }

        bool IsLastOutput(int a, int b, double w) =>
            _started && a == _lastA && b == _lastB && _sequence[a] == _lastASequence &&
            (b < 0 || _sequence[b] == _lastBSequence) && w == _lastWeight;

        void RememberOutput(int a, int b, double w)
        {
            _started = true;
            _lastA = a;
            _lastB = b;
            _lastASequence = _sequence[a];
            _lastBSequence = b >= 0 ? _sequence[b] : 0;
            _lastWeight = w;
        }

        void Interpolate(MotionFrame a, MotionFrame b, double weight, double ta, double tb, MotionFrame destination)
        {
            var w = (float)weight;
            destination.SourceId = SourceId;
            destination.IsFilled = false;
            destination.SourceTime = a.SourceTime + (b.SourceTime - a.SourceTime) * weight;
            destination.ReceiveTime = ta + (tb - ta) * weight;
            destination.HipsPosition = Vector3.LerpUnclamped(a.HipsPosition, b.HipsPosition, w);

            for (var i = 0; i < MotionFrame.BoneCount; i++)
            {
                var ca = a.BoneConfidence[i];
                var cb = b.BoneConfidence[i];
                if (ca > 0f && cb > 0f)
                {
                    destination.BoneRotations[i] = Slerp(a.BoneRotations[i], b.BoneRotations[i], w);
                    destination.BoneConfidence[i] = ca + (cb - ca) * w;
                }
                else if (ca > 0f)
                {
                    destination.BoneRotations[i] = a.BoneRotations[i];
                    destination.BoneConfidence[i] = ca;
                }
                else if (cb > 0f)
                {
                    destination.BoneRotations[i] = b.BoneRotations[i];
                    destination.BoneConfidence[i] = cb;
                }
                else
                {
                    destination.BoneRotations[i] = Quaternion.identity;
                    destination.BoneConfidence[i] = 0f;
                }
            }

            var face = destination.Face;
            if (a.Face.HasData && b.Face.HasData)
            {
                face.HasData = true;
                for (var i = 0; i < FaceFrame.BlendShapeCount; i++)
                    face.BlendShapes[i] = a.Face.BlendShapes[i] + (b.Face.BlendShapes[i] - a.Face.BlendShapes[i]) * w;
                face.HeadRotation = Slerp(a.Face.HeadRotation, b.Face.HeadRotation, w);
                face.Gaze = Vector3.Slerp(a.Face.Gaze, b.Face.Gaze, w).normalized;
            }
            else if (a.Face.HasData) face.CopyFrom(a.Face);
            else if (b.Face.HasData) face.CopyFrom(b.Face);
            else face.Clear();
        }

        /// <summary>Slerp along the shorter arc (q and −q are the same rotation).</summary>
        static Quaternion Slerp(Quaternion a, Quaternion b, float w)
        {
            if (a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            return Quaternion.SlerpUnclamped(a, b, w);
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
