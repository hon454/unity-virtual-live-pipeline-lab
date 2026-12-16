using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input.Wire;

namespace VirtualLive.Tests
{
    public class JointStreamCodecTests
    {
        static JointStreamSkeleton MakeSkeleton()
        {
            var skeleton = new JointStreamSkeleton { SourceId = "bvh-recorded", SkeletonId = 0xA1B2C3D4 };
            skeleton.Joints.Add(new JointStreamJoint("Hips", -1, new Vector3(0f, 95.5f, 0f)));
            skeleton.Joints.Add(new JointStreamJoint("Spine", 0, new Vector3(0f, 10.25f, -1f)));
            skeleton.Joints.Add(new JointStreamJoint("LeftUpLeg", 0, new Vector3(9f, -2f, 0f)));
            skeleton.Joints.Add(new JointStreamJoint("頭", 1, new Vector3(0f, 30f, 0f)));
            return skeleton;
        }

        static JointStreamFrame MakeFrame(int jointCount)
        {
            var frame = new JointStreamFrame
            {
                SourceId = "bvh-recorded",
                SkeletonId = 7,
                Sequence = uint.MaxValue,
                SourceTimeMicros = 1_234_567_890_123UL,
                RootPosition = new Vector3(-12.5f, 98.25f, 3f),
                JointCount = jointCount,
            };
            for (var i = 0; i < jointCount; i++)
            {
                frame.Rotations[i] = Quaternion.Euler(i * 7f, i * -3f, i * 1.5f);
                frame.Confidence[i] = (i % 4) / 3f;
            }
            return frame;
        }

        static byte[] Encode(JointStreamFrame frame)
        {
            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteFrame(frame, buffer);
            return buffer.AsSpan(0, length).ToArray();
        }

        [Test]
        public void SkeletonPacket_RoundTrips()
        {
            var original = MakeSkeleton();
            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteSkeleton(original, buffer);
            var packet = buffer.AsSpan(0, length);

            Assert.That(JointStreamCodec.PeekType(packet), Is.EqualTo(JointStreamPacketType.Skeleton));
            Assert.That(JointStreamCodec.TryReadSkeleton(packet, out var decoded), Is.True);
            Assert.That(decoded.SourceId, Is.EqualTo(original.SourceId));
            Assert.That(decoded.SkeletonId, Is.EqualTo(original.SkeletonId));
            Assert.That(decoded.Joints.Count, Is.EqualTo(original.Joints.Count));
            for (var i = 0; i < original.Joints.Count; i++)
            {
                Assert.That(decoded.Joints[i].Name, Is.EqualTo(original.Joints[i].Name));
                Assert.That(decoded.Joints[i].Parent, Is.EqualTo(original.Joints[i].Parent));
                Assert.That(decoded.Joints[i].RestOffset, Is.EqualTo(original.Joints[i].RestOffset));
            }
        }

        [Test]
        public void FramePacket_RoundTripsExactlyExceptConfidenceQuantization()
        {
            var original = MakeFrame(24);
            var packet = Encode(original);
            var decoded = new JointStreamFrame();

            Assert.That(JointStreamCodec.PeekType(packet), Is.EqualTo(JointStreamPacketType.Frame));
            Assert.That(JointStreamCodec.TryReadFrame(packet, decoded), Is.True);
            Assert.That(decoded.SourceId, Is.EqualTo(original.SourceId));
            Assert.That(decoded.SkeletonId, Is.EqualTo(original.SkeletonId));
            Assert.That(decoded.Sequence, Is.EqualTo(original.Sequence));
            Assert.That(decoded.SourceTimeMicros, Is.EqualTo(original.SourceTimeMicros));
            Assert.That(decoded.RootPosition, Is.EqualTo(original.RootPosition));
            Assert.That(decoded.JointCount, Is.EqualTo(original.JointCount));
            for (var i = 0; i < original.JointCount; i++)
            {
                var a = original.Rotations[i];
                var b = decoded.Rotations[i];
                Assert.That((b.x, b.y, b.z, b.w), Is.EqualTo((a.x, a.y, a.z, a.w)), $"rotation {i}");
                Assert.That(decoded.Confidence[i], Is.EqualTo(original.Confidence[i]).Within(0.5f / 255f), $"confidence {i}");
            }
        }

        [Test]
        public void FramePacket_TypicalBvhSkeletonFitsInOneMtu()
        {
            // About 30 joints is a typical dance BVH skeleton.
            var packet = Encode(MakeFrame(30));
            Assert.That(packet.Length, Is.LessThanOrEqualTo(1400));
        }

