using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 콘솔의 클린업·보정 스위치를 같은 녹화에서 켜고 끌 때 무대가 튀지 않는지 본다(#93, measurement.md "스위치 튐").
    /// <para>
    /// 결함이 섞인 녹화 12초(<c>Tools/make_fault_recordings.py</c>)를 30 fps 틱마다 무대의 클린업으로 읽어 두
    /// 아바타에 입히고 한 프레임 기다린 뒤 관절 위치를 읽는다(<c>Time.captureFramerate</c> 30, 발 고정의 deltaTime도
    /// 1/30초). 한 번은 콘솔 버튼을 정해 둔 틱에 눌러 가며, 나머지는 스위치를 하나씩 끈 채로 처음부터 끝까지 돈다.
    /// </para>
    /// <para>
    /// 튐: 스위치를 누른 틱부터 15틱 동안, 누른 재생의 틱 사이 관절 이동이 누르기 전 상태와 누른 뒤 상태로 내내 돈
    /// 두 재생 중 빠른 쪽보다 얼마나 더 큰지(넘침, cm/프레임). 섞지 않고 바로 바꾸면 두 상태의 자세 차이(필터 지연,
    /// 떨림, 발 고정의 보정)가 그 틱에 한 번에 더해져 넘침이 그 차이만큼 된다.
    /// </para>
    /// </summary>
    public sealed class ConsoleToggleTests
    {
        public const string OutputDir = "Logs/console-toggles";
        const double TickSeconds = 1.0 / 30.0;
        const int WindowTicks = 15;
        // 넘침의 상한은 스위치마다 다르다. 섞지 않으면 두 상태의 자세 차이 전부(100%)가 한 프레임에 더해진다.
        // 메우기·떨림 필터는 회전을 선형으로 섞어 9프레임에 고르게 나누므로 넘침이 거의 0이다: 차이의 10% + 0.5 mm.
        // 예전 코드(#93 이전)는 틱 105에서 차이 0.51 cm에 0.36 cm를 넘쳐 이 상한에 걸린다.
        // 발 고정은 다리 IK가 선형이 아니라 가운데 프레임에 차이의 30% 가까이 몰린다: 차이의 34%.
        // 예전 0.15초 섞기는 차이의 36~38%(틱 195·240)라 이 상한에 걸린다.
        const float LinearGapShare = 0.1f;
        const float LinearFloor = 0.0005f;
        const float FeetGapShare = 0.34f;

        /// <summary>스위치를 누른 뒤 넘침이 넘지 말아야 할 값(m).</summary>
        public static float ExcessLimit(Switch s, float stateGap) =>
            s == Switch.Feet ? FeetGapShare * stateGap : LinearGapShare * stateGap + LinearFloor;

        public enum Switch { Smooth, Clean, Feet }

        /// <summary>누르는 틱과 스위치, 누른 뒤 상태. 한 번에 하나만 꺼져 있다.</summary>
        public static readonly (int Tick, Switch Switch, bool On)[] Schedule =
        {
            (15, Switch.Smooth, false), (21, Switch.Smooth, true), // 0.3초 안에 다시 켬(PR #84 검증 메모)
            (30, Switch.Smooth, false), (75, Switch.Smooth, true), // 떨림 구간(틱 2~61) 안팎
            (105, Switch.Clean, false), (150, Switch.Clean, true), // 떨림 구간(틱 122~181)에서 클린업 끔
            (165, Switch.Clean, false), (169, Switch.Clean, true), // 섞는 도중에 다시 켬
            (195, Switch.Feet, false), (240, Switch.Feet, true),
            (290, Switch.Clean, false), (318, Switch.Clean, true), // 끊김(틱 283~312) 도중에 끄고 돌아온 뒤 켬
            (330, Switch.Feet, false), (334, Switch.Feet, true),
            (345, Switch.Smooth, false), (348, Switch.Smooth, true),
        };

        static readonly HumanBodyBones[] Joints =
        {
            HumanBodyBones.Hips, HumanBodyBones.Head,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
        };

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<Object> _destroy = new List<Object>();
        int _captureFramerate;

        [SetUp]
        public void SetUp() => _captureFramerate = Time.captureFramerate;

        [TearDown]
        public void TearDown()
        {
            Time.captureFramerate = _captureFramerate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var o in _destroy) if (o != null) Object.Destroy(o);
            _destroy.Clear();
        }

        [Serializable]
        sealed class ManifestJson
        {
            public string clip;
            public int seed;
            public int start;
            public int count;
            public string label;
        }

        static ManifestJson LoadManifest()
        {
            var path = Path.Combine(OutputDir, "manifest.json");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_fault_recordings.py --seed 12 --start 3800 --count 360 " +
                              $"--kinds mixed --out-dir {OutputDir} --label <라벨>`");
            var m = JsonUtility.FromJson<ManifestJson>(File.ReadAllText(path));
            Assert.That(m.count, Is.GreaterThan(Schedule.Max(e => e.Tick) + 10), "the recording is shorter than the schedule");
            return m;
        }

        IEnumerator BuildStage(Action<StageBootstrap, OperatorConsole, PlayModeTestSupport.SteppedSource> done)
        {
            Time.captureFramerate = 30;
            var host = new GameObject("ConsoleToggles");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("recording-mixed");
            bootstrap.MotionSource = source; // 기본 UDP 입력을 열지 않게
            var console = host.AddComponent<OperatorConsole>();
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            bootstrap.Retargeter.Source = null; // 테스트가 틱마다 무대의 클린업으로 읽어 직접 입힌다
            yield return null;
            Assert.That(console.GetSection<CleanupSection>(), Is.Not.Null);
            done(bootstrap, console, source);
        }

        static void Click(Button button)
        {
            Assert.That(button.enabledInHierarchy, Is.True, $"{button.name} is disabled");
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }

        static Button ButtonOf(CleanupSection section, Switch which) =>
            which == Switch.Smooth ? section.SmoothButton : which == Switch.Clean ? section.CleanButton : section.FeetButton;

        static bool StateOf(StageBootstrap stage, Switch which) =>
            which == Switch.Smooth ? stage.SmoothMotion : which == Switch.Clean ? stage.CleanMotion : stage.LockFeet;

        // 한 번의 재생. off가 있으면 그 스위치를 끈 채로 돌고, toggle이면 Schedule대로 콘솔 버튼을 누른다.
        // 틱마다 [아바타 × 관절]의 세계 위치를 돌려준다.
        IEnumerator Play(StageBootstrap stage, OperatorConsole console, PlayModeTestSupport.SteppedSource source,
            Dictionary<uint, MotionFrame> frames, ManifestJson m, Switch? off, bool toggle, Vector3[][] positions,
            Action<int> afterTick = null)
        {
            stage.CleanMotion = off != Switch.Clean;
            stage.SmoothMotion = off != Switch.Smooth;
            stage.LockFeet = off != Switch.Feet;
            stage.Retargeter.Cleanup.Reset();
            stage.FootLock.ResetState();
            var section = console.GetSection<CleanupSection>();
            var avatars = stage.Rig.Avatars;
            var output = new MotionFrame();
            var next = 0;
            for (var tick = 0; tick < m.count; tick++)
            {
                while (toggle && next < Schedule.Length && Schedule[next].Tick == tick)
                {
                    var e = Schedule[next++];
                    Assert.That(StateOf(stage, e.Switch), Is.Not.EqualTo(e.On), $"tick {tick}: {e.Switch} already {e.On}");
                    Click(ButtonOf(section, e.Switch));
                    Assert.That(StateOf(stage, e.Switch), Is.EqualTo(e.On), $"tick {tick}: {e.Switch} button did not switch");
                }
                var now = tick * TickSeconds;
                if (frames.TryGetValue((uint)(m.start + tick), out var frame))
                {
                    frame.ReceiveTime = now;
                    source.Push(frame);
                }
                if (stage.Retargeter.Cleanup.TryRead(source, now, output)) stage.Retargeter.Apply(output);
                yield return null; // UniVRM이 실제 뼈를 쓰고 발 고정이 고친 뒤
                var p = positions[tick] = new Vector3[avatars.Count * Joints.Length];
                for (var a = 0; a < avatars.Count; a++)
                {
                    var humanoid = avatars[a].Instance.Humanoid;
                    for (var j = 0; j < Joints.Length; j++)
                        p[a * Joints.Length + j] = humanoid.GetBoneTransform(Joints[j]).position;
                }
                afterTick?.Invoke(tick);
            }
        }

        // 틱 t−1에서 t로 가장 많이 움직인 관절의 이동(m)과 그 관절([아바타 × 관절] 칸). t = 0은 0.
        static float Step(Vector3[][] p, int t) => Step(p, t, out _);

        static float Step(Vector3[][] p, int t, out int joint)
        {
            joint = -1;
            if (t <= 0) return 0f;
            var max = 0f;
            for (var j = 0; j < p[t].Length; j++)
            {
                var d = (p[t][j] - p[t - 1][j]).magnitude;
                if (d <= max) continue;
                max = d;
                joint = j;
            }
            return max;
        }

        static string JointName(int index) => index < 0 ? "-" : $"{(index / Joints.Length == 0 ? "A" : "C")} {Joints[index % Joints.Length]}";

        public struct EventResult
        {
            public int Tick;
            public Switch Switch;
            public bool On;
            public float Excess; // m/프레임
            public int ExcessTick;
            public string Joint; // 누른 재생에서 그 틱에 가장 많이 움직인 관절
            public float StateGap; // 누른 틱에 두 상태 재생의 자세 차이(가장 먼 관절, m). 섞지 않으면 한 프레임에 이만큼 튄다
            public float ToggledStep, StateStep; // 그 틱의 값
        }

        [UnityTest, Explicit("Measurement: see measurement.md \"스위치 튐\""), Category("Measurement")]
        public IEnumerator ConsoleToggles_SameRecording_DoNotPop()
        {
            var m = LoadManifest();
            var frames = PlayModeTestSupport.LoadRecordingFrames(Path.Combine(OutputDir, "mixed.bytes"));
            StageBootstrap stage = null;
            OperatorConsole console = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, c, s) => (stage, console, source) = (b, c, s));

            var allOn = new Vector3[m.count][];
            yield return Play(stage, console, source, frames, m, null, false, allOn);
            var offRuns = new Dictionary<Switch, Vector3[][]>();
            foreach (Switch which in Enum.GetValues(typeof(Switch)))
            {
                var run = new Vector3[m.count][];
                yield return Play(stage, console, source, frames, m, which, false, run);
                offRuns[which] = run;
            }
            var toggled = new Vector3[m.count][];
            yield return Play(stage, console, source, frames, m, null, true, toggled);

            var results = new List<EventResult>();
            foreach (var e in Schedule)
            {
                var r = new EventResult { Tick = e.Tick, Switch = e.Switch, On = e.On, Excess = float.MinValue };
                var other = offRuns[e.Switch];
                for (var j = 0; j < allOn[e.Tick].Length; j++)
                    r.StateGap = Mathf.Max(r.StateGap, (allOn[e.Tick][j] - other[e.Tick][j]).magnitude);
                for (var t = e.Tick; t < Mathf.Min(m.count, e.Tick + WindowTicks); t++)
                {
                    var bound = Mathf.Max(Step(allOn, t), Step(other, t));
                    var excess = Step(toggled, t) - bound;
                    if (excess <= r.Excess) continue;
                    r.Excess = excess;
                    r.ExcessTick = t;
                    r.ToggledStep = Step(toggled, t, out var joint);
                    r.Joint = JointName(joint);
                    r.StateStep = bound;
                }
                results.Add(r);
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[ConsoleToggles] tick {0} {1} {2}: excess {3:0.00} cm/frame at tick {4} (toggled {5:0.00} {7}, states {6:0.00}), state gap {8:0.00} cm",
                    r.Tick, r.Switch, r.On ? "on" : "off", r.Excess * 100f, r.ExcessTick, r.ToggledStep * 100f, r.StateStep * 100f, r.Joint,
                    r.StateGap * 100f));
            }
            Directory.CreateDirectory(OutputDir);
            File.WriteAllText(Path.Combine(OutputDir, "results.md"), Markdown(m, results));
            File.WriteAllText(Path.Combine(OutputDir, "results.csv"), Csv(results));
            Debug.Log("[ConsoleToggles] wrote " + Path.Combine(OutputDir, "results.md"));

            foreach (var r in results)
                Assert.That(r.Excess, Is.LessThan(ExcessLimit(r.Switch, r.StateGap)),
                    $"tick {r.Tick} {r.Switch} {(r.On ? "on" : "off")}: popped (state gap {r.StateGap * 100f:0.00} cm)");
        }

        static string SwitchName(Switch s) => s == Switch.Smooth ? "떨림 필터" : s == Switch.Clean ? "메우기" : "발 고정";

        static string Markdown(ManifestJson m, List<EventResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 콘솔 스위치 튐");
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "녹화: `{0}` 시퀀스 {1}~{2}, 시드 {3}, 결함 섞음, 라벨 `{4}`. 재는 법: measurement.md \"스위치 튐\".",
                m.clip, m.start, m.start + m.count - 1, m.seed, m.label));
            sb.AppendLine();
            sb.AppendLine("| 틱 | 스위치 | 바꿈 | 두 상태 자세 차이(cm) | 넘침 최대(cm/프레임) | 그 틱 | 누른 재생 이동 | 그 관절 | 두 상태 중 큰 이동 |");
            sb.AppendLine("| ---: | --- | --- | ---: | ---: | ---: | ---: | --- | ---: |");
            foreach (var r in results)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {8:0.00} | {3:0.00} | {4} | {5:0.00} | {7} | {6:0.00} |",
                    r.Tick, SwitchName(r.Switch), r.On ? "켬" : "끔", r.Excess * 100f, r.ExcessTick, r.ToggledStep * 100f, r.StateStep * 100f, r.Joint,
                    r.StateGap * 100f));
            return sb.ToString();
        }

        static string Csv(List<EventResult> results)
        {
            var sb = new StringBuilder("tick,switch,on,state_gap_cm,excess_cm,excess_tick,toggled_step_cm,joint,state_step_cm\n");
            foreach (var r in results)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{8:0.000},{3:0.000},{4},{5:0.000},{7},{6:0.000}",
                    r.Tick, r.Switch, r.On ? 1 : 0, r.Excess * 100f, r.ExcessTick, r.ToggledStep * 100f, r.StateStep * 100f, r.Joint,
                    r.StateGap * 100f));
            return sb.ToString();
        }

        // Evidence: 위와 같은 녹화를 콘솔 버튼을 누르며 재생하고, 무대 카메라와 콘솔을 한 그림에 그린다.
        // 1920×1080, 2틱마다(15 fps) frames/f_NNN.png. 버튼의 강조가 그 틱의 스위치 상태다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ConsoleToggles_RendersFrames()
        {
            var m = LoadManifest();
            var frames = PlayModeTestSupport.LoadRecordingFrames(Path.Combine(OutputDir, "mixed.bytes"));
            StageBootstrap stage = null;
            OperatorConsole console = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, c, s) => (stage, console, source) = (b, c, s));

            var rt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
            _destroy.Add(rt);
            var camera = stage.Director.OutputCamera;
            camera.targetTexture = rt;
            console.PanelSettings.targetTexture = rt;
            console.PanelSettings.clearColor = false;
            // 테스트가 녹화를 틱마다 직접 입혀 무대의 입력 칸은 "없음"이다. 그림에서는 입력 칸을 뺀다.
            console.GetSection<SourceSection>().Root.style.display = DisplayStyle.None;
            yield return PlayModeTestSupport.WaitForShaders(() => camera.Render());

            var dir = Path.Combine(OutputDir, "frames");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var panelsRendered = true;
            var positions = new Vector3[m.count][];
            yield return Play(stage, console, source, frames, m, null, true, positions, tick =>
            {
                if (tick % 2 != 0) return;
                console.Tick(null); // 이 틱에 누른 버튼의 강조를 그리기 전에 반영한다
                camera.Render();
                if (Application.isBatchMode) panelsRendered &= PlayModeTestSupport.RenderOffscreenPanels();
                var tex = PlayModeTestSupport.ReadTexture(rt);
                PlayModeTestSupport.SavePng(tex, Path.Combine(dir, $"f_{tick / 2:000}.png"));
                Object.Destroy(tex);
            });
            camera.targetTexture = null;
            if (!panelsRendered) Assert.Ignore("UI Toolkit internals changed; cannot draw the panels in batch mode");
            Debug.Log($"[ConsoleToggles] wrote {m.count / 2} frames to {dir}");
        }
    }
}
