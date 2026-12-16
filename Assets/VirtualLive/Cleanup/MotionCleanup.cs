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
    /// Jitter: with <see cref="Smoothing"/> on, every trusted bone rotation goes through a One Euro
    /// filter (<see cref="OneEuroSettings"/>) before the hold and blend above. The cutoff rises with
    /// the bone's filtered angular speed, so a still bone is smoothed hard and a fast one follows with
    /// little lag. The filter steps once per real frame only: filled frames repeat the last output
    /// and never touch it. A bone that comes back from occlusion, and every bone after a dropout,
    /// restarts its filter at the live rotation; the return blend covers the jump. So does every bone
    /// when the sender's clock (t0) jumps ahead by more than 0.5 s. The hips position is not filtered.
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

        // Frame intervals outside this range (repeated or backward times, long gaps) are not used for
        // the filter step; the next fallback is tried, ending at the clips' 30 fps. A sender clock
        // jump longer than this restarts the filter.
        const double MaxFilterStep = 0.5;
        const double NominalFrameSeconds = 1.0 / 30.0;

        readonly MotionFrame _input = new MotionFrame();
        readonly MotionFrame _output = new MotionFrame();
        readonly bool[] _held = new bool[BoneCount];
        readonly Quaternion[] _blendFrom = new Quaternion[BoneCount];
        readonly double[] _blendStart = new double[BoneCount];
        Vector3 _hipsBlendFrom;
        double _hipsBlendStart = double.NaN;
        readonly Quaternion[] _filtered = new Quaternion[BoneCount];
        readonly float[] _speed = new float[BoneCount]; // filtered angular speed, degrees/second
        readonly bool[] _filterReady = new bool[BoneCount];
        bool _smoothing = true;
        bool _fading;
        double _fadeStart = double.NaN;
        OneEuroSettings _settings = OneEuroSettings.Default;
        double _lastSourceTime = double.NaN;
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

        /// <summary>
        /// The One Euro filter against jitter. On by default; off is cleanup as it was without it.
        /// The switch itself does not pop: turned on, every filter restarts at the live rotation;
        /// turned off, the filters keep running while the output fades from filtered to live over
        /// <see cref="BlendSeconds"/>.
        /// </summary>
        public bool Smoothing
        {
            get => _smoothing;
            set
            {
                if (_smoothing == value) return;
                _smoothing = value;
                if (value)
                {
                    if (!_fading) ResetFilter(); // a fade still has filters to go back to
                    StopFade();
                }
                else if (_hasOutput)
                {
                    _fading = true;
                    _fadeStart = double.NaN; // starts at the next real frame
                }
            }
        }

        /// <summary>The filter's parameters. Unusable values fall back to the defaults.</summary>
        public OneEuroSettings SmoothingSettings
        {
            get => _settings;
            set => _settings = value.Sanitized();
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
            StopFade();
            for (var i = 0; i < BoneCount; i++)
            {
                _held[i] = false;
                _blendStart[i] = double.NaN;
            }
            ResetFilter();
        }

        void StopFade()
        {
            _fading = false;
            _fadeStart = double.NaN;
        }

        void ResetFilter()
        {
            _lastSourceTime = double.NaN;
            for (var i = 0; i < BoneCount; i++) _filterReady[i] = false;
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
            var step = FilterStep(now);
            // After a dropout, or when the sender's clock jumped ahead (frames lost or skipped), the
            // frames are not consecutive: the filter restarts instead of smoothing across the gap.
            if (recovering || _input.SourceTime - _lastSourceTime > MaxFilterStep) ResetFilter();
            if (_fading && double.IsNaN(_fadeStart)) _fadeStart = now;
            var fade = _fading ? BlendWeight(_fadeStart, now) : 0f;
            _lastRealTime = now;
            _lastSourceTime = _input.SourceTime;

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
                        _filterReady[i] = false;
                        continue;
                    }
                    _filterReady[i] = false;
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
                if (_smoothing || _fading)
                {
                    var filtered = Filter(i, rotation, step);
                    rotation = _fading ? Quaternion.Slerp(filtered, rotation, fade) : filtered;
                }

                var weight = BlendWeight(_blendStart[i], now);
                if (weight >= 1f) _blendStart[i] = double.NaN;
                _output.BoneRotations[i] = weight >= 1f ? rotation : Quaternion.Slerp(_blendFrom[i], rotation, weight);
                _output.BoneConfidence[i] = Mathf.Min(confidence, 1f);
            }

            if (_fading && fade >= 1f)
            {
                StopFade();
                ResetFilter();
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

        // Seconds between this real frame and the last: the sender's clock (t0) when it moves forward
        // by a usable amount, else the read clock, else the clips' frame time. The sender's clock is
        // first because reads land on render frames and would make a steady 30 fps look uneven.
        double FilterStep(double now)
        {
            var step = _input.SourceTime - _lastSourceTime;
            if (step > 0.0 && step <= MaxFilterStep) return step;
            step = now - _lastRealTime;
            if (_hasOutput && step > 0.0 && step <= MaxFilterStep) return step;
            return NominalFrameSeconds;
        }

        // One Euro filter on a rotation: the speed is the angle from the last filtered rotation over
        // the step, low-passed at DerivativeCutoff; the cutoff is MinCutoff + Beta * speed; the output
        // slerps from the last filtered rotation by that cutoff's smoothing factor.
        Quaternion Filter(int bone, Quaternion rotation, double step)
        {
            if (!_filterReady[bone])
            {
                _filterReady[bone] = true;
                _filtered[bone] = rotation;
                _speed[bone] = 0f;
                return rotation;
            }
            var dt = (float)step;
            var previous = _filtered[bone];
            var speed = Quaternion.Angle(previous, rotation) / dt;
            if (!IsFinite(speed)) speed = 0f;
            _speed[bone] += SmoothingFactor(_settings.DerivativeCutoff, dt) * (speed - _speed[bone]);
            var cutoff = _settings.MinCutoff + _settings.Beta * _speed[bone];
            var filtered = Quaternion.Slerp(previous, rotation, SmoothingFactor(cutoff, dt));
            if (!TryNormalize(ref filtered)) filtered = rotation;
            _filtered[bone] = filtered;
            return filtered;
        }

        // The exponential smoothing factor of a first-order low-pass at this cutoff and step.
        static float SmoothingFactor(float cutoff, float dt)
        {
            var tau = 1f / (2f * Mathf.PI * cutoff);
            return 1f / (1f + tau / dt);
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