        [Test]
        public void FramePacket_SameSourceDoesNotReallocateSourceId()
        {
            var decoded = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(Encode(MakeFrame(3)), decoded), Is.True);
            var first = decoded.SourceId;
            Assert.That(JointStreamCodec.TryReadFrame(Encode(MakeFrame(3)), decoded), Is.True);
            Assert.That(ReferenceEquals(first, decoded.SourceId), Is.True);
        }

        [Test]
        public void Confidence_ClampsAndRounds()
        {
            Assert.That(JointStreamCodec.EncodeConfidence(-1f), Is.EqualTo(0));
            Assert.That(JointStreamCodec.EncodeConfidence(float.NaN), Is.EqualTo(0));
            Assert.That(JointStreamCodec.EncodeConfidence(2f), Is.EqualTo(255));
            Assert.That(JointStreamCodec.EncodeConfidence(0.5f), Is.EqualTo(128));
            Assert.That(JointStreamCodec.DecodeConfidence(255), Is.EqualTo(1f));
        }

        [Test]
        public void Reader_RejectsTruncatedPacketsWithoutThrowing()
        {
            var packet = Encode(MakeFrame(5));
            var decoded = new JointStreamFrame();
            for (var length = 0; length < packet.Length; length++)
            {
                Assert.That(JointStreamCodec.TryReadFrame(packet.AsSpan(0, length), decoded), Is.False, $"length {length}");
            }

            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var skeletonLength = JointStreamCodec.WriteSkeleton(MakeSkeleton(), buffer);
            for (var length = 0; length < skeletonLength; length++)
            {
                Assert.That(JointStreamCodec.TryReadSkeleton(buffer.AsSpan(0, length), out _), Is.False, $"length {length}");
            }
        }

        [Test]
        public void Reader_RejectsTrailingBytes()
        {
            var packet = Encode(MakeFrame(2));
            var longer = new byte[packet.Length + 1];
            packet.CopyTo(longer, 0);
            Assert.That(JointStreamCodec.TryReadFrame(longer, new JointStreamFrame()), Is.False);
        }

        [Test]
        public void Reader_RejectsWrongMagicVersionOrType()
        {
            var good = Encode(MakeFrame(2));

            var badMagic = (byte[])good.Clone();
            badMagic[0] = (byte)'X';
            var badVersion = (byte[])good.Clone();
            badVersion[4] = 99;
            var badType = (byte[])good.Clone();
            badType[5] = 42;

            foreach (var packet in new[] { badMagic, badVersion, badType })
            {
                Assert.That(JointStreamCodec.PeekType(packet), Is.EqualTo(JointStreamPacketType.Invalid));
                Assert.That(JointStreamCodec.TryReadFrame(packet, new JointStreamFrame()), Is.False);
            }

            // A frame packet is not a skeleton packet.
            Assert.That(JointStreamCodec.TryReadSkeleton(good, out _), Is.False);
        }

        [Test]
        public void Reader_SurvivesRandomGarbage()
        {
            var random = new System.Random(1234);
            var decoded = new JointStreamFrame();
            var packet = new byte[256];
            for (var i = 0; i < 2000; i++)
            {
                random.NextBytes(packet);
                // Keep a valid header half of the time so the body parser is exercised.
                if (i % 2 == 0)
                {
                    packet[0] = 0x56; packet[1] = 0x4C; packet[2] = 0x4A; packet[3] = 0x53;
                    packet[4] = JointStreamCodec.Version;
                    packet[5] = (byte)(1 + i % 4 / 2);
                }
                var length = random.Next(packet.Length + 1);
                Assert.DoesNotThrow(() =>
                {
                    JointStreamCodec.TryReadFrame(packet.AsSpan(0, length), decoded);
                    JointStreamCodec.TryReadSkeleton(packet.AsSpan(0, length), out _);
                });
            }
        }

        [Test]
        public void SkeletonReader_RejectsParentAfterChild()
        {
            var skeleton = new JointStreamSkeleton { SourceId = "s", SkeletonId = 1 };
            skeleton.Joints.Add(new JointStreamJoint("Root", -1, Vector3.zero));
            skeleton.Joints.Add(new JointStreamJoint("Child", 1, Vector3.zero));
            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            var length = JointStreamCodec.WriteSkeleton(skeleton, buffer);
            Assert.That(JointStreamCodec.TryReadSkeleton(buffer.AsSpan(0, length), out _), Is.False);
        }

        [Test]
        public void Writer_RejectsTooLongSourceId()
        {
            var frame = MakeFrame(1);
            frame.SourceId = new string('a', JointStreamCodec.MaxSourceIdBytes + 1);
            Assert.Throws<ArgumentException>(() => JointStreamCodec.WriteFrame(frame, new byte[JointStreamCodec.MaxPacketSize]));
        }
    }
}
