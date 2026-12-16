using System;

namespace VirtualLive.Output
{
    /// <summary>
    /// Latency samples of the last <see cref="WindowSeconds"/> on <c>MotionClock</c>, with their
    /// average and maximum. A fixed ring buffer: adding a sample never allocates. When the ring is
    /// full the oldest sample is dropped. Samples that are not finite or are negative are ignored.
    /// </summary>
    public sealed class LatencyWindow
    {
        public const double DefaultWindowSeconds = 2.0;
        public const int DefaultCapacity = 512;

        readonly double[] _times;
        readonly double[] _values;
        int _head; // index of the oldest sample
        int _count;

        public LatencyWindow(double windowSeconds = DefaultWindowSeconds, int capacity = DefaultCapacity)
        {
            if (!(windowSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            WindowSeconds = windowSeconds;
            _times = new double[capacity];
            _values = new double[capacity];
        }

        public double WindowSeconds { get; }

        public int Capacity => _times.Length;

        /// <summary>Samples held, including ones older than the window until the next prune.</summary>
        public int Count => _count;

        /// <summary>Adds one latency (seconds) measured at <paramref name="now"/> (seconds).</summary>
        public void Add(double now, double latency)
        {
            if (double.IsNaN(now) || double.IsInfinity(now)) return;
            if (double.IsNaN(latency) || double.IsInfinity(latency) || latency < 0) return;
            if (_count == _times.Length)
            {
                _head = (_head + 1) % _times.Length;
                _count--;
            }
            var tail = (_head + _count) % _times.Length;
            _times[tail] = now;
            _values[tail] = latency;
            _count++;
        }

        /// <summary>Drops samples measured before <c>now - WindowSeconds</c>.</summary>
        public void Prune(double now)
        {
            var oldest = now - WindowSeconds;
            while (_count > 0 && _times[_head] < oldest)
            {
                _head = (_head + 1) % _times.Length;
                _count--;
            }
        }

        /// <summary>
        /// Average and maximum (seconds) of the samples inside the window ending at
        /// <paramref name="now"/>. False, with both NaN, when the window is empty.
        /// </summary>
        public bool TryGetStats(double now, out double average, out double max, out int count)
        {
            Prune(now);
            count = _count;
            if (_count == 0)
            {
                average = max = double.NaN;
                return false;
            }
            double sum = 0, peak = double.MinValue;
            for (var i = 0; i < _count; i++)
            {
                var v = _values[(_head + i) % _values.Length];
                sum += v;
                if (v > peak) peak = v;
            }
            average = sum / _count;
            max = peak;
            return true;
        }

        public void Clear()
        {
            _head = 0;
            _count = 0;
        }
    }
}
