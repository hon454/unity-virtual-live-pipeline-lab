using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Network;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 포즈 패킷 코덱(#184, ADR-0004, ARCHITECTURE.md "포즈 패킷").
    public sealed class PosePacketCodecTests
    {
        // Photon Fusion 2.1.4의 RpcAttribute.MaxPayloadSize. SDK 없이 도는 테스트라 값을 옮겨 둔다.
        // SDK가 있으면 Tests.PlayMode.Fusion의 PosePacketPayloadTests가 실제 상수와 비교한다.
        const int FusionRpcMaxPayloadSize = 512;

        static readonly double MaxRotationErrorDegrees = 0.5;

        readonly byte[] _buffer = new byte[PosePacketCodec.MaxPacketSize];

        static MotionFrame FullFrame(string sourceId = "bvh-recorded")
        {
            var frame = new MotionFrame
            {
                SourceId = sourceId,
                Sequence = 99,
                SourceTime = 1_765_000_000.123456, // 벽시계 초(웹캠, BVH 송신기)
                ReceiveTime = 81_234.567891,       // MotionClock 초
                HipsPosition = new Vector3(-1.2345f, 0.9876f, 3.5f),
                IsFilled = false,
            };
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                frame.BoneRotations[i] = Quaternion.Euler(i * 7f, i * -13f, i * 3.5f);
            for (var i = 0; i < MotionFrame.BoneCount; i++)
                frame.BoneConfidence[i] = 0.2f + 0.8f * i / (MotionFrame.BoneCount - 1);
            frame.Face.HasData = true;
            for (var i = 0; i < FaceFrame.BlendShapeCount; i++)
                frame.Face.BlendShapes[i] = i / (float)(FaceFrame.BlendShapeCount - 1);
            frame.Face.HeadRotation = Quaternion.Euler(10f, -25f, 5f);
            frame.Face.Gaze = new Vector3(0.3f, -0.2f, 0.9f).normalized;
            return frame;
        }

        byte[] Encode(MotionFrame frame, uint sequence = 7, MotionSourceStatus status = MotionSourceStatus.Receiving)
        {
            Assert.That(PosePacketCodec.TryWrite(frame, sequence, status, _buffer, out var length), Is.True);
            return _buffer.AsSpan(0, length).ToArray();
        }

        static double AngleDegrees(Quaternion a, Quaternion b)
        {
            // q와 −q는 같은 회전이다.
            var dot = Math.Abs((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z + (double)a.w * b.w);
            return 2.0 * Math.Acos(Math.Min(1.0, dot)) * 180.0 / Math.PI;
        }

        // Shoemake의 균일 무작위 쿼터니언.
        static Quaternion RandomRotation(System.Random random)
        {
            var u1 = random.NextDouble();
            var u2 = random.NextDouble() * 2 * Math.PI;
            var u3 = random.NextDouble() * 2 * Math.PI;
            var a = Math.Sqrt(1 - u1);
            var b = Math.Sqrt(u1);
            return new Quaternion((float)(a * Math.Sin(u2)), (float)(a * Math.Cos(u2)),
                (float)(b * Math.Sin(u3)), (float)(b * Math.Cos(u3)));
        }

        // ---- 크기 ----

        [Test]
        public void MaxPacket_IsUnderFusionRpcPayloadLimit()
        {
            Assert.That(PosePacketCodec.MaxPacketSize, Is.EqualTo(392));
            Assert.That(PosePacketCodec.MaxPacketSize, Is.LessThan(FusionRpcMaxPayloadSize));

            var longest = FullFrame("0123456789abcdef");
            Assert.That(Encode(longest).Length, Is.EqualTo(PosePacketCodec.MaxPacketSize));
            Assert.That(Encode(FullFrame()).Length, Is.EqualTo(388), "모든 뼈 + 얼굴, 소스 ID bvh-recorded");

            var noFace = FullFrame();
            noFace.Face.Clear();
            Assert.That(Encode(noFace).Length, Is.EqualTo(328), "모든 뼈, 얼굴 없음, 소스 ID bvh-recorded");
            Assert.That(PosePacketCodec.GetPacketSize(noFace), Is.EqualTo(328));
        }

        // ---- 왕복 ----

        [Test]
        public void FullFrame_RoundTrips()
        {
            var original = FullFrame();
            original.IsFilled = true;
            var packet = Encode(original, 0xFFFF_FFFEu, MotionSourceStatus.Stalled);

            var decoded = new MotionFrame();
            Assert.That(PosePacketCodec.TryRead(packet, decoded, out var sequence, out var status), Is.True);
            Assert.That(sequence, Is.EqualTo(0xFFFF_FFFEu));
            Assert.That(status, Is.EqualTo(MotionSourceStatus.Stalled));
            Assert.That(decoded.Sequence, Is.EqualTo(0xFFFF_FFFEu), "프레임 시퀀스는 패킷 시퀀스");
            Assert.That(decoded.SourceId, Is.EqualTo("bvh-recorded"));
            Assert.That(decoded.IsFilled, Is.True);
            Assert.That(decoded.SourceTime, Is.EqualTo(original.SourceTime).Within(1e-6));
            Assert.That(decoded.ReceiveTime, Is.EqualTo(original.ReceiveTime).Within(0.5e-6));
            for (var axis = 0; axis < 3; axis++)
                Assert.That(decoded.HipsPosition[axis], Is.EqualTo(original.HipsPosition[axis]).Within(0.0005f + 1e-6f));
            for (var i = 0; i < MotionFrame.BoneCount; i++)
            {
                Assert.That(AngleDegrees(decoded.BoneRotations[i], original.BoneRotations[i]),
                    Is.LessThanOrEqualTo(MaxRotationErrorDegrees), $"bone {i}");
                Assert.That(decoded.BoneConfidence[i], Is.EqualTo(original.BoneConfidence[i]).Within(0.5f / 255f + 1e-6f));
            }
            Assert.That(decoded.Face.HasData, Is.True);
            for (var i = 0; i < FaceFrame.BlendShapeCount; i++)
                Assert.That(decoded.Face.BlendShapes[i], Is.EqualTo(original.Face.BlendShapes[i]).Within(1f / 255f));
            Assert.That(AngleDegrees(decoded.Face.HeadRotation, original.Face.HeadRotation), Is.LessThanOrEqualTo(MaxRotationErrorDegrees));
            Assert.That(Vector3.Angle(decoded.Face.Gaze, original.Face.Gaze), Is.LessThan(0.01f));
            Assert.That(decoded.Face.Gaze.magnitude, Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void RandomRotations_ErrorAtMostHalfDegree()
        {
            var random = new System.Random(184);
            double worst = 0;
            for (var i = 0; i < 100_000; i++)
            {
                var q = RandomRotation(random);
                Assert.That(PosePacketCodec.TryEncodeRotation(q, out var packed), Is.True);
                var error = AngleDegrees(PosePacketCodec.DecodeRotation(packed), q);
                if (error > worst) worst = error;
            }
            TestContext.WriteLine($"smallest-three 10-bit worst error over 100000 rotations: {worst:F4} deg");
            Assert.That(worst, Is.LessThanOrEqualTo(MaxRotationErrorDegrees));
        }

        [Test]
        public void Identity_RoundTripsExactly()
        {
            PosePacketCodec.TryEncodeRotation(Quaternion.identity, out var packed);
            var decoded = PosePacketCodec.DecodeRotation(packed);
            Assert.That(new[] { decoded.x, decoded.y, decoded.z, decoded.w }, Is.EqualTo(new[] { 0f, 0f, 0f, 1f }));
        }

        [Test]
        public void QuaternionAndItsNegation_PackTheSame()
        {
            var random = new System.Random(19);
            for (var i = 0; i < 1000; i++)
            {
                var q = RandomRotation(random);
                var negated = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                PosePacketCodec.TryEncodeRotation(q, out var a);
                PosePacketCodec.TryEncodeRotation(negated, out var b);
                Assert.That(b, Is.EqualTo(a));
            }
        }

        [Test]
        public void BoundaryRotations_RoundTrip()
        {
            var cases = new[]
            {
                Quaternion.identity,
                new Quaternion(0f, 0f, 0f, -1f),                 // −identity
                new Quaternion(1f, 0f, 0f, 0f),                  // x축 180°
                new Quaternion(0f, -1f, 0f, 0f),
                new Quaternion(0f, 0f, 1f, 0f),
                new Quaternion(0.5f, 0.5f, 0.5f, 0.5f),          // 네 성분이 같다
                new Quaternion(-0.5f, 0.5f, -0.5f, 0.5f),
                new Quaternion(0.70710678f, 0.70710678f, 0f, 0f), // 두 성분이 같고 가장 크다
                new Quaternion(0f, 0f, -0.70710678f, 0.70710678f),
                new Quaternion(2f, 0f, 0f, 2f),                  // 정규화하지 않은 입력
                new Quaternion(1e-3f, 0f, 0f, 0f),
            };
            foreach (var q in cases)
            {
                Assert.That(PosePacketCodec.TryEncodeRotation(q, out var packed), Is.True, q.ToString());
                var decoded = PosePacketCodec.DecodeRotation(packed);
                var n = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                var unit = new Quaternion(q.x / n, q.y / n, q.z / n, q.w / n);
                Assert.That(AngleDegrees(decoded, unit), Is.LessThanOrEqualTo(MaxRotationErrorDegrees), q.ToString());
            }
        }

        [Test]
        public void BlendShapes_ErrorAtMostOneStep_AndClamped()
        {
            for (var i = 0; i <= 10_000; i++)
            {
                var v = i / 10_000f;
                Assert.That(PosePacketCodec.DecodeUnit(PosePacketCodec.EncodeUnit(v)), Is.EqualTo(v).Within(1f / 255f));
            }
            Assert.That(PosePacketCodec.EncodeUnit(-0.5f), Is.EqualTo(0));
            Assert.That(PosePacketCodec.EncodeUnit(1.5f), Is.EqualTo(255));
            Assert.That(PosePacketCodec.EncodeUnit(float.NaN), Is.EqualTo(0));
            Assert.That(PosePacketCodec.EncodeUnit(float.PositiveInfinity), Is.EqualTo(255));
        }

        [Test]
        public void HipsPosition_MillimeterSteps_Clamped_NonFiniteIsStandingHeight()
        {
            var decoded = new MotionFrame();
            var frame = FullFrame();

            frame.HipsPosition = new Vector3(32.767f, -32.767f, 0.0004f);
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(decoded.HipsPosition.x, Is.EqualTo(32.767f).Within(1e-4f));
            Assert.That(decoded.HipsPosition.y, Is.EqualTo(-32.767f).Within(1e-4f));
            Assert.That(decoded.HipsPosition.z, Is.EqualTo(0f));

            frame.HipsPosition = new Vector3(100f, -100f, 1f);
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(decoded.HipsPosition.x, Is.EqualTo(PosePacketCodec.HipsRangeMeters).Within(1e-4f));
            Assert.That(decoded.HipsPosition.y, Is.EqualTo(-PosePacketCodec.HipsRangeMeters).Within(1e-4f));

            // 위치가 없으면(ADR-0005) 원점의 선 높이로 쓴다. 0이면 받는 아바타가 바닥으로 내려앉는다(PR #268).
            frame.HipsPosition = new Vector3(1f, float.NaN, 2f);
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(decoded.HipsPosition, Is.EqualTo(new Vector3(0f, MotionFrame.StandingHipsHeight, 0f)));
        }

        [Test]
        public void Gaze_ZeroOrNonFinite_IsSentAsForward()
        {
            var decoded = new MotionFrame();
            var frame = FullFrame();
            foreach (var gaze in new[] { Vector3.zero, new Vector3(float.NaN, 0f, 1f), new Vector3(float.PositiveInfinity, 0f, 0f) })
            {
                frame.Face.Gaze = gaze;
                Assert.That(PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _), Is.True);
                Assert.That(Vector3.Angle(decoded.Face.Gaze, Vector3.forward), Is.LessThan(0.01f), gaze.ToString());
            }

            frame.Face.Gaze = Vector3.back; // 정면 반대, yaw ±180°
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(Vector3.Angle(decoded.Face.Gaze, Vector3.back), Is.LessThan(0.01f));
            frame.Face.Gaze = Vector3.up;
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(Vector3.Angle(decoded.Face.Gaze, Vector3.up), Is.LessThan(0.01f));

            frame.Face.HeadRotation = new Quaternion(float.NaN, 0f, 0f, 1f);
            PosePacketCodec.TryRead(Encode(frame), decoded, out _, out _);
            Assert.That(decoded.Face.HeadRotation, Is.EqualTo(Quaternion.identity));
        }

        // ---- 빠진 뼈 ----

        [Test]
        public void BonesWithoutConfidenceOrFiniteRotation_AreNotSent()
        {
            var frame = FullFrame();
            frame.Face.Clear();
            var spine = (int)HumanBodyBones.Spine;
            var leftHand = (int)HumanBodyBones.LeftHand;
            var head = (int)HumanBodyBones.Head;
            var jaw = (int)HumanBodyBones.Jaw;
            var leftFoot = (int)HumanBodyBones.LeftFoot;
            var chest = (int)HumanBodyBones.Chest;
            frame.BoneConfidence[spine] = 0f;                                    // 가림
            frame.BoneRotations[leftHand] = new Quaternion(float.NaN, 0f, 0f, 1f); // 유한하지 않은 회전
            frame.BoneRotations[head] = new Quaternion(0f, float.PositiveInfinity, 0f, 1f);
            frame.BoneRotations[jaw] = new Quaternion(0f, 0f, 0f, 0f);           // 0 쿼터니언
            frame.BoneConfidence[leftFoot] = float.NaN;
            frame.BoneConfidence[chest] = 0.001f;                                // 0보다 크면 싣는다

            var packet = Encode(frame);
            Assert.That(packet.Length, Is.EqualTo(PosePacketCodec.HeaderSize + 12 + (MotionFrame.BoneCount - 5) * 5));

            var decoded = new MotionFrame();
            for (var i = 0; i < MotionFrame.BoneCount; i++) decoded.SetBone((HumanBodyBones)i, Quaternion.Euler(30f, 0f, 0f), 1f);
            Assert.That(PosePacketCodec.TryRead(packet, decoded, out _, out _), Is.True);
            foreach (var missing in new[] { spine, leftHand, head, jaw, leftFoot })
            {
                Assert.That(decoded.BoneConfidence[missing], Is.Zero, ((HumanBodyBones)missing).ToString());
                Assert.That(decoded.BoneRotations[missing], Is.EqualTo(Quaternion.identity));
            }
            Assert.That(decoded.BoneConfidence[chest], Is.EqualTo(1f / 255f), "실린 뼈의 신뢰도는 0이 되지 않는다");
            Assert.That(decoded.BoneConfidence[(int)HumanBodyBones.Hips], Is.GreaterThan(0f));
            Assert.That(decoded.Face.HasData, Is.False);
        }

        [Test]
        public void EmptyFrame_SendsHeaderOnly()
        {
            var frame = new MotionFrame();
            var packet = Encode(frame, 1, MotionSourceStatus.Waiting);
            Assert.That(packet.Length, Is.EqualTo(PosePacketCodec.HeaderSize));

            var decoded = FullFrame();
            Assert.That(PosePacketCodec.TryRead(packet, decoded, out _, out var status), Is.True);
            Assert.That(status, Is.EqualTo(MotionSourceStatus.Waiting));
            Assert.That(decoded.SourceId, Is.EqualTo(string.Empty));
            Assert.That(decoded.BoneConfidence.All(c => c == 0f), Is.True);
            Assert.That(decoded.Face.HasData, Is.False);
        }

        // ---- 쓰기 거절 ----

        [Test]
        public void Write_RejectsBadSourceIdStatusOrSmallBuffer()
        {
            var frame = FullFrame("0123456789abcdefg"); // 17바이트
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, _buffer, out _), Is.False);
            frame.SourceId = "웹캠";
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, _buffer, out _), Is.False);
            frame.SourceId = "bvh\n";
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, _buffer, out _), Is.False);

            frame.SourceId = "bvh-recorded";
            Assert.That(PosePacketCodec.TryWrite(frame, 0, (MotionSourceStatus)9, _buffer, out _), Is.False);
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, new byte[387], out var length), Is.False);
            Assert.That(length, Is.Zero);
            Assert.That(PosePacketCodec.TryWrite(frame, 0, MotionSourceStatus.Receiving, new byte[388], out length), Is.True);
            Assert.That(length, Is.EqualTo(388));
        }

        // ---- 깨진 바이트 ----

        static void AssertRejectedAndUntouched(byte[] packet, string because)
        {
            var destination = FullFrame("before");
            var reference = FullFrame("before");
            Assert.That(() => PosePacketCodec.TryRead(packet, destination, out _, out _), Throws.Nothing, because);
            Assert.That(PosePacketCodec.TryRead(packet, destination, out _, out _), Is.False, because);
            Assert.That(destination.SourceId, Is.EqualTo("before"), because);
            Assert.That(destination.Sequence, Is.EqualTo(reference.Sequence), because);
            Assert.That(destination.BoneRotations, Is.EqualTo(reference.BoneRotations), because);
            Assert.That(destination.BoneConfidence, Is.EqualTo(reference.BoneConfidence), because);
            Assert.That(destination.Face.HasData, Is.True, because);
        }

        [Test]
        public void MalformedPackets_AreRejectedWithoutException()
        {
            var good = Encode(FullFrame());
            var noFace = FullFrame();
            noFace.Face.Clear();
            var goodNoFace = Encode(noFace);
            var idEnd = 8 + 12; // bvh-recorded
            var maskStart = idEnd + 4 + 8 + 8 + 6;

            byte[] Mutate(byte[] source, int index, byte value)
            {
                var copy = (byte[])source.Clone();
                copy[index] = value;
                return copy;
            }

            AssertRejectedAndUntouched(Array.Empty<byte>(), "빈 바이트");
            AssertRejectedAndUntouched(Mutate(good, 0, (byte)'X'), "매직");
            AssertRejectedAndUntouched(Mutate(good, 4, 2), "버전");
            AssertRejectedAndUntouched(Mutate(good, 5, 0x06), "모르는 표시 비트");
            AssertRejectedAndUntouched(Mutate(good, 6, 4), "소스 상태 범위 밖");
            AssertRejectedAndUntouched(Mutate(good, 7, 17), "소스 ID 길이 17");
            AssertRejectedAndUntouched(Mutate(good, 7, 13), "소스 ID 길이가 실제와 다름");
            AssertRejectedAndUntouched(Mutate(good, 9, 0x80), "ASCII가 아닌 소스 ID");
            AssertRejectedAndUntouched(Mutate(good, 9, 0x07), "출력할 수 없는 소스 ID");
            AssertRejectedAndUntouched(Mutate(good, maskStart + 6, 0xFF), "뼈 55 이후 패딩 비트");
            AssertRejectedAndUntouched(Mutate(good, maskStart, 0x00), "마스크와 길이가 다름");
            AssertRejectedAndUntouched(Mutate(good, maskStart + 7 + 4, 0), "실린 뼈의 신뢰도 0");
            AssertRejectedAndUntouched(Mutate(good, 5, 0x00), "얼굴 표시를 끄면 길이가 맞지 않음");
            AssertRejectedAndUntouched(Mutate(goodNoFace, 5, PosePacketCodec.FlagFace), "얼굴 표시를 켜면 길이가 맞지 않음");
            AssertRejectedAndUntouched(good.Concat(new byte[] { 0 }).ToArray(), "남는 바이트");
            for (var length = 0; length < good.Length; length++)
                AssertRejectedAndUntouched(good.AsSpan(0, length).ToArray(), $"잘린 길이 {length}");
        }

        [Test]
        public void RandomBytesAndMutations_NeverThrow_AndDecodeToUnitRotations()
        {
            var random = new System.Random(4);
            var good = Encode(FullFrame());
            var decoded = new MotionFrame();
            var accepted = 0;
            for (var i = 0; i < 20_000; i++)
            {
                byte[] packet;
                if (i % 2 == 0)
                {
                    packet = new byte[random.Next(0, PosePacketCodec.MaxPacketSize + 8)];
                    random.NextBytes(packet);
                }
                else
                {
                    packet = (byte[])good.Clone();
                    for (var k = random.Next(1, 4); k > 0; k--) packet[random.Next(packet.Length)] = (byte)random.Next(256);
                }

                bool ok;
                try
                {
                    ok = PosePacketCodec.TryRead(packet, decoded, out _, out _);
                }
                catch (Exception e)
                {
                    Assert.Fail($"packet {i} threw {e.GetType().Name}");
                    return;
                }
                if (!ok) continue;
                accepted++;
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    var q = decoded.BoneRotations[b];
                    var norm = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                    Assert.That(norm, Is.EqualTo(1f).Within(1e-4f), $"packet {i} bone {b}");
                }
            }
            TestContext.WriteLine($"accepted {accepted} of 20000 random or mutated packets");
        }

        // ---- 할당 없음 ----

        [Test]
        public void WriteAndRead_DoNotAllocate()
        {
            var frame = FullFrame();
            var decoded = new MotionFrame();
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            PosePacketCodec.TryWrite(frame, 1, MotionSourceStatus.Receiving, buffer, out var length);
            PosePacketCodec.TryRead(buffer.AsSpan(0, length), decoded, out _, out _); // 소스 ID 문자열을 한 번 만든다

            Assert.That(() =>
            {
                PosePacketCodec.TryWrite(frame, 2, MotionSourceStatus.Receiving, buffer, out var n);
                PosePacketCodec.TryRead(buffer.AsSpan(0, n), decoded, out _, out _);
            }, AllocIs.Not.AllocatingGCMemory());

            var corrupt = (byte[])buffer.Clone();
            corrupt[4] = 9;
            Assert.That(() => { PosePacketCodec.TryRead(corrupt.AsSpan(0, length), decoded, out _, out _); },
                AllocIs.Not.AllocatingGCMemory());
        }

        // ---- 어셈블리 ----

        [Test]
        public void NetworkAssembly_ReferencesOnlyInput_AndNotFusion()
        {
            var asmdef = File.ReadAllText(Path.Combine(Application.dataPath, "VirtualLive/Network/VirtualLive.Network.asmdef"));
            var data = JsonUtility.FromJson<AsmdefReferences>(asmdef);
            Assert.That(data.references, Is.EqualTo(new[] { "VirtualLive.Input" }));
            Assert.That(data.overrideReferences, Is.True, "미리 컴파일된 DLL(Fusion)을 자동으로 참조하지 않는다");
            Assert.That(data.precompiledReferences, Is.Empty);

            var referenced = typeof(PosePacketCodec).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
            Assert.That(referenced.Where(n => n.StartsWith("Fusion") || n.StartsWith("Photon")), Is.Empty,
                string.Join(", ", referenced));
        }

        [Serializable]
        sealed class AsmdefReferences
        {
            public string[] references;
            public bool overrideReferences;
            public string[] precompiledReferences;
        }
    }
}
