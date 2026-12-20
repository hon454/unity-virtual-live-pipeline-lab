using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 웅크린 녹화 입력에서 웹캠으로 바꾸기(#224). 웹캠 어댑터가 다리를 선 자세(신뢰도 1)로, 엉덩이를 선 높이로 보내므로
    // 두 무대 아바타가 1초 안에 일어서고, 넘어가는 동안 발이 바닥 아래로 가지 않아야 한다. 웹캠 쪽은 실제 카메라와 UDP 없이
    // 합성 패킷(EditMode 고정값 webcam_tpose.bytes)을 어댑터에 바로 넣는다.
    public sealed class WebcamLegSwitchStageTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 웅크린 자세(대기 자세 테스트 #196과 같다): 허벅지 앞 60°, 무릎 120°, 엉덩이 0.5 m.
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
                destination.SetBone(HumanBodyBones.LeftUpperLeg, Quaternion.Euler(-60f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.RightUpperLeg, Quaternion.Euler(-60f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.LeftLowerLeg, Quaternion.Euler(120f, 0f, 0f), 1f);
                destination.SetBone(HumanBodyBones.RightLowerLeg, Quaternion.Euler(120f, 0f, 0f), 1f);
                destination.HipsPosition = new Vector3(0f, 0.5f, 0f);
                return true;
            }

            public void Dispose() { }
        }

        // 합성 웹캠 패킷을 읽을 때마다 시퀀스와 t0을 무대 시계로 올려 어댑터로 바꾼다.
        sealed class SyntheticWebcamSource : IMotionSource
        {
            const int SequenceOffset = 6 + 1 + 6, T0Offset = SequenceOffset + 4;
            static readonly byte[] Id = Encoding.UTF8.GetBytes("webcam");
            readonly WebcamFrameConverter _converter = new WebcamFrameConverter();
            readonly WebcamFrame _frame = new WebcamFrame();
            readonly byte[] _packet;
            uint _sequence;

            public SyntheticWebcamSource(byte[] packet) => _packet = packet;

            public string SourceId => "webcam";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_packet.AsSpan(SequenceOffset, 4), ++_sequence);
                BinaryPrimitives.WriteUInt64LittleEndian(_packet.AsSpan(T0Offset, 8), (ulong)(MotionClock.Seconds * 1e6));
                if (!WebcamPacket.TryRead(_packet, Id, _frame)) return false;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                destination.ReceiveTime = MotionClock.Seconds;
                return true;
            }

            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator SwitchFromACrouchToWebcam_BothAvatarsStand_FeetStayAboveTheFloor([Values(true, false)] bool lockFeet)
        {
            var host = new GameObject("WebcamLegSwitchStageTest");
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
                crouchHips[a] = PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.Hips).position.y - floorY;

            // 클린업의 시계는 실제 시간이다. 바꾼 뒤 1초를 보고, 그 끝의 자세를 판정한다.
            bootstrap.MotionSource = new SyntheticWebcamSource(File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes")));
            var until = Time.realtimeSinceStartup + 1f;
            var lowest = float.PositiveInfinity;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                for (var a = 0; a < avatars.Count; a++) lowest = Mathf.Min(lowest, LowestFoot(avatars[a]) - floorY);
            }
            Debug.Log($"[webcam-legs] lockFeet={lockFeet}: lowest foot bone during the switch {lowest:+0.000;-0.000} m above the floor");

            for (var a = 0; a < avatars.Count; a++)
            {
                var name = avatars[a].Spec.Name;
                var hips = PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.Hips).position.y - floorY;
                var left = PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.LeftFoot).position.y - floorY;
                var right = PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.RightFoot).position.y - floorY;
                var knee = Vector3.Angle(
                    PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.LeftUpperLeg).position - PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.LeftLowerLeg).position,
                    PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.LeftFoot).position - PlayModeTestSupport.Bone(avatars[a], HumanBodyBones.LeftLowerLeg).position);
                Debug.Log($"[webcam-legs] lockFeet={lockFeet} {name}: hips {crouchHips[a]:0.000} -> {hips:0.000} m, knee {knee:0.0}°, feet {left:+0.000;-0.000} / {right:+0.000;-0.000} m");
                Assert.That(hips, Is.GreaterThan(crouchHips[a] + 0.1f), $"{name}: the avatar stood up");
                Assert.That(knee, Is.GreaterThan(170f), $"{name}: the left knee is straight one second after the switch");
            }
            Assert.That(lowest, Is.GreaterThanOrEqualTo(0f), "no foot bone went below the floor during the switch");
        }

        static float LowestFoot(StageAvatar avatar) =>
            Mathf.Min(PlayModeTestSupport.Bone(avatar, HumanBodyBones.LeftFoot).position.y, PlayModeTestSupport.Bone(avatar, HumanBodyBones.RightFoot).position.y);
    }
}
