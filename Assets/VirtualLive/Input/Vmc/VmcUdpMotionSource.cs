using System;
using System.Diagnostics;
using System.Net;
using System.Text;
using UnityEngine;
using VirtualLive.Input.Udp;

namespace VirtualLive.Input.Vmc
{
    /// <summary>
    /// <see cref="IMotionSource"/> for the VMC protocol (OSC over UDP), as sent by a VMC performer
    /// application or <c>Tools/vmc_udp_sender.py</c> (ARCHITECTURE.md "VMC 어댑터"). The shared
    /// <see cref="UdpFrameReceiver{TFrame}"/> receives on a background thread, stamps t1 and keeps the
    /// newest frame; this class adds only the datagram handler (<see cref="VmcPoseState.Apply"/>) and
    /// converts the newest frame with <see cref="VmcFrameConverter"/> in <see cref="TryReadLatest"/> on
    /// the main thread. VMC has no frame number and no end-of-frame mark, so every datagram that
    /// carried a usable pose message ends a frame (issue #37 decision 3). Bad input never throws
    /// (invariant 5).
    /// </summary>
    public sealed class VmcUdpMotionSource : IUdpMotionSource
    {
        /// <summary>Default port of a VMC receiver.</summary>
        public const int DefaultPort = VmcNames.DefaultPort;
        public const string DefaultSourceId = "vmc";

        /// <summary>Largest UDP payload over IPv4; longer datagrams cannot arrive.</summary>
        public const int MaxDatagramSize = 65507;

        /// <summary>Same as the BVH adapter: about 7 frames at 30 fps (see ARCHITECTURE.md "BVH 어댑터").</summary>
        public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(0.25);

        public string SourceId { get; }

        public TimeSpan StallTimeout => _receiver.StallTimeout;

        /// <summary>A bone counts as tracked (confidence 1) for this long after its last good value.</summary>
        public TimeSpan FreshWindow => _pose.FreshWindow;

        /// <summary>Bound UDP port (useful when constructed with port 0), kept after Dispose; 0 only when it could not be opened.</summary>
        public int Port => _receiver.Port;

        readonly VmcPoseState _pose;
        readonly UdpFrameReceiver<VmcFrame> _receiver;
        readonly VmcPoseClock _poseClock = new VmcPoseClock();

        /// <param name="port">UDP port to listen on; 0 picks a free one (see <see cref="Port"/>).
        /// A port that cannot be opened, or one outside 0..65535, leaves the source
        /// <see cref="MotionSourceStatus.Stopped"/> with a warning.</param>
        /// <param name="freshWindow">See <see cref="FreshWindow"/>; defaults to
        /// <see cref="VmcPoseState.DefaultFreshWindow"/>.</param>
        /// <param name="address">Address to bind. Defaults to loopback: the sender runs on the same
        /// machine. Pass <see cref="IPAddress.Any"/> to receive from another machine.</param>
        public VmcUdpMotionSource(int port = DefaultPort, string sourceId = DefaultSourceId,
            TimeSpan? stallTimeout = null, TimeSpan? freshWindow = null, IPAddress address = null)
        {
            SourceId = string.IsNullOrEmpty(sourceId) ? DefaultSourceId : sourceId;
            _pose = new VmcPoseState(freshWindow ?? VmcPoseState.DefaultFreshWindow);
            _receiver = new UdpFrameReceiver<VmcFrame>(SourceId, port, stallTimeout ?? DefaultStallTimeout,
                MaxDatagramSize, HandleDatagram, address);
        }

        public MotionSourceStatus Status => _receiver.Status;

        public bool TryReadLatest(MotionFrame destination)
        {
            if (destination == null) return false;
            if (!_receiver.TryTakeLatest(out var frame, out var receiveTime)) return false;
            VmcFrameConverter.Convert(frame, destination);
            destination.SourceId = SourceId;
            destination.ReceiveTime = receiveTime;
            // VMC carries no send time we can trust as t0: t0 is the receive time of the first
            // datagram of this pose that was read, so every read of one pose gets the same t0 (#176).
            destination.SourceTime = _poseClock.SourceTime(frame.Pose, receiveTime);
            return true;
        }

        // Receive thread.
        UdpPacketResult HandleDatagram(ReadOnlySpan<byte> datagram, VmcFrame back) =>
            _pose.Apply(datagram, Stopwatch.GetTimestamp(), back) ? UdpPacketResult.UsableFrame : UdpPacketResult.Ignored;

        public void Dispose() => _receiver.Dispose();
    }

    /// <summary>
    /// One frame as the receive thread hands it over: the pose state after a datagram. A reusable
    /// buffer owned by the receiver. Rotations are the last good values (identity before any) and
    /// <see cref="Fresh"/> says which bones had a good value within the fresh window.
    /// </summary>
    public sealed class VmcFrame
    {
        /// <summary>Frame number the adapter gives, one per usable datagram. Wraps around.</summary>
        public uint Sequence;

