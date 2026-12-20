using System;
using System.Buffers.Binary;
using System.Net;
using System.Text;
using UnityEngine;
using VirtualLive.Input.Udp;
using static VirtualLive.Input.MotionMath;

namespace VirtualLive.Input.Webcam
{
    /// <summary>
    /// <see cref="IMotionSource"/> for the webcam tracker's packets (webcam stream, <c>VLWC</c> version 2,
    /// sent by <c>Tools/webcam_tracker.py</c>; ARCHITECTURE.md "UDP 패킷" and "웹캠 어댑터"). The shared
    /// <see cref="UdpFrameReceiver{TFrame}"/> receives on a background thread, stamps t1 and keeps the
    /// newest frame; this class adds only the packet handler (<see cref="WebcamPacket.TryRead"/>) and
    /// converts the newest frame with <see cref="WebcamFrameConverter"/> in <see cref="TryReadLatest"/>
    /// on the main thread. Bad input never throws (invariant 5): malformed packets and packets of
    /// another source ID are dropped, and a gap longer than <see cref="StallTimeout"/> reports
    /// <see cref="MotionSourceStatus.Stalled"/>.
    /// </summary>
    public sealed class WebcamUdpMotionSource : IUdpMotionSource
    {
        /// <summary>Default port of the webcam tracker (same as <c>webcam_stream.DEFAULT_PORT</c>).</summary>
        public const int DefaultPort = 39700;
        public const string DefaultSourceId = "webcam";

        /// <summary>Same as the other UDP adapters: about 7 frames at 30 fps (ARCHITECTURE.md "BVH 어댑터").</summary>
        public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(0.25);

        public string SourceId { get; }

        public TimeSpan StallTimeout => _receiver.StallTimeout;

        /// <summary>Bound UDP port (useful when constructed with port 0), kept after Dispose; 0 only when it could not be opened.</summary>
        public int Port => _receiver.Port;

        /// <summary>
        /// See <see cref="WebcamFrameConverter.Mirror"/>: true (default) moves the avatar's right arm when
        /// the performer raises their right arm. Main thread only; applies from the next frame read.
        /// </summary>
        public bool Mirror
        {
            get => _converter.Mirror;
            set => _converter.Mirror = value;
        }

        readonly UdpFrameReceiver<WebcamFrame> _receiver;
        readonly WebcamFrameConverter _converter = new WebcamFrameConverter();
        readonly byte[] _sourceIdBytes;

        /// <param name="port">UDP port to listen on; 0 picks a free one (see <see cref="Port"/>).
        /// A port that cannot be opened, or one outside 0..65535, leaves the source
        /// <see cref="MotionSourceStatus.Stopped"/> with a warning.</param>
        /// <param name="sourceId">Only packets carrying this source ID are used; others are dropped.</param>
        /// <param name="mirror">Initial <see cref="Mirror"/>.</param>
        /// <param name="address">Address to bind. Defaults to loopback: the tracker runs on the same machine.</param>
        public WebcamUdpMotionSource(int port = DefaultPort, string sourceId = DefaultSourceId, bool mirror = true,
            TimeSpan? stallTimeout = null, IPAddress address = null)
        {
            SourceId = string.IsNullOrEmpty(sourceId) ? DefaultSourceId : sourceId;
            _sourceIdBytes = Encoding.UTF8.GetBytes(SourceId);
            _converter.Mirror = mirror;
            _receiver = new UdpFrameReceiver<WebcamFrame>(SourceId, port, stallTimeout ?? DefaultStallTimeout,
                WebcamPacket.ReceiveBufferSize, HandlePacket, address);
        }

        public MotionSourceStatus Status => _receiver.Status;

        public bool TryReadLatest(MotionFrame destination)
        {
            if (destination == null) return false;
            if (!_receiver.TryTakeLatest(out var frame, out var receiveTime)) return false;
            _converter.Convert(frame, destination);
            destination.SourceId = SourceId;
            destination.ReceiveTime = receiveTime;
            return true;
        }

        // Receive thread. A frame without a person or a face is still a frame: the tracker is running.
        UdpPacketResult HandlePacket(ReadOnlySpan<byte> packet, WebcamFrame back) =>
            WebcamPacket.TryRead(packet, _sourceIdBytes, back) ? UdpPacketResult.UsableFrame : UdpPacketResult.Ignored;

        public void Dispose() => _receiver.Dispose();
    }

    /// <summary>
    /// One webcam stream packet as it came off the wire: MediaPipe values, untouched. A reusable
    /// buffer owned by the receiver. Arrays keep stale values when the packet has no body or face.
    /// </summary>
    public sealed class WebcamFrame
    {
        public uint Sequence;

        /// <summary>t0: wall clock microseconds on the tracker when the camera frame was read.</summary>
        public ulong T0Micros;

        public bool HasBody;
        public bool HasFace;

        /// <summary>The packet carried the body's image points (only with a body, #233).</summary>
        public bool HasImage;

        /// <summary>Camera image width over height (with <see cref="HasImage"/>).</summary>
        public float ImageAspect;

        /// <summary>
        /// Pose Landmarker image coordinates of the same points: x right and y down, each 0 to 1 across the
        /// image's width and height (with <see cref="HasImage"/>).
        /// </summary>
        public readonly Vector2[] ImagePoints = new Vector2[WebcamPacket.BodyLandmarkCount];

