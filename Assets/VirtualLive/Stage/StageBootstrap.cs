using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UniVRM10;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Retarget;

namespace VirtualLive.Stage
{
    public enum StageStatus
    {
        NotBuilt,
        Building,
        Ready,
        MissingAvatars,
        Failed,
    }

    // 무대를 코드로 만든다. 장면에는 이 컴포넌트 하나만 둔다.
    // 다시 Build하면 이전 무대를 지우고 StageLayout 값으로 같은 무대를 다시 만든다.
    // 아바타 파일이 없으면 받는 명령을 경고로 알리고 예외 없이 멈춘다(MissingAvatars).
    // 모션: 같은 GameObject의 HumanoidRetargeter가 MotionSource의 프레임을 클린업을 거쳐 두 아바타에 입힌다.
    // 클린업은 CleanMotion으로, 그 안의 떨림 필터(One Euro)는 SmoothMotion으로 끄고 켠다(둘 다 기본 켜짐).
    // MotionSource를 Build 전에 넣지 않으면 기본 입력을 OpenDefaultMotion으로 MotionPort에 열고 닫는다.
    // 무대는 어댑터를 모른다. 여는 함수와 포트는 입력 고르기(MotionInputSelector)가 넣는다(장면에서는 BVH 송신기, UDP 39600).
    // 기본 입력이 포트를 열지 못해 Stopped로 남으면 ReopenMotion으로 다시 연다(운영자 콘솔의 "다시 열기").
    // 표정: 같은 GameObject의 StageFaceExpressions가 리타기팅 다음 Update에서 입힌 프레임의 얼굴을 두 아바타의 VRM 표정으로 옮긴다.
    // LateUpdate: UniVRM이 실제 뼈를 쓴 뒤 무대의 StageLateUpdate가 AvatarCorrection을 아바타마다 돌리고 카메라를 갱신한다.
    // 기본 보정은 발 고정(FootLockCorrection)이고 LockFeet로 끄고 켠다(기본 켜짐).
    [DefaultExecutionOrder(-1000)]
    public sealed class StageBootstrap : MonoBehaviour
    {
        [Tooltip("비우면 Assets/Avatars/Downloaded")]
        [SerializeField] string avatarDirectory = "";
        [SerializeField] bool buildOnStart = true;
        [Tooltip("MotionSource를 따로 넣지 않았을 때 기본 입력(입력 고르기가 정한다)을 받을지")]
        [SerializeField] bool receiveMotion = true;
        [Tooltip("기본 입력의 UDP 포트. 0이면 입력 고르기가 그 입력의 기본 포트로 정한다")]
        [SerializeField] int motionPort;
        [Tooltip("끄면 가림·끊김을 메우지 않고 입력을 그대로 입힌다(전후 비교용). Play 중에도 바꿀 수 있다")]
        [SerializeField] bool cleanMotion = true;
        [Tooltip("끄면 떨림을 거르지 않는다(전후 비교용). 클린업이 켜져 있을 때만 돈다. Play 중에도 바꿀 수 있다")]
        [SerializeField] bool smoothMotion = true;
        [SerializeField] OneEuroSettings smoothing = OneEuroSettings.Default;
        [Tooltip("끄면 발을 고정하지 않는다(전후 비교용). Play 중에도 바꿀 수 있고 0.3초 동안 섞어 넘어간다")]
        [SerializeField] bool lockFeet = true;
        [SerializeField] FootLockSettings footLock = FootLockSettings.Default;

        int _generation;
        bool _standbyPose;
        IMotionSource _ownedSource;
        HumanoidRetargeter _retargeter;
        StageFaceExpressions _face;
        FootLockCorrection _footLock;
        IAvatarCorrection _avatarCorrection;
        bool _avatarCorrectionSet;

        public StageStatus Status { get; private set; } = StageStatus.NotBuilt;
        public StageRig Rig { get; private set; }
        public StageCameraDirector Director => Rig?.Director;

