using System.Diagnostics;

namespace VirtualLive.Input
{
    /// <summary>
    /// The stage machine's clock for t1..t4 (Docs/Guides/measurement.md): seconds of
    /// <see cref="Stopwatch"/>, monotonic and safe to read from any thread. Every stage timestamp
    /// uses this clock so that later stamps can be subtracted from t1.
    /// </summary>
    public static class MotionClock
    {
        public static double Seconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
