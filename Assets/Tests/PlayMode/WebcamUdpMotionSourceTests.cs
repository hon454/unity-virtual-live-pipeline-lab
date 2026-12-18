using System;
using System.Buffers.Binary;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;

namespace VirtualLive.Tests
{
    // 웹캠 UDP 어댑터(#168). 테스트 송신 코드가 합성 고정값 패킷(#166)을 루프백 UDP로 빈 포트에 보내고, 어댑터가
    // 수신 스레드에서 받아 메인 스레드에서 표준 프레임으로 내주는지 본다.
    public sealed class WebcamUdpMotionSourceTests
    {
        const float ReceiveTimeout = 2f;

        // Sequence offset in a packet with source ID "webcam": magic, version, flags, ID length, ID.
        const int SequenceOffset = 6 + 1 + 6;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        WebcamUdpMotionSource _source;
        UdpClient _sender;
        byte[] _tpose;
        byte[] _noPerson;

        [SetUp]
        public void SetUp()
        {
            _tpose = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes"));
            _noPerson = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_no_person.bytes"));
            _source = new WebcamUdpMotionSource(port: 0);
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

        static byte[] WithSequence(byte[] packet, uint sequence)
        {
            var copy = (byte[])packet.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(SequenceOffset, 4), sequence);
            return copy;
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

        [Test]
        public void Defaults_PortSourceIdAndMirror()
        {
            Assert.That(WebcamUdpMotionSource.DefaultPort, Is.EqualTo(39700));
            Assert.That(_source.SourceId, Is.EqualTo("webcam"));
            Assert.That(_source.Mirror, Is.True);
        }

        [UnityTest]
        public IEnumerator SentFixturePacket_ArrivesAsStandardFrame()
        {
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            var before = MotionClock.Seconds;
            Send(_tpose);

            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True, "no frame within the timeout");
            var after = MotionClock.Seconds;

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(frame.SourceId, Is.EqualTo("webcam"));
            Assert.That(frame.Sequence, Is.EqualTo(1u));
            Assert.That(frame.ReceiveTime, Is.InRange(before, after), "t1 is stamped on the stage clock at receipt");
            Assert.That(frame.Face.HasData, Is.True);

            // Same result as converting the fixture directly (the EditMode tests check the math).
            var raw = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(_tpose, Encoding.UTF8.GetBytes("webcam"), raw), Is.True);
            var expected = new MotionFrame();
            new WebcamFrameConverter().Convert(raw, expected);
            // 웹캠은 엉덩이 위치를 내지 않는다(NaN, ADR-0005): NaN은 자기 자신과 같지 않아 표시와 NaN인지를 본다.
            Assert.That(frame.HipsPositionUntracked, Is.EqualTo(expected.HipsPositionUntracked));
            Assert.That(float.IsNaN(frame.HipsPosition.y), Is.EqualTo(float.IsNaN(expected.HipsPosition.y)));
            Assert.That(frame.UntrackedBones, Is.EqualTo(expected.UntrackedBones));
            Assert.That(frame.SourceTime, Is.EqualTo(expected.SourceTime));
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                Assert.That(frame.BoneRotations[b], Is.EqualTo(expected.BoneRotations[b]), ((HumanBodyBones)b).ToString());
                Assert.That(frame.BoneConfidence[b], Is.EqualTo(expected.BoneConfidence[b]), ((HumanBodyBones)b).ToString());
            }
            CollectionAssert.AreEqual(expected.Face.BlendShapes, frame.Face.BlendShapes);

            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(1u));
        }

        [UnityTest]
        public IEnumerator NoPersonPacket_StillCountsAsReceiving()
        {
            Send(_noPerson);
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving), "the tracker is running");
            Assert.That(frame.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(0f));
            Assert.That(frame.Face.HasData, Is.False);
        }

        [UnityTest]
        public IEnumerator NewestFrameWins_WhenSeveralArriveBetweenReads()
        {
            for (uint s = 1; s <= 5; s++) Send(WithSequence(_tpose, s));
            yield return WaitSeconds(0.2f);

            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(5u));
            Assert.That(_source.TryReadLatest(frame), Is.False);
        }

        [UnityTest]
        public IEnumerator InputStops_ReportsStalledAndKeepsLastFrameWithoutThrowing()
        {
            Send(WithSequence(_tpose, 10));
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            yield return WaitSeconds((float)WebcamUdpMotionSource.DefaultStallTimeout.TotalSeconds + 0.15f);

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(10u), "the caller keeps the last frame");

            Send(WithSequence(_tpose, 11));
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(11u));
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
        }

        [UnityTest]
        public IEnumerator BadOrForeignPackets_AreDroppedWithoutThrowing()
        {
            Send(new byte[] { 1, 2, 3 });
            Send(_tpose.AsSpan(0, _tpose.Length - 1).ToArray());
            var version = (byte[])_tpose.Clone();
            version[4] = 1; // 이미지 좌표 전의 버전(#233)
            Send(version);
            var foreign = (byte[])_tpose.Clone();
            foreign[7] = (byte)'W';
            Send(foreign);
            Send(new byte[1500]);
            yield return WaitSeconds(0.2f);
            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            // The real stream still works after the garbage.
            Send(_tpose);
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
        }

        [UnityTest]
        public IEnumerator MirrorOff_AppliesFromTheNextFrame()
        {
            var leftArmUp = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_left_arm_up.bytes"));
            _source.Mirror = false;
            Send(leftArmUp);
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(Quaternion.Angle(frame.GetRotation(HumanBodyBones.RightUpperArm), Quaternion.identity), Is.EqualTo(90f).Within(0.5f));
            Assert.That(Quaternion.Angle(frame.GetRotation(HumanBodyBones.LeftUpperArm), Quaternion.identity), Is.LessThan(0.5f));
        }

        [Test]
        public void PortInUse_ReportsStoppedWithoutThrowing()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot listen on UDP"));
            using (var second = new WebcamUdpMotionSource(port: _source.Port))
            {
                Assert.That(second.Status, Is.EqualTo(MotionSourceStatus.Stopped));
                Assert.That(second.TryReadLatest(new MotionFrame()), Is.False);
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
