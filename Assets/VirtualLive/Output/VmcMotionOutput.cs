using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Vmc;
using VirtualLive.Retarget;

namespace VirtualLive.Output
{
    /// <summary>
    /// Sends the pose the stage applied to a VMC receiver (OSC over UDP), so other tools that take VMC
    /// can use this pipeline's output (ARCHITECTURE.md "송출", "VMC 출력"). Lives next to the
    /// <see cref="HumanoidRetargeter"/>; the stage code does not know about it.
    /// <para>
    /// Sends <see cref="HumanoidRetargeter.LastFrame"/> (the standard frame after cleanup, issue #37
    /// decision 4) in every Unity frame in which the retargeter applied a frame, filled frames
    /// included, so a receiver keeps the last pose through a dropout. Per frame, in this order:
    /// <c>/VMC/Ext/OK 1</c>, <c>/VMC/Ext/T</c>, <c>/VMC/Ext/Root/Pos</c> (origin, identity) and one
    /// <c>/VMC/Ext/Bone/Pos</c> per bone with confidence above 0, in <see cref="HumanBodyBones"/>
    /// order, packed into OSC bundles of at most <see cref="MaxDatagramSize"/> bytes. Rotations are
    /// the normalized local rotations as they are: the sending model is the normalized rig, whose
    /// bones are identity in the T-pose (issue #37 decision 2). Positions are the rig's T-pose
    /// offsets; Hips carries the frame's hips position.
    /// </para>
    /// <para>
    /// Off by default (<see cref="Sending"/>). The socket does not block and every send uses the
    /// overload that returns a <see cref="SocketError"/>, so a missing receiver (ICMP refusal) only
    /// counts in <see cref="SendErrorCount"/>. Encoding and sending do not allocate (invariant 5).
    /// When the stage's own input is a <see cref="VmcUdpMotionSource"/> on the target port of this
    /// machine, sending would feed the stage its own output: it warns once and does not send.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class VmcMotionOutput : MonoBehaviour
    {
        /// <summary>After <see cref="StageOutput"/>; the sent frame is fixed since the retargeter's Update.</summary>
        public const int ExecutionOrder = StageOutput.ExecutionOrder + 100;

        public const string DefaultHost = "127.0.0.1";
        public const int DefaultPort = VmcUdpMotionSource.DefaultPort;

        /// <summary>Largest datagram sent: one Ethernet MTU, as the VMC sender tool uses.</summary>
        public const int MaxDatagramSize = 1500;

        public const string OkAddress = "/VMC/Ext/OK";
        public const string TimeAddress = "/VMC/Ext/T";
        public const string RootAddress = "/VMC/Ext/Root/Pos";
        public const string BoneAddress = "/VMC/Ext/Bone/Pos";
        public const string RootName = "root";

        const string PoseTags = "sfffffff";

        // Bone names and the bytes each Bone/Pos message takes, made once (ToString allocates).
        static readonly string[] BoneNames = new string[MotionFrame.BoneCount];
        static readonly int[] BoneMessageSizes = new int[MotionFrame.BoneCount];
        static readonly int OkMessageSize = MessageSize(OkAddress, "i", 4);
        static readonly int TimeMessageSize = MessageSize(TimeAddress, "f", 4);
        static readonly int RootMessageSize = MessageSize(RootAddress, PoseTags, OscStringSize(RootName) + 28);

        static VmcMotionOutput()
        {
            for (var b = 0; b < BoneNames.Length; b++)
            {
                BoneNames[b] = ((HumanBodyBones)b).ToString();
                BoneMessageSizes[b] = MessageSize(BoneAddress, PoseTags, OscStringSize(BoneNames[b]) + 28);
            }
        }

        static int OscStringSize(string text) => (Encoding.UTF8.GetByteCount(text) + 4) & ~3;

        static int MessageSize(string address, string tags, int argumentBytes) =>
            OscStringSize(address) + ((tags.Length + 1 + 4) & ~3) + argumentBytes;

        [Tooltip("켜면 무대가 입힌 자세를 VMC로 보낸다")]
        [SerializeField] bool sending;
        [Tooltip("받는 쪽 IPv4 주소")]
        [SerializeField] string host = DefaultHost;
        [Tooltip("받는 쪽 UDP 포트(VMC 기본 39539)")]
        [SerializeField] int port = DefaultPort;

        readonly OscWriter _writer = new OscWriter(MaxDatagramSize);
        readonly byte[] _datagram = new byte[MaxDatagramSize];
        readonly Vector3[] _bonePositions = new Vector3[MotionFrame.BoneCount];
        HumanoidRetargeter _retargeter;
        Socket _socket;
        string _openHost;
        int _openPort;
        string _failedHost;
        int _failedPort = -1;
        bool _targetIsLocal;
        bool _positionsRead;
        bool _warnedSelfLoop;
        double _startTime = double.NaN;
        Vector3 _lastHipsPosition = new Vector3(0f, NormalizedHumanoidRig.HipsHeight, 0f);

        /// <summary>Off by default. Turning it off closes the socket.</summary>
        public bool Sending
        {
            get => sending;
            set => sending = value;
        }

        /// <summary>Receiver's IPv4 address. A change reopens the socket in the next LateUpdate.</summary>
        public string Host
        {
            get => host;
            set => host = value;
        }

        /// <summary>Receiver's UDP port. A change reopens the socket in the next LateUpdate.</summary>
        public int Port
        {
            get => port;
            set => port = value;
        }

        /// <summary>Whose <see cref="HumanoidRetargeter.LastFrame"/> to send. Null means the one on this GameObject.</summary>
        public HumanoidRetargeter Retargeter
        {
            get => _retargeter;
            set
            {
                _retargeter = value;
                _positionsRead = false;
            }
        }

        /// <summary>True while a socket to <see cref="Host"/>:<see cref="Port"/> is open.</summary>
        public bool IsOpen => _socket != null;

        /// <summary>True while sending would reach the stage's own VMC input; nothing is sent then.</summary>
        public bool IsSelfLoop { get; private set; }

        /// <summary>Frames encoded and handed to the socket since this component started.</summary>
        public int FramesSent { get; private set; }

        /// <summary>Datagrams handed to the socket, failed ones included.</summary>
        public int DatagramsSent { get; private set; }

        /// <summary>Sends that returned an error (no receiver, buffer full). They are dropped.</summary>
        public int SendErrorCount { get; private set; }

        /// <summary>Datagrams of the last sent frame.</summary>
        public int LastDatagramCount { get; private set; }

        /// <summary>Bytes of the largest datagram sent so far.</summary>
        public int LargestDatagram { get; private set; }

        void LateUpdate()
        {
            if (!sending)
            {
                CloseSocket();
                return;
            }
            if (_retargeter == null && !TryGetComponent(out _retargeter)) return;
            if (_retargeter.LastAppliedUnityFrame != Time.frameCount) return; // no frame applied this Unity frame
            if (!EnsureOpen()) return;
            if (CheckSelfLoop()) return;
            Send(_retargeter.LastFrame);
        }

        /// <summary>
        /// Encodes <paramref name="frame"/> and sends it now, if the socket is open (open it with
        /// <see cref="Sending"/> or <see cref="Open"/>). Does not look at the self-loop check, which
        /// LateUpdate does. Returns the number of datagrams handed to the socket. Does not allocate.
        /// </summary>
        public int Send(MotionFrame frame)
        {
            if (frame == null || _socket == null) return 0;
            ReadBonePositions();
            var now = MotionClock.Seconds;
            if (double.IsNaN(_startTime)) _startTime = now;

            var datagrams = 0;
            var size = VmcOsc.BundleHeaderSize + 4 + OkMessageSize + 4 + TimeMessageSize + 4 + RootMessageSize;
            _writer.Clear();
            _writer.BeginBundle();
            _writer.BeginMessage(OkAddress, "i");
            _writer.Int(1);
            _writer.EndMessage();
            _writer.BeginMessage(TimeAddress, "f");
            _writer.Float((float)(now - _startTime));
            _writer.EndMessage();
            WritePose(RootAddress, RootName, Vector3.zero, Quaternion.identity);

            var hips = frame.HipsPosition;
            if (IsFinite(hips)) _lastHipsPosition = hips;
            for (var b = 0; b < MotionFrame.BoneCount; b++)
            {
                if (!(frame.BoneConfidence[b] > 0f)) continue; // VMC has no confidence: an untracked bone is left out
                if (!TryNormalize(frame.BoneRotations[b], out var rotation)) continue;
                var need = 4 + BoneMessageSizes[b];
                if (size + need > MaxDatagramSize)
                {
                    datagrams += Flush();
                    _writer.Clear();
                    _writer.BeginBundle();
                    size = VmcOsc.BundleHeaderSize;
                }
                size += need;
                var position = b == (int)HumanBodyBones.Hips ? _lastHipsPosition : _bonePositions[b];
                WritePose(BoneAddress, BoneNames[b], position, rotation);
            }
            datagrams += Flush();
            FramesSent++;
            LastDatagramCount = datagrams;
            return datagrams;
        }

        /// <summary>
        /// Opens the socket to <see cref="Host"/>:<see cref="Port"/> now (LateUpdate does it while
        /// <see cref="Sending"/>). False, with one warning per address, when the address is not an
        /// IPv4 address or the port is out of range.
        /// </summary>
        public bool Open() => EnsureOpen();

        void WritePose(string address, string name, Vector3 position, Quaternion rotation)
        {
            _writer.BeginMessage(address, PoseTags);
            _writer.String(name);
            _writer.Float(position.x);
            _writer.Float(position.y);
            _writer.Float(position.z);
            _writer.Float(rotation.x);
            _writer.Float(rotation.y);
            _writer.Float(rotation.z);
            _writer.Float(rotation.w);
            _writer.EndMessage();
        }

        int Flush()
        {
            _writer.EndBundle();
            var written = _writer.Written;
            written.CopyTo(_datagram);
            _socket.Send(_datagram, 0, written.Length, SocketFlags.None, out var error);
            // 받는 쪽이 없으면 이전 데이터그램의 ICMP 거부가 여기 오류로 온다. 그 프레임은 버린다.
            if (error != SocketError.Success) SendErrorCount++;
            DatagramsSent++;
            if (written.Length > LargestDatagram) LargestDatagram = written.Length;
            return 1;
        }

        // Rig bones are identity in the T-pose; their local offsets are the sending model's bone positions.
        void ReadBonePositions()
        {
            if (_positionsRead) return;
            if (_retargeter == null && !TryGetComponent(out _retargeter)) return;
            var rig = _retargeter.SourceRig;
            for (var b = 0; b < _bonePositions.Length; b++)
            {
                var t = rig.GetBone((HumanBodyBones)b);
                _bonePositions[b] = t != null ? t.localPosition : Vector3.zero;
            }
            _positionsRead = true;
        }

        bool EnsureOpen()
        {
            if (_socket != null && _openPort == port && string.Equals(_openHost, host, StringComparison.Ordinal)) return true;
            CloseSocket();
            if (_failedPort == port && string.Equals(_failedHost, host, StringComparison.Ordinal)) return false;

            if (port <= 0 || port > IPEndPoint.MaxPort || !IPAddress.TryParse(host ?? string.Empty, out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork)
                return Fail($"[Output] VMC target {host}:{port} is not an IPv4 address and port; not sending.");
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
                // UDP connect는 주소만 정한다. 받는 쪽이 없어도 실패하지 않는다.
                _socket.Connect(new IPEndPoint(address, port));
            }
            catch (SocketException e)
            {
                _socket?.Close();
                _socket = null;
                return Fail($"[Output] VMC socket to {host}:{port} could not be opened ({e.Message}); not sending.");
            }
            _openHost = host;
            _openPort = port;
            _targetIsLocal = IsLocalAddress(address);
            _warnedSelfLoop = false;
            Debug.Log($"[Output] sending VMC to {host}:{port}");
            return true;
        }

        bool Fail(string warning)
        {
            Debug.LogWarning(warning);
            _failedHost = host;
            _failedPort = port;
            return false;
        }

        bool CheckSelfLoop()
        {
            var loop = _targetIsLocal && _retargeter.Source is VmcUdpMotionSource input && input.Port == _openPort;
            if (loop && !_warnedSelfLoop)
                Debug.LogWarning($"[Output] the stage's VMC input listens on port {_openPort} of this machine; " +
                                 "sending there would feed the stage its own output. Not sending to that port.");
            _warnedSelfLoop = loop;
            IsSelfLoop = loop;
            return loop;
        }

        static bool IsLocalAddress(IPAddress address)
        {
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any)) return true;
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                    if (address.Equals(unicast.Address)) return true;
            }
            catch (NetworkInformationException)
            {
                // 목록을 못 읽으면 루프백만 이 기기로 본다
            }
            return false;
        }

        void CloseSocket()
        {
            if (_socket == null) return;
            _socket.Close();
            _socket = null;
            _openHost = null;
            _openPort = 0;
            IsSelfLoop = false;
        }

        void OnDisable() => CloseSocket();

        void OnDestroy() => CloseSocket();

        static bool TryNormalize(Quaternion q, out Quaternion result)
        {
            result = Quaternion.identity;
            var sq = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (double.IsNaN(sq) || double.IsInfinity(sq) || sq < 1e-8) return false;
            var inv = (float)(1.0 / Math.Sqrt(sq));
            result = new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
            return true;
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }
}
