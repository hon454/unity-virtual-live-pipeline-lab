using System;
using System.Buffers.Binary;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Mvn;
using VirtualLive.Input.Wire;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// MVN datagram reading, segment mapping, coordinate conversion and bad values (#153). The cross
    /// fixtures are frame 120 of the short clip written by the Python sender both as joint stream
    /// packets and as an MVN datagram (<c>Tools/make_mvn_fixture.py</c>).
    /// </summary>
    public class MvnFrameConverterTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        /// <summary>Largest angle allowed between the BVH and MVN adapters for the same frame.</summary>
        const float CrossToleranceDegrees = 0.1f;

        byte[] _datagram;
        MvnFrame _frame;
        MvnFrameConverter _converter;

        [SetUp]
        public void SetUp()
        {
            _datagram = Load("mvn_cross_datagram.bytes");
            _frame = new MvnFrame();
            Assert.That(MvnDatagram.TryRead(_datagram, 0, _frame), Is.True);
            _converter = new MvnFrameConverter();
        }

        static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(FixtureDir, name));

        MotionFrame Convert()
        {
            var result = new MotionFrame();
            _converter.Convert(_frame, result);
            return result;
        }

        static int Segment(string name) => Array.FindIndex(MvnFrameConverter.SegmentMap, e => e.Segment == name);

        // ---- datagram ----

        [Test]
        public void FixtureHeader_IsRead()
        {
            Assert.That(_datagram.Length, Is.EqualTo(760));
            Assert.That(_frame.SampleCounter, Is.EqualTo(0x01020304u));
            Assert.That(_frame.TimeMs, Is.EqualTo(4000u));
            for (var s = 0; s < MvnDatagram.BodySegmentCount; s++) Assert.That(_frame.Present[s], Is.True, s.ToString());

            var result = Convert();
            Assert.That(result.Sequence, Is.EqualTo(0x01020304u));
            Assert.That(result.SourceTime, Is.EqualTo(4.0).Within(1e-9));
            Assert.That(result.Face.HasData, Is.False);
        }

        [Test]
        public void Datagram_WithFewerItems_MarksOnlyThoseSegmentsPresent()
        {
            var datagram = WithoutSegments(_datagram, Segment("LeftForeArm"), Segment("LeftHand"));
            var frame = new MvnFrame();
            Assert.That(MvnDatagram.TryRead(datagram, 0, frame), Is.True);
            Assert.That(frame.Present[Segment("LeftForeArm")], Is.False);
            Assert.That(frame.Present[Segment("LeftHand")], Is.False);
            Assert.That(frame.Present[Segment("LeftUpperArm")], Is.True);
        }

        static readonly object[] BadDatagrams =
        {
            new object[] { "other message type", (Func<byte[], byte[]>)(d => Patch(d, 5, (byte)'1')) },
            new object[] { "first of a split sample", (Func<byte[], byte[]>)(d => Patch(d, 10, 0x00)) },
            new object[] { "second of a split sample", (Func<byte[], byte[]>)(d => Patch(d, 10, 0x81)) },
            new object[] { "other character", (Func<byte[], byte[]>)(d => Patch(d, 16, 1)) },
            new object[] { "item count too high", (Func<byte[], byte[]>)(d => Patch(d, 11, 24)) },
            new object[] { "payload size too low", (Func<byte[], byte[]>)(d => Patch(d, 23, (byte)(d[23] - 32))) },
            new object[] { "one byte short", (Func<byte[], byte[]>)(d => d.AsSpan(0, d.Length - 1).ToArray()) },
            new object[] { "one byte extra", (Func<byte[], byte[]>)(d => Concat(d, new byte[1])) },
            new object[] { "header only, shorter", (Func<byte[], byte[]>)(d => d.AsSpan(0, 20).ToArray()) },
            new object[] { "segment ID 0", (Func<byte[], byte[]>)(d => PatchSegmentId(d, 3, 0)) },
            new object[] { "segment ID 24", (Func<byte[], byte[]>)(d => PatchSegmentId(d, 3, 24)) },
            new object[] { "negative segment ID", (Func<byte[], byte[]>)(d => PatchSegmentId(d, 3, -1)) },
        };

        [TestCaseSource(nameof(BadDatagrams))]
        public void BadDatagram_IsDropped(string label, Func<byte[], byte[]> corrupt)
        {
            Assert.That(MvnDatagram.TryRead(corrupt(_datagram), 0, new MvnFrame()), Is.False, label);
        }

        [Test]
        public void OtherCharacter_IsReadWhenConfigured()
        {
            var datagram = Patch(_datagram, 16, 3);
            Assert.That(MvnDatagram.TryRead(datagram, 0, new MvnFrame()), Is.False);
            Assert.That(MvnDatagram.TryRead(datagram, 3, new MvnFrame()), Is.True);
        }

        // ---- mapping and conversion ----

        [Test]
        public void MappingTable_FollowsSpecOrderAndBoneNamesAreUnique()
        {
            var names = new[]
            {
                "Pelvis", "L5", "L3", "T12", "T8", "Neck", "Head",
                "RightShoulder", "RightUpperArm", "RightForeArm", "RightHand",
                "LeftShoulder", "LeftUpperArm", "LeftForeArm", "LeftHand",
                "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToe",
                "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToe",
            };
            Assert.That(MvnFrameConverter.SegmentMap.Length, Is.EqualTo(MvnDatagram.BodySegmentCount));
            var seen = new bool[MotionFrame.BoneCount];
            for (var s = 0; s < names.Length; s++)
            {
                var entry = MvnFrameConverter.SegmentMap[s];
                Assert.That(entry.Segment, Is.EqualTo(names[s]));
                Assert.That(entry.Parent, Is.LessThan(s), entry.Segment);
                if (!entry.Bone.HasValue) continue;
                Assert.That(seen[(int)entry.Bone.Value], Is.False, entry.Segment);
                seen[(int)entry.Bone.Value] = true;
            }
            Assert.That(MvnFrameConverter.SegmentMap[Segment("L5")].Bone, Is.Null);
            Assert.That(MvnFrameConverter.SegmentMap[Segment("T12")].Bone, Is.Null);
            Assert.That(MvnFrameConverter.SegmentMap[Segment("L3")].Bone, Is.EqualTo(HumanBodyBones.Spine));
            Assert.That(MvnFrameConverter.SegmentMap[Segment("T8")].Bone, Is.EqualTo(HumanBodyBones.Chest));
        }

        [Test]
        public void TPose_GivesIdentityEverywhere()
        {
            SetAll(Quaternion.identity);
            var result = Convert();
            foreach (var entry in MvnFrameConverter.SegmentMap)
            {
                if (!entry.Bone.HasValue) continue;
                Assert.That(Quaternion.Angle(result.GetRotation(entry.Bone.Value), Quaternion.identity), Is.LessThan(0.001f), entry.Segment);
                Assert.That(result.GetConfidence(entry.Bone.Value), Is.EqualTo(1f), entry.Segment);
            }
            Assert.That(result.GetConfidence(HumanBodyBones.UpperChest), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftIndexProximal), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.UpperChest), Is.EqualTo(Quaternion.identity));
        }

        [Test]
        public void OneSegmentTurned_TurnsOnlyThatBoneInUnityAxes()
        {
            // In MVN axes a turn of 90° about +Z (up) takes the facing direction +X to the left (+Y).
            SetAll(Quaternion.identity);
            var turn = MvnAxisAngle(90f, 0f, 0f, 1f);
            _frame.Orientations[Segment("LeftForeArm")] = turn;
            _frame.Orientations[Segment("LeftHand")] = turn;
            var result = Convert();

            // In Unity the facing direction is +Z and the left is -X.
            var elbow = result.GetRotation(HumanBodyBones.LeftLowerArm);
            AssertDirection(elbow * Vector3.forward, Vector3.left, "forearm");
            AssertDirection(elbow * Vector3.up, Vector3.up, "forearm up");
            // The hand turned with the forearm, so its local rotation stays identity.
            Assert.That(Quaternion.Angle(result.GetRotation(HumanBodyBones.LeftHand), Quaternion.identity), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(result.GetRotation(HumanBodyBones.LeftUpperArm), Quaternion.identity), Is.LessThan(0.001f));
        }

        [Test]
        public void UnmappedSegment_IsAbsorbedIntoNextMappedBone()
        {
            // L5 and T12 are not mapped: Spine (L3) is relative to Pelvis, Chest (T8) to L3.
            SetAll(Quaternion.identity);
            var bend = MvnAxisAngle(20f, 0f, 1f, 0f);
            _frame.Orientations[Segment("L5")] = MvnAxisAngle(45f, 1f, 0f, 0f); // ignored
            _frame.Orientations[Segment("L3")] = bend;
            _frame.Orientations[Segment("T12")] = MvnAxisAngle(45f, 0f, 0f, 1f); // ignored
            _frame.Orientations[Segment("T8")] = bend;
            var result = Convert();

            Assert.That(Quaternion.Angle(result.GetRotation(HumanBodyBones.Spine), MvnFrameConverter.ToUnity(bend)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(result.GetRotation(HumanBodyBones.Chest), Quaternion.identity), Is.LessThan(0.001f));
        }

        [Test]
        public void CoordinateConversion_ZUpRightHandedCmToYUpLeftHandedMeters()
        {
            // MVN: forward +X, left +Y, up +Z. Unity: forward +Z, left -X, up +Y.
            AssertPosition(MvnFrameConverter.ToUnityMeters(new Vector3(100f, 0f, 0f)), new Vector3(0f, 0f, 1f));
            AssertPosition(MvnFrameConverter.ToUnityMeters(new Vector3(0f, 100f, 0f)), new Vector3(-1f, 0f, 0f));
            AssertPosition(MvnFrameConverter.ToUnityMeters(new Vector3(0f, 0f, 100f)), new Vector3(0f, 1f, 0f));
        }

        [Test]
        public void HipsPosition_IsPelvisPosition()
        {
            var result = Convert();
            var pelvis = _frame.Positions[MvnFrameConverter.PelvisSegment];
            AssertPosition(result.HipsPosition, new Vector3(-pelvis.y, pelvis.z, pelvis.x) * 0.01f);
            Assert.That(result.HipsPosition.y, Is.EqualTo(0.927f).Within(0.001f));
        }

        // ---- bad values ----

        [Test]
        public void MissingSegment_KeepsLastRotationWithZeroConfidence_ChildKeepsData()
        {
            var first = Convert();
            var datagram = WithoutSegments(_datagram, Segment("LeftForeArm"));
            Assert.That(MvnDatagram.TryRead(datagram, 0, _frame), Is.True);
            var second = Convert();

            Assert.That(second.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftLowerArm),
                first.GetRotation(HumanBodyBones.LeftLowerArm)), Is.LessThan(0.001f));
            // The hand is relative to the kept forearm, which did not move, so it is unchanged.
            Assert.That(second.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftHand),
                first.GetRotation(HumanBodyBones.LeftHand)), Is.LessThan(0.001f));
            Assert.That(second.GetConfidence(HumanBodyBones.RightLowerArm), Is.EqualTo(1f));

            Assert.That(MvnDatagram.TryRead(_datagram, 0, _frame), Is.True);
            Assert.That(Convert().GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(1f), "comes back");
        }

        [Test]
        public void MissingSegment_BeforeAnyGoodValue_IsIdentityWithZeroConfidence()
        {
            Assert.That(MvnDatagram.TryRead(WithoutSegments(_datagram, Segment("Head")), 0, _frame), Is.True);
            var result = Convert();
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.Head), Is.EqualTo(Quaternion.identity));
        }

        [TestCase(float.NaN, 0f, 0f, 1f)]
        [TestCase(0f, 0f, 0f, 0f)]
        [TestCase(1e-6f, 0f, 0f, 0f)]
        [TestCase(float.PositiveInfinity, 0f, 0f, 1f)]
        public void BadQuaternion_ZeroConfidenceAndLastValue(float x, float y, float z, float w)
        {
            var first = Convert();
            var elbow = Segment("LeftForeArm");
            var good = _frame.Orientations[elbow];

            _frame.Orientations[elbow] = new Quaternion(x, y, z, w);
            var second = Convert();

            Assert.That(second.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftLowerArm),
                first.GetRotation(HumanBodyBones.LeftLowerArm)), Is.LessThan(0.001f));
            Assert.That(second.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftHand),
                first.GetRotation(HumanBodyBones.LeftHand)), Is.LessThan(0.001f));

            _frame.Orientations[elbow] = good;
            Assert.That(Convert().GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(1f));
        }

        [Test]
        public void MissingPelvis_KeepsLastHipsPositionAndRotation()
        {
            // An occluded Hips drops Pelvis (and L5) from the datagram (issue #153 comment).
            var first = Convert();
            var datagram = WithoutSegments(_datagram, Segment("Pelvis"), Segment("L5"));
            Assert.That(MvnDatagram.TryRead(datagram, 0, _frame), Is.True);
            var second = Convert();

            Assert.That(second.HipsPosition, Is.EqualTo(first.HipsPosition));
            Assert.That(second.GetConfidence(HumanBodyBones.Hips), Is.EqualTo(0f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.Hips), first.GetRotation(HumanBodyBones.Hips)), Is.LessThan(0.001f));
            Assert.That(second.GetConfidence(HumanBodyBones.Spine), Is.EqualTo(1f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.Spine), first.GetRotation(HumanBodyBones.Spine)), Is.LessThan(0.001f));
        }

        [Test]
        public void NonFinitePelvisPosition_KeepsLastHipsPosition()
        {
            var first = Convert();
            _frame.Positions[MvnFrameConverter.PelvisSegment] = new Vector3(float.NaN, 0f, 0f);
            Assert.That(Convert().HipsPosition, Is.EqualTo(first.HipsPosition));
            _frame.Positions[MvnFrameConverter.PelvisSegment] = new Vector3(0f, float.PositiveInfinity, 0f);
            Assert.That(Convert().HipsPosition, Is.EqualTo(first.HipsPosition));
        }

        // ---- cross check with the BVH adapter ----

        [Test]
        public void CrossFixture_SameFrameAsBvhAdapter()
        {
            Assert.That(JointStreamCodec.TryReadSkeleton(Load("mvn_cross_skeleton.bytes"), out var skeleton), Is.True);
            var raw = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(Load("mvn_cross_frame.bytes"), raw), Is.True);
            var bvh = new BvhJointStreamConverter();
            Assert.That(bvh.SetSkeleton(skeleton), Is.True);
            var expected = new MotionFrame();
            bvh.Convert(raw, expected);

            var actual = Convert();

            Assert.That(actual.Sequence, Is.EqualTo(expected.Sequence));
            Assert.That(Vector3.Distance(actual.HipsPosition, expected.HipsPosition), Is.LessThan(1e-4f),
                $"hips {expected.HipsPosition:F4} vs {actual.HipsPosition:F4}");

            var compared = 0;
            var worst = 0f;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                if (expected.GetConfidence(bone) <= 0f || actual.GetConfidence(bone) <= 0f) continue;
                var angle = Quaternion.Angle(actual.GetRotation(bone), expected.GetRotation(bone));
                worst = Mathf.Max(worst, angle);
                Assert.That(angle, Is.LessThan(CrossToleranceDegrees), bone.ToString());
                compared++;
            }
            Assert.That(compared, Is.EqualTo(21), "every bone of the clip");
            TestContext.Out.WriteLine($"cross fixture: {compared} bones, worst {worst:F4}°");
        }

        // ---- allocation ----

        [Test]
        public void ReadAndConvert_DoNotAllocate()
        {
            var destination = new MotionFrame();
            var frame = new MvnFrame();
            var occluded = WithoutSegments(_datagram, Segment("Pelvis"), Segment("LeftForeArm"));
            byte[] probe = null;
            Assert.That(() => { probe = new byte[1024]; }, AllocIs.AllocatingGCMemory(), "GC.Alloc recorder works");
            Assert.That(probe, Is.Not.Null);

            // Warm up once (static tables), then measure.
            MvnDatagram.TryRead(_datagram, 0, frame);
            _converter.Convert(frame, destination);
            Assert.That(() => { MvnDatagram.TryRead(_datagram, 0, frame); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => _converter.Convert(frame, destination), AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => { MvnDatagram.TryRead(occluded, 0, frame); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => _converter.Convert(frame, destination), AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => MvnDatagram.TryRead(Patch(_datagram, 10, 0), 0, frame), Is.False);
        }

        // ---- helpers ----

        void SetAll(Quaternion orientation)
        {
            for (var s = 0; s < MvnDatagram.BodySegmentCount; s++)
            {
                _frame.Present[s] = true;
                _frame.Orientations[s] = orientation;
            }
        }

        /// <summary>An MVN orientation as the adapter reads it (x, y, z = i, j, k; w = re) about an MVN axis.</summary>
        static Quaternion MvnAxisAngle(float degrees, float x, float y, float z)
        {
            var half = degrees * Mathf.Deg2Rad * 0.5f;
            var s = Mathf.Sin(half);
            return new Quaternion(x * s, y * s, z * s, Mathf.Cos(half));
        }

        static byte[] Patch(byte[] source, int offset, byte value)
        {
            var copy = (byte[])source.Clone();
            copy[offset] = value;
            return copy;
        }

        static byte[] PatchSegmentId(byte[] source, int item, int id)
        {
            var copy = (byte[])source.Clone();
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(MvnDatagram.HeaderSize + item * MvnDatagram.SegmentSize, 4), id);
            return copy;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            a.CopyTo(result, 0);
            b.CopyTo(result, a.Length);
            return result;
        }

        /// <summary>The datagram with the given segments' items left out, as the sender does for occlusion.</summary>
        static byte[] WithoutSegments(byte[] source, params int[] segments)
        {
            var items = source[11];
            var result = new byte[source.Length - segments.Length * MvnDatagram.SegmentSize];
            source.AsSpan(0, MvnDatagram.HeaderSize).CopyTo(result);
            var kept = 0;
            for (var k = 0; k < items; k++)
            {
                var item = source.AsSpan(MvnDatagram.HeaderSize + k * MvnDatagram.SegmentSize, MvnDatagram.SegmentSize);
                var segment = BinaryPrimitives.ReadInt32BigEndian(item) - 1;
                if (Array.IndexOf(segments, segment) >= 0) continue;
                item.CopyTo(result.AsSpan(MvnDatagram.HeaderSize + kept * MvnDatagram.SegmentSize));
                kept++;
            }
            result[11] = (byte)kept;
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(22, 2), (ushort)(kept * MvnDatagram.SegmentSize));
            return result;
        }

        static void AssertDirection(Vector3 actual, Vector3 expected, string label)
        {
            Assert.That(Vector3.Distance(actual.normalized, expected.normalized), Is.LessThan(1e-4f),
                $"{label}: expected {expected:F4}, got {actual:F4}");
        }

        static void AssertPosition(Vector3 actual, Vector3 expected)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(1e-5f), $"expected {expected:F4}, got {actual:F4}");
        }
    }
}
