using System;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;

namespace VirtualLive.Tests
{
    // 클린업(ARCHITECTURE.md "클린업"): 가림은 마지막으로 믿을 수 있던 회전을 쓰고, 끊김은 메운 프레임을
    // 내고, 돌아올 때 BlendSeconds 동안 섞는다. 끄면 소스를 그대로 읽는다.
    // 여기서는 떨림 필터를 끄고 메우기만 본다. 필터와 함께 도는 경우는 MotionCleanupSmoothingTests.
    public class MotionCleanupTests
    {
        const double Dt = 1.0 / 30.0; // 클립과 같은 30 fps로 읽는다
        const float StepLimit = 20f; // 한 프레임에 허용하는 회전 변화(도)
        const float ArmSpeed = 3f; // 입력이 한 프레임에 돌리는 각도(도)
        static readonly HumanBodyBones Arm = HumanBodyBones.LeftUpperArm;

        // 프레임을 하나씩 넣는 소스. Next가 null이면 새 프레임이 없다.
        sealed class ScriptedSource : IMotionSource
        {
            public MotionFrame Next;
            public MotionSourceStatus Status { get; set; } = MotionSourceStatus.Receiving;
            public string SourceId => "scripted";

            public bool TryReadLatest(MotionFrame destination)
            {
                if (Next == null || destination == null) return false;
                destination.CopyFrom(Next);
                Next = null;
                return true;
            }

            public void Dispose() { }
        }

        // 왼팔이 X축으로 frame * ArmSpeed도 돌아간 프레임. 엉덩이는 앞으로 움직인다.
        static MotionFrame InputFrame(int frame, float armConfidence = 1f)
        {
            var f = new MotionFrame { SourceId = "scripted", Sequence = (uint)frame, ReceiveTime = frame * Dt };
            f.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            f.SetBone(HumanBodyBones.Spine, Quaternion.Euler(5f, 0f, 0f), 1f);
            f.SetBone(Arm, Quaternion.Euler(frame * ArmSpeed, 0f, 0f), armConfidence);
            f.HipsPosition = new Vector3(0f, 0.9f, frame * 0.02f);
            return f;
        }

        // 리타기터가 실제로 쓰는 값: 신뢰도가 0이면 이전 회전을 유지한다.
        sealed class Effective
        {
            public Quaternion Arm = Quaternion.identity;
            public Vector3 Hips;
            public float MaxStep;
            public float MaxHipsStep;
            bool _has;

            public void Apply(MotionFrame f)
            {
                var arm = f.GetConfidence(MotionCleanupTests.Arm) > 0f ? f.GetRotation(MotionCleanupTests.Arm) : Arm;
                if (_has)
                {
                    MaxStep = Mathf.Max(MaxStep, Quaternion.Angle(Arm, arm));
                    MaxHipsStep = Mathf.Max(MaxHipsStep, Vector3.Distance(Hips, f.HipsPosition));
                }
                Arm = arm;
                Hips = f.HipsPosition;
                _has = true;
            }
        }

        // frames 동안 30 fps로 읽는다. present(i)가 false면 그 프레임은 오지 않는다(끊김).
        static (Effective effective, int filled) Run(MotionCleanup cleanup, int frames, Func<int, bool> present,
            Func<int, float> armConfidence)
        {
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            var filled = 0;
            for (var i = 0; i < frames; i++)
            {
                source.Next = present(i) ? InputFrame(i, armConfidence(i)) : null;
                if (!cleanup.TryRead(source, i * Dt, output)) continue;
                if (output.IsFilled) filled++;
                effective.Apply(output);
            }
            return (effective, filled);
        }

