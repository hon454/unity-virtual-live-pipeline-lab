using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using Fusion.Sockets;
using UnityEngine;
using UnityEngine.Rendering;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Network;
using VirtualLive.Retarget;
using VirtualLive.Stage;

namespace VirtualLive.Network.Roles
{
    public enum RoleSessionState
    {
        /// <summary>Configured, not started yet.</summary>
        Idle,

        /// <summary>Joining the shared session.</summary>
        Starting,

        /// <summary>In the session: the operator sends, the director receives.</summary>
        Running,

        /// <summary>Could not start (no App ID, connection failed). The stage runs on without it.</summary>
        Failed,

        /// <summary>The runner shut down (server lost, left). The stage runs on without it.</summary>
        Ended,
    }

    /// <summary>
    /// One client's part in a Photon Fusion 2 Shared-mode role session (ARCHITECTURE.md "역할 세션").
    /// The operator sends a pose packet over <see cref="PoseRelay"/> in every Unity frame in which
    /// its retargeter applied a new, real frame (<see cref="PoseSendGate"/>); the director pushes
    /// what arrives, with its own arrival time (t5), into a <see cref="RemoteStageInput"/> that its
    /// stage dances to. The runner lives on its own GameObject, so Fusion destroying it on shutdown
    /// never touches the stage. Connection failure, the other client leaving and the server going
    /// away are logged and never throw: the director's input goes Stalled and its stage holds the
    /// last pose (invariant 5); the operator's stage and output never wait for the session.
    /// Sending and receiving do not allocate.
    /// <para>
    /// Camera cuts (#187, issue #19 decision 3 "가"): the director listens to its stage's
    /// <see cref="StageCameraDirector.ShotChanged"/> and sends each cut, and the live shot again every
    /// <see cref="DirectorCutBeacon.AnnounceInterval"/> seconds and when another client joins, over
    /// <see cref="CutRelay"/> (reliable). The operator cuts its stage to the director's shot and sets
    /// <see cref="StageBootstrap.CutsLocked"/> while the director holds the cuts
    /// (<see cref="RemoteCutLock"/>), so its console stops cutting; when the director leaves the lock
    /// is released and the operator cuts again. The operator times each new cut made while it was
    /// already following the director (not the first command after joining) from the director's
    /// <see cref="StageCameraDirector.Cut"/> to the first render of its output camera that shows it
    /// (<see cref="CutLatency"/>, same Mac, same <see cref="MotionClock"/>).
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(HumanoidRetargeter.ExecutionOrder + 10)]
    public sealed class RoleSession : MonoBehaviour, INetworkRunnerCallbacks
    {
        static readonly List<RoleSession> Active = new List<RoleSession>();

        SessionRole _role;
        string _sessionName;
        Task<StartGameResult> _start;
        NetworkRunner _runner;
        GameObject _runnerObject;
        bool _ownsRemoteInput;
        bool _warnedRefused, _warnedNotSent;
        double _nextPlayerCheck;

        readonly DirectorCutBeacon _beacon = new DirectorCutBeacon();
        readonly RemoteCutLock _cutLock = new RemoteCutLock();
        Action<StageShot> _onShotChanged;
        StageCameraDirector _watchedDirector;
        bool _warnedUnknownShot, _warnedCutNotSent;
        bool _cutPending;      // 오퍼레이터: 새 컷을 받았고 아직 송출 카메라에 보이지 않았다
        StageShot _pendingShot;
        double _pendingCutTime;
        double _cutLatencySum;

        /// <summary>Seconds between counts of the other clients (join and leave callbacks do not come without a network scene).</summary>
        public const double PlayerCheckInterval = 0.5;

        public SessionRole Role => _role;
        public string SessionName => _sessionName;
        public RoleSessionState State { get; private set; } = RoleSessionState.Idle;

        /// <summary>Why the session failed or ended, for logs and tests.</summary>
        public string EndReason { get; private set; }

        /// <summary>The stage this session was attached to, or null.</summary>
        public StageBootstrap Stage { get; private set; }

        /// <summary>Operator: where the applied frames come from. Defaults to the stage's retargeter.</summary>
        public HumanoidRetargeter Retargeter { get; set; }

        /// <summary>Director: the input the received packets go into (created by <see cref="Configure"/>).</summary>
        public RemoteStageInput RemoteInput { get; private set; }

        /// <summary>Operator: which frames are sent, and the counters.</summary>
        public PoseSendGate Gate { get; } = new PoseSendGate();

        /// <summary>Operator: RPCs that Fusion reported as not sent (no other client yet, or an error).</summary>
        public int NotSent { get; private set; }

        /// <summary>Operator: Fusion's result and payload size for the last RPC, for tests and logs.</summary>
        public RpcInvokeInfo LastSend { get; private set; }

        /// <summary>Director: RPCs whose length field was out of range (not handed to the buffer).</summary>
        public int Malformed { get; private set; }

        /// <summary>Other clients in the session now.</summary>
        public int OtherPlayers { get; private set; }

        /// <summary>Optional project config for the runner (tests run two runners in one process).</summary>
        public NetworkProjectConfig Config { get; set; }

        public NetworkRunner Runner => _runner;

        /// <summary>Director: the CSV log of its remote numbers (made by <see cref="Attach"/> when the request names one), or null.</summary>
        public NetCheckRecorder NetCheck { get; private set; }

        /// <summary>The role session's box on the screen (made by <see cref="Attach"/>), or null.</summary>
        public RoleOverlay Overlay { get; private set; }

        /// <summary>Director: the live shot it announces and the number of its last cut.</summary>
        public DirectorCutBeacon CutBeacon => _beacon;

        /// <summary>Operator: whether the director holds the cuts, and its live shot.</summary>
        public RemoteCutLock CutLock => _cutLock;

        /// <summary>Director: cut commands Fusion took for sending (cuts and announcements).</summary>
        public int CutsSent { get; private set; }

        /// <summary>Director: cut commands Fusion did not take (no other client yet, or an error).</summary>
        public int CutsNotSent { get; private set; }

        /// <summary>Director: Fusion's result and payload size for the last cut command.</summary>
        public RpcInvokeInfo LastCutSend { get; private set; }

        /// <summary>Operator: cut commands with a shot this stage does not know (ignored).</summary>
        public int UnknownShots { get; private set; }

        /// <summary>
        /// Operator: seconds from the director's <see cref="StageCameraDirector.Cut"/> to the end of
        /// the first render of this stage's output camera that shows the shot (t4), for the last
        /// new cut. NaN before the first.
        /// </summary>
        public double CutLatency { get; private set; } = double.NaN;

        /// <summary>Operator: new cuts timed so far, and the largest and mean <see cref="CutLatency"/>.</summary>
        public int CutLatencyCount { get; private set; }
        public double CutLatencyMax { get; private set; } = double.NaN;
        public double CutLatencyMean => CutLatencyCount > 0 ? _cutLatencySum / CutLatencyCount : double.NaN;

        /// <summary>
        /// Adds a role session to <paramref name="stage"/>'s GameObject for <paramref name="request"/>.
        /// Call before the stage builds (the startup hook runs after Awake, before Start). The
        /// director's stage gets its <see cref="RemoteInput"/> as motion source and keeps no input of
        /// its own: the input selector is removed, closing any input it opened.
        /// </summary>
        public static RoleSession Attach(StageBootstrap stage, RoleSessionRequest request)
        {
            if (stage == null) throw new ArgumentNullException(nameof(stage));
            var session = stage.gameObject.AddComponent<RoleSession>();
            session.Stage = stage;
            session.Retargeter = stage.Retargeter;
            session.Configure(request.Role, request.SessionName);
            // 역할, 세션 상태, 컷, 지연을 보이는 상자(화면 오른쪽 아래, Syphon에는 없다).
            session.Overlay = RoleOverlay.Create(stage.transform, session);
            if (request.Role == SessionRole.Director)
            {
                // 받는 쪽 흔들림 흉내(#188): 요청에 프리셋이 있으면 받은 포즈가 그 지연·흔들림·잃음을 거친다.
                var impairment = request.CreateImpairment();
                if (impairment != null) session.RemoteInput.Buffer.Impairment = impairment;
                // 흔들림 확인(#189): 요청에 net log가 있으면 창마다 원격 지연, 버퍼 수, 깊이를 CSV로 남긴다.
                if (request.NetLog != null)
                    session.NetCheck = NetCheckRecorder.Create(stage.gameObject, session.RemoteInput.Buffer, request.NetLog);
                stage.MotionSource = session.RemoteInput;
                // 콘솔이 결함 칸과 다시 열기 안내를 숨긴다(#188 결정): 디렉터에는 결함을 걸 송신기도 다시 열 입력도 없다.
                stage.MotionIsRemote = true;
                // 디렉터 무대에서는 사람이 컷을 쥔다: 클립 경계에서 스스로 컷하지 않는다(#205, PR #209 결정). 그 컷이
                // 오퍼레이터에게도 가서 아무도 고르지 않은 구도가 송출에 나가기 때문이다. 콘솔의 카메라 칸은 그대로 켜져 있다.
                stage.BoundaryCuts = false;
                // 디렉터는 입력을 열지 않는다. 입력 고르기가 연 소스는 그 컴포넌트가 지워질 때 닫힌다.
                if (stage.TryGetComponent(out MotionInputSelector selector)) Destroy(selector);
            }
            Debug.Log($"[RoleSession] {request}");
            return session;
        }

        /// <summary>Sets the role and session before Start. The director's input is made here.</summary>
        public void Configure(SessionRole role, string sessionName)
        {
            _role = role;
            _sessionName = sessionName;
            if (role == SessionRole.Director && RemoteInput == null)
            {
                RemoteInput = new RemoteStageInput();
                _ownsRemoteInput = true;
            }
        }

        void Start()
        {
            if (_role == SessionRole.None || State != RoleSessionState.Idle) return;
            if (!HasAppId())
            {
                Fail("no Photon App ID", "[RoleSession] no Fusion App ID in PhotonAppSettings; running without a role session (README \"개발 환경\")");
                return;
            }

            _runnerObject = new GameObject($"RoleSessionRunner ({RoleSessionRequest.RoleName(_role)})");
            try
            {
                _runner = _runnerObject.AddComponent<NetworkRunner>();
                _runner.AddCallbacks(this);
                var args = new StartGameArgs
                {
                    GameMode = GameMode.Shared,
                    SessionName = _sessionName,
                };
                if (Config != null) args.Config = Config;
                _start = _runner.StartGame(args);
                State = RoleSessionState.Starting;
                Active.Add(this);
            }
            catch (Exception e)
            {
                Fail(e.Message, $"[RoleSession] cannot start the session: {e.Message}; running without a role session");
            }
        }

        void OnEnable() => RenderPipelineManager.endCameraRendering += OnEndCameraRendering;

        void OnDisable() => RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;

        void Update()
        {
            if (_role == SessionRole.Director) WatchStageDirector();
            if (State == RoleSessionState.Running)
            {
                WatchPlayers();
                if (_role == SessionRole.Director) UpdateDirectorCuts();
                else if (_role == SessionRole.Operator) UpdateOperatorCuts();
                return;
            }
            if (State != RoleSessionState.Starting || _start == null || !_start.IsCompleted) return;
            var start = _start;
            _start = null;
            if (start.IsFaulted || start.IsCanceled)
            {
                var reason = start.Exception?.GetBaseException().Message ?? "canceled";
                Fail(reason, $"[RoleSession] cannot join session '{_sessionName}': {reason}; running without a role session");
                return;
            }
            if (!start.Result.Ok)
            {
                var reason = start.Result.ShutdownReason.ToString();
                Fail(reason, $"[RoleSession] cannot join session '{_sessionName}': {reason}; running without a role session");
                return;
            }
            State = RoleSessionState.Running;
            CountOthers();
            _beacon.AnnounceSoon();
            _nextPlayerCheck = Time.realtimeSinceStartupAsDouble + PlayerCheckInterval;
            Debug.Log($"[RoleSession] joined '{_sessionName}' as {RoleSessionRequest.RoleName(_role)} ({OtherPlayers} other client(s))");
        }

        // 리타기터(Update, 100) 다음에 돈다. 그 Unity 프레임에 새로 입힌 프레임이 있으면 하나 보낸다.
        void LateUpdate()
        {
            if (_role != SessionRole.Operator || State != RoleSessionState.Running) return;
            var runner = _runner;
            var retargeter = Retargeter;
            if (runner == null || !runner.IsRunning || retargeter == null) return;

            var source = retargeter.Source;
            var status = source != null ? source.Status : MotionSourceStatus.Waiting;
            var payload = default(PosePayload);
            int length;
            unsafe
            {
                var bytes = new Span<byte>(payload.Bytes, PosePayload.Capacity);
                var refused = Gate.Refused;
                if (!Gate.TryWrite(retargeter.LastFrame, retargeter.LastAppliedUnityFrame, status, bytes, out length))
                {
                    if (Gate.Refused != refused && !_warnedRefused)
                    {
                        _warnedRefused = true;
                        Debug.LogWarning($"[RoleSession] cannot pack source ID '{retargeter.LastFrame.SourceId}' " +
                                         $"(1-{PosePacketCodec.MaxSourceIdLength} printable ASCII); those frames are not sent");
                    }
                    return;
                }
            }
            payload.Length = length;
            var info = PoseRelay.RpcPose(runner, payload);
            LastSend = info;
            if (!WasSent(info.SendMessageResult))
            {
                NotSent++;
                // 상대가 아직 없으면 늘 안 보내진다. 상대가 있는데 안 보내질 때만 한 번 알린다.
                if (OtherPlayers > 0 && !_warnedNotSent)
                {
                    _warnedNotSent = true;
                    Debug.LogWarning($"[RoleSession] pose RPC not sent: {info}");
                }
            }
        }

        /// <summary>
        /// True when Fusion took the RPC for sending: <c>Sent</c> (a Shared-mode client hands it to the
        /// cloud) or one of the <c>MaskSent</c> results.
        /// </summary>
        public static bool WasSent(RpcSendMessageResult result) =>
            result == RpcSendMessageResult.Sent || (result & RpcSendMessageResult.MaskSent) != 0;

        /// <summary>Called by <see cref="PoseRelay.RpcPose"/> on the receiving client (main thread).</summary>
        internal static void Deliver(NetworkRunner runner, PosePayload payload)
        {
            var arrival = MotionClock.Seconds; // t5: 코덱 밖, 받은 쪽 시계
            for (var i = 0; i < Active.Count; i++)
            {
                var session = Active[i];
                if (session._runner == runner && session._role == SessionRole.Director) session.Receive(payload, arrival);
            }
        }

        /// <summary>Called by <see cref="CutRelay.RpcCut"/> on the receiving client (main thread).</summary>
        internal static void DeliverCut(NetworkRunner runner, CutCommand cut)
        {
            var arrival = MotionClock.Seconds;
            for (var i = 0; i < Active.Count; i++)
            {
                var session = Active[i];
                if (session._runner == runner && session._role == SessionRole.Operator) session.ReceiveCut(cut, arrival);
            }
        }

        // ---- 컷: 디렉터 ----

        // 무대를 (다시) 만들면 StageCameraDirector가 새로 생긴다. 그 디렉터의 ShotChanged를 듣는다.
        void WatchStageDirector()
        {
            var director = Stage != null && Stage.Status == StageStatus.Ready ? Stage.Director : null;
            if (director == _watchedDirector) return;
            if (_watchedDirector != null && _onShotChanged != null) _watchedDirector.ShotChanged -= _onShotChanged;
            _watchedDirector = director;
            if (director == null) return;
            _onShotChanged ??= OnShotChanged; // 대리자는 한 번만 만든다
            director.ShotChanged += _onShotChanged;
            // 디렉터가 연결된 동안 디렉터의 구도가 송출 구도다. 아무도 컷하지 않았어도 지금 구도를 알린다.
            _beacon.Cut((int)director.CurrentShot, MotionClock.Seconds);
        }

        void OnShotChanged(StageShot shot)
        {
            if (_role != SessionRole.Director) return;
            _beacon.Cut((int)shot, MotionClock.Seconds); // 디렉터 Cut의 시각: 컷 지연의 시작
            if (State == RoleSessionState.Running && _beacon.ShouldAnnounce(MotionClock.Seconds)) SendCut();
        }

        void UpdateDirectorCuts()
        {
            if (_beacon.ShouldAnnounce(MotionClock.Seconds)) SendCut();
        }

        void SendCut()
        {
            var runner = _runner;
            if (runner == null || !runner.IsRunning) return;
            var cut = new CutCommand { Shot = _beacon.Shot, Sequence = _beacon.Sequence, CutTime = _beacon.CutTime };
            var info = CutRelay.RpcCut(runner, cut);
            LastCutSend = info;
            if (WasSent(info.SendMessageResult))
            {
                CutsSent++;
                return;
            }
            CutsNotSent++;
            if (OtherPlayers > 0 && !_warnedCutNotSent)
            {
                _warnedCutNotSent = true;
                Debug.LogWarning($"[RoleSession] cut RPC not sent: {info}");
            }
        }

        // ---- 컷: 오퍼레이터 ----

        void ReceiveCut(CutCommand cut, double arrival)
        {
            if (!IsKnownShot(cut.Shot))
            {
                UnknownShots++;
                if (!_warnedUnknownShot)
                {
                    _warnedUnknownShot = true;
                    Debug.LogWarning($"[RoleSession] the director sent shot {cut.Shot}, which this stage does not know; ignored");
                }
                return;
            }
            var wasLocked = _cutLock.Locked;
            // 이미 디렉터를 따르던 중의 새 컷만 잰다. 잠기기 전의 첫 명령(늦게 들어옴, 디렉터가 다시 들어옴)의 시각은
            // 이 클라이언트가 세션에 없던 때라 컷 지연이 아니다.
            if (_cutLock.Receive(cut.Shot, cut.Sequence, cut.CutTime, arrival) && wasLocked)
            {
                _pendingShot = (StageShot)cut.Shot;
                _pendingCutTime = cut.CutTime;
                _cutPending = true;
            }
            if (!wasLocked) Debug.Log($"[RoleSession] the director holds the camera cuts in '{_sessionName}'");
            ApplyRemoteShot();
        }

        // 열거형 이름을 만들지 않고(할당 없이) 아는 구도인지 본다.
        static bool IsKnownShot(int shot) =>
            shot == (int)StageShot.Wide || shot == (int)StageShot.TwoShot || shot == (int)StageShot.LowAngle;

        void UpdateOperatorCuts()
        {
            if (_cutLock.Update(OtherPlayers, MotionClock.Seconds) && !_cutLock.Locked)
                Debug.Log($"[RoleSession] the director left '{_sessionName}'; the operator cuts again");
            ApplyRemoteShot();
        }

        // 잠긴 동안 무대 구도를 디렉터의 구도에 맞춘다. 무대를 다시 만들어 구도가 돌아가도 다시 맞춘다.
        void ApplyRemoteShot()
        {
            var stage = Stage;
            if (stage == null) return;
            stage.CutsLocked = _cutLock.Locked;
            if (!_cutLock.Locked || _cutLock.Shot < 0 || stage.Status != StageStatus.Ready) return;
            var director = stage.Director;
            var shot = (StageShot)_cutLock.Shot;
            if (director == null || !director.HasShot(shot) || director.CurrentShot == shot) return;
            director.Cut(shot);
        }

        // 오퍼레이터 송출 카메라의 렌더가 끝날 때(t4): 받은 새 컷이 처음 보이는 렌더면 디렉터 Cut부터의 시간을 잰다.
        void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!_cutPending || camera == null) return;
            var director = Stage != null ? Stage.Director : null;
            if (director == null || camera != director.OutputCamera || !director.IsOnAir(_pendingShot)) return;
            _cutPending = false;
            var latency = MotionClock.Seconds - _pendingCutTime;
            if (double.IsNaN(latency) || double.IsInfinity(latency)) return;
            CutLatency = latency;
            CutLatencyCount++;
            _cutLatencySum += latency;
            CutLatencyMax = CutLatencyCount == 1 ? latency : Math.Max(CutLatencyMax, latency);
        }

        unsafe void Receive(PosePayload payload, double arrival)
        {
            var input = RemoteInput;
            if (input == null) return;
            var length = payload.Length;
            if (length <= 0 || length > PosePayload.Capacity)
            {
                Malformed++;
                return;
            }
            input.Buffer.Push(new ReadOnlySpan<byte>(payload.Bytes, length), arrival);
        }

        static bool HasAppId()
        {
            try
            {
                var settings = PhotonAppSettings.Global;
                var appId = settings != null ? settings.AppSettings?.AppIdFusion : null;
                return !string.IsNullOrWhiteSpace(appId); // 값은 찍지 않는다
            }
            catch (Exception)
            {
                return false;
            }
        }

        void ReleaseCuts()
        {
            _cutLock.Release();
            _cutPending = false;
            if (Stage != null) Stage.CutsLocked = false;
        }

        void Fail(string reason, string warning)
        {
            ReleaseCuts();
            State = RoleSessionState.Failed;
            EndReason = reason;
            Debug.LogWarning(warning);
            Active.Remove(this);
            ShutdownRunner();
        }

        // 장면 없이 시작한 러너에는 OnPlayerJoined/Left가 오지 않는다(Fusion 2.1.4, RoleSessionTests에서 확인).
        // 그래서 0.5초마다 세션 인원을 본다.
        void WatchPlayers()
        {
            var now = Time.realtimeSinceStartupAsDouble;
            if (now < _nextPlayerCheck) return;
            _nextPlayerCheck = now + PlayerCheckInterval;
            var before = OtherPlayers;
            CountOthers();
            if (OtherPlayers > before) _beacon.AnnounceSoon(); // 늦게 들어온 클라이언트에 지금 구도를 알린다
            if (OtherPlayers > before)
                Debug.Log($"[RoleSession] another client joined '{_sessionName}' ({OtherPlayers} other client(s))");
            else if (OtherPlayers < before)
                Debug.Log(_role == SessionRole.Director
                    ? $"[RoleSession] the other client left '{_sessionName}'; the stage holds the last pose"
                    : $"[RoleSession] the other client left '{_sessionName}'");
        }

        void CountOthers()
        {
            // 방(세션)의 인원은 Photon이 바로 고친다. ActivePlayers는 장면 없는 러너에서 나간 사람을 지우지 않는다.
            var info = _runner != null && _runner.IsRunning ? _runner.SessionInfo : null;
            OtherPlayers = info != null ? Math.Max(0, info.PlayerCount - 1) : 0;
        }

        void ShutdownRunner()
        {
            var runner = _runner;
            _runner = null;
            if (runner != null)
            {
                try
                {
                    if (!runner.IsShutdown) runner.Shutdown();
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RoleSession] runner shutdown: {e.Message}");
                }
            }
            // 러너가 있으면 Shutdown이 그 GameObject를 지운다. 러너를 붙이지 못했을 때만 직접 지운다.
            if (runner == null && _runnerObject != null) Destroy(_runnerObject);
            _runnerObject = null;
        }

        void OnDestroy()
        {
            Active.Remove(this);
            ReleaseCuts();
            if (_watchedDirector != null && _onShotChanged != null) _watchedDirector.ShotChanged -= _onShotChanged;
            _watchedDirector = null;
            if (Overlay != null) Destroy(Overlay.gameObject);
            Overlay = null;
            // 원격 입력을 닫기 전에 남은 창을 쓰고 파일을 닫는다.
            if (NetCheck != null)
            {
                NetCheck.Close();
                Destroy(NetCheck);
            }
            NetCheck = null;
            ShutdownRunner();
            if (_ownsRemoteInput && RemoteInput != null)
            {
                if (Stage != null && Stage.MotionSource == RemoteInput)
                {
                    Stage.MotionSource = null;
                    Stage.MotionIsRemote = false; // 원격 입력이 없어졌다. 콘솔이 결함 칸과 다시 열기를 다시 보인다
                }
                if (Stage != null) Stage.BoundaryCuts = true; // 디렉터 역할이 끝났다: 무대가 다시 경계에서 컷한다
                RemoteInput.Dispose();
            }
            RemoteInput = null;
        }

        // ---- INetworkRunnerCallbacks ----

        // 장면이 있으면 오는 콜백. 세는 일은 WatchPlayers가 한다.
        void INetworkRunnerCallbacks.OnPlayerJoined(NetworkRunner runner, PlayerRef player) => _nextPlayerCheck = 0;
        void INetworkRunnerCallbacks.OnPlayerLeft(NetworkRunner runner, PlayerRef player) => _nextPlayerCheck = 0;

        void INetworkRunnerCallbacks.OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
        {
            if (runner != _runner && _runner != null) return;
            Active.Remove(this);
            OtherPlayers = 0;
            ReleaseCuts();
            if (State == RoleSessionState.Running || State == RoleSessionState.Starting)
            {
                State = RoleSessionState.Ended;
                EndReason = shutdownReason.ToString();
                Debug.LogWarning($"[RoleSession] session '{_sessionName}' ended: {shutdownReason}" +
                                 (_role == SessionRole.Director ? "; the stage holds the last pose" : "; the stage and output run on"));
            }
            _runner = null;
            _runnerObject = null; // Fusion이 러너 GameObject를 지운다
        }

        void INetworkRunnerCallbacks.OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) =>
            Debug.LogWarning($"[RoleSession] disconnected from the Photon server: {reason}");

        void INetworkRunnerCallbacks.OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason) =>
            Debug.LogWarning($"[RoleSession] connection failed: {reason}");

        void INetworkRunnerCallbacks.OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        void INetworkRunnerCallbacks.OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        void INetworkRunnerCallbacks.OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
        void INetworkRunnerCallbacks.OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
        void INetworkRunnerCallbacks.OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data) { }
        void INetworkRunnerCallbacks.OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
        void INetworkRunnerCallbacks.OnInput(NetworkRunner runner, NetworkInput input) { }
        void INetworkRunnerCallbacks.OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
        void INetworkRunnerCallbacks.OnConnectedToServer(NetworkRunner runner) { }
        void INetworkRunnerCallbacks.OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
        void INetworkRunnerCallbacks.OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
        void INetworkRunnerCallbacks.OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
        void INetworkRunnerCallbacks.OnSceneLoadDone(NetworkRunner runner) { }
        void INetworkRunnerCallbacks.OnSceneLoadStart(NetworkRunner runner) { }
    }
}
