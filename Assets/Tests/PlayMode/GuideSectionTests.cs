using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Klak.Syphon;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input.Bvh;
using VirtualLive.Output;
using VirtualLive.Stage;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 단계 안내 칸(#220): run_demo.py --guide가 켜는 콘솔 맨 위 띠. 남은 시간, 지금·다음 동작, 다음까지 남은 초,
    // 틀린 대본 거절, 프레임마다 할당 없음, 송출(Syphon) 화면에는 없음.
    // 기록 그림: Logs/console/guide-console.png(Unity 창에 보이는 것), Logs/console/guide-syphon.png(같은 때 Syphon으로 받은 것).
    public sealed class GuideSectionTests
    {
        const string OutputDir = "Logs/console";
        const double Start = 1_800_000_000.0; // 가짜 벽시계의 첫 단계 시각(초)

        // Tools/demo_scripts/webcam-check.json을 읽는 모양. 시연 대본 형식에서 안내 칸이 쓰는 필드만.
        [Serializable]
        sealed class GuideFile
        {
            public string title;
            public float length;
            public GuideStep[] scenes;
        }

        [Serializable]
        sealed class GuideStep
        {
            public float at;
            public string title;
        }

        static readonly string WebcamGuidePath =
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Tools", "demo_scripts", "webcam-check.json"));

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<IDisposable> _disposables = new List<IDisposable>();
        readonly List<Object> _destroy = new List<Object>();
        double _now;

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
            foreach (var o in _destroy) if (o != null) Object.Destroy(o);
            _destroy.Clear();
        }

        GuideSection NewGuide(out OperatorConsole console)
        {
            var host = new GameObject("GuideTest");
            _objects.Add(host);
            console = PlayModeTestSupport.AddConsole(host);
            var guide = console.GetSection<GuideSection>();
            Assert.That(guide, Is.Not.Null, "the console should have the guide section");
            guide.Clock = () => _now;
            return guide;
        }

        static GuideFile LoadWebcamGuide()
        {
            Assert.That(File.Exists(WebcamGuidePath), Is.True, WebcamGuidePath);
            var file = JsonUtility.FromJson<GuideFile>(File.ReadAllText(WebcamGuidePath));
            Assert.That(file.scenes, Is.Not.Empty);
            return file;
        }

        static bool Begin(GuideSection guide, GuideFile file) =>
            guide.Begin(file.scenes.Select(s => s.at).ToArray(), file.scenes.Select(s => s.title).ToArray(),
                file.length, (long)(Start * 1000));

        [UnityTest]
        public IEnumerator Guide_IsTheTopBandAndHiddenUntilBegin()
        {
            var guide = NewGuide(out var console);
            yield return null;
            Assert.That(console.Sections[0], Is.SameAs(guide), "the guide is the first section, at the top of the console");
            Assert.That(guide.Active, Is.False);
            Assert.That(guide.Root.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), "an idle guide");

            _now = Start - 3.2;
            Assert.That(Begin(guide, LoadWebcamGuide()), Is.True);
            yield return null;
            Assert.That(guide.Root.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(guide.Root.ClassListContains(GuideSection.GuideClass), Is.True);
        }

        [UnityTest]
        public IEnumerator Guide_CountsDownNowAndNextOnItsClock()
        {
            var guide = NewGuide(out var console);
            yield return null;
            var file = LoadWebcamGuide();
            var n = file.scenes.Length;

            // 시작 3.2초 전: 곧 시작, 다음은 첫 단계 4초 뒤, 남은 시간은 대본 길이.
            _now = Start - 3.2;
            Assert.That(Begin(guide, file), Is.True);
            Assert.That(guide.NowText, Is.EqualTo(GuideSection.BeforeText));
            Assert.That(guide.NextText, Is.EqualTo($"다음 · {file.scenes[0].title}"));
            Assert.That(guide.NextInText, Is.EqualTo("4초 뒤"));
            Assert.That(guide.RemainingText, Is.EqualTo($"남은 {file.length:0}초"));

            // 첫 단계로 넘어가면 "[Guide] step 1/n" 한 줄을 남긴다.
            _now = Start + 0.1;
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex(
                $@"^\[Guide\] step 1/{n} at 0s: {System.Text.RegularExpressions.Regex.Escape(file.scenes[0].title)} · started \d\d:\d\d:\d\d\.\d\d\d$"));
            console.Tick(null);
            Assert.That(guide.ShownStep, Is.EqualTo(0));
            Assert.That(guide.NowText, Is.EqualTo($"1/{n}  {file.scenes[0].title}"));

            // 셋째 단계 중간: 남은 시간과 다음까지 남은 초를 올림으로 보인다.
            _now = Start + 40.6;
            console.Tick(null);
            Assert.That(guide.ShownStep, Is.EqualTo(2));
            Assert.That(guide.NowText, Is.EqualTo($"3/{n}  {file.scenes[2].title}"));
            Assert.That(guide.NextText, Is.EqualTo($"다음 · {file.scenes[3].title}"));
            Assert.That(guide.NextInText, Is.EqualTo($"{Math.Ceiling(file.scenes[3].at - 40.6)}초 뒤"));
            Assert.That(guide.RemainingText, Is.EqualTo($"남은 {Math.Ceiling(file.length - 40.6)}초"));
            Assert.That(guide.Root.ClassListContains(GuideSection.SoonClass), Is.False);

            // 1초마다 글이 바뀐다(콘솔은 매 프레임 센다).
            var before = guide.RemainingText;
            _now += 1.0;
            console.Tick(null);
            Assert.That(guide.RemainingText, Is.Not.EqualTo(before));

            // 다음 단계가 3초 안이면 띠가 경고색이 된다.
            _now = Start + file.scenes[3].at - 2.5;
            console.Tick(null);
            Assert.That(guide.Root.ClassListContains(GuideSection.SoonClass), Is.True);

            // 마지막 단계에는 다음 줄이 없다. 길이가 지나면 끝.
            _now = Start + file.scenes[n - 1].at + 0.5;
            console.Tick(null);
            Assert.That(guide.ShownStep, Is.EqualTo(n - 1));
            Assert.That(guide.NextShown, Is.False);
            Assert.That(guide.Root.ClassListContains(GuideSection.SoonClass), Is.False);
            _now = Start + file.length + 0.01;
            console.Tick(null);
            Assert.That(guide.ShownStep, Is.EqualTo(n));
            Assert.That(guide.NowText, Is.EqualTo(GuideSection.DoneText));
            Assert.That(guide.RemainingText, Is.EqualTo("남은 0초"));
        }

        [UnityTest]
        public IEnumerator Guide_DoesNotAllocateWithinAStep()
        {
            var guide = NewGuide(out var console);
            yield return null;
            _now = Start + 16.0;
            Assert.That(Begin(guide, LoadWebcamGuide()), Is.True);
            console.Tick(null);
            // 같은 초 안의 틱, 그리고 초가 바뀌는 틱(미리 만든 글을 고르기만 한다).
            Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), "same second");
            Assert.That(() => { _now += 1.0; console.Tick(null); }, Is.Not.AllocatingGCMemory(), "next second");
        }

        [UnityTest]
        public IEnumerator Guide_RejectsMalformedScripts()
        {
            var guide = NewGuide(out _);
            yield return null;
            var cases = new (float[] starts, string[] steps, float length)[]
            {
                (new float[0], new string[0], 10f),
                (new[] { 1f }, new[] { "a" }, 10f),
                (new[] { 0f, 5f }, new[] { "a" }, 10f),
                (new[] { 0f, 5f, 5f }, new[] { "a", "b", "c" }, 10f),
                (new[] { 0f, 5f }, new[] { "a", "b" }, 5f),
                (new[] { 0f, 5f }, new[] { "a", "" }, 10f),
            };
            foreach (var (starts, steps, length) in cases)
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"^\[Guide\] script rejected: "));
                Assert.That(guide.Begin(starts, steps, length, 0), Is.False,
                    $"starts {string.Join(",", starts)}, steps {steps.Length}, length {length}");
            }
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"^\[Guide\] script rejected: no steps"));
            Assert.That(guide.Begin(new[] { 0f }, null, 10f, 0), Is.False);
            Assert.That(guide.Active, Is.False);
        }

        // 기록: 안내가 켜진 무대를 Syphon으로 받은 화면(안내 없음)과, 몇 초 뒤 같은 무대 카메라 위에 지연 표시와 콘솔을
        // 그린 화면(Unity 창에 보이는 것, 안내 띠가 맨 위). 무대 입력은 녹화 고정값(BVH)이고 결함 칸은 웹캠처럼 제어 없음.
        // 둘 다 1280x720. 콘솔은 1080 기준 패널이라 720에서도 같은 비율로 그려진다: 콘솔 아래 끝이 화면 안에 있는지도 본다.
        [UnityTest]
        public IEnumerator Evidence_Guide_InConsoleNotInSyphon()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            var host = new GameObject("GuideEvidence");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            var console = PlayModeTestSupport.AddConsole(host);
            // 안내를 쓰는 웹캠 확인처럼 결함 제어가 없는 입력(run_demo.py --input webcam이 controlPort 0을 쓴다).
            console.GetSection<FaultSection>().ControlPort = 0;
            var serverName = "VirtualLive Guide " + Guid.NewGuid().ToString("N").Substring(0, 8);
            var output = host.AddComponent<StageOutput>();
            output.ServerName = serverName;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            using var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, source.Port);

            // 셋째 단계(한 팔 화면 밖)의 40.6초, 다음 단계까지 10초 남짓.
            var guide = console.GetSection<GuideSection>();
            var file = LoadWebcamGuide();
            _now = Start + 40.6;
            guide.Clock = () => _now;
            Assert.That(Begin(guide, file), Is.True);
            console.Tick(null);
            Assert.That(guide.ShownStep, Is.EqualTo(2));

            var until = Time.realtimeSinceStartup + 2f;
            while ((output.Server == null || output.Overlay == null) && Time.realtimeSinceStartup < until) yield return null;
            Assert.That(output.Server, Is.Not.Null, "Syphon server not created");
            Assert.That(output.Overlay, Is.Not.Null, "latency overlay not created");
            var camera = bootstrap.Director.OutputCamera;
            var server = output.Server;
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            _destroy.Add(rt);
            camera.targetTexture = rt;
            server.SourceCamera = camera; // 서버를 이 크기로 다시 연다
            void Send()
            {
                camera.Render();
                if (!Application.isBatchMode) return;
                var field = typeof(SyphonServer).GetField("_plugin", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.That(field, Is.Not.Null, "KlakSyphon internals changed: SyphonServer._plugin");
                var plugin = ((Klak.Syphon.Interop.PluginServer instance, Texture2D texture))field.GetValue(server);
                plugin.instance?.PublishTexture();
            }
            yield return PlayModeTestSupport.WaitForShaders(Send);

            until = Time.realtimeSinceStartup + 5f;
            while (!SyphonServerDirectory.ServerNames.Any(n => n.EndsWith("/" + serverName)))
            {
                if (Time.realtimeSinceStartup > until) Assert.Fail($"server \"{serverName}\" not listed");
                yield return null;
                Send();
            }
            var clientGo = new GameObject("GuideSyphonClient");
            _objects.Add(clientGo);
            clientGo.SetActive(false);
            var client = clientGo.AddComponent<SyphonClient>();
            client.ServerName = SyphonServerDirectory.ServerNames.First(n => n.EndsWith("/" + serverName));
            clientGo.SetActive(true);
            until = Time.realtimeSinceStartup + 3f; // 춤이 들어오고 받는 그림이 찰 때까지
            while (client.Texture == null || Time.realtimeSinceStartup < until)
            {
                if (Time.realtimeSinceStartup > until + 5f) Assert.Fail("client received no texture");
                yield return null;
                Send();
            }
            Assert.That(guide.Active, Is.True, "the guide is on while the feed is received");
            Directory.CreateDirectory(OutputDir);
            var syphonPath = Path.Combine(OutputDir, "guide-syphon.png");
            Assert.That(client.Texture.width, Is.EqualTo(1280));
            Assert.That(client.Texture.height, Is.EqualTo(720));
            var received = PlayModeTestSupport.ReadTexture(client.Texture);
            PlayModeTestSupport.SavePng(received, syphonPath);
            var receivedCorner = received.GetPixels(20, 720 - 220, 300, 200);
            Object.Destroy(received);
            Object.Destroy(clientGo);

            // 같은 카메라 위에 지연 표시와 콘솔을 그린다(Unity 창의 모습). Syphon은 위에서 끝냈다.
            foreach (var panel in new[] { output.Overlay.PanelSettings, console.PanelSettings })
            {
                panel.targetTexture = rt;
                panel.clearColor = false;
            }
            var panelsRendered = true;
            until = Time.realtimeSinceStartup + 1f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                camera.Render();
                if (Application.isBatchMode) panelsRendered &= PlayModeTestSupport.RenderOffscreenPanels();
            }
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");
            var consolePath = Path.Combine(OutputDir, "guide-console.png");
            var shown = PlayModeTestSupport.ReadTexture(rt);
            PlayModeTestSupport.SavePng(shown, consolePath);
            var shownCorner = shown.GetPixels(20, 720 - 220, 300, 200);
            Object.Destroy(shown);

            // 웹캠 확인의 콘솔(안내 띠 + 결함 제어 없음)은 화면 높이 안에 들어간다.
            var screen = console.Box.panel.visualTree.layout;
            var box = console.Box.worldBound;
            Debug.Log($"[GuideTest] console box {box.yMin:0}..{box.yMax:0} of panel height {screen.height:0}; " +
                      $"guide band {guide.Root.worldBound.height:0} px tall");
            Assert.That(box.yMax, Is.LessThanOrEqualTo(screen.height), "the console with the guide runs off the screen");

            // 안내 띠 자리(왼쪽 위)는 Unity 창에서는 패널이 얹혀 Syphon 화면과 화소마다 다르다.
            float L(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            var diff = shownCorner.Zip(receivedCorner, (a, b) => Mathf.Abs(L(a) - L(b))).Average();
            Debug.Log($"[GuideTest] {consolePath} vs {syphonPath}: guide band corner mean per-pixel luma difference {diff:0.000}; " +
                      $"guide \"{guide.NowText}\", next \"{guide.NextText}\" in {guide.NextInText}, left {guide.RemainingText}");
            Assert.That(diff, Is.GreaterThan(0.01f), "the console guide did not draw over the stage in the Unity window");
            camera.targetTexture = null;
        }
    }
}
