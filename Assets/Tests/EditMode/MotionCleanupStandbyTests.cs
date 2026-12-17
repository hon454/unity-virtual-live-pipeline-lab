using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;

namespace VirtualLive.Tests
{
    // 대기 자세(이슈 #183, 이슈 #19 결정 6, ARCHITECTURE.md "클린업"의 "오래 끊기면"): 운영자가 Standby를 켜면
    // 지금 보이는 자세에서 대기 자세로 1초 동안 섞어 넘어가고, 끄면 그때의 입력으로 BlendSeconds(0.3초) 동안
    // 섞어 돌아온다. 입력이 돌아와도 스스로 풀지 않는다.
    public class MotionCleanupStandbyTests
    {
        const double Dt = 1.0 / 30.0;
        const float StepLimit = 20f; // 30 fps 한 프레임에 허용하는 회전 변화(도)
        static readonly Vector3 Hips = new Vector3(0.3f, 0.85f, 0.5f);

        // 읽을 때마다 새 프레임을 내는 소스. 뼈마다 Y축으로 조금씩 다르고, X축으로 ±45°를 0.5 Hz로 흔든다
        // (초당 최대 약 71°, 한 프레임 2.4°). 엉덩이는 X로 ±0.2 m 흔든다.
        sealed class DanceSource : IMotionSource
        {
            readonly MotionFrame _pose = new MotionFrame { SourceId = "dance" };
            uint _sequence;
            public bool Present = true;
            public MotionSourceStatus Status => Present ? MotionSourceStatus.Receiving : MotionSourceStatus.Stalled;
            public string SourceId => _pose.SourceId;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Present || destination == null) return false;
                _sequence++;
                var t = _sequence * Dt;
                Fill(_pose, t);
                _pose.Sequence = _sequence;
                _pose.SourceTime = t;
                destination.CopyFrom(_pose);
                return true;
            }

