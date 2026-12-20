using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 무대를 프레임 단위로 그려 PNG로 남기는 기록 촬영(Docs/Evidence). 모두 Explicit이라 이름으로 골라야 돈다.
    /// 자세를 프레임마다 확정한 뒤 그리므로 부하와 상관없이 같은 프레임이 나온다. 입력을 넣는 길은 둘이다.
    /// <list type="bullet">
    /// <item>UDP: 녹화 패킷을 루프백 UDP로 무대의 입력에 보내고, 리타기터가 그 시퀀스를 입힐 때까지 기다린다.
    /// 받는 길이 실제 송신과 같아 태그 <c>m2</c> 같은 옛 무대에도 붙여 돌릴 수 있다.</item>
    /// <item>틱: 30 fps 틱마다 그 시퀀스의 프레임을 넣고 무대의 클린업으로 읽어 입힌다. <c>Time.captureFramerate</c>를
    /// 30으로 둬서 클린업과 발 고정, 머리카락 흔들림이 모두 1/30초씩 나아간다. 보정을 끈 재생과 켠 재생의 같은 틱이
    /// 같은 입력 프레임이다.</item>
    /// </list>
    /// 녹화와 PNG는 <c>Logs/</c>에 쓰고 커밋하지 않는다. 만드는 명령은 Environment.md와 Evidence 연대표에 있다.
    /// </summary>
    public sealed class EvidenceCaptureTests
    {
        readonly List<IDisposable> _disposables = new List<IDisposable>();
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
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
        }

        // ---------- UDP로 넣는 촬영 ----------

        // 두 아바타가 처음 같은 안무를 추는 장면(#9)을 고정 카메라(Wide)로 남긴다. 녹화가 없으면 건너뛴다.
        const string FirstDanceDir = "Logs/retarget-evidence";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_FirstDance_RendersWideShotFrames()
        {
            var path = Path.Combine(FirstDanceDir, "recording.bytes");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_retarget_recording.py --start 360 --count 90 --step 2 --out {path}`");
            var recording = PlayModeTestSupport.Recording.Load(path);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);
            stage.Bootstrap.Director.Cut(StageShot.Wide);

            var frameDir = PlayModeTestSupport.FreshFrameDir(Path.Combine(FirstDanceDir, "frames"));
            // 첫 프레임으로 자세를 잡고 셰이더 컴파일을 기다린다.
            yield return stage.Send(recording, 0);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(stage.Camera));

            yield return stage.RenderFrames(recording, frameDir, 960, 540);
            Debug.Log($"[Evidence] first dance: {recording.Frames.Count} frames in {frameDir}");
        }

        // 다듬기 전후 비교(#26). 커밋한 고정값 녹화의 한 프레임으로 자세를 고정하고, 정해 둔 구도마다 1920x1080으로
        // 그린다. 같은 프레임, 같은 카메라라 전후를 나란히 볼 수 있다. StageTests가 같은 프레임 번호로 밝기를 잰다.
        public const int PolishFrameIndex = 20;
        const string PolishDir = "Logs/polish";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_Polish_RendersEachShotOnFixedFrame()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);
            var camera = stage.Camera;
            var director = stage.Bootstrap.Director;

            yield return stage.Send(recording, PolishFrameIndex);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            Directory.CreateDirectory(PolishDir);
            foreach (var spec in StageLayout.Shots)
            {
                director.Cut(spec.Shot);
                // 자세는 그대로 두고(같은 프레임을 다시 보내) 컷이 LateUpdate에 반영되기를 기다린다.
                yield return stage.Send(recording, PolishFrameIndex);
                for (var i = 0; i < 3; i++) yield return null;
                PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(PolishDir, $"{spec.Shot}.png"), 1920, 1080);
            }
            director.Cut(StageShot.TwoShot);
            yield return stage.Send(recording, PolishFrameIndex);
            for (var i = 0; i < 3; i++) yield return null;
            SaveTwoShotCloseUp(camera, stage.Bootstrap.Rig, Path.Combine(PolishDir, "TwoShotClose.png"));
            Debug.Log($"[Evidence] polish: frame {recording.Frames[PolishFrameIndex].Sequence}, " +
                      $"{StageLayout.Shots.Length} shots and a close-up in {PolishDir}");
        }

        // 다듬기 렌더 비용(#254): 다듬기 촬영과 같은 프레임에서 구도마다 무대 카메라를 1920x1080 RenderTexture에 여러 번 그리고,
        // 한 번 그릴 때마다 GPU가 끝낼 때까지 기다린 벽시계 시간을 잰다. 다른 세션의 부하는 시간을 늘리기만 하므로
        // 최소값을 전후 비교에 쓴다(measurement.md "렌더 비용"). 표는 Logs/render-cost/results.md다.
        const string RenderCostDir = "Logs/render-cost";
        const int RenderCostWarmup = 30;
        const int RenderCostSamples = 300;

        [UnityTest, Explicit("Measurement"), Category("Measurement")]
        public IEnumerator Measure_StageRenderCost_WritesTable()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);
            var camera = stage.Camera;
            var director = stage.Bootstrap.Director;
            yield return stage.Send(recording, PolishFrameIndex);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            var rt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
            var previousTarget = camera.targetTexture;
            var samples = new double[RenderCostSamples];
            var rows = new List<string>();
            var watch = new System.Diagnostics.Stopwatch();
            try
            {
                foreach (var spec in StageLayout.Shots)
                {
                    director.Cut(spec.Shot);
                    yield return stage.Send(recording, PolishFrameIndex);
                    for (var i = 0; i < 3; i++) yield return null;
                    camera.targetTexture = rt;
                    for (var i = -RenderCostWarmup; i < RenderCostSamples; i++)
                    {
                        UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
                        watch.Restart();
                        camera.Render();
                        UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
                        watch.Stop();
                        if (i >= 0) samples[i] = watch.Elapsed.TotalMilliseconds;
                    }
                    camera.targetTexture = previousTarget;
                    var sorted = samples.OrderBy(s => s).ToArray();
                    double Q(double q) => sorted[(int)Math.Round(q * (sorted.Length - 1))];
                    rows.Add($"| {spec.Shot} | {sorted[0]:0.00} | {Q(0.5):0.00} | {Q(0.95):0.00} | {sorted.Length} |");
                }
            }
            finally
            {
                camera.targetTexture = previousTarget;
                Object.Destroy(rt);
            }

            Directory.CreateDirectory(RenderCostDir);
            var device = $"{SystemInfo.processorType}, {SystemInfo.graphicsDeviceName}, {SystemInfo.operatingSystem}";
            var lines = new List<string>
            {
                $"- 기기: {device}",
                $"- 모드: batch 모드 PlayMode, 무대 카메라를 1920x1080 RenderTexture에 그림(후처리·그림자·SMAA 포함, UI 없음)",
                $"- 입력: retarget_short_clip.bytes 시퀀스 {recording.Frames[PolishFrameIndex].Sequence} 고정 자세",
                $"- 표본: 구도마다 {RenderCostWarmup}번 버린 뒤 {RenderCostSamples}번, 한 번마다 그리기 + GPU 완료 대기(ms)",
                "",
                "| 구도 | 최소 | 중앙 | p95 | 표본 |",
                "| --- | --- | --- | --- | --- |",
            };
            lines.AddRange(rows);
            File.WriteAllLines(Path.Combine(RenderCostDir, "results.md"), lines);
            Debug.Log("[RenderCost]\n" + string.Join("\n", lines));
        }

        // 투샷 근접(#134): 근접 카메라 자리(CloseUpPosition)에서 화각만 좁혀 화면 왼쪽 아바타(SampleC, 짧은 검은 머리)의 머리와 어깨를 그린다.
        // 림 조명이 머리 가장자리에 닿는지 본다. 카메라 값은 그린 뒤 되돌린다(다음 LateUpdate에 감독이 다시 잡는다).
        public const float CloseUpFieldOfView = 12f;
        const string CloseUpAvatar = "SampleC";

        static void SaveTwoShotCloseUp(Camera camera, StageRig rig, string path)
        {
            var avatar = rig.Avatars.Single(a => a.Spec.Name == CloseUpAvatar);
            var head = avatar.Instance.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            SaveCloseUp(camera, head.position + new Vector3(0f, 0.02f, 0f), path);
        }

        // 근접 카메라 자리. 투샷 구도를 옮긴 #31 전의 투샷 카메라 자리에 고정해, 구도가 바뀌어도 근접 크기가 같다.
        static readonly Vector3 CloseUpPosition = new Vector3(0f, 1.3f, 3.0f);

        static void SaveCloseUp(Camera camera, Vector3 target, string path)
        {
            Debug.Log($"[Evidence] close-up target {target}");
            var (position, rotation, fov) = (camera.transform.position, camera.transform.rotation, camera.fieldOfView);
            camera.transform.position = CloseUpPosition;
            camera.transform.rotation = Quaternion.LookRotation(target - CloseUpPosition);
            camera.fieldOfView = CloseUpFieldOfView;
            camera.aspect = 16f / 9f;
            PlayModeTestSupport.SaveCameraPng(camera, path, 1920, 1080);
            camera.ResetAspect();
            camera.transform.position = position;
            camera.transform.rotation = rotation;
            camera.fieldOfView = fov;
        }

        // M4 다듬기(#31). 다듬기 전후를 같은 프레임, 같은 카메라로 남긴다.
        // - 팔을 위로 뻗은 프레임(고정값 녹화 15번째, 시퀀스 420)을 투샷으로: 손끝이 화면 안에 남는지.
        // - 안무 첫머리 프레임을 투샷으로, 그리고 SampleA의 반바지 근접: 양면 재질 뒷면의 연보라 림 조각.
        //   투샷 근접(TwoShotClose)의 후드 안쪽도 같은 조각이다.
        // 근접은 SaveCloseUp의 고정 자리에서 그린다.
        public const int ArmsUpFrameIndex = 14;
        const string ShortsAvatar = "SampleA";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_M4Polish_RendersArmsUpAndBackFaces()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);
            var camera = stage.Camera;
            stage.Bootstrap.Director.Cut(StageShot.TwoShot);
            yield return stage.Send(recording, ArmsUpFrameIndex);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            Directory.CreateDirectory(PolishDir);
            yield return Settle(stage, recording, ArmsUpFrameIndex);
            PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(PolishDir, "TwoShot_ArmsUp.png"), 1920, 1080);

            yield return Settle(stage, recording, DanceStartFrameIndex);
            PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(PolishDir, "DanceStart_TwoShot.png"), 1920, 1080);
            var shorts = stage.Bootstrap.Rig.Avatars.Single(a => a.Spec.Name == ShortsAvatar).Instance.GetComponent<Animator>();
            SaveCloseUp(camera, shorts.GetBoneTransform(HumanBodyBones.Hips).position + new Vector3(0f, -0.1f, 0f),
                Path.Combine(PolishDir, "DanceStart_ShortsClose.png"));
            Debug.Log($"[Evidence] m4 polish: arms up frame {recording.Frames[ArmsUpFrameIndex].Sequence}, " +
                      $"dance start frame {recording.Frames[DanceStartFrameIndex].Sequence} in {PolishDir}");
        }

        // 같은 프레임을 몇 번 다시 보내 머리카락 흔들림을 가라앉히고, 컷이 LateUpdate에 반영되기를 기다린다.
        static IEnumerator Settle(UdpStage stage, PlayModeTestSupport.Recording recording, int index)
        {
            for (var i = 0; i < 10; i++) yield return stage.Send(recording, index);
            for (var i = 0; i < 3; i++) yield return null;
        }

        // 안무 첫머리(#126). 짧은 클립은 처음 약 9초 동안 무대 중심보다 1.9 m 뒤에 서 있다.
        // 그 자리의 한 프레임(시퀀스 90)을 Wide 구도로 그린다. 조명이 그 깊이까지 닿는지 전후로 본다.
        public const int DanceStartFrameIndex = 3;

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_DanceStart_RendersWideShotAtBackOfStage()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);
            var camera = stage.Camera;

            stage.Bootstrap.Director.Cut(StageShot.Wide);
            yield return stage.Send(recording, DanceStartFrameIndex);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));
            yield return stage.Send(recording, DanceStartFrameIndex);
            for (var i = 0; i < 3; i++) yield return null;

            Directory.CreateDirectory(PolishDir);
            var path = Path.Combine(PolishDir, "DanceStart_Wide.png");
            PlayModeTestSupport.SaveCameraPng(camera, path, 1920, 1080);
            Debug.Log($"[Evidence] dance start: frame {recording.Frames[DanceStartFrameIndex].Sequence} in {path}");
        }

        // M3 전후 영상(#128). Logs/에 만든 녹화를 구도마다 처음부터 끝까지 재생하며 프레임마다 PNG로 남긴다.
        // 태그 m2의 무대(전)에서도 같은 메서드를 붙여 돌려 두 버전의 프레임을 나란히 잇는다. 녹화가 없으면 건너뛴다.
        const string M3DemoDir = "Logs/m3-demo";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_M3Demo_RendersShotFrames()
        {
            var path = Path.Combine(M3DemoDir, "recording.bytes");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_retarget_recording.py --start 180 --count 300 --step 1 --out {path}`");
            var recording = PlayModeTestSupport.Recording.Load(path);
            UdpStage stage = null;
            yield return BuildUdpStage(s => stage = s);

            yield return stage.Send(recording, 0);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(stage.Camera));

            foreach (var spec in StageLayout.Shots)
            {
                var frameDir = PlayModeTestSupport.FreshFrameDir(Path.Combine(M3DemoDir, "frames", spec.Shot.ToString()));
                stage.Bootstrap.Director.Cut(spec.Shot);
                // 첫 프레임으로 자세를 다시 잡고 머리카락 흔들림이 가라앉기를 기다린다.
                for (var i = 0; i < 10; i++) yield return stage.Send(recording, 0);

                yield return stage.RenderFrames(recording, frameDir, 960, 540);
                Debug.Log($"[Evidence] m3 demo: {recording.Frames.Count} frames of {spec.Shot} in {frameDir}");
            }
        }

        // VMC Performer 역할 도구의 입력(#238, PR #268): 다리를 identity로, Hips를 0.508 m 높이로 보내는 도구의 데이터그램을
        // VmcToolStageTests와 같은 길(VmcPoseState와 변환기)로 넣고, 두 아바타가 무릎을 펴고 선 무대를 구도마다 1280x720으로 그린다.
        // 첫 프레임부터 대기 자세라 섞기는 없다. 발 고정이 자리 잡도록 0.5초 기다린 뒤 그린다.
        const string VmcToolDir = "Logs/vmc-tool-after";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_VmcToolHips_RendersStraightKnees()
        {
            StageBootstrap bootstrap = null;
            yield return BuildStage("EvidenceVmcToolStage", new VmcToolStageTests.ToolSource(), b => bootstrap = b);
            var camera = bootstrap.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));
            var until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;

            Directory.CreateDirectory(VmcToolDir);
            foreach (var spec in StageLayout.Shots)
            {
                bootstrap.Director.Cut(spec.Shot);
                for (var i = 0; i < 3; i++) yield return null;
                PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(VmcToolDir, $"{spec.Shot}.png"), 1280, 720);
            }
            foreach (var avatar in bootstrap.Rig.Avatars)
            {
                var knee = Vector3.Angle(
                    PlayModeTestSupport.Bone(avatar, HumanBodyBones.LeftUpperLeg).position - PlayModeTestSupport.Bone(avatar, HumanBodyBones.LeftLowerLeg).position,
                    PlayModeTestSupport.Bone(avatar, HumanBodyBones.LeftFoot).position - PlayModeTestSupport.Bone(avatar, HumanBodyBones.LeftLowerLeg).position);
                var hips = avatar.Instance.transform.InverseTransformPoint(PlayModeTestSupport.Bone(avatar, HumanBodyBones.Hips).position);
                Debug.Log($"[Evidence] vmc tool {avatar.Spec.Name}: knee {knee:0.0}°, hips local y {hips.y:0.000} m");
            }
            Debug.Log($"[Evidence] vmc tool: {StageLayout.Shots.Length} shots in {VmcToolDir}");
        }

        // ---------- 틱마다 넣는 촬영 ----------

        // README 맨 위 영상 두 편(#124). 같은 송신기 출력 구간을 결함 없이(none) 한 번, M2 시연과 같은 결함(시드 0,
        // 끊김 0.3:1.0, 왼팔 가림 0.4:1.5, 떨림 3도)을 넣어(mixed) 한 번 녹화한 파일(Tools/make_fault_recordings.py)을 쓴다.
        public const string ReadmeDemoDir = "Logs/readme-demo";
        // 재생 앞에 첫 프레임(결함 없음 녹화의 것)을 이만큼 넣어 자세를 잡고 머리카락이 가라앉기를 기다린다.
        // 결함 녹화의 첫 시퀀스가 끊김 안일 수 있어, 두 재생 모두 결함 없는 같은 자세에서 시작한다.
        const int WarmupTicks = 30;
        const double TickSeconds = 1.0 / 30.0;
        const int CleanWidth = 1280, CleanHeight = 720;
        const int SideWidth = 960, SideHeight = 540;
        const StageShot CorrectionShot = StageShot.TwoShot;

        [Serializable]
        sealed class ManifestJson
        {
            public string clip;
            public int seed;
            public int start;
            public int count;
            public string dropout, occlusion, jitter, label;
        }

        static ManifestJson LoadReadmeManifest()
        {
            var path = Path.Combine(ReadmeDemoDir, "manifest.json");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_fault_recordings.py --seed 0 --start 300 --count 600 " +
                              "--fault-dropout 0.3:1.0 --fault-occlusion left-arm:0.4:1.5 --fault-jitter all:3 " +
                              $"--kinds none mixed --out-dir {ReadmeDemoDir} --label <라벨>`");
            return JsonUtility.FromJson<ManifestJson>(File.ReadAllText(path));
        }

        static Dictionary<uint, MotionFrame> LoadReadmeFrames(string kind) =>
            PlayModeTestSupport.LoadRecordingFrames(Path.Combine(ReadmeDemoDir, kind + ".bytes"));

        static string ReadmeFrameDir(string name) =>
            PlayModeTestSupport.FreshFrameDir(Path.Combine(ReadmeDemoDir, "frames", name));

        // 맨 위 영상. 결함 없는 녹화를 보정을 켠(기본) 무대로 재생하며 앞 절반은 Wide, 뒤 절반은 TwoShot으로 그린다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ReadmeDemo_RendersCleanStage()
        {
            var m = LoadReadmeManifest();
            var clean = LoadReadmeFrames("none");
            StageBootstrap stage = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildSteppedStage("readme-demo", (b, s) => (stage, source) = (b, s));
            var camera = stage.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            var dir = ReadmeFrameDir("clean");
            var cutTick = m.count / 2;
            stage.Director.Cut(StageShot.Wide);
            yield return PlayTicks(stage, source, clean, clean, m, corrected: true, tick =>
            {
                PlayModeTestSupport.SaveFramePng(camera, dir, tick, CleanWidth, CleanHeight);
                if (tick == cutTick - 1) stage.Director.Cut(StageShot.TwoShot); // 다음 틱의 LateUpdate에 반영된다
            });
            Debug.Log($"[Evidence] readme clean: {m.count} frames (Wide 0..{cutTick - 1}, TwoShot {cutTick}..{m.count - 1}) in {dir}");
        }

        // 보정 영상. 결함 녹화를 클린업(메우기, 떨림 필터)과 발 고정을 모두 끈 채 한 번, 모두 켠 채 한 번 재생하고
        // 같은 구도로 그린다. 두 재생의 같은 번호 PNG가 같은 틱이라 나란히 이으면 된다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_ReadmeDemo_RendersCorrectionOffAndOn()
        {
            var m = LoadReadmeManifest();
            var clean = LoadReadmeFrames("none");
            var faulty = LoadReadmeFrames("mixed");
            StageBootstrap stage = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildSteppedStage("readme-demo", (b, s) => (stage, source) = (b, s));
            var camera = stage.Director.OutputCamera;
            stage.Director.Cut(CorrectionShot);
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            foreach (var corrected in new[] { false, true })
            {
                var dir = ReadmeFrameDir(corrected ? "on" : "off");
                yield return PlayTicks(stage, source, faulty, clean, m, corrected, tick =>
                    PlayModeTestSupport.SaveFramePng(camera, dir, tick, SideWidth, SideHeight));
                Debug.Log($"[Evidence] readme correction {(corrected ? "on" : "off")}: {m.count} frames of {CorrectionShot} in {dir}");
            }
        }

        // 한 번의 틱 재생. corrected면 클린업·떨림 필터·발 고정을 모두 켜고, 아니면 모두 끈다(운영자 콘솔의 세 스위치).
        // 앞에 결함 없는 첫 프레임으로 WarmupTicks만큼 자세를 잡은 뒤, 틱 0부터 afterTick을 부른다.
        static IEnumerator PlayTicks(StageBootstrap stage, PlayModeTestSupport.SteppedSource source, Dictionary<uint, MotionFrame> frames,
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

        // ---------- 무대 ----------

        // UDP로 넣는 무대: 무대, 그 입력(비어 있는 포트), 보내는 소켓.
        sealed class UdpStage
        {
            public StageBootstrap Bootstrap;
            public BvhUdpMotionSource Source;
            public UdpClient Sender;

            public Camera Camera => Bootstrap.Director.OutputCamera;

            // 녹화의 index번째 프레임을 보내고 무대가 입힐 때까지 기다린다.
            public IEnumerator Send(PlayModeTestSupport.Recording recording, int index)
            {
                var (sequence, packet) = recording.Frames[index];
                return PlayModeTestSupport.SendAndWaitApplied(Sender, Source, Bootstrap.Retargeter, recording, sequence, packet);
            }

            // 녹화를 처음부터 끝까지 한 프레임씩 입히고, UniVRM이 실제 뼈로 옮긴 뒤 그려 dir에 f_000.png부터 남긴다.
            public IEnumerator RenderFrames(PlayModeTestSupport.Recording recording, string dir, int width, int height)
            {
                for (var index = 0; index < recording.Frames.Count; index++)
                {
                    yield return Send(recording, index);
                    yield return null;
                    PlayModeTestSupport.SaveFramePng(Camera, dir, index, width, height);
                }
            }
        }

        IEnumerator BuildUdpStage(Action<UdpStage> done)
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            Assert.That(source.Port, Is.GreaterThan(0));
            StageBootstrap bootstrap = null;
            yield return BuildStage("EvidenceUdpStage", source, b => bootstrap = b);
            Assert.That(bootstrap.MotionSource, Is.SameAs(source));
            var sender = new UdpClient(AddressFamily.InterNetwork);
            _disposables.Add(sender);
            done(new UdpStage { Bootstrap = bootstrap, Source = source, Sender = sender });
        }

        // 틱마다 넣는 무대: 리타기터의 Update는 쉬고, 테스트가 틱마다 무대의 클린업으로 읽어 직접 입힌다.
        IEnumerator BuildSteppedStage(string sourceId, Action<StageBootstrap, PlayModeTestSupport.SteppedSource> done)
        {
            Time.captureFramerate = 30;
            var source = new PlayModeTestSupport.SteppedSource(sourceId);
            StageBootstrap bootstrap = null;
            yield return BuildStage("EvidenceSteppedStage", source, b => bootstrap = b);
            bootstrap.Retargeter.Source = null;
            done(bootstrap, source);
        }

        // 아바타 파일이 없으면 건너뛴다. 입력을 Build 전에 넣어 무대가 기본 UDP 입력(39600)을 열지 않게 한다.
        IEnumerator BuildStage(string name, IMotionSource source, Action<StageBootstrap> done)
        {
            var host = new GameObject(name);
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            done(bootstrap);
        }
    }
}
