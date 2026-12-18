using System;
using System.Buffers.Binary;
using System.Text;
using UnityEngine;
using VirtualLive.Input;
using static VirtualLive.Input.MotionMath;

namespace VirtualLive.Network
{
    /// <summary>
    /// Packs a cleaned-up <see cref="MotionFrame"/> into the pose packet the motion operator sends
    /// to remote role clients, and unpacks it again (ADR-0004, ARCHITECTURE.md "포즈 패킷").
    /// Pure C#: no Photon Fusion reference, so it compiles and is tested without the SDK.
    /// Layout is little-endian. Rotations use smallest-three in 32 bits, blend shapes and confidence
    /// 8 bits, hips position 16-bit fixed point. Both directions run on caller-owned spans without
    /// allocating; the reader allocates a string only when the source ID changes. Malformed bytes
    /// are rejected with false, never an exception (invariant 5).
    /// </summary>
    public static class PosePacketCodec
    {
        public const byte Version = 1;

        /// <summary>Source IDs are printable ASCII (0x20..0x7E), 0 to this many bytes.</summary>
        public const int MaxSourceIdLength = 16;

        /// <summary>Hips position unit: one step of the int16 fields is one millimeter.</summary>
        public const float HipsUnitMeters = 0.001f;

        /// <summary>Hips position range per axis: ±32.767 m. Values beyond are clamped.</summary>
        public const float HipsRangeMeters = short.MaxValue * HipsUnitMeters;

        public const byte FlagFilled = 0x01;
        public const byte FlagFace = 0x02;
        const byte KnownFlags = FlagFilled | FlagFace;

        const int MagicSize = 4;
        const int PrefixSize = MagicSize + 1 + 1 + 1 + 1;        // magic, version, flags, status, id length
        const int BoneMaskSize = (MotionFrame.BoneCount + 7) / 8; // 55 bones -> 7 bytes
        const int FixedAfterIdSize = 4 + 8 + 8 + 3 * 2 + BoneMaskSize; // sequence, t0, t1, hips, mask
        const int BoneSize = 4 + 1;                               // smallest-three + confidence
        const int FaceSize = FaceFrame.BlendShapeCount + 4 + 2 + 2; // shapes, head, gaze yaw, gaze pitch

        /// <summary>Bytes before the bones when the source ID is empty.</summary>
        public const int HeaderSize = PrefixSize + FixedAfterIdSize;

        /// <summary>
        /// Largest possible packet: 16-byte source ID, all 55 bones, face. 392 bytes, under the
        /// 512-byte RPC payload limit of Photon Fusion 2.1.4 (<c>RpcAttribute.MaxPayloadSize</c>).
        /// </summary>
        public const int MaxPacketSize = HeaderSize + MaxSourceIdLength + MotionFrame.BoneCount * BoneSize + FaceSize;

        // "VLPP". A span over constant data: no static field, no allocation.
        static ReadOnlySpan<byte> Magic => new byte[] { 0x56, 0x4C, 0x50, 0x50 };

        // Smallest-three: the three smaller components of a unit quaternion lie in ±1/√2.
        const float ComponentRange = 0.70710678f;
        const int ComponentBits = 10;
        const int ComponentMax = (1 << ComponentBits) - 1;
        // Symmetric grid -511..511 stored as 0..1022, so 0 (identity's small components) is exact.
        const int ComponentHalf = 511;

        const float GazeYawRange = Mathf.PI;
        const float GazePitchRange = Mathf.PI / 2f;

        /// <summary>
        /// What <see cref="TryWrite"/> sends for a hips position that is not finite: the origin at
        /// <see cref="MotionFrame.StandingHipsHeight"/>, so the receiving avatars stand (ADR-0005, PR #268).
        /// </summary>
        public static readonly Vector3 MissingHipsPosition = new Vector3(0f, MotionFrame.StandingHipsHeight, 0f);

        /// <summary>Returns the exact packet size for this frame, or -1 if its source ID cannot be sent.</summary>
        public static int GetPacketSize(MotionFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (!IsValidSourceId(frame.SourceId)) return -1;
            var bones = 0;
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                if (IsSent(frame.BoneConfidence[i], frame.BoneRotations[i])) bones++;
            return HeaderSize + frame.SourceId.Length + bones * BoneSize + (frame.Face.HasData ? FaceSize : 0);
        }

        // ---- write ----

        /// <summary>
        /// Writes <paramref name="frame"/> as one pose packet. <paramref name="sequence"/> is the
        /// operator's send counter (the frame's own <see cref="MotionFrame.Sequence"/> belongs to the
        /// input and is not sent); <paramref name="status"/> is the operator's input source state.
        /// Returns false, writing nothing useful, when the buffer is too small, the source ID is not
        /// short printable ASCII, or the status is not a defined value. Never allocates.
        /// </summary>
        public static bool TryWrite(MotionFrame frame, uint sequence, MotionSourceStatus status,
            Span<byte> buffer, out int length)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            length = 0;
            if ((uint)status > (uint)MotionSourceStatus.Stopped) return false;
            var size = GetPacketSize(frame);
            if (size < 0 || size > buffer.Length) return false;