        /// <summary>
        /// Cleanup (hold occluded bones, fill dropouts, blend the returns) between the input and
        /// the avatars. On by default; off applies the input as it is, for before/after comparison.
        /// </summary>
        public bool CleanMotion
        {
            get => cleanMotion;
            set
            {
                cleanMotion = value;
                Retargeter.Cleanup.Enabled = value;
            }
        }

        /// <summary>
        /// The per-bone One Euro filter against jitter, inside cleanup. On by default; off is
        /// cleanup without it. Does nothing while <see cref="CleanMotion"/> is off.
        /// </summary>
        public bool SmoothMotion
        {
            get => smoothMotion;
            set
            {
                smoothMotion = value;
                Retargeter.Cleanup.Smoothing = value;
            }
        }

        /// <summary>
        /// The operator's standby pose request (#183, issue #19 decision 6): on, the avatars blend
        /// into an arms-down standing pose over <see cref="MotionCleanup.StandbyBlendSeconds"/> and
        /// stay there until it is switched off, which blends back into the input. Off by default and
        /// never switched by the stage itself. Not saved with the scene: it is a Play-time request.
        /// </summary>
        public bool StandbyPose
        {
            get => _standbyPose;
            set
            {
                _standbyPose = value;
                Retargeter.Cleanup.Standby = value;
            }
        }

        /// <summary>
        /// True while someone else holds the camera cuts (#187: a remote camera director, issue #19
        /// decision 3). The operator console's camera buttons and keys are off while it is set.
        /// It only marks who cuts: <see cref="StageCameraDirector.Cut"/> still works, and whoever
        /// set it calls it. Lives on the stage, not on <see cref="Director"/>, so it survives a
        /// rebuild. The stage never sets it itself; off by default and not saved with the scene.
        /// While it is set the stage also does not cut by itself at a clip boundary (#205,
        /// <see cref="StageLateUpdate"/>).
        /// </summary>
        public bool CutsLocked
        {
            get => _cutsLocked;
            set
            {
                _cutsLocked = value;
                if (Rig?.LateStep != null) Rig.LateStep.CutsLocked = value;
            }
        }

        bool _cutsLocked;

        /// <summary>
        /// Whether the stage cuts by itself at a clip boundary (#205, <see cref="StageLateUpdate"/>).
        /// On by default. The remote camera director's role session turns it off on the director's
        /// stage: a person holds the cuts there, so no shot nobody chose may go out (PR #209
        /// decision). Unlike <see cref="CutsLocked"/> it leaves the console's camera buttons on. The
        /// foot lock still restarts at a boundary. Not saved with the scene.
        /// </summary>
        public bool BoundaryCuts
        {
            get => _boundaryCuts;
            set
            {
                _boundaryCuts = value;
                if (Rig?.LateStep != null) Rig.LateStep.BoundaryCuts = value;
            }
        }

        bool _boundaryCuts = true;

        /// <summary>
        /// True while the stage dances to another client's poses (#188: the remote camera director,
        /// issue #19). There is then no local input to fault or reopen, so the operator console
        /// hides its fault section and the source section's reopen button and hint. Set by whoever
        /// put the remote input in (the role session), never by the stage; off by default and not
        /// saved with the scene.
        /// </summary>
        public bool MotionIsRemote { get; set; }

        /// <summary>The filter's min cutoff, beta and derivative cutoff.</summary>
        public OneEuroSettings Smoothing
        {
            get => smoothing;
            set
            {
                smoothing = value.Sanitized();
                Retargeter.Cleanup.SmoothingSettings = smoothing;
            }
        }

        /// <summary>
        /// Foot locking on both avatars, the default <see cref="AvatarCorrection"/>. On by default;
        /// off blends the feet back to the retargeted pose, for before/after comparison.
        /// </summary>
        public bool LockFeet
        {
            get => lockFeet;
            set
            {
                lockFeet = value;
                FootLock.Enabled = value;
            }
        }

