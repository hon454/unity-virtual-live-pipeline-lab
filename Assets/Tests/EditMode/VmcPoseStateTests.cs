using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Vmc;
using VirtualLive.Input.Wire;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// VMC pose messages to the standard frame (#158): bone names, the identity T-pose assumption,
    /// frame per datagram with the fresh window, bad values, and the cross fixture (frame 120 of the
    /// short clip written by <c>Tools/make_vmc_fixture.py</c> as joint stream packets and as the two VMC
    /// bundles of one frame).
    /// </summary>
    public class VmcPoseStateTests
    {
        public static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        /// <summary>Largest angle allowed between the BVH and VMC adapters for the same frame.</summary>
        const float CrossToleranceDegrees = 0.1f;

        static readonly HumanBodyBones[] ClipBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        };

        static readonly long Second = Stopwatch.Frequency;
        const long Start = 1_000_000_000L;

        VmcPoseState _state;
        VmcFrame _frame;

        [SetUp]
        public void SetUp()
        {
            _state = new VmcPoseState(VmcPoseState.DefaultFreshWindow);
            _frame = new VmcFrame();
        }

        static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(FixtureDir, name));

        bool Apply(byte[] datagram, long ticks) => _state.Apply(datagram, ticks, _frame);

        MotionFrame Convert()
        {
            var result = new MotionFrame();
            VmcFrameConverter.Convert(_frame, result);
            return result;
        }

        // ---- datagram writing helpers ----

        sealed class Datagram
        {
            readonly OscWriter _writer = new OscWriter(4096);

            public Datagram() => _writer.BeginBundle();

            public Datagram Bone(string name, Quaternion q, Vector3 p = default) => Pose("/VMC/Ext/Bone/Pos", name, p, q);

            public Datagram Root(Vector3 p, Quaternion q) => Pose("/VMC/Ext/Root/Pos", "root", p, q);

            public Datagram Time(float seconds) => Raw("/VMC/Ext/T", "f", w => w.Float(seconds));

            Datagram Pose(string address, string name, Vector3 p, Quaternion q)
            {
                _writer.BeginMessage(address, "sfffffff");
                _writer.String(name);
                Floats(p.x, p.y, p.z, q.x, q.y, q.z, q.w);
                _writer.EndMessage();
                return this;
            }

            public Datagram Raw(string address, string tags, Action<OscWriter> args)
            {
                _writer.BeginMessage(address, tags);
                args(_writer);
                _writer.EndMessage();
                return this;
            }

            void Floats(params float[] values)
            {
                foreach (var v in values) _writer.Float(v);
            }

            public byte[] Bytes()
            {
                _writer.EndBundle();
                return _writer.ToArray();
            }
        }

        static byte[] AllBones(Quaternion q)
        {
            var d = new Datagram().Root(Vector3.zero, Quaternion.identity);
            foreach (var bone in ClipBones) d.Bone(bone.ToString(), q);
            return d.Bytes();
        }

        static float Angle(Quaternion a, Quaternion b)
        {
            // The sign of a quaternion is not fixed (issue #158 comment): |dot| is cos(angle / 2).
            // Computed as 2 atan2(|sin|, |cos|) in double, because acos near 1 loses float precision.
            double ax = a.x, ay = a.y, az = a.z, aw = a.w, bx = b.x, by = b.y, bz = b.z, bw = b.w;
            var dot = Math.Abs(ax * bx + ay * by + az * bz + aw * bw);
            // |a conj × b| vector part = |aw b - bw a - a × b|
            var cx = aw * bx - bw * ax - (ay * bz - az * by);
            var cy = aw * by - bw * ay - (az * bx - ax * bz);
            var cz = aw * bz - bw * az - (ax * by - ay * bx);
            return (float)(2.0 * Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), dot) * 180.0 / Math.PI);
        }

        // ---- names ----

        [Test]
        public void BoneNames_AreHumanBodyBonesNames_CaseSensitive()
        {
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var name = System.Text.Encoding.ASCII.GetBytes(((HumanBodyBones)b).ToString());
                Assert.That(VmcPoseState.TryGetBone(name, out var bone), Is.True);
                Assert.That(bone, Is.EqualTo((HumanBodyBones)b));
            }
            Assert.That(VmcPoseState.TryGetBone(System.Text.Encoding.ASCII.GetBytes("hips"), out _), Is.False);
            Assert.That(VmcPoseState.TryGetBone(System.Text.Encoding.ASCII.GetBytes("LastBone"), out _), Is.False);
            Assert.That(VmcPoseState.TryGetBone(System.Text.Encoding.ASCII.GetBytes("Hip"), out _), Is.False);
            Assert.That(VmcPoseState.DefaultFreshWindow, Is.EqualTo(TimeSpan.FromSeconds(0.1)));
        }

        // ---- conversion ----

        /// <summary>
        /// T자세는 다리가 정확히 identity라 다리를 추적하지 않는 도구로 읽는다(#238, ADR-0005): 다리 여덟과 엉덩이
        /// 위치가 "추적하지 않음"이고 identity, 신뢰도 0이다. 나머지 뼈는 받은 그대로다.
        /// </summary>
        [Test]
        public void TPose_GivesIdentityEverywhere_WithTheLegsMarkedUntracked()
        {
            Assert.That(Apply(AllBones(Quaternion.identity), Start), Is.True);
            var result = Convert();
            foreach (var bone in ClipBones)
            {
                Assert.That(Angle(result.GetRotation(bone), Quaternion.identity), Is.LessThan(0.001f), bone.ToString());
                var leg = System.Array.IndexOf(VmcFrameConverter.LegBones, bone) >= 0;
                Assert.That(result.IsTracked(bone), Is.EqualTo(!leg), bone.ToString());
                Assert.That(result.GetConfidence(bone), Is.EqualTo(leg ? 0f : 1f), bone.ToString());
            }
            Assert.That(result.HipsPositionUntracked, Is.True);
            Assert.That(result.GetConfidence(HumanBodyBones.UpperChest), Is.EqualTo(0f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftIndexProximal), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.UpperChest), Is.EqualTo(Quaternion.identity));
            Assert.That(result.Face.HasData, Is.False);
        }

        [Test]
        public void OneBoneTurned_PassesThroughAsNormalizedLocal()
        {
            Apply(AllBones(Quaternion.identity), Start);
            var turn = Quaternion.AngleAxis(70f, new Vector3(0.2f, 1f, 0.1f).normalized);
            Assert.That(Apply(new Datagram().Bone("LeftLowerArm", turn).Bytes(), Start + Second / 100), Is.True);
            var result = Convert();
            Assert.That(Angle(result.GetRotation(HumanBodyBones.LeftLowerArm), turn), Is.LessThan(0.001f));
            Assert.That(Angle(result.GetRotation(HumanBodyBones.LeftHand), Quaternion.identity), Is.LessThan(0.001f));
            Assert.That(Angle(result.GetRotation(HumanBodyBones.LeftUpperArm), Quaternion.identity), Is.LessThan(0.001f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f), "still within the window");
        }

        [Test]
        public void Hips_IsRootPoseTimesHipsLocalPose()
        {
            var rootRotation = Quaternion.AngleAxis(90f, Vector3.up);
            var hipsRotation = Quaternion.AngleAxis(10f, Vector3.right);
            var datagram = new Datagram()
                .Root(new Vector3(1f, 0f, 2f), rootRotation)
                .Bone("Hips", hipsRotation, new Vector3(0f, 0.9f, 0.5f))
                .Bytes();
            Assert.That(Apply(datagram, Start), Is.True);
            var result = Convert();
            Assert.That(Angle(result.GetRotation(HumanBodyBones.Hips), rootRotation * hipsRotation), Is.LessThan(0.001f));
            // 90° about up takes +Z to +X.
            Assert.That(Vector3.Distance(result.HipsPosition, new Vector3(1.5f, 0.9f, 2f)), Is.LessThan(1e-5f), result.HipsPosition.ToString("F4"));
        }

        [Test]
        public void RootWithMrScaleAndOffset_ExtraValuesIgnored()
        {
            var datagram = new Datagram().Raw("/VMC/Ext/Root/Pos", "sfffffffffffff", w =>
            {
                w.String("root");
                foreach (var v in new[] { 0f, 0f, 3f, 0f, 0f, 0f, 1f, 2f, 2f, 2f, 9f, 9f, 9f }) w.Float(v);
            }).Bone("Hips", Quaternion.identity, new Vector3(0f, 1f, 0f)).Bytes();
            Assert.That(Apply(datagram, Start), Is.True);
            Assert.That(Vector3.Distance(Convert().HipsPosition, new Vector3(0f, 1f, 3f)), Is.LessThan(1e-6f));
        }

        [Test]
        public void BoneWithExtraArguments_IsUsed()
        {
            var turn = Quaternion.AngleAxis(30f, Vector3.forward);
            var datagram = new Datagram().Raw("/VMC/Ext/Bone/Pos", "sfffffffis", w =>
            {
                w.String("Head");
                foreach (var v in new[] { 0f, 0f, 0f, turn.x, turn.y, turn.z, turn.w }) w.Float(v);
                w.Int(5);
                w.String("extra");
            }).Bytes();
            Assert.That(Apply(datagram, Start), Is.True);
            Assert.That(Angle(Convert().GetRotation(HumanBodyBones.Head), turn), Is.LessThan(0.001f));
        }

        [Test]
        public void UnusableMessages_AreIgnored()
        {
            var before = new Datagram().Bone("Head", Quaternion.identity).Bytes();
            Assert.That(Apply(before, Start), Is.True);
            Assert.That(_frame.Sequence, Is.EqualTo(1u));

            var tooFew = new Datagram().Raw("/VMC/Ext/Bone/Pos", "sffffff", w =>
            {
                w.String("Neck");
                for (var k = 0; k < 6; k++) w.Float(0f);
            }).Bytes();
            var wrongType = new Datagram().Raw("/VMC/Ext/Bone/Pos", "sffffffi", w =>
            {
                w.String("Neck");
                for (var k = 0; k < 6; k++) w.Float(0f);
                w.Int(1);
            }).Bytes();
            var nameNotString = new Datagram().Raw("/VMC/Ext/Bone/Pos", "ifffffff", w =>
            {
                w.Int(0);
                for (var k = 0; k < 7; k++) w.Float(k == 6 ? 1f : 0f);
            }).Bytes();
            var unknownName = new Datagram().Bone("Tail", Quaternion.identity).Bone("hips", Quaternion.identity).Bytes();
            var otherAddresses = new Datagram()
                .Raw("/VMC/Ext/OK", "i", w => w.Int(1))
                .Raw("/VMC/Ext/T", "f", w => w.Float(4f))
                .Raw("/VMC/Ext/Blend/Val", "sf", w => { w.String("A"); w.Float(1f); })
                .Raw("/VMC/Ext/Bone/Pos/Extra", "sfffffff", w => { w.String("Neck"); for (var k = 0; k < 7; k++) w.Float(1f); })
                .Bytes();

            foreach (var datagram in new[] { tooFew, wrongType, nameNotString, unknownName, otherAddresses, new byte[] { 1, 2, 3 }, Array.Empty<byte>() })
                Assert.That(Apply(datagram, Start + 1), Is.False);
            Assert.That(_frame.Sequence, Is.EqualTo(1u), "frame left alone");
            Assert.That(_frame.Fresh[(int)HumanBodyBones.Neck], Is.False);

            Assert.That(Apply(before, Start + 2), Is.True);
            Assert.That(_frame.Sequence, Is.EqualTo(2u), "the adapter numbers usable datagrams only");
        }

        // ---- frame boundary and fresh window ----

        [Test]
        public void BoneNotReceivedWithinWindow_KeepsLastRotationWithZeroConfidence()
        {
            var bend = Quaternion.AngleAxis(40f, Vector3.right);
            Apply(AllBones(bend), Start);
            var head = Quaternion.AngleAxis(15f, Vector3.up);

            Assert.That(Apply(new Datagram().Bone("Head", head).Bytes(), Start + Second * 9 / 100), Is.True);
            var inside = Convert();
            Assert.That(inside.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(1f), "0.09 s is inside the window");

            Assert.That(Apply(new Datagram().Bone("Head", head).Bytes(), Start + Second * 15 / 100), Is.True);
            var outside = Convert();
            Assert.That(outside.GetConfidence(HumanBodyBones.Head), Is.EqualTo(1f));
            Assert.That(Angle(outside.GetRotation(HumanBodyBones.Head), head), Is.LessThan(0.001f));
            foreach (var bone in ClipBones)
            {
                if (bone == HumanBodyBones.Head) continue;
                Assert.That(outside.GetConfidence(bone), Is.EqualTo(0f), bone.ToString());
                Assert.That(Angle(outside.GetRotation(bone), bend), Is.LessThan(0.001f), bone.ToString());
            }
        }

        [Test]
        public void BoneNeverReceived_IsIdentityWithZeroConfidence()
        {
            Apply(new Datagram().Bone("Head", Quaternion.AngleAxis(5f, Vector3.up)).Bytes(), Start);
            var result = Convert();
            Assert.That(result.GetConfidence(HumanBodyBones.Neck), Is.EqualTo(0f));
            Assert.That(result.GetRotation(HumanBodyBones.Neck), Is.EqualTo(Quaternion.identity));
            Assert.That(result.GetConfidence(HumanBodyBones.Hips), Is.EqualTo(0f));
            Assert.That(result.HipsPosition, Is.EqualTo(Vector3.zero));
        }

        // ---- bad values ----

        [TestCase(float.NaN, 0f, 0f, 1f)]
        [TestCase(0f, 0f, 0f, 0f)]
        [TestCase(1e-6f, 0f, 0f, 0f)]
        [TestCase(float.PositiveInfinity, 0f, 0f, 1f)]
        public void BadQuaternion_ZeroConfidenceAndLastValue(float x, float y, float z, float w)
        {
            var good = Quaternion.AngleAxis(60f, Vector3.forward);
            Apply(AllBones(good), Start);
            Assert.That(Apply(new Datagram().Bone("LeftLowerArm", new Quaternion(x, y, z, w)).Bytes(), Start + 1), Is.True);
            var result = Convert();
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0f));
            Assert.That(Angle(result.GetRotation(HumanBodyBones.LeftLowerArm), good), Is.LessThan(0.001f));
            Assert.That(result.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));

            Apply(new Datagram().Bone("LeftLowerArm", good).Bytes(), Start + 2);
            Assert.That(Convert().GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(1f), "comes back");
        }

        [Test]
        public void NonQuaternionScale_IsNormalized()
        {
            var q = Quaternion.AngleAxis(25f, Vector3.up);
            Apply(new Datagram().Bone("Neck", new Quaternion(q.x * 3f, q.y * 3f, q.z * 3f, q.w * 3f)).Bytes(), Start);
            var r = Convert().GetRotation(HumanBodyBones.Neck);
            Assert.That(r.x * r.x + r.y * r.y + r.z * r.z + r.w * r.w, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(Angle(r, q), Is.LessThan(0.001f));
        }

        [Test]
        public void NonFinitePositions_KeepLastHipsPosition_BadRootKeepsLastRoot()
        {
            var root = Quaternion.AngleAxis(30f, Vector3.up);
            Apply(new Datagram().Root(new Vector3(0f, 0f, 1f), root).Bone("Hips", Quaternion.identity, new Vector3(0f, 1f, 0f)).Bytes(), Start);
            var first = Convert();

            Apply(new Datagram().Bone("Hips", Quaternion.identity, new Vector3(float.NaN, 0f, 0f)).Bytes(), Start + 1);
            Assert.That(Convert().HipsPosition, Is.EqualTo(first.HipsPosition));
            Apply(new Datagram().Root(new Vector3(0f, float.PositiveInfinity, 0f), new Quaternion(float.NaN, 0f, 0f, 1f)).Bytes(), Start + 2);
            var second = Convert();
            Assert.That(second.HipsPosition, Is.EqualTo(first.HipsPosition));
            Assert.That(Angle(second.GetRotation(HumanBodyBones.Hips), first.GetRotation(HumanBodyBones.Hips)), Is.LessThan(0.001f));
            Assert.That(second.GetConfidence(HumanBodyBones.Hips), Is.EqualTo(1f));
        }

        // ---- cross check with the BVH adapter ----

        [Test]
        public void CrossFixture_TwoBundlesMakeTheSameFrameAsBvhAdapter()
        {
            Assert.That(JointStreamCodec.TryReadSkeleton(Load("vmc_cross_skeleton.bytes"), out var skeleton), Is.True);
            var raw = new JointStreamFrame();
            Assert.That(JointStreamCodec.TryReadFrame(Load("vmc_cross_frame.bytes"), raw), Is.True);
            var bvh = new BvhJointStreamConverter();
            Assert.That(bvh.SetSkeleton(skeleton), Is.True);
            var expected = new MotionFrame();
            bvh.Convert(raw, expected);

            // The first bundle alone is a frame too, without the hands and toes.
            Assert.That(Apply(Load("vmc_cross_bundle_0.bytes"), Start), Is.True);
            var partial = Convert();
            Assert.That(partial.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(0f));
            Assert.That(partial.GetConfidence(HumanBodyBones.RightToes), Is.EqualTo(0f));
            Assert.That(partial.GetConfidence(HumanBodyBones.RightLowerArm), Is.EqualTo(1f));

            Assert.That(Apply(Load("vmc_cross_bundle_1.bytes"), Start + Second / 1000), Is.True);
            var actual = Convert();
            Assert.That(actual.Sequence, Is.EqualTo(2u));
            Assert.That(Vector3.Distance(actual.HipsPosition, expected.HipsPosition), Is.LessThan(1e-4f),
                $"hips {expected.HipsPosition:F4} vs {actual.HipsPosition:F4}");

            var compared = 0;
            var worst = 0f;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                if (expected.GetConfidence(bone) <= 0f || actual.GetConfidence(bone) <= 0f) continue;
                var angle = Angle(actual.GetRotation(bone), expected.GetRotation(bone));
                worst = Mathf.Max(worst, angle);
                Assert.That(angle, Is.LessThan(CrossToleranceDegrees), bone.ToString());
                compared++;
            }
            Assert.That(compared, Is.EqualTo(21), "every bone of the clip");
            TestContext.Out.WriteLine($"cross fixture: {compared} bones, worst {worst:F4}°");
        }

        // ---- poses: datagrams of one sent pose share a pose number and t0 (#176) ----

        static long Micros(long us) => us * Second / 1_000_000;

        static byte[] Bundle(float? time, params string[] bones)
        {
            var d = new Datagram();
            if (time.HasValue) d.Time(time.Value);
            foreach (var bone in bones) d.Bone(bone, Quaternion.identity);
            return d.Bytes();
        }

        uint PoseAfter(byte[] datagram, long ticks)
        {
            Assert.That(Apply(datagram, ticks), Is.True);
            return _frame.Pose;
        }

        [Test]
        public void TwoBundlesOfOnePose_GetTheSameT0()
        {
            // The sender's layout: /VMC/Ext/T only in the first bundle, the second 60 µs later.
            var clock = new VmcPoseClock();
            var first = PoseAfter(Bundle(1f, "Hips", "Spine"), Start);
            var t0First = clock.SourceTime(first, 10.0);
            var second = PoseAfter(Bundle(null, "LeftHand", "RightHand"), Start + Micros(60));
            var t0Second = clock.SourceTime(second, 10.00006);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(_frame.Sequence, Is.EqualTo(2u), "each usable datagram is still a frame");
            Assert.That(t0Second, Is.EqualTo(t0First), "t0 step 0: cleanup falls back to its read clock");
            Assert.That(t0First, Is.EqualTo(10.0), "t0 is the receive time of the pose's first read");

            // The next pose, one 30 fps frame later.
            var next = PoseAfter(Bundle(1.0333f, "Hips"), Start + Second / 30);
            Assert.That(next, Is.Not.EqualTo(first));
            Assert.That(clock.SourceTime(next, 10.0333), Is.EqualTo(10.0333));
        }

        [Test]
        public void ReadingOnlyTheSecondBundle_T0IsItsReceiveTime()
        {
            var clock = new VmcPoseClock();
            var a = PoseAfter(Bundle(1f, "Hips"), Start);
            Assert.That(clock.SourceTime(a, 10.0), Is.EqualTo(10.0));
            PoseAfter(Bundle(1.0333f, "Hips"), Start + Second / 30);
            var b = PoseAfter(Bundle(null, "LeftHand"), Start + Second / 30 + Micros(60));
            Assert.That(clock.SourceTime(b, 10.03336), Is.EqualTo(10.03336), "the first read of this pose");
            Assert.That(clock.SourceTime(b, 10.034), Is.EqualTo(10.03336));
        }

        [Test]
        public void SameTime_IsOnePose_EvenBeyondTheWindow()
        {
            var a = PoseAfter(Bundle(2f, "Hips"), Start);
            var b = PoseAfter(Bundle(2f, "LeftHand"), Start + Micros(5000));
            Assert.That(b, Is.EqualTo(a), "same /VMC/Ext/T 5 ms apart");
            var c = PoseAfter(Bundle(2f, "RightHand"), Start + Micros(5000) + Micros(5000));
            Assert.That(c, Is.EqualTo(a), "measured from the pose's first datagram");
        }

        [Test]
        public void SameTime_BeyondTheFreshWindow_IsANewPose()
        {
            // A sender whose /VMC/Ext/T stops moving must not keep one t0 forever.
            var a = PoseAfter(Bundle(2f, "Hips"), Start);
            var b = PoseAfter(Bundle(2f, "Hips"), Start + Second / 5);
            Assert.That(b, Is.Not.EqualTo(a));
        }

        [Test]
        public void TimeChanges_StartsANewPose()
        {
            var a = PoseAfter(Bundle(1f, "Hips"), Start);
            var b = PoseAfter(Bundle(1.0167f, "Hips"), Start + Micros(16_700));
            var c = PoseAfter(Bundle(1.0333f, "Hips"), Start + Micros(33_300));
            Assert.That(b, Is.Not.EqualTo(a));
            Assert.That(c, Is.Not.EqualTo(b));
        }

        [Test]
        public void NoTime_WithinTwoMilliseconds_IsOnePose_OutsideIsNot()
        {
            Assert.That(VmcPoseState.PoseWindow, Is.EqualTo(TimeSpan.FromMilliseconds(2)));
            var a = PoseAfter(Bundle(null, "Hips"), Start);
            var b = PoseAfter(Bundle(null, "LeftHand"), Start + Micros(1900));
            Assert.That(b, Is.EqualTo(a), "1.9 ms after the previous datagram");
            // The window is from the previous datagram: 4 bundles of 55 bones chain.
            var c = PoseAfter(Bundle(null, "RightHand"), Start + Micros(3800));
            Assert.That(c, Is.EqualTo(a), "1.9 ms after the second");
            var d = PoseAfter(Bundle(null, "Hips"), Start + Micros(3800) + Micros(2100));
            Assert.That(d, Is.Not.EqualTo(a), "2.1 ms after the previous datagram");
        }

        [Test]
        public void TimeOnlyDatagram_StartsThePoseOfTheBonesThatFollow()
        {
            // A sender may send /VMC/Ext/T on its own: not a frame, but it counts for grouping.
            var a = PoseAfter(Bundle(1f, "Hips"), Start);
            Assert.That(Apply(Bundle(1.0333f), Start + Second / 30), Is.False);
            var b = PoseAfter(Bundle(null, "Hips"), Start + Second / 30 + Micros(100));
            var c = PoseAfter(Bundle(null, "LeftHand"), Start + Second / 30 + Micros(200));
            Assert.That(b, Is.Not.EqualTo(a));
            Assert.That(c, Is.EqualTo(b));
        }

        [Test]
        public void ClockGoingBack_StartsANewPose()
        {
            var a = PoseAfter(Bundle(null, "Hips"), Start);
            var b = PoseAfter(Bundle(null, "Hips"), Start - Micros(100));
            Assert.That(b, Is.Not.EqualTo(a));
        }

        // ---- allocation ----

        [Test]
        public void ApplyAndConvert_DoNotAllocate()
        {
            var bundle0 = Load("vmc_cross_bundle_0.bytes");
            var bundle1 = Load("vmc_cross_bundle_1.bytes");
            var bad = new Datagram().Bone("LeftLowerArm", new Quaternion(float.NaN, 0f, 0f, 1f)).Bone("Tail", Quaternion.identity).Bytes();
            var destination = new MotionFrame();
            Apply(bundle0, Start);
            VmcFrameConverter.Convert(_frame, destination);

            Assert.That(() => { Apply(bundle0, Start + 1); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => { Apply(bundle1, Start + 2); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => { Apply(bad, Start + 3); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => VmcFrameConverter.Convert(_frame, destination), AllocIs.Not.AllocatingGCMemory());

            var timed = Bundle(3f, "Hips");
            var clock = new VmcPoseClock();
            clock.SourceTime(_frame.Pose, 1.0);
            Assert.That(() => { Apply(timed, Start + Second); }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => { clock.SourceTime(_frame.Pose, 2.0); }, AllocIs.Not.AllocatingGCMemory());
        }
    }
}
