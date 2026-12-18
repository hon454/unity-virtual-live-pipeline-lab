using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 소스 바꾸기(이슈 #181, ARCHITECTURE.md "클린업"의 "소스가 바뀌면"): 클린업이 읽는 소스가 다른 인스턴스로
    // 바뀌면 새 소스의 첫 실제 프레임을 끊김 복귀처럼 마지막으로 내보낸 자세에서 섞는다. 섞는 시간은 끊김 복귀의
    // BlendSeconds(0.3초)가 아니라 SourceSwitchBlendSeconds(1초)다(#226).
    // 그 전까지는 끊김과 같고, 새 소스가 한 번도 믿지 않은 뼈는 붙잡은 회전을 유지한다.
    public class MotionCleanupSourceSwitchTests
    {
        const double Dt = 1.0 / 30.0;
        const float StepLimit = 20f; // 30 fps 한 프레임에 허용하는 회전 변화(도)
        static readonly HumanBodyBones Leg = HumanBodyBones.LeftUpperLeg;
        static readonly Vector3 HipsA = new Vector3(0f, 0.9f, 0f);
        static readonly Vector3 HipsB = new Vector3(0.4f, 0.9f, 1f);

        // 정해진 자세를 Present인 동안 읽을 때마다 새 프레임(시퀀스와 t0이 앞으로 간다)으로 내는 소스.
        sealed class PoseSource : IMotionSource
        {
            readonly MotionFrame _pose;
            uint _sequence;
            public bool Present = true;
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;
            public string SourceId => _pose.SourceId;

            public PoseSource(MotionFrame pose) => _pose = pose;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Present || destination == null) return false;
                _sequence++;
                _pose.Sequence = _sequence;
                _pose.SourceTime = _sequence * Dt;
                destination.CopyFrom(_pose);
                return true;
            }

            public void Dispose() { }
        }

        // A: 뼈마다 Y축으로 조금씩 다른 자세. B: 같은 자세에서 뼈마다 X축으로 90° 더 돈 자세.
        static Quaternion PoseA(int bone) => Quaternion.Euler(0f, bone % 20, 0f);
        static Quaternion PoseB(int bone) => Quaternion.Euler(90f, bone % 20, 0f);

        static MotionFrame Pose(string id, Func<int, Quaternion> rotation, Vector3 hips, float legConfidence = 1f)
        {
            var f = new MotionFrame { SourceId = id, HipsPosition = hips };
            for (var b = 0; b < MotionFrame.BoneCount; b++) f.SetBone((HumanBodyBones)b, rotation(b), 1f);
            f.BoneConfidence[(int)Leg] = legConfidence;
            return f;
        }

        // 리타기터가 실제로 입히는 자세: 신뢰도가 0 이하면 이전 회전을 유지한다(HumanoidRetargeter).
        sealed class Effective
        {
            public readonly Quaternion[] Bones = new Quaternion[MotionFrame.BoneCount];
            public Vector3 Hips;
            public float MaxStep;
            public float MaxHipsStep;
            bool _has;

            public void Apply(MotionFrame f)
            {
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    if (!(f.BoneConfidence[b] > 0f)) continue;
                    if (_has) MaxStep = Mathf.Max(MaxStep, Quaternion.Angle(Bones[b], f.BoneRotations[b]));
                    Bones[b] = f.BoneRotations[b];
                }
                if (_has) MaxHipsStep = Mathf.Max(MaxHipsStep, Vector3.Distance(Hips, f.HipsPosition));
                Hips = f.HipsPosition;
                _has = true;
            }
        }

        static float MaxAngleTo(MotionFrame f, Func<int, Quaternion> pose)
        {
            var max = 0f;
            for (var b = 0; b < MotionFrame.BoneCount; b++) max = Mathf.Max(max, Quaternion.Angle(f.BoneRotations[b], pose(b)));
            return max;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SwitchingSource_BlendsFromTheLastPose(bool smoothing)
        {
            var cleanup = new MotionCleanup { Smoothing = smoothing };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB));
            var output = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 30; i++)
            {
                Assert.That(cleanup.TryRead(a, i * Dt, output), Is.True);
                effective.Apply(output);
            }
            Assert.That(MaxAngleTo(output, PoseA), Is.LessThan(0.01f));

            for (var i = 30; i <= 60; i++)
            {
                Assert.That(cleanup.TryRead(b, i * Dt, output), Is.True);
                Assert.That(output.IsFilled, Is.False);
                effective.Apply(output);
                if (i == 30)
                {
                    Assert.That(MaxAngleTo(output, PoseA), Is.LessThan(0.01f), "the first frame after the switch starts at the last pose");
                    Assert.That(Vector3.Distance(output.HipsPosition, HipsA), Is.LessThan(1e-4f), "the hips too");
                }
            }

            // 1초 smoothstep에서 가장 빠른 프레임은 90° × 1.5 / 30 = 4.5°다(0.3초였을 때 15°).
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(4.5f + 0.01f), "a 90° switch is spread over SourceSwitchBlendSeconds");
            Assert.That(effective.MaxHipsStep, Is.LessThan(Vector3.Distance(HipsA, HipsB) * 0.2f), "the hips blend as well");
            // 1초 뒤에는 새 소스 그대로다. 필터는 새 소스의 첫 회전에서 다시 시작해 A 쪽으로 끌리지 않는다.
            Assert.That(MaxAngleTo(output, PoseB), Is.LessThan(0.01f), "the filter restarted at the new source");
            Assert.That(Vector3.Distance(output.HipsPosition, HipsB), Is.LessThan(1e-4f));
        }

        // #226의 대가: 바꾼 뒤 1초 동안은 모든 뼈(상체도)가 새 입력을 늦게 따라간다. 남은 차이는 (1 - smoothstep)
        // 비율이다: 0.1초 97%, 0.3초 78%, 0.5초 50%, 0.7초 22%, 1초 0%. 0.3초 섞기는 0.3초에 0%였다.
        [TestCase(3, 0.972f)]
        [TestCase(9, 0.784f)]
        [TestCase(15, 0.5f)]
        [TestCase(21, 0.216f)]
        [TestCase(30, 0f)]
        public void AfterTheSwitch_EveryBoneLagsTheNewSourceForOneSecond(int frames, float remaining)
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB));
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            for (var i = 30; i <= 30 + frames; i++) cleanup.TryRead(b, i * Dt, output);
            var spine = (int)HumanBodyBones.Spine;
            var left = Quaternion.Angle(output.BoneRotations[spine], PoseB(spine));
            Assert.That(left, Is.EqualTo(90f * remaining).Within(0.1f), "the upper body is still this far from the new source");
            var hipsLeft = Vector3.Distance(output.HipsPosition, HipsB) / Vector3.Distance(HipsA, HipsB);
            Assert.That(hipsLeft, Is.EqualTo(remaining).Within(0.001f), "the hips position lags the same way");
        }

        // 1초 전환 섞기 도중에 새 소스가 끊겼다 돌아오면 남은 차이도 1초로 섞는다(PR #235 검증). 90° 전환의
        // 한 프레임 최대는 끊기지 않을 때와 같은 4.5°이고, 엉덩이 위치도 같다.
        [TestCase(3)]
        [TestCase(6)]
        [TestCase(9)]
        [TestCase(15)]
        public void DropoutDuringTheSwitchBlend_KeepsSourceSwitchBlendSeconds(int dropoutStartFrame)
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB));
            var output = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 30; i++)
            {
                cleanup.TryRead(a, i * Dt, output);
                effective.Apply(output);
            }
            var filled = false;
            for (var i = 0; i < 75; i++)
            {
                b.Present = i < dropoutStartFrame || i >= dropoutStartFrame + 6; // 0.2초 끊김
                if (!cleanup.TryRead(b, (30 + i) * Dt, output)) continue;
                filled |= output.IsFilled;
                effective.Apply(output);
            }
            Assert.That(filled, Is.True, "the gap is a dropout, not jitter");
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(4.5f + 0.01f));
            Assert.That(effective.MaxHipsStep, Is.LessThanOrEqualTo(Vector3.Distance(HipsA, HipsB) * 1.5f / 30f + 1e-4f));
            Assert.That(MaxAngleTo(output, PoseB), Is.LessThan(0.01f), "the switch still ends on the new source");
        }

        // 끊김 복귀는 그대로 0.3초다(#226). 바꾼 섞기가 끝난 뒤 같은 소스가 끊겼다 돌아오면
        // 0.3초 뒤 새 입력 그대로다.
        [Test]
        public void DropoutAfterTheSwitch_StillReturnsOverBlendSeconds()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var bPose = Pose("b", PoseB, HipsB);
            var b = new PoseSource(bPose);
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            for (var i = 30; i < 70; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(MaxAngleTo(output, PoseB), Is.LessThan(0.01f));

            // 같은 소스가 끊긴 동안 90° 다른 자세로 움직였다가 돌아온다.
            b.Present = false;
            for (var i = 70; i < 80; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(cleanup.IsFilling, Is.True);
            for (var bone = 0; bone < MotionFrame.BoneCount; bone++) bPose.BoneRotations[bone] = PoseA(bone);
            b.Present = true;
            for (var i = 80; i <= 89; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(MaxAngleTo(output, PoseA), Is.LessThan(0.01f), "0.3 s after the return the output is the live input");
        }

        // 새 소스가 바꾼 뒤 한참 있다가 처음 믿는 뼈(사람이 화면에 들어온 팔 등)는 가렸던 뼈가 돌아오는 것처럼 0.3초다.
        [Test]
        public void BoneTheNewSourceTrustsLater_ReturnsOverBlendSeconds()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var bPose = Pose("b", PoseB, HipsB, 0f);
            var b = new PoseSource(bPose);
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            for (var i = 30; i < 75; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(Quaternion.Angle(output.GetRotation(Leg), PoseA((int)Leg)), Is.LessThan(0.01f), "held");
            bPose.BoneConfidence[(int)Leg] = 1f;
            for (var i = 75; i <= 84; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(Quaternion.Angle(output.GetRotation(Leg), PoseB((int)Leg)), Is.LessThan(0.01f),
                "0.3 s after the bone is first trusted it follows the new source");
        }

        [Test]
        public void NewSourceLate_HoldsTheLastPoseLikeADropout()
        {
            var cleanup = new MotionCleanup();
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB)) { Present = false };
            var output = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 30; i++)
            {
                cleanup.TryRead(a, i * Dt, output);
                effective.Apply(output);
            }

            // 새 소스가 15프레임(0.5초) 동안 아무것도 내지 않는다: 0.1초까지는 새로 입힐 것이 없고, 그 뒤로는 메운 프레임.
            for (var i = 30; i < 45; i++)
            {
                var now = i * Dt;
                var read = cleanup.TryRead(b, now, output);
                var gap = now - 29 * Dt;
                Assert.That(read, Is.EqualTo(gap > MotionCleanup.DefaultGapSeconds), $"frame {i}");
                if (!read) continue;
                Assert.That(output.IsFilled, Is.True);
                Assert.That(MaxAngleTo(output, PoseA), Is.LessThan(0.01f), "the last pose holds");
                effective.Apply(output);
            }
            Assert.That(cleanup.IsFilling, Is.True);

            // 늦게 온 첫 프레임도 소스 전환이라 1초(30프레임) 동안 섞는다(#226).
            b.Present = true;
            for (var i = 45; i <= 75; i++)
            {
                Assert.That(cleanup.TryRead(b, i * Dt, output), Is.True);
                effective.Apply(output);
            }
            Assert.That(effective.MaxStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(MaxAngleTo(output, PoseB), Is.LessThan(0.01f));
        }

        // 웹캠의 하체처럼 새 소스가 한 번도 믿을 값을 내지 않는 뼈는 바꾸기 전 회전과 신뢰도를 붙잡는다.
        [TestCase(0f)]
        [TestCase(0.3f)]
        public void BoneTheNewSourceNeverTrusts_KeepsTheHeldRotation(float legConfidence)
        {
            var cleanup = new MotionCleanup();
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB, legConfidence));
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            for (var i = 30; i < 120; i++)
            {
                Assert.That(cleanup.TryRead(b, i * Dt, output), Is.True);
                Assert.That(Quaternion.Angle(output.GetRotation(Leg), PoseA((int)Leg)), Is.LessThan(0.01f), $"frame {i}");
                Assert.That(output.GetConfidence(Leg), Is.EqualTo(1f), "the held bone keeps the last trusted confidence");
            }
            Assert.That(Quaternion.Angle(output.GetRotation(HumanBodyBones.Spine), PoseB((int)HumanBodyBones.Spine)),
                Is.LessThan(0.01f), "the bones the new source trusts follow it");
        }

        // 바꾼 뒤의 뼈는 처음 보는 뼈처럼 문턱 + 히스테리시스(0.6)가 필요하다: 0.55는 붙잡힌다.
        [Test]
        public void AfterTheSwitch_BonesNeedTheThresholdPlusHysteresis()
        {
            var cleanup = new MotionCleanup();
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB, 0.55f));
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            for (var i = 30; i < 60; i++) cleanup.TryRead(b, i * Dt, output);
            Assert.That(Quaternion.Angle(output.GetRotation(Leg), PoseA((int)Leg)), Is.LessThan(0.01f));
        }

        // 끈 경로는 바뀌지 않았다: 새 소스의 프레임을 그대로 낸다(튀는 것이 끄기의 뜻이다).
        [Test]
        public void Disabled_SwitchPassesTheNewSourceThrough()
        {
            var cleanup = new MotionCleanup { Enabled = false };
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB));
            var output = new MotionFrame();
            for (var i = 0; i < 30; i++) cleanup.TryRead(a, i * Dt, output);
            Assert.That(cleanup.TryRead(b, 30 * Dt, output), Is.True);
            Assert.That(MaxAngleTo(output, PoseB), Is.LessThan(0.01f));
            Assert.That(output.HipsPosition, Is.EqualTo(HipsB));
        }

        // 같은 인스턴스를 계속 읽으면 바꾸기가 아니다: 출력이 다른 클린업에 같은 입력을 넣은 것과 같다.
        [Test]
        public void SameSource_OutputUnchanged()
        {
            var switching = new MotionCleanup();
            var plain = new MotionCleanup();
            var a1 = new PoseSource(Pose("a", PoseA, HipsA));
            var a2 = new PoseSource(Pose("a", PoseA, HipsA));
            var out1 = new MotionFrame();
            var out2 = new MotionFrame();
            for (var i = 0; i < 60; i++)
            {
                a1.Present = a2.Present = i % 17 >= 5; // 끊김도 섞는다
                Assert.That(switching.TryRead(a1, i * Dt, out1), Is.EqualTo(plain.TryRead(a2, i * Dt, out2)));
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                    Assert.That(out1.BoneRotations[b], Is.EqualTo(out2.BoneRotations[b]), $"frame {i} bone {b}");
            }
        }

        // 불변식 5: 소스를 자주 바꿔도 프레임마다 할당이 없다.
        [Test]
        public void SwitchingSources_DoesNotAllocatePerFrame()
        {
            var cleanup = new MotionCleanup();
            var a = new PoseSource(Pose("a", PoseA, HipsA));
            var b = new PoseSource(Pose("b", PoseB, HipsB, 0.3f));
            var output = new MotionFrame();
            for (var i = 0; i < 5; i++) cleanup.TryRead(a, i * Dt, output);
            Assert.That(() =>
            {
                for (var i = 5; i < 400; i++)
                {
                    var source = i / 20 % 2 == 0 ? a : b;
                    source.Present = i % 13 >= 3;
                    if (i % 90 == 0) cleanup.Enabled = !cleanup.Enabled;
                    cleanup.TryRead(source, i * Dt, output);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
