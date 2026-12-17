using Unity.Cinemachine;
using UnityEngine;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Retarget;

namespace VirtualLive.Stage
{
    /// <summary>
    /// A per-avatar correction (IK: foot lock, hand penetration) on the real bones, after UniVRM has
    /// written this frame's pose to them and before the cameras move (ARCHITECTURE.md "데이터 흐름").
    /// </summary>
    public interface IAvatarCorrection
    {
        /// <summary>
        /// Called once per avatar per frame while the stage is ready. Must not allocate per frame and
        /// must not throw (invariant 5).
        /// </summary>
        void Correct(StageAvatar avatar);

        /// <summary>
        /// Forget what earlier frames left (lock points, speeds), as if the avatars were met for the
        /// first time. Called when the input's hips jump (a clip boundary, #205) before this frame's
        /// <see cref="Correct"/>. Must not allocate or throw. Does nothing by default.
        /// </summary>
        void ResetState() { }
    }

    /// <summary>
    /// The stage's LateUpdate: per-avatar correction, then the cameras, in that order, in one place.
    /// <para>
    /// UniVRM copies the control rig to the real bones in <c>Vrm10Instance.LateUpdate</c> (11000), so
    /// this runs right after it (<see cref="ExecutionOrder"/>) and before <c>StageOutput</c> (12000)
    /// and the render. The brain is in <see cref="CinemachineBrain.UpdateMethods.ManualUpdate"/> and
    /// this component updates it after the correction, instead of the brain's own LateUpdate (script
    /// order 100, before UniVRM). A camera that follows an avatar then sees the corrected bones.
    /// </para>
    /// <para>
    /// Until <see cref="Retargeter"/> has applied its first frame (<see cref="HumanoidRetargeter.HasPose"/>)
    /// the avatars stand in the T-pose they were loaded in. Then the correction does not run and the
    /// avatars' renderers do not draw (#204): a foot lock planted on the T-pose would pull the legs
    /// back to that spot when the first frame puts the hips elsewhere, and the T-pose would be sent.
    /// From the Unity frame of the first frame on, both run as usual; a correction then meets each
    /// avatar for the first time and starts from nothing.
    /// </para>
    /// <para>
    /// Clip boundary (#205): when a newly applied frame's hips jumped sideways from the last applied
    /// one (<see cref="MotionCleanup.IsHipsJump"/>, the same rule cleanup uses not to blend it), the
    /// sender has moved to the next clip at that clip's own place. In that Unity frame the correction
    /// is reset (<see cref="IAvatarCorrection.ResetState"/>) before it runs, and unless
    /// <see cref="CutsLocked"/> is set or <see cref="BoundaryCuts"/> is off the stage cuts to another shot (<see cref="BoundaryShot"/>) before the
    /// brain updates, so the jump is hidden by the cut. At most one such cut per
    /// <see cref="BoundaryCutCooldownSeconds"/>: an input that spreads one jump over two frames
    /// (the remote stage's interpolation) cuts once.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class StageLateUpdate : MonoBehaviour
    {
        /// <summary>After UniVRM writes the real bones (11000), before StageOutput (12000).</summary>
        public const int ExecutionOrder = 11500;

        /// <summary>
        /// After a boundary cut, further jumps within this time (seconds of Unity's unscaled time)
        /// reset the correction but do not cut again.
        /// </summary>
        public const double BoundaryCutCooldownSeconds = 1.0;

        // 경계 컷이 고르는 구도의 순서: 지금 구도가 아닌 첫 구도. Wide와 TwoShot은 정면에서 거리만 조금 달라(z 5.0 m·30°,
        // 3.7 m·36°) 둘 사이의 컷은 점프를 가리지 못하고 튄 화면처럼 보인다. 그래서 옆 아래에서 보는 LowAngle이 먼저다.
        static readonly StageShot[] s_boundaryShots = { StageShot.LowAngle, StageShot.Wide, StageShot.TwoShot };

        StageRig _rig;
        int _shown = -1;       // 아바타 렌더러를 마지막으로 맞춘 상태: -1 아직, 0 숨김, 1 보임
        int _shownAvatars = -1; // 그때의 아바타 수(불러오는 동안 늘어난다)
        HumanoidRetargeter _watched; // 엉덩이를 지켜보는 리타기터(바뀌면 처음부터)
        int _seenApplied = -1;      // 마지막으로 본 리타기터의 AppliedFrameCount
        Vector3 _lastHips;
        double _lastHipsTime;
        bool _hasLastHips;
        double _lastBoundaryCutTime = double.NegativeInfinity;

        /// <summary>The correction to run on each avatar, or null for none (the step still runs).</summary>
        public IAvatarCorrection Correction { get; set; }

        /// <summary>
        /// Whose first frame lets the avatars show and the correction run. Null: they always do.
        /// </summary>
        public HumanoidRetargeter Retargeter { get; set; }

        /// <summary>Whether the avatars are drawn (false until <see cref="Retargeter"/> has a pose).</summary>
        public bool AvatarsShown => _shown == 1;

        /// <summary>t3: when the correction step of the last frame ended, on <see cref="MotionClock"/>.</summary>
        public double LastCorrectionTime { get; private set; } = double.NaN;

        /// <summary>The Unity frame of <see cref="LastCorrectionTime"/>.</summary>
        public int LastCorrectionUnityFrame { get; private set; } = -1;

        /// <summary>The Unity frame in which this component last updated the cameras.</summary>
        public int LastCameraUnityFrame { get; private set; } = -1;

        /// <summary>
        /// True while someone else holds the cuts (<see cref="StageBootstrap.CutsLocked"/>, #187): a
        /// clip boundary then only resets the correction and does not cut.
        /// </summary>
        public bool CutsLocked { get; set; }

        /// <summary>
        /// Whether a clip boundary cuts (<see cref="StageBootstrap.BoundaryCuts"/>). Off on the remote
        /// camera director's stage, where a person holds the cuts; the correction still resets.
        /// </summary>
        public bool BoundaryCuts { get; set; } = true;

        /// <summary>Clip boundaries (hips jumps in the applied frames) seen so far.</summary>
        public int BoundaryCount { get; private set; }

        /// <summary>The Unity frame of the last clip boundary, or -1.</summary>
        public int LastBoundaryUnityFrame { get; private set; } = -1;

        /// <summary>Cuts the stage made by itself at clip boundaries.</summary>
        public int BoundaryCutCount { get; private set; }

        /// <summary>
        /// The shot a boundary cut goes to from <paramref name="current"/>: <see cref="StageShot.LowAngle"/>,
        /// or <see cref="StageShot.Wide"/> when the stage is already on LowAngle. Wide and TwoShot both look
        /// at the stage from the front, so a cut between them would look like a glitch rather than hide the
        /// jump. Shots the director does not have are skipped. Returns <paramref name="current"/> when there
        /// is no other shot.
        /// </summary>
        public static StageShot BoundaryShot(StageCameraDirector director, StageShot current)
        {
            if (director == null) return current;
            for (var i = 0; i < s_boundaryShots.Length; i++)
            {
                var shot = s_boundaryShots[i];
                if (shot != current && director.HasShot(shot)) return shot;
            }
            return current;
        }

        internal void Initialize(StageRig rig)
        {
            _rig = rig;
        }

        void LateUpdate() => Tick();

        /// <summary>
        /// This frame's step: avatars shown or hidden, clip boundary, correction, cameras. The
        /// component's LateUpdate calls it; tests call it on a disabled component to check that it
        /// does not allocate (invariant 5).
        /// </summary>
        public void Tick()
        {
            if (_rig == null) return;
            var retargeter = Retargeter;
            var posed = retargeter == null || retargeter.HasPose;
            ShowAvatars(posed);
            var correction = Correction;
            if (posed && DetectBoundary(retargeter)) OnBoundary(correction);
            if (correction != null && posed)
            {
                var avatars = _rig.Avatars;
                for (var i = 0; i < avatars.Count; i++)
                {
                    var avatar = avatars[i];
                    if (avatar?.Instance == null) continue;
                    try
                    {
                        correction.Correct(avatar);
                    }
                    catch (System.Exception e)
                    {
                        // 보정이 실패해도 카메라와 송출은 이 프레임을 그린다(불변식 5).
                        Debug.LogException(e, this);
                    }
                }
            }
            LastCorrectionTime = MotionClock.Seconds;
            LastCorrectionUnityFrame = Time.frameCount;

            var brain = _rig.Director != null ? _rig.Director.Brain : null;
            if (brain != null && brain.isActiveAndEnabled)
            {
                brain.ManualUpdate();
                LastCameraUnityFrame = Time.frameCount;
            }
        }

        // 새로 입힌 프레임의 엉덩이가 직전에 입힌 프레임에서 뛰었는지(#205). 같은 프레임을 두 번 보지 않는다.
        bool DetectBoundary(HumanoidRetargeter retargeter)
        {
            if (retargeter != _watched)
            {
                _watched = retargeter;
                _seenApplied = -1;
                _hasLastHips = false;
            }
            if (retargeter == null || retargeter.AppliedFrameCount == _seenApplied) return false;
            _seenApplied = retargeter.AppliedFrameCount;
            var hips = retargeter.LastFrame.HipsPosition;
            var time = retargeter.LastRetargetTime;
            if (!IsFinite(hips)) return false; // 리타기터도 유한하지 않은 엉덩이는 입히지 않는다
            var jumped = _hasLastHips && MotionCleanup.IsHipsJump(_lastHips, hips, time - _lastHipsTime);
            _lastHips = hips;
            _lastHipsTime = time;
            _hasLastHips = true;
            return jumped;
        }

        void OnBoundary(IAvatarCorrection correction)
        {
            BoundaryCount++;
            LastBoundaryUnityFrame = Time.frameCount;
            if (correction != null)
            {
                try
                {
                    correction.ResetState();
                }
                catch (System.Exception e)
                {
                    Debug.LogException(e, this);
                }
            }
            // 디렉터가 컷을 쥐고 있으면(#187) 오퍼레이터 무대도(CutsLocked), 사람이 컷을 쥔 디렉터 무대도(BoundaryCuts 끔)
            // 스스로 컷하지 않는다(PR #209 결정). 점프는 컷 없이 보인다.
            if (CutsLocked || !BoundaryCuts) return;
            var now = Time.unscaledTimeAsDouble;
            if (now - _lastBoundaryCutTime < BoundaryCutCooldownSeconds) return;
            var director = _rig.Director;
            if (director == null) return;
            var shot = BoundaryShot(director, director.CurrentShot);
            if (shot == director.CurrentShot || !director.Cut(shot)) return;
            _lastBoundaryCutTime = now;
            BoundaryCutCount++;
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        // 바뀔 때만 렌더러를 찾아 켜고 끈다(프레임마다 할당하지 않는다). forceRenderingOff라 그림자도 빠지고,
        // 아바타의 GameObject와 Animator, UniVRM 런타임은 그대로 돈다.
        void ShowAvatars(bool show)
        {
            var avatars = _rig.Avatars;
            var state = show ? 1 : 0;
            if (state == _shown && avatars.Count == _shownAvatars) return;
            _shown = state;
            _shownAvatars = avatars.Count;
            for (var i = 0; i < avatars.Count; i++)
            {
                var instance = avatars[i]?.Instance;
                if (instance == null) continue;
                foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
                    renderer.forceRenderingOff = !show;
            }
        }
    }
}
