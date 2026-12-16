using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Output;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 한 프레임 안의 처리 순서(#85, ARCHITECTURE.md "데이터 흐름"): 클린업·리타기팅(Update 100) →
    // UniVRM이 실제 뼈를 씀(LateUpdate 11000) → 아바타별 보정(11500) → 카메라(같은 단계, 보정 다음) →
    // 송출(12000)과 렌더 끝의 t4. 단계마다 그 단계가 실제로 한 일을 보고 기록한다.
    public sealed class StageOrderTests
    {
        const int SettleFrames = 10;
        const int RecordedFrames = 20;
        static readonly HumanBodyBones ProbeBone = HumanBodyBones.LeftUpperArm;

        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<Object> _destroy = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var o in _destroy) if (o != null) Object.Destroy(o);
            _destroy.Clear();
        }

        // 매 Update에 왼팔이 다른 각도인 프레임을 낸다. 그래서 UniVRM이 쓰면 실제 뼈가 매 프레임 바뀐다.
        sealed class SwingingSource : IMotionSource
        {
            uint _sequence;

            public string SourceId => "fake-order-test";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = MotionClock.Seconds;
                destination.ReceiveTime = MotionClock.Seconds;
                destination.HipsPosition = new Vector3(0f, 0.92f, 0f);
                for (var i = 0; i < MotionFrame.BoneCount; i++)
                    destination.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                var angle = 25f * Mathf.Sin(_sequence * 0.7f) - 20f;
                destination.SetBone(ProbeBone, Quaternion.Euler(0f, 0f, angle), 1f);
                return true;
            }

            public void Dispose() { }
        }

        sealed class Recorder
        {
            public readonly List<(int frame, string step)> Steps = new List<(int, string)>();
            public bool Recording;
            public void Add(string step)
            {
                if (Recording) Steps.Add((Time.frameCount, step));
            }
        }

        // 리타기터 바로 다음 Update: 이 프레임에 리타기팅이 새 자세를 입혔는지.
        [DefaultExecutionOrder(HumanoidRetargeter.ExecutionOrder + 1)]
        sealed class AfterRetargetProbe : MonoBehaviour
        {
            public Recorder Recorder;
            public HumanoidRetargeter Retargeter;

            void Update()
            {
                if (Retargeter.LastAppliedUnityFrame == Time.frameCount) Recorder.Add("retarget");
            }
        }

        // UniVRM(11000) 바로 앞: 실제 뼈의 회전을 적어 둔다. 보정 단계가 이것과 비교해 UniVRM이 썼는지 본다.
        [DefaultExecutionOrder(10999)]
        sealed class BeforeVrmProbe : MonoBehaviour
        {
            public StageBootstrap Stage;
            public readonly Dictionary<StageAvatar, Quaternion> Before = new Dictionary<StageAvatar, Quaternion>();

            void LateUpdate()
            {
                foreach (var avatar in Stage.Rig.Avatars)
                    Before[avatar] = avatar.Instance.Humanoid.GetBoneTransform(ProbeBone).localRotation;
            }
        }

        sealed class RecordingCorrection : IAvatarCorrection
        {
            public Recorder Recorder;
            public BeforeVrmProbe Probe;

            public void Correct(StageAvatar avatar)
            {
                var now = avatar.Instance.Humanoid.GetBoneTransform(ProbeBone).localRotation;
                if (Probe.Before.TryGetValue(avatar, out var before) && Quaternion.Angle(before, now) > 0.01f)
                    Recorder.Add($"vrm:{avatar.Spec.Name}");
                Recorder.Add($"correction:{avatar.Spec.Name}");
            }
        }

        // 송출(12000) 다음. batch 모드는 렌더 루프가 카메라를 그리지 않아 LateUpdate 끝에서 직접 그린다.
        [DefaultExecutionOrder(StageOutput.ExecutionOrder + 1000)]
        sealed class RenderInBatchMode : MonoBehaviour
        {
            public Camera Camera;

            void LateUpdate()
            {
                if (Application.isBatchMode && Camera != null) Camera.Render();
            }
        }

        [UnityTest]
        public IEnumerator Stage_OneFrame_RunsRetargetVrmCorrectionCameraThenOutput()
        {
            var host = new GameObject("StageOrderTest");
            _objects.Add(host);
            host.SetActive(false);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new SwingingSource();
            var output = host.AddComponent<StageOutput>();
            output.ShowLatency = false;
            output.ServerName = "VirtualLive Order Test";
            host.SetActive(true);

            var recorder = new Recorder();
            var vrmProbe = host.AddComponent<BeforeVrmProbe>();
            vrmProbe.Stage = bootstrap;
            vrmProbe.enabled = false;
            bootstrap.AvatarCorrection = new RecordingCorrection { Recorder = recorder, Probe = vrmProbe };

            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var director = bootstrap.Director;
            var brain = director.Brain;
            var camera = director.OutputCamera;
            var lateStep = bootstrap.Rig.LateStep;
            Assert.That(brain.UpdateMethod, Is.EqualTo(CinemachineBrain.UpdateMethods.ManualUpdate),
                "the brain's own LateUpdate (order 100) runs before UniVRM; the stage updates it");
            Assert.That(lateStep.Correction, Is.Not.Null);

            var retargetProbe = host.AddComponent<AfterRetargetProbe>();
            retargetProbe.Recorder = recorder;
            retargetProbe.Retargeter = bootstrap.Retargeter;
            vrmProbe.enabled = true;
            if (Application.isBatchMode)
            {
                // batch 모드에는 그릴 창이 없다. 작은 RenderTexture에 그린다.
                var target = new RenderTexture(320, 180, 24, RenderTextureFormat.ARGB32);
                _destroy.Add(target);
                camera.targetTexture = target;
            }
            host.AddComponent<RenderInBatchMode>().Camera = camera;

            void OnCamera(CinemachineBrain b)
            {
                if (b == brain) recorder.Add("camera");
            }
            var lastRenderFrame = -1;
            var times = new List<(double t2, double t3, double t4)>();
            // StageOutput이 먼저 구독해(OnEnable) 이 프레임의 t4를 이미 찍었다.
            void OnRender(ScriptableRenderContext context, Camera c)
            {
                if (c != camera || Time.frameCount == lastRenderFrame) return;
                lastRenderFrame = Time.frameCount;
                recorder.Add("render");
                if (recorder.Recording && lateStep.LastCorrectionUnityFrame == Time.frameCount &&
                    bootstrap.Retargeter.LastAppliedUnityFrame == Time.frameCount)
                    times.Add((bootstrap.Retargeter.LastRetargetTime, lateStep.LastCorrectionTime, output.LastRenderTime));
            }
            CinemachineCore.CameraUpdatedEvent.AddListener(OnCamera);
            RenderPipelineManager.endCameraRendering += OnRender;
            try
            {
                for (var i = 0; i < SettleFrames; i++) yield return null;

                recorder.Recording = true;
                for (var i = 0; i < RecordedFrames; i++) yield return null;
                recorder.Recording = false;

                var names = bootstrap.Rig.Avatars.Select(a => a.Spec.Name).ToArray();
                Assert.That(names.Length, Is.EqualTo(2));
                var expected = new List<string> { "retarget" };
                foreach (var name in names)
                {
                    expected.Add($"vrm:{name}");
                    expected.Add($"correction:{name}");
                }
                expected.Add("camera");
                expected.Add("render");

                var frames = recorder.Steps.GroupBy(s => s.frame).ToList();
                // 기록을 켜고 끈 경계의 프레임은 앞뒤가 잘린다. 그 사이의 온전한 프레임만 본다.
                var whole = frames.Skip(1).Take(frames.Count - 2).ToList();
                Assert.That(whole.Count, Is.GreaterThanOrEqualTo(RecordedFrames / 2), "too few recorded frames");
                foreach (var frame in whole)
                {
                    var steps = frame.Select(s => s.step).ToList();
                    Assert.That(steps, Is.EqualTo(expected), $"frame {frame.Key}: {string.Join(" → ", steps)}");
                }
                Debug.Log($"[OrderTest] {whole.Count} frames: {string.Join(" → ", expected)}");

                Assert.That(times.Count, Is.GreaterThanOrEqualTo(RecordedFrames / 2), "too few frames with t2, t3 and t4");
                foreach (var (t2, t3, t4) in times)
                {
                    Assert.That(t3, Is.GreaterThan(t2), "t3 (correction) must come after t2 (retarget)");
                    Assert.That(t4, Is.GreaterThan(t3), "t4 (render) must come after t3 (correction)");
                }
            }
            finally
            {
                CinemachineCore.CameraUpdatedEvent.RemoveListener(OnCamera);
                RenderPipelineManager.endCameraRendering -= OnRender;
            }
        }
    }
}
