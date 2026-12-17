using System;

namespace VirtualLive.Network
{
    /// <summary>
    /// Receive-side network impairment for pose packets (issue #19 decision 5, ARCHITECTURE.md
    /// "원격 포즈"): adds a fixed delay, uniform jitter, random loss and reordering to packets before
    /// they reach the jitter buffer, with a fixed seed so tests and demos see the same timeline every
    /// run. It plays the role of the sender's fault stage for the remote link and needs no sudo, but
    /// it is not the real Photon cloud path (that is the dnctl/pfctl script).
    /// Packets are copied into a fixed pool: no allocation after construction. Thread-safe.
    /// </summary>
    public sealed class PacketImpairment
    {
        /// <summary>Packets held at once. A packet submitted while all are held is dropped (<see cref="Overflowed"/>).</summary>
        public const int Capacity = 128;

        /// <summary>Default extra hold of a reordered packet: 50 ms, past the next one or two frames at 30 fps.</summary>
        public const double DefaultReorderDelay = 0.05;

        /// <summary>Seconds added to every packet's arrival.</summary>
        public double Delay;

        /// <summary>Each packet gets an extra uniform offset in [−Jitter, +Jitter] seconds (the total is never below zero).</summary>
        public double Jitter;

        /// <summary>Probability in [0, 1] that a packet is lost.</summary>
        public double Loss;

        /// <summary>Probability in [0, 1] that a packet is held <see cref="ReorderDelay"/> longer, so later ones overtake it.</summary>
        public double Reorder;

        /// <summary>Extra seconds a reordered packet is held.</summary>
        public double ReorderDelay = DefaultReorderDelay;

        /// <summary>Packets lost on purpose (<see cref="Loss"/>).</summary>
        public int Lost { get; private set; }

        /// <summary>Packets dropped because the pool was full or the packet was longer than a pose packet.</summary>
        public int Overflowed { get; private set; }

        /// <summary>Packets handed out by <see cref="TryDequeue"/>.</summary>
        public int Delivered { get; private set; }

        /// <summary>Packets waiting for their arrival time.</summary>
        public int Pending
        {
            get { lock (_gate) return _count; }
        }

        readonly object _gate = new object();
        readonly byte[][] _data = new byte[Capacity][];
        readonly int[] _length = new int[Capacity];
        readonly double[] _due = new double[Capacity];
        readonly long[] _order = new long[Capacity];
        readonly bool[] _used = new bool[Capacity];
        Random _random;
        long _submitted;
        int _count;

        public PacketImpairment(int seed = 0)
        {
            for (var i = 0; i < Capacity; i++) _data[i] = new byte[PosePacketCodec.MaxPacketSize];
            _random = new Random(seed);
        }

        /// <summary>Drops every waiting packet, zeroes the counters and restarts the random sequence from <paramref name="seed"/>.</summary>
        public void Reset(int seed)
        {
            lock (_gate)
            {
                Array.Clear(_used, 0, Capacity);
                _count = 0;
                _submitted = 0;
                Lost = Overflowed = Delivered = 0;
                _random = new Random(seed);
            }
        }

        /// <summary>
        /// Takes a packet that arrived at <paramref name="arrivalTime"/> (t5, <c>MotionClock</c> seconds)
        /// and schedules it for a later, impaired arrival. Copies the bytes. Returns false when the
        /// packet is lost or cannot be held. Never throws because of the packet.
        /// </summary>
        public bool Submit(ReadOnlySpan<byte> packet, double arrivalTime)
        {
            lock (_gate)
            {
                // Always draw three numbers so one packet's fate does not shift the next one's.
                var lossDraw = _random.NextDouble();
                var jitterDraw = _random.NextDouble() * 2.0 - 1.0;
                var reorderDraw = _random.NextDouble();
                if (lossDraw < Loss)
                {
                    Lost++;
                    return false;
                }
                if (packet.Length > PosePacketCodec.MaxPacketSize || _count == Capacity)
                {
                    Overflowed++;
                    return false;
                }
                var extra = Positive(Delay) + Positive(Jitter) * jitterDraw;
                if (reorderDraw < Reorder) extra += Positive(ReorderDelay);
                if (!(extra > 0)) extra = 0;

                var slot = Array.IndexOf(_used, false);
                packet.CopyTo(_data[slot]);
                _length[slot] = packet.Length;
                _due[slot] = arrivalTime + extra;
                _order[slot] = _submitted++;
                _used[slot] = true;
                _count++;
                return true;
            }
        }