        /// <summary>Pose number: datagrams of one sent pose share it (see <see cref="VmcPoseState"/>,
        /// #176). Wraps around.</summary>
        public uint Pose;

        /// <summary><c>Bone/Pos</c> rotation per bone, indexed by <see cref="HumanBodyBones"/>.</summary>
        public readonly Quaternion[] LocalRotations = new Quaternion[MotionFrame.BoneCount];

        /// <summary>True for a bone whose last good value arrived within the fresh window.</summary>
        public readonly bool[] Fresh = new bool[MotionFrame.BoneCount];

        /// <summary><c>Bone/Pos</c> position of Hips, meters, relative to the root.</summary>
        public Vector3 HipsLocalPosition;

        /// <summary><c>Root/Pos</c> position, meters.</summary>
        public Vector3 RootPosition;

        /// <summary><c>Root/Pos</c> rotation.</summary>
        public Quaternion RootRotation = Quaternion.identity;

        public VmcFrame()
        {
            for (var b = 0; b < LocalRotations.Length; b++) LocalRotations[b] = Quaternion.identity;
        }
    }

    /// <summary>
    /// The VMC pose kept across datagrams on the receive thread. VMC sends a frame as several
    /// bundles without a frame number, so values accumulate here and every usable datagram copies
    /// the state into a <see cref="VmcFrame"/>. All knowledge of VMC addresses and bone names lives
    /// in this file (invariant 2). Not thread-safe: one thread calls <see cref="Apply"/>.
    /// <list type="bullet">
    /// <item><c>/VMC/Ext/Root/Pos</c>: name, position (3), rotation (x, y, z, w); 7 or 13 values
    /// after the name, values past the 7th (MR scale and offset) are ignored.</item>
    /// <item><c>/VMC/Ext/Bone/Pos</c>: <see cref="HumanBodyBones"/> name, local position (3), local
    /// rotation (x, y, z, w). Values past these are ignored.</item>
    /// <item><c>/VMC/Ext/T</c>: float. Not used as a clock, only to group datagrams into poses.</item>
    /// <item>Other addresses, unknown bone names, and messages whose arguments are too few or of
    /// another type are ignored.</item>
    /// </list>
    /// <para>
    /// Poses (#176): a datagram belongs to the current pose when it carries the same
    /// <c>/VMC/Ext/T</c> value as the pose, within <see cref="FreshWindow"/> of the pose's first
    /// datagram, or else when it arrived within <see cref="PoseWindow"/> of the previous datagram.
    /// Otherwise it starts a new pose. <see cref="VmcFrame.Pose"/> carries the pose number.
    /// </para>
    /// </summary>
    public sealed class VmcPoseState : IOscMessageHandler
    {
        /// <summary>Issue #37 decision 3: bones received within the last 0.1 s have confidence 1.</summary>
        public static readonly TimeSpan DefaultFreshWindow = TimeSpan.FromSeconds(0.1);

        public static readonly byte[] RootAddress = Encoding.ASCII.GetBytes(VmcNames.RootAddress);
        public static readonly byte[] BoneAddress = Encoding.ASCII.GetBytes(VmcNames.BoneAddress);
        public static readonly byte[] TimeAddress = Encoding.ASCII.GetBytes(VmcNames.TimeAddress);

        /// <summary>
        /// #176: a datagram without a matching <c>/VMC/Ext/T</c> that arrives within this time of the
        /// previous datagram belongs to the same pose. The bundles of one pose leave the sender back to
        /// back (30–116 µs apart on loopback, #160), while poses are at least 8 ms apart up to 120 fps.
        /// </summary>
        public static readonly TimeSpan PoseWindow = TimeSpan.FromMilliseconds(2);

        /// <summary>The bone whose VMC name is <paramref name="name"/> (exact, case-sensitive).</summary>
        public static bool TryGetBone(ReadOnlySpan<byte> name, out HumanBodyBones bone)
        {
            for (var b = 0; b < VmcNames.BoneCount; b++)
            {
                if (!name.SequenceEqual(VmcNames.BoneNameAscii(b))) continue;
                bone = (HumanBodyBones)b;
                return true;
            }
            bone = HumanBodyBones.LastBone;
            return false;
        }

        const long Never = long.MinValue;

        public TimeSpan FreshWindow { get; }

