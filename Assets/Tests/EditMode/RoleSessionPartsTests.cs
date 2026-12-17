using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Network;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 역할 세션(#186) 중 Fusion 없이 도는 부분: 역할 요청 읽기, 보낼 프레임 고르기(PoseSendGate),
    // 디렉터 입력의 소스 ID(RemoteStageInput). Fusion으로 실제 세션을 붙이는 것은 Tests.PlayMode.Fusion에 있다.
    public sealed class RoleSessionPartsTests
    {
        // ---- 역할 요청 ----

        [Test]
        public void Arguments_ReadRoleAndSession()
        {
            Assert.That(RoleSessionRequest.TryParseArguments(
                new[] { "app", "--role", "director", "--session", "stage-1" }, out var r, out var problem), Is.True);
            Assert.That(problem, Is.Null);
            Assert.That(r.Role, Is.EqualTo(SessionRole.Director));
            Assert.That(r.SessionName, Is.EqualTo("stage-1"));

            Assert.That(RoleSessionRequest.TryParseArguments(
                new[] { "--session=s2", "--role=Operator" }, out r, out _), Is.True);
            Assert.That(r.Role, Is.EqualTo(SessionRole.Operator));
            Assert.That(r.SessionName, Is.EqualTo("s2"));
        }

        [Test]
        public void Arguments_WithoutRole_AreNoRequest()
        {
            Assert.That(RoleSessionRequest.TryParseArguments(new[] { "app", "--session", "x" }, out _, out var problem), Is.False);
            Assert.That(problem, Is.Null, "no role asked for: no warning, the demo runs as it does");
            Assert.That(RoleSessionRequest.TryParseArguments(null, out _, out problem), Is.False);
            Assert.That(problem, Is.Null);
        }

        [TestCase("--role", "camera", "--session", "s")]
        [TestCase("--role", "director", "--session", "")]
        [TestCase("--role", "director", "--session", "two words")]
        [TestCase("--role", "operator", "--other", "x")]
        public void Arguments_WrongRequest_IsAProblem(string a, string b, string c, string d)
        {
            Assert.That(RoleSessionRequest.TryParseArguments(new[] { a, b, c, d }, out _, out var problem), Is.False);
            Assert.That(problem, Does.StartWith("[RoleSession]"));
        }

        [Test]
        public void SessionName_IsLimited()
        {
            Assert.That(RoleSessionRequest.IsValidSessionName(new string('a', RoleSessionRequest.MaxSessionNameLength)), Is.True);
            Assert.That(RoleSessionRequest.IsValidSessionName(new string('a', RoleSessionRequest.MaxSessionNameLength + 1)), Is.False);
            Assert.That(RoleSessionRequest.IsValidSessionName("무대"), Is.False);
        }

        [Test]
        public void File_IsRead_AndCommandLineWins()
        {
            var path = Path.Combine(Path.GetTempPath(), "vl-role-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Assert.That(RoleSessionRequest.TryResolve(new string[0], path, out _, out var problem), Is.False, "no file");
                Assert.That(problem, Is.Null);

                File.WriteAllText(path, "{\"role\": \"operator\", \"session\": \"from-file\"}");
                Assert.That(RoleSessionRequest.TryResolve(new string[0], path, out var r, out problem), Is.True);
                Assert.That(r.Role, Is.EqualTo(SessionRole.Operator));
                Assert.That(r.SessionName, Is.EqualTo("from-file"));
                Assert.That(r.From, Is.EqualTo(path));

                Assert.That(RoleSessionRequest.TryResolve(new[] { "--role", "director", "--session", "cli" }, path, out r, out _), Is.True);
                Assert.That(r.Role, Is.EqualTo(SessionRole.Director));
                Assert.That(r.SessionName, Is.EqualTo("cli"));

                File.WriteAllText(path, "{ not json");
                Assert.That(RoleSessionRequest.TryResolve(new string[0], path, out _, out problem), Is.False);
                Assert.That(problem, Does.StartWith("[RoleSession]"));

                File.WriteAllText(path, "{\"session\": \"x\"}");
                Assert.That(RoleSessionRequest.TryResolve(new string[0], path, out _, out problem), Is.False);
                Assert.That(problem, Does.Contain("no role"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        // ---- 받는 쪽 흔들림 프리셋(#188) ----

        [Test]
        public void Impairment_IsReadFromTheCommandLineAndTheFile()
        {
            Assert.That(RoleSessionRequest.TryParseArguments(
                new[] { "--role", "director", "--session", "s", "--impairment", "WiFi" }, out var r, out var problem), Is.True);
            Assert.That(problem, Is.Null);
            Assert.That(r.Impairment, Is.EqualTo("wifi"));

            Assert.That(RoleSessionRequest.TryParseArguments(new[] { "--role", "director", "--session", "s" }, out r, out _), Is.True);
            Assert.That(r.Impairment, Is.Null, "no preset asked");

            Assert.That(RoleSessionRequest.TryParseJson(
                "{\"role\": \"director\", \"session\": \"s\", \"impairment\": \"bad\"}", "file", out r, out _), Is.True);
            Assert.That(r.Impairment, Is.EqualTo("bad"));
            Assert.That(RoleSessionRequest.TryParseJson("{\"role\": \"director\", \"session\": \"s\"}", "file", out r, out _), Is.True);
            Assert.That(r.Impairment, Is.Null);
        }

        // 흔들림 확인(#189): 디렉터가 원격 수치를 쓸 CSV 경로.
        [Test]
        public void NetLog_IsReadFromTheCommandLineAndTheFile()
        {
            Assert.That(RoleSessionRequest.TryParseArguments(
                new[] { "--role", "director", "--session", "s", "--net-log", "/tmp/a b/net.csv" }, out var r, out var problem), Is.True);
            Assert.That(problem, Is.Null);
            Assert.That(r.NetLog, Is.EqualTo("/tmp/a b/net.csv"));
            Assert.That(r.ToString(), Does.Contain("net log '/tmp/a b/net.csv'"));

            Assert.That(RoleSessionRequest.TryParseArguments(new[] { "--role=director", "--session=s", "--net-log=Logs/x.csv" }, out r, out _), Is.True);
            Assert.That(r.NetLog, Is.EqualTo("Logs/x.csv"));

            Assert.That(RoleSessionRequest.TryParseArguments(new[] { "--role", "director", "--session", "s" }, out r, out _), Is.True);
            Assert.That(r.NetLog, Is.Null, "no log asked");
            Assert.That(RoleSessionRequest.TryParseArguments(new[] { "--role", "director", "--session", "s", "--net-log", " " }, out r, out _), Is.True);
            Assert.That(r.NetLog, Is.Null, "a blank path is no log");

            Assert.That(RoleSessionRequest.TryParseJson(
                "{\"role\": \"director\", \"session\": \"s\", \"netLog\": \"Logs/net.csv\"}", "file", out r, out _), Is.True);
            Assert.That(r.NetLog, Is.EqualTo("Logs/net.csv"));
            Assert.That(RoleSessionRequest.TryParseJson("{\"role\": \"director\", \"session\": \"s\"}", "file", out r, out _), Is.True);
            Assert.That(r.NetLog, Is.Null);
        }

        [Test]
        public void Impairment_UnknownPreset_IsAProblem()
        {
            Assert.That(RoleSessionRequest.TryParseArguments(
                new[] { "--role", "director", "--session", "s", "--impairment=awful" }, out _, out var problem), Is.False);
            Assert.That(problem, Does.Contain("awful").And.Contain("wifi"));
            Assert.That(RoleSessionRequest.TryParseJson(
                "{\"role\": \"director\", \"session\": \"s\", \"impairment\": \"awful\"}", "file", out _, out problem), Is.False);
            Assert.That(problem, Does.Contain("awful"));
        }

        [TestCase("none", 0.0, 0.0, 0.0)]
        [TestCase("lan", 0.020, 0.005, 0.0)]
        [TestCase("wifi", 0.050, 0.020, 0.01)]
        [TestCase("bad", 0.150, 0.050, 0.05)]
        public void Impairment_Presets_MatchTheIssue(string name, double delay, double jitter, double loss)
        {
            Assert.That(PacketImpairment.TryGetPreset(name, out var d, out var j, out var l), Is.True);
            Assert.That(d, Is.EqualTo(delay).Within(1e-9));
            Assert.That(j, Is.EqualTo(jitter).Within(1e-9));
            Assert.That(l, Is.EqualTo(loss).Within(1e-9));

            var impairment = new PacketImpairment { Reorder = 0.5 };
            Assert.That(impairment.ApplyPreset(name), Is.True);
            Assert.That(impairment.Delay, Is.EqualTo(delay).Within(1e-9));
            Assert.That(impairment.Jitter, Is.EqualTo(jitter).Within(1e-9));
            Assert.That(impairment.Loss, Is.EqualTo(loss).Within(1e-9));
            Assert.That(impairment.Reorder, Is.EqualTo(0.0));
        }

        [Test]
        public void Impairment_OnlyTheDirectorGetsOne_AndNoneIsNone()
        {
            Assert.That(new RoleSessionRequest(SessionRole.Director, "s", "t", "wifi").CreateImpairment(), Is.Not.Null);
            Assert.That(new RoleSessionRequest(SessionRole.Director, "s", "t", "wifi").CreateImpairment().Loss, Is.EqualTo(0.01).Within(1e-9));
            Assert.That(new RoleSessionRequest(SessionRole.Operator, "s", "t", "wifi").CreateImpairment(), Is.Null);
            Assert.That(new RoleSessionRequest(SessionRole.Director, "s", "t", "none").CreateImpairment(), Is.Null);
            Assert.That(new RoleSessionRequest(SessionRole.Director, "s", "t").CreateImpairment(), Is.Null);
            Assert.That(PacketImpairment.TryGetPreset("awful", out _, out _, out _), Is.False);
        }

        [Test]
        public void Impairment_WifiPreset_DelaysAndLosesPacketsThroughTheDirectorInput()
        {
            // 요청의 프리셋을 단 디렉터 입력: 패킷이 지연 뒤에야 버퍼에 들고, 1%쯤 잃는다.
            var impairment = new RoleSessionRequest(SessionRole.Director, "s", "t", "wifi").CreateImpairment(seed: 3);
            var packet = new byte[PosePacketCodec.MaxPacketSize];
            impairment.Submit(new ReadOnlySpan<byte>(packet, 0, 64), 0.0);
            Assert.That(impairment.TryDequeue(0.029, packet, out _, out _), Is.False, "nothing before delay - jitter");
            Assert.That(impairment.TryDequeue(0.071, packet, out _, out var arrival), Is.True, "out by delay + jitter");
            Assert.That(arrival, Is.InRange(0.03, 0.07));
            for (var i = 1; i < 2000; i++)
            {
                impairment.Submit(new ReadOnlySpan<byte>(packet, 0, 64), i * 1.0);
                while (impairment.TryDequeue(i + 0.5, packet, out _, out _)) { }
            }
            Assert.That(impairment.Lost, Is.InRange(5, 45), "about 1% of 2000");
            Assert.That(impairment.Overflowed, Is.EqualTo(0));
        }

        // ---- 보낼 프레임 ----

        static MotionFrame Frame(string id = "bvh-recorded")
        {
            var frame = new MotionFrame { SourceId = id, SourceTime = 10.0, ReceiveTime = 20.0 };
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                frame.SetBone((HumanBodyBones)i, Quaternion.Euler(i, 2f * i, -i), 1f);
            frame.HipsPosition = new Vector3(0.1f, 0.9f, 0.2f);
            return frame;
        }

        [Test]
        public void Gate_SendsOncePerAppliedUnityFrame_WithItsOwnSequence()
        {
            var gate = new PoseSendGate();
            var frame = Frame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];

            Assert.That(gate.TryWrite(frame, 5, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
            Assert.That(length, Is.EqualTo(PosePacketCodec.GetPacketSize(frame)));
            Assert.That(gate.TryWrite(frame, 5, MotionSourceStatus.Receiving, buffer, out length), Is.False, "same Unity frame: nothing new");
            Assert.That(length, Is.Zero);
            Assert.That(gate.TryWrite(frame, 9, MotionSourceStatus.Stalled, buffer, out length), Is.True);

            var decoded = new MotionFrame();
            Assert.That(PosePacketCodec.TryRead(buffer.AsSpan(0, length), decoded, out var sequence, out var status), Is.True);
            Assert.That(sequence, Is.EqualTo(1u), "send counter, not the input's sequence");
            Assert.That(status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(gate.Written, Is.EqualTo(2));
            Assert.That(gate.TryWrite(frame, -1, MotionSourceStatus.Receiving, buffer, out _), Is.False, "nothing applied yet");
        }

        [Test]
        public void Gate_DoesNotSendFilledFrames()
        {
            var gate = new PoseSendGate();
            var frame = Frame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            frame.IsFilled = true;
            Assert.That(gate.TryWrite(frame, 1, MotionSourceStatus.Stalled, buffer, out var length), Is.False);
            Assert.That(length, Is.Zero);
            Assert.That(gate.SkippedFilled, Is.EqualTo(1));

            frame.IsFilled = false;
            Assert.That(gate.TryWrite(frame, 2, MotionSourceStatus.Receiving, buffer, out _), Is.True);
            PosePacketCodec.TryRead(buffer, new MotionFrame(), out var sequence, out _);
            Assert.That(sequence, Is.Zero, "a skipped filled frame uses no sequence number");
        }

        [Test]
        public void Gate_CountsFramesTheCodecRefuses()
        {
            var gate = new PoseSendGate();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            Assert.That(gate.TryWrite(Frame("a-source-id-longer-than-16"), 1, MotionSourceStatus.Receiving, buffer, out _), Is.False);
            Assert.That(gate.Refused, Is.EqualTo(1));
            Assert.That(gate.NextSequence, Is.Zero);
        }

        [Test]
        public void Gate_DoesNotAllocate()
        {
            var gate = new PoseSendGate();
            var frame = Frame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            gate.TryWrite(frame, 1, MotionSourceStatus.Receiving, buffer, out _);
            var unityFrame = 2;
            Assert.That(() => { gate.TryWrite(frame, unityFrame++, MotionSourceStatus.Receiving, buffer, out _); },
                AllocIs.Not.AllocatingGCMemory());
        }

        // ---- 디렉터 입력 ----

        sealed class FakeClock
        {
            public double Now = 100.0;
        }

        [Test]
        public void RemoteInput_NamesTheOperatorsSource_AndFramesCarryIt()
        {
            var clock = new FakeClock();
            using var input = new RemoteStageInput(new RemotePoseMotionSource(clock: () => clock.Now));
            Assert.That(input.SourceId, Is.EqualTo("remote"));
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Waiting));

            var gate = new PoseSendGate();
            var frame = Frame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            for (var k = 0; k < 4; k++)
            {
                frame.ReceiveTime = 100.0 + k / 30.0;
                Assert.That(gate.TryWrite(frame, k, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
                input.Buffer.Push(buffer.AsSpan(0, length), frame.ReceiveTime + 0.02);
            }
            Assert.That(input.SourceId, Is.EqualTo("remote:bvh-recorded"));
            var id = input.SourceId;
            Assert.That(input.SourceId, Is.SameAs(id), "the ID string is made once per operator input");

            clock.Now = 100.0 + 3 / 30.0 + 0.2;
            var read = new MotionFrame();
            Assert.That(input.TryReadLatest(read), Is.True);
            Assert.That(read.SourceId, Is.SameAs(id));
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            clock.Now += 1.0;
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Stalled), "the operator went quiet");
            input.Dispose();
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Stopped));
        }

        [Test]
        public void RemoteInput_SourceId_DoesNotAllocateWhileTheOperatorKeepsItsInput()
        {
            using var input = new RemoteStageInput();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            new PoseSendGate().TryWrite(Frame(), 1, MotionSourceStatus.Receiving, buffer, out var length);
            input.Buffer.Push(buffer.AsSpan(0, length), MotionClock.Seconds);
            _ = input.SourceId;
            Assert.That(() => { _ = input.SourceId; }, AllocIs.Not.AllocatingGCMemory());
        }
    }
}
