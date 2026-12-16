using UnityEngine;
using VirtualLive.Input;

namespace VirtualLive.Cleanup
{
    /// <summary>
    /// The common cleanup step between any <see cref="IMotionSource"/> and retargeting
    /// (ARCHITECTURE.md "클린업"). Input adapters do not know it exists (invariants 1 and 2): it only
    /// reads standard frames through <see cref="IMotionSource.TryReadLatest"/>.
    /// <para>
    /// Occlusion: a bone whose confidence is 0 (or whose rotation is unusable) keeps the last
    /// rotation and confidence cleanup output for it. When the bone comes back, the output blends
    /// from the held rotation to the live one over <see cref="BlendSeconds"/>.
    /// </para>
    /// <para>
    /// Dropout: when no new frame has arrived for more than <see cref="GapSeconds"/>, every read
    /// returns a filled frame (<see cref="MotionFrame.IsFilled"/>) that repeats the last output pose
    /// and its times. There is no extrapolation. The source being <c>Stalled</c> or <c>Stopped</c>
    /// changes nothing: the pose holds until frames return. The first real frame after filled ones
    /// starts a blend of every bone and the hips position from the held pose over
    /// <see cref="BlendSeconds"/>.
    /// </para>
    /// <para>
    /// Disabled, a read is exactly <see cref="IMotionSource.TryReadLatest"/> (the behavior before
    /// cleanup existed). Nothing here allocates per frame or throws on bad input (invariant 5).
    /// </para>
    /// </summary>
    public sealed class MotionCleanup
    {
        /// <summary>
        /// No new frame for longer than this is a dropout and starts filled frames. 0.1 s is three
        /// frames at the clips' 30 fps: one or two late frames are jitter, not a cut.
        /// </summary>
        public const float DefaultGapSeconds = 0.1f;

        /// <summary>
        /// How long the return from a hold blends into the live value. 0.3 s turns a 90° jump into
        /// steps of at most 15° at 30 fps (smoothstep's peak slope is 1.5 / duration) and is short
        /// enough that the avatar does not visibly lag the dance.
        /// </summary>
        public const float DefaultBlendSeconds = 0.3f;

        const int BoneCount = MotionFrame.BoneCount;

        readonly MotionFrame _input = new MotionFrame();
        readonly MotionFrame _output = new MotionFrame();
        readonly bool[] _held = new bool[BoneCount];
        readonly Quaternion[] _blendFrom = new Quaternion[BoneCount];
        readonly double[] _blendStart = new double[BoneCount];
        Vector3 _hipsBlendFrom;
        double _hipsBlendStart = double.NaN;
        bool _hasOutput;
        bool _filling;
        double _lastRealTime;
        IMotionSource _source;
        bool _enabled = true;
        float _gapSeconds = DefaultGapSeconds;
        float _blendSeconds = DefaultBlendSeconds;

        public MotionCleanup()
        {
            Reset();
        }

