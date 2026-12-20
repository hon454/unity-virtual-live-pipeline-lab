using UnityEngine;
using static VirtualLive.Input.MotionMath;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// Keeps a target's hands beside its own face when the source's hands are beside the source face
    /// (ARCHITECTURE.md "리타기팅" 손 위치, #231).
    /// <para>
    /// Retargeting moves bone directions, so a wrist lands where the source arm's directions take it
    /// from the target's shoulder. The stage avatars have big heads for their shoulders (half width
    /// 0.10 m against shoulder joints at ±0.08 and ±0.13 m) and their chins only 6.3 and 7.2 cm above
    /// the shoulder joints, where the source rig's head is about half as wide as its shoulders and its
    /// chin 11 cm above them. Hands a person holds beside the face, wrists outside the shoulders, then come
    /// to the avatar's chin with the fingers over it.
    /// </para>
    /// <para>
    /// How far each hand is from the face sideways is measured on the source rig (its palm, wrist to
    /// knuckles) against <see cref="HeadShape.Source"/> and on the target (wrist to fingertip) against
    /// its <see cref="HeadShape"/>, along the shoulder line and only for the part of the hand level with
    /// the head. When the source
    /// hand is clear of its face, the target hand is moved out along its shoulder line until it is as
    /// clear (the source gap times the arm-length ratio, at most <see cref="MaxGap"/>). A source hand
    /// below the chin counts as clear (an avatar with a short neck brings such a hand to its chin); one
    /// above the head counts by its sideways gap only, so hands joined overhead stay joined. A hand
    /// already that clear, a source hand touching or crossing its face, and a target hand away from the
    /// head's height are left as the muscle pose put them. The elbow follows with a two-bone IK in the plane the arm
    /// is bent in now, then the whole arm turns out about the body's front-back axis at the shoulder by as much as
    /// that IK narrowed the upper arm's abduction, until the wrist has risen 1 cm (#272); the hand keeps its local
    /// rotation. The move fades in over the first
    /// <see cref="FadeGap"/> of source gap and changes by at most <see cref="MaxMoveSpeed"/>, so it does
    /// not jump when a hand comes off the face or sweeps past it.
    /// No allocation; a degenerate or non-finite arm is left alone.
    /// </para>
    /// </summary>
    public static class HandPlacement
    {
        /// <summary>Largest gap between hand and face the target is moved out to (meters, world).</summary>
        public const float MaxGap = 0.06f;

        /// <summary>Source gap over which the move fades in from nothing (meters).</summary>
        public const float FadeGap = 0.02f;

        /// <summary>Longest move of one wrist out along the shoulder line (meters).</summary>
        public const float MaxMove = 0.15f;

        /// <summary>
        /// Fastest a wrist's move changes (meters per second of source time), as fast as the foot lock
        /// lets a released foot catch up (ARCHITECTURE.md "발 고정" 섞기).
        /// </summary>
        public const float MaxMoveSpeed = 0.5f;

        /// <summary>
        /// A point this far above or below the head counts as away from it; between, its gap is
        /// counted partly (meters).
        /// </summary>
        public const float HeightMargin = 0.05f;

        /// <summary>
        /// The source rig has no fingers: its palm (wrist to knuckles of an adult) reaches this far along
        /// the hand bone (meters). Only the palm is measured on the source, because the source's hand
        /// direction is the least sure part of it (the webcam's hand follows the forearm, #229); the
        /// target's whole hand, fingers included, is kept off its face.
        /// </summary>
        public const float SourcePalmLength = 0.09f;

        // 할선법으로 한 번 더 고치는 남은 간격 차이(미터).
        const float SettleGap = 0.005f;

        // 머리 높이에서 벗어난 점이 얻는 간격(얼굴에서 충분히 먼 것으로 친다).
        const float AwayGap = 0.2f;
        const float ReachRatio = 0.999f;

        // 위팔 벌림을 되돌리는 돌림이 손목 높이를 바꿔도 되는 거리(미터). 손목 높이는 #233에서 사람에 맞췄다.
        const float MaxWristRise = 0.01f;

        // 위팔이 몸 정면 평면에 이만큼(위팔 길이 비)도 비치지 않으면 벌림을 지키지 않는다.
        const float MinFrontal = 0.25f;
        const float MinLength = 1e-4f;

        /// <summary>One arm's bones. <see cref="Side"/> is +1 for the right arm, -1 for the left.</summary>
        public readonly struct Arm
        {
            public Arm(float side, Transform upper, Transform lower, Transform hand, Transform fingerMiddle = null,
                Transform fingerEnd = null, Vector3 handAxis = default, float handLength = 0f)
            {
                Side = side;
                Upper = upper;
                Lower = lower;
                Hand = hand;
                FingerMiddle = fingerMiddle;
                FingerEnd = fingerEnd;
                HandAxis = handAxis;
                HandLength = handLength;
            }

            public float Side { get; }
            public Transform Upper { get; }
            public Transform Lower { get; }
            public Transform Hand { get; }

            /// <summary>Middle finger intermediate and distal bones: the fingertip is one more segment past the distal.</summary>
            public Transform FingerMiddle { get; }
            public Transform FingerEnd { get; }

            /// <summary>Without fingers: the hand's axis (hand local) and length to the fingertip.</summary>
            public Vector3 HandAxis { get; }
            public float HandLength { get; }

            public bool IsValid => Upper != null && Lower != null && Hand != null;

            /// <summary>Shoulder joint to elbow plus elbow to wrist, world units.</summary>
            public float Length =>
                (Lower.position - Upper.position).magnitude + (Hand.position - Lower.position).magnitude;

            /// <summary>The fingertip, world: past the middle finger, along the hand axis, or on from the forearm.</summary>
            public Vector3 Tip
            {
                get
                {
                    if (FingerMiddle != null && FingerEnd != null)
                    {
                        var end = FingerEnd.position;
                        return end + (end - FingerMiddle.position);
                    }
                    var wrist = Hand.position;
                    if (HandLength > 0f) return wrist + Hand.rotation * HandAxis * HandLength;
                    return wrist + (wrist - Lower.position) * 0.4f;
                }
            }

            public static Arm Of(Animator animator, bool right)
            {
                if (animator == null || !animator.isHuman) return default;
                Transform B(HumanBodyBones left, HumanBodyBones r) => animator.GetBoneTransform(right ? r : left);
                return new Arm(right ? 1f : -1f,
                    B(HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm),
                    B(HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm),
                    B(HumanBodyBones.LeftHand, HumanBodyBones.RightHand),
                    B(HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.RightMiddleIntermediate),
                    B(HumanBodyBones.LeftMiddleDistal, HumanBodyBones.RightMiddleDistal));
            }
        }

        /// <summary>The bones the body frame and the head are measured from.</summary>
        public readonly struct Body
        {
            public Body(Transform root, Transform hips, Transform neck, Transform head)
            {
                Root = root;
                Hips = hips;
                Neck = neck;
                Head = head;
            }

            public Transform Root { get; }
            public Transform Hips { get; }
            public Transform Neck { get; }
            public Transform Head { get; }

            public bool IsValid => Root != null && Hips != null && Neck != null && Head != null;

            public static Body Of(Animator animator, Transform root) => animator != null && animator.isHuman
                ? new Body(root, animator.GetBoneTransform(HumanBodyBones.Hips), animator.GetBoneTransform(HumanBodyBones.Neck),
                    animator.GetBoneTransform(HumanBodyBones.Head))
                : default;
        }

        /// <summary>
        /// The source's hands in one frame, measured once and used for every target: each hand's gap
        /// from the face (negative when it covers or crosses it) and each arm's length, world units.
        /// </summary>
        public struct Source
        {
            public bool Valid;
            public float GapLeft, GapRight;
            public float LengthLeft, LengthRight;

            public static Source Measure(Arm left, Arm right, Body body, HeadShape head)
            {
                var s = new Source();
                if (!left.IsValid || !right.IsValid || !body.IsValid || !head.IsValid) return s;
                if (!Frame(left, right, body, out var x, out var up)) return s;
                var h = head.Scaled(Mathf.Abs(body.Root.lossyScale.y));
                s.GapLeft = Gap(left, body.Head.position, x, up, h);
                s.GapRight = Gap(right, body.Head.position, x, up, h);
                s.LengthLeft = left.Length;
                s.LengthRight = right.Length;
                s.Valid = IsFinite(s.GapLeft) && IsFinite(s.GapRight) && s.LengthLeft > MinLength && s.LengthRight > MinLength &&
                          IsFinite(s.LengthLeft) && IsFinite(s.LengthRight);
                return s;
            }
        }

        /// <summary>
        /// Moves a target's hands (posed by the muscle pose already) out beside its face as far as the
        /// source's are. <paramref name="movedLeft"/> and <paramref name="movedRight"/> come in as each
        /// wrist's move on the previous frame and go out as this frame's (outward along the shoulder
        /// line, world units); a move changes by at most <paramref name="maxStep"/> from the previous
        /// one, so a hand sweeping past the face is not thrown out and back in one frame.
        /// </summary>
        public static void Apply(in Source source, Arm left, Arm right, Body body, HeadShape head, float maxStep,
            ref float movedLeft, ref float movedRight)
        {
            if (!source.Valid || !left.IsValid || !right.IsValid || !body.IsValid || !head.IsValid ||
                !Frame(left, right, body, out var x, out var up))
            {
                movedLeft = movedRight = 0f;
                return;
            }
            var h = head.Scaled(Mathf.Abs(body.Root.lossyScale.y));
            var headPosition = body.Head.position;
            if (!(maxStep >= 0f)) maxStep = 0f;
            movedLeft = Place(left, source.GapLeft, left.Length / source.LengthLeft, headPosition, x, up, h, body.Root,
                movedLeft, maxStep);
            movedRight = Place(right, source.GapRight, right.Length / source.LengthRight, headPosition, x, up, h, body.Root,
                movedRight, maxStep);
        }

        // 원본 손이 얼굴에서 떨어진 만큼(팔 길이 비, 많아야 MaxGap) 목표 손도 떨어지게 손목을 어깨선 따라 밖으로 옮긴다.
        // IK 뒤에는 아래팔이 서면서 손끝이 손목보다 더 나가므로, 가장 모자란 점으로 한 번 더 할선법을 써서 맞춘다.
        // 옮기는 거리는 앞 프레임에서 maxStep 넘게 바뀌지 않는다. 돌려주는 값은 손목을 옮긴 거리다.
        static float Place(Arm arm, float sourceGap, float armRatio, Vector3 head, Vector3 x, Vector3 up, HeadShape h,
            Transform root, float previous, float maxStep)
        {
            if (!IsFinite(previous)) previous = 0f;
            var outward = x * arm.Side;
            var wrist = arm.Hand.position;
            var elbow = arm.Lower.position;
            var upperRotation = arm.Upper.localRotation;
            var lowerRotation = arm.Lower.localRotation;
            var fade = IsFinite(armRatio) ? Mathf.Clamp01(sourceGap / FadeGap) : 0f;
            var wantedGap = Mathf.Min(sourceGap * armRatio, MaxGap);
            var wanted = 0f;
            var solved = 0f;
            if (fade > 0f)
            {
                var short0 = Shortfall(arm, wantedGap, head, x, up, h, out var point);
                if (short0 > MinLength)
                {
                    // 그 점이 모자란 거리를 (1 - fade)배로 줄이는 이동. 처음 어림은 손목을 옮긴 만큼 그 점도 옮긴다고 본다.
                    var goal = (1f - fade) * short0;
                    wanted = Mathf.Min(short0 - goal, MaxMove);
                    Solve(arm, wrist + outward * wanted, elbow, outward, up, root);
                    solved = wanted;
                    var short1 = PointError(arm, point, wantedGap, head, x, up, h);
                    var gained = short0 - short1;
                    if (gained > MinLength && IsFinite(gained) && Mathf.Abs(short1 - goal) > SettleGap)
                        wanted = Mathf.Clamp(wanted * (short0 - goal) / gained, 0f, MaxMove);
                }
            }
            var move = Mathf.Clamp(Mathf.Clamp(wanted, previous - maxStep, previous + maxStep), 0f, MaxMove);
            if (!IsFinite(move)) move = 0f;
            if (move != solved)
            {
                // 원래 팔로 되돌린 뒤 다시 푼다. 풀이가 지난 풀이를 거치지 않아 같은 move면 같은 팔이 된다.
                if (solved > 0f)
                {
                    arm.Upper.localRotation = upperRotation;
                    arm.Lower.localRotation = lowerRotation;
                }
                if (move > 0f) Solve(arm, wrist + outward * move, elbow, outward, up, root);
            }
            return move;
        }

        // 목표 손이 원하는 간격에 못 미치는 거리(가장 모자란 점). 손의 점마다 머리 높이에 든 정도를 곱해, 머리 높이를
        // 벗어난 손은 0이다. point: 0 손목, 1 가운데, 2 손끝.
        static float Shortfall(Arm arm, float wantedGap, Vector3 head, Vector3 x, Vector3 up, HeadShape h, out int point)
        {
            point = 0;
            var worst = 0f;
            for (var i = 0; i < 3; i++)
            {
                var e = PointError(arm, i, wantedGap, head, x, up, h);
                if (e <= worst) continue;
                worst = e;
                point = i;
            }
            return worst;
        }

        // 한 점이 원하는 간격에 못 미치는 거리 × 머리 높이에 든 정도. 넘치면 음수다(할선법이 되돌아오게).
        static float PointError(Arm arm, int point, float wantedGap, Vector3 head, Vector3 x, Vector3 up, HeadShape h)
        {
            var wrist = arm.Hand.position;
            var p = point == 0 ? wrist : point == 1 ? 0.5f * (wrist + arm.Tip) : arm.Tip;
            var d = p - head;
            var gap = arm.Side * Vector3.Dot(d, x) - h.HalfWidth;
            return Level(d, up, h) * (wantedGap - gap);
        }

        // 머리 높이에 든 정도: 턱과 정수리 사이면 1, 그 밖으로 HeightMargin을 벗어나면 0.
        static float Level(Vector3 d, Vector3 up, HeadShape h)
        {
            var y = Vector3.Dot(d, up);
            var away = Mathf.Max(0f, Mathf.Max(-h.Below - y, y - h.Above));
            return 1f - Mathf.Clamp01(away / HeightMargin);
        }

        // 몸의 틀: x는 어깨선(오른쪽), up은 엉덩이 → 목을 어깨선에 수직으로 세운 것.
        static bool Frame(Arm left, Arm right, Body body, out Vector3 x, out Vector3 up)
        {
            x = right.Upper.position - left.Upper.position;
            up = body.Neck.position - body.Hips.position;
            var width = x.magnitude;
            if (!(width > MinLength) || !IsFinite(width)) return false;
            x /= width;
            up -= Vector3.Dot(up, x) * x;
            var height = up.magnitude;
            if (!(height > MinLength) || !IsFinite(height)) return false;
            up /= height;
            return true;
        }

        // 원본 손(손목, 가운데, 손바닥 끝) 중 얼굴에 가장 가까운 점의 옆 간격. 턱 아래로 벗어난 점은 그만큼 멀다고 친다
        // (목이 짧은 아바타에서는 턱 아래 손도 턱에 온다). 정수리 위의 점은 옆 간격 그대로다: 머리 위에서 모은 손은
        // 얼굴을 비켜 있지 않으므로, 머리가 큰 아바타의 손이 정수리에 걸려도 벌리지 않는다.
        static float Gap(Arm arm, Vector3 head, Vector3 x, Vector3 up, HeadShape h)
        {
            var wrist = arm.Hand.position;
            var tip = arm.Tip;
            var gap = PointGap(wrist, arm.Side, head, x, up, h);
            gap = Mathf.Min(gap, PointGap(0.5f * (wrist + tip), arm.Side, head, x, up, h));
            return Mathf.Min(gap, PointGap(tip, arm.Side, head, x, up, h));
        }

        static float PointGap(Vector3 p, float side, Vector3 head, Vector3 x, Vector3 up, HeadShape h)
        {
            var d = p - head;
            var gap = side * Vector3.Dot(d, x) - h.HalfWidth; // 제 쪽으로 얼굴 가장자리 밖이면 +
            var below = Mathf.Max(0f, -h.Below - Vector3.Dot(d, up));
            return gap + AwayGap * Mathf.Clamp01(below / HeightMargin);
        }

        // 두 뼈 IK(FootLock.Solve와 같은 풀이): 팔꿈치를 원래 팔(elbow0)이 굽은 평면 안에서 굽혀 손목을 target에 둔다.
        // 그다음 위팔 벌림(몸 정면 평면에서 아래로부터 제 쪽 바깥으로 기운 각)이 원래보다 줄었으면 그만큼 팔 전체를
        // 어깨에서 몸의 앞뒤 축으로 밖으로 돌린다. 머리 옆으로 든 손목을 어깨선 따라 밖으로 옮기면 IK가 팔 전체를 어깨를
        // 축으로 돌려 팔꿈치가 몸 쪽으로 내려오기 때문이다(#231 테이크에서 위팔 벌림이 9~16° 줄었다, #272). 이 돌림은
        // 손목도 함께 옮기므로(어깨보다 바깥의 손목은 조금 올라간다) 손목은 target에서 벗어날 수 있다. 간격은 Place가
        // 옮긴 뒤의 손으로 다시 재서 맞춘다. 손은 로컬 회전을 지켜 아래팔과 함께 돈다.
        static void Solve(Arm arm, Vector3 target, Vector3 elbow0, Vector3 outward, Vector3 up, Transform root)
        {
            var a = arm.Upper.position;
            var b = arm.Lower.position;
            var c = arm.Hand.position;
            var upper = (b - a).magnitude;
            var lower = (c - b).magnitude;
            var toTarget = target - a;
            var dist = toTarget.magnitude;
            if (upper < MinLength || lower < MinLength || dist < MinLength || !IsFinite(dist)) return;
            var dir = toTarget / dist;
            dist = Mathf.Clamp(dist, Mathf.Abs(upper - lower) + MinLength, (upper + lower) * ReachRatio);

            var bend = elbow0 - a;
            bend -= Vector3.Dot(bend, dir) * dir;
            if (bend.sqrMagnitude < 0.0025f * upper * upper)
            {
                // 팔이 거의 곧으면 지금 팔꿈치 방향이 불안정하다. 아래, 그다음 뒤로 굽힌다.
                var down = -root.up;
                bend = down - Vector3.Dot(down, dir) * dir;
                if (bend.sqrMagnitude < 1e-6f)
                {
                    var back = -root.forward;
                    bend = back - Vector3.Dot(back, dir) * dir;
                }
                if (bend.sqrMagnitude < 1e-8f) return;
            }
            bend.Normalize();

            var along = (upper * upper - lower * lower + dist * dist) / (2f * dist);
            var height = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            var elbow = a + dir * along + bend * height;
            var wrist = a + dir * dist;
            if (!IsFinite(elbow) || !IsFinite(wrist)) return;

            arm.Upper.rotation = Quaternion.FromToRotation(b - a, elbow - a) * arm.Upper.rotation;
            b = arm.Lower.position;
            c = arm.Hand.position;
            arm.Lower.rotation = Quaternion.FromToRotation(c - b, wrist - b) * arm.Lower.rotation;

            // 줄어든 위팔 벌림을 되돌린다(늘어난 것은 그대로 둔다). 위팔이 앞뒤로 뻗어 몸 정면에 짧게 비치면 벌림이
            // 뜻이 없으므로 돌리지 않는다. 돌림은 손목 높이를 MaxWristRise까지만 바꾼다.
            if (!Abduction(elbow0 - a, outward, up, out var before) ||
                !Abduction(arm.Lower.position - a, outward, up, out var after)) return;
            var lost = Mathf.DeltaAngle(after, before);
            if (!(lost > 0f) || !IsFinite(lost)) return;
            var w = arm.Hand.position - a;
            lost = WithinWristRise(Vector3.Dot(w, outward), Vector3.Dot(w, up), lost);
            if (lost > 0f)
                arm.Upper.rotation = Quaternion.AngleAxis(lost, Vector3.Cross(outward, up)) * arm.Upper.rotation;
        }

        // 몸 정면 평면에서 어깨 기준 (side, height)에 있는 손목을 위팔 벌림 쪽으로 degrees만큼 돌릴 때 높이가
        // MaxWristRise 넘게 바뀌지 않는 가장 큰 각(0~degrees). 돌림은 바깥 → 위, 아래 → 바깥으로 보낸다.
        static float WithinWristRise(float side, float height, float degrees)
        {
            if (Mathf.Abs(Rise(side, height, degrees)) <= MaxWristRise) return degrees;
            var low = 0f;
            var high = degrees;
            for (var i = 0; i < 16; i++)
            {
                var mid = 0.5f * (low + high);
                if (Mathf.Abs(Rise(side, height, mid)) <= MaxWristRise) low = mid;
                else high = mid;
            }
            return low;
        }

        static float Rise(float side, float height, float degrees)
        {
            var r = degrees * Mathf.Deg2Rad;
            return height * (Mathf.Cos(r) - 1f) + side * Mathf.Sin(r);
        }

        // 위팔 벌림(도): 몸 정면 평면(outward, up)에 비친 위팔이 아래로부터 outward 쪽으로 기운 각. 비친 길이가
        // 위팔의 MinFrontal배보다 짧으면 false다.
        static bool Abduction(Vector3 upperArm, Vector3 outward, Vector3 up, out float degrees)
        {
            var side = Vector3.Dot(upperArm, outward);
            var down = -Vector3.Dot(upperArm, up);
            degrees = Mathf.Atan2(side, down) * Mathf.Rad2Deg;
            var frontal = side * side + down * down;
            return frontal > MinFrontal * MinFrontal * upperArm.sqrMagnitude && IsFinite(degrees);
        }
    }
}
