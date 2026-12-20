using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Debug = UnityEngine.Debug;

namespace VirtualLive.Input.Udp
{
    /// <summary>What a <see cref="UdpPacketHandler{TFrame}"/> made of one datagram.</summary>
    public enum UdpPacketResult
    {
        /// <summary>Not a frame (or a bad or foreign one): nothing is published.</summary>
        Ignored,

        /// <summary>
        /// A frame was written into the back buffer and becomes the latest, but the adapter cannot
        /// use it yet (for example its skeleton is unknown), so the source stays
        /// <see cref="MotionSourceStatus.Waiting"/> or goes <see cref="MotionSourceStatus.Stalled"/>.
        /// </summary>
        Frame,

        /// <summary>A frame was written into the back buffer, becomes the latest and counts as received.</summary>
        UsableFrame,
    }

    /// <summary>
    /// Parses one datagram on the receive thread. A frame is written into <paramref name="back"/>,
    /// which the handler owns until it returns. Must not keep <paramref name="packet"/>.
    /// </summary>
    public delegate UdpPacketResult UdpPacketHandler<in TFrame>(ReadOnlySpan<byte> packet, TFrame back);

    /// <summary>
    /// The part of a UDP input adapter that knows nothing about the wire format: a background
    /// thread receives datagrams and stamps t1, the newest frame is handed to the main thread
    /// through three buffers that are swapped and never copied, and the time since the last usable
    /// frame decides <see cref="MotionSourceStatus"/>. The adapter supplies the packet handler and
    /// converts the frame on the main thread. Nothing here throws because the input went bad
    /// (invariant 5): a port that cannot be opened reports <see cref="MotionSourceStatus.Stopped"/>.
    /// </summary>
    public sealed class UdpFrameReceiver<TFrame> : IDisposable where TFrame : class, new()
    {
        /// <summary>Name used in warnings and the thread name, usually the adapter's source ID.</summary>
        public string Name { get; }

        /// <summary>No usable frame for this long means <see cref="MotionSourceStatus.Stalled"/>.</summary>
        public TimeSpan StallTimeout { get; }

        /// <summary>Bound UDP port (useful when constructed with port 0), kept after <see cref="Dispose"/>; 0 when it could not be opened.</summary>
        public int Port { get; }

        /// <summary>True when the port could not be opened or after <see cref="Dispose"/>.</summary>
        public bool IsStopped => _stopped;

        readonly UdpPacketHandler<TFrame> _handler;
        readonly int _maxPacketSize;
        readonly Socket _socket;
        readonly Thread _thread;
        readonly object _gate = new object();

        // The receive thread owns _back. _latest and _front are swapped under _gate.
        TFrame _back = new TFrame();
        TFrame _latest = new TFrame();
        TFrame _front = new TFrame();
        double _latestReceiveTime;
        bool _hasNew;

        // Written by the receive thread, read by Status. Stopwatch ticks; 0 = none yet.
        long _lastUsableTicks;
        volatile bool _stopped;

        /// <param name="name">Name for warnings and the thread.</param>
        /// <param name="port">UDP port to listen on; 0 picks a free one (see <see cref="Port"/>).</param>
        /// <param name="stallTimeout">See <see cref="StallTimeout"/>.</param>
        /// <param name="maxPacketSize">Receive buffer size; longer datagrams are cut and the handler should drop them.</param>
        /// <param name="handler">Called on the receive thread for every datagram.</param>
        /// <param name="address">Address to bind. Defaults to loopback: the sender runs on the same machine.</param>
        public UdpFrameReceiver(string name, int port, TimeSpan stallTimeout, int maxPacketSize,
            UdpPacketHandler<TFrame> handler, IPAddress address = null)
        {
            Name = name ?? string.Empty;
            StallTimeout = stallTimeout;
            _maxPacketSize = maxPacketSize;
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));

            if (port < IPEndPoint.MinPort || port > IPEndPoint.MaxPort)
            {
                Debug.LogWarning($"[{Name}] cannot listen on UDP {port}: port must be {IPEndPoint.MinPort}..{IPEndPoint.MaxPort}");
                _stopped = true;
                return;
            }
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.Bind(new IPEndPoint(address ?? IPAddress.Loopback, port));
                Port = ((IPEndPoint)_socket.LocalEndPoint).Port;
            }
            catch (SocketException e)
            {
                Debug.LogWarning($"[{Name}] cannot listen on UDP {port}: {e.Message}");
                _socket?.Close();
                _socket = null;
                _stopped = true;
                return;
            }
            _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = $"{Name} receive" };
            _thread.Start();
        }

        public MotionSourceStatus Status
        {
            get
            {
                if (_stopped) return MotionSourceStatus.Stopped;
                var last = Interlocked.Read(ref _lastUsableTicks);
                if (last == 0) return MotionSourceStatus.Waiting;
                var age = (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
                return age > StallTimeout.TotalSeconds ? MotionSourceStatus.Stalled : MotionSourceStatus.Receiving;
            }
        }

        /// <summary>
        /// Takes the newest frame published since the previous call. Main thread only. The returned
        /// frame belongs to the receiver and stays valid until the next call. Returns false when
        /// stopped or when nothing new arrived.
        /// </summary>
        /// <param name="receiveTime">t1 of the frame in <see cref="MotionClock.Seconds"/>.</param>
        public bool TryTakeLatest(out TFrame frame, out double receiveTime)
        {
            frame = null;
            receiveTime = 0;
            if (_stopped) return false;
            lock (_gate)
            {
                if (!_hasNew) return false;
                (_front, _latest) = (_latest, _front);
                _hasNew = false;
                receiveTime = _latestReceiveTime;
            }
            frame = _front;
            return true;
        }

        void ReceiveLoop()
        {
            var buffer = new byte[_maxPacketSize];
            while (!_stopped)
            {
                int length;
                try
                {
                    length = _socket.Receive(buffer);
                }
                catch (SocketException)
                {
                    if (_stopped) return;
                    continue; // e.g. ICMP port unreachable reported on some platforms
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                var t1Ticks = Stopwatch.GetTimestamp();
                UdpPacketResult result;
                try
                {
                    result = _handler(new ReadOnlySpan<byte>(buffer, 0, length), _back);
                }
                catch (Exception e)
                {
                    // A handler bug must not kill the thread; the packet is dropped like a bad one.
                    Debug.LogException(e);
                    continue;
                }
                if (result == UdpPacketResult.Ignored) continue;

                lock (_gate)
                {
                    (_back, _latest) = (_latest, _back);
                    _latestReceiveTime = t1Ticks / (double)Stopwatch.Frequency;
                    _hasNew = true;
                }
                if (result == UdpPacketResult.UsableFrame)
                    Interlocked.Exchange(ref _lastUsableTicks, t1Ticks);
            }
        }

        public void Dispose()
        {
            if (_stopped && _socket == null) return;
            _stopped = true;
            _socket?.Close(); // unblocks Receive
            _thread?.Join(500);
        }
    }
}
