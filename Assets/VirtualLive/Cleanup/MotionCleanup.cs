using UnityEngine;
using VirtualLive.Input;
using static VirtualLive.Input.MotionMath;

namespace VirtualLive.Cleanup
{
    /// <summary>
    /// The common cleanup step between any <see cref="IMotionSource"/> and retargeting
    /// (ARCHITECTURE.md "클린업"). Input adapters do not know it exists (invariants 1 and 2): it only
    /// reads standard frames through <see cref="IMotionSource.TryReadLatest"/>.
    /// <para>
    /// Occlusion: a bone that is not trusted (confidence below <see cref="ConfidenceThreshold"/>,
    /// or a rotation that is unusable) keeps the last rotation and confidence cleanup output for it.
    /// A held bone is trusted again only at <see cref="ConfidenceThreshold"/> +
    /// <see cref="ConfidenceHysteresis"/>, so confidence wavering around the threshold does not
    /// flicker between held and live. When the bone comes back, the output blends from the held
    /// rotation to the live one over <see cref="BlendSeconds"/>. Inputs that only send 0 or 1
    /// behave as they did when only 0 was untrusted.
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
    /// Source switch: when reads move to another <see cref="IMotionSource"/> instance, the pose
    /// already output stays held. Until the new source's first frame the read is a dropout (filled
    /// frames after <see cref="GapSeconds"/>); that first frame is treated as a return from dropout,
    /// blending every bone and the hips position from the last output pose with the filter
    /// restarted, but over <see cref="SourceSwitchBlendSeconds"/> instead of <see cref="BlendSeconds"/>
    /// (#226). A bone the new source never trusts keeps its held rotation; one it trusts only later
    /// comes back like an occluded bone, over <see cref="BlendSeconds"/>. A dropout's return that
    /// restarts a switch blend still running keeps <see cref="SourceSwitchBlendSeconds"/>, so the
    /// difference left is not squeezed into <see cref="BlendSeconds"/>. Every bone needs the
    /// threshold plus the hysteresis again (#181).
    /// </para>
    /// <para>
    /// Hips jump (#205): a real frame whose hips move sideways further than
    /// <see cref="IsHipsJump"/> allows since the last real frame of the same source (a sender's clip
    /// boundary) is not blended into: its hips position goes out as it is, also when a dropout's
    /// return blend is running or about to start, so the jump is one frame (the stage cuts the camera
    /// on it) instead of a fast slide. The rotations still blend as above. The first frame of a new
    /// source is not a jump: a source switch blends the hips as before (#181).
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
    /// cleanup existed). Switched during Play, the output fades between the raw input and the
    /// cleaned pose over <see cref="BlendSeconds"/>, so switching cleanup or the filter on and off
    /// never pops, also when switched back during the fade (#93) or switched on during a fault (#117).
    /// Nothing here allocates per frame or throws on bad input (invariant 5).
    /// </para>
    /// <para>
    /// Untracked bones (ADR-0005): a bone the input marks as not measured
    /// (<see cref="MotionFrame.UntrackedBones"/>) is not held like an occluded one. Its output is the
    /// standby pose's rotation (<see cref="StandbyRotationOf"/>) with confidence 1, and the mark stays in
    /// the output. A bone that stops being measured blends from what was shown into that rotation over
    /// <see cref="StandbyBlendSeconds"/>; one measured again needs the threshold plus the hysteresis like
    /// any held bone, then blends back over <see cref="BlendSeconds"/>. The first frame of a new source
    /// blends over <see cref="SourceSwitchBlendSeconds"/> as above. An untracked hips position
    /// (<see cref="MotionFrame.HipsPositionUntracked"/>) goes to the origin at
    /// <see cref="StandbyHipsHeight"/> with the same timings, and is never a jump. The confidence
    /// threshold, the hold and the filter apply only to measured bones. Disabled, untracked bones pass
    /// through as the input gives them (identity, confidence 0), so the retargeter keeps what it showed.
    /// </para>
    /// <para>
    /// Standby (#183, issue #19 decision 6): <see cref="Standby"/> is the operator's request to show
    /// <see cref="StandbyRotationOf"/> instead of the input. It is a layer over everything above, which
    /// keeps running underneath: switched on, the stage blends from what it shows now into the standby
    /// pose over <see cref="StandbyBlendSeconds"/>; switched off, it blends back into what cleanup (or
    /// the pass-through) gives at that moment over <see cref="StandbyBlendSeconds"/> times the share of
    /// the standby pose still shown (#236). Nothing switches it
    /// automatically, the input coming back included. While it blends, every read returns a frame,
    /// also when the source has nothing new.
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

        /// <summary>
        /// A bone below this confidence is treated as occluded (issue #21 decision 4). 0.5 is the
        /// middle of a 0..1 confidence: an input sending only 0 or 1 is split exactly as before. The
        /// webcam's visibility may move it (issue #171): change it here.
        /// </summary>
        public const float DefaultConfidenceThreshold = 0.5f;

