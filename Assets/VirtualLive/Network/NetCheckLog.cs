using System;
using System.Globalization;
using System.IO;
using UnityEngine;
using VirtualLive.Input;

namespace VirtualLive.Network
{
    /// <summary>
    /// Writes the director's remote numbers as CSV, one row per window (default one second) of
    /// Unity frames (issue #189, measurement.md "흔들림 확인"): remote latency (operator t1 → remote
    /// t4, the stage's latency samples) mean and max, the jitter buffer's counters for that window
    /// (received, discarded, late, skipped, reordered, filled), buffer depth mean and max over the
    /// frames, frames the input was <see cref="MotionSourceStatus.Stalled"/>, and the transit floor,
    /// playout delay and lag at the end of the window. Each row carries the wall clock (Unix seconds),
    /// so <c>Tools/net_check_table.py</c> can split it by the marks <c>Tools/net_impair.py</c> leaves.
    /// <para>
    /// Call <see cref="Frame"/> once per Unity frame after the stage read the buffer. Counts start
    /// from the buffer's own (zero when made with it); the first window starts at the first frame. No allocation
    /// per frame or per row (numbers are formatted into a fixed buffer), and a write error never
    /// throws: it is logged once and the log stops (invariant 5).
    /// </para>
    /// </summary>
    public sealed class NetCheckLog : IDisposable
    {
        public const double DefaultWindowSeconds = 1.0;

        public const string Header =
            "wall_time,clock,window_s,frames,latency_samples,latency_mean_ms,latency_max_ms," +
            "received,discarded,late,skipped,reordered,filled,depth_mean,depth_max,stalled_frames," +
            "transit_floor_ms,playout_delay_ms,playout_lag_ms";

        static readonly Func<double> UnixSeconds = () => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

        readonly TextWriter _writer;
        readonly Func<double> _wallClock;
        readonly char[] _line = new char[512];
        int _length;

        bool _started, _failed, _disposed;
        double _windowStart;
        RemotePoseStats _base;
        int _lastSampleCount;

        int _frames, _latencySamples, _depthSum, _depthMax, _stalledFrames;
        double _latencySum, _latencyMax;