        /// <summary>Contact thresholds and blend times of the foot lock.</summary>
        public FootLockSettings FootLockSettings
        {
            get => footLock;
            set
            {
                footLock = value.Sanitized();
                FootLock.Settings = footLock;
            }
        }

        /// <summary>The stage's foot lock (the default correction), to read its state.</summary>
        public FootLockCorrection FootLock => _footLock ??= new FootLockCorrection
        {
            Enabled = lockFeet, Settings = footLock, Contact = Retargeter.FootContact, // 디딤은 원본에서 정한다(#206)
        };

        /// <summary>
        /// The per-avatar correction run after UniVRM writes the real bones and before the cameras
        /// (<see cref="StageLateUpdate"/>). The default is <see cref="FootLock"/>; null runs the step
        /// with no correction. Kept across rebuilds; it runs once the stage is ready.
        /// </summary>
        public IAvatarCorrection AvatarCorrection
        {
            get => _avatarCorrectionSet ? _avatarCorrection : FootLock;
            set
            {
                _avatarCorrection = value;
                _avatarCorrectionSet = true;
                if (Status == StageStatus.Ready && Rig?.LateStep != null) Rig.LateStep.Correction = value;
            }
        }

        public bool ReceiveMotion
        {
            get => receiveMotion;
            set => receiveMotion = value;
        }

        /// <summary>
        /// Opens the default input on a UDP port. Build calls it when no <see cref="MotionSource"/> was
        /// set, and <see cref="ReopenMotion"/> calls it again. The stage knows no input adapter
        /// (invariant 1): the input selector puts its default entry here (ARCHITECTURE.md "입력 고르기").
        /// Null leaves the stage without a default input.
        /// </summary>
        public Func<int, IMotionSource> OpenDefaultMotion { get; set; }

        /// <summary>UDP port of the default input. Takes effect at the next Build or <see cref="ReopenMotion"/>.</summary>
        public int MotionPort
        {
            get => motionPort;
            set => motionPort = value;
        }

        /// <summary>
        /// True while the input is the default one the stage opened itself; only that one can be
        /// reopened. A source set from outside belongs to its caller.
        /// </summary>
        public bool CanReopenMotion => _ownedSource != null && _retargeter != null && _retargeter.Source == _ownedSource;

        /// <summary>
        /// Closes the default input and opens it again on <see cref="MotionPort"/>, e.g. after it
        /// stayed <see cref="MotionSourceStatus.Stopped"/> because the port was taken. Returns false
        /// without throwing when there is nothing to reopen (<see cref="CanReopenMotion"/>) or the
        /// port still cannot be opened (the new source is then Stopped and can be reopened again).
        /// The avatars keep their last pose meanwhile.
        /// </summary>
        public bool ReopenMotion()
        {
            if (!CanReopenMotion || OpenDefaultMotion == null) return false;
            _ownedSource.Dispose();
            _ownedSource = OpenDefaultMotion(motionPort);
            _retargeter.Source = _ownedSource;
            var opened = _ownedSource != null && _ownedSource.Status != MotionSourceStatus.Stopped;
            Debug.Log(opened
                ? $"[Stage] reopened motion input on UDP {motionPort}"
                : $"[Stage] motion input on UDP {motionPort} is still stopped");
            return opened;
        }

        /// <summary>
        /// The input the avatars dance to. Set before Build to use another source; the caller then
        /// owns (disposes) it. Left null, Build opens the default input (<see cref="OpenDefaultMotion"/>)
        /// and owns it.
        /// </summary>
        public IMotionSource MotionSource
        {
            get => _retargeter != null ? _retargeter.Source : null;
            set
            {
                if (_ownedSource != null && _ownedSource != value)
                {
                    _ownedSource.Dispose();
                    _ownedSource = null;
                }
                Retargeter.Source = value;
            }
        }

