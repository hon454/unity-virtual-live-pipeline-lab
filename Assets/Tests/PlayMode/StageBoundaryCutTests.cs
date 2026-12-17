using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 클립 경계의 컷(#205). 송신기는 다음 클립을 그 클립 자기 자리에서 시작하고, 무대는 입힌 프레임의 엉덩이가 한
    // 프레임에 멀리 뛴 것을 보고 같은 Unity 프레임에 구도를 바꾸고 발 고정을 처음부터 시작한다. 아바타는 미끄러지지
    // 않고 그 프레임에 새 자리에 선다. 디렉터가 컷을 쥐고 있으면(#187, 오퍼레이터 무대의 CutsLocked) 구도는 그대로고,
    // 사람이 컷을 쥔 디렉터 무대(BoundaryCuts 끔, PR #209 결정)도 그대로다. 두 경우 모두 발 고정은 처음부터 시작한다.
    public sealed class StageBoundaryCutTests
    {
        // 긴 클립 끝 → 짧은 클립 처음처럼 2.7 m 옆으로 뛴다.
        static readonly Vector3 HipsBefore = new Vector3(1.2f, 0.86f, -0.6f);
        static readonly Vector3 HipsAfter = new Vector3(-1.1f, 0.86f, 0.8f);

        readonly List<GameObject> _objects = new List<GameObject>();
        int _captureFramerate;

        [SetUp]
        public void SetUp()
        {
            _captureFramerate = Time.captureFramerate;
            Time.captureFramerate = 30; // 프레임마다 deltaTime = 1/30초, 입력도 Unity 프레임마다 하나
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureFramerate = _captureFramerate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 읽을 때마다 Hips 자리에 선 같은 자세를 새 프레임으로 낸다.
        sealed class StandingSource : IMotionSource
        {
            uint _sequence;
            public Vector3 Hips = HipsBefore;

            public string SourceId => "fake-boundary";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = MotionClock.Seconds;
                destination.ReceiveTime = MotionClock.Seconds;
                destination.HipsPosition = Hips;
                for (var i = 0; i < MotionFrame.BoneCount; i++)
                    destination.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                return true;
            }

            public void Dispose() { }
        }

        // UniVRM(11000) 뒤, 보정 단계(11500) 전: 보정 전 엉덩이 높이.
        [DefaultExecutionOrder(StageLateUpdate.ExecutionOrder - 300)]
        sealed class BeforeCorrectionProbe : MonoBehaviour
        {
            public List<StageAvatar> Avatars;
            public readonly List<float[]> HipsHeight = new List<float[]>();

            void LateUpdate()
            {
                if (Avatars == null) return;
                HipsHeight.Add(Avatars.Select(a => Bone(a, HumanBodyBones.Hips).position.y).ToArray());
            }
        }

        // 보정과 카메라 갱신(11500) 뒤, 송출(12000) 전: 이 Unity 프레임에 화면에 나갈 것.
        [DefaultExecutionOrder(StageLateUpdate.ExecutionOrder + 300)]
        sealed class AfterCorrectionProbe : MonoBehaviour
        {
            public List<StageAvatar> Avatars;
            public StageBootstrap Stage;
            public readonly List<int> Frame = new List<int>();
            public readonly List<Vector3> InputHips = new List<Vector3>();
            public readonly List<bool> Applied = new List<bool>();
            public readonly List<StageShot> Shot = new List<StageShot>();
            public readonly List<bool> OnAir = new List<bool>();
            public readonly List<Vector3[]> Hips = new List<Vector3[]>();
            public readonly List<float> FootSpread = new List<float>(); // 발이 엉덩이에서 옆으로 가장 먼 거리

            void LateUpdate()
            {
                if (Avatars == null) return;
                var retargeter = Stage.Retargeter;
                Frame.Add(Time.frameCount);
                InputHips.Add(retargeter.LastFrame.HipsPosition);
                Applied.Add(retargeter.LastAppliedUnityFrame == Time.frameCount);
                Shot.Add(Stage.Director.CurrentShot);
                OnAir.Add(Stage.Director.IsOnAir(Stage.Director.CurrentShot));
                Hips.Add(Avatars.Select(a => Bone(a, HumanBodyBones.Hips).position).ToArray());
                var spread = 0f;
                foreach (var a in Avatars)
                {
                    var hips = Flat(Bone(a, HumanBodyBones.Hips).position);
                    spread = Mathf.Max(spread, Vector2.Distance(hips, Flat(Bone(a, HumanBodyBones.LeftFoot).position)));
                    spread = Mathf.Max(spread, Vector2.Distance(hips, Flat(Bone(a, HumanBodyBones.RightFoot).position)));
                }
                FootSpread.Add(spread);
            }
        }

        static Transform Bone(StageAvatar avatar, HumanBodyBones bone) => avatar.Instance.Humanoid.GetBoneTransform(bone);

        static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

        // free: 혼자 도는 무대. locked: 디렉터가 컷을 쥔 오퍼레이터 무대. director: 사람이 컷을 쥔 디렉터 무대.
        IEnumerator BuildStage(string mode, StandingSource source, System.Action<StageBootstrap> built)
        {
            var host = new GameObject("StageBoundaryCutTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            bootstrap.CutsLocked = mode == "locked";
            yield return bootstrap.Build();
            if (mode == "director") bootstrap.BoundaryCuts = false; // Build 뒤에 꺼도 무대에 닿는다
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            built(bootstrap);
        }

        [UnityTest]
        public IEnumerator HipsJump_CutsInTheSameFrame_AndAvatarsStandAtTheNewPlace([Values("free", "locked", "director")] string mode)
        {
            var source = new StandingSource();
            StageBootstrap bootstrap = null;
            yield return BuildStage(mode, source, b => bootstrap = b);
            var noCut = mode != "free"; // 스스로 컷하지 않는 두 경우
            Assert.That(bootstrap.CutsLocked, Is.EqualTo(mode == "locked"), "the director's stage keeps its console's camera buttons");
            var avatars = bootstrap.Rig.Avatars;
            var late = bootstrap.Rig.LateStep;
            var director = bootstrap.Director;
            var before = bootstrap.gameObject.AddComponent<BeforeCorrectionProbe>();
            var after = bootstrap.gameObject.AddComponent<AfterCorrectionProbe>();
            before.Avatars = after.Avatars = avatars;
            after.Stage = bootstrap;

            for (var i = 0; i < 30; i++) yield return null; // 1초 서 있다: 발 고정이 디딘다
            var startShot = director.CurrentShot;
            Assert.That(late.BoundaryCount, Is.EqualTo(0), "standing still is no boundary");
            Assert.That(bootstrap.FootLock.TryGetLock(avatars[0], out var footLock) && footLock.Left.Planted, Is.True,
                "the left foot is planted before the jump");

            source.Hips = HipsAfter;
            for (var i = 0; i < 31; i++) yield return null; // 점프와 그 뒤 1초

            var jump = after.InputHips.FindIndex(h => (h - HipsAfter).sqrMagnitude < 1e-8f);
            Assert.That(jump, Is.GreaterThan(0));
            Assert.That(after.Applied[jump], Is.True, "the jump frame was applied in that Unity frame");
            var jumpFrame = after.Frame[jump];
            Assert.That(late.BoundaryCount, Is.EqualTo(1));
            Assert.That(late.LastBoundaryUnityFrame, Is.EqualTo(jumpFrame), "the boundary is seen in the Unity frame of the jump");

            var expected = noCut ? startShot : StageLateUpdate.BoundaryShot(director, startShot);
            Assert.That(after.Shot[jump - 1], Is.EqualTo(startShot));
            Assert.That(after.Shot[jump], Is.EqualTo(expected), noCut ? $"{mode}: the stage does not cut" : "cut in the jump frame");
            Assert.That(after.OnAir[jump], Is.True, "the brain shows that shot in the jump frame (rendered with it)");
            Assert.That(late.BoundaryCutCount, Is.EqualTo(noCut ? 0 : 1));
            if (!noCut) Assert.That(expected, Is.Not.EqualTo(startShot));
            Assert.That(after.Shot.Skip(jump).All(s => s == expected), Is.True, "no further cut while standing at the new place");

            // 미끄러짐 없이 그 프레임에 새 자리에 선다: 점프 프레임부터 1초 동안 엉덩이가 옆으로 1 cm 넘게 움직이지 않는다.
            var worstSlide = 0f;
            var jumpDistance = float.MaxValue;
            for (var a = 0; a < avatars.Count; a++)
            {
                jumpDistance = Mathf.Min(jumpDistance, Vector2.Distance(Flat(after.Hips[jump - 1][a]), Flat(after.Hips[jump][a])));
                for (var f = jump + 1; f < after.Hips.Count; f++)
                    worstSlide = Mathf.Max(worstSlide, Vector2.Distance(Flat(after.Hips[jump][a]), Flat(after.Hips[f][a])));
            }
            // 발 고정을 처음부터 시작해 옛 자리에 디딘 발이 다리를 끌지 않는다: 보정이 엉덩이를 내리지 않고 발이 몸 아래 있다.
            var worstDrop = 0f;
            for (var f = jump; f < after.Hips.Count; f++)
                for (var a = 0; a < avatars.Count; a++)
                    worstDrop = Mathf.Max(worstDrop, Mathf.Abs(after.Hips[f][a].y - before.HipsHeight[f][a]));
            var worstSpread = after.FootSpread.Skip(jump).Max();
            Debug.Log($"[boundary-cut] {mode}: hips jumped {jumpDistance:0.00} m in Unity frame {jumpFrame}, " +
                      $"shot {after.Shot[jump - 1]} -> {after.Shot[jump]}, slide after {worstSlide * 100f:0.00} cm, " +
                      $"hips height changed by the correction {worstDrop * 100f:0.00} cm, feet at most {worstSpread:0.00} m from the hips");
            Assert.That(jumpDistance, Is.GreaterThan(1.5f), "the avatars moved in the jump frame");
            Assert.That(worstSlide, Is.LessThan(0.01f), "no slide after the jump frame");
            Assert.That(worstDrop, Is.LessThanOrEqualTo(0.01f), "the foot lock does not pull the hips down toward the old place");
            Assert.That(worstSpread, Is.LessThan(0.4f), "the feet are under the body, not at the old place");

            // 컷한 지 1초가 지난 점프는 다시 컷하고, 그 바로 뒤(1초 안)의 점프는 발 고정만 처음부터 시작하고 컷하지 않는다.
            yield return new WaitForSecondsRealtime((float)StageLateUpdate.BoundaryCutCooldownSeconds + 0.1f);
            source.Hips = HipsBefore;
            yield return null;
            yield return null;
            Assert.That(late.BoundaryCount, Is.EqualTo(2));
            var second = noCut ? startShot : StageLateUpdate.BoundaryShot(director, expected);
            Assert.That(late.BoundaryCutCount, Is.EqualTo(noCut ? 0 : 2), "a boundary more than a second later cuts again");
            Assert.That(director.CurrentShot, Is.EqualTo(second));
            source.Hips = HipsAfter;
            yield return null;
            yield return null;
            Assert.That(late.BoundaryCount, Is.EqualTo(3));
            Assert.That(late.BoundaryCutCount, Is.EqualTo(noCut ? 0 : 2), "within a second of the last cut: no cut");
            Assert.That(director.CurrentShot, Is.EqualTo(second));
        }

        // 기록용(Explicit): 송신기가 긴 클립 끝에서 짧은 클립 처음으로 넘어가는 11초(경계 앞 2초, 뒤 9초)를 틱마다 한
        // 프레임씩 넣고 송출 카메라를 매 틱 찍는다. before.bytes는 --root-blend(#205 전: 2.7 m를 6.8초 동안 미끄러짐),
        // after.bytes는 기본(경계에서 클립 자리로 뛰고 무대가 컷한다). 녹화는 Tools/make_boundary_recording.py로 만든다.
        [UnityTest, Explicit, Category("Evidence")]
        public IEnumerator Evidence_LongToShortBoundary_RendersFrames([Values("before", "after")] string name)
        {
            var dir = Path.Combine("Logs", "boundary-cut");
            var recording = Path.Combine(dir, name + ".bytes");
            if (!File.Exists(recording))
                Assert.Ignore($"no {recording}: run `python3 Tools/make_boundary_recording.py " +
                              (name == "before" ? "--root-blend " : "") + $"--out {recording}` first");
            var frames = PlayModeTestSupport.LoadRecordingFrames(recording);
            var order = frames.Keys.OrderBy(k => k).ToList();

            var host = new GameObject("StageBoundaryCutEvidence");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("boundary-evidence");
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var camera = bootstrap.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            // 첫 프레임을 1초 동안 넣어 무대를 세운 뒤 찍기 시작한다.
            for (var i = 0; i < 30; i++)
            {
                source.Push(frames[order[0]]);
                yield return null;
            }
            var frameDir = PlayModeTestSupport.FreshFrameDir(Path.Combine(dir, name));
            var late = bootstrap.Rig.LateStep;
            var cutAt = -1;
            for (var n = 0; n < order.Count + 2; n++)
            {
                // 여기(Update 뒤, LateUpdate 전)서 찍는 화면은 두 틱 앞에 넣은 입력(n - 2)을 입힌 것이다.
                if (n >= 2) PlayModeTestSupport.SaveFramePng(camera, frameDir, n - 2, 1280, 720);
                if (cutAt < 0 && late.BoundaryCutCount > 0) cutAt = n - 1;
                source.Push(frames[order[Mathf.Min(n, order.Count - 1)]]);
                yield return null;
            }
            Debug.Log($"[boundary-cut] evidence {name}: {order.Count} frames from sequence {order[0]} in {frameDir}, " +
                      $"boundaries {late.BoundaryCount}, stage cuts {late.BoundaryCutCount} (input index {cutAt}), shot {bootstrap.Director.CurrentShot}");
        }

        [Test]
        public void BoundaryShot_GoesToLowAngle_OrWideFromLowAngle()
        {
            var host = new GameObject("BoundaryShotTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            var rig = StageBuilder.BuildEnvironment(host.transform);
            var director = rig.Director;
            Assert.That(StageLateUpdate.BoundaryShot(director, StageShot.Wide), Is.EqualTo(StageShot.LowAngle));
            Assert.That(StageLateUpdate.BoundaryShot(director, StageShot.TwoShot), Is.EqualTo(StageShot.LowAngle));
            Assert.That(StageLateUpdate.BoundaryShot(director, StageShot.LowAngle), Is.EqualTo(StageShot.Wide));
            Assert.That(StageLateUpdate.BoundaryShot(null, StageShot.Wide), Is.EqualTo(StageShot.Wide));
        }

        // 경계를 본 Unity 프레임의 무대 한 걸음(경계, 보정 재시작, 컷, 카메라)이 할당하지 않는다(불변식 5).
        [UnityTest]
        public IEnumerator BoundaryStep_DoesNotAllocate()
        {
            var source = new StandingSource();
            StageBootstrap bootstrap = null;
            yield return BuildStage("free", source, b => bootstrap = b);
            for (var i = 0; i < 10; i++) yield return null;
            var late = bootstrap.Rig.LateStep;
            late.enabled = false; // LateUpdate 대신 Tick을 직접 부른다. 아래는 yield 없이 한 Unity 프레임 안이다
            var retargeter = bootstrap.Retargeter;
            var near = new MotionFrame();
            var far = new MotionFrame();
            source.Hips = HipsBefore;
            source.TryReadLatest(near);
            source.Hips = HipsAfter;
            source.TryReadLatest(far);

            retargeter.Apply(near);
            late.Tick();
            late.Tick(); // 렌더러 맞추기 같은 처음 한 번의 일을 끝낸다
            var boundaries = late.BoundaryCount;
            // Cinemachine은 처음 어떤 카메라로 넘어갈 때 한 번 할당한다(지연 초기화). 구도마다 한 번씩 넘겨 둔다.
            var director = bootstrap.Director;
            foreach (StageShot shot in System.Enum.GetValues(typeof(StageShot)))
            {
                director.Cut(shot);
                director.Brain.ManualUpdate();
            }
            director.Cut(StageShot.Wide);
            director.Brain.ManualUpdate();
            var cuts = late.BoundaryCutCount;
            retargeter.Apply(far);
            Assert.That(() => late.Tick(), AllocIs.Not.AllocatingGCMemory(), "the boundary step");
            Assert.That(late.BoundaryCount, Is.EqualTo(boundaries + 1));
            Assert.That(late.BoundaryCutCount, Is.EqualTo(cuts + 1), "it cut");
            retargeter.Apply(near);
            Assert.That(() => late.Tick(), AllocIs.Not.AllocatingGCMemory(), "a boundary within the cooldown");
            retargeter.Apply(near);
            Assert.That(() => late.Tick(), AllocIs.Not.AllocatingGCMemory(), "an ordinary step");
            yield return null;
        }
    }
}
