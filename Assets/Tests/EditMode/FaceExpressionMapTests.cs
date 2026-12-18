using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Stage;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // ARKit 52 → VRM 1.0 프리셋 표(#169, ARCHITECTURE.md "표정").
    public sealed class FaceExpressionMapTests
    {
        readonly float[] _shapes = new float[FaceFrame.BlendShapeCount];
        readonly float[] _weights = new float[FaceExpressionMap.Count];

        float W(FaceExpression e) => _weights[(int)e];

        [SetUp]
        public void SetUp() => System.Array.Clear(_shapes, 0, _shapes.Length);

        [Test]
        public void Slots_MatchTheStandardFrameOrder()
        {
            void Check(int slot, string name) =>
                Assert.That(FaceFrame.BlendShapeNames[slot], Is.EqualTo(name), name);
            Check(FaceExpressionMap.BrowDownLeft, "browDownLeft");
            Check(FaceExpressionMap.BrowDownRight, "browDownRight");
            Check(FaceExpressionMap.BrowInnerUp, "browInnerUp");
            Check(FaceExpressionMap.EyeBlinkLeft, "eyeBlinkLeft");
            Check(FaceExpressionMap.EyeBlinkRight, "eyeBlinkRight");
            Check(FaceExpressionMap.JawOpen, "jawOpen");
            Check(FaceExpressionMap.MouthFrownLeft, "mouthFrownLeft");
            Check(FaceExpressionMap.MouthFrownRight, "mouthFrownRight");
            Check(FaceExpressionMap.MouthFunnel, "mouthFunnel");
            Check(FaceExpressionMap.MouthLowerDownLeft, "mouthLowerDownLeft");
            Check(FaceExpressionMap.MouthLowerDownRight, "mouthLowerDownRight");
            Check(FaceExpressionMap.MouthPucker, "mouthPucker");
            Check(FaceExpressionMap.MouthSmileLeft, "mouthSmileLeft");
            Check(FaceExpressionMap.MouthSmileRight, "mouthSmileRight");
            Check(FaceExpressionMap.MouthStretchLeft, "mouthStretchLeft");
            Check(FaceExpressionMap.MouthStretchRight, "mouthStretchRight");
            Assert.That(System.Enum.GetValues(typeof(FaceExpression)).Length, Is.EqualTo(FaceExpressionMap.Count));
        }

        // 표준 프레임 쪽으로 옮기기 전(#240)의 고정 번호와 같다: 자리가 바뀌지 않았다.
        [Test]
        public void Slots_KeepTheirNumbers()
        {
            Assert.That(FaceExpressionMap.BrowDownLeft, Is.EqualTo(0));
            Assert.That(FaceExpressionMap.BrowInnerUp, Is.EqualTo(2));
            Assert.That(FaceExpressionMap.EyeBlinkLeft, Is.EqualTo(8));
            Assert.That(FaceExpressionMap.JawOpen, Is.EqualTo(24));
            Assert.That(FaceExpressionMap.MouthFrownLeft, Is.EqualTo(29));
            Assert.That(FaceExpressionMap.MouthLowerDownLeft, Is.EqualTo(33));
            Assert.That(FaceExpressionMap.MouthPucker, Is.EqualTo(37));
            Assert.That(FaceExpressionMap.MouthSmileLeft, Is.EqualTo(43));
            Assert.That(FaceExpressionMap.MouthStretchRight, Is.EqualTo(46));
        }

        [Test]
        public void RestingFace_IsNeutral()
        {
            FaceExpressionMap.Map(_shapes, _weights);
            foreach (var w in _weights) Assert.That(w, Is.EqualTo(0f));
        }

        [Test]
        public void Blinks_KeepTheirSide()
        {
            _shapes[FaceExpressionMap.EyeBlinkLeft] = 0.9f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(FaceExpressionMap.SwapSides, Is.False, "default: frame Left is the avatar's left");
            Assert.That(W(FaceExpression.BlinkLeft), Is.EqualTo(0.9f).Within(1e-6f));
            Assert.That(W(FaceExpression.BlinkRight), Is.EqualTo(0f));
        }

        [Test]
        public void Mouth_MapsEachShape_AndNeverSumsAboveOne()
        {
            _shapes[FaceExpressionMap.JawOpen] = 0.5f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(W(FaceExpression.Aa), Is.EqualTo(0.5f).Within(1e-6f));

            _shapes[FaceExpressionMap.MouthFunnel] = 0.9f;
            _shapes[FaceExpressionMap.MouthPucker] = 0.6f;
            FaceExpressionMap.Map(_shapes, _weights);
            var sum = W(FaceExpression.Aa) + W(FaceExpression.Ih) + W(FaceExpression.Ou) + W(FaceExpression.Ee) + W(FaceExpression.Oh);
            Assert.That(sum, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(W(FaceExpression.Oh) / W(FaceExpression.Aa), Is.EqualTo(0.9f / 0.5f).Within(1e-4f), "ratios kept");
        }

        [Test]
        public void Smile_IsHappy_AndHoldsBackBlinks()
        {
            _shapes[FaceExpressionMap.MouthSmileLeft] = 0.1f;
            _shapes[FaceExpressionMap.MouthSmileRight] = 0.1f;
            _shapes[FaceExpressionMap.EyeBlinkLeft] = 1f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(W(FaceExpression.Happy), Is.EqualTo(0f), "weak smile is a resting face");
            Assert.That(W(FaceExpression.BlinkLeft), Is.EqualTo(1f));

            _shapes[FaceExpressionMap.MouthSmileLeft] = 0.9f;
            _shapes[FaceExpressionMap.MouthSmileRight] = 0.9f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(W(FaceExpression.Happy), Is.EqualTo(1f));
            Assert.That(W(FaceExpression.BlinkLeft), Is.EqualTo(0f), "a happy face already closes the eyes");
        }

        [Test]
        public void Emotions_FromBrowsAndFrown()
        {
            _shapes[FaceExpressionMap.BrowDownLeft] = 0.5f;
            _shapes[FaceExpressionMap.BrowDownRight] = 0.5f;
            _shapes[FaceExpressionMap.MouthFrownLeft] = 0.8f;
            _shapes[FaceExpressionMap.MouthFrownRight] = 0.8f;
            _shapes[FaceExpressionMap.BrowInnerUp] = 1f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(W(FaceExpression.Angry), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(W(FaceExpression.Sad), Is.EqualTo(1f));
            Assert.That(W(FaceExpression.Surprised), Is.EqualTo(1f));
        }

        [Test]
        public void BadShapes_CountAsZero()
        {
            _shapes[FaceExpressionMap.JawOpen] = float.NaN;
            _shapes[FaceExpressionMap.EyeBlinkLeft] = float.PositiveInfinity;
            _shapes[FaceExpressionMap.MouthPucker] = 5f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(W(FaceExpression.Aa), Is.EqualTo(0f));
            Assert.That(W(FaceExpression.BlinkLeft), Is.EqualTo(0f));
            Assert.That(W(FaceExpression.Ou), Is.EqualTo(1f), "clamped to 1");
        }

        [Test]
        public void Gaze_ToYawPitch()
        {
            FaceExpressionMap.Gaze(Vector3.forward, out var yaw, out var pitch);
            Assert.That(yaw, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(pitch, Is.EqualTo(0f).Within(1e-4f));

            // 아바타 오른쪽(+X) 20°, 위 10°: UniVRM은 오른쪽이 yaw +, 위가 pitch -.
            var dir = Quaternion.Euler(-10f, 20f, 0f) * Vector3.forward;
            FaceExpressionMap.Gaze(dir, out yaw, out pitch);
            Assert.That(yaw, Is.EqualTo(20f).Within(0.01f));
            Assert.That(pitch, Is.EqualTo(-10f).Within(0.01f));

            FaceExpressionMap.Gaze(new Vector3(float.NaN, 0f, 1f), out yaw, out pitch);
            Assert.That(yaw, Is.EqualTo(0f));
            Assert.That(pitch, Is.EqualTo(0f));
            FaceExpressionMap.Gaze(Vector3.zero, out yaw, out pitch);
            Assert.That(yaw, Is.EqualTo(0f));
        }

        [Test]
        public void Map_DoesNotAllocate()
        {
            _shapes[FaceExpressionMap.JawOpen] = 0.4f;
            FaceExpressionMap.Map(_shapes, _weights);
            Assert.That(() => FaceExpressionMap.Map(_shapes, _weights), AllocIs.Not.AllocatingGCMemory());
            Assert.That(() => FaceExpressionMap.Gaze(Vector3.right, out _, out _), AllocIs.Not.AllocatingGCMemory());
        }
    }
}