        public HumanoidRetargeter Retargeter
        {
            get
            {
                if (_retargeter == null && !TryGetComponent(out _retargeter))
                    _retargeter = gameObject.AddComponent<HumanoidRetargeter>();
                return _retargeter;
            }
        }

        /// <summary>
        /// Drives the avatars' VRM expressions from the applied frame's face (ARCHITECTURE.md "표정").
        /// Added next to the retargeter; Build gives it the avatars.
        /// </summary>
        public StageFaceExpressions Face
        {
            get
            {
                if (_face == null && !TryGetComponent(out _face))
                    _face = gameObject.AddComponent<StageFaceExpressions>();
                _face.Retargeter = Retargeter;
                return _face;
            }
        }

        public string AvatarDirectory
        {
            get => string.IsNullOrEmpty(avatarDirectory)
                ? StageLayout.ResolveAvatarDirectory(System.Environment.GetCommandLineArgs(), Application.dataPath)
                : avatarDirectory;
            set => avatarDirectory = value;
        }

        public bool BuildOnStart
        {
            get => buildOnStart;
            set => buildOnStart = value;
        }

        IEnumerator Start()
        {
            if (buildOnStart) yield return Build();
        }

        public IEnumerator Build()
        {
            Clear();
            var generation = ++_generation;
            Status = StageStatus.Building;

            var missing = MissingAvatarFiles();
            if (missing != null)
            {
                Debug.LogWarning(Application.isEditor
                    ? $"[Stage] avatar files missing in {AvatarDirectory}: {missing}. " +
                      $"Run `{StageLayout.FetchCommand}` from the project root, then press Play again."
                    : $"[Stage] avatar files missing in {AvatarDirectory}: {missing}. " +
                      $"Start the app with `{StageLayout.AvatarDirectoryArgument} <folder with the .vrm files>`.");
                Status = StageStatus.MissingAvatars;
                yield break;
            }

            if (!StageBuilder.DepthPrimingIsOff())
                Debug.LogWarning("[Stage] URP depth priming is on; Unity Toon Shader outlines will not draw.");

            Rig = StageBuilder.BuildEnvironment(transform);
            Rig.LateStep.Retargeter = Retargeter; // 첫 프레임 전에는 불러온 아바타를 숨기고 보정을 돌리지 않는다(#204)
            Rig.LateStep.CutsLocked = _cutsLocked; // 디렉터가 컷을 쥐면 클립 경계에서 스스로 컷하지 않는다(#205)
            Rig.LateStep.BoundaryCuts = _boundaryCuts; // 디렉터 무대도 스스로 컷하지 않는다(#205, PR #209 결정)
            var avatarRoot = Rig.Root.transform.Find("Avatars");

            foreach (var spec in StageLayout.Avatars)
            {
                var path = Path.Combine(AvatarDirectory, spec.FileName);
                Task<Vrm10Instance> load = StageAvatarLoader.LoadAsync(path);
                while (!load.IsCompleted) yield return null;
                if (generation != _generation)
                {
                    // 불러오는 사이에 Clear나 다른 Build가 이 무대를 버렸다.
                    if (load.Status == TaskStatus.RanToCompletion && load.Result != null) Destroy(load.Result.gameObject);
                    yield break;
                }
                if (load.IsFaulted || load.IsCanceled || load.Result == null)
                {
                    Debug.LogError($"[Stage] failed to load {spec.FileName}: {load.Exception?.GetBaseException().Message}");
                    Status = StageStatus.Failed;
                    yield break;
                }
                var instance = load.Result;
                instance.name = spec.Name;
                var t = instance.transform;
                t.SetParent(avatarRoot, false);
                t.localPosition = new Vector3(spec.X, 0f, 0f);
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one * spec.UniformScale;

                var avatar = new StageAvatar { Spec = spec, Instance = instance };
                StageBuilder.ApplyAvatarLook(avatar);
                Rig.Avatars.Add(avatar);
            }

            ConnectMotion();
            Rig.LateStep.Correction = AvatarCorrection;
            Status = StageStatus.Ready;
            Debug.Log($"[Stage] ready: {Rig.Avatars.Count} avatars, {Rig.Lights.Count} lights, " +
                      $"{Rig.Director.Shots.Count} shots, live {Rig.Director.CurrentShot}");
        }

