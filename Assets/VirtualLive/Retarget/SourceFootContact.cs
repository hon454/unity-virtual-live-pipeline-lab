using System;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;

namespace VirtualLive.Retarget
{
    /// <summary>Which feet are on the ground, as <see cref="FootLock"/> reads it every frame.</summary>
    public interface IFootContact
    {
        /// <summary>False when the input says nothing about the feet (no leg data): no foot is planted.</summary>
        bool Known { get; }

        /// <summary>Whether the left (true) or right (false) foot is on the ground.</summary>
        bool IsPlanted(bool left);
    }

    /// <summary>
    /// Thresholds of <see cref="SourceFootContact"/>, in source leg lengths
    /// (<see cref="AvatarCalibration.LegLength"/> of <see cref="AvatarCalibration.Source"/>) and leg
    /// lengths per second. Heights are the ankle above its T-pose height.
    /// </summary>
    [Serializable]
    public struct FootContactSettings
    {
        [Tooltip("원본 발목이 T자세 높이보다 원본 다리 길이의 이 몫 아래에 있어야 땅에 닿았다고 본다")]
        public float ContactHeight;

        [Tooltip("원본 발목의 수평 속도(다리 길이/초)가 이보다 느려야 땅에 닿았다고 본다")]
        public float ContactSpeed;

        [Tooltip("디딘 발은 원본 발목이 이만큼(다리 길이) 올라가면 뗀다")]
        public float ReleaseHeight;

        [Tooltip("디딘 발은 원본 수평 속도(다리 길이/초)가 이보다 빨라지면 뗀다")]
        public float ReleaseSpeed;

        [Tooltip("디딘 발은 원본 발목이 디딘 곳에서 이만큼(다리 길이) 멀어지면 뗀다")]
        public float ReleaseDistance;

        [Tooltip("원본 바닥 높이를 디딘 발목 높이로 따라가는 시간 상수(초)")]
        public float FloorSeconds;

        public const float DefaultContactHeight = 0.008f;
        public const float DefaultContactSpeed = 0.36f;
        public const float DefaultReleaseHeight = 0.012f;
        public const float DefaultReleaseSpeed = 0.72f;
        public const float DefaultReleaseDistance = 0.14f;
        public const float DefaultFloorSeconds = 2f;

        public static FootContactSettings Default => new FootContactSettings
        {
            ContactHeight = DefaultContactHeight,
            ContactSpeed = DefaultContactSpeed,
            ReleaseHeight = DefaultReleaseHeight,
            ReleaseSpeed = DefaultReleaseSpeed,
            ReleaseDistance = DefaultReleaseDistance,
            FloorSeconds = DefaultFloorSeconds,
        };

        /// <summary>The same settings with every unusable value (NaN, infinite, not positive) replaced by its default.</summary>
        public FootContactSettings Sanitized() => new FootContactSettings
        {
            ContactHeight = Positive(ContactHeight) ? ContactHeight : DefaultContactHeight,
            ContactSpeed = Positive(ContactSpeed) ? ContactSpeed : DefaultContactSpeed,
            ReleaseHeight = Positive(ReleaseHeight) ? ReleaseHeight : DefaultReleaseHeight,
            ReleaseSpeed = Positive(ReleaseSpeed) ? ReleaseSpeed : DefaultReleaseSpeed,
            ReleaseDistance = Positive(ReleaseDistance) ? ReleaseDistance : DefaultReleaseDistance,
            FloorSeconds = Positive(FloorSeconds) ? FloorSeconds : DefaultFloorSeconds,
        };

        static bool Positive(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && f > 0f;
    }

