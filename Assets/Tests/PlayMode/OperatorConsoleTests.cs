using System;
using System.Collections;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Output;
using VirtualLive.Stage;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 운영자 콘솔(#92): 테마, 소스 상태와 다시 열기, 구도 전환(버튼, 키보드), 프레임마다 할당 없음.
    // 기록 그림: Logs/console/stage-with-console.png.
    public sealed class OperatorConsoleTests
    {
        const string OutputDir = "Logs/console";

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<IDisposable> _disposables = new List<IDisposable>();
        readonly List<Object> _destroy = new List<Object>();
        readonly List<InputDevice> _devices = new List<InputDevice>();
        InputSettings.EditorInputBehaviorInPlayMode _editorBehavior;
        InputSettings.BackgroundBehavior _backgroundBehavior;

        // batch 모드 에디터에는 포커스된 게임 뷰가 없다. 테스트 동안만 키보드 입력을 Play 모드로 보낸다.
        [SetUp]
        public void SetUp()
        {
            _editorBehavior = InputSystem.settings.editorInputBehaviorInPlayMode;
            _backgroundBehavior = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
            foreach (var o in _destroy) if (o != null) Object.Destroy(o);
            _destroy.Clear();
            foreach (var d in _devices) if (d.added) InputSystem.RemoveDevice(d);
            _devices.Clear();
            InputSystem.settings.editorInputBehaviorInPlayMode = _editorBehavior;
            InputSystem.settings.backgroundBehavior = _backgroundBehavior;
        }

        GameObject NewObject(string name)
        {
            var go = new GameObject(name);
            _objects.Add(go);
            return go;
        }

        // 무대(아바타 둘)와 콘솔. source가 null이면 무대가 기본 입력(입력 고르기의 bvh)을 motionPort에 직접 연다.
        IEnumerator BuildStage(string name, IMotionSource source, int motionPort, Action<StageBootstrap, OperatorConsole> done)
        {
            var host = NewObject(name);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.OpenDefaultMotion = MotionInputSelector.Find(MotionInputSelector.DefaultInput).Open;
            bootstrap.MotionPort = motionPort;
            if (source != null) bootstrap.MotionSource = source;
            var console = PlayModeTestSupport.AddConsole(host);
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            yield return null;
            done(bootstrap, console);
        }

        // 버튼을 누른 것과 같은 길(Clickable)로 보낸다: 포커스된 버튼에서 Enter/Space와 같은 제출 이벤트.
        static void Click(Button button)
        {
            Assert.That(button.enabledInHierarchy, Is.True, $"{button.name} is disabled");
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }

        [UnityTest]
        public IEnumerator Console_UsesSharedThemeWithSourceAndCameraSections()
        {
            var host = NewObject("ConsoleThemeTest");
            var console = PlayModeTestSupport.AddConsole(host);
            yield return null;
            yield return null;

            Assert.That(console.PanelSettings.themeStyleSheet, Is.Not.Null, $"Resources/{OperatorConsole.ThemeResource} missing");
            Assert.That(console.PanelSettings.themeStyleSheet.name, Is.EqualTo("Theme"));
            Assert.That(console.Box.panel, Is.Not.Null, "the console is not attached to a panel");
            Assert.That(console.Box.ClassListContains("vl-panel"), Is.True);
            Assert.That(console.GetSection<SourceSection>(), Is.Not.Null);
            Assert.That(console.GetSection<CameraSection>(), Is.Not.Null);
            Assert.That(console.GetSection<CleanupSection>(), Is.Not.Null);

            var title = console.Box.Q<Label>(className: "vl-title");
            Assert.That(title.resolvedStyle.unityFont, Is.Not.Null);
            Assert.That(title.resolvedStyle.unityFont.name, Does.StartWith("NotoSansKR"));
            var scale = Screen.height / 1080f;
            Assert.That(console.Box.resolvedStyle.paddingLeft, Is.EqualTo(16f).Within(1f / scale + 0.01f));

            // 무대가 없으면 소스 없음, 구도 버튼은 꺼져 있고 눌러도 예외 없이 false.
            var source = console.GetSection<SourceSection>();
            Assert.That(source.StatusLabel, Is.EqualTo(SourceSection.NoSource));
            Assert.That(source.ReopenButton.enabledSelf, Is.False);
            var camera = console.GetSection<CameraSection>();
            Assert.That(camera.ButtonOf(StageShot.TwoShot).enabledSelf, Is.False);
            Assert.That(camera.Cut(StageShot.TwoShot), Is.False);
            var cleanup = console.GetSection<CleanupSection>();
            Assert.That(cleanup.CleanButton.enabledSelf, Is.False);
            Assert.That(cleanup.AverageText, Is.EqualTo(CleanupSection.NoValue));
        }

        [UnityTest]
        public IEnumerator Cleanup_ButtonsSwitchTheStage_AndLatencyMatchesTheOverlay()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            StageOutput output = null;
            yield return BuildStage("ConsoleCleanupTest", source, 0, (b, c) =>
            {
                (bootstrap, console) = (b, c);
                output = b.gameObject.AddComponent<StageOutput>();
                output.ServerName = "VirtualLive Console Cleanup Test";
            });
            var section = console.GetSection<CleanupSection>();
            var buttons = new[] { section.CleanButton, section.SmoothButton, section.FeetButton };
            foreach (var button in buttons)
            {
                Assert.That(button.enabledSelf, Is.True, button.name);
                Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.True, $"{button.name}: on by default");
            }

            // 버튼마다 무대의 스위치를 끄고 켠다.
            Click(section.FeetButton);
            yield return null;
            Assert.That(bootstrap.LockFeet, Is.False);
            Assert.That(bootstrap.FootLock.Enabled, Is.False);
            Assert.That(section.FeetButton.ClassListContains(CleanupSection.OnClass), Is.False);
            Click(section.SmoothButton);
            yield return null;
            Assert.That(bootstrap.SmoothMotion, Is.False);
            Assert.That(bootstrap.Retargeter.Cleanup.Smoothing, Is.False);
            Click(section.CleanButton);
            yield return null;
            Assert.That(bootstrap.CleanMotion, Is.False);
            Assert.That(bootstrap.Retargeter.Cleanup.Enabled, Is.False);
            // 떨림 필터는 클린업 안에 있어 클린업이 꺼지면 누를 수 없다.
            Assert.That(section.SmoothButton.enabledSelf, Is.False);
            Click(section.CleanButton);
            Click(section.SmoothButton);
            Click(section.FeetButton);
            yield return null;
            Assert.That(bootstrap.CleanMotion && bootstrap.SmoothMotion && bootstrap.LockFeet, Is.True);
            foreach (var button in buttons) Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.True, button.name);

            // 콘솔 밖에서 바꿔도 따라간다.
            bootstrap.LockFeet = false;
            yield return null;
            Assert.That(section.FeetButton.ClassListContains(CleanupSection.OnClass), Is.False);
            bootstrap.LockFeet = true;

            // 지연: 보내지 않으니 표본이 없다. 넣은 표본의 평균과 최대를 지연 표시와 같은 글로 보인다.
            var until = Time.realtimeSinceStartup + 2f;
            while (output.Overlay == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.That(output.Overlay, Is.Not.Null);
            Assert.That(section.AverageText, Is.EqualTo(CleanupSection.NoValue));
            output.Latency.Add(MotionClock.Seconds, 0.012);
            output.Latency.Add(MotionClock.Seconds, 0.046);
            until = Time.realtimeSinceStartup + LatencyOverlay.RefreshInterval * 2f + 0.1f;
            while (Time.realtimeSinceStartup < until) yield return null;
            Assert.That(section.AverageText, Is.EqualTo("29.0 ms"));
            Assert.That(section.MaxText, Is.EqualTo("46.0 ms"));
            Assert.That(section.AverageText, Is.EqualTo(output.Overlay.AverageText));
            Assert.That(section.MaxText, Is.EqualTo(output.Overlay.MaxText));
            foreach (var seconds in new[] { 0.0, 0.00449, 0.0123456, 0.0999, 0.25, 0.99994 })
                Assert.That(CleanupSection.TextOf(seconds), Is.EqualTo(LatencyOverlay.FormatMilliseconds(seconds)), $"{seconds}");
            Assert.That(CleanupSection.TextOf(2.5), Is.EqualTo(CleanupSection.OverRange));
        }

        [UnityTest]
        public IEnumerator Reopen_SourceStoppedOnTakenPort_ReopensFromConsole()
        {
            var blocker = new PlayModeTestSupport.PortBlocker();
            _disposables.Add(blocker);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex($"cannot listen on UDP {blocker.Port}"));
            yield return BuildStage("ConsoleReopenTest", null, blocker.Port, (b, c) => (bootstrap, console) = (b, c));

            var section = console.GetSection<SourceSection>();
            Assert.That(bootstrap.CanReopenMotion, Is.True);
            Assert.That(bootstrap.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Stopped)));
            Assert.That(section.ReopenButton.enabledSelf, Is.True, "a stopped source should offer 다시 열기");

            // 포트가 아직 막혀 있으면 다시 열어도 닫힌 채로 남고 예외는 없다.
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex($"cannot listen on UDP {blocker.Port}"));
            Click(section.ReopenButton);
            yield return null;
            Assert.That(bootstrap.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(section.ReopenButton.enabledSelf, Is.True);

            // 포트가 풀린 뒤 다시 열기: 기다리는 중이 되고, 프레임이 오면 받는 중이 된다.
            blocker.Dispose();
            var stopped = bootstrap.MotionSource;
            Click(section.ReopenButton);
            yield return null;
            Assert.That(bootstrap.MotionSource, Is.Not.SameAs(stopped), "the console should have reopened the source");
            Assert.That(bootstrap.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));
            Assert.That(section.ReopenButton.enabledSelf, Is.False);

            var applied = bootstrap.Retargeter.AppliedFrameCount;
            using var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, blocker.Port);
            var deadline = Time.realtimeSinceStartup + 3f;
            while (bootstrap.MotionSource.Status != MotionSourceStatus.Receiving && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return null;
            Assert.That(bootstrap.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
            Assert.That(bootstrap.Retargeter.AppliedFrameCount, Is.GreaterThan(applied), "the avatars should get frames from the reopened source");
        }

        [UnityTest]
        public IEnumerator Reopen_SourceSetFromOutside_IsShownButNotReopened()
        {
            var source = new BvhUdpMotionSource(port: 0, sourceId: "outside-source");
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleExternalTest", source, 0, (b, c) => (bootstrap, console) = (b, c));

            var section = console.GetSection<SourceSection>();
            Assert.That(bootstrap.CanReopenMotion, Is.False);
            Assert.That(bootstrap.ReopenMotion(), Is.False);
            Assert.That(bootstrap.MotionSource, Is.SameAs(source));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));
            Assert.That(section.ReopenButton.enabledSelf, Is.False);
            Assert.That(section.Root.Q<Label>(className: "vl-caption").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(section.ReopenHintLabel, Is.EqualTo(SourceSection.ExternalHintText));

            source.Dispose(); // 넣은 쪽이 닫으면 콘솔은 닫힘으로 보이기만 한다
            yield return null;
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Stopped)));
            Assert.That(section.ReopenButton.enabledSelf, Is.False);
        }

        // #188 결정: 디렉터(원격 입력) 화면은 결함 칸과 소스 다시 열기 안내를 숨긴다. 오퍼레이터는 그대로다.
        [UnityTest]
        public IEnumerator RoleOperator_LocalInput_ShowsFaultSectionAndReopenHint()
        {
            var source = new BvhUdpMotionSource(port: 0, sourceId: "outside-source");
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleOperatorRoleTest", source, 0, (b, c) => (bootstrap, console) = (b, c));

            Assert.That(bootstrap.MotionIsRemote, Is.False, "the stage never sets it itself");
            var faults = console.GetSection<FaultSection>();
            Assert.That(faults.Shown, Is.True);
            Assert.That(faults.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(faults.Control, Is.Not.Null, "the operator asks its sender");
            var sourceSection = console.GetSection<SourceSection>();
            Assert.That(sourceSection.ReopenShown, Is.True);
            Assert.That(sourceSection.ReopenButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(sourceSection.ReopenHintLabel, Is.EqualTo(SourceSection.ExternalHintText));
        }

        [UnityTest]
        public IEnumerator RoleDirector_RemoteInput_HidesFaultSectionAndReopenHint()
        {
            var source = new BvhUdpMotionSource(port: 0, sourceId: "remote");
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleDirectorRoleTest", source, 0, (b, c) => (bootstrap, console) = (b, c));

            bootstrap.MotionIsRemote = true; // 역할 세션이 디렉터 무대에 켜는 표시(Fusion 없이)
            yield return null;
            var faults = console.GetSection<FaultSection>();
            Assert.That(faults.Shown, Is.False);
            Assert.That(faults.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(faults.Control, Is.Null, "no socket: the director must not reach the operator's sender");
            Assert.That(faults.Toggle(SenderFault.Dropout), Is.False);
            var sourceSection = console.GetSection<SourceSection>();
            Assert.That(sourceSection.ReopenShown, Is.False);
            Assert.That(sourceSection.ReopenHintLabel, Is.Null);
            Assert.That(sourceSection.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)), "the state is still shown");
            console.Tick(null);
            Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), "a director tick");

            // 표시를 끄면(역할 세션이 없어짐) 오퍼레이터 화면으로 돌아온다.
            bootstrap.MotionIsRemote = false;
            yield return null;
            Assert.That(faults.Shown, Is.True);
            Assert.That(faults.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(faults.Control, Is.Not.Null);
            Assert.That(sourceSection.ReopenShown, Is.True);
            Assert.That(sourceSection.ReopenHintLabel, Is.EqualTo(SourceSection.ExternalHintText));
        }

        [UnityTest]
        public IEnumerator Cut_ByButtonAndKeyboard_ChangesLiveShot()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleCutTest", source, 0, (b, c) => (bootstrap, console) = (b, c));
            var director = bootstrap.Director;
            var section = console.GetSection<CameraSection>();
            Assert.That(director.CurrentShot, Is.EqualTo(StageLayout.FirstShot));
            foreach (var shot in CameraSection.Shots)
                Assert.That(section.ButtonOf(shot).enabledSelf, Is.True, $"{shot} button");
            AssertLive(section, StageLayout.FirstShot);

            // 버튼
            Click(section.ButtonOf(StageShot.TwoShot));
            yield return null;
            Assert.That(director.CurrentShot, Is.EqualTo(StageShot.TwoShot));
            AssertLive(section, StageShot.TwoShot);
            yield return null; // 다음 LateUpdate에 브레인이 그 구도의 카메라로 간다
            Assert.That(director.Brain.ActiveVirtualCamera, Is.SameAs(director.Shots[StageShot.TwoShot]));

            // 키보드: 위 숫자 3, 숫자 패드 1
            var keyboard = InputSystem.AddDevice<Keyboard>();
            _devices.Add(keyboard);
            yield return PressKey(keyboard, Key.Digit3);
            Assert.That(director.CurrentShot, Is.EqualTo(StageShot.LowAngle));
            AssertLive(section, StageShot.LowAngle);
            yield return PressKey(keyboard, Key.Numpad1);
            Assert.That(director.CurrentShot, Is.EqualTo(StageShot.Wide));
            yield return PressKey(keyboard, Key.Digit2);
            Assert.That(director.CurrentShot, Is.EqualTo(StageShot.TwoShot));

            // 콘솔 밖에서 구도를 바꿔도 강조가 따라간다.
            director.CutToNext();
            yield return null;
            AssertLive(section, director.CurrentShot);
        }

        // 원격 디렉터가 컷하는 동안(#187): 무대의 잠금 표시만 읽어 카메라 버튼과 키를 끄고 누가 컷하는지 적는다.
        // Fusion 없이 무대 값만 바꾼다. 잠금이 풀리면 다시 누를 수 있다. 잠긴 동안의 틱은 할당하지 않는다.
        [UnityTest]
        public IEnumerator Cut_WhileTheStageCutsAreLocked_ButtonsAndKeysAreOff_UntilReleased()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleCutLockTest", source, 0, (b, c) => (bootstrap, console) = (b, c));
            var director = bootstrap.Director;
            var section = console.GetSection<CameraSection>();
            Assert.That(section.CaptionText, Is.EqualTo(CameraSection.KeysCaption));
            Assert.That(section.Locked, Is.False);

            bootstrap.CutsLocked = true;
            yield return null;
            Assert.That(section.Locked, Is.True);
            foreach (var shot in CameraSection.Shots)
                Assert.That(section.ButtonOf(shot).enabledSelf, Is.False, $"{shot} button is off while locked");
            Assert.That(section.CaptionText, Is.EqualTo(CameraSection.LockedCaption));
            Assert.That(section.Cut(StageShot.LowAngle), Is.False, "the console does not cut while locked");
            Assert.That(director.CurrentShot, Is.EqualTo(StageLayout.FirstShot));

            var keyboard = InputSystem.AddDevice<Keyboard>();
            _devices.Add(keyboard);
            yield return PressKey(keyboard, Key.Digit3);
            Assert.That(director.CurrentShot, Is.EqualTo(StageLayout.FirstShot), "keys do nothing while locked");

            // 잠근 쪽(역할 세션)은 무대 디렉터의 Cut을 그대로 부르고, 강조가 따라간다.
            director.Cut(StageShot.TwoShot);
            yield return null;
            AssertLive(section, StageShot.TwoShot);
            console.Tick(null);
            Assert.That(() => console.Tick(keyboard), Is.Not.AllocatingGCMemory(), "a locked tick");

            bootstrap.CutsLocked = false;
            yield return null;
            foreach (var shot in CameraSection.Shots)
                Assert.That(section.ButtonOf(shot).enabledSelf, Is.True, $"{shot} button is back");
            Assert.That(section.CaptionText, Is.EqualTo(CameraSection.KeysCaption));
            yield return PressKey(keyboard, Key.Digit3);
            Assert.That(director.CurrentShot, Is.EqualTo(StageShot.LowAngle), "the operator cuts again");
        }

        // 가상 키보드로 키를 눌렀다 뗀다. 이벤트는 다음 프레임 처음에 입력 시스템이 처리하고, 같은 프레임의
        // 콘솔 Update가 Keyboard.current(이벤트를 받아 지금 키보드가 된 가상 키보드)에서 읽는다.
        static IEnumerator PressKey(Keyboard keyboard, Key key)
        {
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
            yield return null;
            Assert.That(keyboard[key].isPressed, Is.True, $"{key} press did not reach the keyboard device");
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
        }

        static void AssertLive(CameraSection section, StageShot live)
        {
            foreach (var shot in CameraSection.Shots)
                Assert.That(section.ButtonOf(shot).ClassListContains(CameraSection.LiveClass), Is.EqualTo(shot == live),
                    $"{shot} button live highlight (live is {live})");
        }

        // 상태만 바꿔 보이는 입력(프레임은 내지 않는다). 콘솔이 상태에 따라 대기 자세를 권하는지 본다.
        sealed class StatusSource : IMotionSource
        {
            public MotionSourceStatus Status { get; set; } = MotionSourceStatus.Waiting;
            public string SourceId => "status-source";
            public bool TryReadLatest(MotionFrame destination) => false;
            public void Dispose() { }
        }

        // 대기 자세(#183): 버튼이 무대의 요청을 켜고 끄고, 켜면 강조한다. 입력이 멈춤·닫힘인 동안 꺼져 있으면
        // 경고색으로 권하기만 하고 스스로 누르지 않는다.
        [UnityTest]
        public IEnumerator StandbyButton_TogglesTheRequest_AndIsSuggestedWhileTheInputIsCut()
        {
            var source = new StatusSource();
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleStandbyTest", source, 0, (b, c) => (bootstrap, console) = (b, c));
            var section = console.GetSection<CleanupSection>();
            var button = section.StandbyButton;
            Assert.That(button, Is.Not.Null);
            Assert.That(button.enabledSelf, Is.True);
            Assert.That(bootstrap.StandbyPose, Is.False, "off by default");
            Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.False);
            Assert.That(button.ClassListContains(CleanupSection.SuggestClass), Is.False, "waiting is not a cut");

            foreach (var cut in new[] { MotionSourceStatus.Stalled, MotionSourceStatus.Stopped })
            {
                source.Status = cut;
                for (var i = 0; i < 5; i++) yield return null;
                Assert.That(button.ClassListContains(CleanupSection.SuggestClass), Is.True, $"{cut}: recommended");
                Assert.That(bootstrap.StandbyPose, Is.False, $"{cut}: never pressed automatically");
                Assert.That(bootstrap.Retargeter.Cleanup.Standby, Is.False);
            }

            Click(button);
            yield return null;
            Assert.That(bootstrap.StandbyPose, Is.True);
            Assert.That(bootstrap.Retargeter.Cleanup.Standby, Is.True);
            Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.True, "on is highlighted");
            Assert.That(button.ClassListContains(CleanupSection.SuggestClass), Is.False, "nothing to recommend once on");

            // 입력이 돌아와도 무대는 대기 자세를 풀지 않는다.
            source.Status = MotionSourceStatus.Receiving;
            for (var i = 0; i < 5; i++) yield return null;
            Assert.That(bootstrap.StandbyPose, Is.True);
            Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.True);

            Click(button);
            yield return null;
            Assert.That(bootstrap.StandbyPose, Is.False);
            Assert.That(bootstrap.Retargeter.Cleanup.Standby, Is.False);
            Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.False);
            Assert.That(button.ClassListContains(CleanupSection.SuggestClass), Is.False, "receiving: nothing to recommend");

            // 콘솔 밖에서 바꿔도 따라가고, SetStandby는 버튼과 같다.
            bootstrap.StandbyPose = true;
            yield return null;
            Assert.That(button.ClassListContains(CleanupSection.OnClass), Is.True);
            section.SetStandby(false);
            Assert.That(bootstrap.StandbyPose, Is.False);

            // 권하는 상태가 그대로인 틱은 할당하지 않는다.
            source.Status = MotionSourceStatus.Stalled;
            console.Tick(null);
            console.Tick(null);
            Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), "standby recommended, values unchanged");
        }

        // 기록(#183): 녹화를 받다가 송신기가 멈춰 입력이 "멈춤"이 된 무대(마지막 자세를 지키고, 콘솔이 대기 자세를
        // 경고색으로 권한다)와, 운영자가 "대기 자세"를 누르고 1초 넘게 지난 무대. 무대 카메라 위에 콘솔을 그린 1280x720 두 장.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_StandbyPose_RendersHeldAndStandby()
        {
            var port = PlayModeTestSupport.FreeUdpPort();
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            StageOutput output = null;
            yield return BuildStage("ConsoleStandbyEvidence", null, port, (b, c) =>
            {
                (bootstrap, console) = (b, c);
                output = b.gameObject.AddComponent<StageOutput>();
                output.ServerName = "VirtualLive Standby Evidence";
            });
            var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, port);
            _disposables.Add(sender);

            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            _destroy.Add(rt);
            var camera = bootstrap.Director.OutputCamera;
            var until = Time.realtimeSinceStartup + 2f;
            while (output.Overlay == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.That(output.Overlay, Is.Not.Null);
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

            const string outDir = "Logs/standby-pose";
            Directory.CreateDirectory(outDir);
            yield return RenderFor(4f);
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");
            var section = console.GetSection<CleanupSection>();

            sender.Dispose(); // 송신기가 멈춘다: 무대는 마지막 자세를 지킨다
            until = Time.realtimeSinceStartup + 5f;
            while (bootstrap.MotionSource.Status != MotionSourceStatus.Stalled && Time.realtimeSinceStartup < until)
                yield return RenderFor(0.1f);
            yield return RenderFor(0.5f);
            Assert.That(bootstrap.MotionSource.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(section.StandbyButton.ClassListContains(CleanupSection.SuggestClass), Is.True);
            SaveRt(rt, Path.Combine(outDir, "held.png"));

            Click(section.StandbyButton);
            yield return RenderFor(1.5f);
            Assert.That(bootstrap.Retargeter.Cleanup.StandbyWeight, Is.EqualTo(1f));
            Assert.That(section.StandbyButton.ClassListContains(CleanupSection.OnClass), Is.True);
            SaveRt(rt, Path.Combine(outDir, "standby.png"));
            camera.targetTexture = null;
        }

        static void SaveRt(RenderTexture rt, string path)
        {
            var tex = PlayModeTestSupport.ReadTexture(rt);
            PlayModeTestSupport.SavePng(tex, path);
            Object.Destroy(tex);
            Debug.Log($"[StandbyEvidence] {path}");
        }

        [UnityTest]
        public IEnumerator Tick_WhileReceivingAndOnKeys_DoesNotAllocate()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            yield return BuildStage("ConsoleAllocTest", source, 0, (b, c) => (bootstrap, console) = (b, c));
            using var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, source.Port);
            var deadline = Time.realtimeSinceStartup + 3f;
            while (source.Status != MotionSourceStatus.Receiving && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving));

            var keyboard = InputSystem.AddDevice<Keyboard>();
            _devices.Add(keyboard);
            console.Tick(keyboard); // 처음 한 번은 값이 바뀐다
            console.Tick(keyboard);
            Assert.That(() => console.Tick(keyboard), Is.Not.AllocatingGCMemory(), "no key, values unchanged");
            Assert.That(() => console.Tick(null), Is.Not.AllocatingGCMemory(), "no keyboard");
        }

        [UnityTest]
        public IEnumerator Evidence_Console_RendersOverStageCamera()
        {
            // 무대가 기본 입력을 직접 연다(장면과 같은 모습). 포트는 39600 대신 비어 있는 것을 고른다.
            var port = PlayModeTestSupport.FreeUdpPort();
            StageBootstrap bootstrap = null;
            OperatorConsole console = null;
            var output = (StageOutput)null;
            yield return BuildStage("ConsoleEvidence", null, port, (b, c) =>
            {
                (bootstrap, console) = (b, c);
                output = b.gameObject.AddComponent<StageOutput>();
                output.ServerName = "VirtualLive Console Evidence";
            });
            Assert.That(bootstrap.CanReopenMotion, Is.True);
            using var sender = new PlayModeTestSupport.RecordingSender(PlayModeTestSupport.RetargetRecordingPath, port);

            // 무대 카메라, 지연 표시, 콘솔을 같은 1280x720 RenderTexture에 그린다(무대 먼저, 패널은 지우지 않고 위에).
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            _destroy.Add(rt);
            var camera = bootstrap.Director.OutputCamera;
            var until = Time.realtimeSinceStartup + 2f;
            while (output.Overlay == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.That(output.Overlay, Is.Not.Null);
            camera.targetTexture = rt;
            foreach (var panel in new[] { output.Overlay.PanelSettings, console.PanelSettings })
            {
                panel.targetTexture = rt;
                panel.clearColor = false;
            }
            yield return PlayModeTestSupport.WaitForShaders(() => camera.Render());

            until = Time.realtimeSinceStartup + 3f; // 지연 창이 차고 소스가 받는 중이 될 때까지
            var panelsRendered = true;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                camera.Render();
                if (Application.isBatchMode) panelsRendered &= PlayModeTestSupport.RenderOffscreenPanels();
            }
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");

            Assert.That(console.GetSection<SourceSection>().StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
            Directory.CreateDirectory(OutputDir);
            var path = Path.Combine(OutputDir, "stage-with-console.png");
            var tex = PlayModeTestSupport.ReadTexture(rt);
            PlayModeTestSupport.SavePng(tex, path);
            // 콘솔 자리(왼쪽 위)는 반투명 패널과 글자가 얹혀 무대와 다르다: 패널 없이 같은 자리를 다시 그려 화소마다 비교한다.
            // 평균 밝기끼리 비교하면 어두운 패널과 그 뒤의 밝은 빛 막대가 서로 지워져 차이가 거의 0이 될 수 있다(#131).
            var withPanel = tex.GetPixels(40, 720 - 300, 200, 200);
            Object.Destroy(tex);
            camera.Render();
            var bare = PlayModeTestSupport.ReadTexture(rt);
            var withoutPanel = bare.GetPixels(40, 720 - 300, 200, 200);
            Object.Destroy(bare);
            float L(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            var diff = withPanel.Zip(withoutPanel, (a, b) => Mathf.Abs(L(a) - L(b))).Average();
            Debug.Log($"[ConsoleTest] {path}: console corner mean per-pixel luma difference {diff:0.000} (panel vs stage only)");
            Assert.That(diff, Is.GreaterThan(0.01f), "the console panel did not draw over the stage");
            camera.targetTexture = null;
        }
    }
}
