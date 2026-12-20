using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;
using VirtualLive.Output;
using VirtualLive.Retarget;
using Object = UnityEngine.Object;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // VMC 출력(#159). 리타기터에 프레임을 입히고 VmcMotionOutput이 포트 0의 VMC 입력 어댑터(또는 날 소켓)로 보내,
    // 받은 자세가 보낸 자세와 같은지, 데이터그램이 1500바이트 이하인지, 한 프레임에 할당이 없는지, 받는 쪽이 없어도
    // 예외가 없는지, 자기 입력으로 보내지 않는지 본다. VMC 기본 포트 39539는 열지 않는다.
    public sealed class VmcMotionOutputTests
    {
        const float ReceiveTimeout = 2f;
        const float MaxAngleDegrees = 0.01f;

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<IDisposable> _disposables = new List<IDisposable>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
        }

        (HumanoidRetargeter Retargeter, VmcMotionOutput Output) CreateOutput(int port)
        {
            var go = new GameObject("VmcOutputTest");
            _objects.Add(go);
            var retargeter = go.AddComponent<HumanoidRetargeter>();
            var output = go.AddComponent<VmcMotionOutput>();
            output.Port = port;
            return (retargeter, output);
        }

        T Own<T>(T disposable) where T : IDisposable
        {
            _disposables.Add(disposable);
            return disposable;
        }

        // 리그의 뼈마다 정해진 회전(시드 고정)과 신뢰도 1. allBones면 리그 밖 뼈(손가락 등)도 넣는다.
        static MotionFrame MakeFrame(int seed, bool allBones = false)
        {
            var random = new System.Random(seed);
            var frame = new MotionFrame { SourceId = "vmc-output-test", HipsPosition = new Vector3(0.12f, 0.88f, -0.31f) };
            var bones = NormalizedHumanoidRig.Bones;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var inRig = false;
                for (var i = 0; i < bones.Count; i++) inRig |= (int)bones[i] == b;
                if (!inRig && !allBones) continue;
                frame.BoneRotations[b] = Quaternion.Euler(
                    (float)(random.NextDouble() * 120 - 60), (float)(random.NextDouble() * 120 - 60), (float)(random.NextDouble() * 120 - 60));
                frame.BoneConfidence[b] = 1f;
            }
            return frame;
        }

        static float MaxAngle(MotionFrame sent, MotionFrame received, out string worst)
        {
            var max = 0f;
            worst = "-";
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                if (sent.BoneConfidence[b] <= 0f) continue;
                var angle = AngleDegrees(sent.BoneRotations[b], received.BoneRotations[b]);
                if (angle > max)
                {
                    max = angle;
                    worst = ((HumanBodyBones)b).ToString();
                }
            }
            return max;
        }

        // Quaternion.Angle은 0.16°쯤 아래를 0으로 내므로 double로 직접 잰다.
        static float AngleDegrees(Quaternion a, Quaternion b)
        {
            var dot = Math.Abs((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z + (double)a.w * b.w);
            var na = Math.Sqrt((double)a.x * a.x + (double)a.y * a.y + (double)a.z * a.z + (double)a.w * a.w);
            var nb = Math.Sqrt((double)b.x * b.x + (double)b.y * b.y + (double)b.z * b.z + (double)b.w * b.w);
            return (float)(2.0 * Math.Acos(Math.Min(1.0, dot / (na * nb))) * 180.0 / Math.PI);
        }

        static bool AllSentBonesFresh(MotionFrame sent, MotionFrame received)
        {
            for (var b = 0; b < MotionFrame.BoneCount; b++)
                if (sent.BoneConfidence[b] > 0f && received.BoneConfidence[b] < 1f) return false;
            return true;
        }

        [Test]
        public void Defaults_OffAndVmcPort()
        {
            var (_, output) = CreateOutput(VmcMotionOutput.DefaultPort);
            Assert.That(output.Sending, Is.False);
            Assert.That(output.Host, Is.EqualTo("127.0.0.1"));
            Assert.That(VmcMotionOutput.DefaultPort, Is.EqualTo(39539));
            Assert.That(output.IsOpen, Is.False);
        }

        [UnityTest]
        public IEnumerator Off_SendsNothing()
        {
            var receiver = Own(new VmcUdpMotionSource(port: 0));
            var (retargeter, output) = CreateOutput(receiver.Port);
            var frame = MakeFrame(1);
            for (var i = 0; i < 5; i++)
            {
                retargeter.Apply(frame);
                yield return null;
            }
            Assert.That(output.IsOpen, Is.False);
            Assert.That(output.FramesSent, Is.Zero);
            Assert.That(receiver.TryReadLatest(new MotionFrame()), Is.False);
        }

        // 왕복: 보낸 프레임이 VMC 입력 어댑터에서 뼈마다 0.01° 안, Hips 위치 0.1 mm 안으로 되돌아온다.
        // 메운 프레임(IsFilled)도 보낸다.
        [UnityTest]
        public IEnumerator RoundTrip_ThroughVmcInput_SamePose([Values(false, true)] bool filled)
        {
            var receiver = Own(new VmcUdpMotionSource(port: 0));
            Assert.That(receiver.Port, Is.GreaterThan(0));
            var (retargeter, output) = CreateOutput(receiver.Port);
            output.Sending = true;
            var sent = MakeFrame(7);
            sent.IsFilled = filled;

            var received = new MotionFrame();
            var ok = false;
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                retargeter.Apply(sent); // 이 Unity 프레임에 입혔다 → 같은 프레임 LateUpdate에서 보낸다
                yield return null;
                if (receiver.TryReadLatest(received) && AllSentBonesFresh(sent, received))
                {
                    ok = true;
                    break;
                }
            }
            Assert.That(ok, Is.True, $"no full pose arrived (frames sent {output.FramesSent}, errors {output.SendErrorCount})");
            Assert.That(output.FramesSent, Is.GreaterThan(0));
            Assert.That(output.SendErrorCount, Is.Zero);

            var max = MaxAngle(sent, received, out var worst);
            Debug.Log($"[VmcMotionOutputTests] round trip max angle {max:F5}° ({worst}), datagrams/frame {output.LastDatagramCount}, largest {output.LargestDatagram} B");
            Assert.That(max, Is.LessThanOrEqualTo(MaxAngleDegrees), $"worst bone {worst}");
            Assert.That(Vector3.Distance(sent.HipsPosition, received.HipsPosition), Is.LessThan(1e-4f));
            // 보내지 않은 뼈(리그 밖)는 받은 적이 없어 신뢰도 0이다.
            Assert.That(received.BoneConfidence[(int)HumanBodyBones.LeftThumbProximal], Is.Zero);
        }

        // 리타기터가 이 Unity 프레임에 입히지 않았으면 보내지 않는다.
        [UnityTest]
        public IEnumerator NoAppliedFrame_SendsNothing()
        {
            var receiver = Own(new VmcUdpMotionSource(port: 0));
            var (retargeter, output) = CreateOutput(receiver.Port);
            output.Sending = true;
            yield return null; // 이제 Update 뒤, LateUpdate 앞에서 이어진다
            retargeter.Apply(MakeFrame(3));
            yield return null;
            Assert.That(output.FramesSent, Is.EqualTo(1));
            for (var i = 0; i < 5; i++) yield return null;
            Assert.That(output.FramesSent, Is.EqualTo(1));
        }

        sealed class Collector : IOscMessageHandler
        {
            public readonly List<string> Addresses = new List<string>();
            public readonly List<string> BoneNames = new List<string>();

            public void OnMessage(in OscMessage message)
            {
                Addresses.Add(Encoding.ASCII.GetString(message.Address.ToArray()));
                if (message.AddressIs(VmcPoseState.BoneAddress) && message.TryGetString(0, out var name))
                    BoneNames.Add(Encoding.ASCII.GetString(name.ToArray()));
            }
        }

        // 뼈 55개를 모두 보내면 번들이 여럿이고 모두 1500바이트 이하다. 메시지 순서는 OK, T, Root, 뼈(번호 순)다.
        // 신뢰도 0인 뼈와 회전이 0인 뼈는 빠진다.
        [Test]
        public void AllBones_SplitIntoBundlesOf1500BytesOrLess_InOrder()
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var (_, output) = CreateOutput(((IPEndPoint)socket.LocalEndPoint).Port);
            Assert.That(output.Open(), Is.True);

            var frame = MakeFrame(11, allBones: true);
            frame.BoneConfidence[(int)HumanBodyBones.Jaw] = 0f;
            frame.BoneRotations[(int)HumanBodyBones.LeftEye] = new Quaternion(0f, 0f, 0f, 0f);
            var datagrams = output.Send(frame);
            Assert.That(datagrams, Is.GreaterThanOrEqualTo(2));

            var collector = new Collector();
            var buffer = new byte[65536];
            for (var i = 0; i < datagrams; i++)
            {
                Assert.That(socket.Poll(1_000_000, SelectMode.SelectRead), Is.True, $"datagram {i} did not arrive");
                var length = socket.Receive(buffer);
                Assert.That(length, Is.LessThanOrEqualTo(VmcMotionOutput.MaxDatagramSize));
                Assert.That(VmcOsc.ReadPacket(new ReadOnlySpan<byte>(buffer, 0, length), collector), Is.GreaterThan(0));
            }
            Assert.That(socket.Available, Is.Zero);
            Assert.That(output.LargestDatagram, Is.LessThanOrEqualTo(VmcMotionOutput.MaxDatagramSize));

            Assert.That(collector.Addresses[0], Is.EqualTo("/VMC/Ext/OK"));
            Assert.That(collector.Addresses[1], Is.EqualTo("/VMC/Ext/T"));
            Assert.That(collector.Addresses[2], Is.EqualTo("/VMC/Ext/Root/Pos"));
            var expected = new List<string>();
            for (var b = 0; b < MotionFrame.BoneCount; b++)
                if (b != (int)HumanBodyBones.Jaw && b != (int)HumanBodyBones.LeftEye) expected.Add(((HumanBodyBones)b).ToString());
            Assert.That(collector.BoneNames, Is.EqualTo(expected));
            Assert.That(collector.Addresses.Count, Is.EqualTo(3 + expected.Count));
        }

        // 한 프레임 보내기(부호화 + 데이터그램 여러 개)가 할당하지 않는다. 받는 쪽이 있을 때와 없을 때 모두.
        [UnityTest]
        public IEnumerator Send_DoesNotAllocate([Values(true, false)] bool receiverPresent)
        {
            Socket socket = null;
            int port;
            if (receiverPresent)
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)socket.LocalEndPoint).Port;
            }
            else
            {
                port = PlayModeTestSupport.FreeUdpPort();
            }
            try
            {
                var (retargeter, output) = CreateOutput(port);
                Assert.That(output.Open(), Is.True);
                var frame = MakeFrame(5, allBones: true);
                retargeter.Apply(frame);
                for (var i = 0; i < 5; i++)
                {
                    output.Send(retargeter.LastFrame); // 데우기
                    yield return null; // 받는 쪽이 없으면 ICMP 거부가 돌아올 틈
                }

                Assert.That(() =>
                {
                    for (var i = 0; i < 20; i++) output.Send(retargeter.LastFrame);
                }, Is.Not.AllocatingGCMemory(), "20 frames");
                Assert.That(output.LastDatagramCount, Is.GreaterThanOrEqualTo(2));
                if (receiverPresent) Assert.That(output.SendErrorCount, Is.Zero);
            }
            finally
            {
                socket?.Close();
            }
        }

        // 받는 쪽이 없으면(ICMP 거부) 예외도 오류 로그도 없이 계속 보낸다.
        [UnityTest]
        public IEnumerator NoReceiver_NoException()
        {
            var (retargeter, output) = CreateOutput(PlayModeTestSupport.FreeUdpPort());
            output.Sending = true;
            LogAssert.Expect(LogType.Log, new Regex("sending VMC to"));
            yield return null;
            var frame = MakeFrame(9);
            for (var i = 0; i < 30; i++)
            {
                retargeter.Apply(frame);
                yield return null;
            }
            Assert.That(output.IsOpen, Is.True);
            Assert.That(output.FramesSent, Is.EqualTo(30));
            LogAssert.NoUnexpectedReceived();
            Debug.Log($"[VmcMotionOutputTests] no receiver: {output.SendErrorCount} send errors in {output.DatagramsSent} datagrams");
        }

        // 무대의 입력이 이 기기의 같은 포트에서 받는 VMC 어댑터면 경고 한 번을 찍고 보내지 않는다.
        [UnityTest]
        public IEnumerator SelfLoop_WarnsOnceAndSendsNothing()
        {
            var input = Own(new VmcUdpMotionSource(port: 0));
            var (retargeter, output) = CreateOutput(input.Port);
            retargeter.Source = input;
            output.Sending = true;
            LogAssert.Expect(LogType.Log, new Regex("sending VMC to"));
            yield return null;
            LogAssert.Expect(LogType.Warning, new Regex(@"input \(vmc\) listens on port"));
            var frame = MakeFrame(2);
            for (var i = 0; i < 10; i++)
            {
                retargeter.Apply(frame);
                yield return null;
            }
            Assert.That(output.IsSelfLoop, Is.True);
            Assert.That(output.FramesSent, Is.Zero);
            Assert.That(input.TryReadLatest(new MotionFrame()), Is.False);
            LogAssert.NoUnexpectedReceived();

            // 다른 포트로 바꾸면 보낸다.
            var other = Own(new VmcUdpMotionSource(port: 0));
            output.Port = other.Port;
            LogAssert.Expect(LogType.Log, new Regex("sending VMC to"));
            retargeter.Apply(frame);
            yield return null;
            Assert.That(output.IsSelfLoop, Is.False);
            Assert.That(output.FramesSent, Is.EqualTo(1));
        }

        // 받는 UDP 포트를 알리는 입력(IUdpMotionSource)이면 어댑터 타입과 상관없이 막는다(#281).
        // 포트를 알리지 않는 입력은 같은 번호라도 막지 않는다.
        [UnityTest]
        public IEnumerator SelfLoop_AnyUdpInput_NotOnlyTheVmcAdapter()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (retargeter, output) = CreateOutput(port);
            retargeter.Source = new PortSource(port);
            output.Sending = true;
            LogAssert.Expect(LogType.Log, new Regex("sending VMC to"));
            yield return null;
            LogAssert.Expect(LogType.Warning, new Regex(@"input \(fake-udp\) listens on port " + port));
            var frame = MakeFrame(5);
            for (var i = 0; i < 5; i++)
            {
                retargeter.Apply(frame);
                yield return null;
            }
            Assert.That(output.IsSelfLoop, Is.True);
            Assert.That(output.FramesSent, Is.Zero);

            retargeter.Source = new PortlessSource();
            retargeter.Apply(frame);
            yield return null;
            Assert.That(output.IsSelfLoop, Is.False);
            Assert.That(output.FramesSent, Is.EqualTo(1));
            LogAssert.NoUnexpectedReceived();
        }

        sealed class PortSource : IUdpMotionSource
        {
            public PortSource(int port) => Port = port;
            public int Port { get; }
            public string SourceId => "fake-udp";
            public MotionSourceStatus Status => MotionSourceStatus.Waiting;
            public bool TryReadLatest(MotionFrame destination) => false;
            public void Dispose() { }
        }

        sealed class PortlessSource : IMotionSource
        {
            public string SourceId => "fake";
            public MotionSourceStatus Status => MotionSourceStatus.Waiting;
            public bool TryReadLatest(MotionFrame destination) => false;
            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator BadHost_WarnsOnceAndSendsNothing()
        {
            var (retargeter, output) = CreateOutput(VmcMotionOutput.DefaultPort);
            output.Host = "not-an-address";
            output.Sending = true;
            LogAssert.Expect(LogType.Warning, new Regex("not an IPv4 address"));
            for (var i = 0; i < 5; i++)
            {
                retargeter.Apply(MakeFrame(4));
                yield return null;
            }
            Assert.That(output.IsOpen, Is.False);
            Assert.That(output.FramesSent, Is.Zero);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
