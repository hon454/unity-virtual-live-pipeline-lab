using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;

namespace VirtualLive.Tests
{
    // VMC UDP 어댑터(#158). 테스트 송신 코드가 Python 송신기가 만든 고정 번들 2개(짧은 클립 120번 프레임)를
    // 루프백 UDP로 빈 포트에 보내고, 어댑터가 수신 스레드에서 받아 메인 스레드에서 표준 프레임으로 내주는지 본다.
    // 기본 포트 39539는 열지 않는다.
    public sealed class VmcUdpMotionSourceTests
    {
        const float ReceiveTimeout = 2f;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        VmcUdpMotionSource _source;
        UdpClient _sender;
        byte[] _bundle0;
        byte[] _bundle1;

        [SetUp]
        public void SetUp()
        {
            _bundle0 = File.ReadAllBytes(Path.Combine(FixtureDir, "vmc_cross_bundle_0.bytes"));
            _bundle1 = File.ReadAllBytes(Path.Combine(FixtureDir, "vmc_cross_bundle_1.bytes"));
            _source = new VmcUdpMotionSource(port: 0);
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

        static IEnumerator WaitForFrame(IMotionSource source, MotionFrame destination, Func<MotionFrame, bool> until, Action<bool> done)
        {
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (source.TryReadLatest(destination) && until(destination))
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
        public void Defaults_PortSourceIdAndWindow()
        {
            Assert.That(VmcUdpMotionSource.DefaultPort, Is.EqualTo(39539));
            Assert.That(_source.SourceId, Is.EqualTo("vmc"));
            Assert.That(_source.FreshWindow, Is.EqualTo(TimeSpan.FromSeconds(0.1)));
        }

        [UnityTest]
        public IEnumerator SentFixtureBundles_ArriveAsOneStandardFrame()
        {
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            var before = MotionClock.Seconds;
            Send(_bundle0);
            Send(_bundle1);

            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, f => f.GetConfidence(HumanBodyBones.LeftHand) > 0f, r => received = r);
            Assert.That(received, Is.True, "no full frame within the timeout");
            var after = MotionClock.Seconds;

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(frame.SourceId, Is.EqualTo("vmc"));
            Assert.That(frame.Sequence, Is.EqualTo(2u), "one frame per datagram");
            Assert.That(frame.ReceiveTime, Is.InRange(before, after), "t1 is stamped on the stage clock at receipt");
            // t0 is the time the first bundle of the pose was read (#178), so it can precede t1 when a read lands
            // between the two bundles. Both bundles still form one frame (sequence 2, Hips and LeftHand both fresh).
            Assert.That(frame.SourceTime, Is.InRange(before, after), "t0 is on the stage clock within the send window");
            Assert.That(frame.SourceTime, Is.LessThanOrEqualTo(frame.ReceiveTime), "t0 is never later than t1");
            Assert.That(frame.GetConfidence(HumanBodyBones.Hips), Is.EqualTo(1f), "bundle 0 is in the frame");

            // Same result as reading the fixtures directly (the EditMode tests check the math).
            var state = new VmcPoseState(VmcPoseState.DefaultFreshWindow);
            var raw = new VmcFrame();
            state.Apply(_bundle0, 0, raw);
            state.Apply(_bundle1, 0, raw);
            var expected = new MotionFrame();
            VmcFrameConverter.Convert(raw, expected);
            Assert.That(frame.HipsPosition, Is.EqualTo(expected.HipsPosition));
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                Assert.That(frame.BoneRotations[b], Is.EqualTo(expected.BoneRotations[b]), ((HumanBodyBones)b).ToString());
                Assert.That(frame.BoneConfidence[b], Is.EqualTo(expected.BoneConfidence[b]), ((HumanBodyBones)b).ToString());
            }

            Assert.That(_source.TryReadLatest(frame), Is.False);
        }

        [UnityTest]
        public IEnumerator InputStops_ReportsStalledAndKeepsLastFrameWithoutThrowing()
        {
            Send(_bundle0);
            var frame = new MotionFrame();
            var received = false;
            yield return WaitForFrame(_source, frame, f => true, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            var sequence = frame.Sequence;

            yield return WaitSeconds((float)VmcUdpMotionSource.DefaultStallTimeout.TotalSeconds + 0.15f);

            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(frame.Sequence, Is.EqualTo(sequence), "the caller keeps the last frame");

            // After the gap only the bones of the new datagram are fresh.
            Send(_bundle1);
            yield return WaitForFrame(_source, frame, f => true, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(sequence + 1));
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(frame.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));
            Assert.That(frame.GetConfidence(HumanBodyBones.Hips), Is.EqualTo(0f), "not received within the window");
        }

        [UnityTest]
        public IEnumerator BadOrForeignDatagrams_AreDroppedWithoutThrowing()
        {
            Send(new byte[] { 1, 2, 3 });
            Send(_bundle0.AsSpan(0, 20).ToArray()); // a bundle cut inside its first element
            var notMessage = (byte[])_bundle0.Clone();
            notMessage[1] = (byte)'B';
            Send(notMessage);
            var writer = new OscWriter();
            writer.BeginMessage("/VMC/Ext/OK", "i");
            writer.Int(1);
            writer.EndMessage();
            Send(writer.ToArray());
            yield return WaitSeconds(0.2f);
            var frame = new MotionFrame();
            Assert.That(_source.TryReadLatest(frame), Is.False);
            Assert.That(_source.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            // The real stream still works after the garbage.
            Send(_bundle0);
            var received = false;
            yield return WaitForFrame(_source, frame, f => true, r => received = r);
            Assert.That(received, Is.True);
            Assert.That(frame.Sequence, Is.EqualTo(1u));
        }

        [Test]
        public void PortInUse_ReportsStoppedWithoutThrowing()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot listen on UDP"));
            using (var second = new VmcUdpMotionSource(port: _source.Port))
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
