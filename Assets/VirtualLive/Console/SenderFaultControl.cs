using System;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VirtualLive.Console
{
    /// <summary>Fault kinds the sender can turn on and off at run time (Tools/sender_control.py).</summary>
    public enum SenderFault
    {
        Dropout,
        Occlusion,
        Jitter,
    }

    /// <summary>
    /// Talks to the running sender's fault control port (<c>bvh_udp_sender.py --control-port</c>, protocol
    /// in Tools/sender_control.py): one ASCII command per UDP datagram to 127.0.0.1, one state line back.
    /// Asks for the state every <see cref="PollInterval"/> seconds and counts the sender as not responding
    /// when no reply came for <see cref="Timeout"/> seconds.
    /// <para>
    /// The socket is non-blocking and connected to the sender's port, and sends and receives use the
    /// overloads that return a <see cref="SocketError"/>, so <see cref="Update"/> and <see cref="Set"/>
    /// neither block, throw nor allocate (invariant 5). Commands are encoded once up front.
    /// </para>
    /// </summary>
    public sealed class SenderFaultControl : IDisposable
    {
        public const int DefaultPort = 39601;
        public const double DefaultPollInterval = 0.5;
        public const double DefaultTimeout = 1.5;
        public const int KindCount = 3;

        static readonly byte[] StatusCommand = Encoding.ASCII.GetBytes("vlfc1 status");
        static readonly byte[][] OnCommands =
        {
            Encoding.ASCII.GetBytes("vlfc1 set dropout 1"),
            Encoding.ASCII.GetBytes("vlfc1 set occlusion 1"),
            Encoding.ASCII.GetBytes("vlfc1 set jitter 1"),
        };
        static readonly byte[][] OffCommands =
        {
            Encoding.ASCII.GetBytes("vlfc1 set dropout 0"),
            Encoding.ASCII.GetBytes("vlfc1 set occlusion 0"),
            Encoding.ASCII.GetBytes("vlfc1 set jitter 0"),
        };
        static readonly byte[] StatePrefix = Encoding.ASCII.GetBytes("vlfc1 state ");
        static readonly byte[][] KindKeys =
        {
            Encoding.ASCII.GetBytes("dropout"),
            Encoding.ASCII.GetBytes("occlusion"),
            Encoding.ASCII.GetBytes("jitter"),
        };
        static readonly byte[] SequenceKey = Encoding.ASCII.GetBytes("seq");

        readonly byte[] _buffer = new byte[512];
        readonly bool[] _available = new bool[KindCount];
        readonly bool[] _enabled = new bool[KindCount];
        Socket _socket;
        double _startTime = double.NaN;
        double _lastSent = double.NegativeInfinity;

        public SenderFaultControl(int port = DefaultPort)
        {
            Port = port;
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
                _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                // UDP connect는 주소만 정한다. 송신기가 없어도 실패하지 않는다.
                _socket.Connect(new IPEndPoint(IPAddress.Loopback, port));
            }
            catch (Exception e) when (e is SocketException || e is ArgumentOutOfRangeException)
            {
                OpenError = e.Message;
                _socket?.Close();
                _socket = null;
            }
        }

        /// <summary>The sender's control port on 127.0.0.1.</summary>
        public int Port { get; }

        /// <summary>False when the local socket could not be made (<see cref="OpenError"/> says why).</summary>
        public bool IsOpen => _socket != null;

        public string OpenError { get; }

        public double PollInterval { get; set; } = DefaultPollInterval;

        public double Timeout { get; set; } = DefaultTimeout;

        /// <summary>When the last valid state reply arrived, or -infinity.</summary>
        public double LastReplyTime { get; private set; } = double.NegativeInfinity;

        /// <summary>True once any valid state reply arrived.</summary>
        public bool HasReplied => !double.IsNegativeInfinity(LastReplyTime);

        /// <summary>The next frame sequence the sender reported in its last reply.</summary>
        public uint Sequence { get; private set; }

        /// <summary>Number of valid state replies so far.</summary>
        public int ReplyCount { get; private set; }

        /// <summary>A reply came within <see cref="Timeout"/> seconds of <paramref name="now"/>.</summary>
        public bool IsResponding(double now) => now - LastReplyTime <= Timeout;

        /// <summary>Still in the first <see cref="Timeout"/> seconds with no reply yet.</summary>
        public bool IsWaiting(double now) => !HasReplied && !(now - _startTime > Timeout);

        /// <summary>The sender has stages of this kind (it said so in its last reply).</summary>
        public bool IsAvailable(SenderFault fault) => _available[(int)fault];

        /// <summary>The sender's last reported state of this kind.</summary>
        public bool IsEnabled(SenderFault fault) => _enabled[(int)fault];

        /// <summary>Reads replies, and asks for the state when it is due. Every frame; no allocation.</summary>
        public void Update(double now)
        {
            if (_socket == null) return;
            if (double.IsNaN(_startTime)) _startTime = now;
            Receive(now);
            if (now - _lastSent >= PollInterval) Send(StatusCommand, now);
        }

        /// <summary>Asks the sender to turn <paramref name="fault"/> on or off. False if the send failed.</summary>
        public bool Set(SenderFault fault, bool on, double now)
        {
            if (_socket == null) return false;
            if (double.IsNaN(_startTime)) _startTime = now;
            var index = (int)fault;
            if (index < 0 || index >= KindCount) return false;
            return Send(on ? OnCommands[index] : OffCommands[index], now);
        }

        bool Send(byte[] command, double now)
        {
            _lastSent = now;
            _socket.Send(command, 0, command.Length, SocketFlags.None, out var error);
            // 송신기가 없으면 이전 요청의 ICMP 거부가 여기나 Receive에 오류로 온다. 응답 없음으로 보일 뿐이다.
            return error == SocketError.Success;
        }

        void Receive(double now)
        {
            for (var i = 0; i < 64; i++) // 쌓인 응답을 모두 읽되 한 프레임에 무한히 돌지 않는다
            {
                var length = _socket.Receive(_buffer, 0, _buffer.Length, SocketFlags.None, out var error);
                if (error == SocketError.WouldBlock) return;
                if (error != SocketError.Success) continue; // 거부(ICMP)는 한 번 읽으면 지워진다
                if (length > 0 && ApplyReply(_buffer, length)) LastReplyTime = now;
            }
        }

        /// <summary>
        /// Parses "vlfc1 state dropout=1 occlusion=0 jitter=1 seq=N" into the shown state. Kinds the reply
        /// does not name become unavailable. False (state unchanged) for anything else.
        /// </summary>
        public bool ApplyReply(byte[] data, int length)
        {
            if (!StartsWith(data, 0, length, StatePrefix)) return false;
            Span<bool> seen = stackalloc bool[KindCount];
            Span<bool> value = stackalloc bool[KindCount];
            uint sequence = 0;
            var pos = StatePrefix.Length;
            while (pos < length)
            {
                var end = pos;
                while (end < length && data[end] != (byte)' ') end++;
                var eq = pos;
                while (eq < end && data[eq] != (byte)'=') eq++;
                if (eq >= end - 1) return false;
                var keyLength = eq - pos;
                if (Equals(data, pos, keyLength, SequenceKey))
                {
                    if (!TryParseUInt(data, eq + 1, end, out sequence)) return false;
                }
                else
                {
                    var kind = -1;
                    for (var k = 0; k < KindCount; k++)
                        if (Equals(data, pos, keyLength, KindKeys[k])) kind = k;
                    if (kind < 0 || end - eq != 2) return false;
                    var digit = data[eq + 1];
                    if (digit != (byte)'0' && digit != (byte)'1') return false;
                    seen[kind] = true;
                    value[kind] = digit == (byte)'1';
                }
                pos = end + 1;
            }
            for (var k = 0; k < KindCount; k++)
            {
                _available[k] = seen[k];
                _enabled[k] = seen[k] && value[k];
            }
            Sequence = sequence;
            ReplyCount++;
            return true;
        }

        static bool StartsWith(byte[] data, int offset, int length, byte[] prefix)
        {
            if (length - offset < prefix.Length) return false;
            for (var i = 0; i < prefix.Length; i++)
                if (data[offset + i] != prefix[i]) return false;
            return true;
        }

        static bool Equals(byte[] data, int offset, int length, byte[] key)
        {
            if (length != key.Length) return false;
            for (var i = 0; i < length; i++)
                if (data[offset + i] != key[i]) return false;
            return true;
        }

        static bool TryParseUInt(byte[] data, int start, int end, out uint result)
        {
            result = 0;
            if (start >= end) return false;
            ulong v = 0;
            for (var i = start; i < end; i++)
            {
                var d = data[i] - (byte)'0';
                if (d < 0 || d > 9) return false;
                v = v * 10 + (ulong)d;
                if (v > uint.MaxValue) return false;
            }
            result = (uint)v;
            return true;
        }

        public void Dispose()
        {
            _socket?.Close();
            _socket = null;
        }
    }
}
