using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 무대의 발 고정(#86). 실제 무대 아바타 두 명에 보정 단계(StageLateUpdate)가 발 고정을 돌리는지,
    // 고정한 발이 엉덩이가 밀려도 제자리에 있는지, 끄면 원래 자세로 돌아가는지 본다.
    public sealed class FootLockStageTests
    {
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

        // T자세로 서서 엉덩이만 옆으로 0.05 m/s씩 밀리는 입력. 루트가 움직여 발이 미끄러지는 경우다.
        sealed class SlidingSource : IMotionSource
        {
            uint _sequence;
            float _x;
            public float Speed = 0.05f;
            public bool Bad;

            public string SourceId => "fake-sliding";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = _sequence / 30.0; // 송신기 시계(t0): 프레임마다 1/30초. 원본 디딤 판정(#206)의 속도가 이 간격으로 잰다
                destination.ReceiveTime = MotionClock.Seconds;
                _x += Speed / 30f;
                destination.HipsPosition = new Vector3(_x, 0.86f, 0f); // 발목이 바닥 근처(조금 아래)
                for (var i = 0; i < MotionFrame.BoneCount; i++)
                    destination.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                if (Bad) destination.HipsPosition = new Vector3(float.NaN, 0.86f, 0f);
                return true;
            }

            public void Dispose() { }
        }

        // 캐릭터별 보정(#206): 두 아바타의 엉덩이·발목 높이를 불러온 T자세에서 한 번 읽어 리타기터에 넣고,
        // 두 아바타의 발 고정이 같은 원본 판정을 읽는다.
        [UnityTest]
        public IEnumerator Stage_CalibratesEachAvatarFromItsTPose_AndSharesSourceContact()
        {
            var host = new GameObject("FootCalibrationStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new SlidingSource { Speed = 0f };
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            // 기대값: ARCHITECTURE "리타기팅" 체형(엉덩이 A 0.895, C 1.027 m, 발목 A 0.086, C 0.130 m).
            var expected = new Dictionary<string, (float Hips, float Ankle)> { ["SampleA"] = (0.895f, 0.086f), ["SampleC"] = (1.027f, 0.130f) };
            for (var i = 0; i < 3; i++) yield return null;
            foreach (var avatar in bootstrap.Rig.Avatars)
            {
                Assert.That(bootstrap.Retargeter.TryGetCalibration(avatar.Instance.transform, out var c), Is.True, avatar.Spec.Name);
                var e = expected[avatar.Spec.Name];
                Debug.Log($"[FootCalibration] {avatar.Spec.Name}: {c}, scale {c.ScaleFrom(AvatarCalibration.Source):0.000}");
                Assert.That(c.HipsHeight, Is.EqualTo(e.Hips).Within(0.005f), avatar.Spec.Name + " hips");
                Assert.That(c.AnkleHeight, Is.EqualTo(e.Ankle).Within(0.005f), avatar.Spec.Name + " ankle");
                Assert.That(c.ScaleFrom(AvatarCalibration.Source), Is.EqualTo((e.Hips - e.Ankle) / 0.84f).Within(0.01f));
                Assert.That(bootstrap.FootLock.TryGetLock(avatar, out var footLock), Is.True);
                Assert.That(footLock.Contact, Is.SameAs(bootstrap.Retargeter.FootContact), avatar.Spec.Name + " reads the source contact");
            }
        }

        [UnityTest]
        public IEnumerator Stage_FootLock_HoldsPlantedFeetWhileHipsSlide_AndOffFollowsTheInput()
        {
            var host = new GameObject("FootLockStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new SlidingSource { Speed = 0f };
            bootstrap.MotionSource = source;
            Assert.That(bootstrap.LockFeet, Is.True, "foot lock is on by default");
            Assert.That(bootstrap.AvatarCorrection, Is.SameAs(bootstrap.FootLock), "foot lock is the default correction");
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            Assert.That(bootstrap.Rig.LateStep.Correction, Is.SameAs(bootstrap.FootLock));
            for (var i = 0; i < 5; i++) yield return null;

            var avatars = bootstrap.Rig.Avatars;
            var locks = new FootLock[avatars.Count];
            for (var i = 0; i < avatars.Count; i++)
                Assert.That(bootstrap.FootLock.TryGetLock(avatars[i], out locks[i]), Is.True, avatars[i].Spec.Name);

            // 서 있는 동안 발과 엉덩이의 수평 거리(애니메이션 그대로). 끈 뒤 이 거리로 돌아와야 한다.
            var standingAnkles = Ankles(avatars);
            var standingHips = Hips(avatars);

            // 선 채로 고정이 걸린 뒤 엉덩이가 밀리기 시작한다.
            source.Speed = 0.05f;
            for (var i = 0; i < 10; i++) yield return null;
            var start = Ankles(avatars);
            var hipsStart = Hips(avatars);
            for (var i = 0; i < 45; i++) yield return null; // 1.5초, 7.5 cm(풀리는 거리 12 cm 안)
            var held = Ankles(avatars);
            var hipsNow = Hips(avatars);
            for (var a = 0; a < avatars.Count; a++)
            {
                var name = avatars[a].Spec.Name;
                Assert.That(locks[a].Left.Planted && locks[a].Right.Planted, Is.True,
                    $"{name}: both feet planted ({Describe(locks[a].Left)}; {Describe(locks[a].Right)})");
                Assert.That(hipsNow[a].x - hipsStart[a].x, Is.GreaterThan(0.05f), $"{name}: hips should have slid");
                for (var f = 0; f < 2; f++)
                {
                    var moved = held[a, f] - start[a, f];
                    moved.y = 0f;
                    Assert.That(moved.magnitude, Is.LessThan(0.005f), $"{name} foot {f}: slid {moved.magnitude:0.000} m");
                }
            }

            // 끄면 원래 자세(엉덩이를 따라간 발)로 섞여 돌아간다. 튀지 않는다: 7.5 cm를 따라잡기 속도(0.5 m/s, 프레임당
            // 1.7 cm)로, 바닥 아래로 들어간 발(이 입력은 발목이 바닥보다 몇 cm 낮다)을 0.15초에 걸쳐 내린다. 합쳐 프레임당 4 cm 아래.
            bootstrap.LockFeet = false;
            var last = Ankles(avatars);
            for (var i = 0; i < 10; i++)
            {
                yield return null;
                var now = Ankles(avatars);
                for (var a = 0; a < avatars.Count; a++)
                    for (var f = 0; f < 2; f++)
                        Assert.That((now[a, f] - last[a, f]).magnitude, Is.LessThan(0.04f), $"frame {i}: foot jumped");
                last = now;
            }
            var hips = Hips(avatars);
            for (var a = 0; a < avatars.Count; a++)
            {
                Assert.That(locks[a].Active, Is.Zero);
                Assert.That(locks[a].HipsDrop, Is.Zero);
                for (var f = 0; f < 2; f++)
                    Assert.That(last[a, f].x - hips[a].x, Is.EqualTo(standingAnkles[a, f].x - standingHips[a].x).Within(0.003f),
                        $"{avatars[a].Spec.Name} foot {f} should follow the hips again");
            }

            // 나쁜 입력(유한하지 않은 엉덩이)에도 예외 없이 돈다(불변식 5). 리타기터가 이전 값을 쓴다.
            bootstrap.LockFeet = true;
            source.Bad = true;
            // 예외나 오류 로그가 나면 테스트 프레임워크가 이 테스트를 실패시킨다.
            for (var i = 0; i < 5; i++) yield return null;
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
        }

        static string Describe(FootLock.Leg leg) =>
            $"planted {leg.Planted}, height {leg.AnimatedAnkle.y - leg.RestAnkleHeight:+0.000;-0.000} m, speed {leg.Speed:0.000} m/s";

        static Vector3[,] Ankles(IReadOnlyList<StageAvatar> avatars)
        {
            var result = new Vector3[avatars.Count, 2];
            for (var a = 0; a < avatars.Count; a++)
            {
                var humanoid = avatars[a].Instance.Humanoid;
                result[a, 0] = humanoid.GetBoneTransform(HumanBodyBones.LeftFoot).position;
                result[a, 1] = humanoid.GetBoneTransform(HumanBodyBones.RightFoot).position;
            }
            return result;
        }

        static Vector3[] Hips(IReadOnlyList<StageAvatar> avatars)
        {
            var result = new Vector3[avatars.Count];
            for (var a = 0; a < avatars.Count; a++)
                result[a] = avatars[a].Instance.Humanoid.GetBoneTransform(HumanBodyBones.Hips).position;
            return result;
        }
    }
}
