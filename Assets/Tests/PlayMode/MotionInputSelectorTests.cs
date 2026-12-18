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
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Mvn;
using VirtualLive.Input.Vmc;
using VirtualLive.Input.Webcam;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 입력 고르기(#154): 실행기의 요청 파일이나 인스펙터 값으로 무대 밖에서 입력을 골라 Build 전에 넣는다.
    // 무대 코드는 MVN·VMC 어댑터를 모른다(불변식 1). 콘솔의 입력 칸은 고른 소스의 ID, 포트, 상태를 보인다.
    public sealed class MotionInputSelectorTests
    {
        const float ReceiveTimeout = 2f;

        readonly List<GameObject> _objects = new List<GameObject>();
        string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "vl-input-selector-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        string WriteRequest(string json)
        {
            var path = Path.Combine(_dir, MotionInputSelector.RequestFileName);
            File.WriteAllText(path, json);
            return path;
        }

        // 꺼 둔 GameObject에 무대와 입력 고르기를 붙이고 값을 넣은 뒤 켠다. 켜질 때 Awake가 고른다.
        (StageBootstrap, MotionInputSelector, OperatorConsole) Create(string requestPath, string input = "bvh",
            int port = 0, bool console = false)
        {
            var go = new GameObject("selector-stage");
            _objects.Add(go);
            go.SetActive(false);
            var stage = go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = requestPath;
            selector.Input = input;
            selector.Port = port;
            go.SetActive(true);
            // 콘솔은 켠 뒤에 붙인다(Awake에서 칸을 만들고 AddConsole이 결함 칸의 포트를 바꾼다).
            var operatorConsole = console ? PlayModeTestSupport.AddConsole(go) : null;
            return (stage, selector, operatorConsole);
        }

        [Test]
        public void Inputs_ListBvhMvnVmcAndWebcamWithTheirDefaultPorts()
        {
            Assert.That(MotionInputSelector.Find("bvh").DefaultPort, Is.EqualTo(39600));
            foreach (var input in MotionInputSelector.Inputs)
                Assert.That(input.Open, Is.Not.Null, $"the selector opens {input.Name} too");
            Assert.That(MotionInputSelector.Find("MVN").DefaultPort, Is.EqualTo(MvnUdpMotionSource.DefaultPort));
            Assert.That(MotionInputSelector.Find("vmc").DefaultPort, Is.EqualTo(VmcUdpMotionSource.DefaultPort));
            Assert.That(MotionInputSelector.Find("webcam").DefaultPort, Is.EqualTo(WebcamUdpMotionSource.DefaultPort));
            Assert.That(MotionInputSelector.Find("kinect"), Is.Null);
        }

        [Test]
        public void NoRequest_InspectorBvh_LeavesStageDefaultOnItsPort()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (stage, selector, _) = Create(Path.Combine(_dir, "none.json"), "bvh", port);

            Assert.That(stage.MotionSource, Is.Null, "the stage opens its own BVH source at Build");
            Assert.That(stage.MotionPort, Is.EqualTo(port));
            Assert.That(stage.OpenDefaultMotion, Is.SameAs(MotionInputSelector.Find("bvh").Open),
                "the stage opens the default input with the selector's opener");
            Assert.That(selector.OwnedSource, Is.Null);
            Assert.That(selector.ActiveInput, Is.EqualTo("bvh"));
            Assert.That(selector.ActivePort, Is.EqualTo(port));
        }

        [Test]
        public void Request_Mvn_PutsMvnSourceIntoStageBeforeBuild()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var path = WriteRequest($"{{\"input\": \"mvn\", \"port\": {port}}}");
            var (stage, selector, _) = Create(path, "bvh");

            Assert.That(stage.MotionSource, Is.InstanceOf<MvnUdpMotionSource>());
            Assert.That(stage.MotionSource, Is.SameAs(selector.OwnedSource));
            Assert.That(stage.MotionSource.SourceId, Is.EqualTo("mvn-recorded"));
            Assert.That(((MvnUdpMotionSource)stage.MotionSource).Port, Is.EqualTo(port));
            Assert.That(stage.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            Assert.That(stage.CanReopenMotion, Is.False, "an input set from outside belongs to the selector");
            Assert.That(selector.ActiveInput, Is.EqualTo("mvn"));
        }

        [Test]
        public void Request_Vmc_PutsVmcSourceIntoStageBeforeBuild()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (stage, selector, _) = Create(WriteRequest($"{{\"input\": \"vmc\", \"port\": {port}}}"), "bvh");

            Assert.That(stage.MotionSource, Is.InstanceOf<VmcUdpMotionSource>());
            Assert.That(stage.MotionSource, Is.SameAs(selector.OwnedSource));
            Assert.That(stage.MotionSource.SourceId, Is.EqualTo(VmcUdpMotionSource.DefaultSourceId));
            Assert.That(((VmcUdpMotionSource)stage.MotionSource).Port, Is.EqualTo(port));
            Assert.That(stage.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            Assert.That(stage.CanReopenMotion, Is.False);
            Assert.That(selector.ActiveInput, Is.EqualTo("vmc"));
        }

        [Test]
        public void Inspector_MvnWithoutPort_UsesItsDefaultPort()
        {
            var (stage, selector, _) = Create(Path.Combine(_dir, "none.json"), "mvn", 0);
            Assert.That(selector.ActivePort, Is.EqualTo(MvnUdpMotionSource.DefaultPort));
            Assert.That(stage.MotionSource, Is.InstanceOf<MvnUdpMotionSource>());
        }

        [Test]
        public void UnknownInput_WarnsAndKeepsStageDefault()
        {
            var path = WriteRequest("{\"input\": \"kinect\", \"port\": 1}");
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Input\] unknown motion input 'kinect'"));
            var (stage, selector, _) = Create(path);

            Assert.That(stage.MotionSource, Is.Null);
            Assert.That(stage.MotionPort, Is.EqualTo(39600));
            Assert.That(stage.OpenDefaultMotion, Is.SameAs(MotionInputSelector.Find("bvh").Open));
            Assert.That(selector.ActiveInput, Is.Null);
        }

        [Test]
        public void BrokenRequest_FallsBackToInspector()
        {
            var path = WriteRequest("not json");
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Input\] cannot read"));
            var (_, selector, _) = Create(path, "bvh", 0);
            Assert.That(selector.ActiveInput, Is.EqualTo("bvh"));
        }

        [Test]
        public void Destroy_DisposesOwnedSource()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (stage, selector, _) = Create(WriteRequest($"{{\"input\": \"mvn\", \"port\": {port}}}"));
            var source = selector.OwnedSource;

            Object.DestroyImmediate(selector);

            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(stage.MotionSource, Is.Null, "the stage no longer reads a disposed source");
            using var again = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)); // 포트가 풀렸다
        }

        // 콘솔의 입력 칸: mvn-recorded, 고른 포트, 상태(기다리는 중 → 받는 중).
        [UnityTest]
        public IEnumerator Console_ShowsMvnSourcePortAndStatus()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (_, _, console) = Create(WriteRequest($"{{\"input\": \"mvn\", \"port\": {port}}}"), console: true);
            yield return null;
            var section = console.GetSection<SourceSection>();
            console.Tick(null);

            var text = new List<string>();
            section.Root.Query<Label>().ForEach(l => text.Add(l.text));
            Assert.That(text, Has.Member("mvn-recorded"));
            Assert.That(text, Has.Member("UDP " + port));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));

            var datagram = File.ReadAllBytes(Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures",
                "mvn_cross_datagram.bytes"));
            using var sender = new UdpClient(AddressFamily.InterNetwork);
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline &&
                   section.StatusLabel != SourceSection.TextOf(MotionSourceStatus.Receiving))
            {
                sender.Send(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, port));
                yield return null;
                console.Tick(null);
            }
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
        }

        // VMC도 같다: 입력 칸이 vmc, 고른 포트, 상태(기다리는 중 → 받는 중)를 보인다.
        [UnityTest]
        public IEnumerator Console_ShowsVmcSourcePortAndStatus()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (_, _, console) = Create(WriteRequest($"{{\"input\": \"vmc\", \"port\": {port}}}"), console: true);
            yield return null;
            var section = console.GetSection<SourceSection>();
            console.Tick(null);

            var text = new List<string>();
            section.Root.Query<Label>().ForEach(l => text.Add(l.text));
            Assert.That(text, Has.Member("vmc"));
            Assert.That(text, Has.Member("UDP " + port));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));

            var osc = new OscWriter();
            osc.BeginBundle();
            osc.BeginMessage("/VMC/Ext/Bone/Pos", "sfffffff");
            osc.String("Hips");
            foreach (var v in new[] { 0f, 1f, 0f, 0f, 0f, 0f, 1f }) osc.Float(v);
            osc.EndMessage();
            osc.EndBundle();
            var datagram = osc.ToArray();
            using var sender = new UdpClient(AddressFamily.InterNetwork);
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline &&
                   section.StatusLabel != SourceSection.TextOf(MotionSourceStatus.Receiving))
            {
                sender.Send(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, port));
                yield return null;
                console.Tick(null);
            }
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
        }

        [Test]
        public void Request_Webcam_PutsWebcamSourceIntoStageBeforeBuild()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (stage, selector, _) = Create(WriteRequest($"{{\"input\": \"webcam\", \"port\": {port}, \"controlPort\": 0}}"));

            Assert.That(stage.MotionSource, Is.InstanceOf<WebcamUdpMotionSource>());
            Assert.That(stage.MotionSource, Is.SameAs(selector.OwnedSource));
            Assert.That(stage.MotionSource.SourceId, Is.EqualTo(WebcamUdpMotionSource.DefaultSourceId));
            Assert.That(((WebcamUdpMotionSource)stage.MotionSource).Port, Is.EqualTo(port));
            Assert.That(selector.ActiveInput, Is.EqualTo("webcam"));
            Assert.That(selector.RequestedControlPort, Is.EqualTo(0));
        }

        // 웹캠도 같다: 입력 칸이 webcam, 고른 포트, 상태(기다리는 중 → 받는 중)를 보인다. 패킷은 추적기 고정값.
        [UnityTest]
        public IEnumerator Console_ShowsWebcamSourcePortAndStatus()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (_, _, console) = Create(WriteRequest($"{{\"input\": \"webcam\", \"port\": {port}}}"), console: true);
            yield return null;
            var section = console.GetSection<SourceSection>();
            console.Tick(null);

            var text = new List<string>();
            section.Root.Query<Label>().ForEach(l => text.Add(l.text));
            Assert.That(text, Has.Member("webcam"));
            Assert.That(text, Has.Member("UDP " + port));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));

            var datagram = File.ReadAllBytes(Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures",
                "webcam_tpose.bytes"));
            using var sender = new UdpClient(AddressFamily.InterNetwork);
            var deadline = Time.realtimeSinceStartup + ReceiveTimeout;
            while (Time.realtimeSinceStartup < deadline &&
                   section.StatusLabel != SourceSection.TextOf(MotionSourceStatus.Receiving))
            {
                sender.Send(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, port));
                yield return null;
                console.Tick(null);
            }
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
        }

        // 요청 파일의 controlPort 0: 이 입력(추적기)에는 결함 제어가 없다. 결함 칸이 묻지 않고 그렇다고 보인다.
        [UnityTest]
        public IEnumerator Request_ControlPortZero_SaysInputHasNoFaultControl()
        {
            var path = WriteRequest($"{{\"input\": \"webcam\", \"port\": {PlayModeTestSupport.FreeUdpPort()}, \"controlPort\": 0}}");
            var go = new GameObject("selector-console");
            _objects.Add(go);
            go.SetActive(false);
            go.AddComponent<StageBootstrap>().BuildOnStart = false;
            go.AddComponent<OperatorConsole>();
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            yield return null; // Start
            var console = go.GetComponent<OperatorConsole>();
            var faults = console.GetSection<FaultSection>();
            console.Tick(null);
            yield return null;
            console.Tick(null);

            Assert.That(selector.RequestedControlPort, Is.EqualTo(0));
            Assert.That(faults.ControlPort, Is.EqualTo(0));
            Assert.That(faults.HasFaultControl, Is.False);
            Assert.That(faults.Control, Is.Null, "no control socket for an input without fault control");
            Assert.That(faults.StatusLabel, Is.Not.EqualTo(FaultSection.NotRespondingText));
            Assert.That(faults.HintLabel, Is.EqualTo(FaultSection.NoFaultControlText));
            foreach (var fault in FaultSection.Faults)
                Assert.That(faults.ButtonOf(fault).enabledSelf, Is.False, fault.ToString());
        }

        // 요청 파일에 controlPort가 없으면 결함 칸은 기본 포트를 그대로 쓴다(bvh --control-port 0 같은 경우).
        [UnityTest]
        public IEnumerator Request_WithoutControlPort_KeepsFaultSectionDefault()
        {
            var path = WriteRequest($"{{\"input\": \"bvh\", \"port\": {PlayModeTestSupport.FreeUdpPort()}}}");
            var go = new GameObject("selector-console");
            _objects.Add(go);
            go.SetActive(false);
            go.AddComponent<StageBootstrap>().BuildOnStart = false;
            go.AddComponent<OperatorConsole>();
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            // 콘솔의 첫 요청이 사용자의 송신기(기본 포트)에 가지 않게 Update 전에 끈다
            go.GetComponent<OperatorConsole>().enabled = false;
            yield return null; // Start

            Assert.That(selector.RequestedControlPort, Is.EqualTo(-1));
            Assert.That(go.GetComponent<OperatorConsole>().GetSection<FaultSection>().ControlPort,
                Is.EqualTo(FaultSection.DefaultControlPort));
        }

        // 요청 파일의 결함 제어 포트: 콘솔의 첫 요청 전에 결함 칸이 그 포트를 쓴다.
        [UnityTest]
        public IEnumerator Request_ControlPort_PointsFaultSectionAtIt()
        {
            var control = PlayModeTestSupport.FreeUdpPort();
            var path = WriteRequest($"{{\"input\": \"bvh\", \"port\": {PlayModeTestSupport.FreeUdpPort()}, \"controlPort\": {control}}}");
            var go = new GameObject("selector-console");
            _objects.Add(go);
            go.SetActive(false);
            go.AddComponent<StageBootstrap>().BuildOnStart = false;
            go.AddComponent<OperatorConsole>();
            var selector = go.AddComponent<MotionInputSelector>();
            selector.RequestPath = path;
            go.SetActive(true);
            yield return null; // Start

            Assert.That(selector.RequestedControlPort, Is.EqualTo(control));
            Assert.That(go.GetComponent<OperatorConsole>().GetSection<FaultSection>().ControlPort, Is.EqualTo(control));
        }

        // 장면의 무대: Build 뒤에도 고른 MVN 소스가 그대로이고 무대가 BVH 기본 입력을 열지 않는다.
        [UnityTest]
        public IEnumerator Build_KeepsSelectedSource()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            var (stage, selector, _) = Create(WriteRequest($"{{\"input\": \"mvn\", \"port\": {port}}}"));
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(stage);
            yield return stage.Build();

            Assert.That(stage.Status, Is.EqualTo(StageStatus.Ready));
            Assert.That(stage.MotionSource, Is.SameAs(selector.OwnedSource));
            Assert.That(stage.CanReopenMotion, Is.False);
        }
    }
}