        /// <summary>Pose Landmarker world coordinates (meters, origin between the hips, x right, y down, z into the screen).</summary>
        public readonly Vector3[] Landmarks = new Vector3[WebcamPacket.BodyLandmarkCount];

        public readonly float[] Visibility = new float[WebcamPacket.BodyLandmarkCount];
        public readonly float[] Presence = new float[WebcamPacket.BodyLandmarkCount];

        /// <summary>Blend shape values in packet order (<see cref="WebcamPacket.BlendShapeNames"/>).</summary>
        public readonly float[] BlendShapes = new float[WebcamPacket.BlendShapeCount];

        /// <summary>Face transformation matrix, row-major (m00, m01, …, m33), MediaPipe camera space.</summary>
        public readonly float[] FaceMatrix = new float[WebcamPacket.MatrixFloatCount];
    }

    /// <summary>
    /// The webcam stream packet layout (version 2: the image block, #233): little-endian, <c>Tools/webcam_stream.py</c> is the
    /// Python codec and ARCHITECTURE.md "UDP 패킷" the table.
    /// </summary>
    public static class WebcamPacket
    {
        public const byte Version = 2;
        public const byte FlagBody = 0x01;
        public const byte FlagFace = 0x02;

        /// <summary>The image block follows the body's points: aspect, then x, y per point (only with a body).</summary>
        public const byte FlagImage = 0x04;

        public const byte KnownFlags = FlagBody | FlagFace | FlagImage;
        public const int MaxSourceIdBytes = 64;

        public const int BodyLandmarkCount = 33;
        public const int BlendShapeCount = 52;
        public const int MatrixFloatCount = 16;
        public const int LandmarkSize = 20;

        /// <summary>Aspect (float32) and x, y (float32 each) of every body point.</summary>
        public const int ImageBlockSize = 4 + BodyLandmarkCount * 8;

        const int HeadSize = 6; // magic, version, flags
        const int TimingSize = 12; // sequence, t0

        /// <summary>Body, image block and face with a 64-byte source ID: 1285 bytes.</summary>
        public const int MaxPacketSize = HeadSize + 1 + MaxSourceIdBytes + TimingSize
            + 1 + BodyLandmarkCount * LandmarkSize + ImageBlockSize + 1 + (BlendShapeCount + MatrixFloatCount) * 4;

        /// <summary>Larger than any valid packet, so a cut datagram never looks valid.</summary>
        public const int ReceiveBufferSize = 2048;

        /// <summary>
        /// Packet blend shape order: the Face Landmarker blend shape model's output order
        /// (<c>webcam_stream.BLENDSHAPE_NAMES</c>), <c>_neutral</c> first, no <c>tongueOut</c>.
        /// </summary>
        public static readonly string[] BlendShapeNames =
        {
            "_neutral",
            "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
            "cheekPuff", "cheekSquintLeft", "cheekSquintRight",
            "eyeBlinkLeft", "eyeBlinkRight",
            "eyeLookDownLeft", "eyeLookDownRight", "eyeLookInLeft", "eyeLookInRight",
            "eyeLookOutLeft", "eyeLookOutRight", "eyeLookUpLeft", "eyeLookUpRight",
            "eyeSquintLeft", "eyeSquintRight", "eyeWideLeft", "eyeWideRight",
            "jawForward", "jawLeft", "jawOpen", "jawRight",
            "mouthClose", "mouthDimpleLeft", "mouthDimpleRight", "mouthFrownLeft", "mouthFrownRight",
            "mouthFunnel", "mouthLeft", "mouthLowerDownLeft", "mouthLowerDownRight",
            "mouthPressLeft", "mouthPressRight", "mouthPucker", "mouthRight",
            "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
            "mouthSmileLeft", "mouthSmileRight", "mouthStretchLeft", "mouthStretchRight",
            "mouthUpperUpLeft", "mouthUpperUpRight", "noseSneerLeft", "noseSneerRight",
        };

        static readonly byte[] Magic = { (byte)'V', (byte)'L', (byte)'W', (byte)'C' };

        /// <summary>
        /// Reads one packet into <paramref name="frame"/>. Returns false, leaving the frame in an
        /// unspecified state, for a wrong magic or version, unknown flag bits, an image block without a body, a source ID other than
        /// <paramref name="sourceId"/>, counts that do not match the flags, or a length that does not
        /// match exactly. Values are not checked here (the converter filters them). Does not allocate.
        /// </summary>
        public static bool TryRead(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> sourceId, WebcamFrame frame)
        {
            if (frame == null || packet.Length < HeadSize + 1 || packet.Length > MaxPacketSize) return false;
            if (!packet.Slice(0, 4).SequenceEqual(new ReadOnlySpan<byte>(Magic))) return false;
            if (packet[4] != Version) return false;
            var flags = packet[5];
            if ((flags & ~KnownFlags) != 0) return false;
            var pos = HeadSize;
            int idLength = packet[pos++];
            if (idLength == 0 || idLength > MaxSourceIdBytes || pos + idLength > packet.Length) return false;
            if (!packet.Slice(pos, idLength).SequenceEqual(sourceId)) return false;
            pos += idLength;

            var hasBody = (flags & FlagBody) != 0;
            var hasFace = (flags & FlagFace) != 0;
            var hasImage = (flags & FlagImage) != 0;
            if (hasImage && !hasBody) return false;
            var expected = pos + TimingSize + 1 + (hasBody ? BodyLandmarkCount * LandmarkSize : 0)
                + (hasImage ? ImageBlockSize : 0) + 1 + (hasFace ? (BlendShapeCount + MatrixFloatCount) * 4 : 0);
            if (packet.Length != expected) return false;

            frame.Sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(pos, 4));
            frame.T0Micros = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(pos + 4, 8));
            pos += TimingSize;

