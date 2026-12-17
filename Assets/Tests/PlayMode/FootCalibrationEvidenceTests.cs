using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 캐릭터별 보정 전후 그림(#206): 발 고정 비교와 같은 녹화(<c>Logs/foot-lock/none.bytes</c>)를 무대 기본 설정(발 고정 켬)으로
    /// 재생하고, 남자 아바타(SampleC)의 발과 그림자 사이가 보이는 낮은 카메라로 2초를 그린다. 이 파일은 보정 전 코드에서도
    /// 컴파일되게 무대의 공개 API만 쓴다. 출력 폴더는 원본 판정(<c>SourceFootContact</c>)이 있으면 <c>frames-c-after</c>,
    /// 없으면 <c>frames-c-before</c>다.
    /// </summary>
    public sealed class FootCalibrationEvidenceTests
    {
        const double TickSeconds = 1.0 / 30.0;
        public const int RenderFirstTick = 620; // 틱 636에서 보정 전 SampleC의 낮은 발목이 +6.5 cm, 보정 뒤 0.0 cm
        public const int RenderTickCount = 60;
        // SampleC(루트 x = 0.85)의 발은 이 구간에 세계 x 0.3~1.2 m, z −0.9~−1.4 m에 있다. 관객 쪽 왼편 아래에서 본다.
        static readonly Vector3 CameraPosition = new Vector3(1.55f, 0.32f, 0.55f);
        static readonly Vector3 CameraLookAt = new Vector3(0.8f, 0.12f, -1.1f);
        const float CameraFov = 30f;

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

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_FootCalibration_RendersMaleFeet()
        {
            var recording = Path.Combine(FootLockComparisonTests.OutputDir, "none.bytes");
            if (!File.Exists(recording))
                Assert.Ignore($"no {recording}: see measurement.md \"보정 비교\"");
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(FootLockComparisonTests.OutputDir, "manifest.json")));

            Time.captureFramerate = 30;
            var host = new GameObject("FootCalibrationEvidence");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("foot-calibration-recording");
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            bootstrap.Retargeter.Source = null; // 테스트가 틱마다 직접 입힌다
            Assert.That(bootstrap.LockFeet, Is.True);

            var camera = MakeCamera();
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));
            var after = typeof(VirtualLive.Retarget.FootLock).Assembly.GetType("VirtualLive.Retarget.SourceFootContact") != null;
            var dir = PlayModeTestSupport.FreshFrameDir(Path.Combine(FootLockComparisonTests.OutputDir, after ? "frames-c-after" : "frames-c-before"));

            var frames = PlayModeTestSupport.LoadRecordingFrames(recording);
            var cleanup = new MotionCleanup();
            var output = new MotionFrame();
            for (var tick = 0; tick < RenderFirstTick + RenderTickCount; tick++)
            {
                var now = tick * TickSeconds;
                if (frames.TryGetValue((uint)(manifest.start + tick), out var frame))
                {
                    frame.ReceiveTime = now;
                    source.Push(frame);
                }
                if (cleanup.TryRead(source, now, output)) bootstrap.Retargeter.Apply(output);
                yield return null;
                if (tick >= RenderFirstTick) PlayModeTestSupport.SaveFramePng(camera, dir, tick - RenderFirstTick, 1280, 720);
            }
            Debug.Log($"[FootCalibrationEvidence] ticks {RenderFirstTick}..{RenderFirstTick + RenderTickCount - 1} in {dir}");
        }

        [System.Serializable]
        sealed class Manifest
        {
            public int start;
        }

        Camera MakeCamera()
        {
            var go = new GameObject("MaleFeetCamera");
            _objects.Add(go);
            go.transform.position = CameraPosition;
            go.transform.LookAt(CameraLookAt);
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = CameraFov;
            camera.nearClipPlane = 0.05f;
            camera.enabled = false; // 테스트가 직접 그린다
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
            return camera;
        }
    }
}
