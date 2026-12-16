using System.IO;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;

namespace VirtualLive.Tests
{
    /// <summary>
    /// BVH mapping, coordinate conversion and normalization (#5). Uses the Python fixture packets
    /// (frame 120 of dataset-1_dance-short_normal_001.bvh). The expected bone directions come from
    /// forward kinematics on the raw BVH data, independently of the converter's T-pose table.
    /// </summary>
    public class BvhJointStreamConverterTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        JointStreamSkeleton _skeleton;
        JointStreamFrame _frame;
        BvhJointStreamConverter _converter;

        [SetUp]
        public void SetUp()
        {
            Assert.That(JointStreamCodec.TryReadSkeleton(Load("joint_stream_v1_skeleton.bytes"), out _skeleton), Is.True);
            _frame = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(Load("joint_stream_v1_frame.bytes"), _frame), Is.True);
            _converter = new BvhJointStreamConverter();
            Assert.That(_converter.SetSkeleton(_skeleton), Is.True);
        }

        static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(FixtureDir, name));

        int Joint(string name) => _skeleton.Joints.FindIndex(j => j.Name == name);

        MotionFrame Convert()
        {
            var result = new MotionFrame();
            _converter.Convert(_frame, result);
            return result;
        }

        [Test]
        public void MappingTable_CoversEveryJointExceptFixedRoot()
        {
            Assert.That(BvhJointStreamConverter.BoneMap.Length, Is.EqualTo(21));
            Assert.That(_converter.BoneOf(Joint("joint_Root")), Is.Null);
            Assert.That(_converter.BoneOf(Joint("Hips")), Is.EqualTo(HumanBodyBones.Hips));
            Assert.That(_converter.BoneOf(Joint("UpperArm_L")), Is.EqualTo(HumanBodyBones.LeftUpperArm));
            Assert.That(_converter.BoneOf(Joint("Toes_R")), Is.EqualTo(HumanBodyBones.RightToes));
            for (var j = 1; j < _skeleton.Joints.Count; j++)
                Assert.That(_converter.BoneOf(j), Is.Not.Null, _skeleton.Joints[j].Name);
        }

        [Test]
        public void TableAxes_AreOrthonormal()
        {
            foreach (var entry in BvhJointStreamConverter.BoneMap)
            {
                Assert.That(entry.AxisX.magnitude, Is.EqualTo(1f).Within(1e-5f), entry.Joint);
                Assert.That(entry.AxisY.magnitude, Is.EqualTo(1f).Within(1e-5f), entry.Joint);
                Assert.That(Vector3.Dot(entry.AxisX, entry.AxisY), Is.EqualTo(0f).Within(1e-5f), entry.Joint);
                var q = BvhJointStreamConverter.TPoseRotationBvh(entry);
                AssertDirection(q * Vector3.right, entry.AxisX, 1e-4f, entry.Joint);
                AssertDirection(q * Vector3.up, entry.AxisY, 1e-4f, entry.Joint);
            }
        }

        [Test]
        public void SkeletonWithoutHips_IsRejected()
        {
            var other = new JointStreamSkeleton { SourceId = "bvh-recorded", SkeletonId = 7 };
            other.Joints.Add(new JointStreamJoint("pelvis", -1, Vector3.zero));
            Assert.That(new BvhJointStreamConverter().SetSkeleton(other), Is.False);
        }

        [Test]
        public void Header_IsCopied()
        {
            var result = Convert();
            Assert.That(result.Sequence, Is.EqualTo(0x01020304u));
            Assert.That(result.SourceTime, Is.EqualTo(1_765_000_000.123456).Within(1e-6));
            Assert.That(result.Face.HasData, Is.False);
        }

        [Test]
        public void TPoseFrame_GivesIdentityEverywhere()
        {
            // Raw local rotations whose world rotations equal the T-pose table.
            var world = new Quaternion[_skeleton.Joints.Count];
            for (var j = 0; j < _skeleton.Joints.Count; j++)
            {
                world[j] = Quaternion.identity;
                foreach (var entry in BvhJointStreamConverter.BoneMap)
                    if (entry.Joint == _skeleton.Joints[j].Name) world[j] = BvhJointStreamConverter.TPoseRotationBvh(entry);
                var p = _skeleton.Joints[j].Parent;
                _frame.Rotations[j] = p >= 0 ? Quaternion.Inverse(world[p]) * world[j] : world[j];
                _frame.Confidence[j] = 1f;
            }

            var result = Convert();
            foreach (var entry in BvhJointStreamConverter.BoneMap)
            {
                Assert.That(Quaternion.Angle(result.GetRotation(entry.Bone), Quaternion.identity), Is.LessThan(0.01f), entry.Joint);
                Assert.That(result.GetConfidence(entry.Bone), Is.EqualTo(1f), entry.Joint);
            }
            Assert.That(result.GetConfidence(HumanBodyBones.UpperChest), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftIndexProximal), Is.EqualTo(0f));
        }

        // (bone, BVH joint, its BVH child, bone direction in a Unity T-pose)
        static readonly object[] BoneDirections =
        {
            new object[] { HumanBodyBones.Hips, "Hips", "Spine", Vector3.up },
            new object[] { HumanBodyBones.Spine, "Spine", "Chest", Vector3.up },
            new object[] { HumanBodyBones.Chest, "Chest", "Neck", Vector3.up },
            new object[] { HumanBodyBones.Neck, "Neck", "Head", Vector3.up },
            new object[] { HumanBodyBones.LeftShoulder, "Shoulder_L", "UpperArm_L", Vector3.left },
            new object[] { HumanBodyBones.LeftUpperArm, "UpperArm_L", "LowerArm_L", Vector3.left },
            new object[] { HumanBodyBones.LeftLowerArm, "LowerArm_L", "Hand_L", Vector3.left },
            new object[] { HumanBodyBones.RightShoulder, "Shoulder_R", "UpperArm_R", Vector3.right },
            new object[] { HumanBodyBones.RightUpperArm, "UpperArm_R", "LowerArm_R", Vector3.right },
            new object[] { HumanBodyBones.RightLowerArm, "LowerArm_R", "Hand_R", Vector3.right },
            new object[] { HumanBodyBones.LeftUpperLeg, "UpperLeg_L", "LowerLeg_L", Vector3.down },
            new object[] { HumanBodyBones.LeftLowerLeg, "LowerLeg_L", "Foot_L", Vector3.down },
            new object[] { HumanBodyBones.RightUpperLeg, "UpperLeg_R", "LowerLeg_R", Vector3.down },
            new object[] { HumanBodyBones.RightLowerLeg, "LowerLeg_R", "Foot_R", Vector3.down },
            new object[] { HumanBodyBones.LeftFoot, "Foot_L", "Toes_L", FootDirection },
            new object[] { HumanBodyBones.RightFoot, "Foot_R", "Toes_R", FootDirection },
        };

        static Vector3 FootDirection =>
            Quaternion.AngleAxis(BvhJointStreamConverter.FootPitchDegrees, Vector3.right) * Vector3.forward;

        [TestCaseSource(nameof(BoneDirections))]
        public void FixtureFrame_BoneDirectionMatchesBvhForwardKinematics(HumanBodyBones bone, string joint, string child, Vector3 tposeDirection)
        {
            var result = Convert();

            // Expected: direction from the joint to its child in the BVH pose, mirrored into Unity.
            var bvhWorld = BvhWorldRotations();
            var bvhDirection = bvhWorld[Joint(joint)] * _skeleton.Joints[Joint(child)].RestOffset;
            var expected = new Vector3(-bvhDirection.x, bvhDirection.y, bvhDirection.z).normalized;

            // Actual: chain the normalized local rotations down the humanoid hierarchy, as a
            // retargeter would, and turn the T-pose direction with the result.
            var actual = NormalizedWorld(result, bone) * tposeDirection;

            // Within 3.5°: some rest offsets are a little off the bone axis (Spine → Chest by 2.6°).
            Assert.That(Vector3.Angle(actual, expected), Is.LessThan(3.5f), $"{joint}: expected {expected:F3}, got {actual:F3}");
        }

        [Test]
        public void FixtureFrame_KneesBendAboutLateralAxis_ElbowsAboutVerticalAxis()
        {
            var result = Convert();
            AssertHinge(result.GetRotation(HumanBodyBones.LeftLowerLeg), Vector3.right, "LeftLowerLeg");
            AssertHinge(result.GetRotation(HumanBodyBones.RightLowerLeg), Vector3.right, "RightLowerLeg");
            AssertHinge(result.GetRotation(HumanBodyBones.LeftLowerArm), Vector3.up, "LeftLowerArm");
            AssertHinge(result.GetRotation(HumanBodyBones.RightLowerArm), Vector3.up, "RightLowerArm");
        }

        [Test]
        public void HipsPosition_IsRootPositionInUnityMeters()
        {
            var result = Convert();
            Assert.That(result.HipsPosition.x, Is.EqualTo(-0.00760129f).Within(1e-6f));
            Assert.That(result.HipsPosition.y, Is.EqualTo(0.927363f).Within(1e-5f));
            Assert.That(result.HipsPosition.z, Is.EqualTo(-1.90311f).Within(1e-5f));
        }

        [Test]
        public void StaticClipRootAtOrigin_PlacesHipsAtRestOffsetInsteadOfFloor()
        {
            // With no moving position channel the sender reports joint_Root (origin) as the root.
            _frame.RootPosition = Vector3.zero;
            var result = Convert();

            // joint_Root has an identity rotation, so Hips sits at its rest offset from the origin.
            var restHips = _skeleton.Joints[Joint("Hips")].RestOffset;
            var expected = new Vector3(-restHips.x, restHips.y, restHips.z) * 0.01f;
            Assert.That(Vector3.Distance(result.HipsPosition, expected), Is.LessThan(1e-5f));
            Assert.That(result.HipsPosition.y, Is.GreaterThan(0.9f));
        }

        [Test]
        public void NonFiniteRootPosition_KeepsLastHipsPosition()
        {
            var first = Convert();
            _frame.RootPosition = new Vector3(float.NaN, 0f, 0f);
            var second = Convert();
            Assert.That(second.HipsPosition, Is.EqualTo(first.HipsPosition));
        }

        [TestCase(float.NaN, 0f, 0f, 1f)]
        [TestCase(0f, 0f, 0f, 0f)]
        [TestCase(float.PositiveInfinity, 0f, 0f, 1f)]
        public void BadQuaternion_ZeroConfidenceAndLastValue(float x, float y, float z, float w)
        {
            var first = Convert();
            var elbow = Joint("LowerArm_L");
            var good = _frame.Rotations[elbow];

            _frame.Rotations[elbow] = new Quaternion(x, y, z, w);
            var second = Convert();

            Assert.That(second.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftLowerArm),
                first.GetRotation(HumanBodyBones.LeftLowerArm)), Is.LessThan(0.001f));
            // The child still has data and is unchanged because the elbow kept its last value.
            Assert.That(second.GetConfidence(HumanBodyBones.LeftHand), Is.GreaterThan(0f));
            Assert.That(Quaternion.Angle(second.GetRotation(HumanBodyBones.LeftHand),
                first.GetRotation(HumanBodyBones.LeftHand)), Is.LessThan(0.001f));

            // A good value afterwards restores confidence.
            _frame.Rotations[elbow] = good;
            Assert.That(Convert().GetConfidence(HumanBodyBones.LeftLowerArm), Is.GreaterThan(0f));
        }

        [Test]
        public void WireConfidence_IsPassedThrough()
        {
            var result = Convert();
            // The fixture's confidence for joint i is i / 21, rounded to a byte.
            var i = Joint("Head");
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.EqualTo(_frame.Confidence[i]).Within(1e-6f));
            Assert.That(result.GetConfidence(HumanBodyBones.Head), Is.GreaterThan(0f));
        }

        [Test]
        public void CoordinateConversion_MirrorsX()
        {
            var p = BvhJointStreamConverter.ToUnityMeters(new Vector3(100f, 50f, -20f));
            Assert.That(Vector3.Distance(p, new Vector3(-1f, 0.5f, -0.2f)), Is.LessThan(1e-6f));
            // A turn about BVH +Y by 90° maps +Z to +X; mirrored it maps +Z to -X.
            var q = BvhJointStreamConverter.ToUnity(Quaternion.AngleAxis(90f, Vector3.up));
            AssertDirection(q * Vector3.forward, Vector3.left, 1e-5f, "yaw");
        }

        // ---- helpers ----

        Quaternion[] BvhWorldRotations()
        {
            var world = new Quaternion[_skeleton.Joints.Count];
            for (var j = 0; j < world.Length; j++)
            {
                var p = _skeleton.Joints[j].Parent;
                world[j] = p >= 0 ? world[p] * _frame.Rotations[j] : _frame.Rotations[j];
            }
            return world;
        }

        static Quaternion NormalizedWorld(MotionFrame frame, HumanBodyBones bone)
        {
            var rotation = frame.GetRotation(bone);
            for (var parent = HumanParent(bone); parent.HasValue; parent = HumanParent(parent.Value))
                rotation = frame.GetRotation(parent.Value) * rotation;
            return rotation;
        }

        // Humanoid parents for the bones this clip has (UpperChest is identity, so it is skipped).
        static HumanBodyBones? HumanParent(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.Hips: return null;
                case HumanBodyBones.Spine: return HumanBodyBones.Hips;
                case HumanBodyBones.Chest: return HumanBodyBones.Spine;
                case HumanBodyBones.Neck: return HumanBodyBones.Chest;
                case HumanBodyBones.Head: return HumanBodyBones.Neck;
                case HumanBodyBones.LeftShoulder: return HumanBodyBones.Chest;
                case HumanBodyBones.LeftUpperArm: return HumanBodyBones.LeftShoulder;
                case HumanBodyBones.LeftLowerArm: return HumanBodyBones.LeftUpperArm;
                case HumanBodyBones.LeftHand: return HumanBodyBones.LeftLowerArm;
                case HumanBodyBones.RightShoulder: return HumanBodyBones.Chest;
                case HumanBodyBones.RightUpperArm: return HumanBodyBones.RightShoulder;
                case HumanBodyBones.RightLowerArm: return HumanBodyBones.RightUpperArm;
                case HumanBodyBones.RightHand: return HumanBodyBones.RightLowerArm;
                case HumanBodyBones.LeftUpperLeg: return HumanBodyBones.Hips;
                case HumanBodyBones.LeftLowerLeg: return HumanBodyBones.LeftUpperLeg;
                case HumanBodyBones.LeftFoot: return HumanBodyBones.LeftLowerLeg;
                case HumanBodyBones.LeftToes: return HumanBodyBones.LeftFoot;
                case HumanBodyBones.RightUpperLeg: return HumanBodyBones.Hips;
                case HumanBodyBones.RightLowerLeg: return HumanBodyBones.RightUpperLeg;
                case HumanBodyBones.RightFoot: return HumanBodyBones.RightLowerLeg;
                case HumanBodyBones.RightToes: return HumanBodyBones.RightFoot;
                default: Assert.Fail($"no parent for {bone}"); return null;
            }
        }

        static void AssertHinge(Quaternion local, Vector3 hingeAxis, string label)
        {
            local.ToAngleAxis(out var angle, out var axis);
            if (angle > 180f) angle = 360f - angle;
            Assert.That(angle, Is.GreaterThan(5f), $"{label} is nearly straight in this frame; pick another");
            Assert.That(Mathf.Abs(Vector3.Dot(axis.normalized, hingeAxis)), Is.GreaterThan(0.98f), $"{label} axis {axis}");
        }

        static void AssertDirection(Vector3 actual, Vector3 expected, float tolerance, string label)
        {
            Assert.That(Vector3.Distance(actual.normalized, expected.normalized), Is.LessThan(tolerance),
                $"{label}: expected {expected:F4}, got {actual:F4}");
        }
    }
}
