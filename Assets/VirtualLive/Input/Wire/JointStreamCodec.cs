using System;
using System.Buffers.Binary;
using System.Text;
using UnityEngine;

namespace VirtualLive.Input.Wire
{
    /// <summary>
    /// Reads and writes the joint stream UDP packets sent by the processes in <c>Tools/</c>.
    /// Layout is little-endian and documented in ARCHITECTURE.md "UDP 패킷"; the Python senders
    /// must match it byte for byte. Readers return false on any malformed packet and never throw
    /// (invariant 5). Writers exist for tests and in-process test senders.
    /// </summary>
    public static class JointStreamCodec
    {
        public const byte Version = 1;
        public const int MaxSourceIdBytes = 64;
        public const int MaxJointNameBytes = 64;
        public const int MaxJoints = 128;

        /// <summary>Receive buffer size. Frame packets should stay under 1400 bytes (one MTU).</summary>
        public const int MaxPacketSize = 8192;

        // "VLJS". A span over constant data: no static field, no allocation.
        static ReadOnlySpan<byte> Magic => new byte[] { 0x56, 0x4C, 0x4A, 0x53 };

        const int MagicSize = 4;
        const int CommonFixedSize = MagicSize + 1 + 1 + 4 + 1; // magic, version, type, skeleton id, id length
        const int JointFrameSize = 4 * 4 + 1;                  // quaternion + confidence byte

        /// <summary>Returns the packet type, or Invalid when magic or version do not match.</summary>
        public static JointStreamPacketType PeekType(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < CommonFixedSize) return JointStreamPacketType.Invalid;
            if (!packet.Slice(0, MagicSize).SequenceEqual(Magic)) return JointStreamPacketType.Invalid;
            if (packet[4] != Version) return JointStreamPacketType.Invalid;
            var type = (JointStreamPacketType)packet[5];
            return type == JointStreamPacketType.Skeleton || type == JointStreamPacketType.Frame
                ? type
                : JointStreamPacketType.Invalid;
        }

        // ---- write ----

        /// <summary>Writes a skeleton packet and returns its length in bytes.</summary>
        public static int WriteSkeleton(JointStreamSkeleton skeleton, Span<byte> buffer)
        {
            if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
            if (skeleton.Joints.Count > MaxJoints) throw new ArgumentException("Too many joints.", nameof(skeleton));

            var w = new Writer(buffer);
            WriteHeader(ref w, JointStreamPacketType.Skeleton, skeleton.SkeletonId, skeleton.SourceId);
            w.UInt16((ushort)skeleton.Joints.Count);
            foreach (var joint in skeleton.Joints)
            {
                w.ShortString(joint.Name, MaxJointNameBytes);
                w.Int16(joint.Parent);
                w.Vector3(joint.RestOffset);
            }
            return w.Position;
        }