        readonly long _freshTicks;
        readonly long _poseWindowTicks = (long)(PoseWindow.TotalSeconds * Stopwatch.Frequency);
        readonly Quaternion[] _rotations = new Quaternion[MotionFrame.BoneCount];
        readonly long[] _goodTicks = new long[MotionFrame.BoneCount];
        Vector3 _hipsLocal;
        Vector3 _rootPosition;
        Quaternion _rootRotation = Quaternion.identity;
        uint _sequence;
        long _now;
        bool _usable;
        uint _pose;
        long _poseStart = Never;
        long _lastDatagram = Never;
        float _poseTime = float.NaN;
        float _datagramTime;

        /// <param name="freshWindow">See <see cref="FreshWindow"/>.</param>
        public VmcPoseState(TimeSpan freshWindow)
        {
            FreshWindow = freshWindow;
            _freshTicks = (long)(freshWindow.TotalSeconds * Stopwatch.Frequency);
            for (var b = 0; b < _rotations.Length; b++)
            {
                _rotations[b] = Quaternion.identity;
                _goodTicks[b] = Never;
            }
        }

        /// <summary>
        /// Reads one datagram at <paramref name="nowTicks"/> (<see cref="Stopwatch"/> ticks). When it
        /// carried at least one <c>Root/Pos</c> or known <c>Bone/Pos</c> message, writes the pose into
        /// <paramref name="frame"/> with the next sequence number and returns true; otherwise leaves
        /// <paramref name="frame"/> alone and returns false. Does not allocate.
        /// </summary>
        public bool Apply(ReadOnlySpan<byte> datagram, long nowTicks, VmcFrame frame)
        {
            if (frame == null) return false;
            _now = nowTicks;
            _usable = false;
            _datagramTime = float.NaN;
            VmcOsc.ReadPacket(datagram, this);
            GroupPose(nowTicks);
            if (!_usable) return false;

            frame.Sequence = ++_sequence;
            frame.Pose = _pose;
            Array.Copy(_rotations, frame.LocalRotations, _rotations.Length);
            for (var b = 0; b < _goodTicks.Length; b++)
                frame.Fresh[b] = _goodTicks[b] != Never && nowTicks - _goodTicks[b] <= _freshTicks;
            frame.HipsLocalPosition = _hipsLocal;
            frame.RootPosition = _rootPosition;
            frame.RootRotation = _rootRotation;
            return true;
        }

        /// <summary>
        /// Puts the datagram just read into the current pose or starts a new one. Every datagram
        /// counts, also one without a usable message (a sender may send <c>/VMC/Ext/T</c> alone).
        /// </summary>
        void GroupPose(long nowTicks)
        {
            var hasTime = !float.IsNaN(_datagramTime) && !float.IsInfinity(_datagramTime);
            var sameTime = hasTime && _poseTime == _datagramTime && _poseStart != Never &&
                           nowTicks - _poseStart >= 0 && nowTicks - _poseStart <= _freshTicks;
            var gap = nowTicks - _lastDatagram;
            var near = _lastDatagram != Never && gap >= 0 && gap <= _poseWindowTicks;
            if (!sameTime && !near)
            {
                _pose++;
                _poseStart = nowTicks;
                _poseTime = float.NaN;
            }
            if (hasTime) _poseTime = _datagramTime;
            _lastDatagram = nowTicks;
        }

        void IOscMessageHandler.OnMessage(in OscMessage message)
        {
            if (message.AddressIs(BoneAddress)) ReadBone(in message);
            else if (message.AddressIs(RootAddress)) ReadRoot(in message);
            else if (message.AddressIs(TimeAddress) && message.TryGetFloat(0, out var time)) _datagramTime = time;
        }

        void ReadBone(in OscMessage message)
        {
            if (!message.TryGetString(0, out var name) || !TryGetBone(name, out var bone)) return;
            if (!TryReadPose(in message, out var position, out var rotation)) return;
            _usable = true;
            var b = (int)bone;
            if (MotionMath.TryNormalize(rotation, out var good))
            {
                _rotations[b] = good;
                _goodTicks[b] = _now;
            }
            else
            {
                // Bad value: keep the last good rotation, and the bone is not tracked from now on.
                _goodTicks[b] = Never;
            }
            if (bone == HumanBodyBones.Hips && MotionMath.IsFinite(position)) _hipsLocal = position;
        }

        void ReadRoot(in OscMessage message)
        {
            if (!message.TryGetString(0, out _)) return;
            if (!TryReadPose(in message, out var position, out var rotation)) return;
            _usable = true;
            if (MotionMath.IsFinite(position)) _rootPosition = position;
            if (MotionMath.TryNormalize(rotation, out var good)) _rootRotation = good;
        }