        /// <summary>
        /// Copies out the waiting packet with the earliest arrival at or before <paramref name="now"/>
        /// (ties in submit order). <paramref name="arrivalTime"/> is its impaired arrival, to be used
        /// as t5. Returns false when none is due or <paramref name="destination"/> is too small.
        /// </summary>
        public bool TryDequeue(double now, Span<byte> destination, out int length, out double arrivalTime)
        {
            length = 0;
            arrivalTime = 0;
            lock (_gate)
            {
                var best = -1;
                for (var i = 0; i < Capacity; i++)
                {
                    if (!_used[i] || _due[i] > now) continue;
                    if (best < 0 || _due[i] < _due[best] || (_due[i] == _due[best] && _order[i] < _order[best])) best = i;
                }
                if (best < 0 || _length[best] > destination.Length) return false;
                new ReadOnlySpan<byte>(_data[best], 0, _length[best]).CopyTo(destination);
                length = _length[best];
                arrivalTime = _due[best];
                _used[best] = false;
                _count--;
                Delivered++;
                return true;
            }
        }

        static double Positive(double v) => v > 0 ? v : 0;

        // ---- 프리셋(이슈 #188) ----
        // Tools/net_impair.py의 PRESETS와 같은 이름과 숫자다(테스트가 맞춰 본다). 그 스크립트는 Photon 클라우드로
        // 가는 UDP에 실제로 걸고, 여기는 같은 조건을 받는 쪽에서 sudo 없이 흉내 낸다.

        /// <summary>No impairment: the packets pass straight through (a baseline for comparison).</summary>
        public const string PresetNone = "none";

        /// <summary>Wired LAN: 20 ms ± 5 ms, no loss.</summary>
        public const string PresetLan = "lan";

        /// <summary>Busy Wi-Fi: 50 ms ± 20 ms, 1% loss.</summary>
        public const string PresetWifi = "wifi";

        /// <summary>A bad link: 150 ms ± 50 ms, 5% loss.</summary>
        public const string PresetBad = "bad";

        /// <summary>The preset names, in order of worsening link.</summary>
        public static readonly string[] PresetNames = { PresetNone, PresetLan, PresetWifi, PresetBad };

        /// <summary>
        /// Looks up a preset (case-insensitive): delay and jitter in seconds, loss as a probability.
        /// Reordering is not a separate setting: jitter larger than the packet interval already
        /// reorders, as it does on the real link.
        /// </summary>
        public static bool TryGetPreset(string name, out double delay, out double jitter, out double loss)
        {
            delay = jitter = loss = 0;
            if (string.Equals(name, PresetNone, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, PresetLan, StringComparison.OrdinalIgnoreCase))
            {
                delay = 0.020; jitter = 0.005; loss = 0;
                return true;
            }
            if (string.Equals(name, PresetWifi, StringComparison.OrdinalIgnoreCase))
            {
                delay = 0.050; jitter = 0.020; loss = 0.01;
                return true;
            }
            if (string.Equals(name, PresetBad, StringComparison.OrdinalIgnoreCase))
            {
                delay = 0.150; jitter = 0.050; loss = 0.05;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Sets <see cref="Delay"/>, <see cref="Jitter"/> and <see cref="Loss"/> from a preset and
        /// turns <see cref="Reorder"/> off. Returns false (and changes nothing) for an unknown name.
        /// </summary>
        public bool ApplyPreset(string name)
        {
            if (!TryGetPreset(name, out var delay, out var jitter, out var loss)) return false;
            lock (_gate)
            {
                Delay = delay;
                Jitter = jitter;
                Loss = loss;
                Reorder = 0;
            }
            return true;
        }
    }
}
