using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 신뢰도 문턱(이슈 #165, ARCHITECTURE.md "클린업"의 "가림"): 문턱(기본 0.5) 아래인 뼈는 신뢰도 0처럼
    // 붙잡고, 붙잡힌 뼈는 문턱 + 히스테리시스(기본 0.6)에 닿아야 돌아온다. 0/1만 내는 입력은 문턱이 생기기
    // 전과 출력이 같다.
    public class MotionCleanupConfidenceTests
    {
        const double Dt = 1.0 / 30.0;
        const float StepLimit = 20f; // 30 fps 한 프레임에 허용하는 회전 변화(도)
        const float ArmSpeed = 3f; // 입력이 한 프레임에 돌리는 각도(도)
        static readonly HumanBodyBones Arm = HumanBodyBones.LeftUpperArm;

        sealed class ScriptedSource : IMotionSource
        {
            public MotionFrame Next;
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;
            public string SourceId => "scripted";

            public bool TryReadLatest(MotionFrame destination)
            {
                if (Next == null || destination == null) return false;
                destination.CopyFrom(Next);
                Next = null;
                return true;
            }

            public void Dispose() { }
        }

        // 왼팔이 X축으로 frame * ArmSpeed도 돌아간 프레임. 다른 뼈는 신뢰도 1이다.
        static MotionFrame InputFrame(int frame, float armConfidence)
        {
            var f = new MotionFrame
                { SourceId = "scripted", Sequence = (uint)frame, SourceTime = frame * Dt, ReceiveTime = frame * Dt };
            f.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            f.SetBone(HumanBodyBones.Spine, Quaternion.Euler(5f, 0f, 0f), 1f);
            f.SetBone(Arm, Quaternion.Euler(frame * ArmSpeed, 0f, 0f), armConfidence);
            f.HipsPosition = new Vector3(0f, 0.9f, frame * 0.02f);
            return f;
        }

        // 리타기터가 실제로 입히는 팔: 신뢰도가 0 이하면 이전 회전을 유지한다(HumanoidRetargeter).
        sealed class Effective
        {
            public Quaternion Arm = Quaternion.identity;
            public float MaxStep;
            bool _has;

            public void Apply(MotionFrame f)
            {
                var arm = f.GetConfidence(MotionCleanupConfidenceTests.Arm) > 0f
                    ? f.GetRotation(MotionCleanupConfidenceTests.Arm)
                    : Arm;
                if (_has) MaxStep = Mathf.Max(MaxStep, Quaternion.Angle(Arm, arm));
                Arm = arm;
                _has = true;
            }
        }

        [TestCase(0.1f, true)]
        [TestCase(0.9f, false)]
        public void ConfidenceBelowTheThreshold_IsHeld_AboveItPasses(float lowConfidence, bool held)
        {
            Func<int, float> confidence = i => i >= 30 && i < 50 ? lowConfidence : 1f;
            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            Quaternion last = default;
            for (var i = 0; i < 90; i++)
            {
                source.Next = InputFrame(i, confidence(i));
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
                if (i == 29) last = output.GetRotation(Arm);
                if (i < 30 || i >= 50) continue;
                if (held)
                {
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), last), Is.LessThan(0.01f), $"frame {i}: not held");
                    Assert.That(output.GetConfidence(Arm), Is.EqualTo(1f), "held with the last trusted confidence");
                }
                else
                {
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(i, 1f).GetRotation(Arm)),
                        Is.LessThan(0.01f), $"frame {i}: should pass through");
                    Assert.That(output.GetConfidence(Arm), Is.EqualTo(lowConfidence));
                }
            }
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(89, 1f).GetRotation(Arm)), Is.LessThan(0.01f),
                "the blend should end on the live value");
        }

        [Test]
        public void HeldBone_ComesBackOnlyAboveThresholdPlusHysteresis()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            Assert.That(cleanup.ConfidenceThreshold, Is.EqualTo(MotionCleanup.DefaultConfidenceThreshold));
            Assert.That(cleanup.ConfidenceHysteresis, Is.EqualTo(MotionCleanup.DefaultConfidenceHysteresis));
            var source = new ScriptedSource();
            var output = new MotionFrame();
            // 0..9: 1(믿음), 10..19: 0.55(믿던 뼈는 문턱 0.5까지 믿는다), 20..29: 0.45(붙잡음),
            // 30..39: 0.55(붙잡힌 뼈는 0.6이 필요하다), 40..: 0.65(돌아온다)
            float Confidence(int i) => i < 10 ? 1f : i < 20 ? 0.55f : i < 30 ? 0.45f : i < 40 ? 0.55f : 0.65f;
            Quaternion held = default;
            for (var i = 0; i < 60; i++)
            {
                source.Next = InputFrame(i, Confidence(i));
                cleanup.TryRead(source, i * Dt, output);
                var live = InputFrame(i, 1f).GetRotation(Arm);
                var angle = Quaternion.Angle(output.GetRotation(Arm), live);
                if (i < 20) Assert.That(angle, Is.LessThan(0.01f), $"frame {i}: trusted, should pass");
                if (i == 19) held = output.GetRotation(Arm);
                if (i >= 20 && i < 40)
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), held), Is.LessThan(0.01f), $"frame {i}: should hold");
                if (i == 41) Assert.That(angle, Is.GreaterThan(0.5f), "the return should blend, not jump");
            }
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(59, 1f).GetRotation(Arm)), Is.LessThan(0.01f));
        }

        // 문턱 근처를 오가는 입력: 히스테리시스 안에서 오가면 붙잡힌 채로 있고(깜박이지 않음), 두 경계를 매 프레임
        // 넘나들어도 돌아오는 섞기가 회전 변화를 한 프레임 20° 아래로 막는다.
        [TestCase(0.45f, 0.55f, true, false)]
        [TestCase(0.40f, 0.70f, false, false)]
        [TestCase(0.40f, 0.70f, false, true)]
        public void ConfidenceWaveringAroundTheThreshold_DoesNotPop(float low, float high, bool staysHeld, bool smoothing)
        {
            var cleanup = new MotionCleanup { Smoothing = smoothing };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            Quaternion held = default;
            for (var i = 0; i < 180; i++)
            {
                // 30..149 동안 low와 high를 번갈아 낸다. 팔은 그동안 한 바퀴(360°)를 돌아, 돌아올 때 붙잡은
                // 회전과 거의 같은 자리에 있다(돌아오는 섞기의 크기가 아니라 깜박임을 본다).
                var confidence = i < 30 || i >= 150 ? 1f : i % 2 == 0 ? low : high;
                source.Next = InputFrame(i, confidence);
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
                if (i == 29) held = output.GetRotation(Arm);
                if (staysHeld && i >= 30 && i < 150)
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), held), Is.LessThan(0.01f), $"frame {i}: flickered");
            }
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
        }

        [Test]
        public void NoisyConfidenceAroundTheThreshold_DoesNotPop()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            var random = new System.Random(165);
            for (var i = 0; i < 600; i++)
            {
                // 팔은 ±30°를 2초 주기로 흔든다(한 프레임 최대 약 3°). 신뢰도는 0.35~0.65에서 매 프레임 흔들린다.
                var confidence = i < 30 ? 1f : 0.5f + (float)(random.NextDouble() * 0.3 - 0.15);
                var frame = InputFrame(i, confidence);
                frame.SetBone(Arm, Quaternion.Euler(30f * Mathf.Sin(i * Mathf.PI / 30f), 0f, 0f), confidence);
                source.Next = frame;
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
            }
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
        }

        // 0/1만 내는 입력(BVH, MVN, VMC)은 문턱 0·히스테리시스 0(문턱이 생기기 전 규칙: 0보다 크면 믿는다)과
        // 출력이 비트 단위로 같다. 가림, 끊김, 떨림 필터, 끄고 켜기를 섞는다.
        [Test]
        public void ZeroOneConfidence_OutputMatchesTheRuleBeforeTheThreshold()
        {
            var current = new MotionCleanup();
            var before = new MotionCleanup { ConfidenceThreshold = 0f, ConfidenceHysteresis = 0f };
            var sourceA = new ScriptedSource();
            var sourceB = new ScriptedSource();
            var outA = new MotionFrame();
            var outB = new MotionFrame();
            var random = new System.Random(1650);
            for (var i = 0; i < 900; i++)
            {
                if (i % 97 == 0) current.Enabled = before.Enabled = !current.Enabled;
                if (i % 61 == 0) current.Smoothing = before.Smoothing = !current.Smoothing;
                MotionFrame frame = null;
                if (i % 40 >= 6)
                {
                    frame = InputFrame(i, random.Next(5) == 0 ? 0f : 1f);
                    for (var b = 0; b < MotionFrame.BoneCount; b++)
                    {
                        var jitter = Quaternion.Euler((float)random.NextDouble() * 4f, (float)random.NextDouble() * 4f, 0f);
                        frame.BoneRotations[b] = jitter * frame.BoneRotations[b];
                        if (frame.BoneConfidence[b] > 0f && random.Next(7) == 0) frame.BoneConfidence[b] = 0f;
                        else if (random.Next(3) == 0) frame.BoneConfidence[b] = 1f;
                    }
                }
                sourceA.Next = frame;
                sourceB.Next = frame;
                var readA = current.TryRead(sourceA, i * Dt, outA);
                var readB = before.TryRead(sourceB, i * Dt, outB);
                Assert.That(readA, Is.EqualTo(readB), $"frame {i}");
                if (!readA) continue;
                Assert.That(outA.IsFilled, Is.EqualTo(outB.IsFilled), $"frame {i}");
                Assert.That(outA.HipsPosition, Is.EqualTo(outB.HipsPosition), $"frame {i}");
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    Assert.That(outA.BoneRotations[b], Is.EqualTo(outB.BoneRotations[b]), $"frame {i} bone {b}");
                    Assert.That(outA.BoneConfidence[b], Is.EqualTo(outB.BoneConfidence[b]), $"frame {i} bone {b}");
                }
            }
        }

        // 끈 동안에는 입력 그대로(0.3인 뼈도 보인다). 그때 켜면 보이던 자세를 붙잡고, 믿을 만해질 때 섞어 돌아온다.
        [Test]
        public void SwitchingCleanupOnWithLowConfidence_HoldsWhatIsShown()
        {
            // 끝에서 입력 값과 비교하려고 떨림 필터의 지연을 뺀다.
            var cleanup = new MotionCleanup { Enabled = false, Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            for (var i = 0; i < 120; i++)
            {
                if (i == 40) cleanup.Enabled = true;
                var confidence = i >= 20 && i < 60 ? 0.3f : 1f;
                source.Next = InputFrame(i, confidence);
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                effective.Apply(output);
                if (i >= 20 && i < 40)
                    Assert.That(output.GetConfidence(Arm), Is.EqualTo(0.3f), "off passes low confidence through");
                if (i >= 40 && i < 60)
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(39, 1f).GetRotation(Arm)),
                        Is.LessThan(0.01f), $"frame {i}: should hold the pose shown when switched on");
            }
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(119, 1f).GetRotation(Arm)), Is.LessThan(0.01f));
        }

        [Test]
        public void UnusableSettings_FallBackToDefaults()
        {
            var cleanup = new MotionCleanup { ConfidenceThreshold = float.NaN, ConfidenceHysteresis = float.PositiveInfinity };
            Assert.That(cleanup.ConfidenceThreshold, Is.EqualTo(MotionCleanup.DefaultConfidenceThreshold));
            Assert.That(cleanup.ConfidenceHysteresis, Is.EqualTo(MotionCleanup.DefaultConfidenceHysteresis));
            cleanup.ConfidenceThreshold = 3f;
            cleanup.ConfidenceHysteresis = -1f;
            Assert.That(cleanup.ConfidenceThreshold, Is.EqualTo(1f));
            Assert.That(cleanup.ConfidenceHysteresis, Is.Zero);
        }

        // 불변식 5: 0~1 사이 신뢰도에서도 프레임마다 할당이 없다.
        [Test]
        public void FractionalConfidence_DoesNotAllocatePerFrame()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var frames = new MotionFrame[300];
            var random = new System.Random(7);
            for (var i = 0; i < frames.Length; i++) frames[i] = InputFrame(i, (float)random.NextDouble());
            for (var i = 0; i < 5; i++)
            {
                source.Next = frames[i];
                cleanup.TryRead(source, i * Dt, output);
            }
            Assert.That(() =>
            {
                for (var i = 5; i < frames.Length; i++)
                {
                    if (i % 50 == 0) cleanup.Enabled = !cleanup.Enabled;
                    source.Next = i % 29 < 4 ? null : frames[i];
                    cleanup.TryRead(source, i * Dt, output);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
