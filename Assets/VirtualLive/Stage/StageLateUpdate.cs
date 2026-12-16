using Unity.Cinemachine;
using UnityEngine;
using VirtualLive.Input;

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
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class StageLateUpdate : MonoBehaviour
    {
        /// <summary>After UniVRM writes the real bones (11000), before StageOutput (12000).</summary>
        public const int ExecutionOrder = 11500;

        StageRig _rig;

        /// <summary>The correction to run on each avatar, or null for none (the step still runs).</summary>
        public IAvatarCorrection Correction { get; set; }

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
            var correction = Correction;
            if (correction != null)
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
    }
}
