using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 웅크린 자세에서 대기 자세로(#196). 대기 자세는 다리를 편 차렷이라, 엉덩이를 웅크린 높이에 두면 편 다리가
    // 바닥을 뚫는다. 엉덩이 높이를 선 자세로 올리므로 발 고정을 켜든 끄든 두 무대 아바타의 발이 바닥 위에 남아야 한다.
    public sealed class StandbyFloorStageTests
    {
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 웅크린 자세: 허벅지를 앞으로 60° 들고 무릎을 120° 굽혀 정강이가 뒤로 60° 기운다. 정규화 리그(허벅지+정강이
        // 0.84 m, 발목 0.08 m)에서 발목이 바닥 근처에 오는 엉덩이 높이는 0.84 × cos 60° + 0.08 = 0.50 m다.
        sealed class CrouchSource : IMotionSource
        {
            uint _sequence;

            public string SourceId => "fake-crouch";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = MotionClock.Seconds;
                destination.ReceiveTime = MotionClock.Seconds;
                for (var i = 0; i < MotionFrame.BoneCount; i++)
                    destination.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
                // 정규화 프레임: +Z 정면, 다리는 -Y. X축으로 -60°면 허벅지가 앞으로 들린다.
                destination.SetBone(HumanBodyBones.LeftUpperLeg, Quaternion.Euler(-60f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.RightUpperLeg, Quaternion.Euler(-60f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.LeftLowerLeg, Quaternion.Euler(120f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.RightLowerLeg, Quaternion.Euler(120f, 0f, 0f), 1f);
                destination.HipsPosition = new Vector3(0f, 0.5f, 0f);
                return true;
            }

            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator StandbyFromACrouch_KeepsBothAvatarsFeetAboveTheFloor([Values(true, false)] bool lockFeet)
        {
            var host = new GameObject("StandbyFloorStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new CrouchSource();
            bootstrap.LockFeet = lockFeet;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var floor = bootstrap.Rig.Root.transform.Find("Set/Floor");
            Assert.That(floor, Is.Not.Null, "the stage floor");
            var floorY = floor.position.y;
            var avatars = bootstrap.Rig.Avatars;
            for (var i = 0; i < 10; i++) yield return null; // 웅크린 자세가 자리 잡는다

            var crouchHips = new float[avatars.Count];
            for (var a = 0; a < avatars.Count; a++)
                crouchHips[a] = Bone(avatars[a], HumanBodyBones.Hips).position.y - floorY;

            // 1초 동안 넘어간다(클린업의 시계는 실제 시간이다). 다 넘어간 뒤에도 몇 프레임 더 본다.
            bootstrap.StandbyPose = true;
            var cleanup = bootstrap.Retargeter.Cleanup;
            var until = Time.realtimeSinceStartup + 5f;
            var minDuringBlend = float.PositiveInfinity;
            while (cleanup.StandbyWeight < 1f && Time.realtimeSinceStartup < until)
            {
                yield return null;
                for (var a = 0; a < avatars.Count; a++) minDuringBlend = Mathf.Min(minDuringBlend, LowestFoot(avatars[a]) - floorY);
            }
            Assert.That(cleanup.StandbyWeight, Is.EqualTo(1f), "the blend into standby finished");
            for (var i = 0; i < 10; i++) yield return null;
            Debug.Log($"[standby-floor] lockFeet={lockFeet}: lowest foot bone during the blend {minDuringBlend:+0.000;-0.000} m above the floor");

            for (var a = 0; a < avatars.Count; a++)
            {
                var name = avatars[a].Spec.Name;
                var hips = Bone(avatars[a], HumanBodyBones.Hips).position.y - floorY;
                var left = Bone(avatars[a], HumanBodyBones.LeftFoot).position.y - floorY;
                var right = Bone(avatars[a], HumanBodyBones.RightFoot).position.y - floorY;
                Debug.Log($"[standby-floor] lockFeet={lockFeet} {name}: hips {crouchHips[a]:0.000} -> {hips:0.000} m, feet {left:+0.000;-0.000} / {right:+0.000;-0.000} m");
                Assert.That(hips, Is.GreaterThan(crouchHips[a] + 0.1f), $"{name}: the avatar stood up");
                Assert.That(left, Is.GreaterThanOrEqualTo(0f), $"{name}: left foot bone {left:+0.000;-0.000} m above the floor");
                Assert.That(right, Is.GreaterThanOrEqualTo(0f), $"{name}: right foot bone {right:+0.000;-0.000} m above the floor");
            }
        }

        static Transform Bone(StageAvatar avatar, HumanBodyBones bone) => avatar.Instance.Humanoid.GetBoneTransform(bone);

        static float LowestFoot(StageAvatar avatar) =>
            Mathf.Min(Bone(avatar, HumanBodyBones.LeftFoot).position.y, Bone(avatar, HumanBodyBones.RightFoot).position.y);
    }
}
