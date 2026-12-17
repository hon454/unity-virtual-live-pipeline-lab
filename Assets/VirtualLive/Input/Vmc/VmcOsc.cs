using System;
using System.Buffers.Binary;
using System.Text;

namespace VirtualLive.Input.Vmc
{
    /// <summary>Receives the well-formed messages of an OSC packet from <see cref="VmcOsc.ReadPacket{THandler}"/>.</summary>
    public interface IOscMessageHandler
    {
        /// <summary>Called once per well-formed message, in packet order. Must not keep the message.</summary>
        void OnMessage(in OscMessage message);
    }

    /// <summary>
    /// One well-formed OSC 1.0 message, as views into the packet (no copies). Only
    /// <see cref="VmcOsc.TryReadMessage"/> makes one, so the address, the type tags and the argument
    /// bytes are already checked to agree.
    /// </summary>
    public readonly ref struct OscMessage
    {
        /// <summary>Address bytes without the terminating NUL, for example <c>/VMC/Ext/Bone/Pos</c>.</summary>
        public readonly ReadOnlySpan<byte> Address;

        /// <summary>One type tag per argument, without the leading comma.</summary>
        public readonly ReadOnlySpan<byte> TypeTags;

        readonly ReadOnlySpan<byte> _arguments;

        internal OscMessage(ReadOnlySpan<byte> address, ReadOnlySpan<byte> typeTags, ReadOnlySpan<byte> arguments)
        {
            Address = address;
            TypeTags = typeTags;
            _arguments = arguments;
        }

        public int ArgumentCount => TypeTags.Length;

        public bool AddressIs(ReadOnlySpan<byte> address) => Address.SequenceEqual(address);

        /// <summary>False when there is no argument <paramref name="index"/> or it is not a float32 (<c>f</c>).</summary>
        public bool TryGetFloat(int index, out float value)
        {
            value = 0f;
            if (!TryFind(index, (byte)'f', out var offset)) return false;
            value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(_arguments.Slice(offset, 4)));
            return true;
        }

        /// <summary>False when there is no argument <paramref name="index"/> or it is not an int32 (<c>i</c>).</summary>
        public bool TryGetInt(int index, out int value)
        {
            value = 0;
            if (!TryFind(index, (byte)'i', out var offset)) return false;
            value = BinaryPrimitives.ReadInt32BigEndian(_arguments.Slice(offset, 4));
            return true;
        }

        /// <summary>
        /// The bytes of string argument <paramref name="index"/> (<c>s</c>) without the NUL. False when
        /// there is no such argument or it is not a string.
        /// </summary>
        public bool TryGetString(int index, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (!TryFind(index, (byte)'s', out var offset)) return false;
            value = _arguments.Slice(offset, _arguments.Slice(offset).IndexOf((byte)0));
            return true;
        }