            public void Dispose() { }
        }

        static void Fill(MotionFrame f, double t)
        {
            var swing = 45f * Mathf.Sin((float)(2.0 * Math.PI * 0.5 * t));
            for (var b = 0; b < MotionFrame.BoneCount; b++)
                f.SetBone((HumanBodyBones)b, Quaternion.Euler(swing, b % 20, 0f), 1f);
            f.HipsPosition = Hips + new Vector3(0.2f * Mathf.Sin((float)(2.0 * Math.PI * 0.5 * t)), 0f, 0f);
        }

        // 리타기터가 실제로 입히는 자세: 신뢰도가 0 이하면 이전 회전을 유지한다(HumanoidRetargeter).
        sealed class Effective
        {
            public readonly Quaternion[] Bones = new Quaternion[MotionFrame.BoneCount];
            public float MaxStep;
            bool _has;

            public void Apply(MotionFrame f)
            {
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    if (!(f.BoneConfidence[b] > 0f)) continue;
                    if (_has) MaxStep = Mathf.Max(MaxStep, Quaternion.Angle(Bones[b], f.BoneRotations[b]));
                    Bones[b] = f.BoneRotations[b];
                }
                _has = true;
            }
        }

        static float MaxAngleToStandby(MotionFrame f)
        {
            var max = 0f;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
                max = Mathf.Max(max, Quaternion.Angle(f.BoneRotations[b], MotionCleanup.StandbyRotationOf((HumanBodyBones)b)));
            return max;
        }

        [Test]
        public void StandbyPose_LowersBothArmsAndKeepsTheRestAtTPose()
        {
            // 정규화 프레임은 +Z를 보고 T 자세에서 왼팔이 -X, 오른팔이 +X를 가리킨다.
            var left = MotionCleanup.StandbyRotationOf(HumanBodyBones.LeftUpperArm) * Vector3.left;
            var right = MotionCleanup.StandbyRotationOf(HumanBodyBones.RightUpperArm) * Vector3.right;
            Assert.That(left.y, Is.LessThan(-0.9f), "the left arm points down");
            Assert.That(right.y, Is.LessThan(-0.9f), "the right arm points down");
            Assert.That(left.x, Is.LessThan(0f), "the left arm stays on the left");
            Assert.That(right.x, Is.GreaterThan(0f), "the right arm stays on the right");
            Assert.That(Mathf.Abs(left.z) + Mathf.Abs(right.z), Is.LessThan(1e-4f), "no forward swing");
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                if (bone == HumanBodyBones.LeftUpperArm || bone == HumanBodyBones.RightUpperArm) continue;
                Assert.That(MotionCleanup.StandbyRotationOf(bone), Is.EqualTo(Quaternion.identity), bone.ToString());
            }
        }

        [Test]
        public void StandbyIsOffByDefault()
        {
            var cleanup = new MotionCleanup();
            Assert.That(cleanup.Standby, Is.False);
            Assert.That(cleanup.StandbyWeight, Is.Zero);
        }

        // 넘어가는 동안: 1초에 걸쳐 섞고, 한 프레임 회전 변화는 20° 이하다. 끝나면 대기 자세 그대로고 엉덩이는
        // 넘어가기 시작할 때 보인 위치다. 입력은 그동안 계속 움직인다.
        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public void SwitchingOn_BlendsIntoTheStandbyPoseOverOneSecond(bool clean, bool smoothing)
        {
            var cleanup = new MotionCleanup { Enabled = clean, Smoothing = smoothing };
            var source = new DanceSource();
            var output = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 30; i++)
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
            }
            var hipsAtRequest = output.HipsPosition;
            var startGap = MaxAngleToStandby(output);
            Assert.That(startGap, Is.GreaterThan(30f), "the dance is far from the standby pose");

            cleanup.Standby = true;
            var maxHipsStep = 0f;
            var lastHips = output.HipsPosition;
            for (var i = 30; i < 75; i++)
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
                maxHipsStep = Mathf.Max(maxHipsStep, Vector3.Distance(lastHips, output.HipsPosition));
                lastHips = output.HipsPosition;
                if (i == 45)
                {
                    Assert.That(cleanup.StandbyWeight, Is.InRange(0.2f, 0.8f), "halfway at 0.5 s");
                    Assert.That(MaxAngleToStandby(output), Is.GreaterThan(1f), "not there yet at 0.5 s");
                }
            }

            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(StepLimit), "the blend in is spread over 1 s");
            Assert.That(maxHipsStep, Is.LessThan(0.05f), "the hips settle without a jump");
            Assert.That(cleanup.StandbyWeight, Is.EqualTo(1f));
            Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f), "after 1 s the stage shows the standby pose");
            Assert.That(Vector3.Distance(output.HipsPosition, hipsAtRequest), Is.LessThan(0.03f),
                "the hips stay where they were when the request came (within one frame of dance)");
        }

        // 입력이 끊긴 동안 켜도 넘어간다: 새 프레임이 없어도 섞는 동안은 읽을 때마다 프레임을 낸다.
        [TestCase(true)]
        [TestCase(false)]
        public void SwitchingOn_DuringAStall_StillBlendsEveryRead(bool clean)
        {
            var cleanup = new MotionCleanup { Enabled = clean };
            var source = new DanceSource();
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(source, i * Dt, output);
            var held = output.HipsPosition;
            source.Present = false;
            for (var i = 30; i < 90; i++) cleanup.TryRead(source, i * Dt, output); // 2초 동안 끊김

            cleanup.Standby = true;
            var effective = new Effective();
            effective.Apply(output);
            for (var i = 90; i <= 120; i++) // 1초 = 30프레임: 120번째 읽기에서 다 넘어간다
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True, $"read {i} blends although nothing new came");
                Assert.That(output.IsFilled, Is.True, "nothing new came: the frame is made up");
                effective.Apply(output);
            }
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(output.HipsPosition, held), Is.LessThan(1e-4f), "the hips keep the held position");
            // 다 넘어간 뒤에는 보일 것이 새로 없다. 클린업이 켜져 있으면 메운 프레임이 대기 자세로 나온다.
            if (clean) Assert.That(cleanup.TryRead(source, 121 * Dt, output) && MaxAngleToStandby(output) < 0.01f, Is.True);
            else Assert.That(cleanup.TryRead(source, 121 * Dt, output), Is.False);
        }

        // 입력이 돌아와도 스스로 풀지 않는다.
        [Test]
        public void InputComingBack_DoesNotReleaseStandby()
        {
            var cleanup = new MotionCleanup();
            var source = new DanceSource();
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(source, i * Dt, output);
            source.Present = false;
            for (var i = 30; i < 60; i++) cleanup.TryRead(source, i * Dt, output);
            cleanup.Standby = true;
            for (var i = 60; i < 100; i++) cleanup.TryRead(source, i * Dt, output);

            source.Present = true;
            for (var i = 100; i < 250; i++)
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f), $"frame {i}: still standby while the input plays");
            }
            Assert.That(cleanup.Standby, Is.True);
            Assert.That(cleanup.StandbyWeight, Is.EqualTo(1f));
        }

        // 돌아올 때: 끄면 그때의 입력(대기 자세를 켜지 않은 클린업이 내는 것)으로 BlendSeconds 동안 섞어 돌아오고,
        // 한 프레임 회전 변화는 20° 이하다. 그 뒤에는 대기 자세를 쓴 적 없는 클린업과 같은 프레임을 낸다.
        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public void SwitchingOff_BlendsBackIntoTheLiveInput(bool clean, bool smoothing)
        {
            var cleanup = new MotionCleanup { Enabled = clean, Smoothing = smoothing };
            var plain = new MotionCleanup { Enabled = clean, Smoothing = smoothing };
            var source = new DanceSource();
            var twin = new DanceSource();
            var output = new MotionFrame();
            var expected = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 30; i++) Step(i);
            cleanup.Standby = true;
            for (var i = 30; i < 90; i++) Step(i);
            Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f));

            cleanup.Standby = false;
            effective.MaxStep = 0f;
            for (var i = 90; i < 100; i++)
            {
                Step(i);
                if (i == 90) Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f), "the release starts at the standby pose");
            }
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(StepLimit), "the return is spread over 0.3 s");
            Assert.That(cleanup.StandbyWeight, Is.Zero);
            for (var i = 100; i < 130; i++)
            {
                Step(i);
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                    Assert.That(Quaternion.Angle(output.BoneRotations[b], expected.BoneRotations[b]), Is.LessThan(0.01f), $"frame {i} bone {b}");
                Assert.That(Vector3.Distance(output.HipsPosition, expected.HipsPosition), Is.LessThan(1e-4f));
            }

            void Step(int i)
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                Assert.That(plain.TryRead(twin, i * Dt, expected), Is.True);
                effective.Apply(output);
            }
        }

        // 섞는 도중에 되돌리면 섞인 데서 거꾸로 섞는다(튀지 않는다). 엉덩이도 처음 잡은 위치를 지킨다.
        [Test]
        public void SwitchingBackDuringTheBlend_TurnsAroundWithoutAJump()
        {
            var cleanup = new MotionCleanup();
            var source = new DanceSource();
            var output = new MotionFrame();
            var effective = new Effective();
            var maxHipsStep = 0f;
            var lastHips = Vector3.zero;
            for (var i = 0; i < 200; i++)
            {
                if (i == 30 || i == 50 || i == 55 || i == 58 || i == 70 || i == 110) cleanup.Standby = !cleanup.Standby;
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
                if (i > 0) maxHipsStep = Mathf.Max(maxHipsStep, Vector3.Distance(lastHips, output.HipsPosition));
                lastHips = output.HipsPosition;
            }
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(maxHipsStep, Is.LessThan(0.05f));
            Assert.That(cleanup.Standby, Is.False);
            Assert.That(cleanup.StandbyWeight, Is.Zero);
        }

        // 대기 자세는 클린업의 다른 스위치와 따로다: 켠 채로 클린업을 끄고 켜도, Reset해도 유지한다.
        [Test]
        public void TogglingCleanupOrReset_KeepsStandby()
        {
            var cleanup = new MotionCleanup();
            var source = new DanceSource();
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(source, i * Dt, output);
            cleanup.Standby = true;
            for (var i = 30; i < 70; i++) cleanup.TryRead(source, i * Dt, output);
            cleanup.Enabled = false;
            for (var i = 70; i < 100; i++)
            {
                cleanup.TryRead(source, i * Dt, output);
                Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f), $"frame {i}");
            }
            cleanup.Reset();
            cleanup.Enabled = true;
            for (var i = 100; i < 130; i++)
            {
                cleanup.TryRead(source, i * Dt, output);
                Assert.That(MaxAngleToStandby(output), Is.LessThan(0.01f), $"frame {i}");
            }
            Assert.That(cleanup.Standby, Is.True);
        }

        // 아직 아무 자세도 보이지 않았으면 섞을 것이 없어 읽기는 실패한다(예외 없음).
        [Test]
        public void NothingShownYet_ReturnsFalse()
        {
            var cleanup = new MotionCleanup { Standby = true };
            var source = new DanceSource { Present = false };
            var output = new MotionFrame();
            for (var i = 0; i < 10; i++) Assert.That(cleanup.TryRead(source, i * Dt, output), Is.False);
            source.Present = true;
            Assert.That(cleanup.TryRead(source, 10 * Dt, output), Is.True);
            Assert.That(cleanup.TryRead(source, double.NaN, output), Is.True, "a NaN clock does not throw");
        }

        // 불변식 5: 대기 자세를 켜고 끄며 끊김과 클린업 스위치를 섞어도 프레임마다 할당이 없다.
        [Test]
        public void Standby_DoesNotAllocatePerFrame()
        {
            var cleanup = new MotionCleanup();
            var source = new DanceSource();
            var output = new MotionFrame();
            for (var i = 0; i < 5; i++) cleanup.TryRead(source, i * Dt, output);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 5; i < 600; i++)
            {
                source.Present = i % 70 >= 20;
                if (i % 45 == 0) cleanup.Standby = !cleanup.Standby;
                if (i % 130 == 0) cleanup.Enabled = !cleanup.Enabled;
                cleanup.TryRead(source, i * Dt, output);
            }
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
        }
    }
}
