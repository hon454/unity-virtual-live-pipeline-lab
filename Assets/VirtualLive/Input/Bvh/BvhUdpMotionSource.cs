using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using VirtualLive.Input.Wire;
using Debug = UnityEngine.Debug;

namespace VirtualLive.Input.Bvh
{
    /// <summary>
    /// <see cref="IMotionSource"/> for the recorded BVH sender (<c>Tools/bvh_udp_sender.py</c>).
    /// A background thread receives joint stream packets (ARCHITECTURE.md "UDP 패킷") and stamps t1;
    /// <see cref="TryReadLatest"/> on the main thread converts the newest frame with
    /// <see cref="BvhJointStreamConverter"/>. Bad input never throws (invariant 5): malformed
    /// packets and frames of an unknown skeleton are dropped, and a gap longer than
    /// <see cref="StallTimeout"/> reports <see cref="MotionSourceStatus.Stalled"/> while the last
    /// frame stays with the caller.
    /// </summary>
    public sealed class BvhUdpMotionSource : IMotionSource
    {
        public const int DefaultPort = 39600;
        public const string DefaultSourceId = "bvh-recorded";

        /// <summary>
        /// No usable frame for this long means <see cref="MotionSourceStatus.Stalled"/>.
        /// 0.25 s is about 7 frames at the clips' 30 fps: longer than any jitter of a healthy local
        /// sender (it reschedules after the same 0.25 s lag), short enough for the operator to see
        /// a cut quickly. Single missing frames are not a stall; the caller just keeps its pose.
        /// </summary>
        public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(0.25);

        /// <summary>
        /// t1 clock: <see cref="MotionClock.Seconds"/>. The receive thread stamps raw
        /// <see cref="Stopwatch"/> ticks of the same clock. Later stage timestamps (t2..t4) use
        /// <see cref="MotionClock"/> too, so they can be subtracted from t1.
        /// </summary>
        public static double ClockSeconds => MotionClock.Seconds;

        public string SourceId { get; }
        public TimeSpan StallTimeout { get; }

        /// <summary>Bound UDP port (useful when constructed with port 0), or 0 when stopped.</summary>
        public int Port { get; }

        readonly Socket _socket;
        readonly Thread _thread;
        readonly BvhJointStreamConverter _converter = new BvhJointStreamConverter();
        readonly object _gate = new object();

        // Guarded by _gate. The receive thread fills _back and swaps it with _latest.
        JointStreamFrame _back = new JointStreamFrame();
        JointStreamFrame _latest = new JointStreamFrame();
        JointStreamFrame _front = new JointStreamFrame();
        double _latestReceiveTime;
        bool _hasNew;
        JointStreamSkeleton _skeleton;

        // Written by the receive thread, read by Status. Stopwatch ticks; 0 = none yet.
        long _lastUsableTicks;
        volatile bool _stopped;

        bool _warnedNoHips;

