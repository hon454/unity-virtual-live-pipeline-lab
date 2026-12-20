using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #218: 화면 밖으로 나간 팔과 팔을 내린 대기 자세. ADR-0005부터 어댑터는 화면 밖 팔을 "추적하지 않음"으로
    /// 표시만 하고, 쉬는 자세로 내리는 것은 클린업이 한다. 실제 웹캠 대신 사람의 동작을 흉내 낸 웹캠 패킷 열을
    /// 어댑터(<see cref="WebcamFrameConverter"/>) → 클린업(기본 설정) → 리타기터 규칙(신뢰도 0 이하면 이전 회전 유지)에
    /// 차례로 넣는다. 화면 밖 점의 값은 MediaPipe Pose Landmarker(full)로 잰 것을 흉내 낸다: 화면 밖으로 나간
    /// 손목·엉덩이는 presence가 0.05~0.36으로 떨어지고 visibility는 0.2~0.6이다. 화면 안의 점은 둘 다 0.9 안팎이다.
    /// </summary>
    public class WebcamArmFrameTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");
        static readonly byte[] SourceId = Encoding.UTF8.GetBytes("webcam");

        const double Dt = 1.0 / 30.0;
        const int SequenceOffset = 6 + 1 + 6;
        const int T0Offset = SequenceOffset + 4;
        const int LandmarkOffset = 6 + 1 + 6 + 12 + 1;

        /// <summary>30 fps 한 프레임에 허용하는 아바타 팔의 회전 변화(도). 튀지 않는다는 뜻이다.</summary>
        const float StepLimit = 20f;

        /// <summary>내린 팔: 위팔이 아래를 향하면 T자세 방향에서 이만큼 넘게 내려가 있다.</summary>
        const float LoweredBelowDegrees = 50f;

        const float InFrame = 0.9375f, OutOfFrame = 0.125f, OutOfFrameVisibility = 0.5f;

        enum Pose { Down, Side, Up }

        byte[] _tpose;
        WebcamFrameConverter _converter;
        MotionCleanup _cleanup;
        PacketSource _source;
        MotionFrame _output;
        Effective _avatar;

        [SetUp]
        public void SetUp()
        {
            _tpose = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes"));
            _converter = new WebcamFrameConverter();
            _cleanup = new MotionCleanup();
            _source = new PacketSource(_converter);
            _output = new MotionFrame();
            _avatar = new Effective();
        }

        // ---- 재현: 사람의 동작 ----

        [Test]
        public void ArmsDownBelowTheFrame_FromTheStart_ShowLoweredArmsNotTPose()
        {
            for (var i = 0; i < 60; i++)
            {
                Step(i, Arm(Pose.Down, OutOfFrame), Arm(Pose.Down, OutOfFrame));
                foreach (var bone in UpperArms)
                    Assert.That(BelowTPose(bone), Is.GreaterThan(LoweredBelowDegrees), $"frame {i} {bone}");
            }
        }

        [Test]
        public void ArmsDownInsideTheFrame_FollowTheTrackedArms()
        {
            for (var i = 0; i < 30; i++)
            {
                Step(i, Arm(Pose.Down, InFrame), Arm(Pose.Down, InFrame));
                foreach (var bone in UpperArms)
                    Assert.That(BelowTPose(bone), Is.GreaterThan(LoweredBelowDegrees), $"frame {i} {bone}");
            }
        }

        /// <summary>
        /// 이슈 #171 확인의 순서: 두 팔을 든다 → 왼팔을 옆으로 빼 화면 밖으로 낸다 → 그 팔을 내린다(화면 밖) →
        /// 다시 들어 화면에 들인다.
        /// </summary>
        [Test]
        public void ArmLeavingTheFrame_RelaxesWithoutJumping_AndFollowsAgainWithinTheBlend()
        {
            var i = 0;
            for (; i < 30; i++) Step(i, Arm(Pose.Up, InFrame), Arm(Pose.Up, InFrame));
            Assert.That(Vector3.Angle(Direction(HumanBodyBones.LeftUpperArm), Vector3.up), Is.LessThan(10f), "raised");

            _avatar.MaxStep = 0f;
            for (; i < 60; i++) Step(i, Arm(Pose.Side, OutOfFrame), Arm(Pose.Up, InFrame));
            for (; i < 120; i++) Step(i, Arm(Pose.Down, OutOfFrame), Arm(Pose.Up, InFrame));
            Assert.That(_avatar.MaxStep, Is.LessThan(StepLimit), "no jump while the arm is out of the frame");
            Assert.That(BelowTPose(HumanBodyBones.LeftUpperArm), Is.GreaterThan(LoweredBelowDegrees),
                "an arm out of the frame for two seconds hangs down, not sideways");
            Assert.That(Vector3.Angle(Direction(HumanBodyBones.RightUpperArm), Vector3.up), Is.LessThan(10f),
                "the other arm is untouched");

            // 다시 들인다. 쉬는 자세(T자세 75도 아래)에서 든 팔(90도 위)까지 165도는 0.3초 × 165 / 90 = 0.55초
            // (16.5프레임)에 섞이고(#279), 필터 지연을 조금 더 주고 사람을 따라온다. 가장 빠른 프레임은
            // 1.5 × 165 / 16.5 = 15도다. 0.3초였을 때는 27.5도였다. 한 번에 건너뛰면(165도) 튐이다.
            _avatar.MaxStep = 0f;
            var back = i;
            for (; i < back + 24; i++) Step(i, Arm(Pose.Up, InFrame), Arm(Pose.Up, InFrame));
            Assert.That(_avatar.MaxStep, Is.LessThanOrEqualTo(StepLimit), "blends back without jumping");
            Assert.That(Vector3.Angle(Direction(HumanBodyBones.LeftUpperArm), Vector3.up), Is.LessThan(10f),
                "follows the raised arm 0.8 s after it came back");
        }

        [Test]
        public void ArmBackInTheFrame_IsFollowedWithinTheBlendSeconds()
        {
            var i = 0;
            for (; i < 60; i++) Step(i, Arm(Pose.Down, OutOfFrame), Arm(Pose.Down, OutOfFrame));
            _avatar.MaxStep = 0f;
            var back = i;
            var followedAt = -1;
            for (; i < back + 30; i++)
            {
                Step(i, Arm(Pose.Up, InFrame), Arm(Pose.Down, OutOfFrame));
                if (followedAt < 0 && Vector3.Angle(Direction(HumanBodyBones.LeftUpperArm), Vector3.up) < 15f)
                    followedAt = i - back;
            }
            Assert.That(followedAt, Is.GreaterThanOrEqualTo(0), "follows the raised arm");
            // 165도를 돌아오는 섞기는 0.3초 × 165 / 90 = 0.55초다(#279).
            var blend = MotionCleanup.DefaultBlendSeconds * (MotionCleanup.StandbyArmDownDegrees + 90f) / 90f;
            Assert.That(followedAt * Dt, Is.LessThanOrEqualTo(blend + 3 * Dt),
                "within the blend, plus the filter's few frames");
            Assert.That(_avatar.MaxStep, Is.LessThanOrEqualTo(StepLimit), "no frame over 20°");
        }

        /// <summary>
        /// #279(PR #286 검증): 화면 가장자리로 들어오는 팔은 presence가 0.6을 넘어 표시가 풀린 프레임에도 visibility가
        /// 0.6 아래일 수 있다(팔 뼈의 신뢰도는 둘 중 작은 값). 그 몇 프레임 동안 쉬는 자세에 붙잡혔다가 돌아와도
        /// 각에 맞춘 길이로 섞여 한 프레임 20° 안이다.
        /// </summary>
        [TestCase(1)]
        [TestCase(3)]
        public void ArmBackInTheFrame_WithVisibilityLateOverTheThreshold_StaysUnderTwentyDegrees(int lateFrames)
        {
            var i = 0;
            for (; i < 60; i++) Step(i, Arm(Pose.Down, OutOfFrame), Arm(Pose.Down, OutOfFrame));
            _avatar.MaxStep = 0f;
            var late = i;
            for (; i < late + lateFrames; i++) Step(i, Arm(Pose.Up, InFrame, visibility: 0.55f), Arm(Pose.Down, OutOfFrame));
            Assert.That(BelowTPose(HumanBodyBones.LeftUpperArm), Is.GreaterThan(LoweredBelowDegrees), "still at rest");
            var back = i;
            var followedAt = -1;
            for (; i < back + 30; i++)
            {
                Step(i, Arm(Pose.Up, InFrame), Arm(Pose.Down, OutOfFrame));
                if (followedAt < 0 && Vector3.Angle(Direction(HumanBodyBones.LeftUpperArm), Vector3.up) < 15f)
                    followedAt = i - back;
            }
            TestContext.WriteLine($"[webcam-arms] late {lateFrames}: steepest frame {_avatar.MaxStep:F2}°, followed at {followedAt}");
            Assert.That(_avatar.MaxStep, Is.LessThanOrEqualTo(StepLimit), "no frame over 20°");
            var blend = MotionCleanup.DefaultBlendSeconds * (MotionCleanup.StandbyArmDownDegrees + 90f) / 90f;
            Assert.That(followedAt, Is.GreaterThanOrEqualTo(0), "follows the raised arm");
            Assert.That(followedAt * Dt, Is.LessThanOrEqualTo(blend + 3 * Dt), "within the blend, plus the filter's few frames");
        }

        /// <summary>
        /// ADR-0005: 화면 밖 팔은 어댑터가 섞던 때와 같이 1초(<see cref="MotionCleanup.StandbyBlendSeconds"/>)에 걸쳐
        /// 쉬는 자세(T자세 75° 아래)로 내려간다. 이제 그 섞기는 클린업이 한다.
        /// </summary>
        [Test]
        public void ArmLeavingTheFrame_LowersToTheRestPoseOverOneSecond()
        {
            var i = 0;
            for (; i < 30; i++) Step(i, Arm(Pose.Side, InFrame), Arm(Pose.Side, InFrame));
            Assert.That(BelowTPose(HumanBodyBones.LeftUpperArm), Is.LessThan(1f), "T-pose before");
            var left = i;
            var restedAt = -1;
            var halfway = float.NaN;
            for (; i < left + 45; i++)
            {
                Step(i, Arm(Pose.Side, OutOfFrame), Arm(Pose.Side, InFrame));
                if (i - left == 15) halfway = BelowTPose(HumanBodyBones.LeftUpperArm); // 0.5초 뒤의 프레임
                if (restedAt < 0 && BelowTPose(HumanBodyBones.LeftUpperArm) > MotionCleanup.StandbyArmDownDegrees - 0.5f)
                    restedAt = i - left;
            }
            Debug.Log($"[webcam-arms] halfway {halfway:0.0}°, at rest after {restedAt} frames");
            Assert.That(halfway, Is.EqualTo(MotionCleanup.StandbyArmDownDegrees * 0.5f).Within(1f), "smoothstep's middle at 0.5 s");
            Assert.That(restedAt * Dt, Is.EqualTo(MotionCleanup.StandbyBlendSeconds).Within(2 * Dt), "at rest after one second");
            Assert.That(BelowTPose(HumanBodyBones.LeftUpperArm), Is.EqualTo(MotionCleanup.StandbyArmDownDegrees).Within(0.5f));
            Assert.That(BelowTPose(HumanBodyBones.RightUpperArm), Is.LessThan(1f), "the other arm is untouched");
        }

        [Test]
        public void OccludedArmInsideTheFrame_IsStillHeldByCleanup()
        {
            var i = 0;
            for (; i < 30; i++) Step(i, Arm(Pose.Up, InFrame), Arm(Pose.Up, InFrame));
            var raised = Direction(HumanBodyBones.LeftUpperArm);
            // 화면 안에서 가려진 팔: presence는 높고 visibility만 떨어진다. 어댑터는 바꾸지 않고 클린업이 붙잡는다.
            for (; i < 60; i++) Step(i, Arm(Pose.Side, InFrame, visibility: 0.125f), Arm(Pose.Up, InFrame));
            Assert.That(Vector3.Angle(Direction(HumanBodyBones.LeftUpperArm), raised), Is.LessThan(1f));
        }

        // ---- 어댑터만 ----

        static readonly HumanBodyBones[] LeftArm =
            { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand };

        [Test]
        public void ConverterAlone_OutOfFrameArm_IsMarkedUntracked_InFrameArmIsUnchanged()
        {
            var result = new MotionFrame();
            _converter.Convert(Read(Packet(0, Arm(Pose.Side, OutOfFrame), Arm(Pose.Side, InFrame))), result);
            foreach (var bone in LeftArm)
            {
                Assert.That(result.IsTracked(bone), Is.False, $"{bone}");
                Assert.That(result.GetConfidence(bone), Is.EqualTo(0f), $"{bone}: no value of its own");
                Assert.That(result.GetRotation(bone), Is.EqualTo(Quaternion.identity), $"{bone}");
            }
            Assert.That(result.IsTracked(HumanBodyBones.RightUpperArm), Is.True);
            Assert.That(Quaternion.Angle(result.GetRotation(HumanBodyBones.RightUpperArm), Quaternion.identity), Is.LessThan(0.5f));
            Assert.That(result.GetConfidence(HumanBodyBones.RightUpperArm), Is.EqualTo(0.875f));
        }

        [Test]
        public void ConverterAlone_MarksWhatTheWebcamNeverMeasures_AndGivesNoHipsPosition()
        {
            var result = new MotionFrame();
            _converter.Convert(Read(Packet(0, Arm(Pose.Side, InFrame), Arm(Pose.Side, InFrame))), result);
            Assert.That(result.UntrackedBones, Is.EqualTo(WebcamFrameConverter.AlwaysUntracked));
            foreach (var bone in new[]
                     {
                         HumanBodyBones.Hips, HumanBodyBones.UpperChest, HumanBodyBones.LeftShoulder,
                         HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightLowerLeg,
                         HumanBodyBones.LeftFoot, HumanBodyBones.RightToes,
                     })
            {
                Assert.That(result.IsTracked(bone), Is.False, $"{bone}");
                Assert.That(result.GetConfidence(bone), Is.EqualTo(0f), $"{bone}");
            }
            Assert.That(result.IsTracked(HumanBodyBones.Spine), Is.True);
            Assert.That(result.IsTracked(HumanBodyBones.LeftIndexProximal), Is.True, "fingers are only without a value");
            Assert.That(result.HipsPositionUntracked, Is.True);
            Assert.That(float.IsNaN(result.HipsPosition.y), Is.True, "no position of its own: later stages keep theirs");
        }

        [Test]
        public void ConverterAlone_PresenceHysteresis_KeepsAnArmOutUntilItIsClearlyBack()
        {
            var result = new MotionFrame();
            var t = 0;
            _converter.Convert(Read(Packet(t++, Arm(Pose.Side, OutOfFrame), Arm(Pose.Side, InFrame))), result);
            Assert.That(result.IsTracked(HumanBodyBones.LeftLowerArm), Is.False, "out");
            // 0.55: 나갈 때의 문턱(0.5) 위지만 돌아올 때의 문턱(0.6) 아래다. 여전히 화면 밖이다.
            _converter.Convert(Read(Packet(t++, Arm(Pose.Side, 0.55f), Arm(Pose.Side, InFrame))), result);
            Assert.That(result.IsTracked(HumanBodyBones.LeftUpperArm), Is.False, "0.55 keeps an arm out");
            _converter.Convert(Read(Packet(t++, Arm(Pose.Side, 0.625f), Arm(Pose.Side, InFrame))), result);
            Assert.That(result.IsTracked(HumanBodyBones.LeftLowerArm), Is.True, "back");
            Assert.That(result.GetConfidence(HumanBodyBones.LeftLowerArm), Is.EqualTo(0.625f), "back: its own confidence");
            for (; t < 20; t++) _converter.Convert(Read(Packet(t, Arm(Pose.Side, 0.55f), Arm(Pose.Side, InFrame))), result);
            Assert.That(result.IsTracked(HumanBodyBones.LeftUpperArm), Is.True, "0.55 keeps a returned arm in");
            Assert.That(BelowTPose(result, HumanBodyBones.LeftUpperArm), Is.LessThan(0.5f));
        }

        [Test]
        public void ConverterAlone_NoPersonWhileAnArmIsOut_KeepsItUntracked()
        {
            var result = new MotionFrame();
            _converter.Convert(Read(Packet(0, Arm(Pose.Down, OutOfFrame), Arm(Pose.Up, InFrame))), result);
            var noPerson = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_no_person.bytes"));
            _converter.Convert(Read(noPerson), result);
            Assert.That(result.IsTracked(HumanBodyBones.LeftUpperArm), Is.False, "out of the frame: still untracked");
            Assert.That(result.IsTracked(HumanBodyBones.RightUpperArm), Is.True, "in the frame: tracked");
            Assert.That(result.GetConfidence(HumanBodyBones.RightUpperArm), Is.EqualTo(0f), "in the frame: kept, no confidence");
        }

        [Test]
        public void ConverterAlone_OutOfFramePackets_DoNotAllocate()
        {
            var frame = new WebcamFrame();
            var destination = new MotionFrame();
            var packets = new byte[30][];
            for (var i = 0; i < packets.Length; i++)
                packets[i] = Packet(i, Arm(i < 15 ? Pose.Down : Pose.Up, i < 15 ? OutOfFrame : InFrame), Arm(Pose.Up, InFrame));
            WebcamPacket.TryRead(packets[0], SourceId, frame);
            _converter.Convert(frame, destination);
            for (var i = 1; i < packets.Length; i++)
            {
                WebcamPacket.TryRead(packets[i], SourceId, frame);
                Assert.That(() => _converter.Convert(frame, destination),
                    AllocIs.Not.AllocatingGCMemory(), $"frame {i}");
            }
        }

        // ---- 패킷 열 ----

        static readonly HumanBodyBones[] UpperArms = { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm };

        readonly struct ArmSpec
        {
            public readonly Pose Pose;
            public readonly float Presence, Visibility;

            public ArmSpec(Pose pose, float presence, float visibility)
            {
                Pose = pose;
                Presence = presence;
                Visibility = visibility;
            }
        }

        static ArmSpec Arm(Pose pose, float presence, float visibility = float.NaN) =>
            new ArmSpec(pose, presence, float.IsNaN(visibility) ? (presence < 0.5f ? OutOfFrameVisibility : 0.875f) : visibility);

        void Step(int i, ArmSpec left, ArmSpec right)
        {
            _source.Next = Packet(i, left, right);
            Assert.That(_cleanup.TryRead(_source, i * Dt, _output), Is.True, $"frame {i}");
            _avatar.Apply(_output);
        }

        /// <summary>
        /// T자세 패킷에 두 팔(사람 자신의 왼팔 x &gt; 0, 오른팔 x &lt; 0)의 자세와 팔꿈치·손목·손 점의 값을 쓴다.
        /// 어깨는 화면 안이다.
        /// </summary>
        byte[] Packet(int i, ArmSpec left, ArmSpec right)
        {
            var packet = (byte[])_tpose.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(SequenceOffset, 4), (uint)(i + 1));
            BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(T0Offset, 8), 1_765_000_000_000_000UL + (ulong)(i * 33_333));
            WriteArm(packet, 1f, left, WebcamFrameConverter.LeftElbow, WebcamFrameConverter.LeftWrist,
                WebcamFrameConverter.LeftIndex, WebcamFrameConverter.LeftPinky);
            WriteArm(packet, -1f, right, WebcamFrameConverter.RightElbow, WebcamFrameConverter.RightWrist,
                WebcamFrameConverter.RightIndex, WebcamFrameConverter.RightPinky);
            return packet;
        }

        static void WriteArm(byte[] packet, float side, ArmSpec arm, int elbow, int wrist, int index, int pinky)
        {
            const float sx = 0.1875f, sy = -0.5f; // 어깨
            switch (arm.Pose)
            {
                case Pose.Down: // 몸 옆에 조금 벌려 내린 팔. y는 아래가 +다
                    WritePoint(packet, elbow, side * (sx + 0.0625f), sy + 0.28125f, 0f);
                    WritePoint(packet, wrist, side * (sx + 0.09375f), sy + 0.53125f, 0f);
                    WritePoint(packet, index, side * (sx + 0.09375f), sy + 0.625f, -0.03125f);
                    WritePoint(packet, pinky, side * (sx + 0.125f), sy + 0.625f, 0.03125f);
                    break;
                case Pose.Up:
                    WritePoint(packet, elbow, side * sx, sy - 0.28125f, 0f);
                    WritePoint(packet, wrist, side * sx, sy - 0.53125f, 0f);
                    WritePoint(packet, index, side * sx, sy - 0.625f, -0.03125f);
                    WritePoint(packet, pinky, side * sx, sy - 0.625f, 0.03125f);
                    break;
                // Side: T자세 그대로
            }
            foreach (var p in new[] { elbow, wrist, index, pinky })
            {
                WriteFloat(packet, LandmarkOffset + p * 20 + 12, arm.Visibility);
                WriteFloat(packet, LandmarkOffset + p * 20 + 16, arm.Presence);
            }
        }

        static void WritePoint(byte[] packet, int landmark, float x, float y, float z)
        {
            var o = LandmarkOffset + landmark * 20;
            WriteFloat(packet, o, x);
            WriteFloat(packet, o + 4, y);
            WriteFloat(packet, o + 8, z);
        }

        static void WriteFloat(byte[] packet, int offset, float value) =>
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

        static WebcamFrame Read(byte[] packet)
        {
            var frame = new WebcamFrame();
            Assert.That(WebcamPacket.TryRead(packet, SourceId, frame), Is.True);
            return frame;
        }

        // ---- 아바타에 보이는 팔 ----

        /// <summary>위팔이 가리키는 방향(가슴 기준, 몸통은 T자세 패킷이라 identity).</summary>
        Vector3 Direction(HumanBodyBones upperArm) =>
            _avatar.Get(upperArm) * (upperArm == HumanBodyBones.LeftUpperArm ? Vector3.left : Vector3.right);

        float BelowTPose(HumanBodyBones upperArm)
        {
            var d = Direction(upperArm);
            return Mathf.Asin(Mathf.Clamp(-d.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        static float BelowTPose(MotionFrame frame, HumanBodyBones upperArm)
        {
            var d = frame.GetRotation(upperArm) * (upperArm == HumanBodyBones.LeftUpperArm ? Vector3.left : Vector3.right);
            return Mathf.Asin(Mathf.Clamp(-d.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>리타기터가 입히는 회전: 신뢰도가 0 이하면 이전 회전을 유지한다. 처음은 T자세(identity)다.</summary>
        sealed class Effective
        {
            readonly Quaternion[] _rotations = new Quaternion[MotionFrame.BoneCount];
            public float MaxStep;
            bool _has;

            public Effective()
            {
                for (var b = 0; b < _rotations.Length; b++) _rotations[b] = Quaternion.identity;
            }

            public Quaternion Get(HumanBodyBones bone) => _rotations[(int)bone];

            public void Apply(MotionFrame f)
            {
                foreach (var bone in UpperArms)
                {
                    var b = (int)bone;
                    var next = f.BoneConfidence[b] > 0f ? f.BoneRotations[b] : _rotations[b];
                    if (_has) MaxStep = Mathf.Max(MaxStep, Quaternion.Angle(_rotations[b], next));
                    _rotations[b] = next;
                }
                _has = true;
            }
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
                if (Next == null || !WebcamPacket.TryRead(Next, WebcamArmFrameTests.SourceId, _frame)) return false;
                Next = null;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                return true;
            }

            public void Dispose() { }
        }
    }
}
