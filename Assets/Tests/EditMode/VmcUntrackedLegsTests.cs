using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #238, ADR-0005: 다리를 추적하지 않는 VMC 도구(이슈 #161)는 다리 회전을 정확히 identity로, Hips 위치를
    /// (0.011, 0.508, 2.1) m처럼 보낸다. VMC 어댑터는 허벅지·정강이 넷이 모두 정확히 identity인 프레임에서 다리 뼈와
    /// 엉덩이 위치를 "추적하지 않음"으로 표시하고, 클린업이 다리를 선 자세, 엉덩이를 원점의 선 높이에 둔다.
    /// </summary>
    public class VmcUntrackedLegsTests
    {
        const double Dt = 1.0 / 30.0;
        static readonly Vector3 ToolHips = new Vector3(0.011f, 0.508f, 2.1f);
        static readonly Quaternion Arm = Quaternion.Euler(0f, 0f, 40f);

        static readonly HumanBodyBones[] UpperBody =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        };

        VmcPoseState _state;
        VmcFrame _frame;
        long _ticks;

        [SetUp]
        public void SetUp()
        {
            _state = new VmcPoseState(VmcPoseState.DefaultFreshWindow);
            _frame = new VmcFrame();
            _ticks = 1_000_000_000L;
        }

        /// <summary>도구가 보내는 한 프레임: 상체는 추적값, 다리 넷과 발은 <paramref name="leg"/>, Hips는 도구의 위치.</summary>
        static byte[] ToolDatagram(Quaternion leg, Vector3 hips, bool sendLegs = true)
        {
            var w = new OscWriter(4096);
            w.BeginBundle();
            Pose(w, VmcNames.RootAddress, "root", Vector3.zero, Quaternion.identity);
            Pose(w, VmcNames.BoneAddress, "Hips", hips, Quaternion.identity);
            foreach (var bone in UpperBody) Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero, Arm);
            if (sendLegs)
                foreach (var bone in VmcFrameConverter.LegBones) Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero, leg);
            w.EndBundle();
            return w.ToArray();
        }

        static void Pose(OscWriter w, string address, string name, Vector3 p, Quaternion q)
        {
            w.BeginMessage(address, "sfffffff");
            w.String(name);
            foreach (var v in new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w }) w.Float(v);
            w.EndMessage();
        }

        MotionFrame Receive(byte[] datagram)
        {
            _ticks += Stopwatch.Frequency / 30;
            Assert.That(_state.Apply(datagram, _ticks, _frame), Is.True);
            var result = new MotionFrame();
            VmcFrameConverter.Convert(_frame, result);
            return result;
        }

        [Test]
        public void IdentityLegs_AreMarkedUntracked_WithTheHipsPosition()
        {
            var result = Receive(ToolDatagram(Quaternion.identity, ToolHips));
            foreach (var bone in VmcFrameConverter.LegBones)
            {
                Assert.That(result.IsTracked(bone), Is.False, $"{bone}");
                Assert.That(result.GetConfidence(bone), Is.EqualTo(0f), $"{bone}");
            }
            Assert.That(result.HipsPositionUntracked, Is.True);
            Assert.That(result.HipsPosition, Is.EqualTo(ToolHips), "the sender's value stays, unused");
            Assert.That(result.IsTracked(HumanBodyBones.LeftUpperArm), Is.True);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(1f));
            Assert.That(result.IsTracked(HumanBodyBones.Hips), Is.True, "the hips rotation is the tool's");
        }

        [Test]
        public void IdentityWithTheOtherSign_IsTheSameRotation()
        {
            var result = Receive(ToolDatagram(new Quaternion(0f, 0f, 0f, -1f), ToolHips));
            Assert.That(result.HipsPositionUntracked, Is.True);
        }

        [TestCase(0.01f)]
        [TestCase(-0.001f)]
        public void LegsNotExactlyIdentity_AreTracked(float degrees)
        {
            var result = Receive(ToolDatagram(Quaternion.Euler(degrees, 0f, 0f), ToolHips));
            Assert.That(result.UntrackedBones, Is.Zero);
            Assert.That(result.HipsPositionUntracked, Is.False);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerLeg), Is.EqualTo(1f));
        }

        [Test]
        public void LegsNeverSent_AreNotMarked_OnlyWithoutAValue()
        {
            var result = Receive(ToolDatagram(Quaternion.identity, ToolHips, sendLegs: false));
            Assert.That(result.UntrackedBones, Is.Zero);
            Assert.That(result.HipsPositionUntracked, Is.False);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperLeg), Is.EqualTo(0f));
        }

        [Test]
        public void LegsTrackedAgain_AreUnmarkedOnTheFirstSuchFrame()
        {
            Receive(ToolDatagram(Quaternion.identity, ToolHips));
            var result = Receive(ToolDatagram(Quaternion.Euler(-20f, 0f, 0f), new Vector3(0f, 0.85f, 0f)));
            Assert.That(result.UntrackedBones, Is.Zero);
            Assert.That(result.HipsPositionUntracked, Is.False);
            Assert.That(result.HipsPosition, Is.EqualTo(new Vector3(0f, 0.85f, 0f)));
        }

        /// <summary>#238 완료 기준(클린업까지): 다리는 선 자세, 엉덩이는 원점의 선 높이. 0.508 m와 2.1 m는 쓰지 않는다.</summary>
        [Test]
        public void ToolInput_ThroughCleanup_StandsAtTheOriginWithStraightLegs()
        {
            var source = new Source(this);
            var cleanup = new MotionCleanup();
            var output = new MotionFrame();
            for (var i = 0; i < 45; i++) Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True, $"frame {i}");
            foreach (var bone in VmcFrameConverter.LegBones)
            {
                Assert.That(output.GetConfidence(bone), Is.EqualTo(1f), $"{bone}");
                Assert.That(Quaternion.Angle(output.GetRotation(bone), Quaternion.identity), Is.LessThan(0.01f), $"{bone}");
            }
            Assert.That(output.HipsPosition, Is.EqualTo(new Vector3(0f, MotionFrame.StandingHipsHeight, 0f)));
            Assert.That(Quaternion.Angle(output.GetRotation(HumanBodyBones.LeftUpperArm), Arm), Is.LessThan(0.5f),
                "the tracked upper body passes");
        }

        /// <summary>
        /// #279: 도구가 다리 추적을 켜는 순간(identity 다리 → 깊이 굽힌 다리)도 추적하지 않던 뼈의 복귀와 같은 길을 타,
        /// 선 다리에서 155° 굽힌 다리로 한 프레임 20° 안에 섞여 들어간다. 0.3초였다면 1.5 × 155 / 9 ≈ 25.8°다.
        /// </summary>
        [Test]
        public void ToolTurningLegTrackingOn_BlendsTheLegsInUnderTwentyDegreesAFrame()
        {
            var source = new Source(this);
            var cleanup = new MotionCleanup();
            var output = new MotionFrame();
            var i = 0;
            for (; i < 45; i++) Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True, $"frame {i}");
            var bent = Quaternion.Euler(155f, 0f, 0f);
            source.Datagram = ToolDatagram(bent, new Vector3(0f, 0.6f, 0f));
            var shown = new Quaternion[MotionFrame.BoneCount];
            foreach (var bone in VmcFrameConverter.LegBones) shown[(int)bone] = output.GetRotation(bone);
            var maxStep = 0f;
            for (var end = i + 30; i < end; i++)
            {
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True, $"frame {i}");
                foreach (var bone in VmcFrameConverter.LegBones)
                {
                    Assert.That(output.IsTracked(bone), Is.True, $"{bone} at {i}");
                    maxStep = Mathf.Max(maxStep, Quaternion.Angle(shown[(int)bone], output.GetRotation(bone)));
                    shown[(int)bone] = output.GetRotation(bone);
                }
            }
            TestContext.WriteLine($"steepest leg frame {maxStep:F2}°");
            Assert.That(maxStep, Is.LessThanOrEqualTo(20f));
            foreach (var bone in VmcFrameConverter.LegBones)
                Assert.That(Quaternion.Angle(output.GetRotation(bone), bent), Is.LessThan(0.5f), $"{bone} follows the tool");
        }

        [Test]
        public void Convert_WithUntrackedLegs_DoesNotAllocate()
        {
            Receive(ToolDatagram(Quaternion.identity, ToolHips));
            var destination = new MotionFrame();
            VmcFrameConverter.Convert(_frame, destination);
            Assert.That(() => VmcFrameConverter.Convert(_frame, destination), AllocIs.Not.AllocatingGCMemory());
            Assert.That(destination.HipsPositionUntracked, Is.True);
        }

        sealed class Source : IMotionSource
        {
            readonly VmcUntrackedLegsTests _owner;
            public byte[] Datagram = ToolDatagram(Quaternion.identity, ToolHips);
            public Source(VmcUntrackedLegsTests owner) => _owner = owner;
            public string SourceId => "vmc";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                _owner._ticks += Stopwatch.Frequency / 30;
                if (!_owner._state.Apply(Datagram, _owner._ticks, _owner._frame)) return false;
                VmcFrameConverter.Convert(_owner._frame, destination);
                destination.SourceId = SourceId;
                destination.SourceTime = _owner._frame.Sequence * Dt;
                return true;
            }

            public void Dispose() { }
        }
    }
}