        bool TryFind(int index, byte tag, out int offset)
        {
            offset = 0;
            if (index < 0 || index >= TypeTags.Length || TypeTags[index] != tag) return false;
            for (var k = 0; k < index; k++)
                offset += VmcOsc.ArgumentSize(TypeTags[k], _arguments.Slice(offset));
            return true;
        }
    }

    /// <summary>
    /// The OSC 1.0 reading and writing the VMC adapter needs, written here instead of taken from a
    /// library (issue #37 decision 1). Everything is big-endian; strings end with a NUL and are padded
    /// with NULs to a multiple of 4 bytes. A bundle is <c>#bundle\0</c>, an 8-byte time tag, then
    /// elements of an int32 size and a message or bundle. <c>Tools/vmc_osc.py</c> is the Python side.
    /// Reading does not allocate and never throws on bad input (invariant 5).
    /// </summary>
    public static class VmcOsc
    {
        /// <summary>Deepest bundle nesting read; the top-level bundle is depth 1. Deeper bundles are dropped.</summary>
        public const int MaxBundleDepth = 8;

        public const int BundleHeaderSize = 16;

        /// <summary>OSC time tag 1: "immediately".</summary>
        public const ulong Immediately = 1;

        internal static readonly byte[] BundleTag = { (byte)'#', (byte)'b', (byte)'u', (byte)'n', (byte)'d', (byte)'l', (byte)'e', 0 };

        /// <summary>
        /// Reads a packet (a message or a bundle) and hands every well-formed message to
        /// <paramref name="handler"/> in order. A malformed message is skipped. A bundle element whose
        /// size is not positive, not a multiple of 4 or runs past its bundle ends that bundle (the
        /// elements before it were already handed over). A bundle nested deeper than
        /// <see cref="MaxBundleDepth"/> is skipped. Returns the number of messages handed over.
        /// </summary>
        public static int ReadPacket<THandler>(ReadOnlySpan<byte> packet, THandler handler)
            where THandler : class, IOscMessageHandler
        {
            if (handler == null) return 0;
            return ReadElement(packet, handler, 0);
        }

        static int ReadElement<THandler>(ReadOnlySpan<byte> data, THandler handler, int depth)
            where THandler : class, IOscMessageHandler
        {
            if (data.Length > 0 && data[0] == (byte)'#') return ReadBundle(data, handler, depth + 1);
            if (!TryReadMessage(data, out var message)) return 0;
            handler.OnMessage(in message);
            return 1;
        }

        static int ReadBundle<THandler>(ReadOnlySpan<byte> data, THandler handler, int depth)
            where THandler : class, IOscMessageHandler
        {
            if (depth > MaxBundleDepth) return 0;
            if (data.Length < BundleHeaderSize || !data.Slice(0, BundleTag.Length).SequenceEqual(BundleTag)) return 0;
            var count = 0;
            var offset = BundleHeaderSize;
            while (offset < data.Length)
            {
                if (data.Length - offset < 4) return count;
                var size = BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset, 4));
                offset += 4;
                if (size <= 0 || (size & 3) != 0 || size > data.Length - offset) return count;
                count += ReadElement(data.Slice(offset, size), handler, depth);
                offset += size;
            }
            return count;
        }

        /// <summary>
        /// Reads one message that fills <paramref name="data"/> exactly. False for a missing or badly
        /// padded address (it must start with <c>/</c>) or type tag string (it must start with
        /// <c>,</c>), an unknown type tag, arguments that run past the end, or bytes left over.
        /// Known tags: <c>i f s S b h t d T F N I</c>.
        /// </summary>
        public static bool TryReadMessage(ReadOnlySpan<byte> data, out OscMessage message)
        {
            message = default;
            if (!TryReadString(data, 0, out var address, out var offset)) return false;
            if (address.Length == 0 || address[0] != (byte)'/') return false;
            if (!TryReadString(data, offset, out var tags, out offset)) return false;
            if (tags.Length == 0 || tags[0] != (byte)',') return false;
            tags = tags.Slice(1);

            var arguments = data.Slice(offset);
            var position = 0;
            for (var k = 0; k < tags.Length; k++)
            {
                var size = ArgumentSize(tags[k], arguments.Slice(position));
                if (size < 0) return false;
                position += size;
            }
            if (position != arguments.Length) return false;
            message = new OscMessage(address, tags, arguments);
            return true;
        }

        /// <summary>
        /// Bytes taken by one argument of type <paramref name="tag"/> at the start of
        /// <paramref name="data"/>, or -1 for an unknown tag or one that does not fit.
        /// </summary>
        internal static int ArgumentSize(byte tag, ReadOnlySpan<byte> data)
        {
            switch (tag)
            {
                case (byte)'i':
                case (byte)'f':
                    return data.Length >= 4 ? 4 : -1;
                case (byte)'h':
                case (byte)'t':
                case (byte)'d':
                    return data.Length >= 8 ? 8 : -1;
                case (byte)'T':
                case (byte)'F':
                case (byte)'N':
                case (byte)'I':
                    return 0;
                case (byte)'s':
                case (byte)'S':
                    return TryReadString(data, 0, out _, out var next) ? next : -1;
                case (byte)'b':
                {
                    if (data.Length < 4) return -1;
                    var length = BinaryPrimitives.ReadInt32BigEndian(data);
                    if (length < 0) return -1;
                    var padded = 4 + ((length + 3) & ~3);
                    if (length > data.Length - 4 || padded > data.Length) return -1;
                    for (var k = 4 + length; k < padded; k++)
                        if (data[k] != 0) return -1;
                    return padded;
                }
                default:
                    return -1;
            }
        }

        /// <summary>A NUL-terminated string padded with NULs to a multiple of 4 from <paramref name="offset"/>.</summary>
        static bool TryReadString(ReadOnlySpan<byte> data, int offset, out ReadOnlySpan<byte> text, out int next)
        {
            text = default;
            next = offset;
            if (offset >= data.Length) return false;
            var length = data.Slice(offset).IndexOf((byte)0);
            if (length < 0) return false;
            var end = offset + ((length + 4) & ~3);
            if (end > data.Length) return false;
            for (var k = offset + length + 1; k < end; k++)
                if (data[k] != 0) return false;
            text = data.Slice(offset, length);
            next = end;
            return true;
        }
    }

    /// <summary>
    /// Writes OSC 1.0 messages and (nested) bundles into a fixed buffer, for tests and the VMC output.
    /// Call <see cref="BeginMessage"/>, one write per type tag, then <see cref="EndMessage"/>; wrap
    /// messages in <see cref="BeginBundle"/> and <see cref="EndBundle"/>. Writing does not allocate.
    /// Misuse (unbalanced calls, a full buffer) throws <see cref="InvalidOperationException"/>: this is
    /// the program's own output, not input.
    /// </summary>
    public sealed class OscWriter
    {
        readonly byte[] _buffer;
        readonly int[] _bundleSizeSlots = new int[VmcOsc.MaxBundleDepth];
        int _length;
        int _depth;
        int _messageSizeSlot = -1;
        bool _inMessage;

        public OscWriter(int capacity = 1500)
        {
            _buffer = new byte[capacity];
        }

        public int Length => _length;

        /// <summary>The bytes written so far. Valid until the next write.</summary>
        public ReadOnlySpan<byte> Written => new ReadOnlySpan<byte>(_buffer, 0, _length);

        public byte[] ToArray() => Written.ToArray();

        public void Clear()
        {
            _length = 0;
            _depth = 0;
            _inMessage = false;
            _messageSizeSlot = -1;
        }

        public void BeginBundle(ulong timeTag = VmcOsc.Immediately)
        {
            if (_inMessage) throw new InvalidOperationException("bundle inside a message");
            if (_depth == 0 && _length > 0) throw new InvalidOperationException("a packet holds one top-level element");
            if (_depth >= VmcOsc.MaxBundleDepth) throw new InvalidOperationException("bundles nested too deep");
            _bundleSizeSlots[_depth] = _depth > 0 ? ReserveSize() : -1;
            _depth++;
            WriteBytes(VmcOsc.BundleTag);
            Ensure(8);
            BinaryPrimitives.WriteUInt64BigEndian(_buffer.AsSpan(_length, 8), timeTag);
            _length += 8;
        }

        public void EndBundle()
        {
            if (_inMessage || _depth == 0) throw new InvalidOperationException("no open bundle");
            _depth--;
            FillSize(_bundleSizeSlots[_depth]);
        }

        /// <param name="address">OSC address, for example <c>/VMC/Ext/Bone/Pos</c>.</param>
        /// <param name="typeTags">Type tags without the comma, for example <c>sfffffff</c>.</param>
        public void BeginMessage(string address, string typeTags)
        {
            if (_inMessage) throw new InvalidOperationException("message inside a message");
            if (_depth == 0 && _length > 0) throw new InvalidOperationException("a packet holds one top-level element");
            _messageSizeSlot = _depth > 0 ? ReserveSize() : -1;
            _inMessage = true;
            String(address);
            Ensure(1);
            var tagStart = _length;
            _buffer[_length++] = (byte)',';
            WriteText(typeTags ?? string.Empty);
            Pad(tagStart);
        }

        public void EndMessage()
        {
            if (!_inMessage) throw new InvalidOperationException("no open message");
            _inMessage = false;
            FillSize(_messageSizeSlot);
        }

        public void Int(int value)
        {
            Ensure(4);
            BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(_length, 4), value);
            _length += 4;
        }

        public void Float(float value) => Int(BitConverter.SingleToInt32Bits(value));

        public void String(string value)
        {
            var start = _length;
            WriteText(value ?? string.Empty);
            Pad(start);
        }

        void WriteText(string value)
        {
            Ensure(Encoding.UTF8.GetByteCount(value));
            _length += Encoding.UTF8.GetBytes(value, 0, value.Length, _buffer, _length);
        }

        /// <summary>NUL terminator and padding to a multiple of 4 counted from <paramref name="start"/>.</summary>
        void Pad(int start)
        {
            var end = start + ((_length - start + 4) & ~3);
            Ensure(end - _length);
            while (_length < end) _buffer[_length++] = 0;
        }

        void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            Ensure(bytes.Length);
            bytes.CopyTo(_buffer.AsSpan(_length));
            _length += bytes.Length;
        }

        int ReserveSize()
        {
            Ensure(4);
            var slot = _length;
            _length += 4;
            return slot;
        }

        void FillSize(int slot)
        {
            if (slot < 0) return;
            BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(slot, 4), _length - slot - 4);
        }

        void Ensure(int count)
        {
            if (count > _buffer.Length - _length) throw new InvalidOperationException($"OSC buffer of {_buffer.Length} bytes is full");
        }
    }
}
