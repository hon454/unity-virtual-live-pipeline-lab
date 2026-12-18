using System;
using System.Collections.Generic;
using UnityEngine;
using VirtualLive.Input;
using Object = UnityEngine.Object;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// A hidden humanoid skeleton whose rest pose is the standard frame's T-pose: every bone's
    /// rotation is identity, facing +Z, Y up, meters. Writing a <c>MotionFrame</c>'s normalized
    /// local rotations straight into its <c>localRotation</c>s poses it, and a
    /// <see cref="HumanPoseHandler"/> turns that pose into a <see cref="HumanPose"/> (muscle space)
    /// that any humanoid avatar can take, whatever its proportions or bone axes.
    /// <para>
    /// Proportions are an adult of about 1.7 m (hips at 0.92 m, ankles at 0.08 m). The standard frame
    /// carries no performer size, so this rig's leg is the source leg: a calibrated target's hips
    /// travel is scaled by the ratio of its leg to this one (<see cref="AvatarCalibration"/>), and foot
    /// contact is judged on this rig in its leg lengths (<see cref="SourceFootContact"/>).
    /// </para>
    /// </summary>
    public sealed class NormalizedHumanoidRig : IDisposable
    {
        public const float HipsHeight = MotionFrame.StandingHipsHeight;

        /// <summary>The ankles' height in the T-pose (m). <see cref="AvatarCalibration.Source"/> is this rig.</summary>
        public const float AnkleHeight = 0.08f;

        readonly struct Joint
        {
            public readonly HumanBodyBones Bone;
            public readonly HumanBodyBones Parent; // LastBone = the rig root
            public readonly Vector3 Position;      // T-pose position relative to the root

            public Joint(HumanBodyBones bone, HumanBodyBones parent, Vector3 position)
            {
                Bone = bone;
                Parent = parent;
                Position = position;
            }
        }

        const HumanBodyBones RootParent = HumanBodyBones.LastBone;

        // T-pose, facing +Z: the performer's left is -X (Unity). Parents come before children.
        static readonly Joint[] Joints =
        {
            new Joint(HumanBodyBones.Hips, RootParent, new Vector3(0f, HipsHeight, 0f)),
            new Joint(HumanBodyBones.Spine, HumanBodyBones.Hips, new Vector3(0f, 1.02f, 0f)),
            new Joint(HumanBodyBones.Chest, HumanBodyBones.Spine, new Vector3(0f, 1.14f, 0f)),
            new Joint(HumanBodyBones.UpperChest, HumanBodyBones.Chest, new Vector3(0f, 1.26f, 0f)),
            new Joint(HumanBodyBones.Neck, HumanBodyBones.UpperChest, new Vector3(0f, 1.42f, 0f)),
            new Joint(HumanBodyBones.Head, HumanBodyBones.Neck, new Vector3(0f, 1.52f, 0f)),

            new Joint(HumanBodyBones.LeftShoulder, HumanBodyBones.UpperChest, new Vector3(-0.03f, 1.36f, 0f)),
            new Joint(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftShoulder, new Vector3(-0.17f, 1.36f, 0f)),
            new Joint(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperArm, new Vector3(-0.45f, 1.36f, 0f)),
            new Joint(HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm, new Vector3(-0.71f, 1.36f, 0f)),
            new Joint(HumanBodyBones.RightShoulder, HumanBodyBones.UpperChest, new Vector3(0.03f, 1.36f, 0f)),
            new Joint(HumanBodyBones.RightUpperArm, HumanBodyBones.RightShoulder, new Vector3(0.17f, 1.36f, 0f)),
            new Joint(HumanBodyBones.RightLowerArm, HumanBodyBones.RightUpperArm, new Vector3(0.45f, 1.36f, 0f)),
            new Joint(HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm, new Vector3(0.71f, 1.36f, 0f)),

            new Joint(HumanBodyBones.LeftUpperLeg, HumanBodyBones.Hips, new Vector3(-0.09f, 0.87f, 0f)),
            new Joint(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftUpperLeg, new Vector3(-0.09f, 0.48f, 0f)),
            new Joint(HumanBodyBones.LeftFoot, HumanBodyBones.LeftLowerLeg, new Vector3(-0.09f, AnkleHeight, 0f)),
            new Joint(HumanBodyBones.LeftToes, HumanBodyBones.LeftFoot, new Vector3(-0.09f, 0.02f, 0.12f)),
            new Joint(HumanBodyBones.RightUpperLeg, HumanBodyBones.Hips, new Vector3(0.09f, 0.87f, 0f)),
            new Joint(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightUpperLeg, new Vector3(0.09f, 0.48f, 0f)),
            new Joint(HumanBodyBones.RightFoot, HumanBodyBones.RightLowerLeg, new Vector3(0.09f, AnkleHeight, 0f)),
            new Joint(HumanBodyBones.RightToes, HumanBodyBones.RightFoot, new Vector3(0.09f, 0.02f, 0.12f)),
        };

        readonly Transform[] _bones = new Transform[(int)HumanBodyBones.LastBone];
        readonly HumanPoseHandler _handler;

        public Transform Root { get; }
        public Avatar Avatar { get; }

        static readonly HumanBodyBones[] BoneArray = Array.ConvertAll(Joints, joint => joint.Bone);

        /// <summary>
        /// Bones the rig has, parents first. Index it in a <c>for</c> loop on per-frame paths;
        /// <c>foreach</c> over the interface allocates an enumerator.
        /// </summary>
        public static IReadOnlyList<HumanBodyBones> Bones => BoneArray;

        public NormalizedHumanoidRig(Transform parent, string name = "NormalizedHumanoidRig")
        {
            var root = new GameObject(name);
            Root = root.transform;
            Root.SetParent(parent, false);

            var skeleton = new List<SkeletonBone>(Joints.Length + 1)
            {
                new SkeletonBone { name = name, position = Vector3.zero, rotation = Quaternion.identity, scale = Vector3.one },
            };
            var human = new List<HumanBone>(Joints.Length);
            foreach (var joint in Joints)
            {
                var parentTransform = joint.Parent == RootParent ? Root : _bones[(int)joint.Parent];
                var parentPosition = joint.Parent == RootParent ? Vector3.zero : PositionOf(joint.Parent);
                var t = new GameObject(joint.Bone.ToString()).transform;
                t.SetParent(parentTransform, false);
                t.localPosition = joint.Position - parentPosition;
                t.localRotation = Quaternion.identity;
                _bones[(int)joint.Bone] = t;

                skeleton.Add(new SkeletonBone
                {
                    name = t.name, position = t.localPosition, rotation = Quaternion.identity, scale = Vector3.one,
                });
                var limit = new HumanLimit { useDefaultValues = true };
                human.Add(new HumanBone { boneName = t.name, humanName = HumanTrait.BoneName[(int)joint.Bone], limit = limit });
            }

            var description = new HumanDescription
            {
                human = human.ToArray(),
                skeleton = skeleton.ToArray(),
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                armStretch = 0.05f,
                legStretch = 0.05f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };
            Avatar = AvatarBuilder.BuildHumanAvatar(root, description);
            Avatar.name = name;
            if (!Avatar.isValid || !Avatar.isHuman)
                throw new InvalidOperationException($"{name}: built avatar is not a valid humanoid");
            _handler = new HumanPoseHandler(Avatar, Root);
        }

        static Vector3 PositionOf(HumanBodyBones bone)
        {
            foreach (var joint in Joints)
                if (joint.Bone == bone) return joint.Position;
            throw new ArgumentOutOfRangeException(nameof(bone));
        }

        /// <summary>The rig's transform for a bone, or null if the rig has no such bone.</summary>
        public Transform GetBone(HumanBodyBones bone) =>
            bone >= 0 && bone < HumanBodyBones.LastBone ? _bones[(int)bone] : null;

        /// <summary>The rig's left arm for <see cref="HandPlacement"/> (no fingers: the palm reaches <see cref="HandPlacement.SourcePalmLength"/> along -X).</summary>
        public HandPlacement.Arm LeftArm => new HandPlacement.Arm(-1f, GetBone(HumanBodyBones.LeftUpperArm),
            GetBone(HumanBodyBones.LeftLowerArm), GetBone(HumanBodyBones.LeftHand), null, null, Vector3.left, HandPlacement.SourcePalmLength);

        /// <summary>The rig's right arm for <see cref="HandPlacement"/> (the palm reaches along +X).</summary>
        public HandPlacement.Arm RightArm => new HandPlacement.Arm(1f, GetBone(HumanBodyBones.RightUpperArm),
            GetBone(HumanBodyBones.RightLowerArm), GetBone(HumanBodyBones.RightHand), null, null, Vector3.right, HandPlacement.SourcePalmLength);

        /// <summary>The rig's body for <see cref="HandPlacement"/>; its head is <see cref="HeadShape.Source"/>.</summary>
        public HandPlacement.Body Body => new HandPlacement.Body(Root, GetBone(HumanBodyBones.Hips),
            GetBone(HumanBodyBones.Neck), GetBone(HumanBodyBones.Head));

        public void SetHipsPosition(Vector3 position) => _bones[(int)HumanBodyBones.Hips].localPosition = position;

        /// <summary>Normalized local rotation, as in the standard frame. Ignored for bones the rig lacks.</summary>
        public void SetLocalRotation(HumanBodyBones bone, Quaternion rotation)
        {
            var t = GetBone(bone);
            if (t != null) t.localRotation = rotation;
        }

        /// <summary>Back to the T-pose at <see cref="HipsHeight"/>.</summary>
        public void ResetPose()
        {
            foreach (var joint in Joints) _bones[(int)joint.Bone].localRotation = Quaternion.identity;
            SetHipsPosition(new Vector3(0f, HipsHeight, 0f));
        }

        public void GetHumanPose(ref HumanPose pose) => _handler.GetHumanPose(ref pose);

        public void Dispose()
        {
            _handler.Dispose();
            if (Avatar != null) Object.Destroy(Avatar);
            if (Root != null) Object.Destroy(Root.gameObject);
        }
    }
}
