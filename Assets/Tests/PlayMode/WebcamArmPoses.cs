using System;
using System.Buffers.Binary;
using System.IO;
using UnityEngine;
using VirtualLive.Input.Webcam;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #227의 알려진 자세 넷, #229의 "손 벌려 얼굴 높이" 자세와 그 합성 랜드마크. 두 테스트 어셈블리는 서로 참조하지 않아 EditMode와 PlayMode에
    /// 같은 파일이 하나씩 있다(<c>WebcamArmPosesCopyTests</c>가 둘이 같은지 본다).
    /// 좌표는 MediaPipe 세계 좌표(사람 자신의 왼쪽 x &gt; 0, y 아래, z 화면 안쪽, 미터)다. 어깨는 T자세 고정값의
    /// (±0.1875, -0.5, 0)이다.
    /// </summary>
    public static class WebcamArmPoses
    {
        public enum Pose { HandsAtFace, OneHandUp, Overhead, Attention, HandsBesideFace }

        /// <summary>
        /// 아바타 팔 방향과 사람 팔 방향의 허용 차이(도). 근거(PR 본문): 실제 테이크에서 잰 깊이 부풀림 비(세그먼트별
        /// 중앙값 1.65~2.27)를 반으로 줄여도 남는 기울기 차이가 이 자세들에서 6도 아래, 근육 공간 리타기팅이 더하는 차이가
        /// 1.2도 아래(차렷)였다. 10도는 둘을 더하고 클린업 필터의 남은 차이를 덮는 값이다.
        /// </summary>
        public const float ToleranceDegrees = 10f;

        /// <summary>
        /// MediaPipe 세계 좌표의 손 점(검지·새끼)이 손을 아래팔보다 화면 안에서 더 안쪽으로 꺾는 각(도). #229 테이크에서
        /// 세계 점은 손을 수직에서 49~58도 안쪽으로 눕혔고, 영상의 손은 14~21도였다. 아래팔 대비로 7~26도 더 안쪽이다.
        /// </summary>
        public const float HandPointsBendInDegrees = 30f;

        /// <summary>실제 테이크에서 잰, MediaPipe 세계 깊이 기울기 tan의 이미지 대비 비(세그먼트별 중앙값의 가장 작은 값과 큰 값).</summary>
        public const float DepthRatioLow = 1.65f, DepthRatioHigh = 2.27f;

        const float Sx = 0.1875f, Sy = -0.5f;
        const int SequenceOffset = 6 + 1 + 6, T0Offset = SequenceOffset + 4;
        const int LandmarkOffset = 6 + 1 + 6 + 12 + 1;

        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");

        public static readonly HumanBodyBones[] Segments =
        {
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm,
        };

        /// <summary>
        /// 사람 팔의 실제 마디(어깨 → 팔꿈치, 팔꿈치 → 손목), 사람 자신의 왼팔(s = 1)과 오른팔(s = -1). 위팔 0.28,
        /// 아래팔 0.25 안팎이다.
        /// </summary>
        static void Person(Pose pose, float s, out Vector3 upper, out Vector3 fore)
        {
            switch (pose)
            {
                case Pose.HandsAtFace:
                    // 실제 테이크의 모양(이미지로 잰 기울기): 두 손을 어깨 너비로 벌려 얼굴 높이에 든다. 팔꿈치는 어깨 아래에서
                    // 조금 옆·앞(25도), 아래팔은 위로 조금 안쪽·앞(17도).
                    upper = new Vector3(s * 0.06f, 0.25f, -0.12f);
                    fore = new Vector3(-s * 0.08f, -0.24f, -0.08f);
                    break;
                case Pose.HandsBesideFace:
                    // #229 테이크(27초)의 모양: 팔꿈치를 옆 아래로 벌리고, 아래팔은 위로 35~40도 안쪽·앞으로 세워 손목이 어깨
                    // 바로 위에 온다. 손바닥은 카메라를 보고 손가락은 위를 향한다.
                    upper = new Vector3(s * 0.12f, 0.10f, -0.08f);
                    fore = new Vector3(-s * 0.10f, -0.13f, -0.07f);
                    break;
                case Pose.OneHandUp:
                    // 왼손만 든다(교실에서 손 들기): 위팔은 옆 위, 아래팔은 위. 오른팔은 차렷.
                    if (s > 0f)
                    {
                        upper = new Vector3(0.18f, -0.20f, -0.06f);
                        fore = new Vector3(0.02f, -0.25f, -0.04f);
                    }
                    else Attention(s, out upper, out fore);
                    break;
                case Pose.Overhead:
                    // 두 손을 머리 위로 올려 모은다: 위팔은 옆 위, 아래팔은 안쪽 위.
                    upper = new Vector3(s * 0.17f, -0.21f, -0.06f);
                    fore = new Vector3(-s * 0.15f, -0.19f, -0.04f);
                    break;
                default:
                    Attention(s, out upper, out fore);
                    break;
            }
        }

        static void Attention(float s, out Vector3 upper, out Vector3 fore)
        {
            // 차렷: 팔을 몸 옆에 곧게 내린다.
            upper = new Vector3(s * 0.03f, 0.28f, 0f);
            fore = new Vector3(s * 0.01f, 0.25f, -0.02f);
        }

        static bool IsLeft(HumanBodyBones bone) => bone == HumanBodyBones.LeftUpperArm || bone == HumanBodyBones.LeftLowerArm;

        static bool IsUpper(HumanBodyBones bone) => bone == HumanBodyBones.LeftUpperArm || bone == HumanBodyBones.RightUpperArm;

        /// <summary>사람 팔 마디의 방향, 아바타의 정규화 좌표계(같은 쪽 거울: x, y, z 부호를 모두 뒤집는다).</summary>
        public static Vector3 PersonDirection(Pose pose, HumanBodyBones bone)
        {
            Person(pose, IsLeft(bone) ? 1f : -1f, out var upper, out var fore);
            return ToAvatar(IsUpper(bone) ? upper : fore);
        }

        /// <summary>깊이를 <paramref name="depthRatio"/>배 부풀린 랜드마크가 그대로 주는 방향(어댑터가 줄이기 전).</summary>
        public static Vector3 LandmarkDirection(Pose pose, HumanBodyBones bone, float depthRatio)
        {
            Person(pose, IsLeft(bone) ? 1f : -1f, out var upper, out var fore);
            var d = IsUpper(bone) ? upper : fore;
            d.z *= depthRatio;
            return ToAvatar(d);
        }

        static Vector3 ToAvatar(Vector3 d) => new Vector3(-d.x, -d.y, -d.z).normalized;

        public static HumanBodyBones Child(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.LeftUpperArm: return HumanBodyBones.LeftLowerArm;
                case HumanBodyBones.LeftLowerArm: return HumanBodyBones.LeftHand;
                case HumanBodyBones.RightUpperArm: return HumanBodyBones.RightLowerArm;
                default: return HumanBodyBones.RightHand;
            }
        }

        /// <summary>뼈에서 자식 뼈로 가는 방향, 루트 공간.</summary>
        public static Vector3 Direction(Transform root, Transform bone, Transform child) =>
            (root.InverseTransformPoint(child.position) - root.InverseTransformPoint(bone.position)).normalized;

        /// <summary>
        /// T자세 고정값 패킷에 두 팔을 쓴다. 팔 마디의 깊이(z)는 <paramref name="depthRatio"/>배다(MediaPipe가 든 팔의
        /// 깊이를 부풀리는 모양). 손 점(검지·새끼)은 손목에서 아래팔 방향으로 0.09 더 간 곳이고, 검지가 카메라 쪽이다.
        /// <see cref="Pose.HandsBesideFace"/>만 손 점을 화면 안에서 <see cref="HandPointsBendInDegrees"/>만큼 안쪽으로 꺾는다
        /// (MediaPipe가 그 자세의 손을 꺾는 모양).
        /// </summary>
        public static byte[] Packet(Pose pose, float depthRatio)
        {
            var packet = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes"));
            WriteArm(packet, pose, 1f, depthRatio, WebcamFrameConverter.LeftShoulder, WebcamFrameConverter.LeftElbow,
                WebcamFrameConverter.LeftWrist, WebcamFrameConverter.LeftIndex, WebcamFrameConverter.LeftPinky);
            WriteArm(packet, pose, -1f, depthRatio, WebcamFrameConverter.RightShoulder, WebcamFrameConverter.RightElbow,
                WebcamFrameConverter.RightWrist, WebcamFrameConverter.RightIndex, WebcamFrameConverter.RightPinky);
            return packet;
        }

        /// <summary>시퀀스(<paramref name="i"/> + 1)와 t0(초)를 쓴 복사본.</summary>
        public static byte[] Stamp(byte[] packet, int i, double seconds)
        {
            var copy = (byte[])packet.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(SequenceOffset, 4), (uint)(i + 1));
            BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(T0Offset, 8), 1_765_000_000_000_000UL + (ulong)(seconds * 1e6));
            return copy;
        }

        static void WriteArm(byte[] packet, Pose pose, float s, float depthRatio, int shoulderPoint, int elbowPoint,
            int wristPoint, int indexPoint, int pinkyPoint)
        {
            Person(pose, s, out var upper, out var fore);
            upper.z *= depthRatio;
            fore.z *= depthRatio;
            var shoulder = new Vector3(s * Sx, Sy, 0f);
            var elbow = shoulder + upper;
            var wrist = elbow + fore;
            var along = fore.normalized * 0.09f;
            if (pose == Pose.HandsBesideFace) along = Quaternion.AngleAxis(-s * HandPointsBendInDegrees, Vector3.forward) * along;
            WritePoint(packet, shoulderPoint, shoulder);
            WritePoint(packet, elbowPoint, elbow);
            WritePoint(packet, wristPoint, wrist);
            WritePoint(packet, indexPoint, wrist + along + new Vector3(0f, 0f, -0.03f));
            WritePoint(packet, pinkyPoint, wrist + along + new Vector3(0f, 0f, 0.03f));
        }

        static void WritePoint(byte[] packet, int landmark, Vector3 p)
        {
            var o = LandmarkOffset + landmark * 20;
            WriteFloat(packet, o, p.x);
            WriteFloat(packet, o + 4, p.y);
            WriteFloat(packet, o + 8, p.z);
        }

        static void WriteFloat(byte[] packet, int offset, float value) =>
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
    }
}