            if (packet[pos++] != (hasBody ? BodyLandmarkCount : 0)) return false;
            if (hasBody)
            {
                for (var i = 0; i < BodyLandmarkCount; i++, pos += LandmarkSize)
                {
                    frame.Landmarks[i] = new Vector3(Float(packet, pos), Float(packet, pos + 4), Float(packet, pos + 8));
                    frame.Visibility[i] = Float(packet, pos + 12);
                    frame.Presence[i] = Float(packet, pos + 16);
                }
            }
            if (hasImage)
            {
                frame.ImageAspect = Float(packet, pos);
                pos += 4;
                for (var i = 0; i < BodyLandmarkCount; i++, pos += 8)
                    frame.ImagePoints[i] = new Vector2(Float(packet, pos), Float(packet, pos + 4));
            }

            if (packet[pos++] != (hasFace ? BlendShapeCount : 0)) return false;
            if (hasFace)
            {
                for (var i = 0; i < BlendShapeCount; i++, pos += 4) frame.BlendShapes[i] = Float(packet, pos);
                for (var i = 0; i < MatrixFloatCount; i++, pos += 4) frame.FaceMatrix[i] = Float(packet, pos);
            }
            frame.HasBody = hasBody;
            frame.HasFace = hasFace;
            frame.HasImage = hasImage;
            return true;
        }

        static float Float(ReadOnlySpan<byte> packet, int offset) =>
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(packet.Slice(offset, 4)));
    }

    /// <summary>
    /// Converts <see cref="WebcamFrame"/>s into the standard <see cref="MotionFrame"/>: the point → bone
    /// table, MediaPipe to Unity coordinates, the mirror option, confidence and the face slots. All
    /// knowledge of MediaPipe landmarks, blend shape order and camera axes lives in this file
    /// (invariant 2). Main thread only.
    /// <para>
    /// Coordinates (the one place these assumptions live): the performer stands facing the camera,
    /// and the camera image is not flipped, so MediaPipe's <c>left_*</c> points are the performer's own
    /// left (on the screen's right, x &gt; 0). Pose world points are x right, y down, z into the screen;
    /// the face matrix is in camera space, x right, y up, z toward the camera. The avatar's normalized
    /// frame faces +Z with its left at -X and Y up. With <see cref="Mirror"/> on, the performer's left
    /// is the avatar's left: a pose point (x, y, z) becomes (-x, -y, -z) and a face axis (x, y, z)
    /// becomes (-x, y, z). With it off, the avatar is the performer's mirror image: left and right
    /// points and blend shapes swap, and the X sign flips back.
    /// </para>
    /// <para>
    /// Rotations are built from directions between points, so a bone has no twist about its own
    /// axis beyond what the points show: upper and lower arms are the smallest swing from the T-pose
    /// direction (twist 0). The hand continues the forearm's direction and only its roll (from the
    /// index and pinky points) is tracked; it carries the forearm's twist. Lower body and fingers are
    /// not tracked.
    /// </para>
    /// <para>
    /// What the webcam does not measure is only marked (ADR-0005, <see cref="MotionFrame.UntrackedBones"/>):
    /// the cleanup decides how it looks. Which bones those are, and when an arm is out of the frame, is
    /// knowledge of this tracker and stays here.
    /// </para>
    /// </summary>
    public sealed class WebcamFrameConverter
    {
        // ---- MediaPipe pose landmark indices (PoseLandmark) ----
        public const int LeftShoulder = 11, RightShoulder = 12, LeftElbow = 13, RightElbow = 14;
        public const int LeftWrist = 15, RightWrist = 16, LeftPinky = 17, RightPinky = 18;
        public const int LeftIndex = 19, RightIndex = 20, LeftHip = 23, RightHip = 24;

        /// <summary>How a bone's rotation is made.</summary>
        public enum BoneSource
        {
            /// <summary>Spine and Chest: shoulders (and hips when visible) give the torso, split in half.</summary>
            Torso,

            /// <summary>
            /// Swing from the T-pose direction to the direction from point A to point B, twist 0: turned in the image
            /// plane to the image points' direction when the packet has them (#233), depth scaled by <see cref="ArmDepthScale"/>.
            /// </summary>
            Segment,

            /// <summary>
            /// Points along the forearm (the parent's T-pose direction), roll from pinky C to index B; wrist A
            /// counts only for confidence (#229, see <see cref="WebcamFrameConverter.TryHand"/>).
            /// </summary>
            Hand,

            /// <summary>Neck and Head: the face transformation matrix, split in half.</summary>
            Face,
        }

        /// <summary>One row of the point → bone table.</summary>
        public readonly struct BoneEntry
        {
            public readonly HumanBodyBones Bone;

            /// <summary>Bone this one's local rotation is relative to.</summary>
            public readonly HumanBodyBones Parent;

            public readonly BoneSource Source;

            /// <summary>Landmark indices (performer's own side); -1 when unused.</summary>
            public readonly int A, B, C;

            /// <summary>Direction of the bone in the T-pose (Segment, Hand), in the avatar's normalized frame.</summary>
            public readonly Vector3 Rest;

            public BoneEntry(HumanBodyBones bone, HumanBodyBones parent, BoneSource source, int a = -1, int b = -1,
                int c = -1, Vector3 rest = default)
            {
                Bone = bone;
                Parent = parent;
                Source = source;
                A = a;
                B = b;
                C = c;
                Rest = rest;
            }
        }

        /// <summary>
        /// MediaPipe points → humanoid bones, parents first (landmarks on the performer's own side).
        /// Every other bone is identity with confidence 0: Hips, UpperChest, the shoulders and the legs
        /// (upper and lower legs, feet, toes) are also marked untracked (<see cref="AlwaysUntracked"/>);
        /// fingers, eyes and jaw are not.
        /// </summary>
        public static readonly BoneEntry[] BoneMap =
        {
            new BoneEntry(HumanBodyBones.Spine, HumanBodyBones.Hips, BoneSource.Torso, LeftShoulder, RightShoulder),
            new BoneEntry(HumanBodyBones.Chest, HumanBodyBones.Spine, BoneSource.Torso, LeftShoulder, RightShoulder),
            new BoneEntry(HumanBodyBones.LeftUpperArm, HumanBodyBones.Chest, BoneSource.Segment, LeftShoulder, LeftElbow, rest: Vector3.left),
            new BoneEntry(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperArm, BoneSource.Segment, LeftElbow, LeftWrist, rest: Vector3.left),
            new BoneEntry(HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm, BoneSource.Hand, LeftWrist, LeftIndex, LeftPinky, Vector3.left),
            new BoneEntry(HumanBodyBones.RightUpperArm, HumanBodyBones.Chest, BoneSource.Segment, RightShoulder, RightElbow, rest: Vector3.right),
            new BoneEntry(HumanBodyBones.RightLowerArm, HumanBodyBones.RightUpperArm, BoneSource.Segment, RightElbow, RightWrist, rest: Vector3.right),
            new BoneEntry(HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm, BoneSource.Hand, RightWrist, RightIndex, RightPinky, Vector3.right),
            new BoneEntry(HumanBodyBones.Neck, HumanBodyBones.Chest, BoneSource.Face),
            new BoneEntry(HumanBodyBones.Head, HumanBodyBones.Neck, BoneSource.Face),
        };

        /// <summary>
        /// Bones the webcam never measures but a person standing still needs at their rest pose (ADR-0005):
        /// the hips, UpperChest, the shoulders and the legs. Marked untracked in every frame, so the cleanup
        /// shows them at the standby pose. The legs are here because a bone sent with confidence 0 would
        /// be held at the previous input's pose (a crouch or a wide stance) for as long as the webcam runs
        /// (#224); untracked, they stand, eased in by the cleanup's source-switch blend.
        /// </summary>
        public static readonly ulong AlwaysUntracked = BuildAlwaysUntracked();

        static ulong BuildAlwaysUntracked()
        {
            var mask = 0UL;
            foreach (var bone in new[]
                     {
                         HumanBodyBones.Hips, HumanBodyBones.UpperChest, HumanBodyBones.LeftShoulder,
                         HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
                         HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot,
                         HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
                     })
                mask |= MotionFrame.BoneBit(bone);
            return mask;
        }

        /// <summary>Hips points take part in the torso only when both reach this visibility and presence.</summary>
        public const float HipVisibleThreshold = 0.5f;

        /// <summary>
        /// An arm is out of the frame when the smaller presence of its elbow and wrist falls below this,
        /// and back in when it reaches <see cref="ArmInFramePresence"/>. While out, its three bones are
        /// marked untracked. MediaPipe's presence is this tracker's own scale; the numbers happen to match
        /// the cleanup's default confidence threshold and hysteresis (0.5, +0.1).
        /// </summary>
        public const float ArmOutOfFramePresence = 0.5f, ArmInFramePresence = 0.6f;

        /// <summary>
        /// Scale on the depth (camera axis) of each arm segment before its direction is taken (#227). MediaPipe's
        /// world points put raised arms about twice as far out of the image plane as the image allows: in a real
        /// take (hands raised to the face, elbows in the frame) the median ratio of the world tilt's tangent to the
        /// image's was 1.65 to 2.27 per segment, and the forearm leaned 40 to 45 degrees toward the camera instead
        /// of standing up. Half the depth brought the median tilt error from 16.4 to 4.7 degrees (p90 25.1 to 13.2).
        /// By the median 0.4 (6.1) and 0.6 (5.6) did worse; by p90 0.6 did better (12.1) and 0.4 worse (16.6).
        /// An arm straight toward the camera or in the image plane keeps its direction.
        /// </summary>
        public const float ArmDepthScale = 0.5f;

        /// <summary>Gaze angle when the eye look blend shapes are at 1.</summary>
        public const float GazeYawRangeDegrees = 30f, GazePitchRangeDegrees = 20f;

        /// <summary>
        /// Standard slot (<see cref="FaceFrame.BlendShapeNames"/>) → packet index, found by name; -1 when the
        /// packet has no such name. MediaPipe gives the first 51; <c>tongueOut</c> stays 0.
        /// </summary>
        static readonly int[] SlotSameSide = BuildSlots(false);

        /// <summary>Same with Left and Right swapped in the name (mirror image).</summary>
        static readonly int[] SlotSwapped = BuildSlots(true);

        static readonly int EyeLookInLeft = FaceFrame.Slot("eyeLookInLeft"), EyeLookInRight = FaceFrame.Slot("eyeLookInRight");
        static readonly int EyeLookOutLeft = FaceFrame.Slot("eyeLookOutLeft"), EyeLookOutRight = FaceFrame.Slot("eyeLookOutRight");
        static readonly int EyeLookUpLeft = FaceFrame.Slot("eyeLookUpLeft"), EyeLookUpRight = FaceFrame.Slot("eyeLookUpRight");
        static readonly int EyeLookDownLeft = FaceFrame.Slot("eyeLookDownLeft"), EyeLookDownRight = FaceFrame.Slot("eyeLookDownRight");

        static int[] BuildSlots(bool swap)
        {
            var result = new int[FaceFrame.BlendShapeNames.Length];
            for (var s = 0; s < result.Length; s++)
            {
                var name = FaceFrame.BlendShapeNames[s];
                if (swap) name = SwapSide(name);
                result[s] = Array.IndexOf(WebcamPacket.BlendShapeNames, name);
            }
            return result;
        }

        static string SwapSide(string name)
        {
            if (name.EndsWith("Left", StringComparison.Ordinal)) return name.Substring(0, name.Length - 4) + "Right";
            if (name.EndsWith("Right", StringComparison.Ordinal)) return name.Substring(0, name.Length - 5) + "Left";
            return name;
        }

        /// <summary>Landmark index of the same point on the other side of the body.</summary>
        static int OtherSide(int landmark)
        {
            if (landmark >= 1 && landmark <= 6) return landmark <= 3 ? landmark + 3 : landmark - 3;
            if (landmark >= 7) return landmark % 2 == 1 ? landmark + 1 : landmark - 1;
            return landmark;
        }

        /// <summary>
        /// True (default): the performer's right arm moves the avatar's right arm (the same side). False:
        /// the avatar is the performer's mirror image (right arm moves the avatar's left).
        /// </summary>
        public bool Mirror = true;

        // ---- state kept between frames ----

        readonly Quaternion[] _lastLocal = new Quaternion[MotionFrame.BoneCount];
        readonly Quaternion[] _world = new Quaternion[MotionFrame.BoneCount];
        readonly float[] _lastBlendShapes = new float[FaceFrame.BlendShapeCount];

        enum ArmState : byte { Unknown, InFrame, OutOfFrame }

        // Per arm (0 avatar left, 1 avatar right): in or out of the frame.
        readonly ArmState[] _armState = new ArmState[2];

        /// <summary>Arm bones per arm, upper arm first; the avatar's left arm, then its right.</summary>
        static readonly HumanBodyBones[] ArmBones =
        {
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        };

        static readonly Quaternion TorsoRestInverse = Quaternion.Inverse(Basis(Vector3.right, Vector3.up));
        static readonly Quaternion LeftHandRestInverse = Quaternion.Inverse(Basis(Vector3.left, Vector3.forward));
        static readonly Quaternion RightHandRestInverse = Quaternion.Inverse(Basis(Vector3.right, Vector3.forward));

        public WebcamFrameConverter()
        {
            for (var b = 0; b < _lastLocal.Length; b++)
            {
                _lastLocal[b] = Quaternion.identity;
                _world[b] = Quaternion.identity;
            }
        }

        /// <summary>
        /// Fills <paramref name="destination"/> from a frame. Does not allocate or throw. Every humanoid
        /// bone is written.
        /// <list type="bullet">
        /// <item>Mapped bones get the rotation from the table and, as confidence, the smallest
        /// visibility or presence of the points that built them (the face matrix counts as 1).</item>
        /// <item>A mapped bone whose points are missing (no body or no face in the packet), not
        /// finite, or too close to give a direction keeps its last good local rotation with
        /// confidence 0. Its children are computed against that kept rotation.</item>
        /// <item>Other bones are identity with confidence 0. Hips, shoulders, UpperChest and the legs
        /// (<see cref="AlwaysUntracked"/>) are marked untracked; fingers, eyes and jaw are not.</item>
        /// <item>An arm whose elbow or wrist MediaPipe places outside the image (presence below
        /// <see cref="ArmOutOfFramePresence"/>, back at <see cref="ArmInFramePresence"/>) is marked
        /// untracked: its three bones are identity with confidence 0. A packet without a body changes
        /// neither arm's state. An arm in the frame is written exactly as the rules above give it.</item>
        /// <item>The Hips position is marked untracked and is NaN: the webcam gives none.</item>
        /// <item>The face is filled only when the packet has one; non-finite blend shapes keep their
        /// last good value.</item>
        /// <item>Sequence is the packet's, SourceTime (t0) the tracker's wall clock in seconds.</item>
        /// </list>
        /// </summary>
        public void Convert(WebcamFrame frame, MotionFrame destination)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            destination.Sequence = frame.Sequence;
            destination.SourceTime = frame.T0Micros * 1e-6;
            destination.HipsPosition = new Vector3(float.NaN, float.NaN, float.NaN);
            destination.HipsPositionUntracked = true;
            destination.UntrackedBones = AlwaysUntracked;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                destination.BoneRotations[b] = Quaternion.identity;
                destination.BoneConfidence[b] = 0f;
                _world[b] = Quaternion.identity;
            }

            var torsoGood = false;
            var torso = Quaternion.identity;
            var torsoConfidence = 0f;
            if (frame.HasBody) torsoGood = TryTorso(frame, out torso, out torsoConfidence);

            var headGood = false;
            var headWorld = Quaternion.identity;
            if (frame.HasFace) headGood = TryFaceRotation(frame.FaceMatrix, out headWorld);

            for (var e = 0; e < BoneMap.Length; e++)
            {
                var entry = BoneMap[e];
                var bone = (int)entry.Bone;
                var parentWorld = _world[(int)entry.Parent];
                var local = Quaternion.identity;
                var confidence = 0f;
                bool good;
                switch (entry.Source)
                {
                    case BoneSource.Torso:
                        good = torsoGood;
                        if (good)
                        {
                            // Spine takes half the torso rotation, Chest the rest.
                            local = entry.Bone == HumanBodyBones.Spine
                                ? HalfOf(torso)
                                : Normalize(Conjugate(_world[(int)HumanBodyBones.Spine]) * torso);
                            confidence = torsoConfidence;
                        }
                        break;
                    case BoneSource.Segment:
                        good = frame.HasBody && TrySegment(frame, entry, parentWorld, out local, out confidence);
                        break;
                    case BoneSource.Hand:
                        good = frame.HasBody && TryHand(frame, entry, parentWorld, out local, out confidence);
                        break;
                    default: // Face
                        good = headGood;
                        if (good)
                        {
                            // Neck takes half the head's rotation relative to the chest, Head the rest.
                            local = entry.Bone == HumanBodyBones.Neck
                                ? HalfOf(Conjugate(_world[(int)HumanBodyBones.Chest]) * headWorld)
                                : Normalize(Conjugate(_world[(int)HumanBodyBones.Neck]) * headWorld);
                            confidence = 1f;
                        }
                        break;
                }

                if (good && IsFinite(local))
                {
                    _lastLocal[bone] = local;
                }
                else
                {
                    local = _lastLocal[bone];
                    confidence = 0f;
                }
                _world[bone] = Normalize(parentWorld * local);
                destination.BoneRotations[bone] = local;
                destination.BoneConfidence[bone] = Mathf.Clamp01(confidence);
            }

            UpdateArms(frame, destination);
            ConvertFace(frame, headGood, headWorld, destination.Face);
        }

        // ---- arms out of the frame ----

        // An arm out of the frame is most often hanging below a webcam's view, and MediaPipe gives its
        // points a low presence there. Left as occluded, the cleanup would hold it where it was last
        // trusted (often sideways, where it crossed the frame edge) or, never trusted since the start,
        // leave it at the T-pose. Marked untracked, the cleanup relaxes it into the standby pose instead
        // (#218, ADR-0005). Occlusion inside the frame (presence high, visibility low) is not touched: the
        // cleanup still holds it.
        void UpdateArms(WebcamFrame frame, MotionFrame destination)
        {
            for (var side = 0; side < 2; side++)
            {
                if (frame.HasBody)
                {
                    var presence = Math.Min(frame.Presence[Point(side == 0 ? LeftElbow : RightElbow)],
                        frame.Presence[Point(side == 0 ? LeftWrist : RightWrist)]);
                    if (IsFinite(presence))
                    {
                        var needed = _armState[side] == ArmState.OutOfFrame ? ArmInFramePresence : ArmOutOfFramePresence;
                        _armState[side] = presence >= needed ? ArmState.InFrame : ArmState.OutOfFrame;
                    }
                }
                if (_armState[side] != ArmState.OutOfFrame) continue;
                for (var k = 0; k < 3; k++) destination.SetUntracked(ArmBones[side * 3 + k]);
            }
        }

        // ---- body ----

        int Point(int landmark) => Mirror ? landmark : OtherSide(landmark);

        /// <summary>A pose world point in the avatar's normalized frame (see the class summary).</summary>
        Vector3 ToAvatar(Vector3 p) => new Vector3(Mirror ? -p.x : p.x, -p.y, -p.z);

        bool TryPoint(WebcamFrame frame, int landmark, out Vector3 point, ref float confidence)
        {
            var i = Point(landmark);
            point = ToAvatar(frame.Landmarks[i]);
            var v = frame.Visibility[i];
            var p = frame.Presence[i];
            if (!IsFinite(point) || !IsFinite(v) || !IsFinite(p)) return false;
            confidence = Math.Min(confidence, Math.Min(v, p));
            return true;
        }

        /// <summary>
        /// Torso world rotation: the shoulder line (right minus left) is exact; when the hips are visible the
        /// hips → shoulders line gives the lean, otherwise the smallest swing from the T-pose shoulder line.
        /// </summary>
        bool TryTorso(WebcamFrame frame, out Quaternion torso, out float confidence)
        {
            torso = Quaternion.identity;
            confidence = 1f;
            if (!TryPoint(frame, LeftShoulder, out var ls, ref confidence)) return false;
            if (!TryPoint(frame, RightShoulder, out var rs, ref confidence)) return false;
            var across = rs - ls;

            var hipConfidence = 1f;
            if (TryPoint(frame, LeftHip, out var lh, ref hipConfidence) &&
                TryPoint(frame, RightHip, out var rh, ref hipConfidence) &&
                hipConfidence >= HipVisibleThreshold &&
                TryBasis(across, (ls + rs) * 0.5f - (lh + rh) * 0.5f, out var basis))
            {
                torso = Normalize(basis * TorsoRestInverse);
                confidence = Math.Min(confidence, hipConfidence);
                return true;
            }
            return TrySwing(Vector3.right, across, out torso);
        }

        bool TrySegment(WebcamFrame frame, BoneEntry entry, Quaternion parentWorld, out Quaternion local, out float confidence)
        {
            local = Quaternion.identity;
            confidence = 1f;
            if (!TryPoint(frame, entry.A, out var a, ref confidence)) return false;
            if (!TryPoint(frame, entry.B, out var b, ref confidence)) return false;
            // Every Segment bone is an arm. In camera space, before the parent's rotation: its direction in the image
            // plane comes from the image points when there are some (#233), and its exaggerated depth is halved (#227).
            var d = b - a;
            if (frame.HasImage && TryImageDirection(frame, entry.A, entry.B, out var inPlane))
            {
                var planar = Mathf.Sqrt(d.x * d.x + d.y * d.y);
                d.x = inPlane.x * planar;
                d.y = inPlane.y * planar;
            }
            d.z *= ArmDepthScale;
            return TrySwing(entry.Rest, Conjugate(parentWorld) * d, out local);
        }

        /// <summary>
        /// Unit direction from point A to point B in the image plane, in the avatar's normalized frame (x, y; see the
        /// class summary), from the image points with the image's aspect. False when a point or the aspect is not
        /// finite or the points are too close to give a direction: the world points' own direction is used then.
        /// <para>
        /// MediaPipe's world points turn the arms in the image plane away from where the image shows them (#233). In a
        /// real take (hands raised beside the face, palms to the camera, elbows out) the right forearm's world direction
        /// leaned 21.2 degrees further in than the image's (median, p90 27.6) and both left segments 8.9 (p90 10.8 and
        /// 11.4); in the #231 take the segments differed by 2.6 to 11.9. With the world directions the avatars' right
        /// wrists came to their collars while the person's was beside the chin. The image points are the model's own
        /// 2D fit to the picture, which the world points are not held to. Their length in the image plane is left to the
        /// world points and <see cref="ArmDepthScale"/>, which only the image's foreshortening could tell apart.
        /// </para>
        /// </summary>
        bool TryImageDirection(WebcamFrame frame, int a, int b, out Vector2 direction)
        {
            direction = Vector2.zero;
            var aspect = frame.ImageAspect;
            var pa = frame.ImagePoints[Point(a)];
            var pb = frame.ImagePoints[Point(b)];
            if (!(aspect > 0f) || !IsFinite(aspect) || !IsFinite(pa.x) || !IsFinite(pa.y) || !IsFinite(pb.x) ||
                !IsFinite(pb.y)) return false;
            // Image x right, y down, x in widths: as a pose point (x, y) of the same camera, then into the avatar's frame.
            var x = (pb.x - pa.x) * aspect;
            var y = pb.y - pa.y;
            var avatar = new Vector2(Mirror ? -x : x, -y);
            var length = avatar.magnitude;
            if (!(length > ImageMinLength) || !IsFinite(length)) return false;
            direction = avatar / length;
            return true;
        }

        /// <summary>
        /// The hand's world rotation points along the forearm (<paramref name="parentWorld"/> applied to the
        /// T-pose direction) and is rolled so its index side faces the index point (#229). Its bend at the wrist
        /// is not taken from the points: MediaPipe's world index and pinky points bend it the wrong way. In a real
        /// take (#229: hands raised beside the face, palms to the camera, fingers up) the image showed the hand
        /// 14 to 21 degrees from vertical, leaning in, while the world points leaned it 49 to 58 degrees in (median
        /// in-plane error 32.3 degrees, p90 45.3), so with the avatars' narrow shoulders the fingers met at the chin.
        /// Following the forearm brought the error to 19.2 (p90 24.0) there and from 16.2 to 7.9 (p90 29.9 to 16.9)
        /// on the #227 take; half the bend did worse on both (25.4 and 11.9). The wrist point still counts for
        /// confidence: a hand whose wrist is not seen is not trusted.
        /// </summary>
        bool TryHand(WebcamFrame frame, BoneEntry entry, Quaternion parentWorld, out Quaternion local, out float confidence)
        {
            local = Quaternion.identity;
            confidence = 1f;
            if (!TryPoint(frame, entry.A, out _, ref confidence)) return false;
            if (!TryPoint(frame, entry.B, out var index, ref confidence)) return false;
            if (!TryPoint(frame, entry.C, out var pinky, ref confidence)) return false;
            if (!TryBasis(parentWorld * entry.Rest, index - pinky, out var basis)) return false;
            var restInverse = entry.Rest.x < 0f ? LeftHandRestInverse : RightHandRestInverse;
            local = Normalize(Conjugate(parentWorld) * basis * restInverse);
            return true;
        }

        // ---- face ----

        /// <summary>Head world rotation from the face matrix's Y and Z axes (rotation only; scale and translation are ignored).</summary>
        bool TryFaceRotation(float[] m, out Quaternion head)
        {
            var sign = Mirror ? -1f : 1f;
            var up = new Vector3(sign * m[1], m[5], m[9]);
            var forward = new Vector3(sign * m[2], m[6], m[10]);
            if (!IsFinite(up) || !IsFinite(forward)) { head = Quaternion.identity; return false; }
            return TryBasis(forward, up, out head);
        }

        void ConvertFace(WebcamFrame frame, bool headGood, Quaternion headWorld, FaceFrame face)
        {
            if (!frame.HasFace)
            {
                face.Clear();
                return;
            }
            var slots = Mirror ? SlotSameSide : SlotSwapped;
            for (var s = 0; s < FaceFrame.BlendShapeCount; s++)
            {
                var p = slots[s];
                if (p < 0)
                {
                    _lastBlendShapes[s] = 0f;
                }
                else
                {
                    var v = frame.BlendShapes[p];
                    if (IsFinite(v)) _lastBlendShapes[s] = Mathf.Clamp01(v);
                }
                face.BlendShapes[s] = _lastBlendShapes[s];
            }
            face.HasData = true;
            face.HeadRotation = headGood ? headWorld : _world[(int)HumanBodyBones.Head];
            face.Gaze = GazeFrom(face.BlendShapes);
        }

        /// <summary>
        /// Gaze in head space from the eye look blend shapes (avatar sides): the two eyes averaged,
        /// 1 = <see cref="GazeYawRangeDegrees"/> sideways or <see cref="GazePitchRangeDegrees"/> up or down.
        /// </summary>
        public static Vector3 GazeFrom(float[] blendShapes)
        {
            // Toward the avatar's left: the left eye looks out, the right eye looks in.
            var left = 0.5f * (blendShapes[EyeLookOutLeft] - blendShapes[EyeLookInLeft]
                + blendShapes[EyeLookInRight] - blendShapes[EyeLookOutRight]);
            var up = 0.5f * (blendShapes[EyeLookUpLeft] - blendShapes[EyeLookDownLeft]
                + blendShapes[EyeLookUpRight] - blendShapes[EyeLookDownRight]);
            var yaw = left * GazeYawRangeDegrees * Mathf.Deg2Rad;
            var pitch = up * GazePitchRangeDegrees * Mathf.Deg2Rad;
            var cp = Mathf.Cos(pitch);
            return new Vector3(-Mathf.Sin(yaw) * cp, Mathf.Sin(pitch), Mathf.Cos(yaw) * cp);
        }

        // ---- math (pure, no engine calls that log) ----

        const float MinLength = 1e-4f;

        // 이미지 높이의 1/1000(720 픽셀 영상의 1픽셀 안팎)보다 짧은 마디는 방향을 주지 않는다.
        const float ImageMinLength = 1e-3f;

        /// <summary>The rotation taking +Z to <paramref name="forward"/> and +Y to <paramref name="up"/> made perpendicular.</summary>
        static bool TryBasis(Vector3 forward, Vector3 up, out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (!IsFinite(forward) || !IsFinite(up)) return false;
            var fl = forward.magnitude;
            var ul = up.magnitude;
            if (fl < MinLength || ul < MinLength) return false;
            var z = forward / fl;
            var x = Vector3.Cross(up / ul, z);
            var xl = x.magnitude;
            if (xl < 1e-3f) return false; // parallel
            x /= xl;
            rotation = FromBasis(x, Vector3.Cross(z, x), z);
            return IsFinite(rotation);
        }

        static Quaternion Basis(Vector3 forward, Vector3 up) => TryBasis(forward, up, out var r) ? r : Quaternion.identity;

        /// <summary>Smallest rotation taking <paramref name="from"/> to <paramref name="to"/>.</summary>
        static bool TrySwing(Vector3 from, Vector3 to, out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (!IsFinite(to)) return false;
            var tl = to.magnitude;
            if (tl < MinLength) return false;
            var f = from.normalized;
            var t = to / tl;
            var dot = Vector3.Dot(f, t);
            if (dot < -0.999999f)
            {
                var axis = Vector3.Cross(f, Vector3.forward);
                if (axis.sqrMagnitude < 1e-6f) axis = Vector3.Cross(f, Vector3.up);
                axis.Normalize();
                rotation = new Quaternion(axis.x, axis.y, axis.z, 0f);
                return true;
            }
            var c = Vector3.Cross(f, t);
            rotation = Normalize(new Quaternion(c.x, c.y, c.z, 1f + dot));
            return IsFinite(rotation);
        }

        /// <summary>Rotation matrix with columns x, y, z → quaternion.</summary>
        static Quaternion FromBasis(Vector3 x, Vector3 y, Vector3 z)
        {
            float m00 = x.x, m10 = x.y, m20 = x.z;
            float m01 = y.x, m11 = y.y, m21 = y.z;
            float m02 = z.x, m12 = z.y, m22 = z.z;
            var trace = m00 + m11 + m22;
            Quaternion q;
            if (trace > 0f)
            {
                var s = Mathf.Sqrt(trace + 1f) * 2f;
                q = new Quaternion((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
            }
            else if (m00 > m11 && m00 > m22)
            {
                var s = Mathf.Sqrt(1f + m00 - m11 - m22) * 2f;
                q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
            }
            else if (m11 > m22)
            {
                var s = Mathf.Sqrt(1f + m11 - m00 - m22) * 2f;
                q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
            }
            else
            {
                var s = Mathf.Sqrt(1f + m22 - m00 - m11) * 2f;
                q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
            }
            return Normalize(q);
        }

        /// <summary>Half of a rotation (same axis, half the angle).</summary>
        static Quaternion HalfOf(Quaternion q)
        {
            if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            return Normalize(new Quaternion(q.x, q.y, q.z, q.w + 1f));
        }
    }
}
