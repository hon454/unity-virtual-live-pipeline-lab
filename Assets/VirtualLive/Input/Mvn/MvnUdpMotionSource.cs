using System;
using System.Buffers.Binary;
using System.Net;
using UnityEngine;
using VirtualLive.Input.Udp;

namespace VirtualLive.Input.Mvn
{
    /// <summary>
    /// <see cref="IMotionSource"/> for MVN real-time stream pose datagrams, message 02 (quaternions),
    /// as sent by <c>Tools/mvn_udp_sender.py</c> (ARCHITECTURE.md "MVN 어댑터"). The shared
    /// <see cref="UdpFrameReceiver{TFrame}"/> receives on a background thread, stamps t1 and keeps the
    /// newest frame; this class adds only the datagram handler (<see cref="MvnDatagram.TryRead"/>) and
    /// converts the newest frame with <see cref="MvnFrameConverter"/> in <see cref="TryReadLatest"/>
    /// on the main thread. Bad input never throws (invariant 5): other messages, split datagrams,
    /// other characters and malformed datagrams are dropped, and a gap longer than
    /// <see cref="StallTimeout"/> reports <see cref="MotionSourceStatus.Stalled"/>.
    /// </summary>
    public sealed class MvnUdpMotionSource : IMotionSource
    {
        /// <summary>Default port of the MVN real-time stream.</summary>
        public const int DefaultPort = 9763;
        public const string DefaultSourceId = "mvn-recorded";

        /// <summary>Same as the BVH adapter: about 7 frames at 30 fps (see ARCHITECTURE.md "BVH 어댑터").</summary>
        public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(0.25);

        public string SourceId { get; }

        /// <summary>Only datagrams of this character are used; others are dropped.</summary>
        public byte CharacterId { get; }

        public TimeSpan StallTimeout => _receiver.StallTimeout;

        /// <summary>Bound UDP port (useful when constructed with port 0), or 0 when stopped.</summary>
        public int Port => _receiver.Port;

        readonly UdpFrameReceiver<MvnFrame> _receiver;
        readonly MvnFrameConverter _converter = new MvnFrameConverter();

        /// <param name="port">UDP port to listen on; 0 picks a free one (see <see cref="Port"/>).
        /// A port that cannot be opened, or one outside 0..65535, leaves the source
        /// <see cref="MotionSourceStatus.Stopped"/> with a warning.</param>
        /// <param name="characterId">Character whose datagrams are used.</param>
        /// <param name="address">Address to bind. Defaults to loopback: the sender runs on the same machine.</param>
        public MvnUdpMotionSource(int port = DefaultPort, string sourceId = DefaultSourceId, byte characterId = 0,
            TimeSpan? stallTimeout = null, IPAddress address = null)
        {
            SourceId = string.IsNullOrEmpty(sourceId) ? DefaultSourceId : sourceId;
            CharacterId = characterId;
            _receiver = new UdpFrameReceiver<MvnFrame>(SourceId, port, stallTimeout ?? DefaultStallTimeout,
                MvnDatagram.MaxDatagramSize, HandleDatagram, address);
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

        // Receive thread.
        UdpPacketResult HandleDatagram(ReadOnlySpan<byte> datagram, MvnFrame back) =>
            MvnDatagram.TryRead(datagram, CharacterId, back) ? UdpPacketResult.UsableFrame : UdpPacketResult.Ignored;

        public void Dispose() => _receiver.Dispose();
    }

    /// <summary>
    /// One MVN pose sample as it came off the wire: body segments in MVN coordinates (right-handed,
    /// Z up, centimeters, global orientations that are identity in T-pose). Indexed by segment
    /// number (segment ID - 1). A reusable buffer owned by the receiver.
    /// </summary>
    public sealed class MvnFrame
    {
        public uint SampleCounter;
        public uint TimeMs;

