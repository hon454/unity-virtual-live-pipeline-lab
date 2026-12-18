using System.Collections;
using System.Collections.Generic;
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
    // 이슈 #227: 무대의 두 VRM 아바타에서 웹캠 팔이 사람과 같은 쪽을 향하는지. 실제 카메라와 UDP 없이, 알려진 자세 넷을
    // MediaPipe처럼 깊이를 부풀린 합성 랜드마크 패킷(WebcamArmPoses)으로 어댑터에 바로 넣는다. 무대의 클린업과 리타기팅을
    // 거친 1.5초 뒤 아바타 위팔·아래팔의 방향(아바타 루트 공간)을 사람 팔의 방향과 비교한다.
    public sealed class WebcamArmDirectionStageTests
    {
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 패킷을 읽을 때마다 시퀀스와 t0을 무대 시계로 올려 어댑터로 바꾼다.
        sealed class PoseSource : IMotionSource
        {
            static readonly byte[] Id = Encoding.UTF8.GetBytes("webcam");
            readonly WebcamFrameConverter _converter = new WebcamFrameConverter();
            readonly WebcamFrame _frame = new WebcamFrame();
            readonly byte[] _packet;
            int _sequence;

            public PoseSource(byte[] packet) => _packet = packet;

            public string SourceId => "webcam";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!WebcamPacket.TryRead(WebcamArmPoses.Stamp(_packet, _sequence++, MotionClock.Seconds), Id, _frame)) return false;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                destination.ReceiveTime = MotionClock.Seconds;
                return true;
            }

            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator StageAvatarArms_FollowThePerson([Values] WebcamArmPoses.Pose pose)
        {
            var host = new GameObject("WebcamArmDirectionStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new PoseSource(WebcamArmPoses.Packet(pose, WebcamArmPoses.DepthRatioHigh));
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;

            var log = new StringBuilder($"[webcam-arms] {pose} x{WebcamArmPoses.DepthRatioHigh}:");
            var worst = 0f;
            var worstAt = "";
            foreach (var avatar in bootstrap.Rig.Avatars)
            {
                var animator = avatar.Instance.Humanoid;
                foreach (var bone in WebcamArmPoses.Segments)
                {
                    var shown = WebcamArmPoses.Direction(animator.transform, animator.GetBoneTransform(bone),
                        animator.GetBoneTransform(WebcamArmPoses.Child(bone)));
                    var person = WebcamArmPoses.PersonDirection(pose, bone);
                    var angle = Vector3.Angle(shown, person);
                    log.Append($"\n  {avatar.Spec.Name} {bone}: {angle:0.0}° (person {person:F2}, avatar {shown:F2})");
                    if (angle > worst)
                    {
                        worst = angle;
                        worstAt = $"{avatar.Spec.Name} {bone}";
                    }
                }
            }
            Debug.Log(log.ToString());
            Assert.That(worst, Is.LessThan(WebcamArmPoses.ToleranceDegrees), $"{pose}: worst {worstAt}");
        }
    }
}
