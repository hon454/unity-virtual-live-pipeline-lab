using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;
using VirtualLive.Input.Webcam;
using VirtualLive.Output;
using VirtualLive.Retarget;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 이슈 #242: 어댑터·클린업·리타기팅·출력이 같이 쓰는 수학 도우미와 상수가 한 곳(MotionMath, MotionFrame,
    // VmcNames)에 있고, 전에 따로 있던 값과 같은지 본다.
    public class MotionMathTests
    {
        [Test]
        public void TryNormalize_ReturnsUnitQuaternion()
        {
            Assert.That(MotionMath.TryNormalize(new Quaternion(0f, 0f, 0f, 2f), out var q), Is.True);
            Assert.That(q, Is.EqualTo(Quaternion.identity));
            Assert.That(MotionMath.TryNormalize(new Quaternion(1f, 2f, 3f, 4f), out q), Is.True);
            Assert.That(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w, Is.EqualTo(1f).Within(1e-6f));
        }

        [Test]
        public void TryNormalize_RejectsNonFiniteAndAlmostZero()
        {
            Assert.That(MotionMath.TryNormalize(new Quaternion(float.NaN, 0f, 0f, 1f), out var q), Is.False);
            Assert.That(q, Is.EqualTo(Quaternion.identity));
            Assert.That(MotionMath.TryNormalize(new Quaternion(0f, 0f, 0f, float.PositiveInfinity), out _), Is.False);
            Assert.That(MotionMath.TryNormalize(new Quaternion(0f, 0f, 0f, 0f), out _), Is.False);
            // 경계: 길이 제곱 1e-8 미만은 거의 0, 그 위는 정규화한다.
            Assert.That(MotionMath.TryNormalize(new Quaternion(0f, 0f, 0f, 9e-5f), out _), Is.False);
            Assert.That(MotionMath.TryNormalize(new Quaternion(0f, 0f, 0f, 2e-4f), out q), Is.True);
            Assert.That(q, Is.EqualTo(Quaternion.identity));
        }

        [Test]
        public void TryNormalizeRef_KeepsValueWhenItCannot()
        {
            var bad = new Quaternion(0f, 0f, 0f, 0f);
            Assert.That(MotionMath.TryNormalize(ref bad), Is.False);
            Assert.That(bad, Is.EqualTo(new Quaternion(0f, 0f, 0f, 0f)));
            var good = new Quaternion(0f, 3f, 0f, 0f);
            Assert.That(MotionMath.TryNormalize(ref good), Is.True);
            Assert.That(good, Is.EqualTo(new Quaternion(0f, 1f, 0f, 0f)));
        }

        [Test]
        public void Normalize_FallsBackToIdentity_AndConjugateInverts()
        {
            Assert.That(MotionMath.Normalize(new Quaternion(float.NaN, 0f, 0f, 0f)), Is.EqualTo(Quaternion.identity));
            Assert.That(MotionMath.CanNormalize(new Quaternion(0f, 0f, 0f, 0f)), Is.False);
            var r = Quaternion.Euler(10f, 20f, 30f);
            var back = MotionMath.Conjugate(r) * r;
            Assert.That(Quaternion.Angle(back, Quaternion.identity), Is.LessThan(0.01f));
        }

        [Test]
        public void IsFinite_CoversEveryType()
        {
            Assert.That(MotionMath.IsFinite(1f), Is.True);
            Assert.That(MotionMath.IsFinite(float.NaN), Is.False);
            Assert.That(MotionMath.IsFinite(double.NegativeInfinity), Is.False);
            Assert.That(MotionMath.IsFinite(new Vector3(0f, float.PositiveInfinity, 0f)), Is.False);
            Assert.That(MotionMath.IsFinite(new Quaternion(0f, 0f, float.NaN, 1f)), Is.False);
            Assert.That(MotionMath.IsFinite(Quaternion.identity), Is.True);
        }

        [Test]
        public void Helpers_DoNotAllocate()
        {
            var q = new Quaternion(1f, 2f, 3f, 4f);
            VmcNames.BoneName(0); // 표는 처음 쓸 때 한 번 만든다
            Assert.That(() =>
            {
                MotionMath.TryNormalize(q, out var r);
                MotionMath.TryNormalize(ref r);
                MotionMath.Normalize(MotionMath.Conjugate(r));
                MotionMath.IsFinite(Vector3.one);
                VmcNames.BoneNameAscii(0);
                VmcNames.BoneName(0);
            }, AllocIs.Not.AllocatingGCMemory());
        }

        [Test]
        public void StandingHipsHeight_IsTheOneValueEveryStageUses()
        {
            Assert.That(MotionFrame.StandingHipsHeight, Is.EqualTo(0.92f));
            Assert.That(NormalizedHumanoidRig.HipsHeight, Is.EqualTo(MotionFrame.StandingHipsHeight));
            Assert.That(MotionCleanup.StandbyHipsHeight, Is.EqualTo(MotionFrame.StandingHipsHeight));
            Assert.That(WebcamFrameConverter.FixedHipsPosition,
                Is.EqualTo(new Vector3(0f, MotionFrame.StandingHipsHeight, 0f)));
        }

        [Test]
        public void VmcNames_AreTheHumanoidBoneNames_AndInputAndOutputShareThem()
        {
            Assert.That(VmcNames.BoneCount, Is.EqualTo(MotionFrame.BoneCount));
            for (var b = 0; b < VmcNames.BoneCount; b++)
            {
                Assert.That(VmcNames.BoneName(b), Is.EqualTo(((HumanBodyBones)b).ToString()));
                Assert.That(VmcPoseState.TryGetBone(VmcNames.BoneNameAscii(b), out var bone), Is.True);
                Assert.That(bone, Is.EqualTo((HumanBodyBones)b));
            }
            Assert.That(System.Text.Encoding.ASCII.GetString(VmcPoseState.BoneAddress), Is.EqualTo(VmcMotionOutput.BoneAddress));
            Assert.That(System.Text.Encoding.ASCII.GetString(VmcPoseState.RootAddress), Is.EqualTo(VmcMotionOutput.RootAddress));
            Assert.That(System.Text.Encoding.ASCII.GetString(VmcPoseState.TimeAddress), Is.EqualTo(VmcMotionOutput.TimeAddress));
            Assert.That(VmcMotionOutput.BoneAddress, Is.EqualTo("/VMC/Ext/Bone/Pos"));
            Assert.That(VmcMotionOutput.RootAddress, Is.EqualTo("/VMC/Ext/Root/Pos"));
            Assert.That(VmcMotionOutput.TimeAddress, Is.EqualTo("/VMC/Ext/T"));
            Assert.That(VmcMotionOutput.OkAddress, Is.EqualTo("/VMC/Ext/OK"));
        }
    }
}
