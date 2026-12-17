using System;
using UnityEngine;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// Parameters of <see cref="FootLock"/>. Lengths are meters, speeds meters per second, both in
    /// the avatar's root space scaled to the world. The defaults come from the ankle heights and
    /// speeds of the default dance clip on both stage avatars (PR for #86). The contact and release
    /// thresholds apply only to a lock without <see cref="FootLock.Contact"/>; the stage judges contact
    /// on the source instead (<see cref="SourceFootContact"/>, #206).
    /// </summary>
    [Serializable]
    public struct FootLockSettings
    {
        /// <summary>A foot can plant when its ankle is at most this far above its rest (T-pose) height.</summary>
        [Tooltip("발목이 기준(T자세) 높이보다 이만큼(m) 아래에 있어야 땅에 닿았다고 본다")]
        public float ContactHeight;

        /// <summary>...and its smoothed horizontal speed is below this.</summary>
        [Tooltip("발목의 수평 속도(m/s)가 이보다 느려야 땅에 닿았다고 본다")]
        public float ContactSpeed;

        /// <summary>A planted foot lifts when its ankle rises this far above its rest height.</summary>
        [Tooltip("고정된 발은 발목이 기준보다 이만큼(m) 올라가면 뗀다")]
        public float ReleaseHeight;

        /// <summary>...or its horizontal speed passes this.</summary>
        [Tooltip("고정된 발은 수평 속도(m/s)가 이보다 빨라지면 뗀다")]
        public float ReleaseSpeed;

        /// <summary>...or the animated ankle has drifted this far from the lock point.</summary>
        [Tooltip("고정된 발은 원래 발목이 고정 위치에서 이만큼(m) 멀어지면 뗀다")]
        public float ReleaseDistance;

        /// <summary>Time to blend a foot onto its lock point and off it again.</summary>
        [Tooltip("고정 위치로 섞어 들어가고 나오는 시간(초)")]
        public float BlendSeconds;

        /// <summary>
        /// The most a released foot may catch up with its animated path, on top of that path's own
        /// motion. A larger gap takes longer than <see cref="BlendSeconds"/> to close.
        /// </summary>
        [Tooltip("뗀 발이 원래 궤적을 따라잡는 최대 속도(m/s). 원래 움직임에 더해지는 몫이다")]
        public float CatchUpSpeed;

        /// <summary>The most the hips may be lowered so that a planted, straight leg still reaches the floor.</summary>
        [Tooltip("편 다리가 바닥에 닿도록 엉덩이를 내리는 최대 거리(m)")]
        public float MaxHipsDrop;

        /// <summary>How fast the hips drop may change.</summary>
        [Tooltip("엉덩이를 내리는 양이 바뀌는 최대 속도(m/s)")]
        public float HipsDropSpeed;

        public const float DefaultContactHeight = 0.045f;
        public const float DefaultContactSpeed = 0.3f;
        public const float DefaultReleaseHeight = 0.08f;
        public const float DefaultReleaseSpeed = 0.6f;
        public const float DefaultReleaseDistance = 0.12f;
        public const float DefaultBlendSeconds = 0.15f;
        public const float DefaultCatchUpSpeed = 0.5f;
        public const float DefaultMaxHipsDrop = 0.05f;
        public const float DefaultHipsDropSpeed = 0.3f;

        public static FootLockSettings Default => new FootLockSettings
        {
            ContactHeight = DefaultContactHeight,
            ContactSpeed = DefaultContactSpeed,
            ReleaseHeight = DefaultReleaseHeight,
            ReleaseSpeed = DefaultReleaseSpeed,
            ReleaseDistance = DefaultReleaseDistance,
            BlendSeconds = DefaultBlendSeconds,
            CatchUpSpeed = DefaultCatchUpSpeed,
            MaxHipsDrop = DefaultMaxHipsDrop,
            HipsDropSpeed = DefaultHipsDropSpeed,
        };

        /// <summary>The same settings with every unusable value (NaN, infinite, negative) replaced by its default.</summary>
        public FootLockSettings Sanitized()
        {
            return new FootLockSettings
            {
                ContactHeight = Or(ContactHeight, DefaultContactHeight),
                ContactSpeed = Positive(ContactSpeed) ? ContactSpeed : DefaultContactSpeed,
                ReleaseHeight = Or(ReleaseHeight, DefaultReleaseHeight),
                ReleaseSpeed = Positive(ReleaseSpeed) ? ReleaseSpeed : DefaultReleaseSpeed,
                ReleaseDistance = Positive(ReleaseDistance) ? ReleaseDistance : DefaultReleaseDistance,
                BlendSeconds = Positive(BlendSeconds) ? BlendSeconds : DefaultBlendSeconds,
                CatchUpSpeed = Positive(CatchUpSpeed) ? CatchUpSpeed : DefaultCatchUpSpeed,
                MaxHipsDrop = IsFinite(MaxHipsDrop) && MaxHipsDrop >= 0f ? MaxHipsDrop : DefaultMaxHipsDrop,
                HipsDropSpeed = Positive(HipsDropSpeed) ? HipsDropSpeed : DefaultHipsDropSpeed,
            };
        }

        static float Or(float f, float fallback) => IsFinite(f) ? f : fallback;

        static bool Positive(float f) => IsFinite(f) && f > 0f;

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
    }

    /// <summary>
    /// Foot locking on a humanoid's real bones, after its pose for this frame has been written
    /// (ARCHITECTURE.md "리타기팅", the stage's correction step). Call <see cref="Apply"/> once per frame.
    /// <para>
    /// Contact: with a <see cref="Contact"/> set, a foot plants and lifts when it says so (the stage
    /// judges the source pose, #206). Without one, a foot plants when its ankle is near its rest
    /// (T-pose) height above the root and moving slowly sideways; it lifts again when it rises, speeds up or drifts too far from where it
    /// planted (<see cref="FootLockSettings"/>, with hysteresis), and plants again only once fully
    /// released. A planted foot's ankle is held at the
    /// point where it planted, on the floor (rest height). Planting blends over
    /// <see cref="FootLockSettings.BlendSeconds"/>. A released foot follows its animated path plus the
    /// offset it had from it, and the offset shrinks over at least the same time and no faster than
    /// <see cref="FootLockSettings.CatchUpSpeed"/>, so a foot never jumps, even when the animated foot
    /// itself moves fast (a kick, the return from a dropout).
    /// </para>
    /// <para>
    /// Method: a two-bone IK per leg (upper leg, lower leg) puts the ankle on its target, bending the
    /// knee in the plane it already bends in; the foot keeps its animated world rotation. When a
    /// planted leg cannot reach the floor, the hips come down (at most
    /// <see cref="FootLockSettings.MaxHipsDrop"/>, rate-limited). A free foot follows its animated
    /// path but is kept above the floor.
    /// </para>
    /// <para>
    /// The pose it corrects must be rewritten every frame before <see cref="Apply"/> (UniVRM does
    /// this), so corrections never accumulate. No allocation and no exception per frame (invariant 5):
    /// non-finite input leaves the leg bones alone and resets the lock; the hips stay lowered by the
    /// current drop, which then moves at its usual rate. Switched off, the drop also eases out at
    /// that rate.
    /// </para>
    /// </summary>
    public sealed class FootLock
    {
        /// <summary>One leg's bones and lock state.</summary>
        public sealed class Leg
        {
            internal readonly Transform Upper, Lower, Foot;
            internal readonly float RestHeight;
            internal Vector3 Previous;
            internal bool HasPrevious;
            internal float SmoothedSpeed;
            internal Vector3 LockPoint;
            internal Vector3 ReleaseOffset;
            internal float ReleaseRate;

            internal Leg(Transform upper, Transform lower, Transform foot, float restHeight)
            {
                Upper = upper;
                Lower = lower;
                Foot = foot;
                RestHeight = restHeight;
            }

            /// <summary>The ankle's rest height in root space (the floor contact height).</summary>
            public float RestAnkleHeight => RestHeight;

            /// <summary>Whether the foot is judged to be on the ground.</summary>
            public bool Planted { get; internal set; }

            /// <summary>How much the lock point holds the ankle, 0 (animated) to 1 (locked).</summary>
            public float Weight { get; internal set; }

            /// <summary>Horizontal ankle speed of the animated pose, smoothed (m/s).</summary>
            public float Speed => SmoothedSpeed;

            /// <summary>The animated ankle this frame, before correction, in root space.</summary>
            public Vector3 AnimatedAnkle => Previous;

            internal void ResetState()
            {
                ReleaseOffset = Vector3.zero;
                HasPrevious = false;
                SmoothedSpeed = 0f;
                Planted = false;
                Weight = 0f;
            }
        }

        // 속도 추정의 시간 상수. 입력(30 fps)보다 Unity 프레임이 잦으면 프레임마다 0과 2배를 오간다.
        const float SpeedTimeConstant = 0.06f;
        const float ReachRatio = 0.9995f;

        /// <summary>
        /// Switching the lock on or off fades it in or out over this time, like the cleanup switches.
        /// One fade only, so the knees do not swing from two overlapping blends (#93).
        /// </summary>
        public const float SwitchSeconds = 0.3f;

        readonly Transform _root;
        readonly Transform _hips;
        FootLockSettings _settings = FootLockSettings.Default;
        bool _entering;
        float _active;
        bool _started; // 첫 Apply에서 _active를 Enabled에 맞춘다. 섞기는 그 뒤 켜고 끌 때만 돈다

        public FootLock(Transform root, Transform hips, Leg left, Leg right)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _hips = hips ?? throw new ArgumentNullException(nameof(hips));
            Left = left ?? throw new ArgumentNullException(nameof(left));
            Right = right ?? throw new ArgumentNullException(nameof(right));
        }

        /// <summary>A leg from its bones; <paramref name="restAnkleHeight"/> is the ankle height above the root in T-pose, root space.</summary>
        public static Leg CreateLeg(Transform upperLeg, Transform lowerLeg, Transform foot, float restAnkleHeight)
        {
            if (upperLeg == null || lowerLeg == null || foot == null) throw new ArgumentNullException(nameof(foot));
            return new Leg(upperLeg, lowerLeg, foot, restAnkleHeight);
        }

        public Leg Left { get; }
        public Leg Right { get; }

        /// <summary>
        /// On by default. Switching fades the whole correction in or out over <see cref="SwitchSeconds"/>:
        /// while fading out no foot plants anew and planted feet keep their lock until it is out; while
        /// fading in, only feet that plant in its first frame are locked (at once, the fade brings them
        /// in); the others wait until it is in.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>How much the correction applies, 0 to 1. Follows <see cref="Enabled"/> over <see cref="SwitchSeconds"/>.</summary>
        public float Active => _active;

        /// <summary>How far the hips are lowered this frame (m).</summary>
        public float HipsDrop { get; private set; }

        public FootLockSettings Settings
        {
            get => _settings;
            set => _settings = value.Sanitized();
        }

        /// <summary>
        /// Where contact comes from. Null (the default) judges each foot on this avatar with the
        /// contact and release thresholds of <see cref="Settings"/>. Set, it decides when each foot
        /// plants and lifts (on the stage, <see cref="SourceFootContact"/>: the source pose, the same
        /// for every avatar, #206); this lock still blends, holds the plant point and lowers the hips.
        /// While it is not <see cref="IFootContact.Known"/> no foot plants.
        /// </summary>
        public IFootContact Contact { get; set; }

        /// <summary>Forget the lock points and speeds (the next frame starts unlocked).</summary>
        public void ResetState()
        {
            Left.ResetState();
            Right.ResetState();
            HipsDrop = 0f;
            _active = Enabled ? 1f : 0f;
            _started = true;
        }

        /// <summary>Correct this frame's pose. <paramref name="deltaTime"/> is the frame time in seconds.</summary>
        public void Apply(float deltaTime)
        {
            if (_root == null || _hips == null) return;
            var dt = IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
            var s = _settings;
            var scale = Mathf.Abs(_root.lossyScale.y);
            if (!IsFinite(scale) || scale < 1e-6f) return;

            // 켜고 끄기(#93)는 보정 전체를 SwitchSeconds에 걸쳐 한 번만 섞는다. 디딤·뗌의 섞기(BlendSeconds)와 겹치면
            // 무릎이 IK로 한 번에 굽거나 펴지며 프레임에 3 cm 가까이 움직였다. 그래서 끄는 동안은 새로 디디지 않고
            // 디딘 발은 평소 뗌 판정대로 두며, 켜는 동안 디딘 발은 바로 다 고정한다(Sense).
            if (!_started)
            {
                // 처음 상태는 Enabled 그대로다. 꺼진 채로 만든 무대가 첫 0.3초 동안 빠져나가며 다리 IK를 돌지 않고,
                // 켜진 채로 만든 무대가 첫 0.3초 동안 들어오지 않는다(#93 검증).
                _active = Enabled ? 1f : 0f;
                _started = true;
            }
            _entering = Enabled && _active <= 0f;
            _active = Mathf.MoveTowards(_active, Enabled ? 1f : 0f, dt / SwitchSeconds);

            if (!(Sense(Left, dt, scale, s) & Sense(Right, dt, scale, s)))
            {
                // 유한하지 않은 자세: 다리 뼈를 건드리지 않고 다음 프레임에 처음부터 본다. 엉덩이 내림은 남겨 둔다.
                // 0으로 되돌리면 다음 프레임에 엉덩이가 한 번에 MaxHipsDrop만큼 튀어 오른다(#91). 남겨 두면
                // 다음 프레임부터 HipsDropSpeed로 필요한 만큼으로 옮겨 간다. 엉덩이 위치가 유한하면 이 프레임에도
                // 내린 채로 두어, 깨진 한 프레임만 엉덩이가 올라갔다 내려오지 않게 한다(#93).
                Left.ResetState();
                Right.ResetState();
                LowerHips();
                return;
            }
            if (_active <= 0f)
            {
                // 다 꺼졌다: 디딘 곳을 잊는다. 다시 켜면 처음부터 본다.
                Left.Planted = Right.Planted = false;
                Left.Weight = Right.Weight = 0f;
                // 꺼진 뒤에도 남은 엉덩이 내림은 HipsDropSpeed로 0까지 옮긴다. 0으로 바로 두면 끄는 섞기가 끝날 때
                // 엉덩이가 남은 만큼 한 번에 올라간다(#93).
                HipsDrop = Mathf.MoveTowards(HipsDrop, 0f, s.HipsDropSpeed * dt);
                LowerHips();
                return;
            }

            var targetLeft = Target(Left);
            var targetRight = Target(Right);

            // 고정한 발이 편 다리로도 닿지 않으면 엉덩이를 내린다.
            var up = _root.up;
            var needed = Mathf.Max(NeededDrop(Left, targetLeft, up), NeededDrop(Right, targetRight, up));
            needed = Mathf.Min(needed, s.MaxHipsDrop) * _active;
            HipsDrop = dt > 0f ? Mathf.MoveTowards(HipsDrop, needed, s.HipsDropSpeed * dt) : HipsDrop;

            var leftFoot = Left.Foot.rotation;
            var rightFoot = Right.Foot.rotation;
            LowerHips();
            Solve(Left, targetLeft);
            Solve(Right, targetRight);
            Left.Foot.rotation = leftFoot;
            Right.Foot.rotation = rightFoot;
        }

        // 이 프레임의 엉덩이를 HipsDrop만큼 내린다. 위치가 유한하지 않으면 건드리지 않는다.
        void LowerHips()
        {
            if (!(HipsDrop > 0f)) return;
            var lowered = _hips.position - _root.up * HipsDrop;
            if (IsFinite(lowered)) _hips.position = lowered;
        }

        // 원래 발목을 읽고 속도와 땅에 닿음을 갱신한다. 유한하지 않으면 false.
        bool Sense(Leg leg, float dt, float scale, FootLockSettings s)
        {
            var ankle = _root.InverseTransformPoint(leg.Foot.position);
            if (!IsFinite(ankle)) return false;
            if (leg.HasPrevious && dt > 0f)
            {
                var dx = ankle.x - leg.Previous.x;
                var dz = ankle.z - leg.Previous.z;
                var raw = Mathf.Sqrt(dx * dx + dz * dz) * scale / dt;
                leg.SmoothedSpeed += (raw - leg.SmoothedSpeed) * (1f - Mathf.Exp(-dt / SpeedTimeConstant));
            }
            leg.Previous = ankle;
            leg.HasPrevious = true;

            var height = (ankle.y - leg.RestHeight) * scale;
            var wasPlanted = leg.Planted;
            var contact = Contact;
            if (!leg.Planted)
            {
                // 다 풀린 뒤에만 다시 디딘다. 섞여 나가는 중에 다시 고정하면, 천천히 밀리는 발이 놓친 거리를
                // 따라잡지 못하고 조금씩 끌려가며 떨린다. 끄는 동안과 켜는 도중에는 새로 디디지 않는다(켜는 첫 프레임은 된다).
                var mayPlant = Enabled && (_active >= 1f || _entering);
                var touches = contact != null
                    ? contact.Known && contact.IsPlanted(leg == Left)
                    : height < s.ContactHeight && leg.SmoothedSpeed < s.ContactSpeed;
                if (mayPlant && leg.Weight <= 0f && touches)
                {
                    leg.LockPoint = new Vector3(ankle.x, leg.RestHeight, ankle.z);
                    leg.Planted = true;
                }
            }
            else if (contact != null)
            {
                // 원본 판정(#206): 원본이 뗀 발을 뗀다. 아바타 쪽 문턱은 보지 않아 두 아바타가 같은 때 딛고 뗀다.
                if (!contact.Known || !contact.IsPlanted(leg == Left)) leg.Planted = false;
            }
            else
            {
                var dx = ankle.x - leg.LockPoint.x;
                var dz = ankle.z - leg.LockPoint.z;
                var drift = Mathf.Sqrt(dx * dx + dz * dz) * scale;
                if (height > s.ReleaseHeight || leg.SmoothedSpeed > s.ReleaseSpeed || drift > s.ReleaseDistance)
                    leg.Planted = false;
            }
            if (wasPlanted && !leg.Planted) Release(leg, ankle, scale, s);
            // 켜는 첫 프레임에 디딘 발은 바로 다 고정한다. 들어오는 몫은 켜기 섞기(_active) 하나가 맡는다.
            if (leg.Planted && _active < 1f) leg.Weight = 1f;
            else leg.Weight = Mathf.MoveTowards(leg.Weight, leg.Planted ? 1f : 0f, leg.Planted ? dt / s.BlendSeconds : dt * leg.ReleaseRate);
            return true;
        }

        // 뗄 때: 지금 보이는 발목과 원래 발목의 차이를 남기고, 그 차이를 원래 궤적 위에서 줄인다.
        // 고정 위치로 lerp하면 빨리 움직이는 발을 섞는 끝에 한 번에 따라잡아 원래보다 크게 튄다.
        static void Release(Leg leg, Vector3 ankle, float scale, FootLockSettings s)
        {
            leg.ReleaseOffset = (leg.LockPoint - ankle) * leg.Weight;
            leg.Weight = leg.Weight > 0f ? 1f : 0f;
            var seconds = Mathf.Max(s.BlendSeconds, leg.ReleaseOffset.magnitude * scale / s.CatchUpSpeed);
            leg.ReleaseRate = 1f / seconds;
        }

        // 이 프레임에 발목을 둘 곳(세계 좌표).
        Vector3 Target(Leg leg)
        {
            var ankle = leg.Previous;
            var local = leg.Planted
                ? Vector3.Lerp(ankle, leg.LockPoint, leg.Weight)
                : ankle + leg.ReleaseOffset * leg.Weight;
            if (local.y < leg.RestHeight) local.y = leg.RestHeight; // 바닥 아래로 내려가지 않는다
            local = Vector3.Lerp(ankle, local, _active);
            return _root.TransformPoint(local);
        }

        // 다리를 다 펴도 target에 닿으려면 엉덩이를 얼마나 내려야 하는지(m). 이미 닿으면 0.
        static float NeededDrop(Leg leg, Vector3 target, Vector3 up)
        {
            if (leg.Weight <= 0f) return 0f;
            var a = leg.Upper.position;
            var reach = ((leg.Lower.position - a).magnitude + (leg.Foot.position - leg.Lower.position).magnitude) * ReachRatio;
            var d = target - a;
            var dist = d.magnitude;
            if (dist <= reach) return 0f;
            var dy = Vector3.Dot(d, up);
            var disc = dy * dy - (dist * dist - reach * reach);
            var drop = disc >= 0f ? -dy - Mathf.Sqrt(disc) : -dy;
            return IsFinite(drop) && drop > 0f ? drop * leg.Weight : 0f;
        }

        // 두 뼈 IK: 무릎을 지금 굽은 평면 안에서 굽혀 발목을 target에 둔다. 닿지 않으면 그 방향으로 편다.
        void Solve(Leg leg, Vector3 target)
        {
            var a = leg.Upper.position;
            var b = leg.Lower.position;
            var c = leg.Foot.position;
            var upper = (b - a).magnitude;
            var lower = (c - b).magnitude;
            var toTarget = target - a;
            var dist = toTarget.magnitude;
            if (upper < 1e-5f || lower < 1e-5f || dist < 1e-5f) return;
            var dir = toTarget / dist;
            dist = Mathf.Clamp(dist, Mathf.Abs(upper - lower) + 1e-4f, (upper + lower) * ReachRatio);

            var bend = b - a;
            bend -= Vector3.Dot(bend, dir) * dir;
            if (bend.sqrMagnitude < 0.0025f * upper * upper)
            {
                // 다리가 거의 곧으면 지금 무릎 방향이 불안정하다. 아바타 앞쪽으로 굽힌다.
                bend = _root.forward - Vector3.Dot(_root.forward, dir) * dir;
                if (bend.sqrMagnitude < 1e-8f) return;
            }
            bend.Normalize();

            var along = (upper * upper - lower * lower + dist * dist) / (2f * dist);
            var height = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            var knee = a + dir * along + bend * height;
            var ankle = a + dir * dist;
            if (!IsFinite(knee) || !IsFinite(ankle)) return;

            leg.Upper.rotation = Quaternion.FromToRotation(b - a, knee - a) * leg.Upper.rotation;
            b = leg.Lower.position;
            c = leg.Foot.position;
            leg.Lower.rotation = Quaternion.FromToRotation(c - b, ankle - b) * leg.Lower.rotation;
        }

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }
}