        /// <summary>Writes a frame packet and returns its length in bytes.</summary>
        public static int WriteFrame(JointStreamFrame frame, Span<byte> buffer)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.JointCount < 0 || frame.JointCount > MaxJoints)
                throw new ArgumentException("JointCount out of range.", nameof(frame));

            var w = new Writer(buffer);
            WriteHeader(ref w, JointStreamPacketType.Frame, frame.SkeletonId, frame.SourceId);
            w.UInt32(frame.Sequence);
            w.UInt64(frame.SourceTimeMicros);
            w.Vector3(frame.RootPosition);
            w.UInt16((ushort)frame.JointCount);
            for (var i = 0; i < frame.JointCount; i++)
            {
                var q = frame.Rotations[i];
                w.Single(q.x);
                w.Single(q.y);
                w.Single(q.z);
                w.Single(q.w);
                w.Byte(EncodeConfidence(frame.Confidence[i]));
            }
            return w.Position;
        }

        static void WriteHeader(ref Writer w, JointStreamPacketType type, uint skeletonId, string sourceId)
        {
            w.Bytes(Magic);
            w.Byte(Version);
            w.Byte((byte)type);
            w.UInt32(skeletonId);
            w.ShortString(sourceId, MaxSourceIdBytes);
        }

        /// <summary>Maps [0, 1] to 0..255, rounding to nearest. Out-of-range values are clamped.</summary>
        public static byte EncodeConfidence(float confidence)
        {
            if (float.IsNaN(confidence)) return 0;
            return (byte)Mathf.RoundToInt(Mathf.Clamp01(confidence) * 255f);
        }

        public static float DecodeConfidence(byte value) => value / 255f;

        // ---- read ----

        /// <summary>Parses a skeleton packet. Allocates; skeleton packets are rare.</summary>
        public static bool TryReadSkeleton(ReadOnlySpan<byte> packet, out JointStreamSkeleton skeleton)
        {
            skeleton = null;
            if (PeekType(packet) != JointStreamPacketType.Skeleton) return false;

            var r = new Reader(packet, MagicSize + 2);
            if (!r.UInt32(out var skeletonId)) return false;
            if (!r.ShortStringBytes(MaxSourceIdBytes, out var idBytes) || idBytes.Length == 0) return false;
            if (!TryDecodeUtf8(idBytes, out var sourceId)) return false;
            if (!r.UInt16(out var count) || count > MaxJoints) return false;

            var result = new JointStreamSkeleton { SourceId = sourceId, SkeletonId = skeletonId };
            for (var i = 0; i < count; i++)
            {
                if (!r.ShortStringBytes(MaxJointNameBytes, out var nameBytes)) return false;
                if (!TryDecodeUtf8(nameBytes, out var name)) return false;
                if (!r.Int16(out var parent)) return false;
                if (parent < -1 || parent >= i) return false; // parents come before children
                if (!r.Vector3(out var offset)) return false;
                result.Joints.Add(new JointStreamJoint(name, parent, offset));
            }
            if (!r.AtEnd) return false;

            skeleton = result;
            return true;
        }

        /// <summary>
        /// Parses a frame packet into a reusable buffer without allocating (except when the
        /// source ID changes). On false, <paramref name="destination"/> may be partly written.
        /// </summary>
        public static bool TryReadFrame(ReadOnlySpan<byte> packet, JointStreamFrame destination)
        {
            if (destination == null) return false;
            if (PeekType(packet) != JointStreamPacketType.Frame) return false;

            var r = new Reader(packet, MagicSize + 2);
            if (!r.UInt32(out var skeletonId)) return false;
            if (!r.ShortStringBytes(MaxSourceIdBytes, out var idBytes) || idBytes.Length == 0) return false;
            if (!r.UInt32(out var sequence)) return false;
            if (!r.UInt64(out var sourceTime)) return false;
            if (!r.Vector3(out var root)) return false;
            if (!r.UInt16(out var count) || count > MaxJoints) return false;
            if (r.Remaining != count * JointFrameSize) return false;

            if (!idBytes.SequenceEqual(destination.SourceIdBytes.AsSpan(0, destination.SourceIdByteCount)))
            {
                if (!TryDecodeUtf8(idBytes, out var sourceId)) return false;
                destination.SourceId = sourceId;
                idBytes.CopyTo(destination.SourceIdBytes);
                destination.SourceIdByteCount = idBytes.Length;
            }

            destination.SkeletonId = skeletonId;
            destination.Sequence = sequence;
            destination.SourceTimeMicros = sourceTime;
            destination.RootPosition = root;
            destination.JointCount = count;
            for (var i = 0; i < count; i++)
            {
                r.Single(out var x);
                r.Single(out var y);
                r.Single(out var z);
                r.Single(out var w);
                r.Byte(out var c);
                destination.Rotations[i] = new Quaternion(x, y, z, w);
                destination.Confidence[i] = DecodeConfidence(c);
            }
            return true;
        }

        static bool TryDecodeUtf8(ReadOnlySpan<byte> bytes, out string value)
        {
            try
            {
                // Strict decoder so invalid UTF-8 is rejected instead of replaced. Only runs for
                // skeleton packets and when a frame's source ID changes.
                value = new UTF8Encoding(false, true).GetString(bytes);
                return true;
            }
            catch (ArgumentException)
            {
                value = null;
                return false;
            }
        }

        // ---- primitives ----

        ref struct Writer
        {
            readonly Span<byte> buffer;
            public int Position;

            public Writer(Span<byte> buffer)
            {
                this.buffer = buffer;
                Position = 0;
            }

            Span<byte> Take(int size)
            {
                if (Position + size > buffer.Length) throw new ArgumentException("Buffer too small for packet.");
                var span = buffer.Slice(Position, size);
                Position += size;
                return span;
            }

            public void Bytes(ReadOnlySpan<byte> value) => value.CopyTo(Take(value.Length));
            public void Byte(byte value) => Take(1)[0] = value;
            public void Int16(short value) => BinaryPrimitives.WriteInt16LittleEndian(Take(2), value);
            public void UInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);
            public void UInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);
            public void UInt64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Take(8), value);
            public void Single(float value) => BinaryPrimitives.WriteInt32LittleEndian(Take(4), BitConverter.SingleToInt32Bits(value));

            public void Vector3(Vector3 value)
            {
                Single(value.x);
                Single(value.y);
                Single(value.z);
            }

            public void ShortString(string value, int maxBytes)
            {
                value ??= string.Empty;
                var count = Encoding.UTF8.GetByteCount(value);
                if (count > maxBytes) throw new ArgumentException($"String longer than {maxBytes} bytes: {value}");
                Byte((byte)count);
                Encoding.UTF8.GetBytes(value, Take(count));
            }
        }

        ref struct Reader
        {
            readonly ReadOnlySpan<byte> buffer;
            int position;

            public Reader(ReadOnlySpan<byte> buffer, int start)
            {
                this.buffer = buffer;
                position = start;
            }

            public int Remaining => buffer.Length - position;
            public bool AtEnd => position == buffer.Length;

            bool Take(int size, out ReadOnlySpan<byte> span)
            {
                if (size > Remaining)
                {
                    span = default;
                    return false;
                }
                span = buffer.Slice(position, size);
                position += size;
                return true;
            }

            public bool Byte(out byte value)
            {
                value = 0;
                if (!Take(1, out var s)) return false;
                value = s[0];
                return true;
            }

            public bool Int16(out short value)
            {
                value = 0;
                if (!Take(2, out var s)) return false;
                value = BinaryPrimitives.ReadInt16LittleEndian(s);
                return true;
            }

            public bool UInt16(out ushort value)
            {
                value = 0;
                if (!Take(2, out var s)) return false;
                value = BinaryPrimitives.ReadUInt16LittleEndian(s);
                return true;
            }

            public bool UInt32(out uint value)
            {
                value = 0;
                if (!Take(4, out var s)) return false;
                value = BinaryPrimitives.ReadUInt32LittleEndian(s);
                return true;
            }

            public bool UInt64(out ulong value)
            {
                value = 0;
                if (!Take(8, out var s)) return false;
                value = BinaryPrimitives.ReadUInt64LittleEndian(s);
                return true;
            }

            public bool Single(out float value)
            {
                value = 0;
                if (!Take(4, out var s)) return false;
                value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(s));
                return true;
            }

            public bool Vector3(out Vector3 value)
            {
                value = default;
                if (!Single(out var x) || !Single(out var y) || !Single(out var z)) return false;
                value = new Vector3(x, y, z);
                return true;
            }

            public bool ShortStringBytes(int maxBytes, out ReadOnlySpan<byte> bytes)
            {
                bytes = default;
                if (!Byte(out var count) || count > maxBytes) return false;
                return Take(count, out bytes);
            }
        }
    }
}