        /// <param name="writer">Where rows go. The header is written here at once.</param>
        /// <param name="windowSeconds">Seconds of <see cref="MotionClock"/> per row.</param>
        /// <param name="wallClock">Unix seconds for the wall_time column; tests pass a fake.</param>
        public NetCheckLog(TextWriter writer, double windowSeconds = DefaultWindowSeconds, Func<double> wallClock = null)
        {
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            if (!(windowSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            WindowSeconds = windowSeconds;
            _wallClock = wallClock ?? UnixSeconds;
            WriteLine(Header);
        }

        public double WindowSeconds { get; }

        /// <summary>Data rows written (the header not counted).</summary>
        public int Rows { get; private set; }

        /// <summary>A write failed; nothing more is written.</summary>
        public bool Failed => _failed;

        /// <summary>
        /// One Unity frame at <paramref name="now"/> (<see cref="MotionClock"/> seconds).
        /// <paramref name="latencySampleCount"/> and <paramref name="lastLatency"/> are the stage
        /// output's running sample count and last t4 − t1 (seconds): when the count moved since the
        /// previous frame, <paramref name="lastLatency"/> is one new sample. Writes a row when the
        /// window is full.
        /// </summary>
        public void Frame(double now, RemotePoseMotionSource source, int latencySampleCount, double lastLatency)
        {
            if (_disposed || _failed || source == null || !IsFinite(now)) return;
            var stats = source.Stats;
            var stalled = source.Status == MotionSourceStatus.Stalled;
            if (!_started)
            {
                // 첫 창은 첫 프레임에서 시작한다. 수는 버퍼가 생긴 때부터(기준 0), 지연 표본은 표본 수 0부터 센다.
                _started = true;
                _windowStart = now;
                ClearWindow();
            }
            if (latencySampleCount != _lastSampleCount)
            {
                _lastSampleCount = latencySampleCount;
                if (IsFinite(lastLatency) && lastLatency >= 0)
                {
                    _latencySum += lastLatency;
                    _latencySamples++;
                    if (lastLatency > _latencyMax) _latencyMax = lastLatency;
                }
            }

            _frames++;
            _depthSum += stats.Depth;
            if (stats.Depth > _depthMax) _depthMax = stats.Depth;
            if (stalled) _stalledFrames++;

            // 프레임 간격을 더해 온 시각의 반올림 오차로 한 프레임 늦게 끊기지 않게 1 µs를 봐준다.
            if (now - _windowStart >= WindowSeconds - 1e-6) WriteRow(now, stats, source);
        }

        /// <summary>Writes the partial window, if it has frames (call before closing).</summary>
        public void Flush(double now, RemotePoseMotionSource source)
        {
            if (_disposed || _failed || !_started || _frames == 0 || source == null) return;
            WriteRow(now, source.Stats, source);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _writer.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[NetCheck] closing the log: {e.Message}");
            }
        }

        void WriteRow(double now, in RemotePoseStats stats, RemotePoseMotionSource source)
        {
            // 누가 ResetStats를 불렀으면 수가 줄어든다. 그때는 0부터 다시 센다.
            if (stats.Received < _base.Received) _base = default;
            _length = 0;
            Append(_wallClock(), "F3");
            Comma(); Append(now, "F4");
            Comma(); Append(now - _windowStart, "F3");
            Comma(); Append(_frames);
            Comma(); Append(_latencySamples);
            Comma(); if (_latencySamples > 0) Append(_latencySum / _latencySamples * 1000.0, "F2");
            Comma(); if (_latencySamples > 0) Append(_latencyMax * 1000.0, "F2");
            Comma(); Append(stats.Received - _base.Received);
            Comma(); Append(stats.Discarded - _base.Discarded);
            Comma(); Append(stats.Late - _base.Late);
            Comma(); Append(stats.Skipped - _base.Skipped);
            Comma(); Append(stats.Reordered - _base.Reordered);
            Comma(); Append(stats.Filled - _base.Filled);
            Comma(); Append(_frames > 0 ? _depthSum / (double)_frames : 0.0, "F2");
            Comma(); Append(_depthMax);
            Comma(); Append(_stalledFrames);
            Comma(); if (stats.Received > 0) Append(stats.TransitFloor * 1000.0, "F2");
            Comma(); Append(source.EffectivePlayoutDelay * 1000.0, "F2");
            Comma(); Append(source.PlayoutLag * 1000.0, "F2");
            if (!WriteBuffer()) return;
            Rows++;
            _windowStart = now;
            _base = stats;
            ClearWindow();
        }

        void ClearWindow()
        {
            _frames = _latencySamples = _depthSum = _depthMax = _stalledFrames = 0;
            _latencySum = _latencyMax = 0;
        }

        void Comma()
        {
            if (_length < _line.Length) _line[_length++] = ',';
        }

        void Append(double value, string format)
        {
            if (!IsFinite(value)) return; // empty field
            if (value.TryFormat(new Span<char>(_line, _length, _line.Length - _length), out var written, format, CultureInfo.InvariantCulture))
                _length += written;
        }

        void Append(int value)
        {
            if (value.TryFormat(new Span<char>(_line, _length, _line.Length - _length), out var written, default, CultureInfo.InvariantCulture))
                _length += written;
        }

        void WriteLine(string text)
        {
            _length = 0;
            foreach (var c in text)
                if (_length < _line.Length) _line[_length++] = c;
            WriteBuffer();
        }

        bool WriteBuffer()
        {
            if (_failed) return false;
            try
            {
                _writer.Write(_line, 0, _length);
                _writer.Write('\n');
                _writer.Flush(); // 디렉터가 SIGTERM으로 끝나도 쓴 줄은 남는다
                return true;
            }
            catch (Exception e)
            {
                _failed = true;
                Debug.LogWarning($"[NetCheck] cannot write the log; stopped: {e.Message}");
                return false;
            }
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