        /// <summary>False for a segment the datagram did not carry (for example an occluded one).</summary>
        public readonly bool[] Present = new bool[MvnDatagram.BodySegmentCount];

        /// <summary>Segment origin, MVN (x, y, z) in cm.</summary>
        public readonly Vector3[] Positions = new Vector3[MvnDatagram.BodySegmentCount];

        /// <summary>Global orientation as read: x, y, z = i, j, k and w = re, still in MVN axes.</summary>
        public readonly Quaternion[] Orientations = new Quaternion[MvnDatagram.BodySegmentCount];
    }

    /// <summary>
    /// The MVN real-time stream datagram layout this adapter reads: big-endian, a 24-byte header and
    /// 32 bytes per segment (<c>Tools/mvn_stream.py</c> has the spec summary with page numbers).
    /// </summary>
    public static class MvnDatagram
    {
        public const int HeaderSize = 24;
        public const int SegmentSize = 32;
        public const int BodySegmentCount = 23;

        /// <summary>Datagram counter of a sample that fits in one datagram: the "last datagram" bit, index 0.</summary>
        public const byte SingleDatagram = 0x80;

        /// <summary>Header plus 255 items, the most the item count can say.</summary>
        public const int MaxDatagramSize = HeaderSize + 255 * SegmentSize;

        static readonly byte[] MessageId = { (byte)'M', (byte)'X', (byte)'T', (byte)'P', (byte)'0', (byte)'2' };

        /// <summary>
        /// Reads a message 02 datagram of <paramref name="characterId"/> into <paramref name="frame"/>.
        /// Returns false, leaving the frame in an unspecified state, for another message type, a sample
        /// split over several datagrams, another character, an item count or payload size that does not
        /// match the length, or a segment ID outside the 23 body segments. Does not allocate.
        /// </summary>
        public static bool TryRead(ReadOnlySpan<byte> datagram, byte characterId, MvnFrame frame)
        {
            if (frame == null || datagram.Length < HeaderSize) return false;
            if (!datagram.Slice(0, 6).SequenceEqual(new ReadOnlySpan<byte>(MessageId))) return false;
            if (datagram[10] != SingleDatagram) return false;
            if (datagram[16] != characterId) return false;
            int items = datagram[11];
            int payload = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(22, 2));
            if (payload != datagram.Length - HeaderSize || payload != items * SegmentSize) return false;