        /// <summary>
        /// A held bone comes back only at the threshold plus this. Small enough that 1 still clears
        /// it by far, large enough to absorb frame-to-frame noise around the threshold.
        /// </summary>
        public const float DefaultConfidenceHysteresis = 0.1f;

        /// <summary>
        /// How long switching <see cref="Standby"/> on blends into the standby pose (issue #19
        /// decision 6). Slower than a return: the avatars settle rather than snap, and a 90° arm
        /// moves at most 4.5° per frame at 30 fps. Switching it off blends back over this times the
        /// share of the standby pose shown at that moment (#236): from the full standby pose, a knee
        /// bent 155° by the input comes back at most 7.75° a frame instead of 25.8° over
        /// <see cref="BlendSeconds"/>, and a release halfway through the blend in takes 0.5 s at the
        /// same top speed.
        /// </summary>
        public const float StandbyBlendSeconds = 1f;

        /// <summary>
        /// How long the first frame of a new source blends in from the last output pose (#226, PR #225
        /// question 1). Two inputs can be as far apart as any two poses: a knee bent 155° by a recorded
        /// dance against the webcam's straight legs is 25.8° a frame over <see cref="BlendSeconds"/>
        /// at 30 fps, and 7.75° over this. Like <see cref="StandbyBlendSeconds"/>, the avatars settle
        /// into the new input rather than snap: every bone, the upper body included, follows it late
        /// for this long. Returns from dropout and occlusion keep <see cref="BlendSeconds"/>.
        /// </summary>
        public const float SourceSwitchBlendSeconds = 1f;

        /// <summary>How far the standby pose lowers each upper arm from the T-pose, in degrees.</summary>
        public const float StandbyArmDownDegrees = 75f;

        /// <summary>
        /// The standby pose's hips height, in standard-frame meters (#196): the standing hips height of
        /// the normalized rig that retargeting scales from (<see cref="MotionFrame.StandingHipsHeight"/>,
        /// 0.92 m), where a straight-legged pose has its feet on the floor. Only x and z keep the value
        /// shown when the blend in starts, so a request from a crouch stands the avatars up instead of
        /// pushing straight legs through the floor.
        /// </summary>
        public const float StandbyHipsHeight = MotionFrame.StandingHipsHeight;

        /// <summary>
        /// The sideways hips move between two frames right after each other that counts as a jump
        /// (#205), in standard-frame meters. The recorded dances move the hips at most 8 cm a frame
        /// and 23 cm in 0.1 s; a sender's clip boundary moves them 0.2 to 2.7 m in one frame.
        /// </summary>
        public const float HipsJumpMeters = 0.5f;

        /// <summary>
        /// How much further the hips may move per second between two frames before it counts as a
        /// jump (#205), in meters per second: a dancer's hips cover at most 1.6 m in 0.5 s and
        /// 1.9 m in 2 s in the recorded dances, so a dropout's return is not taken for a jump.
        /// </summary>
        public const float HipsJumpSpeed = 2f;

        /// <summary>
        /// True when the hips moved sideways (x, z) from <paramref name="from"/> to
        /// <paramref name="to"/> further than <see cref="HipsJumpMeters"/> +
        /// <see cref="HipsJumpSpeed"/> × <paramref name="seconds"/> (#205). Height does not count.
        /// Non-finite positions are never a jump; a non-finite or negative time counts as 0. The
        /// stage detects a clip boundary with the same rule. No allocation.
        /// </summary>
        public static bool IsHipsJump(Vector3 from, Vector3 to, double seconds)
        {
            if (!IsFinite(from) || !IsFinite(to)) return false;
            var allowed = HipsJumpMeters + HipsJumpSpeed * (IsFinite(seconds) && seconds > 0.0 ? seconds : 0.0);
            double dx = to.x - from.x;
            double dz = to.z - from.z;
            return dx * dx + dz * dz > allowed * allowed;
        }

        const int BoneCount = MotionFrame.BoneCount;

        // 대기 자세: 팔을 내린 차렷. 나머지 뼈는 T 자세(단위 회전)다. 정규화 프레임은 +Z를 보고 왼팔이 -X를
        // 가리키므로, 위팔을 Z축으로 돌려 내린다(왼쪽 +, 오른쪽 -). 엉덩이의 x, z는 넘어갈 때의 값을, 높이는
        // 선 자세의 높이(StandbyHipsHeight)를 쓴다.
        static readonly Quaternion[] s_standby = BuildStandbyPose();

        static Quaternion[] BuildStandbyPose()
        {
            var pose = new Quaternion[BoneCount];
            for (var i = 0; i < BoneCount; i++) pose[i] = Quaternion.identity;
            pose[(int)HumanBodyBones.LeftUpperArm] = Quaternion.AngleAxis(StandbyArmDownDegrees, Vector3.forward);
            pose[(int)HumanBodyBones.RightUpperArm] = Quaternion.AngleAxis(-StandbyArmDownDegrees, Vector3.forward);
            return pose;
        }

