using Unity.Cinemachine;
using UnityEngine;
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
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class StageLateUpdate : MonoBehaviour
    {
        /// <summary>After UniVRM writes the real bones (11000), before StageOutput (12000).</summary>
        public const int ExecutionOrder = 11500;

        StageRig _rig;
        int _shown = -1;       // 아바타 렌더러를 마지막으로 맞춘 상태: -1 아직, 0 숨김, 1 보임
        int _shownAvatars = -1; // 그때의 아바타 수(불러오는 동안 늘어난다)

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

        internal void Initialize(StageRig rig)
        {
            _rig = rig;
        }

        void LateUpdate()
        {
            if (_rig == null) return;
            var retargeter = Retargeter;
            var posed = retargeter == null || retargeter.HasPose;
            ShowAvatars(posed);
            var correction = Correction;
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
