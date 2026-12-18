using System;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #233: 패킷에 이미지 좌표가 있으면 팔 마디(위팔, 아래팔)의 화면 안 방향은 이미지에서, 화면 안 길이와 깊이는
    /// 세계 점에서 받는다. 세계 점을 화면 안에서 돌려 놓은 패킷에 참 자세의 이미지 좌표를 실으면, 참 자세를 이미지 없이
    /// 바꾼 것과 같은 회전이 나와야 한다(화면 안 회전은 화면 안 길이와 깊이를 바꾸지 않는다).
    /// </summary>
    public class WebcamImageDirectionTests
    {
        static readonly byte[] SourceId = Encoding.UTF8.GetBytes("webcam");
        const float Aspect = 16f / 9f;

        /// <summary>같다고 볼 회전 차이(도). float32 이미지 좌표의 반올림만 남는다.</summary>
        const float SameDegrees = 0.05f;

        static readonly HumanBodyBones[] ArmBones =
        {
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        };

        static MotionFrame Convert(byte[] packet, bool mirror)
        {
            var frame = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(packet, SourceId, frame), Is.True);
            var result = new MotionFrame();
            new WebcamFrameConverter { Mirror = mirror }.Convert(frame, result);
            return result;
        }

        static void AssertSameArms(MotionFrame expected, MotionFrame actual, string label)
        {
            foreach (var bone in ArmBones)
            {
                Assert.That(Quaternion.Angle(expected.GetRotation(bone), actual.GetRotation(bone)), Is.LessThan(SameDegrees),
                    $"{label} {bone}");
                Assert.That(actual.GetConfidence(bone), Is.EqualTo(expected.GetConfidence(bone)), $"{label} {bone} confidence");
            }
        }

        [Test]
        public void ImageBlock_IsRead()
        {
            var packet = WebcamArmPoses.WithImage(WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsAtFace, 1f), Aspect);
            Assert.That(packet.Length, Is.EqualTo(959 + WebcamPacket.ImageBlockSize));
            var frame = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(packet, SourceId, frame), Is.True);
            Assert.That(frame.HasBody && frame.HasFace && frame.HasImage, Is.True);
            Assert.That(frame.ImageAspect, Is.EqualTo(Aspect));
            // 왼어깨 (0.1875, -0.5)의 정사영
            Assert.That(frame.ImagePoints[WebcamFrameConverter.LeftShoulder].x, Is.EqualTo(0.5f + 0.5f * 0.1875f / Aspect).Within(1e-6f));
            Assert.That(frame.ImagePoints[WebcamFrameConverter.LeftShoulder].y, Is.EqualTo(0.25f).Within(1e-6f));

            var plain = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsAtFace, 1f), SourceId, plain), Is.True);
            Assert.That(plain.HasImage, Is.False);
        }

        [Test]
        public void ImageThatAgreesWithTheWorld_ChangesNothing([Values] WebcamArmPoses.Pose pose, [Values] bool mirror)
        {
            var world = WebcamArmPoses.Packet(pose, WebcamArmPoses.DepthRatioHigh);
            AssertSameArms(Convert(world, mirror), Convert(WebcamArmPoses.WithImage(world, Aspect), mirror), $"{pose}");
        }

        [Test]
        public void WorldArmsTurnedInThePlane_FollowTheImage([Values] WebcamArmPoses.Pose pose, [Values] bool mirror)
        {
            var truth = WebcamArmPoses.Packet(pose, WebcamArmPoses.DepthRatioHigh);
            var turned = WebcamArmPoses.WorldTurnedInPlane(truth);
            var expected = Convert(truth, mirror);

            // 이미지가 없으면 세계 점이 튼 만큼 다르다(이 테스트가 무엇을 재는지 확인).
            var worldOnly = Convert(turned, mirror);
            Assert.That(Quaternion.Angle(expected.GetRotation(Avatar(HumanBodyBones.RightLowerArm, mirror)),
                worldOnly.GetRotation(Avatar(HumanBodyBones.RightLowerArm, mirror))), Is.GreaterThan(5f));

            // 이미지 좌표는 참 자세의 것, 세계 점은 틀어 놓은 것.
            AssertSameArms(expected, Convert(WebcamArmPoses.WithImageOf(turned, truth, Aspect), mirror), $"{pose}");
        }

        [Test]
        public void BadImagePoints_FallBackToTheWorldPoints([Values] bool mirror)
        {
            var world = WebcamArmPoses.WorldTurnedInPlane(WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsBesideFace, WebcamArmPoses.DepthRatioHigh));
            var expected = Convert(world, mirror);
            var bad = new[]
            {
                ("NaN aspect", WebcamArmPoses.WithImage(world, float.NaN)),
                ("zero aspect", WebcamArmPoses.WithImage(world, 0f)),
                ("negative aspect", WebcamArmPoses.WithImage(world, -1f)),
                ("NaN points", WebcamArmPoses.WithImage(world, Aspect, (i, p) => new Vector2(float.NaN, p.y))),
                ("infinite points", WebcamArmPoses.WithImage(world, Aspect, (i, p) => new Vector2(p.x, float.PositiveInfinity))),
                ("all points in one place", WebcamArmPoses.WithImage(world, Aspect, (i, p) => new Vector2(0.5f, 0.5f))),
            };
            foreach (var (label, packet) in bad)
                AssertSameArms(expected, Convert(packet, mirror), label);
        }

        [Test]
        public void Aspect_ScalesImageWidthIntoHeights()
        {
            // 같은 이미지 좌표라도 가로세로비가 다르면 방향이 다르다: 가로세로비 1로 읽힌 16:9 이미지는 팔을 세운다.
            var world = WebcamArmPoses.Packet(WebcamArmPoses.Pose.HandsAtFace, 1f);
            var right = Convert(WebcamArmPoses.WithImage(world, Aspect), true);
            var squeezed = WebcamArmPoses.WithImage(world, Aspect);
            WriteAspect(squeezed, 1f);
            var wrong = Convert(squeezed, true);
            Assert.That(Quaternion.Angle(right.GetRotation(HumanBodyBones.LeftUpperArm), wrong.GetRotation(HumanBodyBones.LeftUpperArm)),
                Is.GreaterThan(1f));
        }

        static HumanBodyBones Avatar(HumanBodyBones performer, bool mirror)
        {
            if (mirror) return performer;
            return performer == HumanBodyBones.RightLowerArm ? HumanBodyBones.LeftLowerArm : performer;
        }

        static int ImageOffset(byte[] packet) => packet.Length - WebcamPacket.ImageBlockSize - 1 -
            ((packet[5] & WebcamPacket.FlagFace) != 0 ? (WebcamPacket.BlendShapeCount + WebcamPacket.MatrixFloatCount) * 4 : 0);

        static void WriteAspect(byte[] packet, float aspect) =>
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(ImageOffset(packet), 4),
                BitConverter.SingleToInt32Bits(aspect));
    }
}
