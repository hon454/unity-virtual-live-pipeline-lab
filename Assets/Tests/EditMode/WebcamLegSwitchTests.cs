using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Webcam;
using VirtualLive.Retarget;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 이슈 #224: 녹화 입력(BVH, MVN)이 다리를 벌리거나 웅크린 순간에 웹캠으로 바꾸면 하체가 그 자세로 굳던 문제.
    /// 이전 입력의 자세를 내는 소스를 클린업(기본 설정)에 1초 넣은 뒤, 같은 클린업이 합성 웹캠 패킷 소스(어댑터
    /// <see cref="WebcamFrameConverter"/>)를 읽게 바꾼다. 출력은 리타기터 규칙(신뢰도 0 이하면 이전 회전 유지)으로
    /// 입힌다. 실제 카메라는 쓰지 않는다. ADR-0005부터 어댑터는 다리와 엉덩이 위치를 "추적하지 않음"으로 표시만 하고,
    /// 선 다리와 선 엉덩이는 클린업이 대기 자세로 만든다.
    /// </summary>
    public class WebcamLegSwitchTests
    {
        static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "EditMode", "Fixtures");
        static readonly byte[] SourceIdBytes = Encoding.UTF8.GetBytes("webcam");

        const double Dt = 1.0 / 30.0;
        const int SequenceOffset = 6 + 1 + 6;
        const int T0Offset = SequenceOffset + 4;

        /// <summary>30 fps 한 프레임에 허용하는 회전 변화(도). 이슈 #224 완료 기준.</summary>
        const float StepLimit = 20f;

        /// <summary>"선 자세가 됐다": 다리 뼈가 모두 T자세(identity)에서 이만큼 안이다.</summary>
        const float StandingDegrees = 1f;

        /// <summary>추적하지 않는 엉덩이 위치를 클린업이 두는 곳: 원점, 선 높이.</summary>
        static readonly Vector3 StandingHips = new Vector3(0f, MotionCleanup.StandbyHipsHeight, 0f);

        static readonly HumanBodyBones[] Legs =
        {
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg,
            HumanBodyBones.RightLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        };

        /// <summary>
        /// 이전 입력의 하체. 정규화 프레임(+Z 정면, 다리 -Y)의 로컬 회전이다. 기본 두 BVH 클립에서 잰 다리 뼈의
        /// T자세와의 최대 각도: 허벅지 94~100°, 정강이 126~159°, 발 60~83°, 발가락 26~33°. 엉덩이 높이 31~114 cm.
        /// </summary>
        public enum LowerBody
        {
            /// <summary>옆으로 크게 벌린 다리(허벅지 바깥 45°, 무릎 40°), 엉덩이 0.70 m. 이슈 #213 녹화의 자세.</summary>
            WideStance,

            /// <summary>웅크림(허벅지 앞 60°, 무릎 120°), 엉덩이 0.50 m. 대기 자세 테스트(#196)와 같다.</summary>
            Crouch,

            /// <summary>클립에서 가장 깊이 굽힌 무릎(허벅지 앞 95°, 무릎 155°, 발 80°), 엉덩이 0.31 m.</summary>
            DeepKneel,
        }

        byte[] _tpose;

        [SetUp]
        public void SetUp() => _tpose = File.ReadAllBytes(Path.Combine(FixtureDir, "webcam_tpose.bytes"));

        [TestCase(LowerBody.WideStance)]
        [TestCase(LowerBody.Crouch)]
        [TestCase(LowerBody.DeepKneel)]
        public void SwitchToWebcam_LegsStandWithinOneSecond_HipsAtStandingHeight(LowerBody pose)
        {
            var run = new SwitchRun(_tpose, pose);
            run.Switch();
            var stoodAt = -1;
            for (var i = 0; i < 45; i++)
            {
                run.StepWebcam();
                if (stoodAt < 0 && run.Avatar.MaxLegAngleFromIdentity() < StandingDegrees &&
                    Mathf.Abs(run.Avatar.Hips.y - NormalizedHumanoidRig.HipsHeight) < 0.001f)
                    stoodAt = i + 1;
            }
            Debug.Log($"[webcam-legs] {pose}: standing after {stoodAt} frames, largest leg step {run.Avatar.MaxLegStep:0.0}°");
            Assert.That(stoodAt, Is.GreaterThan(0), "the legs stand");
            // 바꾼 첫 프레임(i = 0)부터 잰다. 소스 전환 섞기가 1초(#226)라 30프레임째에 끝난다.
            Assert.That((stoodAt - 1) * Dt, Is.LessThanOrEqualTo(MotionCleanup.SourceSwitchBlendSeconds + 1e-6),
                "within one second of the switch");
            Assert.That(run.Avatar.Hips, Is.EqualTo(StandingHips));
        }

        /// <summary>
        /// 이슈 #224 완료 기준 "넘어가는 동안 한 프레임 회전 변화 20° 이하". 넘어가기는 클린업의 소스 전환 섞기(#181,
        /// #226부터 1초 smoothstep)가 한다. 가장 빠른 프레임이 차이 × 1.5 / 30이라서 차이 400°까지, 곧 어떤 두 자세
        /// 사이도 20° 안이다(무릎 155°는 7.75°). 0.3초였을 때는 차이 × 1.5 / 9라 무릎 155°가 25.8°였다.
        /// </summary>
        [TestCase(LowerBody.WideStance)]
        [TestCase(LowerBody.Crouch)]
        [TestCase(LowerBody.DeepKneel)]
        public void SwitchToWebcam_LegsMoveAtMostTwentyDegreesPerFrame(LowerBody pose)
        {
            var run = new SwitchRun(_tpose, pose);
            run.Switch();
            for (var i = 0; i < 45; i++) run.StepWebcam();
            Assert.That(run.Avatar.MaxLegStep, Is.LessThanOrEqualTo(StepLimit));
        }

        /// <summary>
        /// PR #235 검증: 바꾸고 1초 섞는 도중에 웹캠이 0.2초(6프레임) 끊겼다 돌아와도 다리는 한 프레임 20° 안이다.
        /// 끊김 복귀가 남은 차이를 0.3초로 섞으면 바꾼 뒤 0.1초에 끊길 때 약 25°였다(검증 세션의 계산).
        /// </summary>
        [TestCase(3)]
        [TestCase(6)]
        [TestCase(9)]
        [TestCase(15)]
        public void DeepKneel_DropoutDuringTheSwitchBlend_LegsMoveAtMostTwentyDegreesPerFrame(int dropoutStartFrame)
        {
            var run = new SwitchRun(_tpose, LowerBody.DeepKneel);
            run.Switch();
            for (var i = 0; i < 60; i++)
                run.StepWebcam(present: i < dropoutStartFrame || i >= dropoutStartFrame + 6);
            Debug.Log($"[webcam-legs] DeepKneel, dropout from frame {dropoutStartFrame}: largest leg step {run.Avatar.MaxLegStep:0.0}°");
            Assert.That(run.Avatar.MaxLegStep, Is.LessThanOrEqualTo(StepLimit));
            Assert.That(run.Avatar.MaxLegAngleFromIdentity(), Is.LessThan(StandingDegrees), "the legs stand in the end");
        }

        [Test]
        public void WebcamFromTheStart_StandsFromTheFirstFrame()
        {
            var converter = new WebcamFrameConverter();
            var cleanup = new MotionCleanup();
            var webcam = new WebcamSource(converter, _tpose);
            var output = new MotionFrame();
            var avatar = new Effective();
            for (var i = 0; i < 30; i++)
            {
                Assert.That(cleanup.TryRead(webcam, i * Dt, output), Is.True, $"frame {i}");
                avatar.Apply(output);
                Assert.That(avatar.MaxLegAngleFromIdentity(), Is.LessThan(StandingDegrees), $"frame {i}");
                foreach (var leg in Legs)
                {
                    Assert.That(output.GetConfidence(leg), Is.EqualTo(1f), $"frame {i} {leg}");
                    Assert.That(output.IsTracked(leg), Is.False, $"frame {i} {leg}: the mark stays in the output");
                }
                Assert.That(output.HipsPosition, Is.EqualTo(StandingHips), $"frame {i}");
                Assert.That(output.HipsPositionUntracked, Is.True, $"frame {i}");
            }
        }

        /// <summary>
        /// 바꾸기 전 원인 확인: 다리를 "추적하지 않음" 표시 없이 신뢰도 0으로 보내면(#224 전의 어댑터) 다리가 가린 뼈처럼
        /// 이전 입력의 자세로 남는다.
        /// </summary>
        [Test]
        public void Cause_LegsAtZeroConfidence_AreHeldAtThePreviousInputsPose()
        {
            var run = new SwitchRun(_tpose, LowerBody.WideStance) { ZeroLegConfidence = true };
            var before = run.Avatar.MaxLegAngleFromIdentity();
            run.Switch();
            for (var i = 0; i < 360; i++) run.StepWebcam(); // 웹캠 장면 길이(12초)
            Assert.That(before, Is.GreaterThan(30f));
            Assert.That(run.Avatar.MaxLegAngleFromIdentity(), Is.EqualTo(before).Within(0.01f),
                "cleanup holds what the new source never trusts, the retargeter keeps it");
        }

        // ---- 실행 ----

        sealed class SwitchRun
        {
            readonly MotionCleanup _cleanup = new MotionCleanup();
            readonly PoseSource _previous;
            readonly WebcamSource _webcam;
            readonly MotionFrame _output = new MotionFrame();
            public readonly Effective Avatar = new Effective();
            public bool ZeroLegConfidence;
            int _frame;

            public SwitchRun(byte[] tpose, LowerBody pose)
            {
                _previous = new PoseSource(pose);
                _webcam = new WebcamSource(new WebcamFrameConverter(), tpose);
                for (; _frame < 30; _frame++) Read(_previous);
            }

            public void Switch() => Avatar.MaxLegStep = 0f;

            public void StepWebcam(bool present = true)
            {
                _webcam.ZeroLegConfidence = ZeroLegConfidence;
                _webcam.Present = present;
                if (present) Read(_webcam);
                else if (_cleanup.TryRead(_webcam, _frame * Dt, _output)) Avatar.Apply(_output); // 끊김: 메운 프레임
                _frame++;
            }

            void Read(IMotionSource source)
            {
                Assert.That(_cleanup.TryRead(source, _frame * Dt, _output), Is.True, $"frame {_frame}");
                Avatar.Apply(_output);
            }
        }

        /// <summary>리타기터가 입히는 자세: 신뢰도가 0 이하면 이전 회전을 유지한다(HumanoidRetargeter).</summary>
        sealed class Effective
        {
            readonly Quaternion[] _bones = new Quaternion[MotionFrame.BoneCount];
            public Vector3 Hips;
            public float MaxLegStep;
            bool _has;

            public Effective()
            {
                for (var b = 0; b < _bones.Length; b++) _bones[b] = Quaternion.identity;
            }

            public void Apply(MotionFrame f)
            {
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    if (!(f.BoneConfidence[b] > 0f)) continue;
                    if (_has && Array.IndexOf(Legs, (HumanBodyBones)b) >= 0)
                        MaxLegStep = Mathf.Max(MaxLegStep, Quaternion.Angle(_bones[b], f.BoneRotations[b]));
                    _bones[b] = f.BoneRotations[b];
                }
                Hips = f.HipsPosition;
                _has = true;
            }

            public float MaxLegAngleFromIdentity()
            {
                var max = 0f;
                foreach (var leg in Legs) max = Mathf.Max(max, Quaternion.Angle(_bones[(int)leg], Quaternion.identity));
                return max;
            }
        }

        /// <summary>
        /// 이전 입력(BVH나 MVN 어댑터가 낸 것과 같은 표준 프레임): 상체는 T자세, 하체는 고른 자세, 모두 신뢰도 1.
        /// 대기 자세 테스트(<see cref="MotionCleanupStandbyTests"/>)도 같은 하체를 쓴다.
        /// </summary>
        internal sealed class PoseSource : IMotionSource
        {
            readonly LowerBody _pose;
            uint _sequence;

            public PoseSource(LowerBody pose) => _pose = pose;

            public MotionSourceStatus Status => MotionSourceStatus.Receiving;
            public string SourceId => "recorded";

            public bool TryReadLatest(MotionFrame destination)
            {
                destination.Clear();
                destination.SourceId = SourceId;
                destination.Sequence = ++_sequence;
                destination.SourceTime = _sequence * Dt;
                for (var b = 0; b < MotionFrame.BoneCount; b++) destination.SetBone((HumanBodyBones)b, Quaternion.identity, 1f);
                switch (_pose)
                {
                    case LowerBody.WideStance:
                        // 정규화 프레임에서 왼쪽은 -X다. Z축으로 돌리면 -Y를 향한 다리가 옆으로 벌어진다.
                        SetLegs(destination, Quaternion.Euler(0f, 0f, -45f), Quaternion.Euler(0f, 0f, 45f),
                            Quaternion.Euler(40f, 0f, 0f), Quaternion.identity, 0.70f);
                        break;
                    case LowerBody.Crouch:
                        SetLegs(destination, Quaternion.Euler(-60f, 0f, 0f), Quaternion.Euler(-60f, 0f, 0f),
                            Quaternion.Euler(120f, 0f, 0f), Quaternion.identity, 0.50f);
                        break;
                    default:
                        SetLegs(destination, Quaternion.Euler(-95f, 0f, 0f), Quaternion.Euler(-95f, 0f, 0f),
                            Quaternion.Euler(155f, 0f, 0f), Quaternion.Euler(-80f, 0f, 0f), 0.31f);
                        break;
                }
                return true;
            }

            static void SetLegs(MotionFrame f, Quaternion leftUpper, Quaternion rightUpper, Quaternion lower,
                Quaternion foot, float hipsHeight)
            {
                f.SetBone(HumanBodyBones.LeftUpperLeg, leftUpper, 1f);
                f.SetBone(HumanBodyBones.RightUpperLeg, rightUpper, 1f);
                f.SetBone(HumanBodyBones.LeftLowerLeg, lower, 1f);
                f.SetBone(HumanBodyBones.RightLowerLeg, lower, 1f);
                f.SetBone(HumanBodyBones.LeftFoot, foot, 1f);
                f.SetBone(HumanBodyBones.RightFoot, foot, 1f);
                f.HipsPosition = new Vector3(0f, hipsHeight, 0f);
            }

            public void Dispose() { }
        }

        /// <summary>합성 웹캠 패킷(T자세 고정값, 시퀀스와 t0만 앞으로 간다)을 어댑터로 바꾸는 소스.</summary>
        sealed class WebcamSource : IMotionSource
        {
            readonly WebcamFrameConverter _converter;
            readonly WebcamFrame _frame = new WebcamFrame();
            readonly byte[] _packet;
            uint _sequence;
            public bool ZeroLegConfidence;
            public bool Present = true;

            public WebcamSource(WebcamFrameConverter converter, byte[] tpose)
            {
                _converter = converter;
                _packet = (byte[])tpose.Clone();
            }

            public MotionSourceStatus Status => MotionSourceStatus.Receiving;
            public string SourceId => "webcam";

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!Present) return false;
                _sequence++;
                BinaryPrimitives.WriteUInt32LittleEndian(_packet.AsSpan(SequenceOffset, 4), _sequence);
                BinaryPrimitives.WriteUInt64LittleEndian(_packet.AsSpan(T0Offset, 8),
                    1_765_000_000_000_000UL + _sequence * 33_333UL);
                if (!WebcamPacket.TryRead(_packet, SourceIdBytes, _frame)) return false;
                _converter.Convert(_frame, destination);
                destination.SourceId = SourceId;
                if (ZeroLegConfidence)
                    foreach (var leg in Legs)
                    {
                        destination.BoneConfidence[(int)leg] = 0f;
                        destination.UntrackedBones &= ~MotionFrame.BoneBit(leg);
                    }
                return true;
            }

            public void Dispose() { }
        }
    }
}
