using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Network;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 원격 포즈의 지터 버퍼와 보간(#185, ARCHITECTURE.md "원격 포즈").
    // 가짜 시계 위에서 정한 타임라인을 돌린다: 오퍼레이터가 30 fps로 보내고(t1), 패킷이 t1 + 30 ms에
    // 닿고(t5), 원격 무대가 30 fps로 읽는다. 흔들림은 PacketImpairment(고정 시드)로 넣는다.
    public sealed class RemotePoseMotionSourceTests
    {
        const double Fps = 30.0;
        const double T0 = 100.0;      // 오퍼레이터의 첫 t1(MotionClock 초)
        const double Transit = 0.03;  // 흔들림 없는 전송 시간(t5 − t1)
        const string OperatorId = "bvh-recorded";

        static readonly HumanBodyBones[] MovingBones =
        {
            HumanBodyBones.Spine, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightLowerLeg, HumanBodyBones.Head,
        };

        sealed class FakeClock
        {
            public double Now;
        }

        // 오퍼레이터의 클린업을 거친 춤 비슷한 자세: 뼈마다 다른 주기의 흔들림(최대 약 14°/프레임).
        static void Pose(double t, MotionFrame frame)
        {
            for (var i = 0; i < MotionFrame.BoneCount; i++) frame.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
            var s = (float)t;
            frame.SetBone(HumanBodyBones.Spine, Quaternion.Euler(10f * Mathf.Sin(2f * Mathf.PI * 0.5f * s), 20f * Mathf.Sin(2f * Mathf.PI * 0.3f * s), 0f), 1f);
            frame.SetBone(HumanBodyBones.LeftUpperArm, Quaternion.AngleAxis(70f * Mathf.Sin(2f * Mathf.PI * 0.8f * s), Vector3.forward), 1f);
            frame.SetBone(HumanBodyBones.RightLowerLeg, Quaternion.AngleAxis(50f * Mathf.Sin(2f * Mathf.PI * 1.3f * s + 1f), Vector3.right), 1f);
            frame.SetBone(HumanBodyBones.Head, Quaternion.AngleAxis(30f * Mathf.Sin(2f * Mathf.PI * 1.1f * s), Vector3.up), 1f);
            frame.HipsPosition = new Vector3(0f, 1f + 0.05f * Mathf.Sin(2f * Mathf.PI * s), 0.2f * s);
            frame.Face.HasData = true;
            frame.Face.BlendShapes[0] = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * 0.7f * s);
        }

        // 오퍼레이터가 보낸 패킷 count개와, 받는 쪽이 읽어 낼 값(양자화된 프레임).
        sealed class Stream
        {
            public readonly byte[][] Packets;
            public readonly MotionFrame[] Decoded;

            public Stream(int count)
            {
                Packets = new byte[count][];
                Decoded = new MotionFrame[count];
                var frame = new MotionFrame { SourceId = OperatorId };
                var buffer = new byte[PosePacketCodec.MaxPacketSize];
                for (var k = 0; k < count; k++)
                {
                    Pose(k / Fps, frame);
                    frame.SourceTime = 5000.0 + k / Fps;
                    frame.ReceiveTime = T1(k);
                    Assert.That(PosePacketCodec.TryWrite(frame, (uint)k, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
                    Packets[k] = buffer.AsSpan(0, length).ToArray();
                    Decoded[k] = new MotionFrame();
                    Assert.That(PosePacketCodec.TryRead(Packets[k], Decoded[k], out _, out _), Is.True);
                }
            }

            public static double T1(int k) => T0 + k / Fps;
        }

        static double AngleDegrees(Quaternion a, Quaternion b)
        {
            var dot = Math.Abs((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z + (double)a.w * b.w);
            return 2.0 * Math.Acos(Math.Min(1.0, dot)) * 180.0 / Math.PI;
        }

        static double MaxBoneAngle(MotionFrame a, MotionFrame b)
        {
            var max = 0.0;
            for (var i = 0; i < MotionFrame.BoneCount; i++) max = Math.Max(max, AngleDegrees(a.BoneRotations[i], b.BoneRotations[i]));
            return max;
        }

        // 입력의 30 fps 한 프레임 회전 변화(이웃 패킷 사이, 받는 쪽이 보는 양자화된 값) 중 최대.
        static double InputMaxStep(Stream stream)
        {
            var max = 0.0;
            for (var k = 1; k < stream.Decoded.Length; k++) max = Math.Max(max, MaxBoneAngle(stream.Decoded[k - 1], stream.Decoded[k]));
            return max;
        }

        static RemotePoseMotionSource NewSource(FakeClock clock) =>
            new RemotePoseMotionSource(clock: () => clock.Now);

        /// <summary>
        /// 읽는 시각마다 그때까지 닿은 패킷(t1 + Transit, skip이 true인 것은 빼고)을 넣고 한 번 읽는다.
        /// onRead(읽은 번호, 읽은 시각, 읽었는지, 출력).
        /// </summary>
        static void Run(RemotePoseMotionSource source, FakeClock clock, Stream stream, IList<double> readTimes,
            Func<int, bool> skip, Action<int, double, bool, MotionFrame> onRead)
        {
            var output = new MotionFrame();
            var next = 0;
            for (var r = 0; r < readTimes.Count; r++)
            {
                var now = readTimes[r];
                while (next < stream.Packets.Length && Stream.T1(next) + Transit <= now)
                {
                    if (skip == null || !skip(next))
                    {
                        clock.Now = Stream.T1(next) + Transit;
                        source.Push(stream.Packets[next], clock.Now);
                    }
                    next++;
                }
                clock.Now = now;
                var got = source.TryReadLatest(output);
                onRead(r, now, got, output);
            }
        }

        static List<double> ReadTimes(double start, double seconds, double phase)
        {
            var times = new List<double>();
            for (var j = 0; j < seconds * Fps; j++) times.Add(start + j / Fps + phase);
            return times;
        }

        sealed class StepMeter
        {
            readonly MotionFrame _previous = new MotionFrame();
            bool _has;
            public double Max;
            public int Reads;

            public void Add(MotionFrame output)
            {
                if (_has) Max = Math.Max(Max, MaxBoneAngle(_previous, output));
                _previous.CopyFrom(output);
                _has = true;
                Reads++;
            }
        }

        // 흔들림 없음: 출력은 입력과 같은 자세이고, 시각이 전송 시간 + 재생 지연만큼 늦다.
        [Test]
        public void NoJitter_OutputIsInputDelayedByTransitAndPlayoutDelay()
        {
            var clock = new FakeClock();
            var stream = new Stream(90);
            using var source = NewSource(clock);
            var lag = Transit + RemotePoseMotionSource.AutoDelayFrames / Fps;
            var reads = new List<double>();
            for (var k = 0; k < 80; k++) reads.Add(Stream.T1(k) + lag + 1e-9); // 부동소수 오차로 재생 시각이 패킷 바로 앞에 서지 않게
            var worstPose = 0.0;
            var worstTime = 0.0;
            Run(source, clock, stream, reads, null, (r, now, got, output) =>
            {
                Assert.That(got, Is.True, $"read {r}");
                worstTime = Math.Max(worstTime, Math.Abs(now - output.ReceiveTime - lag - 1e-9));
                worstPose = Math.Max(worstPose, MaxBoneAngle(output, stream.Decoded[r]));
                Assert.That(output.SourceTime, Is.EqualTo(stream.Decoded[r].SourceTime).Within(1e-6));
                Assert.That(output.SourceId, Is.EqualTo(RemotePoseMotionSource.DefaultSourceId));
                Assert.That(Vector3.Distance(output.HipsPosition, stream.Decoded[r].HipsPosition), Is.LessThan(1e-4f));
            });
            TestContext.WriteLine($"no jitter: lag {lag * 1000:F1} ms, worst time error {worstTime * 1e6:F3} us, worst pose error {worstPose:F4} deg, playout delay {source.EffectivePlayoutDelay * 1000:F2} ms");
            Assert.That(worstTime, Is.LessThan(1e-6));
            Assert.That(worstPose, Is.LessThan(0.05)); // float 쿼터니언 두 개의 각도는 0.03° 아래를 가리지 못한다
            Assert.That(source.EffectivePlayoutDelay, Is.EqualTo(2.0 / Fps).Within(1e-6));
            Assert.That(source.OperatorSourceId, Is.EqualTo(OperatorId));
            var stats = source.Stats;
            Assert.That(stats.Late + stats.Discarded, Is.Zero);
            Assert.That(stats.TransitFloor, Is.EqualTo(Transit).Within(1e-6)); // t1은 패킷에서 µs로 반올림된다
        }

        // ±20 ms 흔들림: 30 fps 한 프레임 회전 변화가 입력의 그것보다 크지 않다.
        [Test]
        public void Jitter20Ms_FrameStepIsNotLargerThanInput()
        {
            var clock = new FakeClock();
            var stream = new Stream(400);
            using var source = NewSource(clock);
            source.Impairment = new PacketImpairment(185) { Delay = 0.02, Jitter = 0.02 };
            var meter = new StepMeter();
            var started = false;
            var falseAfterStart = 0;
            Run(source, clock, stream, ReadTimes(T0 + 0.1, 12.0, 0.013), null, (r, now, got, output) =>
            {
                if (!got)
                {
                    if (started) falseAfterStart++;
                    return;
                }
                started = true;
                meter.Add(output);
            });
            var input = InputMaxStep(stream);
            var stats = source.Stats;
            TestContext.WriteLine($"jitter ±20 ms: input max step {input:F3} deg, output max step {meter.Max:F3} deg, reads {meter.Reads}, " +
                $"late {stats.Late}, depth avg {stats.DepthAverage:F2} max {stats.DepthMax}, transit floor {stats.TransitFloor * 1000:F1} ms, lag {source.PlayoutLag * 1000:F1} ms");
            Assert.That(meter.Max, Is.LessThanOrEqualTo(input + 1e-3));
            Assert.That(stats.Late, Is.Zero);
            Assert.That(falseAfterStart, Is.Zero);
        }

        // 5% 잃음과 5% 순서 바꿈: 잃은 패킷은 이웃끼리 보간하고 잠깐 비면 재생 시각을 붙잡아, 한 프레임 변화가
        // 입력의 것에 지연을 줄이는 재생 속도(102%)를 곱한 값을 넘지 않는다.
        [Test]
        public void Loss5PercentAndReorder_DoesNotPop()
        {
            var clock = new FakeClock();
            var stream = new Stream(700);
            using var source = NewSource(clock);
            var impairment = new PacketImpairment(185) { Delay = 0.01, Jitter = 0.01, Loss = 0.05, Reorder = 0.05 };
            source.Impairment = impairment;
            var meter = new StepMeter();
            Run(source, clock, stream, ReadTimes(T0 + 0.1, 22.0, 0.013), null, (r, now, got, output) =>
            {
                if (got) meter.Add(output);
            });
            var input = InputMaxStep(stream);
            var stats = source.Stats;
            TestContext.WriteLine($"loss 5% reorder 5%: input max step {input:F3} deg, output max step {meter.Max:F3} deg, reads {meter.Reads}, " +
                $"lost {impairment.Lost}, reordered {stats.Reordered}, late {stats.Late}, discarded {stats.Discarded}, depth avg {stats.DepthAverage:F2} max {stats.DepthMax}");
            Assert.That(impairment.Lost, Is.GreaterThan(10));
            Assert.That(stats.Reordered, Is.GreaterThan(10));
            Assert.That(meter.Max, Is.LessThanOrEqualTo(input * (1 + RemotePoseMotionSource.LagShrinkRate) + 1e-3));
        }

        // 0.5초 끊김: 버퍼가 비면 false, 상태는 Stalled. 돌아오면 Receiving이고 다시 입력을 따라간다.
        [Test]
        public void HalfSecondOutage_ReturnsFalseThenRecovers()
        {
            var clock = new FakeClock();
            var stream = new Stream(220);
            using var source = NewSource(clock);
            const double gapStart = 1.5, gapEnd = 2.0;
            bool InGap(int k) => k / Fps >= gapStart && k / Fps < gapEnd;
            var target = Transit + RemotePoseMotionSource.AutoDelayFrames / Fps;
            var falses = 0;
            var falsesOutsideGap = 0;
            var stalledSeen = false;
            var worstAfter = 0.0;
            var expected = new MotionFrame();
            Run(source, clock, stream, ReadTimes(T0 + 0.2, 6.8, 0.013), InGap, (r, now, got, output) =>
            {
                var t = now - T0;
                if (source.Status == MotionSourceStatus.Stalled) stalledSeen = true;
                if (!got)
                {
                    falses++;
                    if (t < gapStart + target || t > gapEnd + target + 0.1) falsesOutsideGap++;
                    return;
                }
                if (t > gapEnd + 0.5)
                {
                    Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving), $"t {t:F3}");
                    Pose(output.ReceiveTime - T0, expected);
                    worstAfter = Math.Max(worstAfter, MaxBoneAngle(output, expected));
                }
            });
            TestContext.WriteLine($"0.5 s outage: false reads {falses}, outside the gap {falsesOutsideGap}, worst pose error after recovery {worstAfter:F3} deg, " +
                $"lag at end {source.PlayoutLag * 1000:F1} ms (target {target * 1000:F1})");
            Assert.That(stalledSeen, Is.True);
            Assert.That(falses, Is.GreaterThanOrEqualTo(8));
            Assert.That(falsesOutsideGap, Is.Zero);
            Assert.That(worstAfter, Is.LessThan(1.0));
            Assert.That(source.PlayoutLag, Is.EqualTo(target).Within(1e-6), "lag shrinks back to the target");
        }

        [Test]
        public void Status_FollowsTheInputRules()
        {
            var clock = new FakeClock { Now = 50.0 };
            var stream = new Stream(2);
            var source = NewSource(clock);
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            source.Push(stream.Packets[0], clock.Now);
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            clock.Now += RemotePoseMotionSource.DefaultStallTimeout.TotalSeconds - 0.01;
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            clock.Now += 0.02;
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            source.Push(stream.Packets[1], clock.Now);
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Receiving));
            source.Dispose();
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            Assert.That(source.Push(stream.Packets[1], clock.Now), Is.False);
            Assert.That(source.TryReadLatest(new MotionFrame()), Is.False);
        }

        [Test]
        public void EmptyBuffer_ReturnsFalseAndLeavesTheFrame()
        {
            var clock = new FakeClock { Now = T0 };
            using var source = NewSource(clock);
            var output = new MotionFrame { SourceId = "kept", Sequence = 42 };
            Assert.That(source.TryReadLatest(output), Is.False);
            Assert.That(output.SourceId, Is.EqualTo("kept"));
            Assert.That(output.Sequence, Is.EqualTo(42u));
        }

        // 순서가 바뀐 패킷은 재생 시각 전이면 제자리에, 지났으면 늦은 것으로 버린다. 중복과 깨진 바이트는 버린다.
        [Test]
        public void OutOfOrderDuplicateLateAndBadPackets_AreSortedOrDropped()
        {
            var clock = new FakeClock();
            var stream = new Stream(10);
            using var source = NewSource(clock);
            source.PlayoutDelay = 0.1;
            clock.Now = Stream.T1(2) + Transit;
            source.Push(stream.Packets[0], clock.Now);
            source.Push(stream.Packets[2], clock.Now);
            source.Push(stream.Packets[1], clock.Now); // 순서 바뀜, 아직 늦지 않음
            source.Push(stream.Packets[2], clock.Now); // 중복
            source.Push(new byte[] { 1, 2, 3 }, clock.Now); // 깨진 바이트
            var stats = source.Stats;
            Assert.That(stats.Reordered, Is.EqualTo(1));
            Assert.That(stats.Discarded, Is.EqualTo(2));
            Assert.That(stats.Received, Is.EqualTo(4));

            // 재생 시각을 패킷 1의 t1 + 반 프레임에 둔다: 1과 2 사이의 보간이어야 한다.
            var output = new MotionFrame();
            clock.Now = Stream.T1(1) + 0.5 / Fps + Transit + 0.1;
            Assert.That(source.TryReadLatest(output), Is.True);
            Assert.That(output.ReceiveTime, Is.EqualTo(Stream.T1(1) + 0.5 / Fps).Within(1e-6)); // t1은 µs 단위
            var mid = Quaternion.Slerp(stream.Decoded[1].GetRotation(HumanBodyBones.LeftUpperArm),
                stream.Decoded[2].GetRotation(HumanBodyBones.LeftUpperArm), 0.5f);
            Assert.That(AngleDegrees(output.GetRotation(HumanBodyBones.LeftUpperArm), mid), Is.LessThan(0.01));

            // 재생 시각이 지난 패킷 0이 다시 오면 늦은 것으로 버린다.
            source.Push(stream.Packets[0], clock.Now);
            Assert.That(source.Stats.Late, Is.EqualTo(1));
            Assert.That(source.TryReadLatest(output), Is.False, "nothing changed since the previous read");
        }

        // 한쪽에만 있는 뼈와 얼굴은 섞지 않고 그 값을 쓴다. 외삽하지 않는다.
        [Test]
        public void BoneOnOneSideOnly_IsNotMixed_AndNoExtrapolation()
        {
            var clock = new FakeClock();
            var a = new MotionFrame { SourceId = OperatorId, ReceiveTime = T0 };
            var b = new MotionFrame { SourceId = OperatorId, ReceiveTime = T0 + 0.1 };
            a.SetBone(HumanBodyBones.LeftHand, Quaternion.Euler(0f, 40f, 0f), 1f);   // a에만
            b.SetBone(HumanBodyBones.RightHand, Quaternion.Euler(30f, 0f, 0f), 0.8f); // b에만
            a.SetBone(HumanBodyBones.Neck, Quaternion.Euler(0f, 0f, 0f), 1f);
            b.SetBone(HumanBodyBones.Neck, Quaternion.Euler(0f, 0f, 60f), 0.5f);
            b.Face.HasData = true;
            b.Face.BlendShapes[3] = 0.6f;
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            using var source = NewSource(clock);
            source.PlayoutDelay = 0.05;
            Assert.That(PosePacketCodec.TryWrite(a, 1, MotionSourceStatus.Receiving, buffer, out var la), Is.True);
            source.Push(buffer.AsSpan(0, la), T0);
            Assert.That(PosePacketCodec.TryWrite(b, 2, MotionSourceStatus.Receiving, buffer, out var lb), Is.True);
            source.Push(buffer.AsSpan(0, lb), T0 + 0.1);

            var output = new MotionFrame();
            clock.Now = T0 + 0.075 + 0.05; // 전송 0, 지연 0.05 → 재생 시각 T0 + 0.075, 가중치 0.75
            Assert.That(source.TryReadLatest(output), Is.True);
            Assert.That(AngleDegrees(output.GetRotation(HumanBodyBones.LeftHand), Quaternion.Euler(0f, 40f, 0f)), Is.LessThan(0.5));
            Assert.That(output.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));
            Assert.That(AngleDegrees(output.GetRotation(HumanBodyBones.RightHand), Quaternion.Euler(30f, 0f, 0f)), Is.LessThan(0.5));
            Assert.That(output.GetConfidence(HumanBodyBones.RightHand), Is.EqualTo(0.8f).Within(1f / 255f));
            Assert.That(AngleDegrees(output.GetRotation(HumanBodyBones.Neck), Quaternion.Euler(0f, 0f, 45f)), Is.LessThan(0.5));
            Assert.That(output.GetConfidence(HumanBodyBones.Neck), Is.EqualTo(0.625f).Within(0.01f));
            Assert.That(output.Face.HasData, Is.True);
            Assert.That(output.Face.BlendShapes[3], Is.EqualTo(0.6f).Within(1f / 255f));
            Assert.That(output.GetConfidence(HumanBodyBones.Hips), Is.Zero);

            // 재생 시각이 가장 새 패킷을 지나면 그 패킷을 한 번 그대로 내고, 그 뒤는 false다(밀지 않는다).
            clock.Now = T0 + 0.5;
            Assert.That(source.TryReadLatest(output), Is.True);
            Assert.That(AngleDegrees(output.GetRotation(HumanBodyBones.Neck), Quaternion.Euler(0f, 0f, 60f)), Is.LessThan(0.5));
            Assert.That(output.ReceiveTime, Is.EqualTo(T0 + 0.1).Within(1e-6));
            clock.Now = T0 + 0.6;
            Assert.That(source.TryReadLatest(output), Is.False);
        }

        // 메운 프레임 표시가 켜진 패킷은 버퍼에 넣지 않고 끊김 판정도 새로 하지 않는다(원격 클린업이 메운다).
        [Test]
        public void FilledPacket_IsCountedButNotBuffered()
        {
            var clock = new FakeClock { Now = T0 };
            var frame = new MotionFrame { SourceId = OperatorId, ReceiveTime = T0, IsFilled = true };
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            Assert.That(PosePacketCodec.TryWrite(frame, 1, MotionSourceStatus.Stalled, buffer, out var length), Is.True);
            using var source = NewSource(clock);
            Assert.That(source.Push(buffer.AsSpan(0, length), clock.Now), Is.False);
            Assert.That(source.Stats.Filled, Is.EqualTo(1));
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Waiting));
            Assert.That(source.OperatorStatus, Is.EqualTo(MotionSourceStatus.Stalled));
            clock.Now += 1.0;
            Assert.That(source.TryReadLatest(new MotionFrame()), Is.False);
        }

        // 자동 재생 지연은 패킷 간격의 2배를 따라가고, 정한 값으로 바꿀 수 있다.
        [Test]
        public void PlayoutDelay_DefaultsToTwoFrameIntervals_AndCanBeSet()
        {
            var clock = new FakeClock();
            using var source = NewSource(clock);
            Assert.That(source.EffectivePlayoutDelay, Is.EqualTo(2.0 / 30.0).Within(1e-9));
            var frame = new MotionFrame { SourceId = OperatorId };
            var output = new MotionFrame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            for (var k = 0; k < 120; k++)
            {
                Pose(k / 60.0, frame);
                frame.ReceiveTime = T0 + k / 60.0;
                Assert.That(PosePacketCodec.TryWrite(frame, (uint)k, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
                clock.Now = frame.ReceiveTime + Transit;
                source.Push(buffer.AsSpan(0, length), clock.Now);
                source.TryReadLatest(output);
            }
            Assert.That(source.FrameInterval, Is.EqualTo(1.0 / 60.0).Within(1e-4));
            Assert.That(source.EffectivePlayoutDelay, Is.EqualTo(2.0 / 60.0).Within(2e-4));
            source.PlayoutDelay = 0.2;
            Assert.That(source.EffectivePlayoutDelay, Is.EqualTo(0.2));
        }

        // 흉내는 시드가 같으면 같은 타임라인을 만든다.
        [Test]
        public void PacketImpairment_IsDeterministicForASeed()
        {
            string Timeline(int seed)
            {
                var impairment = new PacketImpairment(seed) { Delay = 0.02, Jitter = 0.02, Loss = 0.1, Reorder = 0.1 };
                var packet = new byte[8];
                var output = new byte[PosePacketCodec.MaxPacketSize];
                var text = new System.Text.StringBuilder();
                for (var k = 0; k < 200; k++)
                {
                    packet[0] = (byte)k;
                    impairment.Submit(packet, k / Fps);
                    while (impairment.TryDequeue(k / Fps, output, out var length, out var arrival))
                        text.Append(output[0]).Append('@').Append(arrival.ToString("F4")).Append(' ');
                }
                Assert.That(impairment.Lost, Is.InRange(5, 40));
                return text.ToString();
            }
            Assert.That(Timeline(7), Is.EqualTo(Timeline(7)));
            Assert.That(Timeline(7), Is.Not.EqualTo(Timeline(8)));
        }

        // 불변식 5: 패킷 넣기, 읽기, 상태, 통계가 할당하지 않는다(흉내를 거칠 때도).
        [Test]
        public void PushAndRead_DoNotAllocate()
        {
            var clock = new FakeClock();
            var stream = new Stream(400);
            using var source = NewSource(clock);
            source.Impairment = new PacketImpairment(3) { Delay = 0.01, Jitter = 0.02, Loss = 0.05, Reorder = 0.05 };
            var output = new MotionFrame();
            var packet = 0;
            void Step(double now)
            {
                while (packet < stream.Packets.Length && Stream.T1(packet) + Transit <= now)
                {
                    clock.Now = Stream.T1(packet) + Transit;
                    source.Push(stream.Packets[packet], clock.Now);
                    packet++;
                }
                clock.Now = now;
                source.TryReadLatest(output);
                _ = source.Status;
                _ = source.Stats;
            }
            for (var j = 0; j < 90; j++) Step(T0 + 0.1 + j / Fps);
            Assert.That(() =>
            {
                for (var j = 90; j < 360; j++) Step(T0 + 0.1 + j / Fps);
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
