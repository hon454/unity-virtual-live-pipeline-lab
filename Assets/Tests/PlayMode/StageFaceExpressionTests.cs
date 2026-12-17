using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UniVRM10;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 표정(#169, ARCHITECTURE.md "표정"): 리타기터가 입힌 프레임의 얼굴이 두 무대 아바타의 VRM 표정으로
    // 가는지, 얼굴이 사라지면 붙잡았다가 무표정으로 가는지, 얼굴 없는 입력은 표정을 건드리지 않는지 본다.
    public sealed class StageFaceExpressionTests
    {
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 매 Update에 T자세 프레임 하나. Face가 켜져 있으면 얼굴 칸을 채운다(합성 얼굴).
        sealed class FaceSource : IMotionSource
        {
            uint _sequence;
            public bool FaceOn = true;
            public bool Stalled;
            public readonly float[] Shapes = new float[FaceFrame.BlendShapeCount];
            public Vector3 Gaze = Vector3.forward;

            public string SourceId => "fake-face";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (Stalled) return false;
                Fill(destination, ++_sequence, FaceOn ? Shapes : null, Gaze);
                return true;
            }

            public void Dispose() { }
        }

        static void Fill(MotionFrame frame, uint sequence, float[] shapes, Vector3 gaze)
        {
            frame.Clear();
            frame.SourceId = "fake-face";
            frame.Sequence = sequence;
            frame.SourceTime = MotionClock.Seconds;
            frame.ReceiveTime = MotionClock.Seconds;
            frame.HipsPosition = new Vector3(0f, 0.92f, 0f);
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                frame.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
            frame.Face.Clear();
            if (shapes == null) return;
            frame.Face.HasData = true;
            System.Array.Copy(shapes, frame.Face.BlendShapes, FaceFrame.BlendShapeCount);
            frame.Face.Gaze = gaze;
        }

        static float Weight(StageAvatar avatar, ExpressionPreset preset) =>
            avatar.Instance.Runtime.Expression.GetWeight(ExpressionKey.CreateFromPreset(preset));

        IEnumerator BuildStage(IMotionSource source, System.Action<StageBootstrap> done)
        {
            var host = new GameObject("FaceExpressionTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            done(bootstrap);
        }

        static IEnumerator WaitUntil(System.Func<bool> condition, float seconds, string what)
        {
            var deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), what);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator Face_DrivesBothAvatars_ThenHoldsAndBlendsToNeutral_AndBack()
        {
            var source = new FaceSource();
            source.Shapes[FaceExpressionMap.EyeBlinkLeft] = 1f;
            source.Shapes[FaceExpressionMap.JawOpen] = 0.6f;
            source.Shapes[FaceExpressionMap.BrowDownLeft] = 0.8f;
            source.Shapes[FaceExpressionMap.BrowDownRight] = 0.8f;
            StageBootstrap bootstrap = null;
            yield return BuildStage(source, b => bootstrap = b);
            var face = bootstrap.Face;
            var avatars = bootstrap.Rig.Avatars;
            Assert.That(face.TargetCount, Is.EqualTo(avatars.Count));

            // 두 무대 아바타는 표의 프리셋 11개를 모두 가진다(VRM 0.x에서 바뀐 표정, "Surprised" 포함).
            foreach (var avatar in avatars)
                for (var e = 0; e < FaceExpressionMap.Count; e++)
                    Assert.That(face.Drives(avatar.Instance, (FaceExpression)e), Is.True, $"{avatar.Spec.Name} {(FaceExpression)e}");

            // 얼굴이 들어오면 0.3초에 걸쳐 섞여 들어와 표 값에 닿는다.
            yield return null;
            Assert.That(face.IsDriving, Is.True);
            yield return WaitUntil(() => face.Presence >= 1f, 2f, "face blends in");
            yield return null;
            foreach (var avatar in avatars)
            {
                Assert.That(Weight(avatar, ExpressionPreset.blinkLeft), Is.EqualTo(1f).Within(1e-4f), avatar.Spec.Name);
                Assert.That(Weight(avatar, ExpressionPreset.blinkRight), Is.EqualTo(0f).Within(1e-4f), avatar.Spec.Name);
                Assert.That(Weight(avatar, ExpressionPreset.aa), Is.EqualTo(0.6f).Within(1e-4f), avatar.Spec.Name);
                Assert.That(Weight(avatar, ExpressionPreset.angry), Is.EqualTo(1f).Within(1e-4f), avatar.Spec.Name);
                Assert.That(Weight(avatar, ExpressionPreset.happy), Is.EqualTo(0f).Within(1e-4f), avatar.Spec.Name);
            }

            // 얼굴이 사라지면(HasData false) 붙잡았다가 무표정으로 간다. 그동안 섞는 값이 1과 0 사이를 지난다.
            source.FaceOn = false;
            var lostAt = MotionClock.Seconds;
            var sawBlend = false;
            yield return WaitUntil(() =>
            {
                if (face.Presence > 0f && face.Presence < 1f) sawBlend = true;
                return !face.IsDriving;
            }, 3f, "face fades out");
            var fadeSeconds = MotionClock.Seconds - lostAt;
            Assert.That(sawBlend, Is.True, "blends, not a jump");
            Assert.That(fadeSeconds, Is.GreaterThanOrEqualTo(StageFaceExpressions.HoldSeconds + StageFaceExpressions.BlendSeconds - 0.05));
            foreach (var avatar in avatars)
                foreach (var preset in FaceExpressionMap.Presets)
                    Assert.That(Weight(avatar, preset), Is.EqualTo(0f), $"{avatar.Spec.Name} {preset} neutral");

            // 얼굴이 돌아오면 다시 섞여 들어온다.
            source.FaceOn = true;
            yield return null;
            yield return null;
            Assert.That(face.IsDriving, Is.True);
            Assert.That(face.Presence, Is.GreaterThan(0f).And.LessThan(1f), "blends back in");
            yield return WaitUntil(() => face.Presence >= 1f, 2f, "face blends back in");
        }

        [UnityTest]
        public IEnumerator FilledFrames_BlendToNeutral()
        {
            var source = new FaceSource();
            source.Shapes[FaceExpressionMap.JawOpen] = 1f;
            StageBootstrap bootstrap = null;
            yield return BuildStage(source, b => bootstrap = b);
            var face = bootstrap.Face;
            yield return WaitUntil(() => face.Presence >= 1f, 2f, "face blends in");

            // 입력이 멈추면 클린업이 마지막 프레임(얼굴 포함)을 메워 넣는다. 메운 프레임은 얼굴로 치지 않는다.
            source.Stalled = true;
            yield return WaitUntil(() => bootstrap.Retargeter.LastFrame.IsFilled, 2f, "cleanup fills");
            Assert.That(bootstrap.Retargeter.LastFrame.Face.HasData, Is.True, "filled frames repeat the face");
            yield return WaitUntil(() => !face.IsDriving, 3f, "face fades out on filled frames");
            foreach (var avatar in bootstrap.Rig.Avatars)
                Assert.That(Weight(avatar, ExpressionPreset.aa), Is.EqualTo(0f), avatar.Spec.Name);
        }

        [UnityTest]
        public IEnumerator NoFaceInput_LeavesExpressionsAlone()
        {
            var source = new FaceSource { FaceOn = false };
            StageBootstrap bootstrap = null;
            yield return BuildStage(source, b => bootstrap = b);
            var face = bootstrap.Face;
            var avatars = bootstrap.Rig.Avatars;
            // 다른 무엇이 준 표정은 그대로 남아야 한다(얼굴 없는 입력에서는 손대지 않는다).
            var key = ExpressionKey.CreateFromPreset(ExpressionPreset.relaxed);
            foreach (var avatar in avatars) avatar.Instance.Runtime.Expression.SetWeight(key, 0.5f);
            for (var i = 0; i < 20; i++) yield return null;
            Assert.That(bootstrap.Retargeter.AppliedFrameCount, Is.GreaterThan(10));
            Assert.That(face.IsDriving, Is.False);
            Assert.That(face.Presence, Is.EqualTo(0f));
            foreach (var avatar in avatars)
            {
                Assert.That(avatar.Instance.Runtime.Expression.GetWeight(key), Is.EqualTo(0.5f), avatar.Spec.Name);
                foreach (var preset in FaceExpressionMap.Presets)
                    Assert.That(Weight(avatar, preset), Is.EqualTo(0f), $"{avatar.Spec.Name} {preset}");
            }
        }

        [UnityTest]
        public IEnumerator Tick_DoesNotAllocate_WhileDrivingOrFading()
        {
            var source = new FaceSource();
            source.Shapes[FaceExpressionMap.MouthSmileLeft] = 0.7f;
            source.Shapes[FaceExpressionMap.MouthSmileRight] = 0.7f;
            source.Gaze = new Vector3(0.3f, 0.1f, 0.95f).normalized;
            StageBootstrap bootstrap = null;
            yield return BuildStage(source, b => bootstrap = b);
            var face = bootstrap.Face;
            var retargeter = bootstrap.Retargeter;
            retargeter.Source = null; // 이 테스트가 프레임과 시각을 직접 넣는다
            face.enabled = false;
            yield return null;

            var frame = new MotionFrame();
            var t = MotionClock.Seconds + 10.0;
            for (var i = 0; i < 30; i++)
            {
                Fill(frame, (uint)i, source.Shapes, source.Gaze);
                retargeter.Apply(frame);
                t += 1.0 / 30.0;
                var now = t;
                Assert.That(() => face.Tick(now), AllocIs.Not.AllocatingGCMemory(), $"driving tick {i}");
            }
            Assert.That(face.Presence, Is.EqualTo(1f));
            for (var i = 0; i < 30; i++)
            {
                t += 1.0 / 30.0;
                var now = t;
                Assert.That(() => face.Tick(now), AllocIs.Not.AllocatingGCMemory(), $"fading tick {i}");
            }
            Assert.That(face.IsDriving, Is.False);
        }

        // ---------- 기록: 합성 얼굴 세 장(웃음, 눈 감기, 입 벌림) ----------

        const string EvidenceDir = "Logs/face-evidence";

        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_SyntheticFaces_RenderCloseUps()
        {
            var source = new FaceSource();
            StageBootstrap bootstrap = null;
            yield return BuildStage(source, b => bootstrap = b);
            bootstrap.Director.Cut(StageShot.TwoShot);
            var camera = bootstrap.Director.OutputCamera;
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));

            var cases = new (string name, int[] slots, float value)[]
            {
                ("smile", new[] { FaceExpressionMap.MouthSmileLeft, FaceExpressionMap.MouthSmileRight }, 1f),
                ("eyes-closed", new[] { FaceExpressionMap.EyeBlinkLeft, FaceExpressionMap.EyeBlinkRight }, 1f),
                ("mouth-open", new[] { FaceExpressionMap.JawOpen }, 1f),
            };
            Directory.CreateDirectory(EvidenceDir);
            foreach (var (name, slots, value) in cases)
            {
                System.Array.Clear(source.Shapes, 0, source.Shapes.Length);
                foreach (var s in slots) source.Shapes[s] = value;
                yield return WaitUntil(() => bootstrap.Face.Presence >= 1f, 2f, name);
                for (var i = 0; i < 3; i++) yield return null;
                SaveFaces(camera, bootstrap.Rig, Path.Combine(EvidenceDir, $"{name}.png"));
            }
            Debug.Log($"[Evidence] faces in {EvidenceDir}");
        }

        // 투샷 카메라 자리에서 아바타마다 머리를 좁게 잡아 두 장을 옆으로 붙인다(화면 왼쪽 아바타가 왼쪽).
        static void SaveFaces(Camera camera, StageRig rig, string path)
        {
            const int half = 640, height = 720;
            var (rotation, fov) = (camera.transform.rotation, camera.fieldOfView);
            var combined = new Texture2D(half * 2, height, TextureFormat.RGBA32, false);
            var avatars = new List<StageAvatar>(rig.Avatars);
            avatars.Sort((a, b) => camera.WorldToScreenPoint(a.Instance.transform.position).x
                .CompareTo(camera.WorldToScreenPoint(b.Instance.transform.position).x));
            for (var i = 0; i < avatars.Count && i < 2; i++)
            {
                var head = avatars[i].Instance.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                var target = head.position + new Vector3(0f, 0.06f, 0f);
                camera.transform.rotation = Quaternion.LookRotation(target - camera.transform.position);
                camera.fieldOfView = 6f;
                camera.aspect = (float)half / height;
                var tex = PlayModeTestSupport.ReadCamera(camera, half, height);
                combined.SetPixels(i * half, 0, half, height, tex.GetPixels());
                Object.Destroy(tex);
            }
            combined.Apply();
            PlayModeTestSupport.SavePng(combined, path);
            Object.Destroy(combined);
            camera.ResetAspect();
            camera.transform.rotation = rotation;
            camera.fieldOfView = fov;
        }
    }
}
