using Fusion;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using VirtualLive.Network;

namespace VirtualLive.Tests
{
    // 가장 큰 포즈 패킷이 비신뢰 RPC 한 번에 실리는지 SDK의 실제 한도로 확인한다(#184, ADR-0004).
    // SDK 없이 도는 EditMode 테스트(PosePacketCodecTests)는 같은 값을 상수로 옮겨 둔다.
    public sealed class PosePacketPayloadTests
    {
        [Test]
        public void MaxPosePacket_FitsRpcPayload()
        {
            Assert.That(RpcAttribute.MaxPayloadSize, Is.EqualTo(512), "SDK가 바뀌면 ARCHITECTURE \"포즈 패킷\"의 한도를 고친다");
            Assert.That(PosePacketCodec.MaxPacketSize, Is.LessThan(RpcAttribute.MaxPayloadSize));
        }
    }
}
