using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;

namespace VirtualLive.Tests
{
    // BVH UDP 어댑터(#5). 테스트 송신 코드가 Python 송신기가 만든 고정 패킷(짧은 클립 120번 프레임)을
    // 루프백 UDP로 보내고, 어댑터가 수신 스레드에서 받아 메인 스레드에서 표준 프레임으로 내주는지 본다.
    public sealed class BvhUdpMotionSourceTests
    {
        const float ReceiveTimeout = 2f;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        BvhUdpMotionSource _source;
        UdpClient _sender;
        byte[] _skeletonPacket;
        byte[] _framePacket;

        [SetUp]
        public void SetUp()
        {
            _skeletonPacket = File.ReadAllBytes(Path.Combine(FixtureDir, "joint_stream_v1_skeleton.bytes"));
            _framePacket = File.ReadAllBytes(Path.Combine(FixtureDir, "joint_stream_v1_frame.bytes"));
            _source = new BvhUdpMotionSource(port: 0);
            Assert.That(_source.Port, Is.GreaterThan(0));
            _sender = new UdpClient(AddressFamily.InterNetwork);
        }

        [TearDown]
        public void TearDown()
        {
            _source?.Dispose();
            _sender?.Dispose();
        }

        void Send(byte[] packet) => _sender.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, _source.Port));

        byte[] FramePacket(uint sequence, Action<JointStreamFrame> edit = null)
        {
            var frame = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(_framePacket, frame), Is.True);
            frame.Sequence = sequence;
            edit?.Invoke(frame);
            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteFrame(frame, buffer);
            return buffer.AsSpan(0, length).ToArray();
        }

        static IEnumerator WaitForFrame(IMotionSource source, MotionFrame destination, Action<bool> done)
        {
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (source.TryReadLatest(destination))
                {
                    done(true);
                    yield break;
                }
                yield return null;
            }
            done(false);
        }

        static IEnumerator WaitSeconds(float seconds)
        {
            var end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        [UnityTest]
        public IEnumerator SentFixtureFrame_ArrivesAsStandardFrame()
        {
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            var before = BvhUdpMotionSource.ClockSeconds;
            Send(_skeletonPacket);
            Send(_framePacket);

            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True, "no frame within the timeout");
            var after = BvhUdpMotionSource.ClockSeconds;

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(frame.SourceId, Is.EqualTo("bvh-recorded"));
            Assert.That(frame.Sequence, Is.EqualTo(0x01020304u));
            Assert.That(frame.SourceTime, Is.EqualTo(1_765_000_000.123456).Within(1e-6));
            Assert.That(frame.ReceiveTime, Is.InRange(before, after), "t1 is stamped on the stage clock at receipt");

            // Same result as converting the fixture directly (the EditMode tests check the math).
            Assert.That(JointStreamCodec.TryReadSkeleton(_skeletonPacket, out var skeleton), Is.True);
            var raw = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(_framePacket, raw), Is.True);
            var converter = new BvhJointStreamConverter();
            Assert.That(converter.SetSkeleton(skeleton), Is.True);
            var expected = new MotionFrame();
            converter.Convert(raw, expected);
            Assert.That(frame.HipsPosition, Is.EqualTo(expected.HipsPosition));
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                Assert.That(frame.BoneRotations[b], Is.EqualTo(expected.BoneRotations[b]), ((HumanBodyBones)b).ToString());
                Assert.That(frame.BoneConfidence[b], Is.EqualTo(expected.BoneConfidence[b]), ((HumanBodyBones)b).ToString());
            }
            Assert.That(frame.GetConfidence(HumanBodyBones.LeftUpperArm), Is.GreaterThan(0f));
            Assert.That(frame.HipsPosition.y, Is.EqualTo(0.927f).Within(0.001f));

            // Nothing new since the last read: false, destination untouched.
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(0x01020304u));
        }

        [UnityTest]
        public IEnumerator NewestFrameWins_WhenSeveralArriveBetweenReads()
        {
            Send(_skeletonPacket);
            for (uint s = 1; s <= 5; s++) Send(FramePacket(s));
            yield return WaitSeconds(0.2f);

            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(5u));
            Assert.That(_source.TryReadLatest(frame), Is.False);
        }

        [UnityTest]
        public IEnumerator FrameBeforeSkeleton_IsNotReportedUntilSkeletonArrives()
        {
            Send(FramePacket(1));
            yield return WaitSeconds(0.2f);
            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            Send(_skeletonPacket);
            Send(FramePacket(2));
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(2u));
        }

        [UnityTest]
        public IEnumerator InputStops_ReportsStalledAndKeepsLastFrameWithoutThrowing()
        {
            Send(_skeletonPacket);
            Send(FramePacket(10));
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            yield return WaitSeconds((float)BvhUdpMotionSource.DefaultStallTimeout.TotalSeconds + 0.15f);

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(10u), "the caller keeps the last frame");

            // Input comes back.
            Send(FramePacket(11));
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(11u));
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
        }

        [UnityTest]
        public IEnumerator BadQuaternionOnWire_ZeroConfidenceForThatBoneOnly()
        {
            Send(_skeletonPacket);
            Send(FramePacket(1));
            var first = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, first, r => received = r);
            Assert.That(received, Is.True);

            // Joint 8 is LowerArm_L in the fixture skeleton.
            Send(FramePacket(2, f => f.Rotations[8] = new Quaternion(float.NaN, 0f, 0f, 1f)));
            var second = new MotionFrame();
            yield return WaitForFrame(_source, second, r => received = r);
            Assert.That(received, Is.True);

            Assert.That(second.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(second.GetRotation(HumanBodyBones.LeftLowerArm), Is.EqualTo(first.GetRotation(HumanBodyBones.LeftLowerArm)));
            Assert.That(second.GetConfidence(HumanBodyBones.RightLowerArm), Is.GreaterThan(0f));
        }

        [UnityTest]
        public IEnumerator MalformedOrForeignPackets_AreDroppedWithoutThrowing()
        {
            Send(new byte[] { 1, 2, 3 });
            Send(_framePacket.AsSpan(0, _framePacket.Length - 1).ToArray());
            var badVersion = (byte[])_skeletonPacket.Clone();
            badVersion[4] = 99;
            Send(badVersion);
            yield return WaitSeconds(0.2f);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            // An adapter expecting another source ID ignores this sender's packets.
            using (var other = new BvhUdpMotionSource(port: 0, sourceId: "other-source"))
            {
                var frame = new MotionFrame();
                var received = false;
                _sender.Send(_skeletonPacket, _skeletonPacket.Length, new IPEndPoint(IPAddress.Loopback, other.Port));
                _sender.Send(_framePacket, _framePacket.Length, new IPEndPoint(IPAddress.Loopback, other.Port));
                yield return WaitSeconds(0.2f);
                Assert.That(other.TryReadLatest(frame), Is.False);
                Assert.That(other.Status, Is.EqualTo(MotionSourceStatus.Waiting));

                // The real source still works after the garbage.
                Send(_skeletonPacket);
                Send(_framePacket);
                yield return WaitForFrame(_source, frame, r => received = r);
                Assert.That(received, Is.True);
            }
        }

        [Test]
        public void PortInUse_ReportsStoppedWithoutThrowing()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot listen on UDP"));
            using (var second = new BvhUdpMotionSource(port: _source.Port))
            {
                Assert.That(second.Status, Is.EqualTo(MotionSourceStatus.Stopped));
                Assert.That(second.TryReadLatest(new MotionFrame()), Is.False);
            }
        }

        [TestCase(-1)]
        [TestCase(65536)]
        public void PortOutOfRange_ReportsStoppedWithoutThrowing(int port)
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot listen on UDP"));
            BvhUdpMotionSource source = null;
            Assert.DoesNotThrow(() => source = new BvhUdpMotionSource(port));
            using (source)
            {
                Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stopped));
                Assert.That(source.Port, Is.EqualTo(0));
                Assert.That(source.TryReadLatest(new MotionFrame()), Is.False);
            }
        }

        [Test]
        public void Dispose_ReportsStopped()
        {
            _source.Dispose();
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(_source.TryReadLatest(new MotionFrame()), Is.False);
            Assert.DoesNotThrow(() => _source.Dispose());
        }
    }
}