        /// <summary>Arguments 1..7 as position (x, y, z) and rotation (x, y, z, w).</summary>
        static bool TryReadPose(in OscMessage message, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            if (!message.TryGetFloat(1, out var px) || !message.TryGetFloat(2, out var py) || !message.TryGetFloat(3, out var pz)) return false;
            if (!message.TryGetFloat(4, out var qx) || !message.TryGetFloat(5, out var qy) ||
                !message.TryGetFloat(6, out var qz) || !message.TryGetFloat(7, out var qw)) return false;
            position = new Vector3(px, py, pz);
            rotation = new Quaternion(qx, qy, qz, qw);
            return true;
        }
    }

    /// <summary>
    /// t0 of VMC frames on the main thread (#176). VMC has no send time to trust, so t0 is a receive
    /// time; this keeps the receive time of the first frame read of each pose and gives it to every
    /// later read of the same pose. Two reads of one pose then have a t0 step of exactly 0, which
    /// cleanup treats as no sender step and times with its read clock instead. Does not allocate.
    /// </summary>
    public sealed class VmcPoseClock
    {
        uint _pose;
        bool _hasPose;
        double _time;

        /// <summary>t0 for a frame of pose <paramref name="pose"/> received at <paramref name="receiveTime"/>.</summary>
        public double SourceTime(uint pose, double receiveTime)
        {
            if (!_hasPose || pose != _pose)
            {
                _hasPose = true;
                _pose = pose;
                _time = receiveTime;
            }
            return _time;
        }
    }

    /// <summary>
    /// Converts <see cref="VmcFrame"/>s into the standard <see cref="MotionFrame"/> on the main thread.
    /// <para>
    /// Rotations: VMC values are Unity <c>Transform</c> local values of the sending model. Under the
    /// issue #37 decision 2 assumption (every bone of the sending model is identity in its T-pose and
    /// each bone's transform parent is its humanoid parent) they already are normalized local
    /// rotations, so they pass through. Hips is relative to the root: its rotation is
    /// <c>root rotation × Hips rotation</c> and its position <c>root position + root rotation × Hips
    /// position</c> (MR scale and offset are not used).
    /// </para>
    /// <para>
    /// Legs not tracked (#238, ADR-0005): a sender that does not track the legs sends their rotations as
    /// exactly identity, and its Hips position then is not a standing performer's hips (one such tool sent
    /// (0.011, 0.508, 2.1) m). A measured leg never comes as exactly identity in float. So in a frame
    /// where all four of <see cref="JudgedLegBones"/> are fresh and exactly identity, every leg bone
    /// (<see cref="LegBones"/>) and the hips position are marked untracked, and the cleanup stands the
    /// avatars at the origin. The first frame with a leg that is not identity is tracked again.
    /// </para>
    /// </summary>
    public static class VmcFrameConverter
    {
        /// <summary>The bones whose exact identity tells legs the sender does not track: thighs and shins.</summary>
        public static readonly HumanBodyBones[] JudgedLegBones =
        {
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
        };

        /// <summary>The bones marked untracked with legs the sender does not track.</summary>
        public static readonly HumanBodyBones[] LegBones =
        {
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        };

        /// <summary>True when every one of <see cref="JudgedLegBones"/> is fresh and exactly identity.</summary>
        public static bool LegsUntracked(VmcFrame frame)
        {
            for (var i = 0; i < JudgedLegBones.Length; i++)
            {
                var b = (int)JudgedLegBones[i];
                var q = frame.LocalRotations[b];
                // 부호만 다른 identity(w = -1)도 같은 회전이다.
                if (!frame.Fresh[b] || q.x != 0f || q.y != 0f || q.z != 0f) return false;
            }
            return true;
        }

        /// <summary>
        /// Fills <paramref name="destination"/>. Does not allocate. Every humanoid bone is written:
        /// fresh bones get confidence 1, others their last good rotation (identity before any) and
        /// confidence 0. Untracked legs (<see cref="LegsUntracked"/>) are marked, identity with
        /// confidence 0, and so is the hips position, which keeps the sender's value. Sequence is the
        /// adapter's number; the caller sets the times and source ID.
        /// </summary>
        public static void Convert(VmcFrame frame, MotionFrame destination)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            destination.Sequence = frame.Sequence;
            destination.Face.Clear();
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                destination.BoneRotations[b] = frame.LocalRotations[b];
                destination.BoneConfidence[b] = frame.Fresh[b] ? 1f : 0f;
            }
            var hips = (int)HumanBodyBones.Hips;
            destination.BoneRotations[hips] = MotionMath.Normalize(frame.RootRotation * frame.LocalRotations[hips]);
            destination.HipsPosition = frame.RootPosition + frame.RootRotation * frame.HipsLocalPosition;
            destination.UntrackedBones = 0;
            destination.HipsPositionUntracked = false;
            if (!LegsUntracked(frame)) return;
            for (var i = 0; i < LegBones.Length; i++) destination.SetUntracked(LegBones[i]);
            destination.HipsPositionUntracked = true;
        }
    }
}
