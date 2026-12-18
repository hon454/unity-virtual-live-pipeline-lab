using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Network;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>
    /// PR #268 결정 2: 클린업을 끈 웹캠 입력은 엉덩이 위치가 없다(NaN, ADR-0005). 역할 세션의 포즈 패킷이 그 프레임을
    /// 실어도 디렉터 쪽 아바타가 바닥으로 내려앉지 않고 원점의 선 높이에 선다. 패킷 형식은 버전 1 그대로다.
    /// </summary>
    public class PosePacketMissingHipsTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");
        static readonly Vector3 Standing = new Vector3(0f, MotionFrame.StandingHipsHeight, 0f);

        sealed class WebcamSource : IMotionSource
        {
            readonly WebcamFrameConverter _converter = new WebcamFrameConverter();
            readonly WebcamFrame _frame = new WebcamFrame();
            readonly byte[] _packet = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes"));

            public string SourceId => "webcam";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!WebcamPacket.TryRead(_packet, Encoding.UTF8.GetBytes("webcam"), _frame)) return false;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                return true;
            }

            public void Dispose() { }
        }

        [Test]
        public void CleanupOffWebcamFrame_ArrivesAtStandingHeight()
        {
            var cleanup = new MotionCleanup { Enabled = false };
            var sent = new MotionFrame();
            Assert.That(cleanup.TryRead(new WebcamSource(), 0.0, sent), Is.True);
            Assert.That(float.IsNaN(sent.HipsPosition.y), Is.True, "cleanup off: the webcam gives no hips position");

            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            Assert.That(PosePacketCodec.TryWrite(sent, 1, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
            Assert.That(buffer[4], Is.EqualTo(1), "packet version 1");
            var received = new MotionFrame();
            Assert.That(PosePacketCodec.TryRead(new System.ReadOnlySpan<byte>(buffer, 0, length), received, out _, out _), Is.True);
            Assert.That(Vector3.Distance(received.HipsPosition, Standing), Is.LessThan(0.0006f), received.HipsPosition.ToString("F4"));
        }

        [Test]
        public void WritingAMissingHipsPosition_DoesNotAllocate()
        {
            var frame = new MotionFrame { SourceId = "webcam", HipsPosition = new Vector3(float.NaN, float.NaN, float.NaN) };
            frame.SetBone(HumanBodyBones.Spine, Quaternion.Euler(10f, 0f, 0f), 1f);
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            PosePacketCodec.TryWrite(frame, 1, MotionSourceStatus.Receiving, buffer, out _);
            Assert.That(() => { PosePacketCodec.TryWrite(frame, 2, MotionSourceStatus.Receiving, buffer, out _); },
                AllocIs.Not.AllocatingGCMemory());
        }
    }
}