    /// <summary>
    /// Foot contact judged once per applied frame on the source pose, before any avatar
    /// (ARCHITECTURE.md "리타기팅" 발 고정). <see cref="HumanoidRetargeter"/> calls
    /// <see cref="Update"/> after writing the frame into <see cref="NormalizedHumanoidRig"/>; the
    /// ankles of that rig are the source feet. Height above the rig's T-pose ankle and smoothed
    /// horizontal speed are divided by the rig's leg length, so the result is the same for every
    /// avatar and every input with legs.
    /// <para>
    /// A foot plants when it is low and slow, and lifts when it rises, speeds up or drifts too far
    /// from where it planted (<see cref="FootContactSettings"/>, with hysteresis). Filled frames
    /// (a dropout) keep the last state. A frame without trusted legs (confidence 0, for example
    /// an upper-body webcam) makes <see cref="Known"/> false and lifts both feet. A hips jump
    /// (<see cref="MotionCleanup.IsHipsJump"/>, a clip boundary), a non-finite pose or a gap in
    /// time restarts the speed so the feet are judged afresh. No allocation, no exception.
    /// </para>
    /// </summary>
    public sealed class SourceFootContact : IFootContact
    {
        // FootLock와 같은 속도 평활 시간 상수(초).
        const float SpeedTimeConstant = 0.06f;
        // 프레임 사이가 이보다 길면 속도를 처음부터 잰다(초).
        const double MaxGapSeconds = 0.25;
        // 원본 바닥 높이의 한계(다리 길이). 연기자와 리그의 다리 차이가 이보다 크면 바닥을 여기서 멈춘다.
        const float MaxFloor = 0.1f;
        // 바닥을 따라갈 때 보는 발의 높이 한계(바닥 위, 다리 길이). 들어 올린 발은 보지 않되, 처음 바닥(0)에서 연기자와
        // 리그의 다리 차이(기본 클립 +2.7 cm, 0.03)만큼 뜬 발은 본다. 발끝으로 선 발(+5~7 cm)은 다른 발이 낮으면 지고,
        // 둘 다 발끝이면 FloorSeconds에 걸쳐 조금 오른다.
        const float FloorWindow = 0.07f;

        sealed class Foot
        {
            public readonly HumanBodyBones Upper, Lower, Ankle;
            public Vector3 Previous;
            public bool Planted;
            public Vector3 LockPoint;
            public float Height, Speed;
            public float Raw; // 리그 T자세 발목 위 높이(m), 바닥을 빼기 전

            public Foot(HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones ankle)
            {
                Upper = upper;
                Lower = lower;
                Ankle = ankle;
            }
        }

