using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 운영자 콘솔에서 클린업과 떨림 필터를 Play 중에 켜고 끈다(#93). 어느 쪽으로 바꿔도, 섞는 도중에 되돌려도
    // 자세가 튀지 않는다. 팔이 x축으로 한 프레임에 speed°씩 도는 입력에서, 출력의 한 프레임 회전(부호 있음)이
    // 이웃 프레임과 얼마나 다른지(튐)를 잰다. 튐은 앞으로 넘치는 것과 뒤로 돌아가는 것을 함께 잡는다.
    public sealed class MotionCleanupToggleTests
    {
        const double Dt = 1.0 / 30.0;
        const float Speed = 6f; // 180 °/s: 필터 지연이 약 10°라 바로 바꾸면 그만큼 튄다
        // 필터를 다 끈 뒤 새로 시작하면 지연이 0에서 약 10°로 쌓이며 한 프레임 회전이 한 번 4.7° 줄어든다(필터 고유,
        // 고치기 전과 같다). 기준선 테스트만 이 상한을 쓴다. 다른 테스트는 바꾸지 않을 때의 튐 + 0.5°를 넘지 않는다.
        const float PopLimit = 5f;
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

        static MotionFrame Frame(int i, float speed = Speed)
        {
            var f = new MotionFrame { SourceId = "scripted", Sequence = (uint)i, SourceTime = 100.0 + i * Dt, ReceiveTime = i * Dt };
            f.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            f.SetBone(Arm, Quaternion.Euler(i * speed, 0f, 0f), 1f);
            f.HipsPosition = new Vector3(0.002f * i, 0.9f, 0f);
            return f;
        }

        // x축 회전의 부호 있는 각(도). 모든 팔 회전이 x축이라 프레임 사이 회전을 부호까지 읽는다.
        static float SignedStep(Quaternion from, Quaternion to)
        {
            var q = Quaternion.Inverse(from) * to;
            if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            return 2f * Mathf.Atan2(q.x, q.w) * Mathf.Rad2Deg;
        }

        // 프레임을 돌리며 frame마다 toggle(i, cleanup)을 먼저 부른다. 한 프레임 회전이 바로 앞 프레임의 회전과
        // 가장 크게 다른 값(도), 한 프레임 회전의 최대(도), 엉덩이 한 프레임 이동의 최대(m). occluded(i)면 그 프레임의
        // 팔 신뢰도가 0이다. 리타기터처럼 신뢰도가 0인 팔은 이전 회전을 그대로 둔다.
        static (float pop, float maxStep, float maxHipsStep) Run(Action<int, MotionCleanup> toggle,
            Func<int, bool> present = null, float speed = Speed, int frames = 120, Func<int, bool> occluded = null)
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            float pop = 0f, maxStep = 0f, maxHipsStep = 0f;
            Quaternion? previous = null;
            float? previousStep = null;
            Vector3? previousHips = null;
            for (var i = 0; i < frames; i++)
            {
                toggle(i, cleanup);
                var has = present == null || present(i);
                MotionFrame next = null;
                if (has)
                {
                    next = Frame(i, speed);
                    if (occluded != null && occluded(i)) next.SetBone(Arm, Quaternion.identity, 0f);
                }
                source.Next = next;
                if (!cleanup.TryRead(source, i * Dt, output)) continue;
                Assert.That(float.IsNaN(output.GetRotation(Arm).x) || float.IsNaN(output.HipsPosition.x), Is.False, $"frame {i}");
                if (previousHips.HasValue) maxHipsStep = Mathf.Max(maxHipsStep, (output.HipsPosition - previousHips.Value).magnitude);
                previousHips = output.HipsPosition;
                if (!(output.BoneConfidence[(int)Arm] > 0f)) continue; // 리타기터는 이전 회전을 둔다
                var arm = output.GetRotation(Arm);
                if (previous.HasValue)
                {
                    var step = SignedStep(previous.Value, arm);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(step));
                    if (previousStep.HasValue) pop = Mathf.Max(pop, Mathf.Abs(step - previousStep.Value));
                    previousStep = step;
                }
                previous = arm;
            }
            return (pop, maxStep, maxHipsStep);
        }

        // 바꾸지 않을 때와 필터를 끄고 다 섞인 뒤 다시 켤 때(필터 고유의 변화)의 튐. 아래 테스트의 기준선이다.
        [Test]
        public void Baseline_NoToggleAndFullOffThenOn()
        {
            var still = Run((i, c) => { }).pop;
            var full = Run((i, c) =>
            {
                if (i == 40) c.Smoothing = false;
                if (i == 80) c.Smoothing = true;
            }).pop;
            TestContext.Out.WriteLine($"no toggle: pop {still:F2}°; filter off 40 frames then on: pop {full:F2}°");
            Assert.That(still, Is.LessThan(PopLimit));
            Assert.That(full, Is.LessThan(PopLimit));
        }

        // PR #84 검증 메모: 떨림 필터를 끈 뒤 0.3초(9프레임) 안에 다시 켜면 섞인 만큼이 한 프레임에 필터 값으로
        // 돌아갔다(최대 필터 지연 약 10°). 이제 섞인 데서 거꾸로 다시 섞는다.
        [TestCase(1)]
        [TestCase(3)]
        [TestCase(5)]
        [TestCase(8)]
        public void ReEnablingSmoothingWithinTheFade_DoesNotPop(int framesOff)
        {
            var pop = Run((i, c) =>
            {
                if (i == 40) c.Smoothing = false;
                if (i == 40 + framesOff) c.Smoothing = true;
            }).pop;
            var still = Run((i, c) => { }).pop;
            TestContext.Out.WriteLine($"filter off for {framesOff} frames: pop {pop:F2}° (no toggle {still:F2}°)");
            // 필터가 계속 돌므로 바꾸지 않을 때보다 거의 크지 않다.
            Assert.That(pop, Is.LessThan(still + 0.5f));
        }

        // 섞는 도중 여러 번 거꾸로 바꿔도 같다.
        [Test]
        public void FlippingSmoothingRepeatedly_DoesNotPop()
        {
            var pop = Run((i, c) =>
            {
                if (i >= 40 && i < 70 && (i - 40) % 3 == 0) c.Smoothing = !c.Smoothing;
            }).pop;
            var still = Run((i, c) => { }).pop;
            TestContext.Out.WriteLine($"pop {pop:F2}° (no toggle {still:F2}°)");
            Assert.That(pop, Is.LessThan(still + 0.5f));
        }

        // 클린업을 끄면 0.3초 동안 클린업 출력에서 입력 그대로로 섞이고, 그 뒤로는 입력 그대로다. 다시 켜면
        // 입력 그대로에서 새로 시작한 클린업 출력으로 섞인다. 섞는 도중에 되돌리면 섞인 데서 거꾸로 섞는다.
        [Test]
        public void TogglingCleanup_DoesNotPop_AndPassesThroughAfterTheFade()
        {
            var pop = Run((i, c) =>
            {
                if (i == 40) c.Enabled = false;
                if (i == 80) c.Enabled = true;
                if (i == 110) c.Enabled = false;
                if (i == 113) c.Enabled = true; // 섞어 나가는 도중에 다시 켠다
            }, frames: 140).pop;
            var still = Run((i, c) => { }, frames: 140).pop;
            TestContext.Out.WriteLine($"pop {pop:F2}° (no toggle {still:F2}°)");
            Assert.That(pop, Is.LessThan(still + 0.5f));

            // 다 섞인 뒤로는 입력 그대로다(엉덩이도).
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var hipsStep = 0f;
            Vector3? previousHips = null;
            for (var i = 0; i < 80; i++)
            {
                if (i == 40) cleanup.Enabled = false;
                var input = Frame(i);
                source.Next = input;
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                if (previousHips.HasValue) hipsStep = Mathf.Max(hipsStep, (output.HipsPosition - previousHips.Value).magnitude);
                previousHips = output.HipsPosition;
                if (i < 50) continue;
                Assert.That(output.GetRotation(Arm), Is.EqualTo(input.GetRotation(Arm)), $"frame {i}: not passed through");
                Assert.That(output.HipsPosition, Is.EqualTo(input.HipsPosition), $"frame {i}");
            }
            Assert.That(hipsStep, Is.LessThan(0.0021f), "hips moved more than the input's 2 mm per frame");
        }

        // 끊긴 동안 클린업을 끄면, 돌아온 첫 프레임이 끊김 복귀처럼 섞인다(바로 입력으로 가지 않는다).
        [Test]
        public void CleanupOffDuringDropout_ReturnIsBlended()
        {
            const float slow = 3f; // 20프레임 끊김 뒤 입력이 60° 앞서 있다
            var maxStep = Run((i, c) =>
            {
                if (i == 50) c.Enabled = false;
            }, i => i < 40 || i >= 60, slow).maxStep;
            TestContext.Out.WriteLine($"max step {maxStep:F2}° per frame after a 60° gap");
            Assert.That(maxStep, Is.LessThan(20f)); // MotionCleanupTests와 같은 복귀 상한
        }

        // M2 검토 1번(#117): 끊긴 동안 클린업을 켜면 붙잡을 자세까지 잊어 돌아온 프레임에 60° 앞선 입력으로 바로
        // 갔다. 이제 끈 동안 보인 자세를 이어받아, 처음부터 켜 둔 것처럼 돌아올 때 섞는다(처음부터 켜 두면 약 10°).
        // 50: 끊김 한가운데, 59: 돌아오기 바로 앞, 60: 돌아오는 프레임 바로 앞(메운 프레임 없이 켠다).
        [TestCase(50)]
        [TestCase(59)]
        [TestCase(60)]
        public void CleanupOnDuringDropout_ReturnIsBlended(int onFrame)
        {
            const float slow = 3f; // 20프레임 끊김 뒤 입력이 60° 앞서 있다
            Func<int, bool> present = i => i < 40 || i >= 60;
            var on = Run((i, c) => { }, present, slow);
            var toggled = Run((i, c) =>
            {
                if (i == 0) c.Enabled = false;
                if (i == onFrame) c.Enabled = true;
            }, present, slow);
            TestContext.Out.WriteLine($"on at frame {onFrame}: max step {toggled.maxStep:F2}°, hips {toggled.maxHipsStep * 1000f:F1} mm " +
                $"(on all along {on.maxStep:F2}°, {on.maxHipsStep * 1000f:F1} mm)");
            Assert.That(toggled.maxStep, Is.LessThan(on.maxStep + 0.5f));
            Assert.That(toggled.maxHipsStep, Is.LessThan(on.maxHipsStep + 0.001f));
        }

        // 가림도 같다: 팔이 가려진 동안 켜면 끈 동안 무대에 남은 팔(가려지기 전 자세)을 붙잡고, 돌아올 때 섞는다.
        [TestCase(50)]
        [TestCase(59)]
        [TestCase(60)]
        public void CleanupOnDuringOcclusion_ReturnIsBlended(int onFrame)
        {
            const float slow = 3f; // 20프레임 가림 뒤 팔이 60° 앞서 있다
            Func<int, bool> occluded = i => i >= 40 && i < 60;
            var on = Run((i, c) => { }, speed: slow, occluded: occluded);
            var toggled = Run((i, c) =>
            {
                if (i == 0) c.Enabled = false;
                if (i == onFrame) c.Enabled = true;
            }, speed: slow, occluded: occluded);
            TestContext.Out.WriteLine($"on at frame {onFrame}: max step {toggled.maxStep:F2}° (on all along {on.maxStep:F2}°)");
            Assert.That(on.maxStep, Is.LessThan(20f)); // MotionCleanupTests와 같은 복귀 상한
            Assert.That(toggled.maxStep, Is.LessThan(on.maxStep + 0.5f));
        }

        // 끈 채로 끊김이나 가림을 지나면 돌아오는 프레임이 그대로 간다(끈 동작은 그대로다). 위 테스트가 잡는 차이가
        // 정말 있는지 보는 대조군이다.
        [Test]
        public void CleanupOffThroughFaults_ReturnPassesThrough()
        {
            const float slow = 3f;
            var dropout = Run((i, c) => { if (i == 0) c.Enabled = false; }, i => i < 40 || i >= 60, slow).maxStep;
            var occlusion = Run((i, c) => { if (i == 0) c.Enabled = false; }, speed: slow, occluded: i => i >= 40 && i < 60).maxStep;
            TestContext.Out.WriteLine($"off: dropout max step {dropout:F2}°, occlusion {occlusion:F2}°");
            Assert.That(dropout, Is.GreaterThan(55f));
            Assert.That(occlusion, Is.GreaterThan(55f));
        }

        // 섞어 나가는 동안 입력의 뼈가 가려지면(신뢰도 0) 클린업이 붙잡은 값을 낸다. 나쁜 값을 섞지 않는다.
        [Test]
        public void CleanupOff_OccludedBoneDuringTheFade_DoesNotBreak()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            for (var i = 0; i < 60; i++)
            {
                if (i == 30) cleanup.Enabled = false;
                var frame = Frame(i);
                if (i >= 31 && i < 34) frame.SetBone(Arm, new Quaternion(float.NaN, 0f, 0f, 1f), 0f);
                source.Next = frame;
                Assert.DoesNotThrow(() => cleanup.TryRead(source, i * Dt, output));
                if (i >= 31 && i < 34)
                {
                    var arm = output.GetRotation(Arm);
                    Assert.That(float.IsNaN(arm.x), Is.False, $"frame {i}");
                    Assert.That(output.BoneConfidence[(int)Arm], Is.GreaterThan(0f), $"frame {i}: the held arm is trusted");
                }
            }
        }

        [Test]
        public void Toggling_DoesNotAllocatePerFrame()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var frames = new MotionFrame[200];
            for (var i = 0; i < frames.Length; i++) frames[i] = Frame(i);
            for (var i = 0; i < 5; i++)
            {
                source.Next = frames[i];
                cleanup.TryRead(source, i * Dt, output);
            }
            Assert.That(() =>
            {
                for (var i = 5; i < frames.Length; i++)
                {
                    if (i % 17 == 0) cleanup.Enabled = !cleanup.Enabled;
                    if (i % 7 == 0) cleanup.Smoothing = !cleanup.Smoothing;
                    source.Next = i % 23 < 5 ? null : frames[i];
                    cleanup.TryRead(source, i * Dt, output);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