        /// <summary>The standby pose's normalized local rotation for <paramref name="bone"/>.</summary>
        public static Quaternion StandbyRotationOf(HumanBodyBones bone) =>
            bone >= 0 && (int)bone < BoneCount ? s_standby[(int)bone] : Quaternion.identity;

        // Frame intervals outside this range (repeated or backward times, long gaps) are not used for
        // the filter step; the next fallback is tried, ending at the clips' 30 fps. A sender clock
        // jump longer than this restarts the filter.
        const double MaxFilterStep = 0.5;
        const double NominalFrameSeconds = 1.0 / 30.0;

        readonly MotionFrame _input = new MotionFrame();
        readonly MotionFrame _output = new MotionFrame();
        readonly bool[] _held = new bool[BoneCount];
        // Whether the last real frame trusted the bone: the threshold to trust it next depends on it.
        readonly bool[] _trusted = new bool[BoneCount];
        readonly Quaternion[] _blendFrom = new Quaternion[BoneCount];
        readonly double[] _blendStart = new double[BoneCount];
        // How long the bone's running blend lasts: a source switch's, a move into the rest pose of an
        // untracked bone, or the return blend.
        enum BlendKind : byte { Return, Switch, ToRest }

        readonly BlendKind[] _blendKind = new BlendKind[BoneCount];
        Vector3 _hipsBlendFrom;
        double _hipsBlendStart = double.NaN;
        BlendKind _hipsBlendKind;
        // Which bones, and whether the hips position, the last real frame marked as untracked (ADR-0005).
        ulong _untracked;
        bool _hipsUntracked;
        // The last real frame's finite hips position and its read time, to tell a jump (#205).
        Vector3 _inputHips;
        double _inputHipsTime;
        bool _hasInputHips;
        readonly Quaternion[] _filtered = new Quaternion[BoneCount];
        readonly float[] _speed = new float[BoneCount]; // filtered angular speed, degrees/second
        readonly bool[] _filterReady = new bool[BoneCount];
        bool _smoothing = true;
        // How much of the live rotation replaces the filtered one: 0 = filter on, 1 = filter off.
        // Switching the filter fades it from where it is to the other end, so a switch back within
        // the fade turns around without a jump (#93).
        float _mix;
        float _mixFrom;
        float _mixTo;
        bool _fading;
        double _fadeStart = double.NaN;
        // How much of the cleaned pose the output shows: 1 = cleanup on, 0 = raw input (off). A
        // switch fades it from where it is to the other end; cleanup keeps running until it is 0.
        float _cleanMix = 1f;
        float _cleanFrom;
        float _cleanTo;
        bool _cleanFading;
        double _cleanStart = double.NaN;
        OneEuroSettings _settings = OneEuroSettings.Default;
        double _lastSourceTime = double.NaN;
        bool _hasOutput;
        bool _filling;
        // Reads moved to another source: the next real frame is a return from dropout (#181).
        bool _switched;
        // Switched on from fully off: the next real frame is a return from dropout if the last one
        // shown is older than GapSeconds, even when no filled frame came in between.
        bool _resumed;
        double _lastRealTime;
        IMotionSource _source;
        bool _enabled = true;
        float _gapSeconds = DefaultGapSeconds;
        float _blendSeconds = DefaultBlendSeconds;
        float _confidenceThreshold = DefaultConfidenceThreshold;
        float _confidenceHysteresis = DefaultConfidenceHysteresis;

        // 무대에 보인 자세: 내보낸 프레임마다, 쓸 수 있는 뼈와 엉덩이만 덮어쓴다(리타기터가 신뢰도 0인 뼈는
        // 그대로 두는 것과 같다). 대기 자세는 여기서 섞어 나가고, 새 프레임이 없는 틱에는 이것을 다시 낸다.
        readonly MotionFrame _stage = new MotionFrame();
        bool _hasStage;
        bool _standby;
        float _standbyMix;   // 0 = 입력, 1 = 대기 자세
        float _standbyFrom;
        float _standbyTo;
        bool _standbyFading;
        double _standbyStart = double.NaN;
        double _standbyLastNow;
        bool _captureStandbyHips;
        bool _hasStandbyHips;
        Vector3 _standbyHips;

        public MotionCleanup()
        {
            Reset();
        }

