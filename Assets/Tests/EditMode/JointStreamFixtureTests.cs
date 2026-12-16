using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input.Wire;

namespace VirtualLive.Tests
{
    /// <summary>
    /// Reads packets written by the Python sender (Tools/make_joint_stream_fixture.py) with the C#
    /// codec and writes them back, so both sides agree byte for byte. The fixture is frame 120 of
    /// dataset-1_dance-short_normal_001.bvh. Regenerate it when the wire format or sender changes.
    /// </summary>
    public class JointStreamFixtureTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        static readonly string[] JointNames =
        {
            "joint_Root", "Hips", "Spine", "Chest", "Neck", "Head",
            "Shoulder_L", "UpperArm_L", "LowerArm_L", "Hand_L",
            "Shoulder_R", "UpperArm_R", "LowerArm_R", "Hand_R",
            "UpperLeg_L", "LowerLeg_L", "Foot_L", "Toes_L",
            "UpperLeg_R", "LowerLeg_R", "Foot_R", "Toes_R",
        };

        static readonly short[] Parents = { -1, 0, 1, 2, 3, 4, 3, 6, 7, 8, 3, 10, 11, 12, 1, 14, 15, 16, 1, 18, 19, 20 };

        static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(FixtureDir, name));

        [Test]
        public void PythonSkeletonPacket_DecodesAndReencodesIdentically()
        {
            var bytes = Load("joint_stream_v1_skeleton.bytes");

            Assert.That(JointStreamCodec.PeekType(bytes), Is.EqualTo(JointStreamPacketType.Skeleton));
            Assert.That(JointStreamCodec.TryReadSkeleton(bytes, out var skeleton), Is.True);
            Assert.That(skeleton.SourceId, Is.EqualTo("bvh-recorded"));
            Assert.That(skeleton.Joints.Count, Is.EqualTo(22));
            for (var i = 0; i < JointNames.Length; i++)
            {
                Assert.That(skeleton.Joints[i].Name, Is.EqualTo(JointNames[i]));
                Assert.That(skeleton.Joints[i].Parent, Is.EqualTo(Parents[i]));
            }
            Assert.That(skeleton.Joints[1].RestOffset, Is.EqualTo(new Vector3(-11.2566f, 91.3362f, 32.6117f)));
            Assert.That(skeleton.Joints[2].RestOffset, Is.EqualTo(new Vector3(15.7357f, 0f, 0f)));

            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteSkeleton(skeleton, buffer);
            Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(bytes));
        }

        [Test]
        public void PythonFramePacket_DecodesAndReencodesIdentically()
        {
            var skeletonBytes = Load("joint_stream_v1_skeleton.bytes");
            Assert.That(JointStreamCodec.TryReadSkeleton(skeletonBytes, out var skeleton), Is.True);
            var bytes = Load("joint_stream_v1_frame.bytes");
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(1400));

            var frame = new JointStreamFrame();
            Assert.That(JointStreamCodec.PeekType(bytes), Is.EqualTo(JointStreamPacketType.Frame));
            Assert.That(JointStreamCodec.TryReadFrame(bytes, frame), Is.True);
            Assert.That(frame.SourceId, Is.EqualTo("bvh-recorded"));
            Assert.That(frame.SkeletonId, Is.EqualTo(skeleton.SkeletonId));
            Assert.That(frame.Sequence, Is.EqualTo(0x01020304u));
            Assert.That(frame.SourceTimeMicros, Is.EqualTo(1_765_000_000_123_456UL));
            Assert.That(frame.JointCount, Is.EqualTo(22));

            // Root position is the Hips position channels of frame 120 (joint_Root is fixed).
            Assert.That(frame.RootPosition.x, Is.EqualTo(0.760129f).Within(1e-4f));
            Assert.That(frame.RootPosition.y, Is.EqualTo(92.7363f).Within(1e-3f));
            Assert.That(frame.RootPosition.z, Is.EqualTo(-190.311f).Within(1e-3f));

            // joint_Root has zero rotation channels; every joint is a unit quaternion.
            Assert.That(frame.Rotations[0], Is.EqualTo(Quaternion.identity));
            for (var i = 0; i < frame.JointCount; i++)
            {
                var q = frame.Rotations[i];
                var norm = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                Assert.That(norm, Is.EqualTo(1f).Within(1e-5f), JointNames[i]);
                Assert.That(frame.Confidence[i], Is.EqualTo(Mathf.Round(i * 255f / 21f) / 255f).Within(1e-6f));
            }

            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteFrame(frame, buffer);
            Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(bytes));
        }
    }
}
