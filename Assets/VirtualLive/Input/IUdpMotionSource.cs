namespace VirtualLive.Input
{
    /// <summary>
    /// An input source that listens on a UDP port of this machine. Adapters that receive over UDP
    /// implement this next to <see cref="IMotionSource"/>, so code outside the adapters (the VMC output's
    /// self-loop check) can ask for the port without knowing the adapter type (invariants 1 and 2, #281).
    /// Sources that do not listen on a port do not implement it.
    /// </summary>
    public interface IUdpMotionSource : IMotionSource
    {
        /// <summary>Bound UDP port, kept after Dispose; 0 only when the port could not be opened.</summary>
        int Port { get; }
    }
}
