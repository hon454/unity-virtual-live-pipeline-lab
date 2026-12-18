using UniVRM10;
using UnityEngine;
using VirtualLive.Input;

namespace VirtualLive.Stage
{
    /// <summary>
    /// The expressions the stage drives from the standard frame's face (ARCHITECTURE.md "표정").
    /// Each maps to one VRM 1.0 preset (<see cref="FaceExpressionMap.Presets"/>).
    /// </summary>
    public enum FaceExpression
    {
        BlinkLeft,
        BlinkRight,
        Aa,
        Ih,
        Ou,
        Ee,
        Oh,
        Happy,
        Angry,
        Sad,
        Surprised,
    }

    /// <summary>
    /// ARKit 52 blend shapes (<see cref="FaceFrame.BlendShapes"/>) to VRM 1.0 expression presets and
    /// gaze to look-at yaw and pitch, in one place (ARCHITECTURE.md "표정"). Pure: no Unity objects,
    /// no allocation, never throws.
    /// <para>
    /// Sides: the frame's <c>Left</c>/<c>Right</c> blend shapes are the avatar's sides (the webcam
    /// adapter's contract, its mirror option included). Whether the tracker's <c>Left</c> is the
    /// performer's left is still assumed (issue #167). If the face turns out swapped on screen,
    /// flip <see cref="SwapSides"/>: it swaps every sided row and the gaze's sideways sign, and
    /// nothing else reads sides.
    /// </para>
    /// </summary>
    public static class FaceExpressionMap
    {
        public const int Count = 11;

        /// <summary>
        /// False: the frame's Left is the avatar's left. Flip this one value if issue #167 finds the
        /// face mirrored (left eye closes the avatar's right eye).
        /// </summary>
        public const bool SwapSides = false;

        // FaceFrame.BlendShapes 자리. 이름으로 FaceFrame.BlendShapeNames에서 한 번 찾는다(표준 프레임 쪽 목록).
        public static readonly int BrowDownLeft = FaceFrame.Slot("browDownLeft"), BrowDownRight = FaceFrame.Slot("browDownRight");
        public static readonly int BrowInnerUp = FaceFrame.Slot("browInnerUp");
        public static readonly int EyeBlinkLeft = FaceFrame.Slot("eyeBlinkLeft"), EyeBlinkRight = FaceFrame.Slot("eyeBlinkRight");
        public static readonly int JawOpen = FaceFrame.Slot("jawOpen");
        public static readonly int MouthFrownLeft = FaceFrame.Slot("mouthFrownLeft"), MouthFrownRight = FaceFrame.Slot("mouthFrownRight");
        public static readonly int MouthFunnel = FaceFrame.Slot("mouthFunnel");
        public static readonly int MouthLowerDownLeft = FaceFrame.Slot("mouthLowerDownLeft"), MouthLowerDownRight = FaceFrame.Slot("mouthLowerDownRight");
        public static readonly int MouthPucker = FaceFrame.Slot("mouthPucker");
        public static readonly int MouthSmileLeft = FaceFrame.Slot("mouthSmileLeft"), MouthSmileRight = FaceFrame.Slot("mouthSmileRight");
        public static readonly int MouthStretchLeft = FaceFrame.Slot("mouthStretchLeft"), MouthStretchRight = FaceFrame.Slot("mouthStretchRight");

        /// <summary>The VRM 1.0 preset of each <see cref="FaceExpression"/>, in enum order.</summary>
        public static readonly ExpressionPreset[] Presets =
        {
            ExpressionPreset.blinkLeft,
            ExpressionPreset.blinkRight,
            ExpressionPreset.aa,
            ExpressionPreset.ih,
            ExpressionPreset.ou,
            ExpressionPreset.ee,
            ExpressionPreset.oh,
            ExpressionPreset.happy,
            ExpressionPreset.angry,
            ExpressionPreset.sad,
            ExpressionPreset.surprised,
        };

        /// <summary>Emotion rows ignore weak shapes (resting face) and saturate before 1.</summary>
        public const float EmotionLow = 0.2f, EmotionHigh = 0.8f;