        /// <summary>
        /// On by default. The switch does not pop: the output fades between the raw input and the
        /// cleaned pose over <see cref="BlendSeconds"/>, while cleanup keeps running. Switched back
        /// during the fade, it fades back from where it got to. Once fully off, reads pass through and
        /// cleanup only keeps the pose they leave on the stage. Switched on from there, it takes over
        /// from that pose: a bone occluded or a dropout going on at the switch is held and blends in
        /// when the input returns, as if cleanup had been on all along (#117). The filter restarts at
        /// the live rotation and fades in over <see cref="BlendSeconds"/>.
        /// </summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (value)
                {
                    if (_cleanFading)
                    {
                        StartCleanFade(1f); // 섞어 나가는 도중이었다: 섞인 데서 거꾸로 섞는다
                        return;
                    }
                    // 다 꺼져 있었다: 끈 동안 무대에 보인 자세(TrackShown)를 붙잡은 자세로 이어받는다. 가려진 뼈는
                    // 그 자세를 붙잡고 있다가, 끊긴 동안이면 메운 프레임으로 그 자세를 내다가 입력이 돌아올 때 처음부터
                    // 켜 둔 것처럼 섞는다(#117). 필터는 지금 입력에서 다시 시작하고, 필터 값으로는 입력 값에서
                    // BlendSeconds 동안 섞어 들어가 튀지 않는다.
                    _cleanFading = false;
                    _cleanStart = double.NaN;
                    _cleanMix = 1f;
                    _resumed = true;
                    ResetFilter();
                    _mix = 1f;
                    if (_smoothing)
                    {
                        _mixFrom = 1f;
                        _mixTo = 0f;
                        _fading = true;
                        _fadeStart = double.NaN; // starts at the next real frame
                    }
                    else StopFade();
                }
                else if (_hasOutput) StartCleanFade(0f);
                else Reset();
            }
        }

        /// <summary>
        /// The One Euro filter against jitter. On by default; off is cleanup as it was without it.
        /// The switch itself does not pop: turned off, the filters keep running while the output fades
        /// from filtered to live over <see cref="BlendSeconds"/>; turned on after that, every filter
        /// restarts at the live rotation. Turned on again during the fade, the output fades back from
        /// where it got to, since the filters are still running (#93).
        /// </summary>
        public bool Smoothing
        {
            get => _smoothing;
            set
            {
                if (_smoothing == value) return;
                _smoothing = value;
                var target = value ? 0f : 1f;
                if (_fading || (!value && _hasOutput))
                {
                    // 필터가 돌고 있다: 지금 섞인 만큼에서 반대쪽으로 다시 섞는다.
                    _mixFrom = _mix;
                    _mixTo = target;
                    _fading = true;
                    _fadeStart = double.NaN; // starts at the next real frame
                    return;
                }
                StopFade();
                if (value) ResetFilter(); // 필터가 쉬고 있었다: 지금 입력에서 다시 시작해 튀지 않는다
                _mix = target;
            }
        }

        /// <summary>
        /// The operator's request for the standby pose (#183). Off by default. On, the output blends
        /// from what the stage shows into the standby pose over <see cref="StandbyBlendSeconds"/> and
        /// stays there, whatever the input does, until it is switched off; off, it blends into the
        /// current input over <see cref="StandbyBlendSeconds"/> times the share of the standby pose
        /// still shown (1 s from the full standby pose, #236). Switched back during a blend, it turns
        /// around from where it got to. The hips keep the x and z shown when the blend in starts and rise or
        /// sink to <see cref="StandbyHipsHeight"/> with the rest of the pose.
        /// Independent of <see cref="Enabled"/>, and <see cref="Reset"/> keeps it.
        /// </summary>
        public bool Standby
        {
            get => _standby;
            set
            {
                if (_standby == value) return;
                _standby = value;
                // 입력 쪽에 다 돌아와 있었다면 엉덩이 위치를 다음 읽기에서 새로 잡는다. 섞는 도중이면 이전 값을 지켜 튀지 않는다.
                if (value && _standbyMix <= 0f) _captureStandbyHips = true;
                _standbyFrom = _standbyMix;
                _standbyTo = value ? 1f : 0f;
                _standbyFading = true;
                _standbyStart = double.NaN; // starts at the next read
            }
        }

        /// <summary>How much of the standby pose the output shows: 0 = the input, 1 = the standby pose.</summary>
        public float StandbyWeight => _standbyMix;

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

        /// <summary>
        /// A bone whose confidence falls below this is held like an occluded one. 0..1. With 0 here
        /// and a <see cref="ConfidenceHysteresis"/> of 0, any positive confidence is trusted (the rule
        /// before #165). Unusable values fall back to the default.
        /// </summary>
        public float ConfidenceThreshold
        {
            get => _confidenceThreshold;
            set => _confidenceThreshold = IsFinite(value) ? Mathf.Clamp01(value) : DefaultConfidenceThreshold;
        }

        /// <summary>
        /// How far above <see cref="ConfidenceThreshold"/> a held bone's confidence must rise to be
        /// trusted again. 0 or more; unusable values fall back to the default.
        /// </summary>
        public float ConfidenceHysteresis
        {
            get => _confidenceHysteresis;
            set => _confidenceHysteresis = IsFinite(value) ? Mathf.Max(0f, value) : DefaultConfidenceHysteresis;
        }

        /// <summary>True while reads return filled frames (a dropout is being covered).</summary>
        public bool IsFilling => _filling;

        /// <summary>Filled frames returned since this cleanup started.</summary>
        public int FilledFrameCount { get; private set; }

        /// <summary>Real frames whose hips jumped (<see cref="IsHipsJump"/>) and were not blended into.</summary>
        public int HipsJumpCount { get; private set; }

        /// <summary>
        /// Forgets the held pose and any blend. The next real frame passes through. A source switch
        /// does not call this while cleanup is on: it blends from the held pose instead (#181).
        /// </summary>
        public void Reset()
        {
            _hasOutput = false;
            _filling = false;
            _resumed = false;
            _switched = false;
            _source = null;
            _hipsBlendStart = double.NaN;
            _hasInputHips = false;
            _untracked = 0;
            _hipsUntracked = false;
            _cleanFading = false;
            _cleanStart = double.NaN;
            _cleanMix = _enabled ? 1f : 0f;
            StopFade();
            _mix = _smoothing ? 0f : 1f;
            for (var i = 0; i < BoneCount; i++)
            {
                _held[i] = false;
                _trusted[i] = false;
                _blendStart[i] = double.NaN;
            }
            ResetFilter();
        }

        // Updates and returns whether bone i is trusted at this confidence: a trusted bone stays
        // trusted down to the threshold, an untrusted one needs the threshold plus the hysteresis.
        // Confidence 0 (or NaN) is never trusted, whatever the threshold.
        bool Trust(int i, float confidence)
        {
            var needed = _trusted[i] ? _confidenceThreshold : _confidenceThreshold + _confidenceHysteresis;
            var trusted = confidence > 0f && confidence >= needed;
            _trusted[i] = trusted;
            return trusted;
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

        void StartCleanFade(float target)
        {
            _cleanFrom = _cleanMix;
            _cleanTo = target;
            _cleanFading = true;
            _cleanStart = double.NaN; // starts at the next real frame
        }

        // Advances the cleanup fade on a real frame and returns how much of the cleaned pose shows.
        float StepCleanMix(double now)
        {
            if (!_cleanFading) return _cleanMix;
            if (double.IsNaN(_cleanStart)) _cleanStart = now;
            var weight = BlendWeight(_cleanStart, now);
            _cleanMix = Mathf.Lerp(_cleanFrom, _cleanTo, weight);
            if (weight >= 1f)
            {
                _cleanFading = false;
                _cleanMix = _cleanTo;
            }
            return _cleanMix;
        }

        // destination holds the cleaned frame and _input the last raw one. Where both are usable, slerp
        // from raw to cleaned by mix; elsewhere keep the cleaned value (never blend a bad one).
        void MixWithRaw(MotionFrame destination, float mix)
        {
            for (var i = 0; i < BoneCount; i++)
            {
                if (!(destination.BoneConfidence[i] > 0f)) continue;
                var raw = _input.BoneRotations[i];
                if (_input.BoneConfidence[i] > 0f && TryNormalize(ref raw))
                    destination.BoneRotations[i] = Quaternion.Slerp(raw, destination.BoneRotations[i], mix);
            }
            var hips = _input.HipsPosition;
            if (IsFinite(hips)) destination.HipsPosition = Vector3.LerpUnclamped(hips, destination.HipsPosition, mix);
        }

        // While fully off, keeps in _output the pose a pass-through read leaves on the stage: the
        // retargeter keeps a bone's previous rotation when its confidence is 0 or its rotation is
        // unusable, and the previous hips position when it is not finite. A bone kept that way is held,
        // so switching cleanup on takes over from exactly what is shown (#117).
        void TrackShown(MotionFrame shown, double now)
        {
            for (var i = 0; i < BoneCount; i++)
            {
                var rotation = shown.BoneRotations[i];
                var confidence = shown.BoneConfidence[i];
                Trust(i, confidence); // 끈 동안에도 문턱 상태를 따라가, 켤 때 히스테리시스가 이어진다
                if (confidence > 0f && TryNormalize(ref rotation))
                {
                    _output.BoneRotations[i] = rotation;
                    _output.BoneConfidence[i] = Mathf.Min(confidence, 1f);
                    _held[i] = false;
                    continue;
                }
                if (_hasOutput && _output.BoneConfidence[i] > 0f)
                {
                    _held[i] = true;
                    continue;
                }
                _held[i] = false;
                _output.BoneRotations[i] = Quaternion.identity;
                _output.BoneConfidence[i] = 0f;
            }
            if (IsFinite(shown.HipsPosition)) _output.HipsPosition = shown.HipsPosition;
            else if (!_hasOutput) _output.HipsPosition = Vector3.zero;
            _output.UntrackedBones = shown.UntrackedBones;
            _output.HipsPositionUntracked = shown.HipsPositionUntracked;
            // 끈 동안 보인 것은 쉬는 자세가 아니다: 켜면 추적하지 않는 뼈는 거기서 쉬는 자세로 섞어 간다.
            _untracked = 0;
            _hipsUntracked = false;
            _output.SourceId = shown.SourceId;
            _output.Sequence = shown.Sequence;
            _output.SourceTime = shown.SourceTime;
            _output.ReceiveTime = shown.ReceiveTime;
            _output.Face.CopyFrom(shown.Face);
            _output.IsFilled = false;
            _hasOutput = true;
            _filling = false;
            if (IsFinite(now)) _lastRealTime = now;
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
            var fresh = ReadInput(source, now, destination);
            if (fresh) TrackStage(destination);
            if (!_standby && !_standbyFading) return fresh;
            if (!_hasStage) return false; // 아직 아무것도 보이지 않았다: 섞을 자세가 없다
            if (!fresh && !_standbyFading) return false; // 대기 자세에 머물러 있다: 새로 보일 것이 없다
            if (IsFinite(now)) _standbyLastNow = now;
            else now = _standbyLastNow;
            if (_captureStandbyHips)
            {
                _captureStandbyHips = false;
                _hasStandbyHips = IsFinite(_stage.HipsPosition);
                // x, z는 보이던 자리, 높이는 선 자세(#196): 웅크린 채 눌러도 편 다리가 바닥을 뚫지 않는다.
                if (_hasStandbyHips) _standbyHips = new Vector3(_stage.HipsPosition.x, StandbyHipsHeight, _stage.HipsPosition.z);
            }
            StepStandby(now);
            destination.CopyFrom(_stage);
            if (!fresh) destination.IsFilled = true; // 새 프레임이 없어 보인 자세를 다시 냈다
            ApplyStandby(destination, _standbyMix, _hasStandbyHips, _standbyHips);
            return true;
        }

        // Keeps in _stage what the stage shows after this frame: the retargeter applies a bone only
        // when its confidence is positive and its rotation usable, and the hips only when finite.
        void TrackStage(MotionFrame shown)
        {
            for (var i = 0; i < BoneCount; i++)
            {
                var rotation = shown.BoneRotations[i];
                var confidence = shown.BoneConfidence[i];
                if (!(confidence > 0f) || !TryNormalize(ref rotation)) continue;
                _stage.BoneRotations[i] = rotation;
                _stage.BoneConfidence[i] = Mathf.Min(confidence, 1f);
            }
            if (IsFinite(shown.HipsPosition)) _stage.HipsPosition = shown.HipsPosition;
            _stage.UntrackedBones = shown.UntrackedBones;
            _stage.HipsPositionUntracked = shown.HipsPositionUntracked;
            _stage.SourceId = shown.SourceId;
            _stage.Sequence = shown.Sequence;
            _stage.SourceTime = shown.SourceTime;
            _stage.ReceiveTime = shown.ReceiveTime;
            _stage.IsFilled = shown.IsFilled;
            _stage.Face.CopyFrom(shown.Face);
            _hasStage = true;
        }

        void StepStandby(double now)
        {
            if (!_standbyFading) return;
            if (double.IsNaN(_standbyStart)) _standbyStart = now;
            // 켤 때는 늘 1초. 끌 때는 남은 몫에 비례해 다 넘어간 데서 1초, 반쯤에서 0.5초다(#236).
            var seconds = _standbyTo > 0f ? StandbyBlendSeconds : StandbyBlendSeconds * _standbyFrom;
            var weight = Smoothstep(_standbyStart, now, seconds);
            _standbyMix = Mathf.Lerp(_standbyFrom, _standbyTo, weight);
            if (weight < 1f) return;
            _standbyFading = false;
            _standbyStart = double.NaN;
            _standbyMix = _standbyTo;
        }

        // destination holds what the stage shows (_stage). Slerps every bone toward the standby pose
        // and lerps the hips toward the standby hips (held x, z; standing height). A bone the stage never got starts at the T-pose
        // (identity), where the avatar's rig rests.
        static void ApplyStandby(MotionFrame destination, float mix, bool hasHips, Vector3 hips)
        {
            if (!(mix > 0f)) return;
            for (var i = 0; i < BoneCount; i++)
            {
                var from = destination.BoneConfidence[i] > 0f ? destination.BoneRotations[i] : Quaternion.identity;
                destination.BoneRotations[i] = mix >= 1f ? s_standby[i] : Quaternion.Slerp(from, s_standby[i], mix);
                if (!(destination.BoneConfidence[i] > 0f)) destination.BoneConfidence[i] = 1f;
            }
            if (hasHips) destination.HipsPosition = Vector3.LerpUnclamped(destination.HipsPosition, hips, mix);
        }

        // The read before the standby layer: cleanup, or the pass-through while it is off.
        bool ReadInput(IMotionSource source, double now, MotionFrame destination)
        {
            if (!_enabled && !_cleanFading)
            {
                _source = source; // 다시 켤 때 같은 소스면 끈 동안 보인 자세에서 이어 간다
                if (!ReadSource(source)) return false;
                destination.CopyFrom(_input);
                destination.IsFilled = false;
                TrackShown(destination, now);
                return true;
            }
            if (source != _source)
            {
                if (_enabled && _hasOutput)
                {
                    // 소스가 바뀌었다: 내보낸 자세를 붙잡고, 새 소스의 첫 실제 프레임을 끊김 복귀처럼 섞는다(#181).
                    // 섞는 시간만 SourceSwitchBlendSeconds(1초)다(#226).
                    // 그 전까지는 끊김과 같다. 믿었는지는 소스마다 따로라 새 소스의 뼈는 문턱 + 히스테리시스가 필요하다.
                    _source = source;
                    _switched = true;
                    for (var i = 0; i < BoneCount; i++) _trusted[i] = false;
                }
                else
                {
                    Reset(); // nothing shown yet, or off and fading out: the read passes through
                    _source = source;
                    if (!_enabled) return ReadInput(source, now, destination);
                }
            }
            if (!IsFinite(now)) now = _lastRealTime;

            if (ReadSource(source))
            {
                Clean(now);
                var mix = StepCleanMix(now);
                destination.CopyFrom(_output);
                if (mix < 1f) MixWithRaw(destination, mix);
                if (!_enabled && !_cleanFading)
                {
                    // faded out: from now on reads pass through, and only what they show is kept
                    Reset();
                    _source = source;
                    TrackShown(destination, now);
                }
                return true;
            }

            if (!_hasOutput || !(now - _lastRealTime > _gapSeconds)) return false;
            _filling = true;
            if (!_enabled) return false; // fading out: off has nothing new to show, the pose holds
            FilledFrameCount++;
            destination.CopyFrom(_output);
            if (_cleanMix < 1f) MixWithRaw(destination, _cleanMix);
            destination.IsFilled = true;
            return true;
        }

        // Reads the source into _input. The marks of ADR-0005 are cleared first: an adapter that measures
        // every bone never writes them, and the buffer may hold the previous source's.
        bool ReadSource(IMotionSource source)
        {
            _input.UntrackedBones = 0;
            _input.HipsPositionUntracked = false;
            return source.TryReadLatest(_input);
        }

        static BlendKind ReturnKind(bool switched, BlendKind running, double start) =>
            switched || (running == BlendKind.Switch && !double.IsNaN(start)) ? BlendKind.Switch : BlendKind.Return;

        // The blend an untracked bone or hips position starts on this real frame, or false for none:
        // into the rest pose when it was tracked, a source switch's, or a dropout's return that restarts
        // one still running with the same length.
        static bool UntrackedBlend(bool wasUntracked, bool switched, bool recovering, ref BlendKind kind, double start)
        {
            if (switched) kind = BlendKind.Switch;
            else if (!wasUntracked) kind = BlendKind.ToRest;
            else if (!recovering || double.IsNaN(start)) return false;
            return true;
        }

        void Clean(double now)
        {
            var switched = _switched && _hasOutput;
            var recovering = _filling || switched
                || (_resumed && _hasOutput && now - _lastRealTime > _gapSeconds);
            _filling = false;
            _resumed = false;
            _switched = false;
            var step = FilterStep(now);
            // After a dropout, or when the sender's clock jumped ahead (frames lost or skipped), the
            // frames are not consecutive: the filter restarts instead of smoothing across the gap.
            if (recovering || _input.SourceTime - _lastSourceTime > MaxFilterStep) ResetFilter();
            if (_fading && double.IsNaN(_fadeStart)) _fadeStart = now;
            var fade = _fading ? BlendWeight(_fadeStart, now) : 1f;
            var mix = _fading ? Mathf.Lerp(_mixFrom, _mixTo, fade) : _mix;
            var filtering = _fading || mix < 1f;
            _lastRealTime = now;
            _lastSourceTime = _input.SourceTime;

            var untrackedNow = _input.UntrackedBones;
            for (var i = 0; i < BoneCount; i++)
            {
                var bit = 1UL << i;
                var wasUntracked = (_untracked & bit) != 0;
                if ((untrackedNow & bit) != 0)
                {
                    // 이 입력이 재지 않는 뼈(ADR-0005): 대기 자세의 회전을 신뢰도 1로 낸다. 가림처럼 붙잡지 않는다.
                    _trusted[i] = false; // 다시 잴 때는 붙잡힌 뼈처럼 문턱 + 히스테리시스가 필요하다
                    _filterReady[i] = false;
                    if (UntrackedBlend(wasUntracked, switched, recovering, ref _blendKind[i], _blendStart[i]))
                    {
                        if (_hasOutput && _output.BoneConfidence[i] > 0f)
                        {
                            _blendFrom[i] = _output.BoneRotations[i];
                            _blendStart[i] = now;
                        }
                        else _blendStart[i] = double.NaN; // 보인 것이 없다: 바로 쉬는 자세다
                    }
                    var restWeight = BlendWeight(_blendStart[i], now, _blendKind[i]);
                    if (restWeight >= 1f) _blendStart[i] = double.NaN;
                    _output.BoneRotations[i] = restWeight >= 1f ? s_standby[i] : Quaternion.Slerp(_blendFrom[i], s_standby[i], restWeight);
                    _output.BoneConfidence[i] = 1f;
                    _held[i] = true; // 다시 재면 보인 쉬는 자세에서 섞어 돌아온다
                    continue;
                }

                var rotation = _input.BoneRotations[i];
                var confidence = _input.BoneConfidence[i];
                var trusted = Trust(i, confidence);
                if (trusted && !TryNormalize(ref rotation)) trusted = _trusted[i] = false;
                if (!trusted)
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
                    // 아직 끝나지 않은 소스 전환 섞기를 끊김 복귀가 다시 시작하면 1초를 이어 쓴다: 남은 차이를 0.3초에
                    // 몰면 바꾼 직후 끊긴 웹캠에서 다리가 한 프레임에 25°까지 꺾인다(#226). 가렸던 뼈는 붙잡힐 때
                    // 섞기가 지워져 0.3초다.
                    _blendKind[i] = ReturnKind(switched, _blendKind[i], _blendStart[i]);
                    _blendFrom[i] = _output.BoneRotations[i];
                    _blendStart[i] = now;
                }
                _held[i] = false;
                if (filtering)
                {
                    var filtered = Filter(i, rotation, step);
                    rotation = mix <= 0f ? filtered : Quaternion.Slerp(filtered, rotation, mix);
                }

                var weight = BlendWeight(_blendStart[i], now, _blendKind[i]);
                if (weight >= 1f) _blendStart[i] = double.NaN;
                _output.BoneRotations[i] = weight >= 1f ? rotation : Quaternion.Slerp(_blendFrom[i], rotation, weight);
                _output.BoneConfidence[i] = Mathf.Min(confidence, 1f);
            }

            _untracked = untrackedNow;
            _mix = mix;
            if (_fading && fade >= 1f)
            {
                StopFade();
                _mix = _mixTo;
                if (_mix >= 1f) ResetFilter(); // 필터가 쉰다. 다시 켜면 그때 입력에서 시작한다
            }

            var hips = _input.HipsPosition;
            if (_input.HipsPositionUntracked)
            {
                // 재지 않는 엉덩이 위치(ADR-0005): 원점, 선 높이. 점프가 아니고, 다시 잴 때도 점프로 보지 않는다.
                _hasInputHips = false;
                if (UntrackedBlend(_hipsUntracked, switched, recovering, ref _hipsBlendKind, _hipsBlendStart))
                {
                    _hipsBlendFrom = _output.HipsPosition;
                    _hipsBlendStart = _hasOutput ? now : double.NaN;
                }
                var rest = new Vector3(0f, StandbyHipsHeight, 0f);
                var weight = BlendWeight(_hipsBlendStart, now, _hipsBlendKind);
                if (weight >= 1f) _hipsBlendStart = double.NaN;
                _output.HipsPosition = weight >= 1f ? rest : Vector3.LerpUnclamped(_hipsBlendFrom, rest, weight);
            }
            else if (IsFinite(hips))
            {
                // 엉덩이가 같은 소스의 지난 실제 프레임에서 허용보다 멀리 뛰었으면(송신기의 클립 경계, #205) 섞지 않고
                // 그 자리로 보낸다. 섞으면 0.3초 동안 무대를 가로질러 미끄러진다. 무대가 같은 규칙으로 이 점프에서 컷한다.
                // 소스를 바꾼 첫 프레임은 점프로 보지 않고 전처럼 섞는다(#181).
                var jumped = !switched && _hasInputHips && IsHipsJump(_inputHips, hips, now - _inputHipsTime);
                _inputHips = hips;
                _inputHipsTime = now;
                _hasInputHips = true;
                if (jumped)
                {
                    _hipsBlendStart = double.NaN;
                    HipsJumpCount++;
                }
                else if (_hasOutput && (recovering || _hipsUntracked))
                {
                    _hipsBlendKind = ReturnKind(switched, _hipsBlendKind, _hipsBlendStart);
                    _hipsBlendFrom = _output.HipsPosition;
                    _hipsBlendStart = now;
                }
                var weight = BlendWeight(_hipsBlendStart, now, _hipsBlendKind);
                if (weight >= 1f) _hipsBlendStart = double.NaN;
                _output.HipsPosition = weight >= 1f ? hips : Vector3.LerpUnclamped(_hipsBlendFrom, hips, weight);
            }
            else if (!_hasOutput)
            {
                _output.HipsPosition = Vector3.zero;
            }

            _hipsUntracked = _input.HipsPositionUntracked;
            _output.UntrackedBones = _input.UntrackedBones;
            _output.HipsPositionUntracked = _input.HipsPositionUntracked;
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
        float BlendWeight(double start, double now) => Smoothstep(start, now, _blendSeconds);

        // The same for a held bone or the hips: a blend started on a source switch takes
        // SourceSwitchBlendSeconds (#226), one into the rest pose of an untracked bone StandbyBlendSeconds.
        float BlendWeight(double start, double now, BlendKind kind) =>
            Smoothstep(start, now, kind == BlendKind.Switch ? SourceSwitchBlendSeconds
                : kind == BlendKind.ToRest ? StandbyBlendSeconds : _blendSeconds);

        static float Smoothstep(double start, double now, float seconds)
        {
            if (double.IsNaN(start) || seconds <= 0f) return 1f;
            var t = (now - start) / seconds;
            if (!(t > 0.0)) return 0f;
            if (t >= 1.0) return 1f;
            var x = (float)t;
            return x * x * (3f - 2f * x);
        }
    }
}
