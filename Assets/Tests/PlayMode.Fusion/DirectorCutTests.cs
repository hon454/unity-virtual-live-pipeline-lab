using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Unity.Cinemachine;
using UnityEngine.UIElements;
using Fusion;
using Fusion.Photon.Realtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Network;
using VirtualLive.Network.Roles;
using VirtualLive.Output;
using VirtualLive.Stage;
using Assert = NUnit.Framework.Assert;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 디렉터 컷(#187): 한 프로세스에 무대 둘(아바타 포함)과 러너 둘(디렉터, 오퍼레이터)을 Shared 모드로 붙인다.
    // 디렉터가 먼저 들어와 컷한 뒤 오퍼레이터가 들어온다(늦게 들어온 클라이언트). 디렉터의 컷이 오퍼레이터 무대의
    // 구도가 되고, 디렉터가 있는 동안 오퍼레이터 콘솔의 카메라 칸이 잠기며, 디렉터가 나가면 1초 안에 풀린다.
    // 컷 지연(디렉터 Cut → 오퍼레이터 송출 카메라 렌더)을 잰다. App ID나 아바타가 없으면 건너뛴다.
    public sealed class DirectorCutTests
    {
        const float JoinTimeout = 30f;
        const float CutTimeout = 5f;
        const int TimedCuts = 12;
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
        readonly List<IDisposable> _disposables = new List<IDisposable>();
        readonly List<Object> _destroyLater = new List<Object>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var go in _objects)
                if (go != null) Object.Destroy(go);
            _objects.Clear();
            var deadline = Time.realtimeSinceStartup + 10f;
            while (Object.FindObjectsByType<NetworkRunner>(FindObjectsSortMode.None).Length > 0 && Time.realtimeSinceStartup < deadline)
                yield return null;
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
            foreach (var o in _destroyLater) if (o != null) Object.Destroy(o);
            _destroyLater.Clear();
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

        // batch 모드에는 그릴 창이 없어 카메라가 그려지지 않는다(t4가 오지 않는다). 작은 RenderTexture에 무대의
        // 카메라 갱신(StageLateUpdate)과 송출(12000) 뒤에 그린다(StageOrderTests와 같다).
        [DefaultExecutionOrder(13000)]
        sealed class RenderInBatchMode : MonoBehaviour
        {
            public Camera Camera;

            void LateUpdate()
            {
                if (Application.isBatchMode && Camera != null) Camera.Render();
            }
        }

        static int FreeUdpPort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint).Port;
        }

        // 무대(아바타 둘)와 콘솔. 입력은 비어 있는 포트의 BVH 입력이라 송신기 포트(39600)를 쓰지 않는다.
        // 한 프로세스에 무대가 둘이라 두 브레인이 모든 구도 카메라를 본다(우선순위가 같으면 나중 것이 이긴다).
        // 무대마다 출력 채널을 나눠 각 브레인이 제 무대의 카메라만 보게 한다. 두 프로세스로 돌 때는 필요 없다.
        IEnumerator BuildStage(string name, OutputChannels channel, Action<StageBootstrap, OperatorConsole> done)
        {
            var host = new GameObject(name);
            _objects.Add(host);
            var stage = host.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            if (StageLayout.Avatars.Any(a => !System.IO.File.Exists(System.IO.Path.Combine(stage.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            stage.MotionSource = source;
            var console = host.AddComponent<OperatorConsole>();
            console.GetSection<FaultSection>().ControlPort = FreeUdpPort(); // 송신기의 결함 제어 포트(39601)를 쓰지 않는다
            yield return stage.Build();
            Assert.That(stage.Status, Is.EqualTo(StageStatus.Ready));
            if (Application.isBatchMode)
            {
                var target = new RenderTexture(320, 180, 24, RenderTextureFormat.ARGB32);
                _destroyLater.Add(target);
                stage.Director.OutputCamera.targetTexture = target;
            }
            host.AddComponent<RenderInBatchMode>().Camera = stage.Director.OutputCamera;
            stage.Director.Brain.ChannelMask = channel;
            foreach (var camera in stage.Director.Shots.Values) camera.OutputChannel = channel;
            yield return null;
            Assert.That(stage.Director.IsOnAir(stage.Director.CurrentShot), Is.True, $"{name} shows its own shot");
            done(stage, console);
        }

        static IEnumerator WaitUntil(Func<bool> condition, float timeout)
        {
            var deadline = Time.realtimeSinceStartup + timeout;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        }

        [UnityTest]
        public IEnumerator DirectorCuts_ReachTheOperatorsStage_AndTheOperatorCutsAgainWhenTheDirectorLeaves()
        {
            RequireAppId();
            var config = MultiplePeerConfig();
            for (var i = 0; i < 2; i++) LogAssert.Expect(UnityEngine.LogType.Error, new Regex("PeerModes.Multiple requires a scene"));
            var sessionName = "DirectorCutTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            StageBootstrap dirStage = null, opStage = null;
            OperatorConsole dirConsole = null, opConsole = null;
            yield return BuildStage("DirectorCutTest director", OutputChannels.Channel01, (s, c) => (dirStage, dirConsole) = (s, c));
            yield return BuildStage("DirectorCutTest operator", OutputChannels.Channel02, (s, c) => (opStage, opConsole) = (s, c));

            // 디렉터가 먼저 들어와 혼자 있는 동안 LowAngle로 컷한다.
            var director = RoleSession.Attach(dirStage, new RoleSessionRequest(SessionRole.Director, sessionName, "test"));
            director.Config = config;
            yield return WaitUntil(() => director.State != RoleSessionState.Idle && director.State != RoleSessionState.Starting, JoinTimeout);
            Assert.That(director.State, Is.EqualTo(RoleSessionState.Running), $"director: {director.EndReason}");
            Assert.That(dirStage.Director.Cut(StageShot.LowAngle), Is.True);
            Assert.That(director.CutBeacon.Shot, Is.EqualTo((int)StageShot.LowAngle));
            Assert.That(dirStage.CutsLocked, Is.False, "the director's own console cuts");
            var dirBox = director.Overlay;
            Assert.That(dirBox, Is.Not.Null, "the director's screen shows the role session");
            Assert.That(dirBox.RoleText, Is.EqualTo(RoleOverlay.DirectorText));

            // 오퍼레이터가 늦게 들어온다: 디렉터의 지금 구도를 받고 콘솔의 카메라 칸이 잠긴다.
            var op = RoleSession.Attach(opStage, new RoleSessionRequest(SessionRole.Operator, sessionName, "test"));
            op.Config = config;
            var opCamera = opConsole.GetSection<CameraSection>();
            Assert.That(opStage.Director.CurrentShot, Is.EqualTo(StageLayout.FirstShot));
            yield return WaitUntil(() => op.State == RoleSessionState.Running && opStage.CutsLocked &&
                                         opStage.Director.CurrentShot == StageShot.LowAngle, JoinTimeout);
            Assert.That(op.State, Is.EqualTo(RoleSessionState.Running), $"operator: {op.EndReason}");
            Assert.That(opStage.CutsLocked, Is.True, "the director holds the cuts");
            Assert.That(opStage.Director.CurrentShot, Is.EqualTo(StageShot.LowAngle), "the late joiner gets the live shot");
            Assert.That(op.CutLatencyCount, Is.Zero, "the shot live before joining is not a timed cut");
            yield return null;
            Assert.That(opCamera.Locked, Is.True);
            foreach (var shot in CameraSection.Shots)
                Assert.That(opCamera.ButtonOf(shot).enabledSelf, Is.False, $"operator {shot} button is off");
            Assert.That(opCamera.CaptionText, Is.EqualTo(CameraSection.LockedCaption));
            Assert.That(opCamera.Cut(StageShot.Wide), Is.False, "the operator's console does not cut");
            var opBox = op.Overlay;
            Assert.That(opBox.RoleText, Is.EqualTo(RoleOverlay.OperatorText));
            Assert.That(opBox.CutsText, Is.EqualTo(RoleOverlay.CutsByDirector));
            yield return WaitUntil(() => director.OtherPlayers > 0, JoinTimeout);
            yield return null;
            Assert.That(dirBox.StateText, Is.EqualTo(RoleOverlay.TextOf(RoleSessionState.Running)));
            Assert.That(dirBox.OthersText, Is.EqualTo(RoleOverlay.CountText(1)));

            // 디렉터가 컷할 때마다 오퍼레이터 무대가 같은 구도가 되고, 그 구도가 송출 카메라에 처음 그려질 때까지를 잰다.
            var order = new[] { StageShot.TwoShot, StageShot.Wide, StageShot.LowAngle };
            var latencies = new List<double>();
            for (var i = 0; i < TimedCuts; i++)
            {
                var shot = order[i % order.Length];
                var count = op.CutLatencyCount;
                Assert.That(dirStage.Director.Cut(shot), Is.True);
                yield return WaitUntil(() => op.CutLatencyCount > count, CutTimeout);
                Assert.That(op.CutLatencyCount, Is.EqualTo(count + 1), $"cut {i} to {shot} reached the operator's output camera " +
                    $"(operator shot {opStage.Director.CurrentShot}, on air {opStage.Director.IsOnAir(shot)}, lock {op.CutLock.Locked} " +
                    $"shot {op.CutLock.Shot} seq {op.CutLock.Sequence} received {op.CutLock.Received}; director seq {director.CutBeacon.Sequence} " +
                    $"sent {director.CutsSent} not sent {director.CutsNotSent})");
                Assert.That(opStage.Director.CurrentShot, Is.EqualTo(shot));
                Assert.That(opStage.Director.IsOnAir(shot), Is.True);
                latencies.Add(op.CutLatency);
                // 컷 사이를 사람의 컷처럼 띄운다(알림이 사이에 끼게).
                var until = Time.realtimeSinceStartup + 0.3f + 0.05f * (i % 4);
                while (Time.realtimeSinceStartup < until) yield return null;
            }
            latencies.Sort();
            var median = latencies[latencies.Count / 2];
            Debug.Log($"[DirectorCutTests] {latencies.Count} cuts, director Cut → operator t4: mean {latencies.Average() * 1000:F1} ms, " +
                      $"median {median * 1000:F1} ms, min {latencies[0] * 1000:F1} ms, max {latencies[latencies.Count - 1] * 1000:F1} ms; " +
                      $"cut RPCs sent {director.CutsSent}, not sent {director.CutsNotSent}, " +
                      $"last payload {director.LastCutSend.PayloadSize} B ({director.LastCutSend.SendMessageResult}), " +
                      $"operator received {op.CutLock.Received}");
            Assert.That(RoleSession.WasSent(director.LastCutSend.SendMessageResult), Is.True, $"{director.LastCutSend}");
            Assert.That(op.CutLatencyMax, Is.LessThan(1.0), "a cut shows on the operator's output within a second");

            // 컷 명령 RPC 한 번을 보내는 호출의 할당(알림은 0.5초마다라 프레임마다는 아니다). 받는 쪽은 러너 Update 안이라 따로 재지 않는다.
            var command = new CutCommand { Shot = (int)dirStage.Director.CurrentShot, Sequence = director.CutBeacon.Sequence, CutTime = director.CutBeacon.CutTime };
            CutRelay.RpcCut(director.Runner, command);
            // Fusion SDK가 RPC를 만들 때 SDK 안에서 GC.Alloc 표본을 남긴다(#267, RoleSessionTests 참고). 그 위로 늘지 않는지만 지킨다.
            var cutSamples = GcAllocSamples(() =>
            {
                for (var i = 0; i < 10; i++) CutRelay.RpcCut(director.Runner, command);
            });
            Debug.Log($"[DirectorCutTests] 10 RpcCut calls left {cutSamples} GC.Alloc samples");
            Assert.That(cutSamples, Is.LessThanOrEqualTo(10 * FusionRpcAllocSamples), "sending a cut RPC allocates no more than Fusion itself");

            // 모르는 구도 값: 예외 없이 버리고 구도와 잠금은 그대로다.
            var before = opStage.Director.CurrentShot;
            CutRelay.RpcCut(director.Runner, new CutCommand { Shot = 99, Sequence = 9999, CutTime = MotionClock.Seconds });
            yield return WaitUntil(() => op.UnknownShots > 0, CutTimeout);
            Assert.That(op.UnknownShots, Is.EqualTo(1), "the unknown shot arrived and was ignored");
            Assert.That(opStage.Director.CurrentShot, Is.EqualTo(before));
            Assert.That(opStage.CutsLocked, Is.True);

            // 잠긴 동안 오퍼레이터 콘솔의 틱과 두 역할 세션 상자의 갱신은 할당하지 않는다.
            opConsole.Tick(null);
            opBox.Refresh();
            Assert.That(() => opConsole.Tick(null), AllocIs.Not.AllocatingGCMemory(), "a locked operator console tick");
            Assert.That(() => dirConsole.Tick(null), AllocIs.Not.AllocatingGCMemory(), "a director console tick");
            Assert.That(() => opBox.Refresh(), AllocIs.Not.AllocatingGCMemory(), "the operator's role session box");
            Assert.That(() => dirBox.Refresh(), AllocIs.Not.AllocatingGCMemory(), "the director's role session box");
            Assert.That(opBox.AverageText, Is.Not.EqualTo(CleanupSection.NoValue), "the operator shows the cut latency");

            // 디렉터가 나간다: 1초 안에 오퍼레이터가 다시 컷할 수 있다.
            var left = Time.realtimeSinceStartup;
            Object.Destroy(director);
            yield return WaitUntil(() => !opStage.CutsLocked, JoinTimeout);
            var released = Time.realtimeSinceStartup - left;
            yield return null;
            Debug.Log($"[DirectorCutTests] director left: operator cuts unlocked after {released:F2} s");
            Assert.That(opStage.CutsLocked, Is.False);
            Assert.That(released, Is.LessThan(1.0f), "the operator takes the cuts back within a second");
            Assert.That(op.State, Is.EqualTo(RoleSessionState.Running), "the operator stays in the session");
            yield return null;
            Assert.That(opBox.CutsText, Is.EqualTo(RoleOverlay.CutsByOperator));
            Assert.That(opCamera.CaptionText, Is.EqualTo(CameraSection.KeysCaption));
            var other = opStage.Director.CurrentShot == StageShot.Wide ? StageShot.TwoShot : StageShot.Wide;
            Assert.That(opCamera.ButtonOf(other).enabledSelf, Is.True);
            Assert.That(opCamera.Cut(other), Is.True, "the operator cuts again");
            yield return null;
            yield return null;
            Assert.That(opStage.Director.CurrentShot, Is.EqualTo(other), "nobody cuts it back");
        }

        // 오퍼레이터의 입력 대신 쓰는 정한 움직임: 팔을 내리고 상체를 천천히 흔든다(송신기 없이 자세를 흘린다).
        // 입력처럼 30 fps로만 새 프레임을 낸다(batch 모드는 프레임 제한이 없어 매 프레임 내면 Fusion의 보낼 줄이 밀린다).
        sealed class SwaySource : IMotionSource
        {
            readonly double _start = MotionClock.Seconds;
            double _next;
            public string SourceId => "sway";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                var now = MotionClock.Seconds;
                if (now < _next) return false;
                _next = now + 1.0 / 30.0;
                var phase = (float)(now - _start) * 1.5f;
                destination.Clear();
                destination.SourceId = SourceId;
                destination.ReceiveTime = now;
                destination.SourceTime = now;
                destination.HipsPosition = new Vector3(0f, 0.95f, 0f);
                destination.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
                destination.SetBone(HumanBodyBones.Spine, Quaternion.Euler(0f, 0f, 6f * Mathf.Sin(phase)), 1f);
                destination.SetBone(HumanBodyBones.Chest, Quaternion.Euler(0f, 10f * Mathf.Sin(phase * 0.5f), 0f), 1f);
                destination.SetBone(HumanBodyBones.LeftUpperArm, Quaternion.Euler(0f, 0f, 65f), 1f);
                destination.SetBone(HumanBodyBones.RightUpperArm, Quaternion.Euler(0f, 0f, -65f), 1f);
                destination.SetBone(HumanBodyBones.LeftLowerArm, Quaternion.Euler(0f, -25f, 0f), 1f);
                destination.SetBone(HumanBodyBones.RightLowerArm, Quaternion.Euler(0f, 25f, 0f), 1f);
                return true;
            }

            public void Dispose() { }
        }

        // batch 모드에서 화면 패널(UI Toolkit)을 그 targetTexture에 그린다(PlayModeTestSupport.RenderOffscreenPanels와 같다).
        static bool RenderOffscreenPanels()
        {
            var type = typeof(PanelSettings).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var repaint = type?.GetMethod("RepaintPanels", flags, null, new[] { typeof(bool) }, null);
            var render = type?.GetMethod("RenderOffscreenPanels", flags, null, Type.EmptyTypes, null);
            if (repaint == null || render == null) return false;
            repaint.Invoke(null, new object[] { false });
            render.Invoke(null, null);
            return true;
        }

        static void SaveRenderTexture(RenderTexture rt, string path)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log($"[DirectorCutEvidence] {path}");
        }

        // 기록(#187): 같은 세션의 두 클라이언트 화면. 디렉터가 TwoShot으로 컷한 뒤 오퍼레이터의 송출 카메라도 TwoShot이고,
        // 오퍼레이터 콘솔의 카메라 칸은 꺼져 "디렉터가 컷한다"를, 역할 세션 칸은 역할·세션·컷 지연을 보인다. 디렉터
        // 화면에는 역할(디렉터), 세션 상태, 원격 지연(오른쪽 위 지연 표시와 역할 세션 칸)이 보인다. 1280x720 두 장.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_TwoClients_RenderTheirScreens()
        {
            RequireAppId();
            var config = MultiplePeerConfig();
            for (var i = 0; i < 2; i++) LogAssert.Expect(UnityEngine.LogType.Error, new Regex("PeerModes.Multiple requires a scene"));
            var sessionName = "DirectorCutEvidence-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            StageBootstrap dirStage = null, opStage = null;
            OperatorConsole dirConsole = null, opConsole = null;
            yield return BuildStage("DirectorCutEvidence director", OutputChannels.Channel01, (s, c) => (dirStage, dirConsole) = (s, c));
            yield return BuildStage("DirectorCutEvidence operator", OutputChannels.Channel02, (s, c) => (opStage, opConsole) = (s, c));
            var sway = new SwaySource();
            opStage.MotionSource = sway;
            var dirOutput = dirStage.gameObject.AddComponent<StageOutput>();
            dirOutput.ServerName = "VirtualLive Director Evidence";
            var opOutput = opStage.gameObject.AddComponent<StageOutput>();
            opOutput.ServerName = "VirtualLive Operator Evidence";

            var director = RoleSession.Attach(dirStage, new RoleSessionRequest(SessionRole.Director, sessionName, "test"));
            director.Config = config;
            var op = RoleSession.Attach(opStage, new RoleSessionRequest(SessionRole.Operator, sessionName, "test"));
            op.Config = config;
            yield return WaitUntil(() => op.State == RoleSessionState.Running && director.State == RoleSessionState.Running &&
                                         director.OtherPlayers > 0 && opStage.CutsLocked, JoinTimeout);
            Assert.That(opStage.CutsLocked, Is.True, $"operator {op.State} {op.EndReason}, director {director.State} {director.EndReason}");

            // 한 번 컷해 컷 지연이 생기게 하고, TwoShot으로 끝낸다.
            dirStage.Director.Cut(StageShot.LowAngle);
            yield return WaitUntil(() => op.CutLatencyCount > 0, CutTimeout);
            var until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            dirStage.Director.Cut(StageShot.TwoShot);
            yield return WaitUntil(() => op.CutLatencyCount > 1, CutTimeout);
            Assert.That(opStage.Director.CurrentShot, Is.EqualTo(StageShot.TwoShot));

            var shots = new[] { (name: "director", stage: dirStage, console: dirConsole, output: dirOutput),
                                (name: "operator", stage: opStage, console: opConsole, output: opOutput) };
            var targets = new RenderTexture[shots.Length];
            until = Time.realtimeSinceStartup + 2f;
            while ((dirOutput.Overlay == null || opOutput.Overlay == null) && Time.realtimeSinceStartup < until) yield return null;
            for (var i = 0; i < shots.Length; i++)
            {
                var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                _destroyLater.Add(rt);
                targets[i] = rt;
                shots[i].stage.Director.OutputCamera.targetTexture = rt;
                var role = shots[i].name == "director" ? director.Overlay : op.Overlay;
                foreach (var panel in new[] { shots[i].output.Overlay.PanelSettings, shots[i].console.PanelSettings, role.PanelSettings })
                {
                    panel.targetTexture = rt;
                    panel.clearColor = false;
                }
            }
            // 원격 자세가 지연 창을 채우고 셰이더가 컴파일될 때까지 그린다.
            var panelsRendered = true;
            until = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                foreach (var shot in shots) shot.stage.Director.OutputCamera.Render();
                if (Application.isBatchMode) panelsRendered &= RenderOffscreenPanels();
            }
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");
            Assert.That(dirStage.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Receiving), "the director dances to the operator's poses");
            Assert.That(director.Overlay.AverageText, Is.Not.EqualTo(CleanupSection.NoValue), "remote latency on the director");
            for (var i = 0; i < shots.Length; i++)
                SaveRenderTexture(targets[i], Path.Combine("Logs", "director-cut", shots[i].name + ".png"));
            Debug.Log($"[DirectorCutEvidence] cut latency {op.CutLatencyMean * 1000:F1} ms mean over {op.CutLatencyCount}, " +
                      $"operator shot {opStage.Director.CurrentShot}, director shot {dirStage.Director.CurrentShot}");
            foreach (var shot in shots) shot.stage.Director.OutputCamera.targetTexture = null;
        }
    }
}
