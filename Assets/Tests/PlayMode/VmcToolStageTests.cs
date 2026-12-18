using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;
using VirtualLive.Stage;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 이슈 #238 완료 기준: 다리를 추적하지 않는 VMC 도구(이슈 #161)처럼 다리 회전을 정확히 identity로, Hips 위치를
    // (0.011, 0.508, 2.1) m로 보내는 입력에서 두 무대 아바타가 무릎을 펴고 서고, 제자리(앞뒤 0.1 m 안)에 선다.
    // 도구 대신 같은 내용의 VMC 데이터그램을 VMC 어댑터의 수신 상태(VmcPoseState)와 변환기에 바로 넣는다. UDP는 쓰지 않는다.
    public sealed class VmcToolStageTests
    {
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        sealed class ToolSource : IMotionSource
        {
            static readonly HumanBodyBones[] Legs =
            {
                HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg,
                HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
                HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
            };

            readonly VmcPoseState _state = new VmcPoseState(VmcPoseState.DefaultFreshWindow);
            readonly VmcFrame _frame = new VmcFrame();
            readonly byte[] _datagram;

            public ToolSource()
            {
                var w = new OscWriter(4096);
                w.BeginBundle();
                Pose(w, VmcNames.RootAddress, "root", Vector3.zero);
                Pose(w, VmcNames.BoneAddress, "Hips", new Vector3(0.011f, 0.508f, 2.1f));
                foreach (var bone in new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head })
                    Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero);
                foreach (var bone in Legs) Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero);
                w.EndBundle();
                _datagram = w.ToArray();
            }

            static void Pose(OscWriter w, string address, string name, Vector3 p)
            {
                w.BeginMessage(address, "sfffffff");
                w.String(name);
                w.Float(p.x);
                w.Float(p.y);
                w.Float(p.z);
                w.Float(0f);
                w.Float(0f);
                w.Float(0f);
                w.Float(1f);
                w.EndMessage();
            }

            public string SourceId => "vmc";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!_state.Apply(_datagram, Stopwatch.GetTimestamp(), _frame)) return false;
                VmcFrameConverter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                destination.SourceTime = MotionClock.Seconds;
                destination.ReceiveTime = MotionClock.Seconds;
                return true;
            }

            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator ToolWithUntrackedLegs_BothAvatarsStandStraightInPlace([Values(true, false)] bool lockFeet)
        {
            var host = new GameObject("VmcToolStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new ToolSource();
            bootstrap.LockFeet = lockFeet;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var floor = bootstrap.Rig.Root.transform.Find("Set/Floor");
            Assert.That(floor, Is.Not.Null, "the stage floor");
            var floorY = floor.position.y;

            // 첫 프레임부터 대기 자세라 섞기는 없다. 발 고정이 자리 잡을 시간을 조금 준다.
            var until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;

            foreach (var avatar in bootstrap.Rig.Avatars)
            {
                var name = avatar.Spec.Name;
                var root = avatar.Instance.transform;
                var hips = root.InverseTransformPoint(Bone(avatar, HumanBodyBones.Hips).position);
                var knee = Vector3.Angle(
                    Bone(avatar, HumanBodyBones.LeftUpperLeg).position - Bone(avatar, HumanBodyBones.LeftLowerLeg).position,
                    Bone(avatar, HumanBodyBones.LeftFoot).position - Bone(avatar, HumanBodyBones.LeftLowerLeg).position);
                var left = Bone(avatar, HumanBodyBones.LeftFoot).position.y - floorY;
                var right = Bone(avatar, HumanBodyBones.RightFoot).position.y - floorY;
                Debug.Log($"[vmc-tool] lockFeet={lockFeet} {name}: hips local {hips.x:+0.000;-0.000} / {hips.y:0.000} / {hips.z:+0.000;-0.000} m, knee {knee:0.0}°, feet {left:+0.000;-0.000} / {right:+0.000;-0.000} m");
                Assert.That(knee, Is.GreaterThan(170f), $"{name}: the knee is straight");
                Assert.That(Mathf.Abs(hips.z), Is.LessThan(0.1f), $"{name}: in place front to back");
                Assert.That(Mathf.Abs(hips.x), Is.LessThan(0.1f), $"{name}: in place sideways");
                Assert.That(Mathf.Min(left, right), Is.GreaterThanOrEqualTo(-0.01f), $"{name}: feet not below the floor");
                Assert.That(Mathf.Max(left, right), Is.LessThan(0.2f), $"{name}: feet on the floor, not floating");
            }
        }

        static Transform Bone(StageAvatar avatar, HumanBodyBones bone) => avatar.Instance.Humanoid.GetBoneTransform(bone);
    }
}
