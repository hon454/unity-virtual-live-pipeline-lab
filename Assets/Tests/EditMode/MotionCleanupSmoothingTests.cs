using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;

namespace VirtualLive.Tests
{
    // 클린업의 떨림 필터(ARCHITECTURE.md "클린업"): 관절 회전마다 One Euro filter가 돈다. 멈춘 관절의 떨림은
    // 줄이고, 빠르게 도는 관절은 정해진 프레임 수 안에서 따라온다. 메운 프레임과 복귀 섞기에서 튀지 않는다.
    public class MotionCleanupSmoothingTests
    {
        const double Dt = 1.0 / 30.0; // 클립과 같은 30 fps
        const float JitterDegrees = 2f; // 송신기 떨림 결함과 같은 RMS 회전각
        const float StepLimit = 20f; // MotionCleanupTests와 같은 한 프레임 회전 변화 상한(도)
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

        // 송신기(Tools/sender_faults.py Jitter)와 같은 잡음: 회전 벡터의 성분마다 σ = degrees/√3인 정규 분포.
        sealed class Jitter
        {
            readonly System.Random _random;
            readonly float _sigma;

            public Jitter(int seed, float degrees)
            {
                _random = new System.Random(seed);
                _sigma = degrees / Mathf.Sqrt(3f);
            }

            public Quaternion Apply(Quaternion q)
            {
                var v = new Vector3(Gauss(), Gauss(), Gauss()) * _sigma;
                return v.sqrMagnitude < 1e-12f ? q : q * Quaternion.AngleAxis(v.magnitude, v.normalized);
            }

            float Gauss()
            {
                var u1 = 1.0 - _random.NextDouble();
                var u2 = _random.NextDouble();
                return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
            }
        }

        static MotionFrame Frame(int i, Quaternion arm, float armConfidence = 1f)
        {
            var f = new MotionFrame { SourceId = "scripted", Sequence = (uint)i, SourceTime = 100.0 + i * Dt, ReceiveTime = i * Dt };
            f.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            f.SetBone(Arm, arm, armConfidence);
            f.HipsPosition = new Vector3(0f, 0.9f, 0f);
            return f;
        }

        static float Rms(float sumOfSquares, int count) => Mathf.Sqrt(sumOfSquares / count);

        // 멈춘 팔에 2° 떨림: 참값과의 오차와 이웃 프레임 사이 흔들림을 잰다(필터가 자리 잡은 30프레임 뒤부터).
        static (float error, float shake) StillArm(bool smoothing)
        {
            var truth = Quaternion.Euler(30f, 10f, 0f);
            var jitter = new Jitter(77, JitterDegrees);
            var cleanup = new MotionCleanup { Smoothing = smoothing };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            float error = 0f, shake = 0f;
            var count = 0;
            var previous = Quaternion.identity;
            for (var i = 0; i < 330; i++)
            {
                source.Next = Frame(i, jitter.Apply(truth));
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                var arm = output.GetRotation(Arm);
                if (i >= 30)
                {
                    var e = Quaternion.Angle(arm, truth);
                    var s = Quaternion.Angle(arm, previous);
                    error += e * e;
                    shake += s * s;
                    count++;
                }
                previous = arm;
            }
            return (Rms(error, count), Rms(shake, count));
        }

        [Test]
        public void StillBoneWithJitter_OutputShakesLess()
        {
            var raw = StillArm(false);
            var smoothed = StillArm(true);
            TestContext.Out.WriteLine($"error rms {raw.error:F2}° → {smoothed.error:F2}°, shake rms {raw.shake:F2}° → {smoothed.shake:F2}°");
            Assert.That(raw.error, Is.InRange(1.6f, 2.4f), "off, the jitter passes through as it is");
            Assert.That(smoothed.error, Is.LessThan(raw.error * 0.5f), $"error {raw.error:F2}° → {smoothed.error:F2}°");
            Assert.That(smoothed.shake, Is.LessThan(raw.shake * 0.4f), $"shake {raw.shake:F2}° → {smoothed.shake:F2}°");
        }

