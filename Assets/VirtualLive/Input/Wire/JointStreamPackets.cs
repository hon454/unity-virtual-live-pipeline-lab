using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtualLive.Input.Wire
{
    /// <summary>Packet kinds of the joint stream wire format (ARCHITECTURE.md "UDP 패킷").</summary>
    public enum JointStreamPacketType : byte
    {
        Invalid = 0,
        Skeleton = 1,
        Frame = 2,
    }

    /// <summary>One joint of the sender's own skeleton, in the sender's coordinate system.</summary>
    public readonly struct JointStreamJoint
    {
        public readonly string Name;

        /// <summary>Index of the parent joint in the same skeleton, or -1 for the root.</summary>
        public readonly short Parent;

        /// <summary>Rest offset from the parent, in the sender's units.</summary>
        public readonly Vector3 RestOffset;

        public JointStreamJoint(string name, short parent, Vector3 restOffset)
        {
            Name = name;
            Parent = parent;
            RestOffset = restOffset;
        }
    }

    /// <summary>
    /// Skeleton description packet. The sender repeats it about once a second because UDP may
    /// drop it; frames name the skeleton they belong to by <see cref="SkeletonId"/>.
    /// </summary>
    public sealed class JointStreamSkeleton
    {
        public string SourceId = string.Empty;
        public uint SkeletonId;
        public readonly List<JointStreamJoint> Joints = new List<JointStreamJoint>();
    }

    /// <summary>
    /// Frame packet: one local rotation and confidence per skeleton joint, in skeleton order.
    /// Reusable decode buffer sized for <see cref="JointStreamCodec.MaxJoints"/> joints.
    /// </summary>
    public sealed class JointStreamFrame
    {
        public string SourceId = string.Empty;
        public uint SkeletonId;
        public uint Sequence;

        /// <summary>t0 in microseconds on the sender's clock.</summary>
        public ulong SourceTimeMicros;

        /// <summary>Root joint position in the sender's units and coordinate system.</summary>
        public Vector3 RootPosition;

        public int JointCount;

        /// <summary>Local rotation per joint, sender's coordinate system, (x, y, z, w).</summary>
        public readonly Quaternion[] Rotations = new Quaternion[JointStreamCodec.MaxJoints];

        /// <summary>Confidence per joint in [0, 1], carried as one byte (0..255).</summary>
        public readonly float[] Confidence = new float[JointStreamCodec.MaxJoints];

        // Last decoded source ID bytes, so decoding the same source does not allocate a string.
        internal readonly byte[] SourceIdBytes = new byte[JointStreamCodec.MaxSourceIdBytes];
        internal int SourceIdByteCount;
    }
}
