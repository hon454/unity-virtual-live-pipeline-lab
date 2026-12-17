using System.Collections.Generic;
using UniVRM10;
using UnityEngine;
using VirtualLive.Retarget;

namespace VirtualLive.Stage
{
    /// <summary>
    /// The stage's default per-avatar correction: a <see cref="FootLock"/> on each avatar's real bones
    /// (ARCHITECTURE.md "무대", "리타기팅"). <see cref="StageBootstrap.LockFeet"/> turns it on and off.
    /// <para>
    /// Each avatar's lock is made the first time it is corrected. The rest ankle heights come from
    /// UniVRM's control rig (the T-pose the avatar was loaded in), so the lock does not depend on the
    /// pose the avatar happens to be in. An avatar without a control rig or leg bones is left alone.
    /// </para>
    /// </summary>
    public sealed class FootLockCorrection : IAvatarCorrection
    {
        readonly Dictionary<Vrm10Instance, FootLock> _locks = new Dictionary<Vrm10Instance, FootLock>();
        readonly List<Vrm10Instance> _dead = new List<Vrm10Instance>();
        FootLockSettings _settings = FootLockSettings.Default;
        bool _enabled = true;

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                foreach (var l in _locks.Values) if (l != null) l.Enabled = value;
            }
        }

        public FootLockSettings Settings
        {
            get => _settings;
            set
            {
                _settings = value.Sanitized();
                foreach (var l in _locks.Values) if (l != null) l.Settings = _settings;
            }
        }

        /// <summary>The lock of one avatar, once it has been corrected (null if it cannot be locked).</summary>
        public bool TryGetLock(StageAvatar avatar, out FootLock footLock)
        {
            footLock = null;
            return avatar?.Instance != null && _locks.TryGetValue(avatar.Instance, out footLock) && footLock != null;
        }

        /// <summary>
        /// Forget every lock point and speed; the next frame starts unlocked. The stage calls it at a
        /// clip boundary (#205), so a foot planted at the old place does not pull the legs there.
        /// </summary>
        public void ResetState()
        {
            foreach (var l in _locks.Values) l?.ResetState();
        }

        public void Correct(StageAvatar avatar)
        {
            var instance = avatar?.Instance;
            if (instance == null) return;
            if (!_locks.TryGetValue(instance, out var footLock))
            {
                footLock = Create(instance);
                Forget();
                _locks[instance] = footLock;
            }
            footLock?.Apply(Time.deltaTime);
        }

        FootLock Create(Vrm10Instance instance)
        {
            var rig = instance.Runtime?.ControlRig;
            if (rig == null)
            {
                Debug.LogWarning($"[FootLock] {instance.name} has no control rig; its feet are not locked.");
                return null;
            }
            // 컨트롤 리그의 ControlTarget이 실제 뼈다(UniVRM이 LateUpdate에서 쓰는 쪽).
            var hips = Real(HumanBodyBones.Hips);
            var left = Leg(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            var right = Leg(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
            if (hips == null || left == null || right == null)
            {
                Debug.LogWarning($"[FootLock] {instance.name} has no leg bones; its feet are not locked.");
                return null;
            }
            return new FootLock(instance.transform, hips, left, right) { Enabled = _enabled, Settings = _settings };

            FootLock.Leg Leg(HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones foot)
            {
                var u = Real(upper);
                var l = Real(lower);
                if (u == null || l == null || !rig.Bones.TryGetValue(foot, out var f) || f.ControlTarget == null) return null;
                // 불러온 T자세에서 루트 공간의 발목 높이(UniVRM이 컨트롤 리그를 만들 때 적어 둔다).
                return FootLock.CreateLeg(u, l, f.ControlTarget, f.InitialTargetGlobalPosition.y);
            }

            Transform Real(HumanBodyBones bone) => rig.Bones.TryGetValue(bone, out var b) ? b.ControlTarget : null;
        }

        // 무대를 다시 만들어 파괴된 아바타의 잠금을 버린다(새 아바타를 만날 때만, 프레임마다 아님).
        void Forget()
        {
            _dead.Clear();
            foreach (var key in _locks.Keys) if (key == null) _dead.Add(key);
            foreach (var key in _dead) _locks.Remove(key);
        }
    }
}
