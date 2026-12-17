using System;
using System.Collections.Generic;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// Applies the standard motion frame to every target humanoid in <c>Update</c>
    /// (ARCHITECTURE.md "리타기팅"). Frames come from <see cref="Source"/> through
    /// <see cref="Cleanup"/>, which holds occluded bones, fills dropouts and blends the returns
    /// (ARCHITECTURE.md "클린업"). The frame's normalized rotations pose a
    /// <see cref="NormalizedHumanoidRig"/>; its <see cref="HumanPose"/> (muscle space) is then set on
    /// each target with its own <see cref="HumanPoseHandler"/>, so avatars of different proportions
    /// and bone axes dance the same frame within the same Unity frame. A target added with an
    /// <see cref="AvatarCalibration"/> then gets its hips placed by its leg length (#206). Foot contact
    /// is judged once on the source pose (<see cref="FootContact"/>). t2 is stamped after the last
    /// target is posed.
    /// <para>
    /// Bad input never throws (invariant 5). Without a frame from cleanup the targets are left alone
    /// and keep the last pose. A bone with confidence 0 or a non-finite rotation keeps its previous rotation;
    /// a non-finite hips position keeps the previous one. Targets destroyed elsewhere are dropped.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class HumanoidRetargeter : MonoBehaviour
    {
        /// <summary>
        /// After input, before anything in LateUpdate. Cleanup runs inside this Update, right before
        /// the frame is retargeted.
        /// The stage bootstrap is -1000; UniVRM copies its control rig to the real bones in
        /// LateUpdate at 11000.
        /// </summary>
        public const int ExecutionOrder = 100;

        sealed class Target
        {
            public Transform Root;
            public HumanPoseHandler Handler;
            public Transform Hips;               // 보정한 목표만: 엉덩이 위치를 직접 둔다
            public AvatarCalibration Calibration;
        }

        readonly List<Target> _targets = new List<Target>();
        readonly MotionFrame _frame = new MotionFrame();
        NormalizedHumanoidRig _rig;
        HumanPose _pose;
        Vector3 _sourceHips;

        /// <summary>Where frames come from. The owner of the source disposes it.</summary>
        public IMotionSource Source { get; set; }

        /// <summary>
        /// The cleanup step between <see cref="Source"/> and the rig. On by default; set
        /// <see cref="MotionCleanup.Enabled"/> false to apply the source's frames as they are.
        /// </summary>
        public MotionCleanup Cleanup { get; } = new MotionCleanup();

        /// <summary>
        /// Foot contact judged on the source pose of every applied frame (<see cref="SourceFootContact"/>,
        /// #206). The same for every target; the stage's foot lock reads it.
        /// </summary>
        public SourceFootContact FootContact { get; } = new SourceFootContact();

        /// <summary>True once a frame has been applied; the pose then holds until the next one.</summary>
        public bool HasPose { get; private set; }

        /// <summary>
        /// The last applied frame (the retargeter's copy, after cleanup). Do not modify.
        /// <see cref="MotionFrame.IsFilled"/> marks a frame cleanup filled in during a dropout.
        /// </summary>
        public MotionFrame LastFrame => _frame;

        /// <summary>t2 of the last applied frame, on <see cref="MotionClock"/>.</summary>
        public double LastRetargetTime { get; private set; }

        /// <summary>Frames applied since this component started, filled frames included.</summary>
        public int AppliedFrameCount { get; private set; }

        /// <summary>Unity frame (<see cref="Time.frameCount"/>) of the last applied frame.</summary>
        public int LastAppliedUnityFrame { get; private set; } = -1;

        public int TargetCount => _targets.Count;

        /// <summary>The rig the frame is written into (for tests and debug views).</summary>
        public NormalizedHumanoidRig SourceRig => Rig;

        NormalizedHumanoidRig Rig => _rig ??= new NormalizedHumanoidRig(transform, "RetargetSourceRig");

        /// <summary>
        /// Adds a humanoid to pose. <paramref name="root"/> is the transform the pose is relative to
        /// (the avatar's root; defaults to the animator's). Returns false for a non-human avatar.
        /// If a pose exists already, the new target takes it at once.
        /// </summary>
        public bool AddTarget(Animator animator, Transform root = null)
        {
            if (animator == null) return false;
            return AddTarget(animator.avatar, root != null ? root : animator.transform);
        }

        public bool AddTarget(Avatar avatar, Transform root) => AddTarget(avatar, root, null, default);

        /// <summary>
        /// Adds a humanoid with its <see cref="AvatarCalibration"/> (ARCHITECTURE.md "리타기팅" 체형):
        /// after the muscle pose, its hips bone is placed from the source hips by the ratio of its leg
        /// to the source leg (<see cref="AvatarCalibration.HipsFrom"/>), instead of Unity's human-scale
        /// body position. An invalid calibration adds it uncalibrated.
        /// </summary>
        public bool AddTarget(Animator animator, Transform root, AvatarCalibration calibration)
        {
            if (animator == null) return false;
            return AddTarget(animator.avatar, root != null ? root : animator.transform,
                animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null, calibration);
        }

        /// <summary>Adds a target whose hips bone is <paramref name="hips"/>, with its calibration (see the Animator overload).</summary>
        public bool AddTarget(Avatar avatar, Transform root, Transform hips, AvatarCalibration calibration)
        {
            if (avatar == null || root == null || !avatar.isValid || !avatar.isHuman) return false;
            RemoveTarget(root);
            var target = new Target { Root = root, Handler = new HumanPoseHandler(avatar, root) };
            if (hips != null && calibration.IsValid)
            {
                target.Hips = hips;
                target.Calibration = calibration;
            }
            _targets.Add(target);
            if (HasPose) Pose(target);
            return true;
        }

        /// <summary>The calibration a target was added with; false if it is not a target or not calibrated.</summary>
        public bool TryGetCalibration(Transform root, out AvatarCalibration calibration)
        {
            for (var i = 0; i < _targets.Count; i++)
            {
                if (_targets[i].Root != root || _targets[i].Hips == null) continue;
                calibration = _targets[i].Calibration;
                return true;
            }
            calibration = default;
            return false;
        }

        public void RemoveTarget(Transform root)
        {
            for (var i = _targets.Count - 1; i >= 0; i--)
            {
                if (_targets[i].Root != root) continue;
                _targets[i].Handler.Dispose();
                _targets.RemoveAt(i);
            }
        }

        public void ClearTargets()
        {
            foreach (var target in _targets) target.Handler.Dispose();
            _targets.Clear();
        }

        void Update()
        {
            var source = Source;
            if (source == null) return;
            if (!Cleanup.TryRead(source, MotionClock.Seconds, _frame)) return; // nothing new: targets keep the last pose
            ApplyCurrentFrame();
        }

        /// <summary>
        /// Applies a frame now, outside the source path and cleanup (other drivers and tests). The
        /// frame is copied; the caller keeps ownership.
        /// </summary>
        public void Apply(MotionFrame frame)
        {
            if (frame == null) return;
            _frame.CopyFrom(frame);
            ApplyCurrentFrame();
        }

        void ApplyCurrentFrame()
        {
            var rig = Rig;
            var bones = NormalizedHumanoidRig.Bones;
            for (var i = 0; i < bones.Count; i++)
            {
                var bone = bones[i];
                if (_frame.GetConfidence(bone) <= 0f) continue;
                var q = _frame.GetRotation(bone);
                if (!IsUsable(q)) continue;
                rig.SetLocalRotation(bone, q);
            }
            if (IsFinite(_frame.HipsPosition)) rig.SetHipsPosition(_frame.HipsPosition);

            rig.GetHumanPose(ref _pose);
            _sourceHips = rig.GetBone(HumanBodyBones.Hips).localPosition;
            FootContact.Update(rig, _frame);
            for (var i = _targets.Count - 1; i >= 0; i--)
            {
                var target = _targets[i];
                if (target.Root == null)
                {
                    target.Handler.Dispose();
                    _targets.RemoveAt(i);
                    continue;
                }
                Pose(target);
            }

            HasPose = true;
            AppliedFrameCount++;
            LastAppliedUnityFrame = Time.frameCount;
            LastRetargetTime = MotionClock.Seconds; // t2
        }

        void Pose(Target target)
        {
            target.Handler.SetHumanPose(ref _pose);
            if (target.Hips == null) return;
            // 캐릭터별 보정(#206): 엉덩이를 원본 다리 대비 이 아바타 다리의 비율로 둔다. 근육 공간의 몸 위치는
            // human scale로 옮겨져 접지 때 발목이 T자세보다 4 cm쯤 떴다.
            // 원본 바닥(FootContact.FloorOffset)을 빼서 디딘 원본 발목이 리그의 T자세 발목에 오게 한 뒤 옮긴다.
            var source = _sourceHips;
            source.y -= FootContact.FloorOffset;
            var hips = target.Root.TransformPoint(target.Calibration.HipsFrom(source, AvatarCalibration.Source));
            if (IsFinite(hips)) target.Hips.position = hips;
        }

        static bool IsUsable(Quaternion q)
        {
            var sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return !float.IsNaN(sq) && !float.IsInfinity(sq) && sq > 1e-8f;
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        void OnDestroy()
        {
            ClearTargets();
            _rig?.Dispose();
            _rig = null;
        }
    }
}
