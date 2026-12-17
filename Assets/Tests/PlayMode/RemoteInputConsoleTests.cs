using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Network;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 디렉터 무대(#186)의 콘솔 입력 칸은 원격 입력의 ID(remote:<오퍼레이터 소스 ID>)와 상태를 보인다.
    // ID는 첫 패킷이 와서야 정해지므로 같은 소스에서 ID가 바뀌어도 칸이 따라간다. Fusion 없이 돈다.
    public sealed class RemoteInputConsoleTests
    {
        GameObject _go;

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.Destroy(_go);
        }

        [UnityTest]
        public IEnumerator Console_ShowsRemoteIdAndStatus_AfterTheFirstPacket()
        {
            _go = new GameObject("RemoteInputConsoleTest");
            var stage = _go.AddComponent<StageBootstrap>();
            stage.BuildOnStart = false;
            var input = new RemoteStageInput();
            stage.MotionSource = input;
            var console = PlayModeTestSupport.AddConsole(_go);
            yield return null;
            var section = console.GetSection<SourceSection>();
            console.Tick(null);

            Assert.That(Labels(section), Has.Member("remote"));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Waiting)));

            var frame = new MotionFrame { SourceId = "bvh-recorded", ReceiveTime = MotionClock.Seconds };
            frame.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
            input.Buffer.Push(new System.ReadOnlySpan<byte>(buffer, 0, length), MotionClock.Seconds);
            console.Tick(null);

            Assert.That(Labels(section), Has.Member("remote:bvh-recorded"));
            Assert.That(Labels(section), Has.No.Member("remote"));
            Assert.That(section.StatusLabel, Is.EqualTo(SourceSection.TextOf(MotionSourceStatus.Receiving)));
            stage.MotionSource = null;
            input.Dispose();
        }

        static List<string> Labels(SourceSection section)
        {
            var text = new List<string>();
            section.Root.Query<Label>().ForEach(l => text.Add(l.text));
            return text;
        }
    }
}
