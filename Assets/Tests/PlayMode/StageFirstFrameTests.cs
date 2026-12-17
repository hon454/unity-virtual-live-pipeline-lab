using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 첫 프레임 전의 무대(#204). 첫 프레임 전 아바타는 불러온 T자세로 원점에 서 있다. 그때 발 고정이 돌면 T자세 발
    // 자리에 발을 디디고, 원점에서 떨어진 첫 프레임이 오면 그 자리로 다리를 늘이며 엉덩이를 내린다. 첫 프레임 전에는
    // 발 고정이 돌지 않고 아바타가 보이지 않아야 하며, 첫 프레임 뒤 엉덩이는 입력 그대로의 높이에 있어야 한다.
    public sealed class StageFirstFrameTests
    {
        // 첫 프레임의 엉덩이 자리. 송신기는 이미 클립 중간이라 엉덩이가 원점에서 떨어져 있다(이슈 #204: 0.2~1.9 m).
        static readonly Vector3 FarHips = new Vector3(1.5f, 0.86f, 0.4f);

        readonly List<GameObject> _objects = new List<GameObject>();
        int _captureFramerate;

        [SetUp]
        public void SetUp()
        {
            _captureFramerate = Time.captureFramerate;
            Time.captureFramerate = 30; // 프레임마다 deltaTime = 1/30초
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureFramerate = _captureFramerate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // Started 전에는 아무것도 내지 않고, 그 뒤로는 원점에서 떨어진 곳에 선 같은 자세를 낸다.
        sealed class LateStandingSource : IMotionSource
        {
            uint _sequence;
            public bool Started;

            public string SourceId => "fake-late-standing";
            public MotionSourceStatus Status => Started ? MotionSourceStatus.Receiving : MotionSourceStatus.Waiting;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Started) return false;
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = MotionClock.Seconds;
                destination.ReceiveTime = MotionClock.Seconds;
                destination.HipsPosition = FarHips;
                for (var i = 0; i < MotionFrame.BoneCount; i++)
                    destination.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                return true;
            }

            public void Dispose() { }
        }

        // UniVRM이 실제 뼈를 쓴 뒤(11000), 보정 단계(11500) 전: 입력 그대로의 엉덩이 높이를 적는다.
        [DefaultExecutionOrder(StageLateUpdate.ExecutionOrder - 300)]
        sealed class BeforeCorrectionProbe : MonoBehaviour
        {
            public List<StageAvatar> Avatars;
            public readonly List<float[]> Hips = new List<float[]>();

            void LateUpdate()
            {
                if (Avatars == null) return;
                Hips.Add(Avatars.Select(a => HipsBone(a).position.y).ToArray());
            }
        }

        // 보정 단계 뒤, 송출(12000)과 렌더 전: 보정한 엉덩이 높이와 화면에 그려지는지를 적는다.
        [DefaultExecutionOrder(StageLateUpdate.ExecutionOrder + 300)]
        sealed class AfterCorrectionProbe : MonoBehaviour
        {
            public List<StageAvatar> Avatars;
            public HumanoidRetargeter Retargeter;
            public readonly List<float[]> Hips = new List<float[]>();
            public readonly List<bool> HasPose = new List<bool>();
            public readonly List<int> Drawn = new List<int>();   // 그려지는 렌더러 수
            public readonly List<int> Total = new List<int>();

            void LateUpdate()
            {
                if (Avatars == null) return;
                Hips.Add(Avatars.Select(a => HipsBone(a).position.y).ToArray());
                HasPose.Add(Retargeter.HasPose);
                var renderers = Avatars.SelectMany(a => a.Instance.GetComponentsInChildren<Renderer>(true)).ToList();
                Total.Add(renderers.Count);
                Drawn.Add(renderers.Count(IsDrawn));
            }
        }

        static bool IsDrawn(Renderer r) => r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;

        static Transform HipsBone(StageAvatar avatar) => avatar.Instance.Humanoid.GetBoneTransform(HumanBodyBones.Hips);

        [UnityTest]
        public IEnumerator FirstFrameFarFromTheOrigin_HipsStayAtTheInputHeight_AndAvatarsAppearWithIt([Values(true, false)] bool lockFeet)
        {
            var host = new GameObject("StageFirstFrameTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new LateStandingSource();
            bootstrap.MotionSource = source;
            bootstrap.LockFeet = lockFeet;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var avatars = bootstrap.Rig.Avatars;
            var before = host.AddComponent<BeforeCorrectionProbe>();
            var after = host.AddComponent<AfterCorrectionProbe>();
            before.Avatars = after.Avatars = avatars;
            after.Retargeter = bootstrap.Retargeter;

            // 첫 프레임 전: 입력을 기다리는 무대(BVH 받는 쪽은 뼈대 패킷까지 최대 1초 버린다).
            for (var i = 0; i < 15; i++) yield return null;
            Assert.That(bootstrap.Retargeter.HasPose, Is.False, "no frame yet");
            var waiting = after.Drawn.Count;

            source.Started = true;
            for (var i = 0; i < 31; i++) yield return null; // 첫 프레임과 그 뒤 1초

            Assert.That(after.Total.Count, Is.GreaterThan(0));
            Assert.That(after.Total[0], Is.GreaterThan(0), "the avatars have renderers");
            var first = after.HasPose.IndexOf(true);
            Assert.That(first, Is.GreaterThanOrEqualTo(waiting), "the first frame came after the wait");
            var drawnBefore = after.Drawn.Take(first).Max();
            Debug.Log($"[first-frame] lockFeet={lockFeet}: {first} frames without a pose, at most {drawnBefore} of {after.Total[0]} avatar renderers drawn; " +
                      $"{after.Drawn[first]} drawn in the first posed frame");

            // 엉덩이 높이: 첫 프레임부터 1초(30프레임 + 첫 프레임) 동안 보정 전후의 차이.
            var worst = 0f;
            var worstAt = "";
            for (var f = first; f < after.Hips.Count && f <= first + 30; f++)
            {
                for (var a = 0; a < avatars.Count; a++)
                {
                    var d = Mathf.Abs(after.Hips[f][a] - before.Hips[f][a]);
                    if (d <= worst) continue;
                    worst = d;
                    worstAt = $"{avatars[a].Spec.Name} frame +{f - first}";
                }
            }
            Debug.Log($"[first-frame] lockFeet={lockFeet}: largest hips height change by the correction in the first second {worst * 100f:0.00} cm ({worstAt})");

            Assert.That(drawnBefore, Is.EqualTo(0), "no avatar renderer is drawn before the first frame (the T-pose is not sent)");
            Assert.That(after.Drawn[first], Is.EqualTo(after.Total[first]), "every avatar renderer is drawn with the first frame");
            Assert.That(worst, Is.LessThanOrEqualTo(0.01f), $"hips height within 1 cm of the input for 1 s after the first frame (worst {worstAt})");
        }

        // 기록용(Explicit): 녹화 클립 중간(엉덩이가 원점에서 1 m 넘게 떨어진 곳)에서 시작하는 무대를 Wide로 찍는다.
        // 첫 프레임 전, 첫 프레임, 0.25초, 0.5초, 1초 뒤. 고친 뒤와 고치기 전(main)에 같은 메서드로 찍어 비교한다.
        [UnityTest, Explicit, Category("Evidence")]
        public IEnumerator Evidence_FirstFrameMidClip_RendersWideFrames()
        {
            var frames = PlayModeTestSupport.LoadRecordingFrames(PlayModeTestSupport.RetargetRecordingPath);
            var order = frames.Keys.OrderBy(k => k).ToList();
            var start = order.FindIndex(k => new Vector2(frames[k].HipsPosition.x, frames[k].HipsPosition.z).magnitude > 1f);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "a frame with the hips over 1 m from the origin");

            var host = new GameObject("StageFirstFrameEvidence");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("first-frame-evidence");
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var camera = bootstrap.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            var dir = PlayModeTestSupport.FreshFrameDir(Path.Combine("Logs", "first-frame"));
            for (var i = 0; i < 10; i++) yield return null;
            PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(dir, "waiting.png"), 1280, 720);

            var shots = new Dictionary<int, string> { { 0, "first" }, { 8, "0.25s" }, { 15, "0.5s" }, { 30, "1s" } };
            for (var n = 0; n <= 32 && start + n < order.Count; n++)
            {
                // 여기(Update 뒤, LateUpdate 전)서 찍으면 화면은 앞 Unity 프레임의 LateUpdate가 마친 것이다. 그 프레임은
                // 두 번 앞에 넣은 입력(n - 2)을 입혔다.
                if (shots.TryGetValue(n - 2, out var name)) PlayModeTestSupport.SaveCameraPng(camera, Path.Combine(dir, name + ".png"), 1280, 720);
                source.Push(frames[order[start + n]]);
                yield return null;
            }
            var hips = frames[order[start]].HipsPosition;
            Debug.Log($"[first-frame] evidence from sequence {order[start]}, hips ({hips.x:0.00}, {hips.y:0.00}, {hips.z:0.00}) m, frames in {dir}");
        }
    }
}
