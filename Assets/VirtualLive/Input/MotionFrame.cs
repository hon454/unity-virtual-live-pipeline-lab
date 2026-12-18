using System;
using UnityEngine;

namespace VirtualLive.Input
{
    /// <summary>
    /// The standard motion frame every input adapter emits (ARCHITECTURE.md "표준 모션 프레임").
    /// Body rotations are normalized humanoid local rotations: at the rest T-pose (facing +Z,
    /// Unity left-handed, Y up, meters) every bone is identity, and each rotation is expressed in
    /// its humanoid parent's normalized frame. Device bone names and coordinate systems never
    /// appear here (invariant 2).
    /// The frame is a reusable buffer: allocate once, then <see cref="CopyFrom"/> or overwrite.
    /// </summary>
    public sealed class MotionFrame
    {
        /// <summary>Number of humanoid body bones, indexed by <see cref="HumanBodyBones"/>.</summary>
        public const int BoneCount = (int)HumanBodyBones.LastBone;

        /// <summary>Which input produced the frame, for example "bvh-recorded".</summary>
        public string SourceId = string.Empty;

        /// <summary>Sender frame counter. Wraps around; compare with unsigned subtraction.</summary>
        public uint Sequence;

        /// <summary>t0: seconds on the sender's clock when the frame was sent.</summary>
        public double SourceTime;

        /// <summary>t1: seconds on the stage machine's clock when the frame was received.</summary>
        public double ReceiveTime;

        /// <summary>
        /// Hips position in meters, relative to the stage origin of the performer. Meaningless while
        /// <see cref="HipsPositionUntracked"/> is set: an adapter with no position at all leaves it
        /// non-finite, which every later stage treats as "keep the previous hips".
        /// </summary>
        public Vector3 HipsPosition;

        /// <summary>
        /// One bit per bone (<c>1UL &lt;&lt; (int)bone</c>): set when this input does not measure the
        /// bone right now (ADR-0005), for example a webcam's legs. The bone's rotation and confidence
        /// carry nothing then (adapters write identity and 0). This is not occlusion: confidence 0 on a
        /// bone without the bit means "measured, but no value in this frame". Cleanup gives an untracked
        /// bone the standby pose with confidence 1 and keeps the bit in its output. 0 (every bone
        /// tracked) is the default, so inputs that measure everything never touch it.
        /// </summary>
        public ulong UntrackedBones;

        /// <summary>
        /// Set when this input does not measure the hips position right now (ADR-0005). Cleanup places
        /// the hips at the origin at <see cref="StandingHipsHeight"/> then and keeps the flag.
        /// </summary>
        public bool HipsPositionUntracked;

        /// <summary>
        /// Hips height (m) of a performer standing straight in the standard frame: the normalized rig
        /// that retargeting scales from, the cleanup's standby pose and the webcam's fixed hips all use
        /// this one value (#242).
        /// </summary>
        public const float StandingHipsHeight = 0.92f;

        /// <summary>Normalized local rotation per bone, indexed by <see cref="HumanBodyBones"/>.</summary>
        public readonly Quaternion[] BoneRotations = new Quaternion[BoneCount];

        /// <summary>
        /// Confidence per bone in [0, 1]. Zero means the bone has no data in this frame and its rotation
        /// must be ignored: occluded, or not measured by this input at all (then
        /// <see cref="UntrackedBones"/> says so).
        /// </summary>
        public readonly float[] BoneConfidence = new float[BoneCount];

        /// <summary>Face data; <see cref="FaceFrame.HasData"/> is false for sources without a face (only the webcam adapter fills it).</summary>
        public readonly FaceFrame Face = new FaceFrame();

        /// <summary>
        /// True when cleanup made this frame up while no new frame arrived (a dropout). It repeats
        /// the last pose and the times of the last real frame, so it is not a latency sample.
        /// Input adapters never set it.
        /// </summary>
        public bool IsFilled;

        public MotionFrame()
        {
            Clear();
        }

        /// <summary>Resets to "no data": identity rotations, zero confidence, no face.</summary>
        public void Clear()
        {
            SourceId = string.Empty;
            Sequence = 0;
            SourceTime = 0;
            ReceiveTime = 0;
            HipsPosition = Vector3.zero;
            UntrackedBones = 0;
            HipsPositionUntracked = false;
            IsFilled = false;
            for (var i = 0; i < BoneCount; i++)
            {
                BoneRotations[i] = Quaternion.identity;
                BoneConfidence[i] = 0f;
            }
            Face.Clear();
        }