        void ConnectMotion()
        {
            var retargeter = Retargeter;
            retargeter.ClearTargets();
            ApplyCleanup(retargeter.Cleanup);
            var face = Face;
            face.ClearTargets();
            foreach (var avatar in Rig.Avatars)
            {
                // 런타임(컨트롤 리그)을 먼저 만든다. 컨트롤 리그가 있으면 Animator의 아바타가 정규화된
                // 컨트롤 리그로 바뀌고, UniVRM이 LateUpdate에서 그 자세를 실제 뼈로 옮긴다.
                _ = avatar.Instance.Runtime;
                var animator = avatar.Instance.GetComponent<Animator>();
                // 캐릭터별 보정(#206): 불러온 T자세의 엉덩이·발목 높이로 한 번 정한다.
                var calibration = FootLockCorrection.Calibrate(avatar.Instance);
                if (!calibration.IsValid)
                    Debug.LogWarning($"[Stage] {avatar.Spec.Name} has no T-pose legs to calibrate; its hips follow the human scale.");
                // 손 위치(#231): 불러온 T자세의 머리 크기로 손을 제 얼굴 옆에 둔다.
                var head = AvatarHeadMeasure.Measure(avatar.Instance);
                if (!head.IsValid)
                    Debug.LogWarning($"[Stage] {avatar.Spec.Name} has no head mesh to measure; its hands are not kept beside its face.");
                if (!retargeter.AddTarget(animator, avatar.Instance.transform, calibration, head))
                    Debug.LogWarning($"[Stage] {avatar.Spec.Name} has no humanoid animator; it will not dance.");
                if (!face.AddTarget(avatar.Instance))
                    Debug.LogWarning($"[Stage] {avatar.Spec.Name} has no VRM runtime; its face will not move.");
            }
            if (retargeter.Source == null && receiveMotion && OpenDefaultMotion != null)
            {
                _ownedSource = OpenDefaultMotion(motionPort);
                retargeter.Source = _ownedSource;
            }
        }

        public void Clear()
        {
            _generation++;
            _retargeter?.ClearTargets();
            if (_face != null) _face.ClearTargets();
            if (Rig?.Root != null) Destroy(Rig.Root);
            Rig = null;
            Status = StageStatus.NotBuilt;
        }

        void OnValidate()
        {
            // 인스펙터에서 Play 중에 바꾼 값을 바로 적용한다.
            if (!Application.isPlaying) return;
            if (_retargeter != null) ApplyCleanup(_retargeter.Cleanup);
            if (_footLock != null)
            {
                _footLock.Enabled = lockFeet;
                _footLock.Settings = footLock;
            }
        }

        void ApplyCleanup(MotionCleanup cleanup)
        {
            cleanup.Enabled = cleanMotion;
            cleanup.Smoothing = smoothMotion;
            cleanup.SmoothingSettings = smoothing;
            cleanup.Standby = _standbyPose;
        }

        string MissingAvatarFiles()
        {
            string missing = null;
            foreach (var spec in StageLayout.Avatars)
            {
                if (File.Exists(Path.Combine(AvatarDirectory, spec.FileName))) continue;
                missing = missing == null ? spec.FileName : missing + ", " + spec.FileName;
            }
            return missing;
        }

        void OnDestroy()
        {
            Clear();
            if (_ownedSource != null)
            {
                if (_retargeter != null && _retargeter.Source == _ownedSource) _retargeter.Source = null;
                _ownedSource.Dispose();
                _ownedSource = null;
            }
        }
    }
}
