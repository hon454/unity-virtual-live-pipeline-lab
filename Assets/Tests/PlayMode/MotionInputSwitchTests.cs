using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Mvn;
using VirtualLive.Input.Vmc;
using VirtualLive.Input.Webcam;
using VirtualLive.Output;
using VirtualLive.Stage;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // Play 중에 입력 바꾸기(#182): 콘솔의 입력 버튼이 입력 고르기의 Switch를 부른다. 새 입력을 열어 무대에 넣고
    // 이전 입력을 닫는다. 열지 못하는 포트면 이전 입력을 그대로 둔다. 입력 칸과 결함 칸이 새 입력을 따라가고,
    // 바꾼 뒤의 틱은 할당하지 않는다. 테스트는 송신기의 기본 포트(39600, 39601)를 쓰지 않는다.
    public sealed class MotionInputSwitchTests
    {
        const float ReceiveTimeout = 2f;

        readonly List<GameObject> _objects = new List<GameObject>();
        string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "vl-input-switch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        sealed class Rig
        {
            public StageBootstrap Stage;
            public MotionInputSelector Selector;
            public OperatorConsole Console;
            public SourceSection Source => Console.GetSection<SourceSection>();
            public FaultSection Faults => Console.GetSection<FaultSection>();
        }

        // 실행기가 mvn과 vmc를 띄운 것처럼 요청 파일을 쓰고(포트와 결함 제어 포트는 모두 비어 있는 포트),
        // 무대(Build하지 않음), 입력 고르기, 콘솔을 붙인다. 첫 입력은 mvn이다.
        IEnumerator CreateLaunched(Action<Rig> done, string extra = "")
        {
            var mvn = PlayModeTestSupport.FreeUdpPort();
            var mvnControl = PlayModeTestSupport.FreeUdpPort();
            var vmc = PlayModeTestSupport.FreeUdpPort();
            var json = $"{{\"input\": \"mvn\", \"port\": {mvn}, \"controlPort\": {mvnControl}, " +
                       $"\"inputs\": [{{\"input\": \"mvn\", \"port\": {mvn}, \"controlPort\": {mvnControl}}}, " +
                       $"{{\"input\": \"vmc\", \"port\": {vmc}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}}}" +
                       extra + "]}";
            var path = Path.Combine(_dir, MotionInputSelector.RequestFileName);
            File.WriteAllText(path, json);

            var go = new GameObject("switch-stage");
            _objects.Add(go);
            go.SetActive(false);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            var console = PlayModeTestSupport.AddConsole(go);
            yield return null; // Start: 결함 칸이 요청 파일의 포트로 간다
            console.Tick(null);
            done(new Rig { Stage = stage, Selector = selector, Console = console });
        }

        static void AssertLiveInput(SourceSection section, string live)
        {
            foreach (var input in MotionInputSelector.Inputs)
                Assert.That(section.InputButtonOf(input.Name).ClassListContains(SourceSection.LiveClass),
                    Is.EqualTo(input.Name == live), $"{input.Name} button live highlight (live is {live})");
        }

        static string PortRow(SourceSection section)
        {
            var text = new List<string>();
            section.Root.Query<Label>().ForEach(l => text.Add(l.text));
            return text.Find(t => t.StartsWith("UDP ", StringComparison.Ordinal));
        }

        static byte[] VmcDatagram()
        {
            var osc = new OscWriter();
            osc.BeginBundle();
            osc.BeginMessage("/VMC/Ext/Bone/Pos", "sfffffff");
            osc.String("Hips");
            foreach (var v in new[] { 0f, 1f, 0f, 0f, 0f, 0f, 1f }) osc.Float(v);
            osc.EndMessage();
            osc.EndBundle();
            return osc.ToArray();
        }

        [Test]
        public void Request_ListsLaunchedInputs_WithTheirPortsAndControlPorts()
        {
            Rig rig = null;
            var e = CreateLaunched(r => rig = r);
            while (e.MoveNext()) { }

            Assert.That(rig.Selector.WasLaunched("mvn"), Is.True);
            Assert.That(rig.Selector.WasLaunched("vmc"), Is.True);
            Assert.That(rig.Selector.WasLaunched("bvh"), Is.False);
            Assert.That(rig.Selector.PortOf("vmc"), Is.Not.EqualTo(VmcUdpMotionSource.DefaultPort));
            Assert.That(rig.Selector.PortOf("bvh"), Is.EqualTo(BvhUdpMotionSource.DefaultPort), "not launched: its default");
            Assert.That(rig.Selector.ControlPortOf("vmc"), Is.GreaterThan(0));
            Assert.That(rig.Selector.ControlPortOf("webcam"), Is.EqualTo(0), "a tracker has no fault control");
            Assert.That(rig.Selector.ControlPortOf("bvh"), Is.EqualTo(0), "the launcher started no bvh sender");
            Assert.That(rig.Selector.PortOf("kinect"), Is.EqualTo(-1));
        }

        // 두 루프백 입력 사이를 바꾼다: 무대의 소스, 입력 칸의 ID·포트·상태, 강조, 결함 칸의 포트가 새 입력을 따르고
        // 이전 입력은 닫혀 포트가 풀린다. 다시 돌아와도 같다.
        [UnityTest]
        public IEnumerator Switch_BetweenTwoLoopbackInputs_FollowsTheNewInputAndClosesTheOld()
        {
            Rig rig = null;
            yield return CreateLaunched(r => rig = r);
            var mvn = rig.Stage.MotionSource;
            Assert.That(mvn, Is.InstanceOf<MvnUdpMotionSource>());
            Assert.That(rig.Selector.CurrentInput, Is.EqualTo("mvn"));
            AssertLiveInput(rig.Source, "mvn");
            Assert.That(rig.Faults.ControlPort, Is.EqualTo(rig.Selector.ControlPortOf("mvn")));
            var mvnPort = rig.Selector.PortOf("mvn");

            Assert.That(rig.Selector.Switch("vmc"), Is.True);
            rig.Console.Tick(null);

            var vmc = rig.Stage.MotionSource;
            Assert.That(vmc, Is.InstanceOf<VmcUdpMotionSource>());
            Assert.That(vmc, Is.SameAs(rig.Selector.OwnedSource));
            Assert.That(((VmcUdpMotionSource)vmc).Port, Is.EqualTo(rig.Selector.PortOf("vmc")));
            Assert.That(mvn.Status, Is.EqualTo(MotionSourceStatus.Stopped), "the old input is closed");
            using (new UdpClient(new IPEndPoint(IPAddress.Loopback, mvnPort))) { } // 이전 포트가 풀렸다
            Assert.That(rig.Selector.ActiveInput, Is.EqualTo("vmc"));
            Assert.That(rig.Selector.ActivePort, Is.EqualTo(rig.Selector.PortOf("vmc")));
            AssertLiveInput(rig.Source, "vmc");
            Assert.That(PortRow(rig.Source), Is.EqualTo("UDP " + rig.Selector.PortOf("vmc")));
            Assert.That(rig.Source.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));
            Assert.That(rig.Faults.ControlPort, Is.EqualTo(rig.Selector.ControlPortOf("vmc")));

            // 새 입력이 받으면 상태가 받는 중으로 바뀐다
            var datagram = VmcDatagram();
            using (var sender = new UdpClient(AddressFamily.InterNetwork))
            {
                var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
                while (Time.realtimeSinceStartup < deadline &&
                       rig.Source.StatusLabel != SourceSection.TextOf(MotionSourceStatus.Receiving))
                {
                    sender.Send(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, rig.Selector.PortOf("vmc")));
                    yield return null;
                    rig.Console.Tick(null);
                }
            }
            Assert.That(rig.Source.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));

            // 돌아가기: 새 mvn 소스를 열고 vmc를 닫는다
            Assert.That(rig.Selector.Switch("mvn"), Is.True);
            rig.Console.Tick(null);
            Assert.That(rig.Stage.MotionSource, Is.InstanceOf<MvnUdpMotionSource>());
            Assert.That(rig.Stage.MotionSource, Is.Not.SameAs(mvn));
            Assert.That(vmc.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            AssertLiveInput(rig.Source, "mvn");
            Assert.That(rig.Faults.ControlPort, Is.EqualTo(rig.Selector.ControlPortOf("mvn")));
        }

        // 새 입력의 포트를 열지 못하면 경고만 찍고 이전 입력을 그대로 둔다(불변식 5).
        [UnityTest]
        public IEnumerator Switch_ToTakenPort_KeepsThePreviousInput()
        {
            Rig rig = null;
            yield return CreateLaunched(r => rig = r);
            var mvn = rig.Stage.MotionSource;
            var faultPort = rig.Faults.ControlPort;
            using var blocker = new PlayModeTestSupport.PortBlocker();

            LogAssert.Expect(LogType.Warning, new Regex(@"\[Input\] cannot open vmc on UDP " + blocker.Port));
            Assert.That(rig.Selector.Switch("vmc", blocker.Port), Is.False);
            rig.Console.Tick(null);

            Assert.That(rig.Stage.MotionSource, Is.SameAs(mvn));
            Assert.That(rig.Selector.OwnedSource, Is.SameAs(mvn));
            Assert.That(mvn.Status, Is.Not.EqualTo(MotionSourceStatus.Stopped), "the previous input stays open");
            Assert.That(rig.Selector.ActiveInput, Is.EqualTo("mvn"));
            Assert.That(rig.Faults.ControlPort, Is.EqualTo(faultPort));
            AssertLiveInput(rig.Source, "mvn");

            LogAssert.Expect(LogType.Warning, new Regex(@"\[Input\] unknown motion input 'kinect'"));
            Assert.That(rig.Selector.Switch("kinect"), Is.False);
            Assert.That(rig.Stage.MotionSource, Is.SameAs(mvn));
        }

        // 콘솔의 입력 버튼: 누르면 바꾸고, 열지 못하면 그렇다고 적는다.
        [UnityTest]
        public IEnumerator Buttons_SwitchInput_AndSayWhenThePortIsTaken()
        {
            Rig rig = null;
            yield return CreateLaunched(r => rig = r);
            foreach (var input in MotionInputSelector.Inputs)
                Assert.That(rig.Source.InputButtonOf(input.Name).enabledSelf, Is.True, input.Name);

            Click(rig.Source.InputButtonOf("vmc"));
            yield return null;
            rig.Console.Tick(null);
            Assert.That(rig.Stage.MotionSource, Is.InstanceOf<VmcUdpMotionSource>());
            AssertLiveInput(rig.Source, "vmc");
            Assert.That(rig.Source.SwitchHintLabel, Is.Null);
            // 입력 버튼으로 고른 입력은 "무대 밖에서 넣은 입력"이 아니다(#183에서 고친 안내).
            Assert.That(rig.Source.ReopenHintLabel, Is.EqualTo(SourceSection.SelectedHintText));

            // mvn의 포트를 막고 mvn 버튼: 이전 입력(vmc)을 그대로 두고 칸에 적는다
            using var blocker = new UdpClient(new IPEndPoint(IPAddress.Loopback, rig.Selector.PortOf("mvn")));
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Input\] cannot open mvn"));
            Click(rig.Source.InputButtonOf("mvn"));
            yield return null;
            rig.Console.Tick(null);
            Assert.That(rig.Stage.MotionSource, Is.InstanceOf<VmcUdpMotionSource>());
            AssertLiveInput(rig.Source, "vmc");
            Assert.That(rig.Source.SwitchHintLabel, Is.EqualTo(SourceSection.SwitchFailedText));
        }

        static void Click(Button button)
        {
            Assert.That(button.enabledInHierarchy, Is.True, $"{button.name} is disabled");
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }

        // 웹캠으로 바꾸면 결함 칸은 "결함 제어 없음", 실행기가 띄우지 않은 송신기 입력은 기다리는 중이고
        // 결함 칸은 띄우지 않았다고 보인다.
        [UnityTest]
        public IEnumerator Switch_ToWebcamOrNotLaunchedInput_FaultSectionFollows()
        {
            Rig rig = null;
            var webcam = PlayModeTestSupport.FreeUdpPort();
            yield return CreateLaunched(r => rig = r, $", {{\"input\": \"webcam\", \"port\": {webcam}, \"controlPort\": 0}}");

            Assert.That(rig.Selector.Switch("webcam"), Is.True);
            rig.Console.Tick(null);
            Assert.That(rig.Stage.MotionSource, Is.InstanceOf<WebcamUdpMotionSource>());
            Assert.That(rig.Faults.HasFaultControl, Is.False);
            Assert.That(rig.Faults.Control, Is.Null);
            Assert.That(rig.Faults.HintLabel, Is.EqualTo(FaultSection.NoFaultControlText));
            AssertLiveInput(rig.Source, "webcam");

            // bvh는 실행기가 띄우지 않았다. 기본 포트(사용자의 송신기)를 피해 비어 있는 포트로 연다
            var bvhPort = PlayModeTestSupport.FreeUdpPort();
            Assert.That(rig.Selector.Switch("bvh", bvhPort), Is.True);
            rig.Console.Tick(null);
            Assert.That(rig.Stage.MotionSource, Is.InstanceOf<BvhUdpMotionSource>());
            Assert.That(rig.Source.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));
            Assert.That(rig.Faults.HasFaultControl, Is.False);
            Assert.That(rig.Faults.HintLabel, Is.EqualTo(FaultSection.NotLaunchedText));
            AssertLiveInput(rig.Source, "bvh");

            // 다시 띄운 송신기 입력으로: 결함 칸이 그 제어 포트에 묻는다
            Assert.That(rig.Selector.Switch("vmc"), Is.True);
            rig.Console.Tick(null);
            Assert.That(rig.Faults.ControlPort, Is.EqualTo(rig.Selector.ControlPortOf("vmc")));
            Assert.That(rig.Faults.Control, Is.Not.Null);
            Assert.That(rig.Faults.HintLabel, Is.Not.EqualTo(FaultSection.NotLaunchedText));
        }

        // 무대 자신의 기본 bvh 입력에서 바꾸기: 무대가 연 입력을 무대가 닫고, 강조가 옮겨 간다.
        [UnityTest]
        public IEnumerator Switch_FromStageDefaultBvh_StageClosesItsOwnInput()
        {
            var bvhPort = PlayModeTestSupport.FreeUdpPort();
            var vmcPort = PlayModeTestSupport.FreeUdpPort();
            var path = Path.Combine(_dir, MotionInputSelector.RequestFileName);
            File.WriteAllText(path, $"{{\"input\": \"bvh\", \"port\": {bvhPort}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}, " +
                                    $"\"inputs\": [{{\"input\": \"vmc\", \"port\": {vmcPort}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}}}]}}");
            var go = new GameObject("switch-default");
            _objects.Add(go);
            go.SetActive(false);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            var console = PlayModeTestSupport.AddConsole(go);
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(stage);
            yield return stage.Build();
            console.Tick(null);

            var own = stage.MotionSource;
            Assert.That(own, Is.InstanceOf<BvhUdpMotionSource>());
            Assert.That(stage.CanReopenMotion, Is.True);
            Assert.That(selector.CurrentInput, Is.EqualTo("bvh"));
            AssertLiveInput(console.GetSection<SourceSection>(), "bvh");

            Assert.That(selector.Switch("vmc"), Is.True);
            console.Tick(null);
            Assert.That(stage.MotionSource, Is.InstanceOf<VmcUdpMotionSource>());
            Assert.That(own.Status, Is.EqualTo(MotionSourceStatus.Stopped), "the stage closed its own input");
            Assert.That(stage.CanReopenMotion, Is.False);
            AssertLiveInput(console.GetSection<SourceSection>(), "vmc");

            // bvh로 돌아오면 입력 고르기가 연 bvh 소스다(무대의 기본 포트)
            Assert.That(selector.Switch("bvh"), Is.True);
            console.Tick(null);
            Assert.That(stage.MotionSource, Is.InstanceOf<BvhUdpMotionSource>());
            Assert.That(((BvhUdpMotionSource)stage.MotionSource).Port, Is.EqualTo(bvhPort));
            Assert.That(stage.MotionSource, Is.SameAs(selector.OwnedSource));
            AssertLiveInput(console.GetSection<SourceSection>(), "bvh");
        }

        // 바꾼 뒤 처음 그리는 틱과 그 뒤 틱이 할당하지 않는다. 바꾸기 자체(소켓 열기)는 버튼 이벤트에서 한 번 한다.
        // 콘솔 코드는 처음 바꿀 때부터 관리 힙에 할당하지 않는다(바이트 0). UI Toolkit은 클래스 목록을 처음 바꿀 때
        // 안쪽 목록을 늘리며 GC.Alloc 표본을 남기므로, 표본 검사(Is.Not.AllocatingGCMemory)는 한 바퀴 바꿔 본 뒤에 한다.
        [UnityTest]
        public IEnumerator Tick_OnAndAfterSwitch_DoesNotAllocate()
        {
            Rig rig = null;
            yield return CreateLaunched(r => rig = r);
            rig.Console.Tick(null);
            rig.Console.Tick(null);

            foreach (var name in new[] { "vmc", "mvn" }) // 처음 바꾸기: 관리 힙 바이트
            {
                Assert.That(rig.Selector.Switch(name), Is.True, name);
                var before = GC.GetAllocatedBytesForCurrentThread();
                rig.Console.Tick(null);
                rig.Console.Tick(null);
                Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0), $"managed bytes on switching to {name}");
                AssertLiveInput(rig.Source, name);
                yield return null;
            }

            foreach (var name in new[] { "vmc", "mvn", "vmc" })
            {
                Assert.That(rig.Selector.Switch(name), Is.True, name);
                Assert.That(() => rig.Console.Tick(null), Is.Not.AllocatingGCMemory(), $"the tick that shows {name}");
                Assert.That(() => rig.Console.Tick(null), Is.Not.AllocatingGCMemory(), $"the tick after {name}");
                AssertLiveInput(rig.Source, name);
                Assert.That(PortRow(rig.Source), Is.EqualTo("UDP " + rig.Selector.PortOf(name)));
                yield return null;
            }
        }

        // 기록: 무대의 bvh 입력(녹화 고정값을 받는 중)에서 콘솔 버튼으로 vmc로 바꾼 순간. vmc 송신기는 띄우지 않아
        // 기다리는 중이고, 아바타는 마지막 자세를 지킨다(#181). 무대 카메라 위에 콘솔을 그린 1280x720 두 장.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ConsoleSwitch_RendersBeforeAndAfter()
        {
            var bvhPort = PlayModeTestSupport.FreeUdpPort();
            var path = Path.Combine(_dir, MotionInputSelector.RequestFileName);
            File.WriteAllText(path, $"{{\"input\": \"bvh\", \"port\": {bvhPort}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}, " +
                                    $"\"inputs\": [{{\"input\": \"bvh\", \"port\": {bvhPort}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}}}, " +
                                    $"{{\"input\": \"vmc\", \"port\": {PlayModeTestSupport.FreeUdpPort()}, \"controlPort\": {PlayModeTestSupport.FreeUdpPort()}}}]}}");
            var go = new GameObject("switch-evidence");
            _objects.Add(go);
            go.SetActive(false);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(stage);
            var console = PlayModeTestSupport.AddConsole(go);
            var output = go.AddComponent<StageOutput>();
            output.ServerName = "VirtualLive Switch Evidence";
            yield return stage.Build();
            Assert.That(stage.Status, Is.EqualTo(StageStatus.Ready));
            using var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, bvhPort);

            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            var camera = stage.Director.OutputCamera;
            var until = Time.realtimeSinceStartup + 2f;
            while (output.Overlay == null && Time.realtimeSinceStartup < until) yield return null;
            camera.targetTexture = rt;
            foreach (var panel in new[] { output.Overlay.PanelSettings, console.PanelSettings })
            {
                panel.targetTexture = rt;
                panel.clearColor = false;
            }
            yield return PlayModeTestSupport.WaitForShaders(() => camera.Render());

            var panelsRendered = true;
            IEnumerator RenderFor(float seconds)
            {
                var end = Time.realtimeSinceStartup + seconds;
                while (Time.realtimeSinceStartup < end)
                {
                    yield return null;
                    camera.Render();
                    if (Application.isBatchMode) panelsRendered &= PlayModeTestSupport.RenderOffscreenPanels();
                }
            }

            const string outDir = "Logs/console-switch";
            Directory.CreateDirectory(outDir);
            yield return RenderFor(3f);
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");
            var source = console.GetSection<SourceSection>();
            Assert.That(source.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
            AssertLiveInput(source, "bvh");
            SaveRt(rt, Path.Combine(outDir, "before-bvh.png"));

            Click(source.InputButtonOf("vmc"));
            yield return RenderFor(0.5f);
            AssertLiveInput(source, "vmc");
            Assert.That(source.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));
            SaveRt(rt, Path.Combine(outDir, "after-vmc.png"));
            camera.targetTexture = null;
            Object.Destroy(rt);
        }

        static void SaveRt(RenderTexture rt, string path)
        {
            var tex = PlayModeTestSupport.ReadTexture(rt);
            PlayModeTestSupport.SavePng(tex, path);
            Object.Destroy(tex);
            Debug.Log($"[SwitchEvidence] {path}");
        }
    }
}