            var id = frame.SourceId;
            Magic.CopyTo(buffer);
            buffer[4] = Version;
            buffer[5] = (byte)((frame.IsFilled ? FlagFilled : 0) | (frame.Face.HasData ? FlagFace : 0));
            buffer[6] = (byte)status;
            buffer[7] = (byte)id.Length;
            var p = PrefixSize;
            for (var i = 0; i < id.Length; i++) buffer[p++] = (byte)id[i];

            BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(p), sequence); p += 4;
            BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(p), SecondsToMicros(frame.SourceTime)); p += 8;
            BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(p), SecondsToMicros(frame.ReceiveTime)); p += 8;
            // 엉덩이 위치가 없으면(유한하지 않으면, 예: 클린업을 끈 웹캠 입력, ADR-0005) 원점의 선 높이로 쓴다. 0으로 쓰면
            // 받는 쪽 아바타가 바닥으로 내려앉는다. 형식은 버전 1 그대로다.
            var hips = frame.HipsPosition;
            if (!(IsFinite(hips.x) && IsFinite(hips.y) && IsFinite(hips.z))) hips = MissingHipsPosition;
            BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(p), EncodeHips(hips.x)); p += 2;
            BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(p), EncodeHips(hips.y)); p += 2;
            BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(p), EncodeHips(hips.z)); p += 2;

            var mask = buffer.Slice(p, BoneMaskSize);
            mask.Clear();
            p += BoneMaskSize;
            for (var i = 0; i < MotionFrame.BoneCount; i++)
            {
                var confidence = frame.BoneConfidence[i];
                if (!IsSent(confidence, frame.BoneRotations[i])) continue;
                mask[i >> 3] |= (byte)(1 << (i & 7));
                TryEncodeRotation(frame.BoneRotations[i], out var packed);
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(p), packed); p += 4;
                buffer[p++] = EncodeSentConfidence(confidence);
            }

            if (frame.Face.HasData)
            {
                var face = frame.Face;
                for (var i = 0; i < FaceFrame.BlendShapeCount; i++) buffer[p++] = EncodeUnit(face.BlendShapes[i]);
                if (!TryEncodeRotation(face.HeadRotation, out var head)) TryEncodeRotation(Quaternion.identity, out head);
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(p), head); p += 4;
                EncodeGaze(face.Gaze, out var yaw, out var pitch);
                BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(p), yaw); p += 2;
                BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(p), pitch); p += 2;
            }

            length = p;
            return true;
        }

        /// <summary>
        /// A bone is sent when its confidence is above zero and its rotation is finite and not zero.
        /// Any other bone goes out with its "sent" bit off, which the reader turns into confidence 0.
        /// </summary>
        static bool IsSent(float confidence, Quaternion rotation) =>
            confidence > 0f && IsFinite(confidence) && TryEncodeRotation(rotation, out _);

        /// <summary>Confidence of a sent bone: 1..255, so a sent bone never reads back as 0.</summary>
        static byte EncodeSentConfidence(float confidence)
        {
            var b = EncodeUnit(confidence);
            return b == 0 ? (byte)1 : b;
        }

        /// <summary>Maps [0, 1] to 0..255, rounding to nearest. Out of range is clamped, NaN is 0.</summary>
        public static byte EncodeUnit(float value)
        {
            if (!(value > 0f)) return 0;
            if (value >= 1f) return 255;
            return (byte)(value * 255f + 0.5f);
        }

        public static float DecodeUnit(byte value) => value / 255f;

        static short EncodeHips(float meters)
        {
            var steps = Math.Round(meters / (double)HipsUnitMeters);
            if (steps > short.MaxValue) return short.MaxValue;
            if (steps < -short.MaxValue) return -short.MaxValue;
            return (short)steps;
        }

        static long SecondsToMicros(double seconds)
        {
            var micros = Math.Round(seconds * 1e6);
            // Non-finite or out of range (|t| > ~292,000 years) has no meaning as a time; send 0.
            if (!(micros > long.MinValue && micros < long.MaxValue)) return 0;
            return (long)micros;
        }

        /// <summary>
        /// Smallest-three in 32 bits: bits 31..30 hold the index (x, y, z, w = 0..3) of the largest
        /// component, made positive so q and −q pack the same; bits 29..20, 19..10, 9..0 hold the
        /// other three in index order, each mapped from ±1/√2 to 0..1022 (step 1/√2 ÷ 511, 0 exact). Returns false for a
        /// non-finite or zero quaternion. The input need not be normalized.
        /// </summary>
        public static bool TryEncodeRotation(Quaternion q, out uint packed)
        {
            packed = 0;
            double x = q.x, y = q.y, z = q.z, w = q.w;
            var norm = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (!(norm > 1e-6) || double.IsInfinity(norm)) return false; // NaN fails the comparison

            x /= norm; y /= norm; z /= norm; w /= norm;
            var largest = 0;
            var max = Math.Abs(x);
            if (Math.Abs(y) > max) { largest = 1; max = Math.Abs(y); }
            if (Math.Abs(z) > max) { largest = 2; max = Math.Abs(z); }
            if (Math.Abs(w) > max) { largest = 3; }

            var sign = Component(largest, x, y, z, w) < 0 ? -1.0 : 1.0;
            packed = (uint)largest << 30;
            var shift = 20;
            for (var i = 0; i < 4; i++)
            {
                if (i == largest) continue;
                packed |= (uint)QuantizeComponent(sign * Component(i, x, y, z, w)) << shift;
                shift -= ComponentBits;
            }
            return true;
        }

        /// <summary>Unpacks <see cref="TryEncodeRotation"/>. Always returns a unit quaternion.</summary>
        public static Quaternion DecodeRotation(uint packed)
        {
            var largest = (int)(packed >> 30);
            var a = DequantizeComponent((int)(packed >> 20) & ComponentMax);
            var b = DequantizeComponent((int)(packed >> 10) & ComponentMax);
            var c = DequantizeComponent((int)packed & ComponentMax);
            var big = Math.Sqrt(Math.Max(0.0, 1.0 - (a * a + b * b + c * c)));

            double x, y, z, w;
            switch (largest)
            {
                case 0: x = big; y = a; z = b; w = c; break;
                case 1: x = a; y = big; z = b; w = c; break;
                case 2: x = a; y = b; z = big; w = c; break;
                default: x = a; y = b; z = c; w = big; break;
            }
            // Only corrupt bytes can make the three small ones exceed unit length; renormalize so
            // the result is still a valid rotation.
            var norm = Math.Sqrt(x * x + y * y + z * z + w * w);
            return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
        }

        static double Component(int index, double x, double y, double z, double w) =>
            index == 0 ? x : index == 1 ? y : index == 2 ? z : w;

        static int QuantizeComponent(double v)
        {
            var i = (int)Math.Round(v / ComponentRange * ComponentHalf);
            return (i < -ComponentHalf ? -ComponentHalf : i > ComponentHalf ? ComponentHalf : i) + ComponentHalf;
        }

        // 1023 is never written; from corrupt bytes it decodes just past 1/√2 and is renormalized.
        static double DequantizeComponent(int i) => (i - ComponentHalf) / (double)ComponentHalf * ComponentRange;

        /// <summary>
        /// Gaze as two int16 angles: yaw = atan2(x, z) over ±180°, pitch = asin(y) over ±90°.
        /// A non-finite or zero vector is sent as straight ahead (+Z).
        /// </summary>
        static void EncodeGaze(Vector3 gaze, out short yaw, out short pitch)
        {
            double x = gaze.x, y = gaze.y, z = gaze.z;
            var len = Math.Sqrt(x * x + y * y + z * z);
            if (!(len > 1e-6) || double.IsInfinity(len)) { yaw = 0; pitch = 0; return; }
            x /= len; y /= len; z /= len;
            yaw = ToInt16(Math.Atan2(x, z) / GazeYawRange);
            pitch = ToInt16(Math.Asin(Math.Max(-1.0, Math.Min(1.0, y))) / GazePitchRange);
        }

        static Vector3 DecodeGaze(short yaw, short pitch)
        {
            var a = yaw / (double)short.MaxValue * GazeYawRange;
            var e = pitch / (double)short.MaxValue * GazePitchRange;
            var c = Math.Cos(e);
            return new Vector3((float)(c * Math.Sin(a)), (float)Math.Sin(e), (float)(c * Math.Cos(a)));
        }

        static short ToInt16(double unit)
        {
            var v = Math.Round(unit * short.MaxValue);
            return (short)(v > short.MaxValue ? short.MaxValue : v < -short.MaxValue ? -short.MaxValue : v);
        }

        // ---- read ----

        /// <summary>
        /// Reads one pose packet into <paramref name="destination"/>. Returns false, leaving
        /// <paramref name="destination"/> untouched, when the length, magic, version, flags, status,
        /// source ID or bone mask is wrong, or a sent bone has confidence 0. On success every bone is
        /// written: unsent bones become identity with confidence 0, <see cref="MotionFrame.Sequence"/>
        /// is the packet sequence, <see cref="MotionFrame.SourceTime"/> and
        /// <see cref="MotionFrame.ReceiveTime"/> are the operator's t0 and t1. Allocates only when
        /// the source ID differs from the destination's.
        /// </summary>
        public static bool TryRead(ReadOnlySpan<byte> packet, MotionFrame destination,
            out uint sequence, out MotionSourceStatus status)
        {
            sequence = 0;
            status = MotionSourceStatus.Stopped;
            if (destination == null) return false;
            if (packet.Length < HeaderSize || packet.Length > MaxPacketSize) return false;
            if (!packet.Slice(0, MagicSize).SequenceEqual(Magic)) return false;
            if (packet[4] != Version) return false;
            var flags = packet[5];
            if ((flags & ~KnownFlags) != 0) return false;
            if (packet[6] > (byte)MotionSourceStatus.Stopped) return false;
            int idLength = packet[7];
            if (idLength > MaxSourceIdLength) return false;
            if (packet.Length < HeaderSize + idLength) return false;
            var id = packet.Slice(PrefixSize, idLength);
            for (var i = 0; i < idLength; i++)
                if (id[i] < 0x20 || id[i] > 0x7E) return false;

            var p = PrefixSize + idLength;
            var fixedPart = packet.Slice(p, FixedAfterIdSize);
            var mask = fixedPart.Slice(FixedAfterIdSize - BoneMaskSize);
            var bones = 0;
            for (var i = 0; i < BoneMaskSize * 8; i++)
            {
                if ((mask[i >> 3] & (1 << (i & 7))) == 0) continue;
                if (i >= MotionFrame.BoneCount) return false; // padding bits must be zero
                bones++;
            }
            var hasFace = (flags & FlagFace) != 0;
            var bonePart = packet.Slice(p + FixedAfterIdSize);
            if (bonePart.Length != bones * BoneSize + (hasFace ? FaceSize : 0)) return false;
            for (var k = 0; k < bones; k++)
                if (bonePart[k * BoneSize + 4] == 0) return false;

            // Valid: now write the destination.
            if (!SameAscii(destination.SourceId, id)) destination.SourceId = Encoding.ASCII.GetString(id);
            sequence = BinaryPrimitives.ReadUInt32LittleEndian(fixedPart);
            status = (MotionSourceStatus)packet[6];
            destination.Sequence = sequence;
            destination.SourceTime = BinaryPrimitives.ReadInt64LittleEndian(fixedPart.Slice(4)) / 1e6;
            destination.ReceiveTime = BinaryPrimitives.ReadInt64LittleEndian(fixedPart.Slice(12)) / 1e6;
            destination.HipsPosition = new Vector3(
                BinaryPrimitives.ReadInt16LittleEndian(fixedPart.Slice(20)) * HipsUnitMeters,
                BinaryPrimitives.ReadInt16LittleEndian(fixedPart.Slice(22)) * HipsUnitMeters,
                BinaryPrimitives.ReadInt16LittleEndian(fixedPart.Slice(24)) * HipsUnitMeters);
            destination.IsFilled = (flags & FlagFilled) != 0;

            var q = 0;
            for (var i = 0; i < MotionFrame.BoneCount; i++)
            {
                if ((mask[i >> 3] & (1 << (i & 7))) == 0)
                {
                    destination.BoneRotations[i] = Quaternion.identity;
                    destination.BoneConfidence[i] = 0f;
                    continue;
                }
                destination.BoneRotations[i] = DecodeRotation(BinaryPrimitives.ReadUInt32LittleEndian(bonePart.Slice(q)));
                destination.BoneConfidence[i] = DecodeUnit(bonePart[q + 4]);
                q += BoneSize;
            }

            var face = destination.Face;
            if (!hasFace)
            {
                face.Clear();
                return true;
            }
            var facePart = bonePart.Slice(q);
            face.HasData = true;
            for (var i = 0; i < FaceFrame.BlendShapeCount; i++) face.BlendShapes[i] = DecodeUnit(facePart[i]);
            var f = FaceFrame.BlendShapeCount;
            face.HeadRotation = DecodeRotation(BinaryPrimitives.ReadUInt32LittleEndian(facePart.Slice(f)));
            face.Gaze = DecodeGaze(
                BinaryPrimitives.ReadInt16LittleEndian(facePart.Slice(f + 4)),
                BinaryPrimitives.ReadInt16LittleEndian(facePart.Slice(f + 6)));
            return true;
        }

        static bool IsValidSourceId(string id)
        {
            if (id == null || id.Length > MaxSourceIdLength) return false;
            for (var i = 0; i < id.Length; i++)
                if (id[i] < 0x20 || id[i] > 0x7E) return false;
            return true;
        }

        static bool SameAscii(string s, ReadOnlySpan<byte> bytes)
        {
            if (s == null || s.Length != bytes.Length) return false;
            for (var i = 0; i < bytes.Length; i++)
                if (s[i] != bytes[i]) return false;
            return true;
        }
    }
}