            frame.SampleCounter = BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(6, 4));
            frame.TimeMs = BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(12, 4));
            Array.Clear(frame.Present, 0, BodySegmentCount);
            for (var k = 0; k < items; k++)
            {
                var item = datagram.Slice(HeaderSize + k * SegmentSize, SegmentSize);
                var segment = BinaryPrimitives.ReadInt32BigEndian(item) - 1;
                if (segment < 0 || segment >= BodySegmentCount) return false;
                frame.Present[segment] = true;
                frame.Positions[segment] = new Vector3(Float(item, 4), Float(item, 8), Float(item, 12));
                // (re, i, j, k) on the wire
                frame.Orientations[segment] = new Quaternion(Float(item, 20), Float(item, 24), Float(item, 28), Float(item, 16));
            }
            return true;
        }

        static float Float(ReadOnlySpan<byte> item, int offset) =>
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(item.Slice(offset, 4)));
    }

    /// <summary>
    /// Converts <see cref="MvnFrame"/>s into the standard <see cref="MotionFrame"/>: segment mapping,
    /// MVN to Unity coordinates, and global orientation to normalized local rotation. All knowledge of
    /// MVN segments lives in this file (invariant 2). Main thread only.
    /// <para>
    /// Coordinates: MVN is right-handed, Z up, centimeters; the identity pose faces +X with the left at
    /// +Y (the sender's assumption). Unity is left-handed, Y up, meters, facing +Z with the left at -X.
    /// Positions become (-y, z, x) / 100. The axis change is a reflection, so an orientation
    /// (re, i, j, k) becomes (x, y, z, w) = (j, -k, -i, re).
    /// </para>
    /// <para>
    /// Normalization: MVN orientations are global and identity in T-pose, so after the axis change they
    /// already are normalized world rotations. Each bone's local rotation is relative to the
    /// normalized world rotation of its nearest mapped ancestor segment.
    /// </para>
    /// </summary>
    public sealed class MvnFrameConverter
    {
        /// <summary>One row of the mapping table.</summary>
        public readonly struct SegmentEntry
        {
            /// <summary>Segment name in the spec's table (segment ID = index + 1).</summary>
            public readonly string Segment;

            /// <summary>Index of the parent segment in the MVN body, or -1.</summary>
            public readonly int Parent;

            /// <summary>Humanoid bone, or null for a segment that is not mapped.</summary>
            public readonly HumanBodyBones? Bone;

            public SegmentEntry(string segment, int parent, HumanBodyBones? bone)
            {
                Segment = segment;
                Parent = parent;
                Bone = bone;
            }
        }

        /// <summary>
        /// MVN body segment → <see cref="HumanBodyBones"/>, in segment number order, with the MVN body
        /// hierarchy. L3 and T8 carry Spine and Chest, the same body parts as the BVH clips' Spine and
        /// Chest joints (the sender's table, inverted). L5 and T12 are not mapped: their rotation is
        /// absorbed because Spine is relative to Pelvis and Chest to L3. Bones without a segment
        /// (UpperChest, fingers, eyes, jaw) get identity and confidence 0.
        /// </summary>
        public static readonly SegmentEntry[] SegmentMap =
        {
            new SegmentEntry("Pelvis", -1, HumanBodyBones.Hips),
            new SegmentEntry("L5", 0, null),
            new SegmentEntry("L3", 1, HumanBodyBones.Spine),
            new SegmentEntry("T12", 2, null),
            new SegmentEntry("T8", 3, HumanBodyBones.Chest),
            new SegmentEntry("Neck", 4, HumanBodyBones.Neck),
            new SegmentEntry("Head", 5, HumanBodyBones.Head),

            new SegmentEntry("RightShoulder", 4, HumanBodyBones.RightShoulder),
            new SegmentEntry("RightUpperArm", 7, HumanBodyBones.RightUpperArm),
            new SegmentEntry("RightForeArm", 8, HumanBodyBones.RightLowerArm),
            new SegmentEntry("RightHand", 9, HumanBodyBones.RightHand),

            new SegmentEntry("LeftShoulder", 4, HumanBodyBones.LeftShoulder),
            new SegmentEntry("LeftUpperArm", 11, HumanBodyBones.LeftUpperArm),
            new SegmentEntry("LeftForeArm", 12, HumanBodyBones.LeftLowerArm),
            new SegmentEntry("LeftHand", 13, HumanBodyBones.LeftHand),

            new SegmentEntry("RightUpperLeg", 0, HumanBodyBones.RightUpperLeg),
            new SegmentEntry("RightLowerLeg", 15, HumanBodyBones.RightLowerLeg),
            new SegmentEntry("RightFoot", 16, HumanBodyBones.RightFoot),
            new SegmentEntry("RightToe", 17, HumanBodyBones.RightToes),

            new SegmentEntry("LeftUpperLeg", 0, HumanBodyBones.LeftUpperLeg),
            new SegmentEntry("LeftLowerLeg", 19, HumanBodyBones.LeftLowerLeg),
            new SegmentEntry("LeftFoot", 20, HumanBodyBones.LeftFoot),
            new SegmentEntry("LeftToe", 21, HumanBodyBones.LeftToes),
        };

        /// <summary>Pelvis: its position is the Hips position.</summary>
        public const int PelvisSegment = 0;

        static readonly int[] MappedParent = BuildMappedParents();

        static int[] BuildMappedParents()
        {
            var result = new int[SegmentMap.Length];
            for (var s = 0; s < SegmentMap.Length; s++)
            {
                var p = SegmentMap[s].Parent;
                while (p >= 0 && !SegmentMap[p].Bone.HasValue) p = SegmentMap[p].Parent;
                result[s] = p;
            }
            return result;
        }

        // ---- coordinate conversion ----

        /// <summary>MVN orientation (read as x, y, z = i, j, k and w = re) → Unity rotation.</summary>
        public static Quaternion ToUnity(Quaternion q) => new Quaternion(q.y, -q.z, -q.x, q.w);

        /// <summary>MVN position in cm → Unity position in meters.</summary>
        public static Vector3 ToUnityMeters(Vector3 p) => new Vector3(-p.y, p.z, p.x) * 0.01f;

        // ---- state kept between frames ----

        readonly Quaternion[] _lastLocal = new Quaternion[MvnDatagram.BodySegmentCount];
        readonly Quaternion[] _normalizedWorld = new Quaternion[MvnDatagram.BodySegmentCount];
        Vector3 _lastHips;

        public MvnFrameConverter()
        {
            for (var s = 0; s < _lastLocal.Length; s++) _lastLocal[s] = Quaternion.identity;
        }

        /// <summary>
        /// Fills <paramref name="destination"/> from a frame. Does not allocate. Every humanoid bone is
        /// written: bones without a segment get identity and confidence 0.
        /// <list type="bullet">
        /// <item>A segment missing from the datagram, or whose quaternion is NaN, infinite or (near)
        /// zero, keeps its bone's last good local rotation with confidence 0 for this frame. Its
        /// children are computed against that kept rotation, so they keep their data.</item>
        /// <item>The Pelvis position is the Hips position. A missing Pelvis (occluded Hips) or a
        /// non-finite position keeps the last Hips position.</item>
        /// <item>Sequence is the sample counter, SourceTime (t0) the datagram time in seconds.</item>
        /// </list>
        /// </summary>
        public void Convert(MvnFrame frame, MotionFrame destination)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            destination.Sequence = frame.SampleCounter;
            destination.SourceTime = frame.TimeMs * 1e-3;
            destination.Face.Clear();
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                destination.BoneRotations[b] = Quaternion.identity;
                destination.BoneConfidence[b] = 0f;
            }

            for (var s = 0; s < SegmentMap.Length; s++)
            {
                var bone = SegmentMap[s].Bone;
                if (!bone.HasValue) continue;
                var mp = MappedParent[s];
                var parentWorld = mp >= 0 ? _normalizedWorld[mp] : Quaternion.identity;

                Quaternion local;
                var world = Quaternion.identity;
                var good = frame.Present[s] && TryNormalize(ToUnity(frame.Orientations[s]), out world);
                if (good)
                {
                    _normalizedWorld[s] = world;
                    local = Normalize(Conjugate(parentWorld) * world);
                    _lastLocal[s] = local;
                }
                else
                {
                    local = _lastLocal[s];
                    _normalizedWorld[s] = parentWorld * local;
                }
                destination.SetBone(bone.Value, local, good ? 1f : 0f);
            }

            if (frame.Present[PelvisSegment] && IsFinite(frame.Positions[PelvisSegment]))
                _lastHips = ToUnityMeters(frame.Positions[PelvisSegment]);
            destination.HipsPosition = _lastHips;
        }

        // ---- quaternion helpers (pure math, no engine calls) ----

        static bool TryNormalize(Quaternion q, out Quaternion result)
        {
            result = Quaternion.identity;
            var sq = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (double.IsNaN(sq) || double.IsInfinity(sq) || sq < 1e-8) return false;
            var inv = (float)(1.0 / Math.Sqrt(sq));
            result = new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
            return true;
        }

        static Quaternion Normalize(Quaternion q) => TryNormalize(q, out var r) ? r : Quaternion.identity;

        static Quaternion Conjugate(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }
}