        // 360 °/s(한 프레임 12°)로 도는 팔. 처음부터 끝까지 출력이 입력보다 2프레임(24°) 넘게 늦지 않는다.
        [TestCase(0f)]
        [TestCase(JitterDegrees)]
        public void FastRotation_FollowsWithinTwoFrames(float jitterDegrees)
        {
            const float speed = 12f; // 도/프레임
            var jitter = new Jitter(7, jitterDegrees);
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var maxLag = 0f;
            var lateLag = 0f;
            for (var i = 0; i < 90; i++)
            {
                var truth = Quaternion.Euler(i * speed, 0f, 0f);
                source.Next = Frame(i, jitterDegrees > 0f ? jitter.Apply(truth) : truth);
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                var lag = Quaternion.Angle(output.GetRotation(Arm), truth);
                maxLag = Mathf.Max(maxLag, lag);
                if (i >= 15) lateLag = Mathf.Max(lateLag, lag);
            }
            TestContext.Out.WriteLine($"lag max {maxLag / speed:F2} frames, after 0.5 s {lateLag / speed:F2} frames");
            Assert.That(maxLag, Is.LessThan(2f * speed), $"max lag {maxLag / speed:F2} frames");
            Assert.That(lateLag, Is.LessThan(1f * speed), $"lag after 0.5 s {lateLag / speed:F2} frames");
        }

