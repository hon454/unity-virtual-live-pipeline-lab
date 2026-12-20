using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Retarget;
using Object = UnityEngine.Object;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 손 위치(#231). 아바타 없이 엉덩이, 목, 머리, 두 팔만 있는 뼈대 둘(원본과 목표)로 본다. 원본은 사람 비율(어깨 ±0.17,
    // 턱이 어깨 관절 11 cm 위), 목표는 무대 아바타 비율(어깨 ±0.08, 머리 ±0.10, 턱이 어깨 관절 7 cm 위)이다.
    // 매 프레임 테스트가 목표 자세를 다시 쓴다(리타기터가 근육 자세를 다시 넣는 것처럼).
    public sealed class HandPlacementTests
    {
        static readonly HeadShape TargetHead = new HeadShape(0.10f, 0.034f, 0.207f);

        sealed class Skeleton
        {
            public readonly GameObject Root;
            public readonly HandPlacement.Body Body;
            public readonly HandPlacement.Arm Left, Right;
            readonly Vector3 _shoulder;

            public Skeleton(string name, float hips, float neck, float head, float shoulderX, float shoulderY, float handLength)
            {
                Root = new GameObject(name);
                var h = Child(Root.transform, "Hips", new Vector3(0f, hips, 0f));
                var n = Child(h, "Neck", new Vector3(0f, neck - hips, 0f));
                var hd = Child(n, "Head", new Vector3(0f, head - neck, 0f));
                Body = new HandPlacement.Body(Root.transform, h, n, hd);
                _shoulder = new Vector3(shoulderX, shoulderY, 0f);
                Left = MakeArm(-1f);
                Right = MakeArm(1f);

                HandPlacement.Arm MakeArm(float side)
                {
                    var upper = Child(h, side > 0 ? "UpperR" : "UpperL", new Vector3(side * shoulderX, shoulderY - hips, 0f));
                    var lower = Child(upper, "Lower", Vector3.down * 0.2f);
                    var hand = Child(lower, "Hand", Vector3.down * 0.2f);
                    return new HandPlacement.Arm(side, upper, lower, hand, null, null, Vector3.up, handLength);
                }
            }

            // 오른팔 기준 좌표(왼팔은 x를 뒤집는다)로 두 팔을 같은 모양으로 둔다. handDirection은 손끝 쪽(정규화 안 해도 된다).
            public void Pose(Vector3 elbow, Vector3 wrist, Vector3 handDirection)
            {
                foreach (var arm in new[] { Left, Right })
                {
                    var m = new Vector3(arm.Side, 1f, 1f);
                    arm.Upper.localRotation = Quaternion.identity;
                    arm.Upper.position = Vector3.Scale(_shoulder, m);
                    arm.Lower.localRotation = Quaternion.identity;
                    arm.Lower.position = Vector3.Scale(elbow, m);
                    arm.Hand.position = Vector3.Scale(wrist, m);
                    arm.Hand.rotation = Quaternion.FromToRotation(Vector3.up, Vector3.Scale(handDirection, m));
                }
            }

            static Transform Child(Transform parent, string name, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }
        }

        Skeleton _source, _target;

        [SetUp]
        public void SetUp()
        {
            _source = new Skeleton("Source", 0.92f, 1.42f, 1.52f, 0.17f, 1.36f, HandPlacement.SourcePalmLength);
            _target = new Skeleton("Target", 0.80f, 1.28f, 1.35f, 0.08f, 1.25f, 0.12f);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_source.Root);
            Object.DestroyImmediate(_target.Root);
        }

        // 사람: 손목을 어깨 바깥(0.22)에, 턱 바로 아래 두고 손바닥을 세운다(얼굴 옆).
        void SourceBesideFace() => _source.Pose(new Vector3(0.30f, 1.20f, 0f), new Vector3(0.22f, 1.42f, 0f), Vector3.up);

        // 방향만 옮긴 아바타: 손목이 어깨 관절(0.08) 조금 밖이고 손이 안쪽 위로 서서 손끝이 얼굴 앞에 온다.
        void TargetOverFace() => _target.Pose(new Vector3(0.20f, 1.10f, 0f), new Vector3(0.12f, 1.30f, 0f), new Vector3(-0.6f, 0.8f, 0f));

        HandPlacement.Source Measure() =>
            HandPlacement.Source.Measure(_source.Left, _source.Right, _source.Body, HeadShape.Source);

        // 손(손목, 가운데, 손끝) 중 머리 높이(턱~정수리)에 든 점의 얼굴 가장자리 밖 거리 중 가장 작은 값.
        static float FaceGap(Skeleton s, HandPlacement.Arm arm, HeadShape head)
        {
            var center = s.Body.Head.position;
            var wrist = arm.Hand.position;
            var tip = arm.Tip;
            var gap = float.PositiveInfinity;
            foreach (var p in new[] { wrist, 0.5f * (wrist + tip), tip })
            {
                var y = p.y - center.y;
                if (y < -head.Below || y > head.Above) continue;
                gap = Mathf.Min(gap, arm.Side * (p.x - center.x) - head.HalfWidth);
            }
            return gap;
        }

        static float Apply(HandPlacement.Source source, Skeleton target, float maxStep, ref float left, ref float right)
        {
            HandPlacement.Apply(source, target.Left, target.Right, target.Body, TargetHead, maxStep, ref left, ref right);
            return Mathf.Max(left, right);
        }

        [Test]
        public void HandsBesideSourceFace_TargetHandsMoveOutBesideItsOwnFace()
        {
            SourceBesideFace();
            var source = Measure();
            Assert.That(source.Valid, Is.True);
            Assert.That(source.GapLeft, Is.EqualTo(0.14f).Within(0.001f), "source palm 0.22 - 0.08 out from the face");
            Assert.That(source.GapRight, Is.EqualTo(0.14f).Within(0.001f));

            TargetOverFace();
            Assert.That(FaceGap(_target, _target.Right, TargetHead), Is.LessThan(0f), "the fingertips cover the face before");
            float left = 0f, right = 0f;
            Apply(source, _target, HandPlacement.MaxMove, ref left, ref right);

            // 원본 간격 0.14 × 팔 길이 비(0.92) > MaxGap이라 목표는 MaxGap(0.06)만큼 떨어진다.
            Assert.That(left, Is.GreaterThan(0.05f));
            Assert.That(right, Is.EqualTo(left).Within(1e-4f), "both arms move alike");
            Assert.That(FaceGap(_target, _target.Left, TargetHead), Is.EqualTo(HandPlacement.MaxGap).Within(0.01f));
            Assert.That(FaceGap(_target, _target.Right, TargetHead), Is.EqualTo(HandPlacement.MaxGap).Within(0.01f));
            // 손목은 어깨선을 따라 밖으로만 갔다(높이는 IK로 조금만 바뀐다).
            Assert.That(_target.Right.Hand.position.x, Is.GreaterThan(0.12f + 0.05f));
            Assert.That(_target.Left.Hand.position.x, Is.LessThan(-0.12f - 0.05f));
            Assert.That(_target.Right.Hand.position.y, Is.EqualTo(1.30f).Within(0.01f));
        }

        [Test]
        public void ArmLengths_AreKept()
        {
            SourceBesideFace();
            TargetOverFace();
            var arm = _target.Right;
            var upper = (arm.Lower.position - arm.Upper.position).magnitude;
            var lower = (arm.Hand.position - arm.Lower.position).magnitude;
            float left = 0f, right = 0f;
            Apply(Measure(), _target, HandPlacement.MaxMove, ref left, ref right);
            Assert.That((arm.Lower.position - arm.Upper.position).magnitude, Is.EqualTo(upper).Within(1e-4f));
            Assert.That((arm.Hand.position - arm.Lower.position).magnitude, Is.EqualTo(lower).Within(1e-4f));
        }

        // 위팔 벌림: 몸 정면(x, y) 평면에서 아래로부터 제 쪽 바깥으로 기운 각(도).
        static float Abduction(HandPlacement.Arm arm)
        {
            var e = arm.Lower.position - arm.Upper.position;
            return Mathf.Atan2(arm.Side * e.x, -e.y) * Mathf.Rad2Deg;
        }

        [Test]
        public void HandMovedOut_KeepsMostOfTheUpperArmAbduction()
        {
            // 머리 옆으로 든 손을 밖으로 옮겨도 팔꿈치가 몸 쪽으로 덜 내려온다(#272). 지금 굽은 평면에서 풀기만 하면 팔
            // 전체가 어깨를 축으로 돌아 이 자세에서 위팔 벌림이 38.7°에서 30.8°로 줄었다. 줄어든 벌림을 되돌리는 돌림은
            // 손목을 올리므로 손목 높이가 1 cm 바뀌는 데서 멈추고, 이 자세에서는 36.0°가 된다.
            SourceBesideFace();
            TargetOverFace();
            var before = Abduction(_target.Right);
            Assert.That(before, Is.EqualTo(38.7f).Within(0.1f));
            float left = 0f, right = 0f;
            Apply(Measure(), _target, HandPlacement.MaxMove, ref left, ref right);
            Assert.That(right, Is.GreaterThan(0.05f), "the hands were moved");
            Assert.That(Abduction(_target.Right), Is.GreaterThan(before - 3f).And.LessThanOrEqualTo(before + 0.01f));
            Assert.That(Abduction(_target.Left), Is.EqualTo(Abduction(_target.Right)).Within(0.01f), "both arms alike");
            Assert.That(_target.Right.Hand.position.y, Is.EqualTo(1.30f).Within(0.0101f), "the wrist rises at most 1 cm");
            Assert.That(FaceGap(_target, _target.Right, TargetHead), Is.EqualTo(HandPlacement.MaxGap).Within(0.01f));
        }

        [Test]
        public void SourceHandOverItsFace_TargetIsLeftAlone()
        {
            // 사람이 손으로 얼굴을 가린다(손바닥 끝이 얼굴 가장자리 안): 아바타도 그대로 가린다.
            _source.Pose(new Vector3(0.30f, 1.25f, 0f), new Vector3(0.12f, 1.44f, 0f), new Vector3(-0.6f, 0.8f, 0f));
            var source = Measure();
            Assert.That(source.GapRight, Is.LessThan(0f));
            TargetOverFace();
            var before = _target.Right.Hand.position;
            float left = 0f, right = 0f;
            Assert.That(Apply(source, _target, HandPlacement.MaxMove, ref left, ref right), Is.Zero);
            Assert.That(_target.Right.Hand.position, Is.EqualTo(before));
        }

        [Test]
        public void HandsAwayFromTheHead_AreLeftAlone()
        {
            // 차렷과 가슴 앞의 손: 원본이 얼굴에서 멀어도 목표 손이 머리 높이에 없으면 옮기지 않는다.
            SourceBesideFace();
            var source = Measure();
            foreach (var wrist in new[] { new Vector3(0.20f, 0.80f, 0f), new Vector3(0.02f, 1.05f, 0.15f) })
            {
                _target.Pose(new Vector3(0.20f, 1.02f, 0f), wrist, new Vector3(-0.2f, -1f, 0f));
                var before = _target.Right.Hand.position;
                float left = 0f, right = 0f;
                Assert.That(Apply(source, _target, HandPlacement.MaxMove, ref left, ref right), Is.Zero, $"wrist {wrist}");
                Assert.That(_target.Right.Hand.position, Is.EqualTo(before));
            }
        }

        [Test]
        public void HandsJoinedOverTheHead_StayJoined()
        {
            // 사람이 머리 위에서 두 손을 모은다(정수리 위, 가운데). 머리가 큰 아바타의 손은 정수리 높이에 걸리지만 벌리지 않는다.
            _source.Pose(new Vector3(0.30f, 1.55f, 0f), new Vector3(0.05f, 1.78f, 0f), new Vector3(-0.3f, 1f, 0f));
            var source = Measure();
            Assert.That(source.GapRight, Is.LessThan(0f), "above the head the sideways gap counts as it is");
            _target.Pose(new Vector3(0.20f, 1.40f, 0f), new Vector3(0.04f, 1.52f, 0f), new Vector3(-0.3f, 1f, 0f));
            var before = _target.Right.Hand.position;
            float left = 0f, right = 0f;
            Assert.That(Apply(source, _target, HandPlacement.MaxMove, ref left, ref right), Is.Zero);
            Assert.That(_target.Right.Hand.position, Is.EqualTo(before));
        }

        [Test]
        public void TargetHandAlreadyClear_IsLeftAlone()
        {
            SourceBesideFace();
            _target.Pose(new Vector3(0.24f, 1.10f, 0f), new Vector3(0.22f, 1.30f, 0f), Vector3.up);
            float left = 0f, right = 0f;
            Assert.That(Apply(Measure(), _target, HandPlacement.MaxMove, ref left, ref right), Is.Zero);
        }

        [Test]
        public void SourceGapNearZero_MoveFadesIn()
        {
            // 원본 손바닥이 얼굴 가장자리에서 FadeGap의 절반 밖: 모자란 거리의 절반쯤만 옮긴다.
            TargetOverFace();
            float full = 0f, unused = 0f;
            SourceBesideFace();
            Apply(Measure(), _target, HandPlacement.MaxMove, ref unused, ref full);

            _source.Pose(new Vector3(0.30f, 1.20f, 0f), new Vector3(0.08f + 0.5f * HandPlacement.FadeGap, 1.42f, 0f), Vector3.up);
            var source = Measure();
            Assert.That(source.GapRight, Is.EqualTo(0.5f * HandPlacement.FadeGap).Within(1e-4f));
            TargetOverFace();
            var shortfall = -FaceGap(_target, _target.Right, TargetHead) + source.GapRight * 0.92f;
            float left = 0f, right = 0f;
            Apply(source, _target, HandPlacement.MaxMove, ref left, ref right);
            Assert.That(right, Is.GreaterThan(0f).And.LessThan(full));
            Assert.That(FaceGap(_target, _target.Right, TargetHead) + 0.5f * shortfall - source.GapRight * 0.92f,
                Is.EqualTo(0f).Within(0.01f), "half the shortfall is left");
        }

        [Test]
        public void Move_ChangesAtMostMaxStepPerFrame()
        {
            SourceBesideFace();
            var source = Measure();
            float left = 0f, right = 0f;
            const float step = 0.01f;
            var moves = new List<float>();
            for (var i = 0; i < 20; i++)
            {
                TargetOverFace();
                Apply(source, _target, step, ref left, ref right);
                moves.Add(right);
            }
            Assert.That(moves[0], Is.EqualTo(step).Within(1e-5f));
            for (var i = 1; i < moves.Count; i++) Assert.That(moves[i] - moves[i - 1], Is.LessThanOrEqualTo(step + 1e-5f));
            Assert.That(FaceGap(_target, _target.Right, TargetHead), Is.EqualTo(HandPlacement.MaxGap).Within(0.01f), "settles");

            // 원본 손이 얼굴을 가리면 같은 속도로 0까지 돌아간다(한 번에 튀지 않게).
            _source.Pose(new Vector3(0.30f, 1.25f, 0f), new Vector3(0.12f, 1.44f, 0f), new Vector3(-0.6f, 0.8f, 0f));
            source = Measure();
            var held = right;
            TargetOverFace();
            Apply(source, _target, step, ref left, ref right);
            Assert.That(right, Is.EqualTo(held - step).Within(1e-5f));
        }

        [Test]
        public void BadInput_LeavesTheArmsAloneWithoutException()
        {
            SourceBesideFace();
            var source = Measure();
            TargetOverFace();
            var before = _target.Right.Hand.position;
            foreach (var head in new[] { default, new HeadShape(float.NaN, 0.03f, 0.2f), new HeadShape(0.1f, float.PositiveInfinity, 0.2f) })
            {
                float left = 0.05f, right = 0.05f;
                Assert.DoesNotThrow(() => HandPlacement.Apply(source, _target.Left, _target.Right, _target.Body, head,
                    HandPlacement.MaxMove, ref left, ref right));
                Assert.That(right, Is.Zero);
                Assert.That(_target.Right.Hand.position, Is.EqualTo(before));
            }
            float l = 0f, r = 0f;
            Assert.DoesNotThrow(() => HandPlacement.Apply(default, _target.Left, _target.Right, _target.Body, TargetHead,
                HandPlacement.MaxMove, ref l, ref r));
            Assert.That(r, Is.Zero);
            Assert.That(HandPlacement.Source.Measure(default, _source.Right, _source.Body, HeadShape.Source).Valid, Is.False);
            HandPlacement.Apply(source, default, _target.Right, _target.Body, TargetHead, float.NaN, ref l, ref r);
            Assert.That(_target.Right.Hand.position, Is.EqualTo(before));
        }

        [Test]
        public void Apply_DoesNotAllocate()
        {
            SourceBesideFace();
            float left = 0f, right = 0f;
            for (var i = 0; i < 3; i++)
            {
                TargetOverFaceNoAlloc();
                Apply(Measure(), _target, 0.01f, ref left, ref right);
            }
            Assert.That(() =>
            {
                for (var i = 0; i < 200; i++)
                {
                    TargetOverFaceNoAlloc();
                    var source = HandPlacement.Source.Measure(_source.Left, _source.Right, _source.Body, HeadShape.Source);
                    HandPlacement.Apply(source, _target.Left, _target.Right, _target.Body, TargetHead, 0.01f, ref left, ref right);
                }
            }, Is.Not.AllocatingGCMemory());
        }

        // TargetOverFace와 같은 자세를 배열 없이 쓴다(할당을 재는 동안).
        void TargetOverFaceNoAlloc()
        {
            PoseNoAlloc(_target.Left);
            PoseNoAlloc(_target.Right);

            static void PoseNoAlloc(HandPlacement.Arm arm)
            {
                var m = new Vector3(arm.Side, 1f, 1f);
                arm.Upper.localRotation = Quaternion.identity;
                arm.Upper.position = Vector3.Scale(new Vector3(0.08f, 1.25f, 0f), m);
                arm.Lower.localRotation = Quaternion.identity;
                arm.Lower.position = Vector3.Scale(new Vector3(0.20f, 1.10f, 0f), m);
                arm.Hand.position = Vector3.Scale(new Vector3(0.12f, 1.30f, 0f), m);
                arm.Hand.rotation = Quaternion.FromToRotation(Vector3.up, Vector3.Scale(new Vector3(-0.6f, 0.8f, 0f), m));
            }
        }
    }
}
