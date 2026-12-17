using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UIElements;
using UnityEngine.Experimental.Rendering;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Stage;
using Debug = UnityEngine.Debug;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 송신기 결함 켜기·끄기 칸(#94): 응답 해석, 가짜 송신기와 실제 송신기(Tools/bvh_udp_sender.py
    // --control-port)로 켜고 끄기, 응답 없음 표시, 프레임마다 할당 없음.
    public sealed class FaultSectionTests
    {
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

        // 무대 없이 콘솔만 띄우고 결함 칸을 port에 맞춘다.
        IEnumerator NewConsole(int port, Action<OperatorConsole, FaultSection> done, double timeout = 0.6)
        {
            var host = new GameObject("FaultSectionTest");
            _objects.Add(host);
            var console = PlayModeTestSupport.AddConsole(host, port);
            var section = console.GetSection<FaultSection>();
            section.PollInterval = 0.1;
            section.Timeout = timeout;
            yield return null;
            done(console, section);
        }

        static void Click(Button button)
        {
            Assert.That(button.enabledInHierarchy, Is.True, $"{button.name} is disabled");
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }

        static IEnumerator WaitUntil(Func<bool> condition, float seconds, string what)
        {
            var deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, $"timed out waiting for {what}");
        }

        static void AssertButtons(FaultSection section, bool enabled, params SenderFault[] live)
        {
            foreach (var fault in FaultSection.Faults)
            {
                var button = section.ButtonOf(fault);
                Assert.That(button.enabledSelf, Is.EqualTo(enabled), $"{fault} button enabled");
                Assert.That(button.ClassListContains(FaultSection.LiveClass), Is.EqualTo(live.Contains(fault)), $"{fault} button live");
            }
        }

        // 상태 글에는 상태 색 클래스가 하나만 붙어 있다
        static void AssertStatusClass(FaultSection section, string expected)
        {
            foreach (var name in new[] { "vl-status--waiting", "vl-status--receiving", "vl-status--stalled", "vl-status--stopped" })
                Assert.That(section.Root.Query<Label>(className: name).ToList().Count, Is.EqualTo(name == expected ? 1 : 0), name);
        }

        // sender_control.FaultSwitch와 같은 말을 하는 가짜 송신기. 받은 명령을 남긴다.
        sealed class FakeSender : IDisposable
        {
            readonly UdpClient _udp;
            readonly Thread _thread;
            readonly bool[] _on = new bool[3];
            static readonly string[] Kinds = { "dropout", "occlusion", "jitter" };
            volatile bool _running = true;
            public readonly ConcurrentQueue<string> Commands = new ConcurrentQueue<string>();
            public int Port { get; }

            public FakeSender()
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                _udp.Client.ReceiveTimeout = 50;
                Port = ((IPEndPoint)_udp.Client.LocalEndPoint).Port;
                _thread = new Thread(Run) { IsBackground = true, Name = "FakeFaultSender" };
                _thread.Start();
            }

            public bool IsOn(SenderFault fault) { lock (_on) return _on[(int)fault]; }

            void Run()
            {
                var remote = new IPEndPoint(IPAddress.Any, 0);
                while (_running)
                {
                    byte[] data;
                    try { data = _udp.Receive(ref remote); }
                    catch (SocketException) { continue; }
                    catch (ObjectDisposedException) { return; }
                    var text = Encoding.ASCII.GetString(data);
                    Commands.Enqueue(text);
                    var parts = text.Split(' ');
                    if (parts.Length == 4 && parts[1] == "set")
                        lock (_on) _on[Array.IndexOf(Kinds, parts[2])] = parts[3] == "1";
                    string reply;
                    lock (_on) reply = $"vlfc1 state dropout={(_on[0] ? 1 : 0)} occlusion={(_on[1] ? 1 : 0)} jitter={(_on[2] ? 1 : 0)} seq=1234";
                    var bytes = Encoding.ASCII.GetBytes(reply);
                    try { _udp.Send(bytes, bytes.Length, remote); }
                    catch (ObjectDisposedException) { return; }
                }
            }

            public void Dispose()
            {
                _running = false;
                _udp.Close();
                _thread.Join(500);
            }
        }

        [Test]
        public void ApplyReply_ParsesStateAndRejectsOthers()
        {
            using var control = new SenderFaultControl(PlayModeTestSupport.FreeUdpPort());
            var good = Encoding.ASCII.GetBytes("vlfc1 state dropout=1 occlusion=0 jitter=1 seq=4294967295");
            Assert.That(control.ApplyReply(good, good.Length), Is.True);
            Assert.That(control.IsEnabled(SenderFault.Dropout), Is.True);
            Assert.That(control.IsEnabled(SenderFault.Occlusion), Is.False);
            Assert.That(control.IsAvailable(SenderFault.Occlusion), Is.True);
            Assert.That(control.IsEnabled(SenderFault.Jitter), Is.True);
            Assert.That(control.Sequence, Is.EqualTo(uint.MaxValue));

            // 이름이 없는 종류는 송신기에 없는 것이다
            var partial = Encoding.ASCII.GetBytes("vlfc1 state jitter=0 seq=5");
            Assert.That(control.ApplyReply(partial, partial.Length), Is.True);
            Assert.That(control.IsAvailable(SenderFault.Dropout), Is.False);
            Assert.That(control.IsAvailable(SenderFault.Jitter), Is.True);
            Assert.That(control.Sequence, Is.EqualTo(5u));

            foreach (var bad in new[] { "", "vlfc1 error bad command", "vlfc1 state dropout=2 seq=1", "vlfc1 state wind=1",
                                        "vlfc1 state dropout= seq=1", "vlfc1 state seq=99999999999", "vlfc2 state jitter=1" })
            {
                var bytes = Encoding.ASCII.GetBytes(bad);
                Assert.That(control.ApplyReply(bytes, bytes.Length), Is.False, bad);
            }
            Assert.That(control.IsEnabled(SenderFault.Jitter), Is.False, "a bad reply should leave the state");
            Assert.That(control.ReplyCount, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator Section_TogglesFakeSender_AndShowsNotResponding()
        {
            var sender = new FakeSender();
            _disposables.Add(sender);
            FaultSection section = null;
            // 처음엔 아무도 없는 포트: 응답 없음이 된 뒤 송신기 포트로 바꾼다(포트를 바꾸면 다시 잇는다)
            yield return NewConsole(PlayModeTestSupport.FreeUdpPort(), (c, s) => section = s);
            yield return WaitUntil(() => section.StatusLabel == FaultSection.NotRespondingText, 3f, "not responding on an empty port");
            AssertStatusClass(section, "vl-status--stalled");
            section.ControlPort = sender.Port;
            Assert.That(section.Root.Q<Label>(className: "vl-caption").text, Does.Contain($"--control-port {sender.Port}"));

            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText, 3f, "the sender to respond");
            AssertStatusClass(section, "vl-status--receiving");
            AssertButtons(section, true);

            Click(section.ButtonOf(SenderFault.Dropout));
            yield return WaitUntil(() => section.ButtonOf(SenderFault.Dropout).ClassListContains(FaultSection.LiveClass), 2f, "dropout on");
            Assert.That(sender.IsOn(SenderFault.Dropout), Is.True);
            Click(section.ButtonOf(SenderFault.Jitter));
            yield return WaitUntil(() => section.ButtonOf(SenderFault.Jitter).ClassListContains(FaultSection.LiveClass), 2f, "jitter on");
            AssertButtons(section, true, SenderFault.Dropout, SenderFault.Jitter);
            Click(section.ButtonOf(SenderFault.Dropout));
            yield return WaitUntil(() => !section.ButtonOf(SenderFault.Dropout).ClassListContains(FaultSection.LiveClass), 2f, "dropout off");
            AssertButtons(section, true, SenderFault.Jitter);
            Assert.That(sender.Commands.Where(c => c.StartsWith("vlfc1 set")).ToArray(),
                Is.EqualTo(new[] { "vlfc1 set dropout 1", "vlfc1 set jitter 1", "vlfc1 set dropout 0" }));

            // 송신기가 멈추면 응답 없음이 되고 버튼이 꺼진다. 눌러도 예외 없이 false다.
            sender.Dispose();
            yield return WaitUntil(() => section.StatusLabel == FaultSection.NotRespondingText, 3f, "not responding");
            AssertStatusClass(section, "vl-status--stalled");
            AssertButtons(section, false);
            Assert.That(section.Toggle(SenderFault.Occlusion), Is.False);
            Assert.That(section.Root.Q<Label>(className: "vl-caption").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        // 포트 0: 이 입력(웹캠 추적기)에는 결함 제어가 없다. 소켓을 열지 않고, "응답 없음"과 송신기 안내 대신
        // 그렇다고 보이며, 시간이 지나도 그대로다. 포트를 다시 주면 송신기에 다시 묻는다.
        [UnityTest]
        public IEnumerator Section_ControlPortZero_SaysNoFaultControl_UntilPortIsGiven()
        {
            var sender = new FakeSender();
            _disposables.Add(sender);
            FaultSection section = null;
            yield return NewConsole(sender.Port, (c, s) => section = s, timeout: 0.3);
            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText, 3f, "the sender to respond");

            section.ControlPort = 0;
            Assert.That(section.HasFaultControl, Is.False);
            Assert.That(section.Control, Is.Null);
            var start = Time.realtimeSinceStartup;
            var commands = -1; // 포트를 바꾸기 전에 보낸 요청이 도착할 틈(0.1 s)을 두고 센다
            while (Time.realtimeSinceStartup < start + 0.8f) // 제한 시간(0.3 s)을 넘겨도 응답 없음이 되지 않는다
            {
                Assert.That(section.StatusLabel, Is.EqualTo(FaultSection.NoControlText));
                if (commands < 0 && Time.realtimeSinceStartup > start + 0.1f) commands = sender.Commands.Count;
                yield return null;
            }
            Assert.That(section.HintLabel, Is.EqualTo(FaultSection.NoFaultControlText));
            Assert.That(section.Root.Q<Label>(className: "vl-caption").text, Does.Not.Contain("--control-port"));
            AssertButtons(section, false);
            Assert.That(section.Toggle(SenderFault.Dropout), Is.False);
            Assert.That(sender.Commands.Count, Is.EqualTo(commands), "no request goes out without fault control");

            section.ControlPort = sender.Port;
            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText, 3f, "the sender to respond again");
            AssertStatusClass(section, "vl-status--receiving");
            AssertButtons(section, true);
            Assert.That(section.HintLabel, Is.Null);
        }

        [UnityTest]
        public IEnumerator Section_NoSender_ShowsWaitingThenNotResponding()
        {
            FaultSection section = null;
            yield return NewConsole(PlayModeTestSupport.FreeUdpPort(), (c, s) => section = s, timeout: 0.5);
            Assert.That(section.StatusLabel, Is.EqualTo(FaultSection.WaitingText));
            AssertButtons(section, false);
            yield return WaitUntil(() => section.StatusLabel == FaultSection.NotRespondingText, 3f, "not responding");
            AssertButtons(section, false);
        }

        [UnityTest]
        public IEnumerator Tick_WhileTalkingToSender_DoesNotAllocate()
        {
            var sender = new FakeSender();
            _disposables.Add(sender);
            OperatorConsole console = null;
            FaultSection section = null;
            yield return NewConsole(sender.Port, (c, s) => (console, section) = (c, s));
            section.PollInterval = 0; // 틱마다 묻는다: 보내기와 받기를 매번 지난다
            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText, 3f, "the sender to respond");
            console.Tick(null);
            var replies = section.Control.ReplyCount;
            for (var i = 0; i < 20; i++)
            {
                Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), $"tick {i}");
                Thread.Sleep(2);
            }
            Assert.That(section.Control.ReplyCount, Is.GreaterThan(replies), "the ticks should have read replies");

            // 송신기가 없어진 뒤(거부 응답이 오는 동안)도 할당과 예외가 없다
            sender.Dispose();
            for (var i = 0; i < 20; i++)
            {
                Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), $"tick {i} without sender");
                Thread.Sleep(2);
            }
        }

        // ---- 실제 송신기 ----

        internal static string FindPython()
        {
            foreach (var path in new[] { "/opt/homebrew/bin/python3", "/usr/local/bin/python3", "/usr/bin/python3" })
                if (File.Exists(path)) return path;
            return null;
        }

        internal static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        internal sealed class PythonSender : IDisposable
        {
            readonly Process _process;
            public readonly StringBuilder Output = new StringBuilder();

            public PythonSender(int dataPort, int controlPort, string faultLog, string extra = "")
            {
                var python = FindPython();
                if (python == null) Assert.Ignore("python3 not found");
                var script = Path.Combine(RepoRoot, "Tools", "bvh_udp_sender.py");
                var clip = Path.Combine(RepoRoot, "MotionData", "BandaiNamco", "dataset-1_dance-short_normal_001.bvh");
                if (!File.Exists(clip)) Assert.Ignore($"clip missing: {clip}");
                var info = new ProcessStartInfo(python,
                    $"-u \"{script}\" --clip \"{clip}\" --port {dataPort} --control-port {controlPort} --seed 24 --fault-log \"{faultLog}\" {extra}")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = RepoRoot,
                };
                _process = new Process { StartInfo = info };
                _process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (Output) Output.AppendLine(e.Data); };
                _process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (Output) Output.AppendLine(e.Data); };
                _process.Start();
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }

            public bool HasExited => _process.HasExited;

            public void Dispose()
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        _process.Kill();
                        _process.WaitForExit(2000);
                    }
                }
                catch (InvalidOperationException) { }
                _process.Dispose();
            }
        }

        // 기록 GIF(#94): 무대와 콘솔을 실시간으로 그리며 결함을 하나씩 켰다 끄고, 송신기를 멈춰 응답 없음을 보인다.
        // 프레임은 Logs/fault-control/frames/f_###.png(1280x720, 15 fps), 시각과 조작은 events.txt.
        // 결함이 화면에 보이도록 클린업과 발 고정을 끄고, 결함은 명령줄로 세게 준 뒤 녹화 전에 모두 끈다.
        // 콘솔은 클린업·보정 칸과 결함 칸만 보인다(입력·카메라 칸은 숨김).
        [UnityTest, Explicit("Evidence: writes Logs/fault-control/frames"), Category("Evidence")]
        public IEnumerator Evidence_FaultToggles_RecordsStageAndConsole()
        {
            const string dir = "Logs/fault-control";
            const int width = 1280, height = 720;
            const double fps = 15, duration = 9.5;
            var frameDir = PlayModeTestSupport.FreshFrameDir(Path.Combine(dir, "frames"));

            var dataPort = PlayModeTestSupport.FreeUdpPort();
            var controlPort = PlayModeTestSupport.FreeUdpPort();
            var source = new BvhUdpMotionSource(dataPort);
            _disposables.Add(source);
            var host = new GameObject("FaultEvidence");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            bootstrap.CleanMotion = false;
            bootstrap.LockFeet = false;
            var console = PlayModeTestSupport.AddConsole(host, controlPort);
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var section = console.GetSection<FaultSection>();
            section.PollInterval = 0.2;
            section.Timeout = 1.0;

            var log = Path.GetFullPath(Path.Combine(dir, "evidence.faults.jsonl"));
            var sender = new PythonSender(dataPort, controlPort, log,
                "--fault-jitter all:3 --fault-occlusion left-arm:0.6:1.0 --fault-dropout 0.3:0.5");
            _disposables.Add(sender);
            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText || sender.HasExited, 15f, "the python sender");
            Assert.That(sender.HasExited, Is.False, sender.Output.ToString());
            AssertButtons(section, true, SenderFault.Dropout, SenderFault.Occlusion, SenderFault.Jitter);
            foreach (var fault in FaultSection.Faults) Click(section.ButtonOf(fault));
            yield return WaitUntil(() => FaultSection.Faults.All(f => !section.ButtonOf(f).ClassListContains(FaultSection.LiveClass)), 3f, "all faults off");
            yield return WaitUntil(() => source.Status == MotionSourceStatus.Receiving, 5f, "frames");

            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var camera = bootstrap.Director.OutputCamera;
            camera.targetTexture = rt;
            var panel = console.PanelSettings;
            panel.targetTexture = rt;
            panel.clearColor = false;
            panel.scaleMode = PanelScaleMode.ConstantPixelSize; // 1080p 크기의 콘솔을 720p 그림에 그대로: 글자가 읽히게
            panel.scale = 1f;
            // 720p 그림에 콘솔 전체가 들어가지 않는다. 이 장면과 상관없는 입력·카메라 칸은 숨기고,
            // 클린업·보정 칸(모두 꺼짐)과 결함 칸만 보인다.
            console.GetSection<SourceSection>().Root.style.display = DisplayStyle.None;
            console.GetSection<CameraSection>().Root.style.display = DisplayStyle.None;
            yield return PlayModeTestSupport.WaitForShaders(() => camera.Render());

            // (시각, 할 일): 결함마다 1.8초 켰다 끄고, 마지막에 송신기를 멈춘다
            var script = new (double at, string what, Action act)[]
            {
                (0.8, "jitter on", () => Click(section.ButtonOf(SenderFault.Jitter))),
                (2.6, "jitter off", () => Click(section.ButtonOf(SenderFault.Jitter))),
                (3.0, "occlusion on", () => Click(section.ButtonOf(SenderFault.Occlusion))),
                (4.8, "occlusion off", () => Click(section.ButtonOf(SenderFault.Occlusion))),
                (5.2, "dropout on", () => Click(section.ButtonOf(SenderFault.Dropout))),
                (7.0, "dropout off", () => Click(section.ButtonOf(SenderFault.Dropout))),
                (7.4, "sender stopped", () => sender.Dispose()),
            };
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            var frames = new List<byte[]>();
            var events = new StringBuilder();
            var shownStatus = section.StatusLabel;
            var start = Time.realtimeSinceStartupAsDouble;
            var next = 0;
            var batch = Application.isBatchMode;
            while (true)
            {
                var t = Time.realtimeSinceStartupAsDouble - start;
                if (t >= duration) break;
                while (next < script.Length && t >= script[next].at)
                {
                    script[next].act();
                    events.AppendLine($"{t:0.000} {script[next].what} (sender next seq {section.Control.Sequence})");
                    next++;
                }
                if (section.StatusLabel != shownStatus)
                {
                    shownStatus = section.StatusLabel;
                    events.AppendLine($"{t:0.000} status {shownStatus}");
                }
                if (t >= frames.Count / fps)
                {
                    camera.Render();
                    if (batch) PlayModeTestSupport.RenderOffscreenPanels();
                    var active = RenderTexture.active;
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    RenderTexture.active = active;
                    frames.Add(tex.GetRawTextureData());
                    events.AppendLine($"{t:0.000} frame {frames.Count}");
                }
                yield return null;
            }
            camera.targetTexture = null;
            Object.Destroy(tex);
            Object.Destroy(rt);
            for (var i = 0; i < frames.Count; i++)
            {
                var png = ImageConversion.EncodeArrayToPNG(frames[i], GraphicsFormat.R8G8B8_UNorm, width, height);
                File.WriteAllBytes(Path.Combine(frameDir, $"f_{i + 1:000}.png"), png);
            }
            File.WriteAllText(Path.Combine(dir, "events.txt"), events.ToString());
            Debug.Log($"[FaultSectionTest] wrote {frames.Count} frames to {frameDir}");
            Assert.That(next, Is.EqualTo(script.Length));
            Assert.That(section.StatusLabel, Is.EqualTo(FaultSection.NotRespondingText));
        }

        [UnityTest]
        public IEnumerator Section_TogglesRealSender_AndLogsSequences()
        {
            var dataPort = PlayModeTestSupport.FreeUdpPort();
            var controlPort = PlayModeTestSupport.FreeUdpPort();
            Directory.CreateDirectory("Logs/fault-control");
            var log = Path.GetFullPath("Logs/fault-control/real-sender.faults.jsonl");
            var sender = new PythonSender(dataPort, controlPort, log, "--fault-occlusion head:0.1:1");
            _disposables.Add(sender);
            FaultSection section = null;
            yield return NewConsole(controlPort, (c, s) => section = s, timeout: 1.5);

            yield return WaitUntil(() => section.StatusLabel == FaultSection.RespondingText || sender.HasExited, 15f, "the python sender to respond");
            Assert.That(sender.HasExited, Is.False, sender.Output.ToString());
            // 명령줄에서 준 가림만 켜져 있고 나머지는 기본 세기로 꺼져 있다
            AssertButtons(section, true, SenderFault.Occlusion);

            Click(section.ButtonOf(SenderFault.Jitter));
            yield return WaitUntil(() => section.ButtonOf(SenderFault.Jitter).ClassListContains(FaultSection.LiveClass), 3f, "jitter on");
            var onAt = section.Control.Sequence;
            Click(section.ButtonOf(SenderFault.Occlusion));
            yield return WaitUntil(() => !section.ButtonOf(SenderFault.Occlusion).ClassListContains(FaultSection.LiveClass), 3f, "occlusion off");
            AssertButtons(section, true, SenderFault.Jitter);

            sender.Dispose();
            var lines = File.ReadAllLines(log).Where(l => l.Contains("\"type\": \"control\"")).ToArray();
            Debug.Log($"[FaultSectionTest] control lines:\n{string.Join("\n", lines)}");
            Assert.That(lines.Length, Is.EqualTo(2), sender.Output.ToString());
            Assert.That(lines[0], Does.Contain("\"kind\": \"jitter\"").And.Contain("\"enabled\": true"));
            Assert.That(lines[1], Does.Contain("\"kind\": \"occlusion\"").And.Contain("\"enabled\": false"));
            // 켠 시퀀스는 응답에 실린 다음 시퀀스 이하다(켠 뒤 응답한 때의 다음 시퀀스)
            var seq = uint.Parse(lines[0].Split(new[] { "\"sequence\": " }, StringSplitOptions.None)[1].Split(',', '}')[0]);
            Assert.That(seq, Is.LessThanOrEqualTo(onAt));
            yield return WaitUntil(() => section.StatusLabel == FaultSection.NotRespondingText, 4f, "not responding after the sender stops");
        }
    }
}
