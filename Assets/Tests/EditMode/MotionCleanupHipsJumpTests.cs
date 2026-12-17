using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 엉덩이 점프(#205, ARCHITECTURE.md "클린업"의 "엉덩이 점프"): 송신기가 다음 클립으로 넘어가 엉덩이가 한 프레임에
    // 멀리 뛰면, 끊김에서 돌아오는 섞기가 그 점프를 0.3초짜리 미끄러짐으로 바꾸지 않는다. 엉덩이는 그 프레임에 바로
    // 새 자리에 서고(무대가 같은 규칙으로 컷한다), 회전은 전처럼 섞는다. 걷는 정도의 움직임과 끊김 동안의 이동은
    // 점프가 아니다.
    public class MotionCleanupHipsJumpTests
    {
        const double Dt = 1.0 / 30.0;
        static readonly Vector3 Here = new Vector3(0.5f, 0.9f, -0.2f);
        static readonly Vector3 There = new Vector3(-1.9f, 0.9f, 1.75f); // 2.7 m 옆(긴 클립 끝 → 짧은 클립 처음)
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

        static MotionFrame Frame(int sequence, Vector3 hips, float armDegrees = 0f)
        {
            var f = new MotionFrame { SourceId = "scripted", Sequence = (uint)sequence, SourceTime = sequence * Dt };
            for (var b = 0; b < MotionFrame.BoneCount; b++) f.SetBone((HumanBodyBones)b, Quaternion.identity, 1f);
            f.SetBone(Arm, Quaternion.Euler(armDegrees, 0f, 0f), 1f);
            f.HipsPosition = hips;
            return f;
        }

        [Test]
        public void IsHipsJump_CountsSidewaysDistanceAgainstTimeAllowance()
        {
            var a = new Vector3(0f, 0.9f, 0f);
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0.08f, 0f, 0f), Dt), Is.False, "a dance frame's step");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0f, 0f, 0.6f), Dt), Is.True, "0.6 m in a frame");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0f, -2f, 0f), Dt), Is.False, "height does not count");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0.82f, 0f, 0f), 0.5), Is.False,
                "0.82 m after a 0.5 s dropout is the dance's own move (allowance 1.5 m)");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(2.7f, 0f, 0f), 0.5), Is.True, "a 2.7 m boundary inside 0.5 s");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0.6f, 0f, 0f), double.NaN), Is.True, "no usable time counts as 0");
            Assert.That(MotionCleanup.IsHipsJump(a, a + new Vector3(0.6f, 0f, 0f), -1.0), Is.True);
            Assert.That(MotionCleanup.IsHipsJump(a, new Vector3(float.NaN, 0f, 0f), Dt), Is.False);
            Assert.That(MotionCleanup.IsHipsJump(new Vector3(float.PositiveInfinity, 0f, 0f), a, Dt), Is.False);
        }

        [Test]
        public void JumpBetweenConsecutiveFrames_PassesThroughInOneFrame()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            for (var i = 0; i < 10; i++)
            {
                source.Next = Frame(i, Here);
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
            }
            source.Next = Frame(10, There);
            Assert.That(cleanup.TryRead(source, 10 * Dt, output), Is.True);
            Assert.That(output.HipsPosition, Is.EqualTo(There));
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(1));
        }

        // 끊김 바로 뒤에 경계가 온 경우: 돌아오는 첫 프레임의 엉덩이는 이미 새 자리다. 섞으면 0.3초 동안 2.7 m를
        // 미끄러진다(#205 전). 이제 엉덩이는 그 프레임에 새 자리에 서고, 팔은 전처럼 섞어 돌아온다.
        [Test]
        public void BoundaryAtTheEndOfADropout_HipsSnapAndRotationsStillBlend()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var i = 0;
            for (; i < 10; i++)
            {
                source.Next = Frame(i, Here);
                cleanup.TryRead(source, i * Dt, output);
            }
            for (; i < 16; i++) cleanup.TryRead(source, i * Dt, output); // 0.2초 끊김: 메운 프레임
            Assert.That(output.IsFilled, Is.True);

            source.Next = Frame(i, There, armDegrees: 90f);
            Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
            Assert.That(output.IsFilled, Is.False);
            Assert.That(output.HipsPosition, Is.EqualTo(There), "the hips are at the new place in the first frame back");
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), Quaternion.identity), Is.LessThan(1f),
                "the arm starts the return blend from the held pose");
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(1));

            for (var n = 1; n <= 10; n++)
            {
                source.Next = Frame(i + n, There, armDegrees: 90f);
                cleanup.TryRead(source, (i + n) * Dt, output);
                Assert.That(output.HipsPosition, Is.EqualTo(There), $"no slide after the jump (frame +{n})");
            }
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), Quaternion.Euler(90f, 0f, 0f)), Is.LessThan(0.01f));
        }

        // 섞는 도중에 경계가 온 경우: 섞기를 끝내고 엉덩이를 새 자리로 보낸다. 섞기의 나머지가 점프를 끌지 않는다.
        [Test]
        public void BoundaryDuringAReturnBlend_EndsTheHipsBlend()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var i = 0;
            for (; i < 10; i++)
            {
                source.Next = Frame(i, Here);
                cleanup.TryRead(source, i * Dt, output);
            }
            for (; i < 16; i++) cleanup.TryRead(source, i * Dt, output);
            var near = Here + new Vector3(0.3f, 0f, 0f); // 끊김 동안 춤이 0.3 m 옮겨 갔다: 점프가 아니라 섞는다
            source.Next = Frame(i, near);
            cleanup.TryRead(source, i * Dt, output);
            i++;
            source.Next = Frame(i, near);
            cleanup.TryRead(source, i * Dt, output);
            Assert.That(Vector3.Distance(output.HipsPosition, near), Is.GreaterThan(0.01f), "the hips are still blending");
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(0));

            i++;
            source.Next = Frame(i, There);
            cleanup.TryRead(source, i * Dt, output);
            Assert.That(output.HipsPosition, Is.EqualTo(There));
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(1));
        }

        // 끊김 동안 춤이 움직인 거리(0.5초에 0.8 m)는 점프가 아니다: 전처럼 BlendSeconds 동안 섞는다.
        [Test]
        public void DancersMoveDuringADropout_StillBlends()
        {
            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var i = 0;
            for (; i < 10; i++)
            {
                source.Next = Frame(i, Here);
                cleanup.TryRead(source, i * Dt, output);
            }
            for (; i < 25; i++) cleanup.TryRead(source, i * Dt, output); // 0.5초 끊김
            var moved = Here + new Vector3(0.8f, 0f, 0f);
            source.Next = Frame(i, moved);
            cleanup.TryRead(source, i * Dt, output);
            Assert.That(Vector3.Distance(output.HipsPosition, Here), Is.LessThan(1e-4f), "the first frame back starts at the held hips");
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(0));
        }

        [Test]
        public void Reading_WithJumps_DoesNotAllocate()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var near = Frame(0, Here);
            var far = Frame(1, There);
            source.Next = near;
            cleanup.TryRead(source, 0.0, output);
            var t = 0.0;
            Assert.That(() =>
            {
                for (var k = 0; k < 20; k++)
                {
                    t += Dt;
                    source.Next = k % 2 == 0 ? far : near;
                    cleanup.TryRead(source, t, output);
                }
            }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(cleanup.HipsJumpCount, Is.EqualTo(20));
        }
    }
}