        /// <param name="port">UDP port to listen on; 0 picks a free one (see <see cref="Port"/>).</param>
        /// <param name="address">Address to bind. Defaults to loopback: the sender runs on the same machine.</param>
        public BvhUdpMotionSource(int port = DefaultPort, string sourceId = DefaultSourceId,
            TimeSpan? stallTimeout = null, IPAddress address = null)
        {
            SourceId = string.IsNullOrEmpty(sourceId) ? DefaultSourceId : sourceId;
            StallTimeout = stallTimeout ?? DefaultStallTimeout;
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.Bind(new IPEndPoint(address ?? IPAddress.Loopback, port));
                Port = ((IPEndPoint)_socket.LocalEndPoint).Port;
            }
            catch (SocketException e)
            {
                Debug.LogWarning($"[{SourceId}] cannot listen on UDP {port}: {e.Message}");
                _socket?.Close();
                _socket = null;
                _stopped = true;
                return;
            }
            _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = $"{SourceId} receive" };
            _thread.Start();
        }

        public MotionSourceStatus Status
        {
            get
            {
                if (_stopped) return MotionSourceStatus.Stopped;
                var last = Interlocked.Read(ref _lastUsableTicks);
                if (last == 0) return MotionSourceStatus.Waiting;
                var age = (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
                return age > StallTimeout.TotalSeconds ? MotionSourceStatus.Stalled : MotionSourceStatus.Receiving;
            }
        }

        public bool TryReadLatest(MotionFrame destination)
        {
            if (destination == null || _stopped) return false;

            JointStreamSkeleton skeleton;
            double receiveTime;
            lock (_gate)
            {
                if (!_hasNew) return false;
                (_front, _latest) = (_latest, _front);
                _hasNew = false;
                receiveTime = _latestReceiveTime;
                skeleton = _skeleton;
            }

            if (_converter.SkeletonId != _front.SkeletonId || !_converter.HasSkeleton)
            {
                if (skeleton == null || skeleton.SkeletonId != _front.SkeletonId) return false;
                if (!_converter.SetSkeleton(skeleton))
                {
                    if (!_warnedNoHips)
                    {
                        Debug.LogWarning($"[{SourceId}] skeleton {skeleton.SkeletonId:x8} has no joint mapped to Hips; frames are ignored.");
                        _warnedNoHips = true;
                    }
                    return false;
                }
            }

            _converter.Convert(_front, destination);
            destination.SourceId = SourceId;
            destination.ReceiveTime = receiveTime;
            return true;
        }

        void ReceiveLoop()
        {
            var buffer = new byte[JointStreamCodec.MaxPacketSize];
            uint skeletonId = 0;
            var haveSkeleton = false;
            while (!_stopped)
            {
                int length;
                try
                {
                    length = _socket.Receive(buffer);
                }
                catch (SocketException)
                {
                    if (_stopped) return;
                    continue; // e.g. ICMP port unreachable reported on some platforms
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                var t1Ticks = Stopwatch.GetTimestamp();
                var packet = new ReadOnlySpan<byte>(buffer, 0, length);
                switch (JointStreamCodec.PeekType(packet))
                {
                    case JointStreamPacketType.Skeleton:
                        // Repeated every second; parse (and allocate) only when the ID changes.
                        var id = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(6, 4));
                        if (haveSkeleton && id == skeletonId) break;
                        if (!JointStreamCodec.TryReadSkeleton(packet, out var skeleton)) break;
                        if (skeleton.SourceId != SourceId) break;
                        lock (_gate) _skeleton = skeleton;
                        skeletonId = skeleton.SkeletonId;
                        haveSkeleton = true;
                        break;

                    case JointStreamPacketType.Frame:
                        if (!JointStreamCodec.TryReadFrame(packet, _back)) break;
                        if (_back.SourceId != SourceId) break;
                        var frameSkeleton = _back.SkeletonId;
                        lock (_gate)
                        {
                            (_back, _latest) = (_latest, _back);
                            _latestReceiveTime = t1Ticks / (double)Stopwatch.Frequency;
                            _hasNew = true;
                        }
                        // Usable only once its skeleton is known; otherwise the source is still waiting.
                        if (haveSkeleton && frameSkeleton == skeletonId)
                            Interlocked.Exchange(ref _lastUsableTicks, t1Ticks);
                        break;
                }
            }
        }

        public void Dispose()
        {
            if (_stopped && _socket == null) return;
            _stopped = true;
            _socket?.Close(); // unblocks Receive
            _thread?.Join(500);
        }
    }

    /// <summary>
    /// Converts frames of the BVH sender's own skeleton into the standard <see cref="MotionFrame"/>:
    /// joint name mapping, BVH to Unity coordinates, and rest pose to normalized rotation. All
    /// knowledge of the BVH skeleton lives in this class (invariant 2). Main thread only.
    /// <para>
    /// Coordinates: BVH is right-handed, Y up, centimeters, performer facing +Z with their left at
    /// +X. Unity is left-handed, Y up, meters, facing +Z with the left at -X. Mirroring X keeps the
    /// performer facing +Z and their left hand on their left: positions become (-x, y, z) / 100,
    /// rotations (x, y, z, w) become (x, -y, -z, w).
    /// </para>
    /// <para>
    /// Normalization: the dataset's joints carry Maya-style axes (bone along local X) and its rest
    /// pose is not a T-pose, so each mapped joint has a T-pose world orientation in
    /// <see cref="BoneMap"/>, taken from the clips (see ARCHITECTURE.md "BVH 어댑터").
    /// normalizedWorld = world * tposeWorld⁻¹ (identity in T-pose, axes aligned with the world),
    /// and each bone's normalized local rotation is relative to its nearest mapped ancestor.
    /// </para>
    /// </summary>
    public sealed class BvhJointStreamConverter
    {
        /// <summary>
        /// Foot bone pitch below horizontal when the sole is flat: the median over ground-contact
        /// frames of both committed clips is 40.5 and 40.9 degrees (ankle ~12 cm, toe joint ~4.5 cm).
        /// </summary>
        public const float FootPitchDegrees = 40f;

        /// <summary>
        /// Root position closer than this (cm) to the skeleton root's rest offset is read as the
        /// skeleton root's position, not the Hips position (see <see cref="Convert"/>).
        /// </summary>
        public const float SkeletonRootToleranceCm = 1f;

        /// <summary>One row of the mapping table.</summary>
        public readonly struct BoneEntry
        {
            public readonly string Joint;
            public readonly HumanBodyBones Bone;

            /// <summary>World direction (BVH coordinates) of the joint's local +X axis in T-pose.</summary>
            public readonly Vector3 AxisX;

            /// <summary>World direction (BVH coordinates) of the joint's local +Y axis in T-pose.</summary>
            public readonly Vector3 AxisY;

            public BoneEntry(string joint, HumanBodyBones bone, Vector3 axisX, Vector3 axisY)
            {
                Joint = joint;
                Bone = bone;
                AxisX = axisX;
                AxisY = axisY;
            }
        }

        // T-pose directions in BVH coordinates (performer facing +Z, their left at +X).
        static readonly Vector3 Up = Vector3.up, Down = Vector3.down;
        static readonly Vector3 PerformerLeft = Vector3.right, PerformerRight = Vector3.left;
        static readonly Vector3 Forward = Vector3.forward, Back = Vector3.back;
        static readonly Vector3 FootForward = Quaternion.AngleAxis(FootPitchDegrees, Vector3.right) * Vector3.forward;

        /// <summary>
        /// BVH joint → <see cref="HumanBodyBones"/> mapping table for the motion dataset clips in
        /// <c>MotionData/BandaiNamco/</c>, with each joint's T-pose orientation. Every joint's bone
        /// runs along local X: +X on the left side and the spine, -X on the right side. The axes
        /// were read from a standing frame; in the short clip knees then bend only about the
        /// normalized X axis and elbows about Y. `joint_Root` (fixed at the origin) is not mapped.
        /// </summary>
        public static readonly BoneEntry[] BoneMap =
        {
            new BoneEntry("Hips", HumanBodyBones.Hips, Up, PerformerRight),
            new BoneEntry("Spine", HumanBodyBones.Spine, Up, Forward),
            new BoneEntry("Chest", HumanBodyBones.Chest, Up, Forward),
            new BoneEntry("Neck", HumanBodyBones.Neck, Up, Forward),
            new BoneEntry("Head", HumanBodyBones.Head, Up, Forward),

            new BoneEntry("Shoulder_L", HumanBodyBones.LeftShoulder, PerformerLeft, Up),
            new BoneEntry("UpperArm_L", HumanBodyBones.LeftUpperArm, PerformerLeft, Up),
            new BoneEntry("LowerArm_L", HumanBodyBones.LeftLowerArm, PerformerLeft, Up),
            new BoneEntry("Hand_L", HumanBodyBones.LeftHand, PerformerLeft, Up),

            new BoneEntry("Shoulder_R", HumanBodyBones.RightShoulder, PerformerLeft, Down),
            new BoneEntry("UpperArm_R", HumanBodyBones.RightUpperArm, PerformerLeft, Down),
            new BoneEntry("LowerArm_R", HumanBodyBones.RightLowerArm, PerformerLeft, Down),
            new BoneEntry("Hand_R", HumanBodyBones.RightHand, PerformerLeft, Down),

            new BoneEntry("UpperLeg_L", HumanBodyBones.LeftUpperLeg, Down, PerformerLeft),
            new BoneEntry("LowerLeg_L", HumanBodyBones.LeftLowerLeg, Down, PerformerLeft),
            new BoneEntry("Foot_L", HumanBodyBones.LeftFoot, FootForward, PerformerLeft),
            new BoneEntry("Toes_L", HumanBodyBones.LeftToes, Forward, PerformerLeft),

            new BoneEntry("UpperLeg_R", HumanBodyBones.RightUpperLeg, Up, PerformerLeft),
            new BoneEntry("LowerLeg_R", HumanBodyBones.RightLowerLeg, Up, PerformerLeft),
            new BoneEntry("Foot_R", HumanBodyBones.RightFoot, -FootForward, PerformerLeft),
            new BoneEntry("Toes_R", HumanBodyBones.RightToes, Back, PerformerLeft),
        };

        /// <summary>T-pose world rotation of a table row, in BVH coordinates.</summary>
        public static Quaternion TPoseRotationBvh(in BoneEntry entry)
        {
            var z = Vector3.Cross(entry.AxisX, entry.AxisY);
            return Quaternion.LookRotation(z, entry.AxisY);
        }

        // ---- coordinate conversion ----

        /// <summary>BVH rotation → Unity rotation (mirror X).</summary>
        public static Quaternion ToUnity(Quaternion q) => new Quaternion(q.x, -q.y, -q.z, q.w);

        /// <summary>BVH position in cm → Unity position in meters (mirror X).</summary>
        public static Vector3 ToUnityMeters(Vector3 p) => new Vector3(-p.x, p.y, p.z) * 0.01f;

        // ---- per skeleton ----

        public bool HasSkeleton { get; private set; }
        public uint SkeletonId { get; private set; }

        int _jointCount;
        int _hipsJoint = -1;
        int[] _parent = Array.Empty<int>();
        int[] _bone = Array.Empty<int>();            // HumanBodyBones or -1
        int[] _mappedParent = Array.Empty<int>();    // nearest mapped ancestor joint or -1
        Vector3[] _restOffset = Array.Empty<Vector3>();
        Quaternion[] _tposeInverseUnity = Array.Empty<Quaternion>();
        Quaternion[] _lastGood = Array.Empty<Quaternion>();
        Quaternion[] _world = Array.Empty<Quaternion>();
        Quaternion[] _normalizedWorld = Array.Empty<Quaternion>();
        Vector3 _lastHips;

        /// <summary>
        /// Builds the joint → bone lookup for a skeleton. Returns false (and keeps no skeleton) when
        /// no joint maps to Hips. Unknown joint names are carried through the hierarchy but not mapped.
        /// </summary>
        public bool SetSkeleton(JointStreamSkeleton skeleton)
        {
            HasSkeleton = false;
            if (skeleton == null) return false;

            var n = skeleton.Joints.Count;
            var parent = new int[n];
            var bone = new int[n];
            var mappedParent = new int[n];
            var rest = new Vector3[n];
            var tposeInv = new Quaternion[n];
            var hips = -1;
            var byName = new Dictionary<string, int>(BoneMap.Length);
            for (var r = 0; r < BoneMap.Length; r++) byName[BoneMap[r].Joint] = r;

            for (var j = 0; j < n; j++)
            {
                var joint = skeleton.Joints[j];
                parent[j] = joint.Parent;
                rest[j] = joint.RestOffset;
                bone[j] = -1;
                tposeInv[j] = Quaternion.identity;
                if (byName.TryGetValue(joint.Name, out var row))
                {
                    bone[j] = (int)BoneMap[row].Bone;
                    tposeInv[j] = Conjugate(ToUnity(TPoseRotationBvh(BoneMap[row])));
                    if (BoneMap[row].Bone == HumanBodyBones.Hips) hips = j;
                }
                int p = joint.Parent;
                while (p >= 0 && bone[p] < 0) p = parent[p];
                mappedParent[j] = p;
            }
            if (hips < 0) return false;

            _jointCount = n;
            _hipsJoint = hips;
            _parent = parent;
            _bone = bone;
            _mappedParent = mappedParent;
            _restOffset = rest;
            _tposeInverseUnity = tposeInv;
            _lastGood = new Quaternion[n];
            for (var j = 0; j < n; j++) _lastGood[j] = Quaternion.identity;
            _world = new Quaternion[n];
            _normalizedWorld = new Quaternion[n];
            _lastHips = Vector3.zero;
            SkeletonId = skeleton.SkeletonId;
            HasSkeleton = true;
            return true;
        }

        /// <summary>Humanoid bone a joint maps to, or null.</summary>
        public HumanBodyBones? BoneOf(int joint) =>
            joint >= 0 && joint < _jointCount && _bone[joint] >= 0 ? (HumanBodyBones)_bone[joint] : (HumanBodyBones?)null;

        /// <summary>
        /// Fills <paramref name="destination"/> from a frame of the current skeleton. Does not
        /// allocate. Every humanoid bone is written: unmapped bones get identity and confidence 0.
        /// <list type="bullet">
        /// <item>A joint whose quaternion is NaN, infinite or (near) zero keeps its last good local
        /// rotation, and its bone gets confidence 0 for this frame. Its children still use it.</item>
        /// <item>Root position: the sender sends the world position of the joint that carries the
        /// body's travel (here Hips), without naming the joint. It is applied as the Hips position.
        /// When no position channel moves, the sender falls back to the skeleton root
        /// (<c>joint_Root</c>, fixed at the origin). A root position within
        /// <see cref="SkeletonRootToleranceCm"/> of the skeleton root's rest offset is therefore read
        /// as the skeleton root's position, and Hips is placed by forward kinematics with the rest
        /// offsets, so the pelvis keeps its rest height instead of dropping to the floor.</item>
        /// <item>A non-finite root position keeps the last Hips position.</item>
        /// </list>
        /// </summary>
        public void Convert(JointStreamFrame frame, MotionFrame destination)
        {
            if (!HasSkeleton) throw new InvalidOperationException("SetSkeleton first.");
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            destination.Sequence = frame.Sequence;
            destination.SourceTime = frame.SourceTimeMicros * 1e-6;
            destination.Face.Clear();
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                destination.BoneRotations[b] = Quaternion.identity;
                destination.BoneConfidence[b] = 0f;
            }

            var count = Math.Min(frame.JointCount, _jointCount);
            for (var j = 0; j < _jointCount; j++)
            {
                var q = _lastGood[j];
                var good = j < count && TryNormalize(frame.Rotations[j], out q);
                if (good) _lastGood[j] = q;
                else q = _lastGood[j];
                var confidence = good ? frame.Confidence[j] : 0f;

                var p = _parent[j];
                _world[j] = p >= 0 ? _world[p] * q : q;

                var bone = _bone[j];
                if (bone < 0) continue;
                _normalizedWorld[j] = ToUnity(_world[j]) * _tposeInverseUnity[j];
                var mp = _mappedParent[j];
                var local = mp >= 0 ? Conjugate(_normalizedWorld[mp]) * _normalizedWorld[j] : _normalizedWorld[j];
                destination.SetBone((HumanBodyBones)bone, Normalize(local), confidence);
            }

            destination.HipsPosition = HipsPosition(frame.RootPosition);
        }

        Vector3 HipsPosition(Vector3 root)
        {
            if (!IsFinite(root)) return _lastHips;
            var hips = root;
            if (_hipsJoint != 0 && (root - _restOffset[0]).sqrMagnitude <= SkeletonRootToleranceCm * SkeletonRootToleranceCm)
            {
                // root is joint 0's position: walk down to Hips with this frame's world rotations.
                // Chain is short (joint_Root → Hips here); collect it bottom-up without allocating.
                hips = HipsFromSkeletonRoot(root, _hipsJoint);
            }
            _lastHips = ToUnityMeters(hips);
            return _lastHips;
        }

        Vector3 HipsFromSkeletonRoot(Vector3 root, int joint)
        {
            var p = _parent[joint];
            if (p < 0) return root;
            var parentPosition = HipsFromSkeletonRoot(root, p);
            return parentPosition + _world[p] * _restOffset[joint];
        }

        // ---- quaternion helpers (pure math, no engine calls) ----

        static bool TryNormalize(Quaternion q, out Quaternion result)
        {
            result = Quaternion.identity;
            var sq = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (double.IsNaN(sq) || double.IsInfinity(sq) || sq < 1e-8) return false;
            var inv = (float)(1.0 / Math.Sqrt(sq));
            result = new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
            return true;
        }

        static Quaternion Normalize(Quaternion q) => TryNormalize(q, out var r) ? r : Quaternion.identity;

        static Quaternion Conjugate(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }
}
