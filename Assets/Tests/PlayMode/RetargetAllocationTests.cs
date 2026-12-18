using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 이슈 #245(불변식 5의 프레임당 할당 없음): HumanoidRetargeter.Update 한 번 전체(클린업 읽기 → 리그 → GetHumanPose →
    // 목표마다 SetHumanPose → 손 위치 → 엉덩이 보정)가 관리 메모리를 할당하지 않는지 무대의 두 VRM 아바타로 잰다.
    // 손 위치(HandPlacement)는 따로 EditMode에서 재지만(HandPlacementTests), 여기서는 실제 아바타의 보정과 머리 크기로
    // 넣은 목표에서 모든 단계를 한 번에 돈다.
    public sealed class RetargetAllocationTests
    {
        // 자세 하나를 이만큼 읽은 뒤 다음 자세로 넘긴다(클린업 스무딩이 따라가고 손 위치가 움직일 시간).
        const int FramesPerPose = 30;
        const double SourceStep = 1.0 / 60.0;

        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // 웹캠 자세 다섯을 미리 MotionFrame으로 바꿔 두고, 읽을 때마다 복사만 해 시퀀스와 원본 시각을 올린다(입력 쪽은
        // 할당하지 않는다). 손을 얼굴 옆에 두는 자세가 섞여 있어 손 위치가 실제로 손을 옮긴다.
        sealed class CyclingSource : IMotionSource
        {
            readonly MotionFrame[] _poses;
            int _read;

            public CyclingSource(MotionFrame[] poses) => _poses = poses;

            public string SourceId => "webcam";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.CopyFrom(_poses[_read / FramesPerPose % _poses.Length]);
                _read++;
                destination.SourceId = SourceId;
                destination.Sequence = (uint)_read;
                destination.SourceTime = _read * SourceStep;
                destination.ReceiveTime = MotionClock.Seconds;
                return true;
            }

            public void Dispose() { }
        }

        static MotionFrame[] PoseFrames()
        {
            var id = Encoding.UTF8.GetBytes("webcam");
            var converter = new WebcamFrameConverter();
            var webcam = new WebcamFrame();
            var poses = (WebcamArmPoses.Pose[])Enum.GetValues(typeof(WebcamArmPoses.Pose));
            var frames = new MotionFrame[poses.Length];
            for (var i = 0; i < poses.Length; i++)
            {
                var packet = WebcamArmPoses.Stamp(WebcamArmPoses.Packet(poses[i], WebcamArmPoses.DepthRatioHigh), i, 0.0);
                Assert.That(WebcamPacket.TryRead(packet, id, webcam), Is.True, $"{poses[i]} packet");
                frames[i] = new MotionFrame();
                converter.Convert(webcam, frames[i]);
            }
            return frames;
        }

        [UnityTest]
        public IEnumerator Update_WholeFrameOnStageAvatars_DoesNotAllocate()
        {
            var host = new GameObject("RetargetAllocationTest");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = new CyclingSource(PoseFrames());
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));

            var retargeter = bootstrap.Retargeter;
            Assert.That(retargeter.PlaceHands, Is.True);
            Assert.That(retargeter.Cleanup.Enabled, Is.True);
            Assert.That(retargeter.TargetCount, Is.EqualTo(bootstrap.Rig.Avatars.Count));
            var roots = new Transform[bootstrap.Rig.Avatars.Count];
            for (var i = 0; i < roots.Length; i++)
            {
                roots[i] = bootstrap.Rig.Avatars[i].Instance.transform;
                var name = bootstrap.Rig.Avatars[i].Spec.Name;
                Assert.That(retargeter.TryGetCalibration(roots[i], out _), Is.True, $"{name} calibrated: hips step runs");
                Assert.That(retargeter.TryGetHeadShape(roots[i], out _), Is.True, $"{name} head: hands step runs");
            }

            // Unity가 부르는 Update 그 자체를 부른다(Apply는 클린업 읽기를 건너뛴다).
            var method = typeof(HumanoidRetargeter).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "HumanoidRetargeter.Update");
            var update = (Action)Delegate.CreateDelegate(typeof(Action), retargeter, method);

            // 한 바퀴 먼저 돌린다: 처음 쓰는 경로의 지연 초기화와 내부 목록의 크기는 프레임당 할당이 아니다.
            var cycle = FramesPerPose * Enum.GetValues(typeof(WebcamArmPoses.Pose)).Length;
            for (var i = 0; i < cycle; i++) update();

            // 할당을 재는 방법(GC.Alloc 프로파일러 기록)이 이 런타임에서 도는지 먼저 본다.
            byte[] probe = null;
            Assert.That(() => { probe = new byte[1024]; }, AllocIs.AllocatingGCMemory(), "GC.Alloc recorder works");
            Assert.That(probe, Is.Not.Null);

            // 한 바퀴(자세 다섯) 동안 Update마다 따로 잰다. GC.GetAllocatedBytesForCurrentThread는 이 런타임에서 Update마다
            // 문자열 하나를 만들게 한 실험에서 0을 내 쓰지 않는다(#245 PR).
            var applied = retargeter.AppliedFrameCount;
            var moved = 0f;
            TestDelegate step = () => update();
            for (var i = 0; i < cycle; i++)
            {
                Assert.That(step, AllocIs.Not.AllocatingGCMemory(), $"Update {i}");
                for (var t = 0; t < roots.Length; t++)
                {
                    retargeter.TryGetHandOffsets(roots[t], out var left, out var right);
                    moved = Mathf.Max(moved, Mathf.Max(Mathf.Abs(left), Mathf.Abs(right)));
                }
            }

            Assert.That(retargeter.AppliedFrameCount - applied, Is.EqualTo(cycle), "every Update applied a frame");
            Assert.That(moved, Is.GreaterThan(0f), "hand placement moved a hand during the measured frames");
        }
    }
}
