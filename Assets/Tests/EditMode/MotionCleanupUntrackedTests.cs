using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 추적하지 않는 뼈(ADR-0005, 이슈 #238): 입력이 "이 뼈는 재지 않는다"고 표시한 뼈와 엉덩이 위치는 가린 뼈처럼 붙잡지
    // 않고, 클린업이 대기 자세의 값을 신뢰도 1로 낸다. 들어갈 때 1초(StandbyBlendSeconds), 돌아올 때 0.3초(BlendSeconds)
    // × max(1, 각 / 90°)(ADR-0006, #279) 섞는다. 필터는 끄고(Smoothing = false) 섞기의 시간만 잰다.
    public class MotionCleanupUntrackedTests
    {
        const double Dt = 1.0 / 30.0;
        const float StepLimit = 20f; // 30 fps 한 프레임에 허용하는 회전 변화(도)

        static readonly Quaternion Live = Quaternion.Euler(30f, 0f, 0f);
        static readonly Vector3 LiveHips = new Vector3(0.4f, 0.6f, 1.5f);
        static readonly Vector3 RestHips = new Vector3(0f, MotionCleanup.StandbyHipsHeight, 0f);

        static readonly HumanBodyBones[] Marked =
        {
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftUpperArm,
        };

        // 모든 뼈를 Rotation(기본 Live), 신뢰도 Confidence로 낸다. Untrack이면 Marked 뼈와 엉덩이 위치를 추적하지 않음으로 표시한다
        // (어댑터 규약대로 identity, 신뢰도 0, 엉덩이는 입력이 보낸 엉뚱한 값).
        sealed class Source : IMotionSource
        {
            uint _sequence;
            public bool Untrack;
            public float Confidence = 1f;
            public bool Present = true;
            public string Id = "marked";
            public Quaternion Rotation = Live;

            public string SourceId => Id;
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Present) return false;
                destination.Clear();
                destination.SourceId = Id;
                destination.Sequence = ++_sequence;
                destination.SourceTime = _sequence * Dt;
                for (var b = 0; b < MotionFrame.BoneCount; b++) destination.SetBone((HumanBodyBones)b, Rotation, Confidence);
                destination.HipsPosition = LiveHips;
                if (!Untrack) return true;
                foreach (var bone in Marked) destination.SetUntracked(bone);
                destination.HipsPosition = new Vector3(0.011f, 0.508f, 2.1f);
                destination.HipsPositionUntracked = true;
                return true;
            }

            public void Dispose() { }
        }

        // 녹화 어댑터처럼 뼈와 엉덩이만 덮어쓰고 표시는 건드리지 않는 소스(BVH·MVN 어댑터는 바뀌지 않는다).
        sealed class UnmarkedSource : IMotionSource
        {
            uint _sequence;
            public string SourceId => "recorded";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = 100.0 + _sequence * Dt;
                destination.IsFilled = false;
                for (var b = 0; b < MotionFrame.BoneCount; b++) destination.SetBone((HumanBodyBones)b, Live, 1f);
                destination.HipsPosition = LiveHips;
                return true;
            }

            public void Dispose() { }
        }

        MotionCleanup _cleanup;
        Source _source;
        MotionFrame _output;
        int _frame;
        float _maxStep;
        readonly Quaternion[] _shown = new Quaternion[MotionFrame.BoneCount];

        [SetUp]
        public void SetUp()
        {
            _cleanup = new MotionCleanup { Smoothing = false };
            _source = new Source();
            _output = new MotionFrame();
            _frame = 0;
            _maxStep = 0f;
            for (var b = 0; b < _shown.Length; b++) _shown[b] = Quaternion.identity;
        }

        void Step(IMotionSource source = null)
        {
            Assert.That(_cleanup.TryRead(source ?? _source, _frame * Dt, _output), Is.True, $"frame {_frame}");
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                if (!(_output.BoneConfidence[b] > 0f)) continue;
                if (_frame > 0) _maxStep = Mathf.Max(_maxStep, Quaternion.Angle(_shown[b], _output.BoneRotations[b]));
                _shown[b] = _output.BoneRotations[b];
            }
            _frame++;
        }

        static float ToRest(MotionFrame f, HumanBodyBones bone) =>
            Quaternion.Angle(f.GetRotation(bone), MotionCleanup.StandbyRotationOf(bone));

        static float Smoothstep(float x) => x * x * (3f - 2f * x);

        [Test]
        public void BoneThatStopsBeingMeasured_BlendsIntoTheStandbyPoseOverOneSecond()
        {
            for (var i = 0; i < 30; i++) Step();
            _maxStep = 0f;
            _source.Untrack = true;
            var start = Quaternion.Angle(Live, MotionCleanup.StandbyRotationOf(HumanBodyBones.LeftUpperArm));
            var frames = Mathf.RoundToInt(MotionCleanup.StandbyBlendSeconds * 30f);
            for (var k = 0; k <= frames; k++)
            {
                Step();
                foreach (var bone in Marked)
                {
                    Assert.That(_output.GetConfidence(bone), Is.EqualTo(1f), $"{bone} at {k}");
                    Assert.That(_output.IsTracked(bone), Is.False, $"{bone} at {k}: the mark stays in the output");
                }
                var expected = (1f - Smoothstep(k / (float)frames)) * start;
                Assert.That(ToRest(_output, HumanBodyBones.LeftUpperArm), Is.EqualTo(expected).Within(0.5f), $"arm at {k}");
            }
            foreach (var bone in Marked) Assert.That(ToRest(_output, bone), Is.LessThan(0.01f), $"{bone} at rest after one second");
            Assert.That(Quaternion.Angle(_output.GetRotation(HumanBodyBones.Spine), Live), Is.LessThan(0.01f), "measured bones are untouched");
            Assert.That(_maxStep, Is.LessThanOrEqualTo(StepLimit));
        }

        [Test]
        public void BoneMeasuredAgain_BlendsBackOverBlendSeconds()
        {
            _source.Untrack = true;
            for (var i = 0; i < 60; i++) Step();
            Assert.That(ToRest(_output, HumanBodyBones.LeftUpperArm), Is.LessThan(0.01f));
            _maxStep = 0f;
            _source.Untrack = false;
            var frames = Mathf.RoundToInt(MotionCleanup.DefaultBlendSeconds * 30f);
            var start = Quaternion.Angle(Live, MotionCleanup.StandbyRotationOf(HumanBodyBones.LeftUpperArm));
            for (var k = 0; k <= frames; k++)
            {
                Step();
                var expected = (1f - Smoothstep(k / (float)frames)) * start;
                Assert.That(Quaternion.Angle(_output.GetRotation(HumanBodyBones.LeftUpperArm), Live),
                    Is.EqualTo(expected).Within(0.5f), $"arm at {k}");
                Assert.That(_output.IsTracked(HumanBodyBones.LeftUpperArm), Is.True);
            }
            Assert.That(Quaternion.Angle(_output.GetRotation(HumanBodyBones.LeftUpperLeg), Live), Is.LessThan(0.01f));
            Assert.That(_maxStep, Is.LessThanOrEqualTo(StepLimit));
        }

        /// <summary>
        /// #279: 쉬는 자세에서 멀리 떨어진 잰 값으로 돌아올 때는 0.3초 × 각 / 90°에 섞어, 165°(화면 밖 팔 → 든 팔)도
        /// 한 프레임 15° 안이다. 0.3초였을 때 165°는 27.5°였다. 90° 이하는 0.3초 그대로다.
        /// </summary>
        [TestCase(60f)]
        [TestCase(90f)]
        [TestCase(120f)]
        [TestCase(165f)]
        [TestCase(179f)]
        public void BoneMeasuredAgain_FromFarAway_BlendsOverTheAngleAndStaysUnderTwentyDegrees(float degrees)
        {
            var arm = HumanBodyBones.LeftUpperArm;
            var rest = MotionCleanup.StandbyRotationOf(arm);
            var target = rest * Quaternion.AngleAxis(degrees, Vector3.forward);
            _source.Rotation = target;
            _source.Untrack = true;
            for (var i = 0; i < 60; i++) Step();
            Assert.That(ToRest(_output, arm), Is.LessThan(0.01f));
            _maxStep = 0f;
            _source.Untrack = false;
            var seconds = MotionCleanup.DefaultBlendSeconds * Mathf.Max(1f, degrees / 90f);
            var frames = Mathf.CeilToInt(seconds * 30f);
            for (var k = 0; k <= frames; k++)
            {
                Step();
                var expected = (1f - Smoothstep(Mathf.Clamp01((float)(k * Dt / seconds)))) * degrees;
                Assert.That(Quaternion.Angle(_output.GetRotation(arm), target), Is.EqualTo(expected).Within(0.5f), $"arm at {k}");
            }
            Assert.That(Quaternion.Angle(_output.GetRotation(arm), target), Is.LessThan(0.01f), $"follows after {seconds} s");
            TestContext.WriteLine($"{degrees}°: {seconds:F3} s, steepest frame {_maxStep:F2}°");
            Assert.That(_maxStep, Is.LessThanOrEqualTo(15.01f), "BlendSeconds' 90° step at most");
            Assert.That(_maxStep, Is.LessThanOrEqualTo(StepLimit));
        }

        /// <summary>#279: 멀리서 돌아오는 섞기 도중에 끊겼다 돌아와도, 남은 각으로 다시 재어 한 프레임 20° 안이다.</summary>
        [Test]
        public void DropoutWhileBlendingBackFromFarAway_StaysUnderTwentyDegrees()
        {
            var target = MotionCleanup.StandbyRotationOf(HumanBodyBones.LeftUpperArm) * Quaternion.AngleAxis(165f, Vector3.forward);
            _source.Rotation = target;
            _source.Untrack = true;
            for (var i = 0; i < 60; i++) Step();
            _maxStep = 0f;
            _source.Untrack = false;
            for (var i = 0; i < 4; i++) Step();
            _source.Present = false;
            for (var i = 0; i < 10; i++) _cleanup.TryRead(_source, _frame++ * Dt, _output); // 끊김: 메운 프레임
            _source.Present = true;
            for (var i = 0; i < 30; i++) Step();
            Assert.That(_maxStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(Quaternion.Angle(_output.GetRotation(HumanBodyBones.LeftUpperArm), target), Is.LessThan(0.01f));
        }

        /// <summary>
        /// #279(PR #286 검증): 표시가 풀린 뒤 신뢰도가 몇 프레임 늦게 0.6에 닿아도(화면 가장자리로 들어오는 웹캠 팔),
        /// 쉬는 자세에서 붙잡혀 있던 뼈라 각에 맞춘 길이로 돌아온다. 0.3초 고정이면 165°에서 27.4°다.
        /// </summary>
        [TestCase(1, 0.55f)]
        [TestCase(3, 0.55f)]
        [TestCase(3, 0.2f)]
        [TestCase(3, 0f)]
        public void BoneTrustedFramesAfterTheMarkWent_StillBlendsOverTheAngle(int lateFrames, float lowConfidence)
        {
            var arm = HumanBodyBones.LeftUpperArm;
            var target = MotionCleanup.StandbyRotationOf(arm) * Quaternion.AngleAxis(165f, Vector3.forward);
            _source.Rotation = target;
            _source.Untrack = true;
            for (var i = 0; i < 60; i++) Step();
            _maxStep = 0f;
            _source.Untrack = false;
            _source.Confidence = lowConfidence;
            for (var i = 0; i < lateFrames; i++) Step();
            Assert.That(ToRest(_output, arm), Is.LessThan(0.01f), "held at the rest pose shown");
            _source.Confidence = 1f;
            var seconds = MotionCleanup.DefaultBlendSeconds * 165f / 90f;
            var frames = Mathf.CeilToInt(seconds * 30f);
            for (var k = 0; k <= frames; k++)
            {
                Step();
                var expected = (1f - Smoothstep(Mathf.Clamp01((float)(k * Dt / seconds)))) * 165f;
                Assert.That(Quaternion.Angle(_output.GetRotation(arm), target), Is.EqualTo(expected).Within(0.5f), $"arm at {k}");
            }
            TestContext.WriteLine($"late {lateFrames} at {lowConfidence}: steepest frame {_maxStep:F2}°");
            Assert.That(_maxStep, Is.LessThanOrEqualTo(15.01f));
        }

        /// <summary>쉬는 자세에서 돌아와 다 따라온 뼈가 나중에 가려졌다 돌아오면, 가림 복귀대로 0.3초다.</summary>
        [Test]
        public void BoneBackFromRest_OccludedLater_ReturnsOverBlendSeconds()
        {
            var arm = HumanBodyBones.LeftUpperArm;
            var target = MotionCleanup.StandbyRotationOf(arm) * Quaternion.AngleAxis(165f, Vector3.forward);
            _source.Rotation = target;
            _source.Untrack = true;
            for (var i = 0; i < 60; i++) Step();
            _source.Untrack = false;
            for (var i = 0; i < 30; i++) Step();
            _source.Confidence = 0f;
            for (var i = 0; i < 10; i++) Step();
            var moved = Quaternion.AngleAxis(120f, Vector3.right) * target;
            _source.Rotation = moved;
            _source.Confidence = 1f;
            var start = Quaternion.Angle(target, moved);
            var frames = Mathf.RoundToInt(MotionCleanup.DefaultBlendSeconds * 30f);
            for (var k = 0; k <= frames; k++)
            {
                Step();
                var expected = (1f - Smoothstep(k / (float)frames)) * start;
                Assert.That(Quaternion.Angle(_output.GetRotation(arm), moved), Is.EqualTo(expected).Within(0.5f), $"arm at {k}");
            }
        }

        [Test]
        public void BoneMeasuredAgain_NeedsTheThresholdPlusTheHysteresis()
        {
            _source.Untrack = true;
            for (var i = 0; i < 40; i++) Step();
            _source.Untrack = false;
            _source.Confidence = 0.55f; // 문턱(0.5) 위, 문턱 + 히스테리시스(0.6) 아래
            for (var i = 0; i < 20; i++) Step();
            Assert.That(ToRest(_output, HumanBodyBones.LeftUpperArm), Is.LessThan(0.01f), "held at the rest pose shown");
            Assert.That(_output.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(1f));
            _source.Confidence = 0.65f;
            for (var i = 0; i < 15; i++) Step();
            Assert.That(Quaternion.Angle(_output.GetRotation(HumanBodyBones.LeftUpperArm), Live), Is.LessThan(0.01f), "trusted again");
        }

        [Test]
        public void UntrackedHipsPosition_GoesToTheOriginAtStandingHeight_WithoutAJump()
        {
            for (var i = 0; i < 30; i++) Step();
            Assert.That(_output.HipsPosition, Is.EqualTo(LiveHips));
            _source.Untrack = true;
            var frames = Mathf.RoundToInt(MotionCleanup.StandbyBlendSeconds * 30f);
            for (var k = 0; k <= frames; k++)
            {
                Step();
                var expected = Vector3.Lerp(LiveHips, RestHips, Smoothstep(k / (float)frames));
                Assert.That(Vector3.Distance(_output.HipsPosition, expected), Is.LessThan(1e-4f), $"hips at {k}");
                Assert.That(_output.HipsPositionUntracked, Is.True);
            }
            Assert.That(_output.HipsPosition, Is.EqualTo(RestHips), "the sender's 0.508 m and 2.1 m are not used");

            _source.Untrack = false;
            var back = Mathf.RoundToInt(MotionCleanup.DefaultBlendSeconds * 30f);
            for (var k = 0; k <= back; k++)
            {
                Step();
                var expected = Vector3.Lerp(RestHips, LiveHips, Smoothstep(k / (float)back));
                Assert.That(Vector3.Distance(_output.HipsPosition, expected), Is.LessThan(1e-4f), $"back at {k}");
            }
            Assert.That(_cleanup.HipsJumpCount, Is.Zero, "neither way is a clip boundary");
        }

        [Test]
        public void UntrackedFromTheFirstFrame_IsAtRestAtOnce()
        {
            _source.Untrack = true;
            Step();
            foreach (var bone in Marked)
            {
                Assert.That(ToRest(_output, bone), Is.LessThan(0.01f), $"{bone}");
                Assert.That(_output.GetConfidence(bone), Is.EqualTo(1f));
            }
            Assert.That(_output.HipsPosition, Is.EqualTo(RestHips));
        }

        [Test]
        public void DropoutWhileBlendingToRest_ReturnsWithoutAJump()
        {
            for (var i = 0; i < 30; i++) Step();
            _source.Untrack = true;
            for (var i = 0; i < 10; i++) Step();
            _maxStep = 0f;
            _source.Present = false;
            for (var i = 0; i < 20; i++) _cleanup.TryRead(_source, _frame++ * Dt, _output); // 끊김: 메운 프레임
            _source.Present = true;
            for (var i = 0; i < 45; i++) Step();
            Assert.That(_maxStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(ToRest(_output, HumanBodyBones.LeftUpperArm), Is.LessThan(0.01f));
        }

        [Test]
        public void Disabled_UntrackedBonesPassThroughAsTheInputGivesThem()
        {
            _cleanup.Enabled = false;
            _source.Untrack = true;
            Step();
            Assert.That(_output.GetConfidence(HumanBodyBones.LeftUpperLeg), Is.EqualTo(0f), "the retargeter keeps its previous rotation");
            Assert.That(_output.GetRotation(HumanBodyBones.LeftUpperLeg), Is.EqualTo(Quaternion.identity));
            Assert.That(_output.IsTracked(HumanBodyBones.LeftUpperLeg), Is.False);
            Assert.That(_output.HipsPosition, Is.EqualTo(new Vector3(0.011f, 0.508f, 2.1f)));
        }

        [Test]
        public void MarksOfThePreviousSource_DoNotStickToOneThatNeverWritesThem()
        {
            _source.Untrack = true;
            for (var i = 0; i < 30; i++) Step();
            var recorded = new UnmarkedSource();
            for (var i = 0; i < 40; i++) Step(recorded);
            Assert.That(_output.UntrackedBones, Is.Zero);
            Assert.That(_output.HipsPositionUntracked, Is.False);
            foreach (var bone in Marked)
                Assert.That(Quaternion.Angle(_output.GetRotation(bone), Live), Is.LessThan(0.01f), $"{bone} follows the new source");
            Assert.That(Vector3.Distance(_output.HipsPosition, LiveHips), Is.LessThan(1e-4f));
        }

        [Test]
        public void SwitchingTrackedAndUntracked_DoesNotAllocate()
        {
            for (var i = 0; i < 5; i++) Step();
            for (var i = 0; i < 90; i++)
            {
                _source.Untrack = i / 20 % 2 == 0;
                _source.Present = i % 37 < 30;
                var now = _frame++ * Dt;
                Assert.That(() => { _cleanup.TryRead(_source, now, _output); }, AllocIs.Not.AllocatingGCMemory(), $"frame {i}");
            }
        }
    }
}