        // 떨리며 도는 팔이 가려졌다 돌아오고, 그 뒤 입력이 끊겼다 돌아온다. 필터가 켜져 있어도 메운 프레임은
        // 마지막 출력 그대로고, 두 복귀에서 한 프레임에 StepLimit 넘게 튀지 않는다.
        [Test]
        public void WithOcclusionAndDropout_FilledFramesHoldAndReturnsDoNotPop()
        {
            const float speed = 3f;
            var jitter = new Jitter(24, JitterDegrees);
            var cleanup = new MotionCleanup { GapSeconds = 0.09f };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var maxStep = 0f;
            var filled = 0;
            Quaternion previous = default, last = default;
            for (var i = 0; i < 150; i++)
            {
                var occluded = i >= 30 && i < 50;
                var missing = i >= 70 && i < 90;
                var truth = Quaternion.Euler(i * speed, 0f, 0f);
                source.Next = missing ? null : Frame(i, jitter.Apply(truth), occluded ? 0f : 1f);
                if (!cleanup.TryRead(source, i * Dt, output)) continue;
                var arm = output.GetRotation(Arm);
                if (output.IsFilled)
                {
                    filled++;
                    Assert.That(Quaternion.Angle(arm, last), Is.LessThan(0.01f), $"frame {i}: a filled frame repeats the last output");
                }
                else last = arm;
                if (i > 0) maxStep = Mathf.Max(maxStep, Quaternion.Angle(arm, previous));
                previous = arm;
            }
            TestContext.Out.WriteLine($"max step {maxStep:F2}° at {speed}°/frame input");
            Assert.That(filled, Is.EqualTo(18));
            Assert.That(maxStep, Is.LessThan(StepLimit));
            var end = Quaternion.Euler(149 * speed, 0f, 0f);
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), end), Is.LessThan(10f), "the filter has caught up after the returns (about 2 frames of lag at 90 °/s)");
        }

        // 화면 프레임에 맞춰 읽으면 읽는 간격이 1/60초와 1/20초로 번갈아 들쭉날쭉하다. 필터는 송신 시각(t0)의
        // 간격을 쓰므로 고른 간격으로 읽은 것과 같은 결과를 낸다.
        [Test]
        public void UnevenReads_UseTheSenderClock()
        {
            var even = new MotionCleanup();
            var uneven = new MotionCleanup();
            var a = new ScriptedSource();
            var b = new ScriptedSource();
            var outA = new MotionFrame();
            var outB = new MotionFrame();
            var jitter = new Jitter(3, JitterDegrees);
            var readTime = 0.0;
            for (var i = 0; i < 120; i++)
            {
                var frame = Frame(i, jitter.Apply(Quaternion.Euler(i * 4f, 0f, 0f)));
                a.Next = frame;
                b.Next = frame;
                readTime += i % 2 == 0 ? 1.0 / 60.0 : 1.0 / 20.0;
                Assert.That(even.TryRead(a, i * Dt, outA), Is.True);
                Assert.That(uneven.TryRead(b, readTime, outB), Is.True);
                Assert.That(Quaternion.Angle(outA.GetRotation(Arm), outB.GetRotation(Arm)), Is.LessThan(0.01f), $"frame {i}");
            }
        }

        // 송신 시각이 0.5초 넘게 건너뛴 프레임(1초마다 뽑은 고정값 녹화를 빠르게 재생하는 경우 등)은 이어진
        // 움직임이 아니다. 필터는 그 사이를 거르지 않고 새로 시작하므로 프레임이 그대로 나간다.
        [Test]
        public void SenderClockJump_RestartsTheFilter()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            for (var i = 0; i < 20; i++)
            {
                var input = Frame(i * 30, Quaternion.Euler(i * 50f, i * 20f, 0f));
                source.Next = input;
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                Assert.That(Quaternion.Angle(output.GetRotation(Arm), input.GetRotation(Arm)), Is.LessThan(0.01f), $"frame {i}");
            }
        }

        // 끄면 #76의 클린업 그대로다: 가리지도 끊기지도 않은 떨림 입력은 그대로 나간다.
        [Test]
        public void SmoothingOff_PassesJitterThrough()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var jitter = new Jitter(5, JitterDegrees);
            for (var i = 0; i < 60; i++)
            {
                var input = Frame(i, jitter.Apply(Quaternion.Euler(i * 3f, 0f, 0f)));
                source.Next = input;
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                for (var bone = 0; bone < MotionFrame.BoneCount; bone++)
                    Assert.That(Quaternion.Angle(output.BoneRotations[bone], input.BoneRotations[bone]), Is.LessThan(0.01f),
                        $"frame {i} bone {bone}");
            }
        }

        // Play 중에 필터를 끄고 켜도 그 순간 튀지 않는다(필터 지연만큼의 차이를 BlendSeconds 동안 섞는다).
        [Test]
        public void TogglingSmoothing_DoesNotPop()
        {
            const float speed = 6f; // 180 °/s: 필터 지연이 한 프레임 남짓이라 바로 바꾸면 그만큼 튄다
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var maxStep = 0f;
            Quaternion previous = default;
            for (var i = 0; i < 120; i++)
            {
                if (i == 40) cleanup.Smoothing = false;
                if (i == 80) cleanup.Smoothing = true;
                source.Next = Frame(i, Quaternion.Euler(i * speed, 0f, 0f));
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                var arm = output.GetRotation(Arm);
                if (i > 0) maxStep = Mathf.Max(maxStep, Quaternion.Angle(arm, previous));
                previous = arm;
            }
            TestContext.Out.WriteLine($"max step {maxStep:F2}° at {speed}°/frame input");
            Assert.That(maxStep, Is.LessThan(speed * 1.5f), $"max step {maxStep:F2}° at {speed}°/frame input");
        }

        [Test]
        public void UnusableSettings_FallBackToDefaults()
        {
            var cleanup = new MotionCleanup
            {
                SmoothingSettings = new OneEuroSettings { MinCutoff = float.NaN, Beta = -1f, DerivativeCutoff = 0f },
            };
            Assert.That(cleanup.SmoothingSettings, Is.EqualTo(OneEuroSettings.Default));
            var custom = new OneEuroSettings { MinCutoff = 0.5f, Beta = 0.02f, DerivativeCutoff = 2f };
            cleanup.SmoothingSettings = custom;
            Assert.That(cleanup.SmoothingSettings, Is.EqualTo(custom));
        }
    }
}
