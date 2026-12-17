using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Udp;

namespace VirtualLive.Tests
{
    // 형식을 모르는 UDP 수신 공통 코드(#59). 첫 바이트로 결과를 고르는 시험용 처리기를 붙여,
    // 수신 스레드, 최신 프레임 교환, 끊김 판정이 어떤 패킷 형식에서도 같게 도는지 본다.
    public sealed class UdpFrameReceiverTests
    {
        const byte Usable = 1, NotUsable = 2, Throw = 3;
        static readonly TimeSpan Stall = TimeSpan.FromSeconds(0.25);

        sealed class TestFrame
        {
            public int Value;
        }

        // First byte picks the result, second byte is the frame value.
        static UdpPacketResult Handle(ReadOnlySpan<byte> packet, TestFrame back)
        {
            if (packet.Length != 2) return UdpPacketResult.Ignored;
            back.Value = packet[1];
            switch (packet[0])
            {
                case Usable: return UdpPacketResult.UsableFrame;
                case NotUsable: return UdpPacketResult.Frame;
                case Throw: throw new InvalidOperationException("handler bug");
                default: return UdpPacketResult.Ignored;
            }
        }

        UdpFrameReceiver<TestFrame> _receiver;
        UdpClient _sender;

        [SetUp]
        public void SetUp()
        {
            _receiver = new UdpFrameReceiver<TestFrame>("udp-test", 0, Stall, 16, Handle);
            Assert.That(_receiver.Port, Is.GreaterThan(0));
            _sender = new UdpClient(AddressFamily.InterNetwork);
        }

        [TearDown]
        public void TearDown()
        {
            _receiver?.Dispose();
            _sender?.Dispose();
        }

        void Send(byte kind, byte value) =>
            _sender.Send(new[] { kind, value }, 2, new IPEndPoint(IPAddress.Loopback, _receiver.Port));

        static IEnumerator WaitSeconds(float seconds)
        {
            var end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        [UnityTest]
        public IEnumerator NewestFrameWins_AndT1IsOnTheStageClock()
        {
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            var before = MotionClock.Seconds;
            for (byte v = 1; v <= 5; v++) Send(Usable, v);
            yield return WaitSeconds(0.2f);
            var after = MotionClock.Seconds;

            Assert.That(_receiver.TryTakeLatest(out var frame, out var t1), Is.True);
            Assert.That(frame.Value, Is.EqualTo(5));
            Assert.That(t1, Is.InRange(before, after));
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(_receiver.TryTakeLatest(out _, out _), Is.False, "nothing new since the last take");
        }

        [UnityTest]
        public IEnumerator FrameNotUsable_IsHandedOverButKeepsWaiting()
        {
            Send(NotUsable, 7);
            yield return WaitSeconds(0.2f);
            Assert.That(_receiver.TryTakeLatest(out var frame, out _), Is.True);
            Assert.That(frame.Value, Is.EqualTo(7));
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Waiting));
        }

        [UnityTest]
        public IEnumerator IgnoredAndThrowingPackets_DoNotStopTheThread()
        {
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("handler bug"));
            Send(0, 1);
            Send(Throw, 2);
            _sender.Send(new byte[] { Usable }, 1, new IPEndPoint(IPAddress.Loopback, _receiver.Port));
            yield return WaitSeconds(0.2f);
            Assert.That(_receiver.TryTakeLatest(out _, out _), Is.False);
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            Send(Usable, 9);
            yield return WaitSeconds(0.2f);
            Assert.That(_receiver.TryTakeLatest(out var frame, out _), Is.True);
            Assert.That(frame.Value, Is.EqualTo(9));
        }

        [UnityTest]
        public IEnumerator NoUsableFrameForStallTimeout_ReportsStalledThenRecovers()
        {
            Send(Usable, 1);
            yield return WaitSeconds(0.1f);
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            // Frames that are not usable do not keep the source alive.
            Send(NotUsable, 2);
            yield return WaitSeconds((float)Stall.TotalSeconds + 0.15f);
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Stalled));

            Send(Usable, 3);
            yield return WaitSeconds(0.1f);
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Receiving));
        }

        [TestCase(-1)]
        [TestCase(65536)]
        public void PortOutOfRange_ReportsStoppedWithoutThrowing(int port)
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex($"cannot listen on UDP {port}"));
            using (var receiver = new UdpFrameReceiver<TestFrame>("udp-test", port, Stall, 16, Handle))
            {
                Assert.That(receiver.IsStopped, Is.True);
                Assert.That(receiver.Status, Is.EqualTo(MotionSourceStatus.Stopped));
                Assert.That(receiver.Port, Is.EqualTo(0));
                Assert.That(receiver.TryTakeLatest(out _, out _), Is.False);
            }
        }

        [Test]
        public void Dispose_ReportsStoppedAndIsIdempotent()
        {
            _receiver.Dispose();
            Assert.That(_receiver.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(_receiver.TryTakeLatest(out _, out _), Is.False);
            Assert.DoesNotThrow(() => _receiver.Dispose());
        }
    }
}
