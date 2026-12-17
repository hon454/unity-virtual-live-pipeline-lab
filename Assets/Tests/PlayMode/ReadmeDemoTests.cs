using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// README 맨 위 영상 두 편(#124)을 프레임 단위로 그린다. 같은 송신기 출력 구간을 결함 없이(none) 한 번,
    /// M2 시연과 같은 결함(시드 0, 끊김 0.3:1.0, 왼팔 가림 0.4:1.5, 떨림 3도)을 넣어(mixed) 한 번 녹화한 파일
    /// (<c>Tools/make_fault_recordings.py</c>)을 쓴다.
    /// <para>
    /// 재생은 콘솔 스위치 튐(<see cref="ConsoleToggleTests"/>)과 같다. 30 fps 틱마다 그 시퀀스의 프레임을 넣고 무대의
    /// 클린업으로 읽어 두 아바타에 입힌 뒤 한 프레임 기다리고 무대 출력 카메라를 그린다. <c>Time.captureFramerate</c>를
    /// 30으로 둬서 클린업과 발 고정, 머리카락 흔들림이 모두 1/30초씩 나아간다. 그래서 부하와 상관없이, 보정을 끈 재생과
    /// 켠 재생의 같은 틱이 같은 입력 프레임이다.
    /// </para>
    /// </summary>
    public sealed class ReadmeDemoTests
    {
        public const string OutputDir = "Logs/readme-demo";
        const double TickSeconds = 1.0 / 30.0;
        // 재생 앞에 첫 프레임(결함 없음 녹화의 것)을 이만큼 넣어 자세를 잡고 머리카락이 가라앉기를 기다린다.
        // 결함 녹화의 첫 시퀀스가 끊김 안일 수 있어, 두 재생 모두 결함 없는 같은 자세에서 시작한다.
        const int WarmupTicks = 30;

        const int CleanWidth = 1280, CleanHeight = 720;
        const int SideWidth = 960, SideHeight = 540;
        const StageShot CorrectionShot = StageShot.TwoShot;

        readonly List<GameObject> _objects = new List<GameObject>();
        int _captureFramerate;

        [SetUp]
        public void SetUp() => _captureFramerate = Time.captureFramerate;

        [TearDown]
        public void TearDown()
        {
            Time.captureFramerate = _captureFramerate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        [Serializable]
        sealed class ManifestJson
        {
            public string clip;
            public int seed;
            public int start;
            public int count;
            public string dropout, occlusion, jitter, label;
        }

        static ManifestJson LoadManifest()
        {
            var path = Path.Combine(OutputDir, "manifest.json");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_fault_recordings.py --seed 0 --start 300 --count 600 " +
                              "--fault-dropout 0.3:1.0 --fault-occlusion left-arm:0.4:1.5 --fault-jitter all:3 " +
                              $"--kinds none mixed --out-dir {OutputDir} --label <라벨>`");
            return JsonUtility.FromJson<ManifestJson>(File.ReadAllText(path));
        }

        static Dictionary<uint, MotionFrame> LoadFrames(string kind) =>
            PlayModeTestSupport.LoadRecordingFrames(Path.Combine(OutputDir, kind + ".bytes"));

        static string FrameDir(string name)
        {
            var dir = Path.Combine(OutputDir, "frames", name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Evidence: 맨 위 영상. 결함 없는 녹화를 보정을 켠(기본) 무대로 재생하며 앞 절반은 Wide, 뒤 절반은 TwoShot으로 그린다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ReadmeDemo_RendersCleanStage()
        {
            var m = LoadManifest();
            var clean = LoadFrames("none");
            StageBootstrap stage = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, s) => (stage, source) = (b, s));
            var camera = stage.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            var dir = FrameDir("clean");
            var cutTick = m.count / 2;
            stage.Director.Cut(StageShot.Wide);
            yield return Play(stage, source, clean, clean, m, corrected: true, tick =>
            {
                PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(dir, $"f_{tick:000}.png"), CleanWidth, CleanHeight);
                if (tick == cutTick - 1) stage.Director.Cut(StageShot.TwoShot); // 다음 틱의 LateUpdate에 반영된다
            });
            Debug.Log($"[ReadmeDemo] clean: {m.count} frames (Wide 0..{cutTick - 1}, TwoShot {cutTick}..{m.count - 1}) in {dir}");
        }

        // Evidence: 보정 영상. 결함 녹화를 클린업(메우기, 떨림 필터)과 발 고정을 모두 끈 채 한 번, 모두 켠 채 한 번 재생하고
        // 같은 구도로 그린다. 두 재생의 같은 번호 PNG가 같은 틱이라 나란히 이으면 된다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ReadmeDemo_RendersCorrectionOffAndOn()
        {
            var m = LoadManifest();
            var clean = LoadFrames("none");
            var faulty = LoadFrames("mixed");
            StageBootstrap stage = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, s) => (stage, source) = (b, s));
            var camera = stage.Director.OutputCamera;
            stage.Director.Cut(CorrectionShot);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            foreach (var corrected in new[] { false, true })
            {
                var dir = FrameDir(corrected ? "on" : "off");
                yield return Play(stage, source, faulty, clean, m, corrected, tick =>
                    PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(dir, $"f_{tick:000}.png"), SideWidth, SideHeight));
                Debug.Log($"[ReadmeDemo] correction {(corrected ? "on" : "off")}: {m.count} frames of {CorrectionShot} in {dir}");
            }
        }

        IEnumerator BuildStage(Action<StageBootstrap, PlayModeTestSupport.SteppedSource> done)
        {
            Time.captureFramerate = 30;
            var host = new GameObject("ReadmeDemo");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("readme-demo");
            bootstrap.MotionSource = source; // 기본 UDP 입력을 열지 않게
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            bootstrap.Retargeter.Source = null; // 테스트가 틱마다 무대의 클린업으로 읽어 직접 입힌다
            done(bootstrap, source);
        }

        // 한 번의 재생. corrected면 클린업·떨림 필터·발 고정을 모두 켜고, 아니면 모두 끈다(운영자 콘솔의 세 스위치).
        // 앞에 결함 없는 첫 프레임으로 WarmupTicks만큼 자세를 잡은 뒤, 틱 0부터 afterTick을 부른다.
        IEnumerator Play(StageBootstrap stage, PlayModeTestSupport.SteppedSource source, Dictionary<uint, MotionFrame> frames,
            Dictionary<uint, MotionFrame> clean, ManifestJson m, bool corrected, Action<int> afterTick)
        {
            stage.CleanMotion = corrected;
            stage.SmoothMotion = corrected;
            stage.LockFeet = corrected;
            stage.Retargeter.Cleanup.Reset();
            stage.FootLock.ResetState();
            Assert.That(clean.TryGetValue((uint)m.start, out var first), Is.True, $"no clean frame {m.start}");
            var output = new MotionFrame();
            for (var tick = -WarmupTicks; tick < m.count; tick++)
            {
                var now = (tick + WarmupTicks) * TickSeconds;
                var frame = tick < 0 ? first : frames.TryGetValue((uint)(m.start + tick), out var f) ? f : null;
                if (frame != null)
                {
                    frame.ReceiveTime = now;
                    source.Push(frame);
                }
                if (stage.Retargeter.Cleanup.TryRead(source, now, output)) stage.Retargeter.Apply(output);
                yield return null; // UniVRM이 실제 뼈를 쓰고 발 고정이 고친 뒤
                if (tick >= 0) afterTick(tick);
            }
        }
    }
}