        readonly Foot _left = new Foot(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
        readonly Foot _right = new Foot(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
        FootContactSettings _settings = FootContactSettings.Default;
        bool _hasPrevious;
        double _previousTime;
        Vector3 _previousHips;

        public static readonly float LegLength = AvatarCalibration.Source.LegLength;

        public FootContactSettings Settings
        {
            get => _settings;
            set => _settings = value.Sanitized();
        }

        public bool Known { get; private set; }

        public bool IsPlanted(bool left) => Known && (left ? _left.Planted : _right.Planted);

        /// <summary>The source ankle above its T-pose height, in leg lengths (last judged frame).</summary>
        public float Height(bool left) => (left ? _left : _right).Height;

        /// <summary>The source ankle's smoothed horizontal speed, in leg lengths per second.</summary>
        public float Speed(bool left) => (left ? _left : _right).Speed;

        /// <summary>
        /// The source floor: how high a planted source ankle stands above the rig's T-pose ankle (m,
        /// source rig space). The standard frame carries no performer size, so a performer whose legs
        /// differ from the rig's stands with the rig's ankles off its T-pose height (+2.7 cm on the
        /// default clip). It follows the lower slow ankle (unless lifted well above the floor) over
        /// <see cref="FootContactSettings.FloorSeconds"/>;
        /// heights are judged above it, and calibrated targets are placed on it (#206). Starts at 0
        /// and is kept across <see cref="ResetState"/> and source switches (it then moves on slowly).
        /// </summary>
        public float FloorOffset { get; private set; }

        /// <summary>Forget both feet and the speed; the next frame is judged afresh.</summary>
        public void ResetState()
        {
            _hasPrevious = false;
            Known = false;
            Lift(_left);
            Lift(_right);
        }

        /// <summary>Put <see cref="FloorOffset"/> back to 0 (the rig's own floor), for a new performer or a repeatable test.</summary>
        public void ResetFloor() => FloorOffset = 0f;

        /// <summary>Judge <paramref name="frame"/>, already written into <paramref name="rig"/>.</summary>
        public void Update(NormalizedHumanoidRig rig, MotionFrame frame)
        {
            if (rig == null || frame == null) return;
            if (!HasLegs(frame, _left) || !HasLegs(frame, _right))
            {
                ResetState(); // 발 높이를 모르는 입력(웹캠 상체 등): 고정을 쉰다
                return;
            }
            if (frame.IsFilled && Known) return; // 끊긴 동안은 마지막 판정 그대로

            var root = rig.Root;
            var hips = frame.HipsPosition;
            var left = root.InverseTransformPoint(rig.GetBone(_left.Ankle).position);
            var right = root.InverseTransformPoint(rig.GetBone(_right.Ankle).position);
            if (!IsFinite(left) || !IsFinite(right) || !IsFinite(hips))
            {
                ResetState();
                return;
            }

            var dt = frame.SourceTime - _previousTime;
            var restart = !_hasPrevious || !(dt > 0.0 && dt <= MaxGapSeconds) || MotionCleanup.IsHipsJump(_previousHips, hips, dt);
            if (restart && _hasPrevious) Lift(_left, _right);
            Judge(_left, left, (float)dt, restart);
            Judge(_right, right, (float)dt, restart);
            if (!restart) FollowFloor((float)dt);
            _previousTime = frame.SourceTime;
            _previousHips = hips;
            _hasPrevious = true;
            Known = true;
        }

        void Judge(Foot foot, Vector3 ankle, float dt, bool restart)
        {
            var s = _settings;
            if (restart) foot.Speed = 0f;
            else
            {
                var dx = ankle.x - foot.Previous.x;
                var dz = ankle.z - foot.Previous.z;
                var raw = Mathf.Sqrt(dx * dx + dz * dz) / LegLength / dt;
                foot.Speed += (raw - foot.Speed) * (1f - Mathf.Exp(-dt / SpeedTimeConstant));
            }
            foot.Previous = ankle;
            foot.Raw = ankle.y - NormalizedHumanoidRig.AnkleHeight;
            foot.Height = (foot.Raw - FloorOffset) / LegLength;

            if (!foot.Planted)
            {
                // 처음 보는 프레임은 속도를 모르므로 디디지 않는다.
                if (!restart && foot.Height < s.ContactHeight && foot.Speed < s.ContactSpeed)
                {
                    foot.Planted = true;
                    foot.LockPoint = ankle;
                }
            }
            else
            {
                var dx = ankle.x - foot.LockPoint.x;
                var dz = ankle.z - foot.LockPoint.z;
                var drift = Mathf.Sqrt(dx * dx + dz * dz) / LegLength;
                if (foot.Height > s.ReleaseHeight || foot.Speed > s.ReleaseSpeed || drift > s.ReleaseDistance) foot.Planted = false;
            }
        }

        // 느린 발 중 낮은 쪽의 높이로 바닥을 천천히 옮긴다. 디딤 판정이 바닥에 기대므로 디딘 발만 보면 처음 바닥(0)에서
        // 발이 문턱 위에 있을 때 영영 디디지 못한다. 바닥에서 FloorWindow 넘게 뜬 발은 보지 않는다(들어 올린 발).
        // 둘 다 느리면 낮은 쪽이라 발끝으로 선 발이 바닥을 끌어올리지 않는다.
        void FollowFloor(float dt)
        {
            var s = _settings;
            var h = float.PositiveInfinity;
            if (IsFloorCandidate(_left, s)) h = _left.Raw;
            if (IsFloorCandidate(_right, s)) h = Mathf.Min(h, _right.Raw);
            if (float.IsPositiveInfinity(h)) return;
            var floor = FloorOffset + (h - FloorOffset) * (1f - Mathf.Exp(-dt / s.FloorSeconds));
            FloorOffset = Mathf.Clamp(floor, -MaxFloor * LegLength, MaxFloor * LegLength);
        }

        bool IsFloorCandidate(Foot foot, FootContactSettings s) =>
            foot.Speed < s.ContactSpeed && foot.Raw - FloorOffset < FloorWindow * LegLength;

        static void Lift(Foot a, Foot b = null)
        {
            a.Planted = false;
            a.Speed = 0f;
            if (b != null) Lift(b);
        }

        static bool HasLegs(MotionFrame frame, Foot foot) =>
            frame.GetConfidence(foot.Upper) > 0f && frame.GetConfidence(foot.Lower) > 0f && frame.GetConfidence(foot.Ankle) > 0f;

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }
}