        /// <summary>On by default. Changing it forgets the held pose.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Reset();
            }
        }

        public float GapSeconds
        {
            get => _gapSeconds;
            set => _gapSeconds = IsFinite(value) ? Mathf.Max(0f, value) : DefaultGapSeconds;
        }

        public float BlendSeconds
        {
            get => _blendSeconds;
            set => _blendSeconds = IsFinite(value) ? Mathf.Max(0f, value) : DefaultBlendSeconds;
        }

        /// <summary>True while reads return filled frames (a dropout is being covered).</summary>
        public bool IsFilling => _filling;

        /// <summary>Filled frames returned since this cleanup started.</summary>
        public int FilledFrameCount { get; private set; }

        /// <summary>Forgets the held pose and any blend. The next real frame passes through.</summary>
        public void Reset()
        {
            _hasOutput = false;
            _filling = false;
            _source = null;
            _hipsBlendStart = double.NaN;
            for (var i = 0; i < BoneCount; i++)
            {
                _held[i] = false;
                _blendStart[i] = double.NaN;
            }
        }

        /// <summary>
        /// Reads <paramref name="source"/> at time <paramref name="now"/> (seconds, any monotonic
        /// clock; the stage uses <see cref="MotionClock"/>) and writes the cleaned frame into
        /// <paramref name="destination"/>. Returns false and leaves it untouched when there is
        /// nothing new to apply, like <see cref="IMotionSource.TryReadLatest"/>.
        /// </summary>
        public bool TryRead(IMotionSource source, double now, MotionFrame destination)
        {
            if (source == null || destination == null) return false;
            if (!_enabled)
            {
                if (!source.TryReadLatest(destination)) return false;
                destination.IsFilled = false;
                return true;
            }
            if (source != _source)
            {
                Reset();
                _source = source;
            }
            if (!IsFinite(now)) now = _lastRealTime;

            if (source.TryReadLatest(_input))
            {
                Clean(now);
                destination.CopyFrom(_output);
                return true;
            }

            if (!_hasOutput || !(now - _lastRealTime > _gapSeconds)) return false;
            _filling = true;
            FilledFrameCount++;
            destination.CopyFrom(_output);
            destination.IsFilled = true;
            return true;
        }

        void Clean(double now)
        {
            var recovering = _filling;
            _filling = false;
            _lastRealTime = now;

            for (var i = 0; i < BoneCount; i++)
            {
                var rotation = _input.BoneRotations[i];
                var confidence = _input.BoneConfidence[i];
                if (!(confidence > 0f) || !TryNormalize(ref rotation))
                {
                    if (_hasOutput && _output.BoneConfidence[i] > 0f)
                    {
                        _held[i] = true; // occluded: keep the last output rotation and confidence
                        _blendStart[i] = double.NaN;
                        continue;
                    }
                    _output.BoneRotations[i] = Quaternion.identity;
                    _output.BoneConfidence[i] = 0f;
                    continue;
                }

                if (_hasOutput && (_held[i] || recovering) && _output.BoneConfidence[i] > 0f)
                {
                    _blendFrom[i] = _output.BoneRotations[i];
                    _blendStart[i] = now;
                }
                _held[i] = false;

                var weight = BlendWeight(_blendStart[i], now);
                if (weight >= 1f) _blendStart[i] = double.NaN;
                _output.BoneRotations[i] = weight >= 1f ? rotation : Quaternion.Slerp(_blendFrom[i], rotation, weight);
                _output.BoneConfidence[i] = Mathf.Min(confidence, 1f);
            }

            var hips = _input.HipsPosition;
            if (IsFinite(hips))
            {
                if (_hasOutput && recovering)
                {
                    _hipsBlendFrom = _output.HipsPosition;
                    _hipsBlendStart = now;
                }
                var weight = BlendWeight(_hipsBlendStart, now);
                if (weight >= 1f) _hipsBlendStart = double.NaN;
                _output.HipsPosition = weight >= 1f ? hips : Vector3.LerpUnclamped(_hipsBlendFrom, hips, weight);
            }
            else if (!_hasOutput)
            {
                _output.HipsPosition = Vector3.zero;
            }

            _output.SourceId = _input.SourceId;
            _output.Sequence = _input.Sequence;
            _output.SourceTime = _input.SourceTime;
            _output.ReceiveTime = _input.ReceiveTime;
            _output.Face.CopyFrom(_input.Face);
            _output.IsFilled = false;
            _hasOutput = true;
        }

        // Smoothstep from 0 at the blend start to 1 after BlendSeconds. NaN start: no blend.
        float BlendWeight(double start, double now)
        {
            if (double.IsNaN(start) || _blendSeconds <= 0f) return 1f;
            var t = (now - start) / _blendSeconds;
            if (!(t > 0.0)) return 0f;
            if (t >= 1.0) return 1f;
            var x = (float)t;
            return x * x * (3f - 2f * x);
        }

        static bool TryNormalize(ref Quaternion q)
        {
            var sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (!IsFinite(sq) || sq < 1e-8f) return false;
            var inv = 1f / Mathf.Sqrt(sq);
            q = new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
            return true;
        }

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        static bool IsFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);

        static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }
}
