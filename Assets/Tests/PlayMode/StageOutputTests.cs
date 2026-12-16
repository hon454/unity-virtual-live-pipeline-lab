using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Klak.Syphon;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Output;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 송출과 지연 표시(#10). Syphon 테스트는 같은 프로세스의 SyphonClient로 받아 OBS 없이 확인한다.
    // 받은 화면: Logs/output/syphon-received.png, 지연 표시가 얹힌 Unity 화면: Logs/output/screen.png.
    public sealed class StageOutputTests
    {
        const string OutputDir = "Logs/output";
        const double FakeDelay = 0.040;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "PlayMode", "Fixtures");
        const string RecordingFile = "retarget_short_clip.bytes";

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<IDisposable> _disposables = new List<IDisposable>();
        readonly List<Object> _destroy = new List<Object>();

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

        // 매 Update에 새 프레임을 내고, t1을 지금보다 Delay만큼 앞으로 찍는다(받고 기다린 시간을 흉내 낸다).
        sealed class FakeSource : IMotionSource
        {
            public bool Producing = true;
            public double Delay = FakeDelay;
            uint _sequence;

            public string SourceId => "fake-output-test";
            public MotionSourceStatus Status => Producing ? MotionSourceStatus.Receiving : MotionSourceStatus.Stalled;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Producing) return false;
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.ReceiveTime = MotionClock.Seconds - Delay;
                return true;
            }

            public void Dispose() { }
        }

        GameObject NewObject(string name)
        {
            var go = new GameObject(name);
            _objects.Add(go);
            return go;
        }

        // 아바타 없이 지연만 잰다: 리타기터 + 작은 RenderTexture에 그리는 카메라 + StageOutput.
        (HumanoidRetargeter retargeter, StageOutput output, Camera camera) NewLatencyRig(string name, FakeSource source)
        {
            var host = NewObject(name);
            var retargeter = host.AddComponent<HumanoidRetargeter>();
            retargeter.Source = source;
            var cameraGo = NewObject(name + "Camera");
            var camera = cameraGo.AddComponent<Camera>();
            var rt = new RenderTexture(64, 64, 24);
            camera.targetTexture = rt;
            _destroy.Add(rt);
            var output = host.AddComponent<StageOutput>();
            output.SourceCamera = camera;
            return (retargeter, output, camera);
        }

        // batch 모드(unity test)는 플레이어 루프가 카메라를 그리지 않고 WaitForEndOfFrame도 오지 않는다.
        // 그래서 테스트는 매 프레임 Update 뒤에 보내는 카메라를 직접 그린다. 에디터와 빌드에서는 렌더 루프가 그린다.
        static IEnumerator Frames(int count, params Camera[] cameras)
        {
            for (var i = 0; i < count; i++)
            {
                yield return null;
                if (!Application.isBatchMode) continue;
                foreach (var c in cameras) if (c != null) c.Render();
            }
        }

        [UnityTest]
        public IEnumerator Latency_IsT4MinusT1_StampedWhenSentCameraFinishesRendering()
        {
            var (retargeter, output, camera) = NewLatencyRig("OutputLatencyTest", new FakeSource());
            yield return Frames(30, camera);
            Assert.That(output.SendingCamera, Is.SameAs(camera));

            // t2를 찍은 같은 프레임에서 카메라 렌더가 끝날 때 t4를 찍는다.
            yield return null;
            Assert.That(retargeter.LastAppliedUnityFrame, Is.EqualTo(Time.frameCount), "the retargeter should apply a frame every Update");
            var t2 = retargeter.LastRetargetTime;
            var t1 = retargeter.LastFrame.ReceiveTime;
            camera.Render(); // batch 모드가 아니면 이 프레임의 렌더 루프가 먼저 그렸을 수 없다(Update 직후)
            var t4 = output.LastRenderTime;
            Assert.That(t4, Is.GreaterThan(t2), "t4 must come after t2");
            Assert.That(t4 - t2, Is.LessThan(0.5), "t4 should be the end of the same frame");
            Assert.That(output.LastLatency, Is.GreaterThanOrEqualTo(FakeDelay));

            Assert.That(output.SampleCount, Is.GreaterThanOrEqualTo(25));
            Assert.That(output.Latency.TryGetStats(MotionClock.Seconds, out var average, out var max, out var count), Is.True);
            Debug.Log($"[OutputTest] fake delay {FakeDelay * 1000:0.0} ms: average {average * 1000:0.00} ms, max {max * 1000:0.00} ms, {count} samples; " +
                      $"last t1→t2 {(t2 - t1) * 1000:0.00} ms, t2→t4 {(t4 - t2) * 1000:0.00} ms");
            Assert.That(average, Is.GreaterThanOrEqualTo(FakeDelay));
            Assert.That(max, Is.GreaterThanOrEqualTo(average));
            Assert.That(max, Is.LessThan(FakeDelay + 1.0));

            // 지연 표시가 같은 값을 보인다.
            yield return new WaitForSecondsRealtime(LatencyOverlay.RefreshInterval + 0.05f);
            yield return Frames(2, camera);
            Assert.That(output.Overlay, Is.Not.Null);
            Assert.That(output.Overlay.AverageText, Does.EndWith(" ms"));
            Assert.That(output.Overlay.MaxText, Does.EndWith(" ms"));
            Assert.That(output.Overlay.Box.panel, Is.Not.Null, "the overlay is not attached to a panel");
        }

        [UnityTest]
        public IEnumerator Latency_InputStops_OverlayShowsNoValueWithoutException()
        {
            var source = new FakeSource();
            var (_, output, camera) = NewLatencyRig("OutputStallTest", source);
            yield return Frames(10, camera);
            Assert.That(output.SampleCount, Is.GreaterThan(0));

            source.Producing = false;
            yield return Frames(1, camera);
            var samples = output.SampleCount;
            var until = Time.realtimeSinceStartup + (float)output.Latency.WindowSeconds + LatencyOverlay.RefreshInterval + 0.1f;
            while (Time.realtimeSinceStartup < until) yield return Frames(1, camera);
            yield return Frames(1, camera);

            Assert.That(output.SampleCount, Is.EqualTo(samples), "no new frame, no new sample");
            Assert.That(output.Latency.TryGetStats(MotionClock.Seconds, out _, out _, out _), Is.False);
            Assert.That(output.Overlay.AverageText, Is.EqualTo(LatencyOverlay.NoValue));
            Assert.That(output.Overlay.MaxText, Is.EqualTo(LatencyOverlay.NoValue));
            Assert.That(output.Overlay.Box.ClassListContains("vl-latency--idle"), Is.True);
        }

        [UnityTest]
        public IEnumerator Overlay_UsesSharedThemeAndNotoSansKr()
        {
            var host = NewObject("OutputThemeTest");
            var output = host.AddComponent<StageOutput>();
            yield return null;
            yield return null;
            var overlay = output.Overlay;
            Assert.That(overlay, Is.Not.Null);
            Assert.That(overlay.PanelSettings.themeStyleSheet, Is.Not.Null, $"Resources/{LatencyOverlay.ThemeResource} missing");

            var value = overlay.Box.Q<Label>(className: "vl-value");
            var style = value.resolvedStyle;
            Assert.That(style.unityFont, Is.Not.Null);
            Assert.That(style.unityFont.name, Does.StartWith("NotoSansKR"));
            // 색과 간격은 Tokens.uss의 변수에서 온다.
            // 크기는 1080p 기준 px를 화면 높이에 맞춰 줄인 값이라 화면 크기에 따라 반올림이 달라진다.
            var scale = Screen.height / 1080f;
            Debug.Log($"[OutputTest] screen {Screen.width}x{Screen.height}, padding {overlay.Box.resolvedStyle.paddingLeft}, font {style.unityFont.name}");
            Assert.That(overlay.Box.resolvedStyle.paddingLeft, Is.EqualTo(16f).Within(1f / scale + 0.01f));
            // 입력이 없어 값이 비어 있으면 흐린 색(--vl-color-text-muted)이다.
            Assert.That(overlay.Box.ClassListContains("vl-latency--idle"), Is.True);
            var muted = (Color)new Color32(146, 154, 170, 255);
            var diff = value.resolvedStyle.color - muted;
            Assert.That(Mathf.Max(Mathf.Abs(diff.r), Mathf.Abs(diff.g), Mathf.Abs(diff.b)), Is.LessThan(0.01f),
                $"value color {value.resolvedStyle.color} is not --vl-color-text-muted");
        }

        [UnityTest]
        public IEnumerator Syphon_ClientReceivesStageCamera_WhileRecordedClipPlays()
        {
            if (!(Application.platform == RuntimePlatform.OSXEditor || Application.platform == RuntimePlatform.OSXPlayer))
                Assert.Ignore("Syphon is macOS only");

            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            var host = NewObject("StageOutputTest");
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            if (StageLayout.Avatars.Any(a => !File.Exists(Path.Combine(bootstrap.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
            bootstrap.MotionSource = source;
            var serverName = "VirtualLive Test " + Guid.NewGuid().ToString("N").Substring(0, 8);
            var output = host.AddComponent<StageOutput>();
            output.ServerName = serverName;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));

            // 녹화 클립을 30 fps로 루프백 UDP로 흘린다(송신기와 같은 패킷).
            using var sender = new RecordingSender(Path.Combine(FixtureDir, RecordingFile), source.Port);

            yield return WaitUntil(() => output.Server != null, 2f, "Syphon server not created");
            var camera = bootstrap.Director.OutputCamera;
            var server = output.Server;
            Assert.That(output.SendingCamera, Is.SameAs(camera));
            if (Application.isBatchMode)
            {
                // batch 모드에는 그릴 창이 없다. 송출 해상도(1920x1080)의 RenderTexture에 그리고 서버를 그 크기로 다시 연다.
                var target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
                _destroy.Add(target);
                camera.targetTexture = target;
                server.SourceCamera = camera;
            }
            Assert.That(server.SourceCamera, Is.SameAs(camera));
            Assert.That(server.CaptureMethod, Is.EqualTo(CaptureMethod.Camera));
            void Send() => RenderAndPublish(camera, server);
            yield return WaitForShaders(Send);

            yield return WaitUntil(() => SyphonServerDirectory.ServerNames.Any(n => n.EndsWith(serverName)), 5f,
                $"server \"{serverName}\" not listed: {string.Join(", ", SyphonServerDirectory.ServerNames)}", Send);

            // 클라이언트는 목록의 "앱 이름/서버 이름"으로 고른다(이름만 주면 앱 이름으로 읽는다). OBS도 같은 목록에서 고른다.
            var listed = SyphonServerDirectory.ServerNames.First(n => n.EndsWith("/" + serverName));
            var clientGo = NewObject("SyphonClientTest");
            clientGo.SetActive(false);
            var client = clientGo.AddComponent<SyphonClient>();
            client.ServerName = listed;
            clientGo.SetActive(true);
            yield return WaitUntil(() => client.Texture != null, 5f, "client received no texture", Send);
            // 셰이더 컴파일과 시작 구간을 빼고 지연 창 하나(2초)를 새로 채운다.
            output.Latency.Clear();
            var until = Time.realtimeSinceStartup + (float)output.Latency.WindowSeconds;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                Send();
            }

            Assert.That(sender.Sent, Is.GreaterThan(0));
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(bootstrap.Retargeter.AppliedFrameCount, Is.GreaterThan(10), "the avatars are not dancing");
            var received = client.Texture;
            Assert.That(received.width, Is.EqualTo(camera.pixelWidth));
            Assert.That(received.height, Is.EqualTo(camera.pixelHeight));

            Directory.CreateDirectory(OutputDir);
            var (center, corner) = SavePng(received, Path.Combine(OutputDir, "syphon-received.png"));
            Debug.Log($"[OutputTest] received {received.width}x{received.height} from \"{listed}\": center luma {center:0.000}, corner luma {corner:0.000}");
            Assert.That(center, Is.GreaterThan(corner + 0.02f), "the received image does not look like the stage");

            Assert.That(output.Latency.TryGetStats(MotionClock.Seconds, out var average, out var max, out var count), Is.True);
            Debug.Log($"[OutputTest] UDP t1→t4 over {count} samples: average {average * 1000:0.00} ms, max {max * 1000:0.00} ms " +
                      $"(batch-mode editor test, camera rendered by the test, {sender.Sent} frames sent at 30 fps)");
            Assert.That(max, Is.LessThan(0.25), "t1→t4 should stay under the stall timeout");
            camera.targetTexture = null;
        }

        [UnityTest]
        public IEnumerator Evidence_LatencyOverlay_RendersOverStageCamera()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            var host = NewObject("StageOverlayEvidence");
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            if (StageLayout.Avatars.Any(a => !File.Exists(Path.Combine(bootstrap.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
            bootstrap.MotionSource = source;
            var output = host.AddComponent<StageOutput>();
            output.ServerName = "VirtualLive Evidence";
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            using var sender = new RecordingSender(Path.Combine(FixtureDir, RecordingFile), source.Port);

            // 무대 카메라와 지연 표시를 같은 1280x720 RenderTexture에 그린다(무대 먼저, 패널은 지우지 않고 위에).
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            _destroy.Add(rt);
            var camera = bootstrap.Director.OutputCamera;
            yield return WaitUntil(() => output.Overlay != null && output.SendingCamera == camera, 2f, "overlay not created");
            camera.targetTexture = rt;
            output.Overlay.PanelSettings.targetTexture = rt;
            output.Overlay.PanelSettings.clearColor = false;
            yield return WaitForShaders(() => camera.Render());

            var until = Time.realtimeSinceStartup + 3f; // 지연 창이 찰 때까지
            var panelsRendered = true;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                camera.Render();
                if (Application.isBatchMode) panelsRendered &= RenderOffscreenPanels();
            }
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panel in batch mode");

            Directory.CreateDirectory(OutputDir);
            var path = Path.Combine(OutputDir, "stage-with-latency.png");
            var (center, _) = SavePng(rt, path);
            Assert.That(output.Latency.TryGetStats(MotionClock.Seconds, out var average, out var max, out var count), Is.True);
            Debug.Log($"[OutputTest] {path}: overlay average {output.Overlay.AverageText}, max {output.Overlay.MaxText} " +
                      $"({count} samples, {average * 1000:0.00}/{max * 1000:0.00} ms), center luma {center:0.000}");
            Assert.That(output.Overlay.AverageText, Does.EndWith(" ms"));
            camera.targetTexture = null;
        }

        // ---------- helpers ----------

        static IEnumerator WaitUntil(Func<bool> condition, float timeout, string message, Action eachFrame = null)
        {
            var deadline = Time.realtimeSinceStartup + timeout;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
                eachFrame?.Invoke();
            }
        }

        // batch 모드에서 한 프레임을 보낸다: 카메라를 그리면 KlakSyphon의 캡처 동작이 공유 텍스처로 복사하고,
        // 프레임 끝(WaitForEndOfFrame, batch 모드에서는 오지 않음)에 하던 게시를 여기서 대신 한다.
        // 에디터와 빌드에서는 SyphonServer가 스스로 한다.
        static void RenderAndPublish(Camera camera, SyphonServer server)
        {
            if (!Application.isBatchMode) return;
            camera.Render();
            if (server == null) return;
            var field = typeof(SyphonServer).GetField("_plugin", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, "KlakSyphon internals changed: SyphonServer._plugin");
            var plugin = ((Klak.Syphon.Interop.PluginServer instance, Texture2D texture))field.GetValue(server);
            plugin.instance?.PublishTexture();
        }

        // batch 모드는 UI Toolkit 패널을 그리지 않는다. 기록 이미지를 위해 내부 함수로 RenderTexture 패널을 그린다.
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

        static IEnumerator WaitForShaders(Action eachFrame)
        {
            yield return null;
            eachFrame();
#if UNITY_EDITOR
            var deadline = Time.realtimeSinceStartup + 60f;
            while (UnityEditor.ShaderUtil.anythingCompiling && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                eachFrame();
            }
#endif
            for (var i = 0; i < 5; i++)
            {
                yield return null;
                eachFrame();
            }
        }

        static (float center, float corner) SavePng(Texture source, string path)
        {
            int width = source.width, height = source.height;
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, rt);
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            File.WriteAllBytes(path, tex.EncodeToPNG());

            float Luma(int x0, int y0, int w, int h)
            {
                var px = tex.GetPixels(x0, y0, w, h);
                return px.Average(c => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b);
            }
            var center = Luma(width / 2 - width / 8, height / 2 - height / 6, width / 4, height / 3);
            var corner = Math.Max(Luma(0, 0, width / 10, height / 12), Luma(0, height - height / 12, width / 10, height / 12));
            Object.Destroy(tex);
            return (center, corner);
        }

        // 고정값 녹화(뼈대 패킷 하나 + 프레임 패킷들)를 백그라운드 스레드에서 30 fps로 반복해 보낸다.
        sealed class RecordingSender : IDisposable
        {
            readonly Thread _thread;
            volatile bool _running = true;
            int _sent;

            public int Sent => Volatile.Read(ref _sent);

            public RecordingSender(string path, int port)
            {
                var packets = new List<byte[]>();
                var data = File.ReadAllBytes(path);
                for (var offset = 0; offset < data.Length;)
                {
                    int length = data[offset] | (data[offset + 1] << 8);
                    var packet = new byte[length];
                    Buffer.BlockCopy(data, offset + 2, packet, 0, length);
                    offset += 2 + length;
                    packets.Add(packet);
                }
                var skeleton = packets[0];
                var frames = packets.Skip(1).ToArray();
                var endpoint = new IPEndPoint(IPAddress.Loopback, port);
                _thread = new Thread(() =>
                {
                    using var udp = new UdpClient(AddressFamily.InterNetwork);
                    for (var i = 0; _running; i++)
                    {
                        if (i % 30 == 0) udp.Send(skeleton, skeleton.Length, endpoint);
                        var frame = frames[i % frames.Length];
                        udp.Send(frame, frame.Length, endpoint);
                        Interlocked.Increment(ref _sent);
                        Thread.Sleep(33);
                    }
                }) { IsBackground = true, Name = "RecordingSender" };
                _thread.Start();
            }

            public void Dispose()
            {
                _running = false;
                _thread.Join(1000);
            }
        }
    }
}
