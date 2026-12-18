using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Fusion;
using Fusion.Photon.Realtime;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Network;
using VirtualLive.Network.Roles;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 역할 세션(#186): 한 프로세스에서 러너 둘(오퍼레이터, 디렉터)을 Shared 모드로 같은 세션에 붙인다.
    // 프로젝트 설정은 PeerMode Single이라 테스트만 설정 사본을 Multiple로 바꿔 넘긴다(StartGameArgs.Config).
    // App ID가 없으면 건너뛴다.
    public sealed class RoleSessionTests
    {
        const float JoinTimeout = 30f;
        const float StreamTimeout = 10f;
        const string OperatorId = "sixteen-chars-id"; // 16바이트: 가장 큰 패킷(392)을 보낸다
        const int FusionRpcAllocSamples = 2; // Fusion 2.1.4가 RPC 한 번에 남기는 GC.Alloc 표본의 상한(#267)

        // GC.Alloc 프로파일러 표본 수(Is.Not.AllocatingGCMemory와 같은 기록). Fusion RPC는 SDK 안에서 할당해 0이 아니다(#267).
        static int GcAllocSamples(Action action)
        {
            var recorder = UnityEngine.Profiling.Recorder.Get("GC.Alloc");
            recorder.enabled = false;
            recorder.FilterToCurrentThread();
            recorder.enabled = true;
            try { action(); }
            finally { recorder.enabled = false; }
            return recorder.sampleBlockCount;
        }

        readonly List<GameObject> _objects = new List<GameObject>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var go in _objects)
                if (go != null) Object.Destroy(go);
            _objects.Clear();
            // 러너가 끝날 때까지 기다린다(다음 테스트가 같은 프로세스에서 러너를 띄운다).
            var deadline = Time.realtimeSinceStartup + 10f;
            while (Object.FindObjectsByType<NetworkRunner>(FindObjectsSortMode.None).Length > 0 && Time.realtimeSinceStartup < deadline)
                yield return null;
        }

        static void RequireAppId()
        {
            var found = PhotonAppSettings.TryGetGlobal(out var settings);
            if (!found) { settings = PhotonAppSettings.Global; found = settings != null; }
            var appId = found ? settings.AppSettings.AppIdFusion : null;
            if (string.IsNullOrWhiteSpace(appId))
                Assert.Ignore($"PhotonAppSettings에 Fusion App ID가 없어 건너뛴다. (설정 파일 찾음: {found}, 길이: {appId?.Length ?? 0})");
        }

        static NetworkProjectConfig MultiplePeerConfig()
        {
            var config = NetworkProjectConfig.Deserialize(NetworkProjectConfig.Serialize(NetworkProjectConfig.Global));
            config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            return config;
        }

        RoleSession Make(SessionRole role, string session, NetworkProjectConfig config, out HumanoidRetargeter retargeter)
        {
            var go = new GameObject("RoleSessionTest " + role);
            _objects.Add(go);
            retargeter = go.AddComponent<HumanoidRetargeter>();
            var rs = go.AddComponent<RoleSession>();
            rs.Retargeter = retargeter;
            rs.Config = config;
            rs.Configure(role, session);
            return rs;
        }

        // 정한 자세: 모든 뼈가 서로 다른 회전, 얼굴 있음, 소스 ID 16바이트(가장 큰 패킷).
        static void Pose(MotionFrame frame)
        {
            frame.SourceId = OperatorId;
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                frame.SetBone((HumanBodyBones)i, Quaternion.Euler(3f * i, -2f * i + 10f, 1.5f * i), 1f);
            frame.HipsPosition = new Vector3(0.1f, 0.95f, -0.2f);
            frame.Face.HasData = true;
            for (var i = 0; i < FaceFrame.BlendShapeCount; i++) frame.Face.BlendShapes[i] = i / (float)FaceFrame.BlendShapeCount;
            frame.Face.HeadRotation = Quaternion.Euler(5f, 10f, 0f);
            frame.Face.Gaze = Vector3.forward;
        }

        static double AngleDegrees(Quaternion a, Quaternion b)
        {
            var dot = Math.Abs((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z + (double)a.w * b.w);
            return 2.0 * Math.Acos(Math.Min(1.0, dot)) * 180.0 / Math.PI;
        }

        [UnityTest]
        public IEnumerator Operator_StreamsPoses_DirectorReadsThem_AndStallsWhenTheOperatorLeaves()
        {
            RequireAppId();
            var config = MultiplePeerConfig();
            // Multiple 모드의 기본 장면 관리자는 StartGameArgs.Scene이 없으면 러너마다 오류를 한 줄 찍고
            // 빈 장면을 만들어 그대로 돈다. 역할 세션은 네트워크 장면을 쓰지 않으므로 그 줄을 예상한다.
            for (var i = 0; i < 2; i++) LogAssert.Expect(UnityEngine.LogType.Error, new Regex("PeerModes.Multiple requires a scene"));
            var session = "RoleSessionTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var op = Make(SessionRole.Operator, session, config, out var retargeter);
            var director = Make(SessionRole.Director, session, config, out _);

            var deadline = Time.realtimeSinceStartup + JoinTimeout;
            while (Time.realtimeSinceStartup < deadline &&
                   !(op.State == RoleSessionState.Running && director.State == RoleSessionState.Running &&
                     op.OtherPlayers > 0 && director.OtherPlayers > 0))
            {
                if (op.State == RoleSessionState.Failed || director.State == RoleSessionState.Failed) break;
                yield return null;
            }
            Assert.That(op.State, Is.EqualTo(RoleSessionState.Running), $"operator: {op.EndReason}");
            Assert.That(director.State, Is.EqualTo(RoleSessionState.Running), $"director: {director.EndReason}");
            Assert.That(op.OtherPlayers, Is.EqualTo(1), "operator sees the director");
            Assert.That(director.OtherPlayers, Is.EqualTo(1), "director sees the operator");

            // 오퍼레이터가 매 프레임 같은 자세를 입힌다(t1만 바뀐다). 중간에 메운 프레임을 하나 섞는다.
            var frame = new MotionFrame();
            Pose(frame);
            var read = new MotionFrame();
            var input = director.RemoteInput;
            var readOk = false;
            var sentFilled = false;
            deadline = Time.realtimeSinceStartup + StreamTimeout;
            var nextApply = 0.0;
            while (Time.realtimeSinceStartup < deadline && !(readOk && input.Buffer.Stats.Received >= 30))
            {
                // 입력처럼 30 fps로 입힌다(batch 모드는 프레임 제한이 없어 매 프레임 입히면 Fusion의 보낼 줄이 밀린다).
                if (MotionClock.Seconds < nextApply)
                {
                    yield return null;
                    if (input.TryReadLatest(read)) readOk = true;
                    continue;
                }
                nextApply = MotionClock.Seconds + 1.0 / 30.0;
                frame.ReceiveTime = MotionClock.Seconds;
                frame.SourceTime = frame.ReceiveTime;
                frame.IsFilled = !sentFilled && op.Gate.Written == 10;
                sentFilled |= frame.IsFilled;
                retargeter.Apply(frame);
                yield return null;
                if (input.TryReadLatest(read)) readOk = true;
            }
            frame.IsFilled = false;

            Assert.That(readOk, Is.True, $"director read nothing (received {input.Buffer.Stats.Received}, sent {op.Gate.Written})");
            var max = 0.0;
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                max = Math.Max(max, AngleDegrees(read.BoneRotations[i], frame.BoneRotations[i]));
            Debug.Log($"[RoleSessionTests] sent {op.Gate.Written}, received {input.Buffer.Stats.Received}, late {input.Buffer.Stats.Late}, " +
                      $"max bone error {max:F3}°, last RPC payload {op.LastSend.PayloadSize} B ({op.LastSend.SendMessageResult}), " +
                      $"transit floor {input.Buffer.Stats.TransitFloor * 1000:F1} ms");
            Assert.That(max, Is.LessThanOrEqualTo(0.5), "the operator's pose within 0.5°");
            Assert.That(Vector3.Distance(read.HipsPosition, frame.HipsPosition), Is.LessThan(0.001f));
            Assert.That(input.SourceId, Is.EqualTo("remote:" + OperatorId));
            Assert.That(read.SourceId, Is.EqualTo("remote:" + OperatorId));
            Assert.That(sentFilled, Is.True);
            Assert.That(op.Gate.SkippedFilled, Is.EqualTo(1), "the filled frame was not sent");
            Assert.That(input.Buffer.Stats.Filled, Is.Zero, "no filled packet arrived");
            Assert.That(director.Malformed, Is.Zero);
            Assert.That(RoleSession.WasSent(op.LastSend.SendMessageResult), Is.True,
                $"the largest pose packet goes out in one unreliable RPC: {op.LastSend}");
            Assert.That(op.NotSent, Is.Zero, "every RPC after both joined was sent");
            Assert.That(op.LastSend.PayloadSize, Is.LessThanOrEqualTo(RpcAttribute.MaxPayloadSize));
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            // RPC 한 번을 보내는 호출의 할당(받는 쪽과 Fusion 내부 송신은 러너 Update 안이라 따로 재지 않는다).
            // Fusion SDK가 RPC를 만들 때 SDK 안에서 GC.Alloc 표본을 남긴다(디버그·릴리스 DLL 모두 호출마다 2개 이하, #267).
            // 위빙된 RpcPose 본문에는 할당 명령이 없어 고칠 곳이 우리 코드에 없다. 그 위로 늘지 않는지만 지킨다.
            var payload = default(PosePayload);
            PoseRelay.RpcPose(op.Runner, payload); // 첫 호출 준비
            var samples = GcAllocSamples(() =>
            {
                for (var i = 0; i < 10; i++) PoseRelay.RpcPose(op.Runner, payload);
            });
            Debug.Log($"[RoleSessionTests] 10 RpcPose calls left {samples} GC.Alloc samples");
            Assert.That(samples, Is.LessThanOrEqualTo(10 * FusionRpcAllocSamples), "sending a pose RPC allocates no more than Fusion itself");
            yield return null;

            // 오퍼레이터가 나간다: 디렉터는 예외 없이 상대가 나간 것을 보고 입력이 Stalled가 된다.
            var opRunner = op.Runner;
            var left = Time.realtimeSinceStartup;
            Object.Destroy(op.gameObject);
            deadline = Time.realtimeSinceStartup + JoinTimeout;
            float stalledAt = -1f, sawLeaveAt = -1f, runnerGoneAt = -1f;
            while (Time.realtimeSinceStartup < deadline && (sawLeaveAt < 0f || stalledAt < 0f))
            {
                yield return null;
                var t = Time.realtimeSinceStartup - left;
                if (stalledAt < 0f && input.Status == MotionSourceStatus.Stalled) stalledAt = t;
                if (sawLeaveAt < 0f && director.OtherPlayers == 0) sawLeaveAt = t;
                if (runnerGoneAt < 0f && (opRunner == null || opRunner.IsShutdown)) runnerGoneAt = t;
            }
            Debug.Log($"[RoleSessionTests] operator left: runner shut down after {runnerGoneAt:F2} s, director input Stalled after {stalledAt:F2} s, " +
                      $"director saw the leave after {sawLeaveAt:F2} s");
            Assert.That(director.OtherPlayers, Is.Zero, "director saw the operator leave");
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(director.State, Is.EqualTo(RoleSessionState.Running), "the director stays in the session");
            Assert.That(input.TryReadLatest(read) && input.TryReadLatest(read), Is.False, "no new pose: the stage holds the last one");
        }

        // 디렉터는 입력을 열지 않는다: 무대의 입력이 원격 입력으로 바뀌고 입력 고르기가 연 소스는 닫힌다.
        // 네트워크에는 붙지 않는다(Start 전에 끈다).
        [UnityTest]
        public IEnumerator Attach_Director_ReplacesTheStageInput_AndClosesTheSelectorsInput()
        {
            int port;
            using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                port = ((IPEndPoint)probe.Client.LocalEndPoint).Port;

            var go = new GameObject("RoleSessionTest stage");
            _objects.Add(go);
            go.SetActive(false);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = "";
            selector.Input = "mvn";
            selector.Port = port;
            go.SetActive(true);
            var opened = selector.OwnedSource;
            Assert.That(opened, Is.Not.Null);
            Assert.That(stage.MotionSource, Is.SameAs(opened));

            var session = RoleSession.Attach(stage, new RoleSessionRequest(SessionRole.Director, "attach-test", "test"));
            session.enabled = false; // Start가 Photon에 붙지 않게
            Assert.That(stage.MotionSource, Is.SameAs(session.RemoteInput));
            Assert.That(stage.MotionSource.SourceId, Is.EqualTo("remote"));
            Assert.That(stage.MotionIsRemote, Is.True, "the console hides the fault section and the reopen hint (#188)");
            yield return null;

            Assert.That(go.GetComponent<MotionInputSelector>() == null, Is.True, "the director has no input selector");
            Assert.That(opened.Status, Is.EqualTo(MotionSourceStatus.Stopped), "the selector's input is closed");
            Assert.That(stage.MotionSource, Is.SameAs(session.RemoteInput));

            var input = session.RemoteInput;
            Object.Destroy(session);
            yield return null;
            Assert.That(input.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(stage.MotionSource, Is.Null, "the stage no longer reads a disposed input");
            Assert.That(stage.MotionIsRemote, Is.False);
        }

        // 흔들림 확인(#189): 요청에 net log가 있으면 디렉터가 그 파일에 창마다 한 줄을 쓰고, 세션이 끝나면 닫는다.
        [UnityTest]
        public IEnumerator Attach_DirectorWithNetLog_WritesRows_AndClosesTheFile()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "netcheck-" + Guid.NewGuid().ToString("N"));
            var path = System.IO.Path.Combine(dir, "sub", "net.csv");
            try
            {
                var go = new GameObject("RoleSessionTest netlog stage");
                _objects.Add(go);
                var stage = go.AddComponent<StageBootstrap>();
                stage.BuildOnStart = false;
                var session = RoleSession.Attach(stage, new RoleSessionRequest(SessionRole.Director, "attach-test", "test", netLog: path));
                session.enabled = false;
                Assert.That(session.NetCheck, Is.Not.Null);
                Assert.That(session.NetCheck.FilePath, Is.EqualTo(System.IO.Path.GetFullPath(path)));
                var until = Time.realtimeSinceStartup + 1.3f;
                while (Time.realtimeSinceStartup < until) yield return null;
                Object.Destroy(session);
                yield return null;
                Assert.That(go.GetComponent<NetCheckRecorder>() == null, Is.True, "the recorder goes with the session");

                var lines = System.IO.File.ReadAllLines(path); // 닫혀 있어야 읽힌다
                Assert.That(lines[0], Is.EqualTo(NetCheckLog.Header));
                Assert.That(lines.Length, Is.GreaterThanOrEqualTo(2), "one full window and the flushed rest");
                Assert.That(lines[1].Split(',').Length, Is.EqualTo(NetCheckLog.Header.Split(',').Length));
            }
            finally
            {
                if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            }

            // 열 수 없는 경로면 알리고 로그 없이 돈다.
            var go2 = new GameObject("RoleSessionTest bad netlog stage");
            _objects.Add(go2);
            var stage2 = go2.AddComponent<StageBootstrap>();
            stage2.BuildOnStart = false;
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex(@"\[NetCheck\] cannot open the net log"));
            var session2 = RoleSession.Attach(stage2, new RoleSessionRequest(SessionRole.Director, "attach-test", "test", netLog: "/dev/null/net.csv"));
            session2.enabled = false;
            Assert.That(session2.NetCheck, Is.Null);
            Assert.That(stage2.MotionSource, Is.SameAs(session2.RemoteInput), "the director still dances to the remote input");
        }

        // 클립 경계(#205, PR #209 결정): 디렉터 무대에서는 사람이 컷을 쥔다. 원격 포즈의 엉덩이가 뛰어도 무대는 발 고정만
        // 처음부터 시작하고 스스로 컷하지 않는다. 그 컷이 오퍼레이터에게 가면 아무도 고르지 않은 구도가 송출에 나간다.
        // 콘솔의 카메라 칸은 켜진 채다(CutsLocked가 아니다). 세션이 끝나면 무대는 다시 경계에서 컷한다.
        [UnityTest]
        public IEnumerator Attach_Director_StageDoesNotCutAtAClipBoundary()
        {
            var go = new GameObject("RoleSessionTest boundary stage");
            _objects.Add(go);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            if (StageLayout.Avatars.Any(a => !System.IO.File.Exists(System.IO.Path.Combine(stage.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
            var session = RoleSession.Attach(stage, new RoleSessionRequest(SessionRole.Director, "attach-test", "test"));
            session.enabled = false; // Start가 Photon에 붙지 않게
            Assert.That(stage.BoundaryCuts, Is.False, "a person holds the cuts on the director's stage");
            Assert.That(stage.CutsLocked, Is.False, "the director's console still cuts");
            yield return stage.Build();
            Assert.That(stage.Status, Is.EqualTo(StageStatus.Ready));

            // 원격 입력에는 패킷이 없다. 리타기터에 바로 넣어 2.7 m 뛰는 두 자세를 차례로 입힌다.
            MotionFrame Standing(Vector3 hips)
            {
                var f = new MotionFrame { SourceId = "remote", HipsPosition = hips };
                for (var i = 0; i < MotionFrame.BoneCount; i++) f.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                return f;
            }
            var late = stage.Rig.LateStep;
            var shot = stage.Director.CurrentShot;
            for (var i = 0; i < 5; i++)
            {
                stage.Retargeter.Apply(Standing(new Vector3(1.2f, 0.86f, -0.6f)));
                yield return null;
            }
            stage.Retargeter.Apply(Standing(new Vector3(-1.1f, 0.86f, 0.8f)));
            yield return null;
            Assert.That(late.BoundaryCount, Is.EqualTo(1), "the jump is seen and the foot lock restarts");
            Assert.That(late.BoundaryCutCount, Is.Zero);
            Assert.That(stage.Director.CurrentShot, Is.EqualTo(shot), "no shot nobody chose");

            Object.Destroy(session);
            yield return null;
            Assert.That(stage.BoundaryCuts, Is.True, "without the director role the stage cuts at boundaries again");
        }

        // 오퍼레이터는 무대의 입력을 그대로 둔다.
        [UnityTest]
        public IEnumerator Attach_Operator_KeepsTheStageInput()
        {
            var go = new GameObject("RoleSessionTest operator stage");
            _objects.Add(go);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var before = stage.MotionSource;
            var session = RoleSession.Attach(stage, new RoleSessionRequest(SessionRole.Operator, "attach-test", "test"));
            session.enabled = false;
            yield return null;
            Assert.That(stage.MotionSource, Is.SameAs(before));
            Assert.That(session.Retargeter, Is.SameAs(stage.Retargeter));
            Assert.That(session.RemoteInput, Is.Null);
            Assert.That(stage.MotionIsRemote, Is.False, "the operator console keeps its fault section and reopen hint");
            Assert.That(stage.BoundaryCuts, Is.True, "the operator's stage cuts at boundaries unless the director holds the cuts");
        }
    }
}