        /// <summary>
        /// Writes the <see cref="Count"/> expression weights (0~1) for one face into
        /// <paramref name="weights"/>. Non-finite shapes count as 0.
        /// </summary>
        public static void Map(float[] blendShapes, float[] weights)
        {
            // 눈: 좌우 하나씩. 웃음 표정이 눈을 감기는 아바타가 많아 웃는 만큼 깜박임을 줄인다(겹쳐 감기지 않게).
            var happy = Remap(Mean(blendShapes, MouthSmileLeft, MouthSmileRight), EmotionLow, EmotionHigh);
            var keepBlink = 1f - happy;
            weights[(int)FaceExpression.BlinkLeft] = keepBlink * Get(blendShapes, SwapSides ? EyeBlinkRight : EyeBlinkLeft);
            weights[(int)FaceExpression.BlinkRight] = keepBlink * Get(blendShapes, SwapSides ? EyeBlinkLeft : EyeBlinkRight);

            // 입 모양 다섯: 합이 1을 넘으면 비율대로 줄인다(입이 두 번 벌어지지 않게).
            var aa = Get(blendShapes, JawOpen);
            var ih = Mean(blendShapes, MouthStretchLeft, MouthStretchRight);
            var ou = Get(blendShapes, MouthPucker);
            var ee = Mean(blendShapes, MouthLowerDownLeft, MouthLowerDownRight);
            var oh = Get(blendShapes, MouthFunnel);
            var sum = aa + ih + ou + ee + oh;
            var scale = sum > 1f ? 1f / sum : 1f;
            weights[(int)FaceExpression.Aa] = aa * scale;
            weights[(int)FaceExpression.Ih] = ih * scale;
            weights[(int)FaceExpression.Ou] = ou * scale;
            weights[(int)FaceExpression.Ee] = ee * scale;
            weights[(int)FaceExpression.Oh] = oh * scale;

            // 감정: ARKit에는 감정이 없어 근육 하나로 고른다. relaxed는 맞는 근육이 없어 쓰지 않는다.
            weights[(int)FaceExpression.Happy] = happy;
            weights[(int)FaceExpression.Angry] = Remap(Mean(blendShapes, BrowDownLeft, BrowDownRight), EmotionLow, EmotionHigh);
            weights[(int)FaceExpression.Sad] = Remap(Mean(blendShapes, MouthFrownLeft, MouthFrownRight), EmotionLow, EmotionHigh);
            weights[(int)FaceExpression.Surprised] = Remap(Get(blendShapes, BrowInnerUp), EmotionLow, EmotionHigh);
        }

        /// <summary>
        /// Look-at yaw and pitch in degrees (UniVRM <c>SetYawPitchManually</c>: yaw + toward the
        /// avatar's right, pitch + down) from a head-space gaze (+Z front, +X the avatar's right).
        /// A non-finite or zero gaze looks straight ahead.
        /// </summary>
        public static void Gaze(Vector3 gaze, out float yaw, out float pitch)
        {
            yaw = 0f;
            pitch = 0f;
            var x = SwapSides ? -gaze.x : gaze.x;
            var horizontal = Mathf.Sqrt(x * x + gaze.z * gaze.z);
            if (!IsFinite(x) || !IsFinite(gaze.y) || !IsFinite(horizontal)) return;
            if (horizontal < 1e-6f && Mathf.Abs(gaze.y) < 1e-6f) return;
            yaw = Mathf.Atan2(x, gaze.z) * Mathf.Rad2Deg;
            pitch = -Mathf.Atan2(gaze.y, horizontal) * Mathf.Rad2Deg;
        }

        static float Get(float[] shapes, int slot)
        {
            var v = shapes[slot];
            return IsFinite(v) ? Mathf.Clamp01(v) : 0f;
        }

        static float Mean(float[] shapes, int a, int b) => 0.5f * (Get(shapes, a) + Get(shapes, b));

        static float Remap(float v, float low, float high) => Mathf.Clamp01((v - low) / (high - low));

        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
