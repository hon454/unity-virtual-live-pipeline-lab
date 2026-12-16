using System;

namespace VirtualLive.Input
{
    /// <summary>Connection state an input source reports to cleanup and the operator console.</summary>
    public enum MotionSourceStatus
    {
        /// <summary>Started but no frame has arrived yet.</summary>
        Waiting,

        /// <summary>Frames are arriving.</summary>
        Receiving,

        /// <summary>Frames arrived before but stopped; the last frame is still readable.</summary>
        Stalled,

        /// <summary>The source failed to start or was disposed.</summary>
        Stopped,
    }

    /// <summary>
    /// One input source. Each device or tracker gets one thin adapter that implements this and
    /// converts its own format into <see cref="MotionFrame"/> (invariants 1 and 2).
    /// Implementations receive on any thread but are read from the main thread in Update.
    /// No member may throw because the input went bad (invariant 5).
    /// </summary>
    public interface IMotionSource : IDisposable
    {
        /// <summary>Stable ID copied into every frame's <see cref="MotionFrame.SourceId"/>.</summary>
        string SourceId { get; }

        /// <summary>Current state, evaluated at the time of the call.</summary>
        MotionSourceStatus Status { get; }

        /// <summary>
        /// Copies the newest frame into <paramref name="destination"/>.
        /// Returns false and leaves <paramref name="destination"/> untouched when no frame has
        /// arrived since the previous call; the caller keeps the pose it already has.
        /// </summary>
        bool TryReadLatest(MotionFrame destination);
    }
}