        public void CopyFrom(MotionFrame other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            SourceId = other.SourceId;
            Sequence = other.Sequence;
            SourceTime = other.SourceTime;
            ReceiveTime = other.ReceiveTime;
            HipsPosition = other.HipsPosition;
            UntrackedBones = other.UntrackedBones;
            HipsPositionUntracked = other.HipsPositionUntracked;
            IsFilled = other.IsFilled;
            Array.Copy(other.BoneRotations, BoneRotations, BoneCount);
            Array.Copy(other.BoneConfidence, BoneConfidence, BoneCount);
            Face.CopyFrom(other.Face);
        }

        public Quaternion GetRotation(HumanBodyBones bone) => BoneRotations[(int)bone];

        public float GetConfidence(HumanBodyBones bone) => BoneConfidence[(int)bone];

        /// <summary>True unless <paramref name="bone"/>'s bit in <see cref="UntrackedBones"/> is set.</summary>
        public bool IsTracked(HumanBodyBones bone) => (UntrackedBones & BoneBit(bone)) == 0;

        /// <summary>
        /// Marks <paramref name="bone"/> as not measured by this input (ADR-0005): sets its bit and writes
        /// identity with confidence 0.
        /// </summary>
        public void SetUntracked(HumanBodyBones bone)
        {
            UntrackedBones |= BoneBit(bone);
            BoneRotations[(int)bone] = Quaternion.identity;
            BoneConfidence[(int)bone] = 0f;
        }

        /// <summary>The bit of <paramref name="bone"/> in <see cref="UntrackedBones"/>; 0 for bones outside the frame.</summary>
        public static ulong BoneBit(HumanBodyBones bone) =>
            bone >= 0 && (int)bone < BoneCount ? 1UL << (int)bone : 0UL;

        public void SetBone(HumanBodyBones bone, Quaternion rotation, float confidence)
        {
            BoneRotations[(int)bone] = rotation;
            BoneConfidence[(int)bone] = Mathf.Clamp01(confidence);
        }
    }

    /// <summary>
    /// Face part of the standard frame. <see cref="BlendShapes"/> holds 52 values in [0, 1] for the
    /// ARKit blend shape names in ordinal order (<see cref="BlendShapeNames"/>): 0 browDownLeft,
    /// 1 browDownRight, … 50 noseSneerRight, 51 tongueOut. Adapters and the stage find slots here.
    /// </summary>
    public sealed class FaceFrame
    {
        public const int BlendShapeCount = 52;

        /// <summary>
        /// The standard blend shape order: the 52 ARKit names, ordinal (case-sensitive alphabetical).
        /// <see cref="BlendShapes"/>[i] is the value of <c>BlendShapeNames[i]</c>.
        /// </summary>
        public static readonly string[] BlendShapeNames =
        {
            "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
            "cheekPuff", "cheekSquintLeft", "cheekSquintRight",
            "eyeBlinkLeft", "eyeBlinkRight",
            "eyeLookDownLeft", "eyeLookDownRight", "eyeLookInLeft", "eyeLookInRight",
            "eyeLookOutLeft", "eyeLookOutRight", "eyeLookUpLeft", "eyeLookUpRight",
            "eyeSquintLeft", "eyeSquintRight", "eyeWideLeft", "eyeWideRight",
            "jawForward", "jawLeft", "jawOpen", "jawRight",
            "mouthClose", "mouthDimpleLeft", "mouthDimpleRight", "mouthFrownLeft", "mouthFrownRight",
            "mouthFunnel", "mouthLeft", "mouthLowerDownLeft", "mouthLowerDownRight",
            "mouthPressLeft", "mouthPressRight", "mouthPucker", "mouthRight",
            "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
            "mouthSmileLeft", "mouthSmileRight", "mouthStretchLeft", "mouthStretchRight",
            "mouthUpperUpLeft", "mouthUpperUpRight", "noseSneerLeft", "noseSneerRight",
            "tongueOut",
        };

        /// <summary>The standard slot of an ARKit name, or -1. Allocates nothing; meant for setup, not per frame.</summary>
        public static int Slot(string name) => Array.IndexOf(BlendShapeNames, name);

        /// <summary>False until a source provides face data in this frame.</summary>
        public bool HasData;

        public readonly float[] BlendShapes = new float[BlendShapeCount];

        public Quaternion HeadRotation = Quaternion.identity;

        /// <summary>Gaze direction in head space, unit vector.</summary>
        public Vector3 Gaze = Vector3.forward;

        public void Clear()
        {
            HasData = false;
            Array.Clear(BlendShapes, 0, BlendShapeCount);
            HeadRotation = Quaternion.identity;
            Gaze = Vector3.forward;
        }

        public void CopyFrom(FaceFrame other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            HasData = other.HasData;
            Array.Copy(other.BlendShapes, BlendShapes, BlendShapeCount);
            HeadRotation = other.HeadRotation;
            Gaze = other.Gaze;
        }
    }
}
