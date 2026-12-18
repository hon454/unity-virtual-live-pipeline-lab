using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// Webcam stream packet reading, the point → bone table, mirror, confidence, face slots and bad
    /// values (#168). The fixtures are the synthetic packets of <c>make_webcam_fixture.py</c> (#166):
    /// T-pose, left arm up, no face, no person. Visibility 0.875 and presence 0.9375 on every point.
    /// </summary>
    public class WebcamFrameConverterTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");
        static readonly byte[] SourceId = Encoding.UTF8.GetBytes("webcam");

        /// <summary>Largest angle from identity allowed for "the bone did not turn".</summary>
        const float IdentityToleranceDegrees = 0.5f;

        const float FixtureConfidence = 0.875f;

        // Offsets in a packet with source ID "webcam".
        const int LandmarkOffset = 6 + 1 + 6 + 12 + 1;
        const int BlendShapeOffset = LandmarkOffset + 33 * 20 + 1;
        const int MatrixOffset = BlendShapeOffset + 52 * 4;

        static readonly HumanBodyBones[] UpperBody =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        };

        byte[] _tpose, _leftArmUp, _noFace, _noPerson;
        WebcamFrameConverter _converter;

        [SetUp]
        public void SetUp()
        {
            _tpose = Load("webcam_tpose.bytes");
            _leftArmUp = Load("webcam_left_arm_up.bytes");
            _noFace = Load("webcam_no_face.bytes");
            _noPerson = Load("webcam_no_person.bytes");
            _converter = new WebcamFrameConverter();
        }

        static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(FixtureDir, name));

        static WebcamFrame Read(byte[] packet)
        {
            var frame = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(packet, SourceId, frame), Is.True);
            return frame;
        }

        MotionFrame Convert(byte[] packet, MotionFrame into = null)
        {
            var result = into ?? new MotionFrame();
            _converter.Convert(Read(packet), result);
            return result;
        }

        static float AngleFromIdentity(MotionFrame frame, HumanBodyBones bone) =>
            Quaternion.Angle(frame.GetRotation(bone), Quaternion.identity);

        static float Blend(MotionFrame frame, string name) => frame.Face.BlendShapes[FaceFrame.Slot(name)];

        // ---- packet ----

        [Test]
        public void FixtureHeaders_AreRead()
        {
            Assert.That(_tpose.Length, Is.EqualTo(959));
            Assert.That(_noFace.Length, Is.EqualTo(687));
            Assert.That(_noPerson.Length, Is.EqualTo(27));

            var tpose = Read(_tpose);
            Assert.That(tpose.Sequence, Is.EqualTo(1u));
            Assert.That(tpose.T0Micros, Is.EqualTo(1_765_000_000_123_456UL + 33_333UL));
            Assert.That(tpose.HasBody, Is.True);
            Assert.That(tpose.HasFace, Is.True);
            Assert.That(tpose.Landmarks[WebcamFrameConverter.LeftShoulder], Is.EqualTo(new Vector3(0.1875f, -0.5f, 0f)));
            Assert.That(tpose.Visibility[0], Is.EqualTo(0.875f));
            Assert.That(tpose.Presence[32], Is.EqualTo(0.9375f));
            Assert.That(tpose.FaceMatrix[0], Is.EqualTo(1f));
            Assert.That(tpose.FaceMatrix[15], Is.EqualTo(1f));

            var noFace = Read(_noFace);
            Assert.That(noFace.HasBody, Is.True);
            Assert.That(noFace.HasFace, Is.False);
            var noPerson = Read(_noPerson);
            Assert.That(noPerson.HasBody, Is.False);
            Assert.That(noPerson.HasFace, Is.False);
            Assert.That(noPerson.Sequence, Is.EqualTo(4u));

            var result = Convert(_tpose);
            Assert.That(result.Sequence, Is.EqualTo(1u));
            Assert.That(result.SourceTime, Is.EqualTo(1_765_000_000.156789).Within(1e-6));
        }

        [Test]
        public void MaxPacketSize_MatchesThePythonCodec()
        {
            // webcam_stream.max_packet_size() with a 64-byte source ID.
            Assert.That(WebcamPacket.MaxPacketSize, Is.EqualTo(1285));
            Assert.That(WebcamPacket.ReceiveBufferSize, Is.GreaterThan(WebcamPacket.MaxPacketSize));
        }

        static readonly object[] BadPackets =
        {
            new object[] { "empty", (Func<byte[], byte[]>)(p => new byte[0]) },
            new object[] { "head only", (Func<byte[], byte[]>)(p => p.AsSpan(0, 6).ToArray()) },
            new object[] { "bad magic", (Func<byte[], byte[]>)(p => Patch(p, 0, (byte)'X')) },
            new object[] { "version 1", (Func<byte[], byte[]>)(p => Patch(p, 4, 1)) },
            new object[] { "version 3", (Func<byte[], byte[]>)(p => Patch(p, 4, 3)) },
            new object[] { "version 0", (Func<byte[], byte[]>)(p => Patch(p, 4, 0)) },
            new object[] { "unknown flag", (Func<byte[], byte[]>)(p => Patch(p, 5, 0x0b)) },
            new object[] { "image flag on, no image block", (Func<byte[], byte[]>)(p => Patch(p, 5, 0x07)) },
            new object[] { "image block, image flag off", (Func<byte[], byte[]>)(p => Patch(WebcamArmPoses.WithImage(p, 1f), 5, 0x03)) },
            new object[] { "image block without body", (Func<byte[], byte[]>)(p => Patch(WebcamArmPoses.WithImage(p, 1f), 5, 0x06)) },
            new object[] { "cut inside the image block", (Func<byte[], byte[]>)(p => WebcamArmPoses.WithImage(p, 1f).AsSpan(0, BlendShapeOffset + 100).ToArray()) },
            new object[] { "face flag off, face present", (Func<byte[], byte[]>)(p => Patch(p, 5, 0x01)) },
            new object[] { "body flag off, body present", (Func<byte[], byte[]>)(p => Patch(p, 5, 0x02)) },
            new object[] { "source ID length 0", (Func<byte[], byte[]>)(p => Patch(p, 6, 0)) },
            new object[] { "source ID past the end", (Func<byte[], byte[]>)(p => Patch(p, 6, 255)) },
            new object[] { "other source ID", (Func<byte[], byte[]>)(p => Patch(p, 7, (byte)'W')) },
            new object[] { "landmark count 32", (Func<byte[], byte[]>)(p => Patch(p, LandmarkOffset - 1, 32)) },
            new object[] { "blend shape count 51", (Func<byte[], byte[]>)(p => Patch(p, BlendShapeOffset - 1, 51)) },
            new object[] { "one byte short", (Func<byte[], byte[]>)(p => p.AsSpan(0, p.Length - 1).ToArray()) },
            new object[] { "one byte extra", (Func<byte[], byte[]>)(p => Concat(p, new byte[1])) },
            new object[] { "two packets back to back", (Func<byte[], byte[]>)(p => Concat(p, p)) },
        };

        [TestCaseSource(nameof(BadPackets))]
        public void BadPacket_IsDroppedWithoutThrowing(string label, Func<byte[], byte[]> corrupt)
        {
            var packet = corrupt(_tpose);
            bool read = true;
            Assert.DoesNotThrow(() => read = WebcamPacket.TryRead(packet, SourceId, new WebcamFrame()), label);
            Assert.That(read, Is.False, label);
        }

        [Test]
        public void BadNoPersonPacket_IsDropped()
        {
            Assert.That(WebcamPacket.TryRead(Patch(_noPerson, 5, 0x01), SourceId, new WebcamFrame()), Is.False);
            Assert.That(WebcamPacket.TryRead(Patch(_noPerson, _noPerson.Length - 2, 33), SourceId, new WebcamFrame()), Is.False);
        }

        [Test]
        public void OtherSourceId_IsReadWhenConfigured()
        {
            var other = Patch(_tpose, 7, (byte)'W'); // "Webcam"
            Assert.That(WebcamPacket.TryRead(other, SourceId, new WebcamFrame()), Is.False);
            Assert.That(WebcamPacket.TryRead(other, Encoding.UTF8.GetBytes("Webcam"), new WebcamFrame()), Is.True);
        }

        // ---- point → bone table ----

        [Test]
        public void BoneMap_ListsParentsFirstAndEachBoneOnce()
        {
            var seen = new bool[MotionFrame.BoneCount];
            seen[(int)HumanBodyBones.Hips] = true;
            foreach (var entry in WebcamFrameConverter.BoneMap)
            {
                Assert.That(seen[(int)entry.Bone], Is.False, entry.Bone.ToString());
                Assert.That(seen[(int)entry.Parent], Is.True, $"{entry.Bone} after its parent {entry.Parent}");
                seen[(int)entry.Bone] = true;
            }
            CollectionAssert.AreEquivalent(UpperBody, Array.ConvertAll(WebcamFrameConverter.BoneMap, e => e.Bone));
        }

        [Test]
        public void TPose_GivesIdentityForTheWholeUpperBody()
        {
            var result = Convert(_tpose);
            foreach (var bone in UpperBody)
                Assert.That(AngleFromIdentity(result, bone), Is.LessThan(IdentityToleranceDegrees), bone.ToString());

            foreach (var bone in UpperBody)
            {
                var expected = bone == HumanBodyBones.Neck || bone == HumanBodyBones.Head ? 1f : FixtureConfidence;
                Assert.That(result.GetConfidence(bone), Is.EqualTo(expected), bone.ToString());
            }
        }

        [Test]
        public void UnmappedBones_AreIdentityWithoutConfidence_RestAndLegsAreMarkedUntracked()
        {
            var result = Convert(_leftArmUp);
            Assert.That(result.HipsPositionUntracked, Is.True, "the cleanup stands the hips (ADR-0005)");
            Assert.That(float.IsNaN(result.HipsPosition.x), Is.True);
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                if (Array.IndexOf(UpperBody, bone) >= 0) continue;
                Assert.That(result.GetRotation(bone), Is.EqualTo(Quaternion.identity), bone.ToString());
                var atRest = bone == HumanBodyBones.Hips || bone == HumanBodyBones.UpperChest ||
                             bone == HumanBodyBones.LeftShoulder || bone == HumanBodyBones.RightShoulder ||
                             Array.IndexOf(Legs, bone) >= 0;
                Assert.That(result.GetConfidence(bone), Is.EqualTo(0f), bone.ToString());
                Assert.That(result.IsTracked(bone), Is.EqualTo(!atRest), bone.ToString());
            }
            Assert.That(result.IsTracked(HumanBodyBones.LeftUpperLeg), Is.False, "legs: the cleanup stands them (#224, ADR-0005)");
            Assert.That(result.GetConfidence(HumanBodyBones.LeftIndexProximal), Is.EqualTo(0f));
        }

        static readonly HumanBodyBones[] Legs =
        {
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg,
            HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        };

        [Test]
        public void LeftArmUp_TurnsOnlyTheLeftUpperArm()
        {
            var result = Convert(_leftArmUp);
            var upperArm = result.GetRotation(HumanBodyBones.LeftUpperArm);
            Assert.That(Quaternion.Angle(upperArm, Quaternion.identity), Is.EqualTo(90f).Within(IdentityToleranceDegrees));
            // The rest direction (left, -X) now points up.
            Assert.That(Vector3.Angle(upperArm * Vector3.left, Vector3.up), Is.LessThan(IdentityToleranceDegrees));

            foreach (var bone in UpperBody)
            {
                if (bone == HumanBodyBones.LeftUpperArm) continue;
                Assert.That(AngleFromIdentity(result, bone), Is.LessThan(IdentityToleranceDegrees), bone.ToString());
            }
        }

        [Test]
        public void MirrorOff_MovesTheOtherArm()
        {
            _converter.Mirror = false;
            var result = Convert(_leftArmUp);
            var upperArm = result.GetRotation(HumanBodyBones.RightUpperArm);
            Assert.That(Vector3.Angle(upperArm * Vector3.right, Vector3.up), Is.LessThan(IdentityToleranceDegrees));
            foreach (var bone in UpperBody)
            {
                if (bone == HumanBodyBones.RightUpperArm) continue;
                Assert.That(AngleFromIdentity(result, bone), Is.LessThan(IdentityToleranceDegrees), bone.ToString());
            }

            // The T-pose stays identity either way.
            result = Convert(_tpose);
            foreach (var bone in UpperBody)
                Assert.That(AngleFromIdentity(result, bone), Is.LessThan(IdentityToleranceDegrees), bone.ToString());
        }

        [Test]
        public void ArmForward_PointsTheUpperArmForward()
        {
            // Left elbow, wrist and hand in front of the shoulder (toward the camera, z < 0).
            var packet = (byte[])_tpose.Clone();
            WritePoint(packet, WebcamFrameConverter.LeftElbow, 0.1875f, -0.5f, -0.28125f);
            WritePoint(packet, WebcamFrameConverter.LeftWrist, 0.1875f, -0.5f, -0.53125f);
            WritePoint(packet, WebcamFrameConverter.LeftIndex, 0.15625f, -0.5f, -0.625f);
            WritePoint(packet, WebcamFrameConverter.LeftPinky, 0.21875f, -0.5f, -0.625f);
            var result = Convert(packet);
            var upperArm = result.GetRotation(HumanBodyBones.LeftUpperArm);
            Assert.That(Vector3.Angle(upperArm * Vector3.left, Vector3.forward), Is.LessThan(IdentityToleranceDegrees),
                "the performer's front is the avatar's +Z");
            Assert.That(AngleFromIdentity(result, HumanBodyBones.LeftLowerArm), Is.LessThan(IdentityToleranceDegrees));
        }

        [Test]
        public void LeaningShoulders_TurnSpineAndChestHalfEach()
        {
            // Raise the left shoulder: the shoulder line tilts; hips stay level.
            var packet = (byte[])_tpose.Clone();
            WritePoint(packet, WebcamFrameConverter.LeftShoulder, 0.1875f, -0.6f, 0f);
            WritePoint(packet, WebcamFrameConverter.RightShoulder, -0.1875f, -0.4f, 0f);
            var result = Convert(packet);
            var spine = result.GetRotation(HumanBodyBones.Spine);
            var chest = result.GetRotation(HumanBodyBones.Chest);
            Assert.That(Quaternion.Angle(spine, Quaternion.identity), Is.GreaterThan(5f));
            Assert.That(Quaternion.Angle(spine, chest), Is.LessThan(0.01f), "half each");
            var torso = spine * chest;
            var across = torso * Vector3.right;
            var expected = new Vector3(0.375f, -0.2f, 0f); // right shoulder minus left, in avatar axes
            Assert.That(Vector3.Angle(across, expected), Is.LessThan(IdentityToleranceDegrees));
        }

        [Test]
        public void HiddenHips_AreLeftOutOfTorsoAndConfidence()
        {
            var packet = (byte[])_tpose.Clone();
            WriteVisibility(packet, WebcamFrameConverter.LeftHip, 0.25f);
            var result = Convert(packet);
            Assert.That(AngleFromIdentity(result, HumanBodyBones.Spine), Is.LessThan(IdentityToleranceDegrees));
            Assert.That(result.GetConfidence(HumanBodyBones.Spine), Is.EqualTo(FixtureConfidence));
        }

        // ---- confidence ----

        [Test]
        public void LowVisibility_GivesLowConfidenceToTheBonesBuiltFromThatPoint()
        {
            var packet = (byte[])_tpose.Clone();
            WriteVisibility(packet, WebcamFrameConverter.LeftElbow, 0.125f);
            WritePresence(packet, WebcamFrameConverter.RightIndex, 0.0625f);
            var result = Convert(packet);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(0.125f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0.125f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(FixtureConfidence));
            Assert.That(result.GetConfidence(HumanBodyBones.RightHand), Is.EqualTo(0.0625f));
            Assert.That(result.GetConfidence(HumanBodyBones.RightLowerArm), Is.EqualTo(FixtureConfidence));
            Assert.That(result.GetConfidence(HumanBodyBones.Chest), Is.EqualTo(FixtureConfidence));
            // Low confidence still carries the rotation (cleanup decides what to trust).
            Assert.That(AngleFromIdentity(result, HumanBodyBones.LeftUpperArm), Is.LessThan(IdentityToleranceDegrees));
        }

        [Test]
        public void NoPerson_KeepsLastBodyRotationsWithNoConfidence()
        {
            var result = Convert(_leftArmUp);
            var raised = result.GetRotation(HumanBodyBones.LeftUpperArm);
            Convert(_noPerson, result);
            foreach (var bone in UpperBody) Assert.That(result.GetConfidence(bone), Is.EqualTo(0f), bone.ToString());
            Assert.That(result.GetRotation(HumanBodyBones.LeftUpperArm), Is.EqualTo(raised));
            Assert.That(result.Face.HasData, Is.False);
            Assert.That(result.Sequence, Is.EqualTo(4u));
        }

        // ---- face ----

        [Test]
        public void ArkitOrder_IsOrdinalAndCoversThePacketNames()
        {
            var names = FaceFrame.BlendShapeNames;
            Assert.That(names.Length, Is.EqualTo(FaceFrame.BlendShapeCount));
            for (var i = 1; i < names.Length; i++)
                Assert.That(string.CompareOrdinal(names[i - 1], names[i]), Is.LessThan(0), names[i]);
            Assert.That(FaceFrame.Slot("browDownLeft"), Is.EqualTo(0));
            Assert.That(FaceFrame.Slot("tongueOut"), Is.EqualTo(51));
            Assert.That(FaceFrame.Slot("_neutral"), Is.EqualTo(-1));
            foreach (var name in WebcamPacket.BlendShapeNames)
            {
                if (name == "_neutral") continue;
                Assert.That(FaceFrame.Slot(name), Is.GreaterThanOrEqualTo(0), name);
            }
        }

        [Test]
        public void FixtureFace_FillsSlotsByName()
        {
            var result = Convert(_tpose);
            Assert.That(result.Face.HasData, Is.True);
            Assert.That(Blend(result, "eyeBlinkLeft"), Is.EqualTo(0.25f));
            Assert.That(Blend(result, "eyeLookOutRight"), Is.EqualTo(0.375f));
            Assert.That(Blend(result, "jawOpen"), Is.EqualTo(0.5f));
            Assert.That(Blend(result, "mouthSmileLeft"), Is.EqualTo(0.75f));
            Assert.That(Blend(result, "mouthSmileRight"), Is.EqualTo(0.625f));
            Assert.That(Blend(result, "tongueOut"), Is.EqualTo(0f));
            var sum = 0f;
            foreach (var v in result.Face.BlendShapes) sum += v;
            Assert.That(sum, Is.EqualTo(0.25f + 0.375f + 0.5f + 0.75f + 0.625f), "_neutral (0.125) is dropped");
            Assert.That(Quaternion.Angle(result.Face.HeadRotation, Quaternion.identity), Is.LessThan(0.01f));
        }

        [Test]
        public void MirrorOff_SwapsLeftAndRightBlendShapes()
        {
            _converter.Mirror = false;
            var result = Convert(_tpose);
            Assert.That(Blend(result, "eyeBlinkRight"), Is.EqualTo(0.25f));
            Assert.That(Blend(result, "eyeBlinkLeft"), Is.EqualTo(0f));
            Assert.That(Blend(result, "mouthSmileRight"), Is.EqualTo(0.75f));
            Assert.That(Blend(result, "jawOpen"), Is.EqualTo(0.5f));
        }

        [Test]
        public void Gaze_FollowsTheEyeLookBlendShapes()
        {
            // eyeLookOutRight 0.375: the right eye looks to the performer's right (avatar's right, +X).
            var result = Convert(_tpose);
            var yaw = 0.5f * 0.375f * WebcamFrameConverter.GazeYawRangeDegrees * Mathf.Deg2Rad;
            var expected = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
            Assert.That(Vector3.Distance(result.Face.Gaze, expected), Is.LessThan(1e-5f));
            Assert.That(result.Face.Gaze.magnitude, Is.EqualTo(1f).Within(1e-5f));

            var looking = new float[FaceFrame.BlendShapeCount];
            looking[FaceFrame.Slot("eyeLookUpLeft")] = 1f;
            looking[FaceFrame.Slot("eyeLookUpRight")] = 1f;
            var up = WebcamFrameConverter.GazeFrom(looking);
            Assert.That(Vector3.Angle(up, Vector3.forward), Is.EqualTo(WebcamFrameConverter.GazePitchRangeDegrees).Within(0.01f));
            Assert.That(up.y, Is.GreaterThan(0f));
        }

        [Test]
        public void HeadTurn_SplitsBetweenNeckAndHead()
        {
            // The performer turns 30° to their own left: the face's +Z moves toward camera +X.
            var packet = (byte[])_tpose.Clone();
            var s = Mathf.Sin(30f * Mathf.Deg2Rad);
            var c = Mathf.Cos(30f * Mathf.Deg2Rad);
            WriteMatrix(packet, c, 0f, s, 0.01f, 0f, 1f, 0f, 0.02f, -s, 0f, c, -0.5f, 0f, 0f, 0f, 1f);
            var result = Convert(packet);

            var head = result.Face.HeadRotation;
            Assert.That(Vector3.Angle(head * Vector3.forward, new Vector3(-s, 0f, c)), Is.LessThan(0.01f),
                "the avatar turns to its own left (-X)");
            Assert.That(AngleFromIdentity(result, HumanBodyBones.Neck), Is.EqualTo(15f).Within(0.01f));
            Assert.That(AngleFromIdentity(result, HumanBodyBones.Head), Is.EqualTo(15f).Within(0.01f));
            var world = result.GetRotation(HumanBodyBones.Spine) * result.GetRotation(HumanBodyBones.Chest)
                * result.GetRotation(HumanBodyBones.Neck) * result.GetRotation(HumanBodyBones.Head);
            Assert.That(Quaternion.Angle(world, head), Is.LessThan(0.01f));

            _converter.Mirror = false;
            result = Convert(packet);
            Assert.That(Vector3.Angle(result.Face.HeadRotation * Vector3.forward, new Vector3(s, 0f, c)), Is.LessThan(0.01f));
        }

        [Test]
        public void NoFace_ClearsFaceAndKeepsHeadWithNoConfidence()
        {
            var packet = (byte[])_tpose.Clone();
            var s = Mathf.Sin(20f * Mathf.Deg2Rad);
            var c = Mathf.Cos(20f * Mathf.Deg2Rad);
            WriteMatrix(packet, c, 0f, s, 0f, 0f, 1f, 0f, 0f, -s, 0f, c, 0f, 0f, 0f, 0f, 1f);
            var result = Convert(packet);
            var head = result.GetRotation(HumanBodyBones.Head);

            Convert(_noFace, result);
            Assert.That(result.Face.HasData, Is.False);
            Assert.That(result.Face.BlendShapes, Is.All.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.Neck), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.Head), Is.EqualTo(head));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(FixtureConfidence), "the body is still there");
        }

        // ---- bad values ----

        [Test]
        public void NonFinitePoint_KeepsLastRotationWithNoConfidence()
        {
            var result = Convert(_leftArmUp);
            var raised = result.GetRotation(HumanBodyBones.LeftUpperArm);

            var packet = (byte[])_tpose.Clone();
            WritePoint(packet, WebcamFrameConverter.LeftElbow, float.NaN, -0.5f, 0f);
            Assert.DoesNotThrow(() => Convert(packet, result));
            Assert.That(result.GetRotation(HumanBodyBones.LeftUpperArm), Is.EqualTo(raised));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            // The hand is built against the kept forearm and keeps its data.
            Assert.That(result.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(FixtureConfidence));
            Assert.That(result.GetConfidence(HumanBodyBones.RightUpperArm), Is.EqualTo(FixtureConfidence));
            for (var b = 0; b < MotionFrame.BoneCount; b++) Assert.That(IsFinite(result.BoneRotations[b]), Is.True);

            // A good value brings it back.
            Convert(_tpose, result);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftUpperArm), Is.EqualTo(FixtureConfidence));
            Assert.That(AngleFromIdentity(result, HumanBodyBones.LeftUpperArm), Is.LessThan(IdentityToleranceDegrees));
        }

        [Test]
        public void ZeroLengthSegment_KeepsLastRotationWithNoConfidence()
        {
            var packet = (byte[])_tpose.Clone();
            WritePoint(packet, WebcamFrameConverter.RightElbow, -0.1875f, -0.5f, 0f); // on the shoulder
            var result = Convert(packet);
            Assert.That(result.GetConfidence(HumanBodyBones.RightUpperArm), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.RightUpperArm), Is.EqualTo(Quaternion.identity), "no good value yet");
        }

        [Test]
        public void InfiniteVisibilityAndShoulders_KeepLastTorso()
        {
            var packet = (byte[])_tpose.Clone();
            WriteVisibility(packet, WebcamFrameConverter.LeftWrist, float.PositiveInfinity);
            WritePoint(packet, WebcamFrameConverter.RightShoulder, 0.1875f, -0.5f, 0f); // same as the left one
            var result = Convert(packet);
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.Spine), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.Chest), Is.EqualTo(0f));
            for (var b = 0; b < MotionFrame.BoneCount; b++) Assert.That(IsFinite(result.BoneRotations[b]), Is.True);
        }

        [Test]
        public void BadFaceMatrixAndBlendShapes_KeepLastValues()
        {
            var result = Convert(_tpose);
            var packet = (byte[])_tpose.Clone();
            WriteMatrix(packet, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f);
            WriteFloat(packet, BlendShapeOffset + 4 * Array.IndexOf(WebcamPacket.BlendShapeNames, "jawOpen"), float.NaN);
            WriteFloat(packet, BlendShapeOffset + 4 * Array.IndexOf(WebcamPacket.BlendShapeNames, "cheekPuff"), 3f);
            Assert.DoesNotThrow(() => Convert(packet, result));
            Assert.That(result.Face.HasData, Is.True);
            Assert.That(Blend(result, "jawOpen"), Is.EqualTo(0.5f), "last good value");
            Assert.That(Blend(result, "cheekPuff"), Is.EqualTo(1f), "clamped to 1");
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.Neck), Is.EqualTo(0f));
            Assert.That(IsFinite(result.Face.HeadRotation), Is.True);

            WriteMatrix(packet, float.NaN, 0f, 0f, 0f, 0f, float.NaN, 0f, 0f, 0f, 0f, float.PositiveInfinity, 0f, 0f, 0f, 0f, 1f);
            Assert.DoesNotThrow(() => Convert(packet, result));
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.EqualTo(0f));
        }

        // ---- allocation ----

        [Test]
        public void ReadingAndConverting_DoNotAllocate()
        {
            var frame = new WebcamFrame();
            var destination = new MotionFrame();
            var bad = (byte[])_tpose.Clone();
            WritePoint(bad, WebcamFrameConverter.LeftElbow, float.NaN, 0f, 0f);
            WriteMatrix(bad, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f);
            byte[] probe = null;
            Assert.That(() => { probe = new byte[1024]; }, AllocIs.AllocatingGCMemory(), "GC.Alloc recorder works");
            Assert.That(probe, Is.Not.Null);

            // Warm up once (static tables), then measure.
            WebcamPacket.TryRead(_tpose, SourceId, frame);
            _converter.Convert(frame, destination);
            var image = WebcamArmPoses.WithImage(_leftArmUp, 16f / 9f);
            var badImage = WebcamArmPoses.WithImage(_tpose, float.NaN, (i, q) => new Vector2(float.NaN, q.y));
            foreach (var packet in new[] { _tpose, _leftArmUp, _noFace, _noPerson, bad, image, badImage })
            {
                Assert.That(() => { WebcamPacket.TryRead(packet, SourceId, frame); }, AllocIs.Not.AllocatingGCMemory());
                Assert.That(() => _converter.Convert(frame, destination), AllocIs.Not.AllocatingGCMemory());
            }
            var broken = Patch(_tpose, 4, 9);
            Assert.That(() => { WebcamPacket.TryRead(broken, SourceId, frame); }, AllocIs.Not.AllocatingGCMemory());
        }

        // ---- helpers ----

        static bool IsFinite(Quaternion q) =>
            !(float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w) ||
              float.IsInfinity(q.x) || float.IsInfinity(q.y) || float.IsInfinity(q.z) || float.IsInfinity(q.w));

        static byte[] Patch(byte[] data, int offset, byte value)
        {
            var copy = (byte[])data.Clone();
            copy[offset] = value;
            return copy;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        static void WriteFloat(byte[] packet, int offset, float value) =>
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

        static void WritePoint(byte[] packet, int landmark, float x, float y, float z)
        {
            var o = LandmarkOffset + landmark * 20;
            WriteFloat(packet, o, x);
            WriteFloat(packet, o + 4, y);
            WriteFloat(packet, o + 8, z);
        }

        static void WriteVisibility(byte[] packet, int landmark, float value) =>
            WriteFloat(packet, LandmarkOffset + landmark * 20 + 12, value);

        static void WritePresence(byte[] packet, int landmark, float value) =>
            WriteFloat(packet, LandmarkOffset + landmark * 20 + 16, value);

        static void WriteMatrix(byte[] packet, params float[] rowMajor)
        {
            for (var i = 0; i < 16; i++) WriteFloat(packet, MatrixOffset + i * 4, rowMajor[i]);
        }
    }
}
