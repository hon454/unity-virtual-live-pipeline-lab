using System.Text;
using UnityEngine;

namespace VirtualLive.Input.Vmc
{
    /// <summary>
    /// The VMC protocol's addresses and bone names, shared by the VMC adapter (receives) and the VMC
    /// output (sends) so the two cannot drift apart (#242). Built once; reading allocates nothing.
    /// </summary>
    public static class VmcNames
    {
        /// <summary>Default UDP port of a VMC receiver.</summary>
        public const int DefaultPort = 39539;

        public const string OkAddress = "/VMC/Ext/OK";
        public const string TimeAddress = "/VMC/Ext/T";
        public const string RootAddress = "/VMC/Ext/Root/Pos";
        public const string BoneAddress = "/VMC/Ext/Bone/Pos";

        /// <summary>Name the sender puts on the root pose message.</summary>
        public const string RootName = "root";

        static readonly string[] BoneNames = BuildBoneNames();
        static readonly byte[][] BoneNameBytes = BuildBoneNameBytes();

        /// <summary>Number of named bones, one per <see cref="HumanBodyBones"/> index.</summary>
        public static int BoneCount => BoneNames.Length;

        /// <summary>VMC name of a bone: its <see cref="HumanBodyBones"/> name.</summary>
        public static string BoneName(int bone) => BoneNames[bone];

        /// <summary>ASCII bytes of <see cref="BoneName"/>, for matching received names without allocating.</summary>
        public static byte[] BoneNameAscii(int bone) => BoneNameBytes[bone];

        static string[] BuildBoneNames()
        {
            var names = new string[MotionFrame.BoneCount];
            for (var b = 0; b < names.Length; b++) names[b] = ((HumanBodyBones)b).ToString();
            return names;
        }

        static byte[][] BuildBoneNameBytes()
        {
            var bytes = new byte[MotionFrame.BoneCount][];
            for (var b = 0; b < bytes.Length; b++) bytes[b] = Encoding.ASCII.GetBytes(BoneNames[b]);
            return bytes;
        }
    }
}
