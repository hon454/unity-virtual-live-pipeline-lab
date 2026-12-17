using System;
using System.Buffers.Binary;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Mvn;

namespace VirtualLive.Tests
{
    // MVN UDP 어댑터(#153). 테스트 송신 코드가 Python 송신기가 만든 고정 데이터그램(짧은 클립 120번 프레임)을
    // 루프백 UDP로 빈 포트에 보내고, 어댑터가 수신 스레드에서 받아 메인 스레드에서 표준 프레임으로 내주는지 본다.
    public sealed class MvnUdpMotionSourceTests
    {
        const float ReceiveTimeout = 2f;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        MvnUdpMotionSource _source;
        UdpClient _sender;
        byte[] _datagram;

        [SetUp]
        public void SetUp()
        {
            _datagram = File.ReadAllBytes(Path.Combine(FixtureDir, "mvn_cross_datagram.bytes"));
            _source = new MvnUdpMotionSource(port: 0);
            Assert.That(_source.Port, Is.GreaterThan(0));
            _sender = new UdpClient(AddressFamily.InterNetwork);
        }

        [TearDown]
        public void TearDown()
        {
            _source?.Dispose();
            _sender?.Dispose();
        }

        void Send(byte[] datagram) => _sender.Send(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, _source.Port));

        byte[] Datagram(uint sample)
        {
            var copy = (byte[])_datagram.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(6, 4), sample);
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
        public void Defaults_PortAndSourceId()
        {
            Assert.That(MvnUdpMotionSource.DefaultPort, Is.EqualTo(9763));
            Assert.That(_source.SourceId, Is.EqualTo("mvn-recorded"));
            Assert.That(_source.CharacterId, Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator SentFixtureDatagram_ArrivesAsStandardFrame()
        {
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            var before = MotionClock.Seconds;
            Send(_datagram);

            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True, "no frame within the timeout");
            var after = MotionClock.Seconds;

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(frame.SourceId, Is.EqualTo("mvn-recorded"));
            Assert.That(frame.Sequence, Is.EqualTo(0x01020304u));
            Assert.That(frame.SourceTime, Is.EqualTo(4.0).Within(1e-9));
            Assert.That(frame.ReceiveTime, Is.InRange(before, after), "t1 is stamped on the stage clock at receipt");

            // Same result as converting the fixture directly (the EditMode tests check the math).
            var raw = new MvnFrame();
            Assert.That(MvnDatagram.TryRead(_datagram, 0, raw), Is.True);
            var expected = new MotionFrame();
            new MvnFrameConverter().Convert(raw, expected);
            Assert.That(frame.HipsPosition, Is.EqualTo(expected.HipsPosition));
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                Assert.That(frame.BoneRotations[b], Is.EqualTo(expected.BoneRotations[b]), ((HumanBodyBones)b).ToString());
                Assert.That(frame.BoneConfidence[b], Is.EqualTo(expected.BoneConfidence[b]), ((HumanBodyBones)b).ToString());
            }

            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(0x01020304u));
        }

        [UnityTest]
        public IEnumerator NewestFrameWins_WhenSeveralArriveBetweenReads()
        {
            for (uint s = 1; s <= 5; s++) Send(Datagram(s));
            yield return WaitSeconds(0.2f);

            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(5u));
            Assert.That(_source.TryReadLatest(frame), Is.False);
        }

        [UnityTest]
        public IEnumerator InputStops_ReportsStalledAndKeepsLastFrameWithoutThrowing()
        {
            Send(Datagram(10));
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            yield return WaitSeconds((float)MvnUdpMotionSource.DefaultStallTimeout.TotalSeconds + 0.15f);

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(10u), "the caller keeps the last frame");

            Send(Datagram(11));
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(11u));
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
        }

        [UnityTest]
        public IEnumerator BadOrForeignDatagrams_AreDroppedWithoutThrowing()
        {
            Send(new byte[] { 1, 2, 3 });
            Send(_datagram.AsSpan(0, _datagram.Length - 1).ToArray());
            var split = (byte[])_datagram.Clone();
            split[10] = 0x00;
            Send(split);
            var otherCharacter = (byte[])_datagram.Clone();
            otherCharacter[16] = 1;
            Send(otherCharacter);
            yield return WaitSeconds(0.2f);
            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            // The real stream still works after the garbage.
            Send(_datagram);
            var received = false;
            yield return WaitForFrame(_source, frame, r => received = r);
            Assert.That(received, Is.True);
        }

        [Test]
        public void PortInUse_ReportsStoppedWithoutThrowing()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot listen on UDP"));
            using (var second = new MvnUdpMotionSource(port: _source.Port))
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
