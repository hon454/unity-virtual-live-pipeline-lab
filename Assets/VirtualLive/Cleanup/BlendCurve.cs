namespace VirtualLive.Cleanup
{
    /// <summary>
    /// The one blend curve every cleanup blend uses (<see cref="MotionCleanup"/>, <see cref="StandbyLayer"/>).
    /// </summary>
    static class BlendCurve
    {
        /// <summary>
        /// Smoothstep from 0 at <paramref name="start"/> to 1 after <paramref name="seconds"/>. Its
        /// steepest slope is 1.5 / <paramref name="seconds"/>. A NaN start (no blend) or a length of 0
        /// or less gives 1; a time before the start gives 0.
        /// </summary>
        public static float Smoothstep(double start, double now, float seconds)
        {
            if (double.IsNaN(start) || seconds <= 0f) return 1f;
            var t = (now - start) / seconds;
            if (!(t > 0.0)) return 0f;
            if (t >= 1.0) return 1f;
            var x = (float)t;
            return x * x * (3f - 2f * x);
        }
    }
}
