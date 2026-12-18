using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Retarget;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #227: 화면 안의 팔이 사람과 같은 쪽을 향하는지. 알려진 자세 넷의 사람 팔(<see cref="WebcamArmPoses"/>)을
    /// MediaPipe처럼 깊이를 부풀린 합성 랜드마크로 쓰고, 어댑터 → 클린업(기본 설정) → 리타기터(근육 공간)를 거친 아바타의
    /// 위팔·아래팔 방향을 사람 팔의 방향과 비교한다. 목표는 숨은 정규화 리그 하나다(무대 VRM 아바타는 PlayMode
    /// <c>WebcamArmDirectionStageTests</c>).
    /// </summary>
    public class WebcamArmDirectionTests
    {
        static readonly byte[] SourceId = Encoding.UTF8.GetBytes("webcam");
        const double Dt = 1.0 / 30.0;

        readonly List<Object> _objects = new List<Object>();
        NormalizedHumanoidRig _target;
        HumanoidRetargeter _retargeter;

        [SetUp]
        public void SetUp()
        {
            var retargeterHost = Track(new GameObject("Retargeter"));
            _retargeter = retargeterHost.AddComponent<HumanoidRetargeter>();
            _objects.Add(_retargeter.SourceRig.Avatar);
            var targetHost = Track(new GameObject("TargetHost"));
            targetHost.transform.position = new Vector3(2f, 0f, 0f);
            _target = new NormalizedHumanoidRig(targetHost.transform, "Target");
            _objects.Add(_target.Avatar);
            Assert.That(_retargeter.AddTarget(_target.Avatar, _target.Root), Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            _retargeter.ClearTargets();
            foreach (var o in _objects)
                if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        GameObject Track(GameObject go)
        {
            _objects.Add(go);
            return go;
        }

        [Test]
        public void ArmsFollowThePerson_ThroughCleanupAndRetargeting(
            [Values] WebcamArmPoses.Pose pose,
            [Values(WebcamArmPoses.DepthRatioLow, WebcamArmPoses.DepthRatioHigh)] float depthRatio)
        {
            var converter = new WebcamFrameConverter();
            var cleanup = new MotionCleanup();
            var source = new PacketSource(converter);
            var output = new MotionFrame();
            var packet = WebcamArmPoses.Packet(pose, depthRatio);
            // 1.5초: 클린업의 첫 섞기와 떨림 필터가 자리 잡는다.
            for (var i = 0; i < 45; i++)
            {
                source.Next = WebcamArmPoses.Stamp(packet, i, i * Dt);
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True, $"frame {i}");
            }
            _retargeter.Apply(output);

            foreach (var bone in WebcamArmPoses.Segments)
            {
                var expected = WebcamArmPoses.PersonDirection(pose, bone);
                var avatar = WebcamArmPoses.Direction(_target.Root, _target.GetBone(bone), _target.GetBone(WebcamArmPoses.Child(bone)));
                Assert.That(Vector3.Angle(avatar, expected), Is.LessThan(WebcamArmPoses.ToleranceDegrees),
                    $"{pose} x{depthRatio} {bone}: person {expected:F2}, avatar {avatar:F2}");
            }
        }

        /// <summary>
        /// 위 테스트가 실제로 고친 것을 보는지: 부풀린 깊이를 그대로 믿으면 손을 얼굴 높이로 든 위팔이 허용 오차보다
        /// 크게 앞으로 기운다(실제 테이크에서 본 모양).
        /// </summary>
        [Test]
        public void RawMediaPipeDepth_WouldTiltTheRaisedArmsPastTheTolerance()
        {
            foreach (var bone in new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm })
            {
                var raw = WebcamArmPoses.LandmarkDirection(WebcamArmPoses.Pose.HandsAtFace, bone, WebcamArmPoses.DepthRatioHigh);
                var person = WebcamArmPoses.PersonDirection(WebcamArmPoses.Pose.HandsAtFace, bone);
                Assert.That(Vector3.Angle(raw, person), Is.GreaterThan(WebcamArmPoses.ToleranceDegrees), bone.ToString());
            }
        }

        [Test]
        public void ConverterAlone_ArmDepthIsScaled_SoTwiceTheDepthGivesThePersonsArm()
        {
            var converter = new WebcamFrameConverter();
            var result = new MotionFrame();
            var frame = new WebcamFrame();
            var packet = WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsAtFace, 1f / WebcamFrameConverter.ArmDepthScale);
            Assert.That(WebcamPacket.TryRead(packet, SourceId, frame), Is.True);
            converter.Convert(frame, result);
            // 몸통은 T자세 어깨라 identity다. 위팔과 아래팔의 세계 방향이 사람 팔 그대로다.
            var upper = result.GetRotation(HumanBodyBones.LeftUpperArm);
            Assert.That(Vector3.Angle(upper * Vector3.left,
                WebcamArmPoses.PersonDirection(WebcamArmPoses.Pose.HandsAtFace, HumanBodyBones.LeftUpperArm)), Is.LessThan(0.5f));
            var fore = upper * result.GetRotation(HumanBodyBones.LeftLowerArm) * Vector3.left;
            Assert.That(Vector3.Angle(fore,
                WebcamArmPoses.PersonDirection(WebcamArmPoses.Pose.HandsAtFace, HumanBodyBones.LeftLowerArm)), Is.LessThan(0.5f));
        }

        [Test]
        public void PoseTable_IsTheSameInBothTestAssemblies()
        {
            var tests = Path.Combine(Application.dataPath, "Tests");
            Assert.That(File.ReadAllText(Path.Combine(tests, "PlayMode", "WebcamArmPoses.cs")),
                Is.EqualTo(File.ReadAllText(Path.Combine(tests, "EditMode", "WebcamArmPoses.cs"))));
        }

        sealed class PacketSource : IMotionSource
        {
            readonly WebcamFrameConverter _converter;
            readonly WebcamFrame _frame = new WebcamFrame();
            public byte[] Next;

            public PacketSource(WebcamFrameConverter converter) => _converter = converter;

            public MotionSourceStatus Status => MotionSourceStatus.Receiving;
            public string SourceId => "webcam";

            public bool TryReadLatest(MotionFrame destination)
            {
                if (Next == null || !WebcamPacket.TryRead(Next, WebcamArmDirectionTests.SourceId, _frame)) return false;
                Next = null;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                return true;
            }

            public void Dispose() { }
        }
    }
}
