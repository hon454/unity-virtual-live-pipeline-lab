using Fusion;

namespace VirtualLive.Network.Roles
{
    /// <summary>
    /// One cut command: the director's live shot (<c>StageShot</c> as a number), the number of the
    /// cut that made it live, and when the director cut (its <c>MotionClock</c>, seconds). A repeated
    /// announcement carries the same sequence and time. 16 bytes of RPC payload.
    /// </summary>
    public struct CutCommand : INetworkStruct
    {
        public int Shot;
        public uint Sequence;
        public double CutTime;
    }

    /// <summary>
    /// Carries the director's cuts to the operator: one static RPC on the reliable channel
    /// (ARCHITECTURE.md "역할 세션"). A cut is a state change the operator's stage must not miss,
    /// unlike a pose that the next one replaces, so it is resent until it arrives and in order.
    /// Late joiners get the live shot from the director's repeated announcement
    /// (<see cref="DirectorCutBeacon"/>). Static: no network object to spawn; reaches every other
    /// client and is not invoked on the sender. Woven by Fusion like <see cref="PoseRelay"/>.
    /// </summary>
    public sealed class CutRelay : SimulationBehaviour
    {
        [Rpc(Channel = RpcChannel.Reliable, InvokeLocal = false)]
        public static RpcInvokeInfo RpcCut(NetworkRunner runner, CutCommand cut)
        {
            RoleSession.DeliverCut(runner, cut);
            return default;
        }
    }
}