        [Test]
        public void Occlusion_HoldsLastTrustedRotationAndBlendsBack()
        {
            // 20프레임 동안 왼팔을 가린다. 그 사이 입력은 60°를 더 돌아간다.
            Func<int, float> occluded = i => i >= 30 && i < 50 ? 0f : 1f;
            var off = Run(new MotionCleanup { Enabled = false }, 120, _ => true, occluded);
            Assert.That(off.effective.MaxStep, Is.GreaterThan(55f), "the scenario should pop without cleanup");

            var cleanup = new MotionCleanup { Smoothing = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            var effective = new Effective();
            Quaternion held = default;
            for (var i = 0; i < 120; i++)
            {
                source.Next = InputFrame(i, occluded(i));
                Assert.That(cleanup.TryRead(source, i * Dt, output), Is.True);
                Assert.That(output.IsFilled, Is.False);
                effective.Apply(output);
                if (i == 29) held = output.GetRotation(Arm);
                if (i >= 30 && i < 50)
                {
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), held), Is.LessThan(0.01f), $"frame {i}: not held");
                    Assert.That(output.GetConfidence(Arm), Is.EqualTo(1f), "held with the last trusted confidence");
                }
            }
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
            var live = InputFrame(119).GetRotation(Arm);
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), live), Is.LessThan(0.01f), "the blend should end on the live value");
        }

        [Test]
        public void Dropout_FillsHeldFramesAndBlendsBack()
        {
            // 20프레임(0.67초) 끊긴다. 그 사이 입력의 팔은 60°, 엉덩이는 0.4 m 나아간다.
            Func<int, bool> present = i => i < 30 || i >= 50;
            var off = Run(new MotionCleanup { Enabled = false }, 120, present, _ => 1f);
            Assert.That(off.filled, Is.Zero);
            Assert.That(off.effective.MaxStep, Is.GreaterThan(55f), "the scenario should pop without cleanup");
            Assert.That(off.effective.MaxHipsStep, Is.GreaterThan(0.35f));

            // 경계(3프레임 = 0.1초)에서 부동소수 비교가 흔들리지 않게 조금 짧게 둔다.
            var cleanup = new MotionCleanup { GapSeconds = 0.09f, Smoothing = false };
            var source = new ScriptedSource { Status = MotionSourceStatus.Receiving };
            var output = new MotionFrame();
            var effective = new Effective();
            MotionFrame last = null;
            var filled = 0;
            for (var i = 0; i < 120; i++)
            {
                source.Status = present(i) ? MotionSourceStatus.Receiving : MotionSourceStatus.Stalled;
                source.Next = present(i) ? InputFrame(i) : null;
                var read = cleanup.TryRead(source, i * Dt, output);
                if (i == 30 || i == 31)
                {
                    Assert.That(read, Is.False, $"frame {i}: a gap shorter than GapSeconds is not filled");
                    continue;
                }
                Assert.That(read, Is.True, $"frame {i}");
                effective.Apply(output);
                if (i == 29) { last = new MotionFrame(); last.CopyFrom(output); }
                if (!present(i))
                {
                    filled++;
                    Assert.That(output.IsFilled, Is.True);
                    Assert.That(output.Sequence, Is.EqualTo(last.Sequence));
                    Assert.That(output.ReceiveTime, Is.EqualTo(last.ReceiveTime));
                    Assert.That(Quaternion.Angle(output.GetRotation(Arm), last.GetRotation(Arm)), Is.LessThan(0.01f));
                    Assert.That(output.HipsPosition, Is.EqualTo(last.HipsPosition));
                }
                else Assert.That(output.IsFilled, Is.False);
            }
            Assert.That(filled, Is.EqualTo(18));
            Assert.That(cleanup.FilledFrameCount, Is.EqualTo(18));
            Assert.That(effective.MaxStep, Is.LessThan(StepLimit));
            Assert.That(effective.MaxHipsStep, Is.LessThan(0.15f), "the hips should blend back too");
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(119).GetRotation(Arm)), Is.LessThan(0.01f));
            Assert.That(output.HipsPosition, Is.EqualTo(InputFrame(119).HipsPosition));
        }

        [Test]
        public void Stalled_KeepsHoldingTheLastPose()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource { Next = InputFrame(10) };
            var output = new MotionFrame();
            Assert.That(cleanup.TryRead(source, 0.0, output), Is.True);
            source.Status = MotionSourceStatus.Stalled;
            for (var i = 1; i < 600; i++)
            {
                Assert.That(cleanup.TryRead(source, 0.2 + i * Dt, output), Is.True);
                Assert.That(output.IsFilled, Is.True);
            }
            source.Status = MotionSourceStatus.Stopped;
            Assert.That(cleanup.TryRead(source, 30.0, output), Is.True);
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(10).GetRotation(Arm)), Is.LessThan(0.01f));
            Assert.That(cleanup.IsFilling, Is.True);
        }

        [Test]
        public void NoFrameYet_NothingToFill()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource { Status = MotionSourceStatus.Waiting };
            var output = new MotionFrame();
            Assert.That(cleanup.TryRead(source, 5.0, output), Is.False);
            Assert.That(output.Sequence, Is.Zero, "the destination stays untouched");
        }

        [Test]
        public void Disabled_ReadsTheSourceAsItIs()
        {
            var cleanup = new MotionCleanup { Enabled = false };
            var source = new ScriptedSource();
            var output = new MotionFrame();
            for (var i = 0; i < 90; i++)
            {
                var present = i < 30 || i >= 60;
                var input = present ? InputFrame(i, i % 7 == 0 ? 0f : 1f) : null;
                source.Next = input;
                var read = cleanup.TryRead(source, i * Dt, output);
                Assert.That(read, Is.EqualTo(present), $"frame {i}");
                if (!present) continue;
                Assert.That(output.IsFilled, Is.False);
                Assert.That(output.Sequence, Is.EqualTo(input.Sequence));
                Assert.That(output.HipsPosition, Is.EqualTo(input.HipsPosition));
                for (var b = 0; b < MotionFrame.BoneCount; b++)
                {
                    Assert.That(output.BoneRotations[b], Is.EqualTo(input.BoneRotations[b]), $"frame {i} bone {b}");
                    Assert.That(output.BoneConfidence[b], Is.EqualTo(input.BoneConfidence[b]), $"frame {i} bone {b}");
                }
            }
        }

        [Test]
        public void SwitchingSource_ForgetsTheHeldPose()
        {
            var cleanup = new MotionCleanup();
            var output = new MotionFrame();
            Assert.That(cleanup.TryRead(new ScriptedSource { Next = InputFrame(0) }, 0.0, output), Is.True);
            var other = new ScriptedSource();
            Assert.That(cleanup.TryRead(other, 1.0, output), Is.False, "a new source has no pose to fill");
            other.Next = InputFrame(30);
            Assert.That(cleanup.TryRead(other, 1.1, output), Is.True);
            Assert.That(Quaternion.Angle(output.GetRotation(Arm), InputFrame(30).GetRotation(Arm)), Is.LessThan(0.01f),
                "a new source's first frame passes through without a blend");
        }

        // 불변식 5: 어떤 입력에도 예외가 없다.
        [Test]
        public void BadInput_NeverThrows()
        {
            var cleanup = new MotionCleanup();
            var source = new ScriptedSource();
            var output = new MotionFrame();
            Assert.That(cleanup.TryRead(null, 0.0, output), Is.False);
            Assert.That(cleanup.TryRead(source, 0.0, null), Is.False);

            var random = new System.Random(76);
            float[] specials = { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, 1e30f, -1e-30f };
            float Value() => random.Next(4) == 0 ? specials[random.Next(specials.Length)] : (float)(random.NextDouble() * 4 - 2);
            Assert.DoesNotThrow(() =>
            {
                for (var i = 0; i < 400; i++)
                {
                    if (random.Next(3) > 0)
                    {
                        var f = new MotionFrame { Sequence = (uint)i };
                        for (var b = 0; b < MotionFrame.BoneCount; b++)
                        {
                            f.BoneRotations[b] = new Quaternion(Value(), Value(), Value(), Value());
                            f.BoneConfidence[b] = Value();
                        }
                        f.HipsPosition = new Vector3(Value(), Value(), Value());
                        f.SourceTime = random.Next(5) == 0 ? Value() : i * Dt;
                        source.Next = f;
                    }
                    var now = random.Next(20) == 0 ? double.NaN : random.Next(20) == 0 ? i * Dt - 1.0 : i * Dt;
                    if (!cleanup.TryRead(source, now, output)) continue;
                    for (var b = 0; b < MotionFrame.BoneCount; b++)
                    {
                        if (output.BoneConfidence[b] <= 0f) continue;
                        var q = output.BoneRotations[b];
                        Assert.That(float.IsNaN(q.x + q.y + q.z + q.w) || float.IsInfinity(q.x + q.y + q.z + q.w), Is.False,
                            $"frame {i} bone {b}: a trusted bone must have a finite rotation");
                    }
                }
                cleanup.GapSeconds = float.NaN;
                cleanup.BlendSeconds = float.PositiveInfinity;
                cleanup.SmoothingSettings = new OneEuroSettings
                    { MinCutoff = float.NaN, Beta = float.NegativeInfinity, DerivativeCutoff = 0f };
                cleanup.TryRead(source, 100.0, output);
            });
        }
    }
}
