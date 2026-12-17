using UnityEngine;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// One avatar's leg in its T-pose, read once when it is loaded (ARCHITECTURE.md "리타기팅" 체형):
    /// the hips and ankle heights above its root, in the root's local units. The ankle height
    /// includes the sole (the floor is the root's y = 0). <see cref="HumanoidRetargeter"/> places a
    /// calibrated target's hips from the source hips by the ratio of the two legs
    /// (<see cref="HipsFrom"/>), so a straight source leg standing on the floor puts the avatar's
    /// ankle at its own T-pose height.
    /// </summary>
    public readonly struct AvatarCalibration
    {
        /// <summary>Shortest leg accepted (local units); below it the calibration is not used.</summary>
        public const float MinLegLength = 0.1f;

        public AvatarCalibration(float hipsHeight, float ankleHeight)
        {
            HipsHeight = hipsHeight;
            AnkleHeight = ankleHeight;
        }

        /// <summary>Hips height above the root in the T-pose.</summary>
        public float HipsHeight { get; }

        /// <summary>Ankle height above the root in the T-pose (the mean of both feet): the floor contact height.</summary>
        public float AnkleHeight { get; }

        /// <summary>Leg length, hips to ankle, measured vertically in the T-pose.</summary>
        public float LegLength => HipsHeight - AnkleHeight;

        /// <summary>Finite, and the leg is at least <see cref="MinLegLength"/> long.</summary>
        public bool IsValid => IsFinite(HipsHeight) && IsFinite(AnkleHeight) && LegLength >= MinLegLength;

        /// <summary>The source leg: <see cref="NormalizedHumanoidRig"/>, which every frame is written into.</summary>
        public static AvatarCalibration Source => new AvatarCalibration(NormalizedHumanoidRig.HipsHeight, NormalizedHumanoidRig.AnkleHeight);

        /// <summary>This leg over <paramref name="source"/>'s: how much the hips travel is scaled.</summary>
        public float ScaleFrom(AvatarCalibration source) => LegLength / source.LegLength;

        /// <summary>
        /// Where this avatar's hips go (root space) for <paramref name="sourceHips"/> on
        /// <paramref name="source"/>: the height above the source ankle and the horizontal travel are
        /// scaled by <see cref="ScaleFrom"/>, on top of this avatar's ankle height.
        /// </summary>
        public Vector3 HipsFrom(Vector3 sourceHips, AvatarCalibration source)
        {
            var k = ScaleFrom(source);
            return new Vector3(sourceHips.x * k, AnkleHeight + (sourceHips.y - source.AnkleHeight) * k, sourceHips.z * k);
        }

        /// <summary>
        /// From bones standing in the T-pose now: the hips and both feet (ankles), in
        /// <paramref name="root"/>'s space. Missing bones give an invalid calibration.
        /// </summary>
        public static AvatarCalibration FromRestPose(Transform root, Transform hips, Transform leftFoot, Transform rightFoot)
        {
            if (root == null || hips == null || leftFoot == null || rightFoot == null) return default;
            var h = root.InverseTransformPoint(hips.position).y;
            var a = 0.5f * (root.InverseTransformPoint(leftFoot.position).y + root.InverseTransformPoint(rightFoot.position).y);
            return new AvatarCalibration(h, a);
        }

        /// <summary><see cref="FromRestPose(Transform, Transform, Transform, Transform)"/> with an animator's humanoid bones.</summary>
        public static AvatarCalibration FromRestPose(Animator animator, Transform root = null)
        {
            if (animator == null || !animator.isHuman) return default;
            return FromRestPose(root != null ? root : animator.transform, animator.GetBoneTransform(HumanBodyBones.Hips),
                animator.GetBoneTransform(HumanBodyBones.LeftFoot), animator.GetBoneTransform(HumanBodyBones.RightFoot));
        }

        public override string ToString() => $"hips {HipsHeight:0.000}, ankle {AnkleHeight:0.000}, leg {LegLength:0.000}";

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
    }
}
