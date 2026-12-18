using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Retarget;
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

        // 손을 얼굴 옆에 두는 자세: 손 위치(#231)가 손을 아바타 얼굴 옆으로 옮겨 팔 방향이 일부러 사람과 달라진다.
        // 이 둘은 손 위치를 끈 방향만의 리타기팅으로 보고, 나머지 셋(한 손 들기, 머리 위, 차렷)은 켠 채로도 본다.
        static bool HandsAtTheFace(WebcamArmPoses.Pose pose) =>
            pose == WebcamArmPoses.Pose.HandsAtFace || pose == WebcamArmPoses.Pose.HandsBesideFace;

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
            var placed = Worst(bootstrap, pose, "hands placed", out var placedAt);

            bootstrap.Retargeter.PlaceHands = false;
            until = Time.realtimeSinceStartup + 0.3f;
            while (Time.realtimeSinceStartup < until) yield return null;
            var directionOnly = Worst(bootstrap, pose, "direction only", out var directionOnlyAt);

            Assert.That(directionOnly, Is.LessThan(WebcamArmPoses.ToleranceDegrees), $"{pose} direction only: worst {directionOnlyAt}");
            if (!HandsAtTheFace(pose))
                Assert.That(placed, Is.LessThan(WebcamArmPoses.ToleranceDegrees), $"{pose} hands placed: worst {placedAt}");
        }

        // 이슈 #233: 세계 점이 화면 안에서 팔을 틀어 놓아도(실제 테이크의 오른 아래팔 21도, 왼 위팔 9도) 패킷의 이미지 좌표가
        // 참 자세면 두 아바타의 팔이 사람을 따른다. 손 위치는 끄고 방향만의 리타기팅으로 본다. 이미지가 없는 같은 세계 점은
        // 그만큼 틀어진 것을 함께 확인한다.
        [UnityTest]
        public IEnumerator StageAvatarArms_FollowTheImage_WhenWorldPointsTurnTheArms(
            [Values(WebcamArmPoses.Pose.HandsAtFace, WebcamArmPoses.Pose.HandsBesideFace)] WebcamArmPoses.Pose pose)
        {
            var truth = WebcamArmPoses.Packet(pose, WebcamArmPoses.DepthRatioHigh);
            var turned = WebcamArmPoses.WorldTurnedInPlane(truth);
            var worst = new float[2];
            var labels = new[] { "world only", "with image" };
            var packets = new[] { turned, WebcamArmPoses.WithImageOf(turned, truth, 16f / 9f) };
            for (var k = 0; k < 2; k++)
            {
                var host = new GameObject("WebcamImageDirectionStageTest");
                _objects.Add(host);
                var bootstrap = host.AddComponent<StageBootstrap>();
                bootstrap.BuildOnStart = false;
                PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
                bootstrap.MotionSource = new PoseSource(packets[k]);
                yield return bootstrap.Build();
                Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
                bootstrap.Retargeter.PlaceHands = false;
                var until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                worst[k] = Worst(bootstrap, pose, labels[k], out var at);
                if (k == 1) Assert.That(worst[k], Is.LessThan(WebcamArmPoses.ToleranceDegrees), $"{pose} with image: worst {at}");
                Object.Destroy(host);
                yield return null;
            }
            Assert.That(worst[0], Is.GreaterThan(worst[1] + 5f), "the world points alone should turn the arms");
        }

        static float Worst(StageBootstrap bootstrap, WebcamArmPoses.Pose pose, string label, out string worstAt)
        {
            var log = new StringBuilder($"[webcam-arms] {pose} x{WebcamArmPoses.DepthRatioHigh} {label}:");
            var worst = 0f;
            worstAt = "";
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
            return worst;
        }

        // 이슈 #231: 손을 어깨 너비로 벌려 얼굴 옆에 든 자세에서, 두 아바타의 손(손목에서 가운뎃손가락 끝까지)이 제 얼굴
        // 가장자리 밖에 있는지. 아바타 머리는 어깨에 비해 커서(SampleA는 어깨보다 넓다), 방향만 옮기면 손끝이 턱과 뺨 앞에 왔다. 같은 무대에서
        // 손 위치를 끄고 다시 재서, 손 위치가 손을 밖으로 옮겼는지도 확인한다.
        [UnityTest]
        public IEnumerator StageAvatarHands_StayBesideTheirOwnFaces()
        {
            var host = new GameObject("WebcamHandPlacementStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new PoseSource(WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsBesideFace, WebcamArmPoses.DepthRatioHigh));
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var retargeter = bootstrap.Retargeter;
            Assert.That(retargeter.PlaceHands, Is.True, "on by default");

            var until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            var placed = HandGaps(bootstrap, "on");

            retargeter.PlaceHands = false;
            until = Time.realtimeSinceStartup + 0.3f;
            while (Time.realtimeSinceStartup < until) yield return null;
            var directionOnly = HandGaps(bootstrap, "off");

            foreach (var kv in placed)
            {
                Assert.That(kv.Value, Is.GreaterThan(0.03f), $"{kv.Key}: the hand covers the face");
                Assert.That(kv.Value, Is.LessThan(HandPlacement.MaxGap + 0.03f), $"{kv.Key}: the hand is thrown far out");
            }
            // 합성 자세는 실제 테이크보다 덜 안쪽이라 방향만 옮겨도 손이 얼굴 가장자리에 걸치는 정도(1~3 cm)다. 손 위치가 손을
            // 그보다 밖으로 옮겼는지 본다(실제 테이크의 전후는 #231의 PR 본문).
            foreach (var kv in directionOnly)
                Assert.That(placed[kv.Key] - kv.Value, Is.GreaterThan(0.02f), $"{kv.Key}: hand placement did not move the hand out");
        }

        // #227의 원래 테이크 자세(손을 얼굴 높이로 듦)를 무대 기본값(손 위치 켬)으로 본다. 손 위치가 아래팔 방향을 바꾸므로
        // (SampleA 16°) 방향 대신 결과를 본다: 손이 제 얼굴을 가리지 않고, 얼굴 옆 MaxGap 근처에 머문다.
        [UnityTest]
        public IEnumerator StageAvatarHands_AtFaceHeight_StayBesideTheirOwnFaces()
        {
            var host = new GameObject("WebcamHandsAtFaceStageTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new PoseSource(WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsAtFace, WebcamArmPoses.DepthRatioHigh));
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            Assert.That(bootstrap.Retargeter.PlaceHands, Is.True, "on by default");

            var until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;

            // SampleA의 손은 이 자세에서 턱 바로 아래(손 위 끝이 턱보다 1.7 cm 아래)에 온다. 손 위치가 부분으로 세는 턱 아래
            // HeightMargin까지 넣어 잰다.
            foreach (var kv in HandGaps(bootstrap, "hands at face, on", HandPlacement.HeightMargin))
            {
                Assert.That(float.IsPositiveInfinity(kv.Value), Is.False, $"{kv.Key}: the hand is away from the face's height");
                Assert.That(kv.Value, Is.GreaterThan(0.03f), $"{kv.Key}: the hand covers the face");
                Assert.That(kv.Value, Is.LessThan(HandPlacement.MaxGap + 0.03f), $"{kv.Key}: the hand is thrown far out");
            }

            // 견줄 값으로 끈 상태를 기록만 한다(방향 검사는 StageAvatarArms_FollowThePerson).
            bootstrap.Retargeter.PlaceHands = false;
            until = Time.realtimeSinceStartup + 0.3f;
            while (Time.realtimeSinceStartup < until) yield return null;
            HandGaps(bootstrap, "hands at face, off", HandPlacement.HeightMargin);
        }

        // 아바타마다 두 손의 얼굴 간격(미터): 손목, 가운데, 손가락 끝 중 머리 높이(턱~정수리, margin만큼 넓혀)에 든 점이 제 쪽 얼굴 가장자리
        // 밖으로 떨어진 거리의 가장 작은 값. 틀은 HandPlacement와 같다(어깨선과 엉덩이 → 목).
        static Dictionary<string, float> HandGaps(StageBootstrap bootstrap, string label, float margin = 0f)
        {
            var gaps = new Dictionary<string, float>();
            var log = new StringBuilder($"[webcam-hands] {label}:");
            foreach (var avatar in bootstrap.Rig.Avatars)
            {
                var root = avatar.Instance.transform;
                Assert.That(bootstrap.Retargeter.TryGetHeadShape(root, out var head), Is.True, avatar.Spec.Name);
                var a = avatar.Instance.Humanoid;
                Vector3 P(HumanBodyBones b) => a.GetBoneTransform(b).position;
                var x = (P(HumanBodyBones.RightUpperArm) - P(HumanBodyBones.LeftUpperArm)).normalized;
                var up = P(HumanBodyBones.Neck) - P(HumanBodyBones.Hips);
                up = (up - Vector3.Dot(up, x) * x).normalized;
                var center = P(HumanBodyBones.Head);
                var scale = root.lossyScale.y;
                foreach (var (side, hand, middle, distal) in new[]
                         {
                             (-1f, HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal),
                             (1f, HumanBodyBones.RightHand, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal),
                         })
                {
                    var wrist = P(hand);
                    var tip = P(distal) + (P(distal) - P(middle));
                    var gap = float.PositiveInfinity;
                    float low = float.PositiveInfinity, high = float.NegativeInfinity;
                    foreach (var p in new[] { wrist, 0.5f * (wrist + tip), tip })
                    {
                        var d = p - center;
                        var y = Vector3.Dot(d, up);
                        low = Mathf.Min(low, y);
                        high = Mathf.Max(high, y);
                        if (y < -(head.Below + margin) * scale || y > (head.Above + margin) * scale) continue;
                        gap = Mathf.Min(gap, side * Vector3.Dot(d, x) - head.HalfWidth * scale);
                    }
                    var key = $"{avatar.Spec.Name} {hand}";
                    gaps[key] = gap;
                    log.Append($"\n  {key}: {gap * 100f:0.0} cm, hand {low * 100f:0.0}~{high * 100f:0.0} cm from the head bone (head {head})");
                }
            }
            Debug.Log(log.ToString());
            return gaps;
        }
    }
}
