using Fusion;
using VirtualLive.Network;

namespace VirtualLive.Network.Roles
{
    /// <summary>
    /// One pose packet as an RPC argument: the codec's bytes in a fixed buffer and their count.
    /// A fixed-size network struct is read by Fusion straight into the argument, so receiving does
    /// not allocate (an array argument would allocate a new array per RPC). The whole buffer is
    /// sent whatever the packet's length: 4 + <see cref="Capacity"/> = 396 bytes of RPC payload,
    /// under <c>RpcAttribute.MaxPayloadSize</c> (512 in Fusion 2.1.4).
    /// </summary>
    public unsafe struct PosePayload : INetworkStruct
    {
        public const int Capacity = PosePacketCodec.MaxPacketSize;

        public int Length;
        public fixed byte Bytes[Capacity];
    }

    /// <summary>
    /// Carries pose packets between the role clients: one static RPC on the unreliable channel
    /// (issue #19 decision 1 "가", ADR-0004), so a lost pose is never resent and never holds up a
    /// newer one. Static, so no network object has to be spawned; it reaches every other client in
    /// the session and is not invoked on the sender. Woven by Fusion: this assembly is listed in
    /// <c>NetworkProjectConfig.AssembliesToWeave</c>.
    /// </summary>
    public sealed class PoseRelay : SimulationBehaviour
    {
        [Rpc(Channel = RpcChannel.Unreliable, InvokeLocal = false)]
        public static RpcInvokeInfo RpcPose(NetworkRunner runner, PosePayload payload)
        {
            RoleSession.Deliver(runner, payload);
            return default;
        }
    }
}
