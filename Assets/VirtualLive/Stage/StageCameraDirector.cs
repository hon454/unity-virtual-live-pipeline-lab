using System;
using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;

namespace VirtualLive.Stage
{
    // 정해 둔 구도 사이의 컷 전환. 구도마다 CinemachineCamera 하나가 있고, 살아 있는 구도만 우선순위가 높다.
    // 브레인의 기본 블렌드가 Cut이라 전환은 다음 LateUpdate에 한 번에 일어난다.
    public sealed class StageCameraDirector : MonoBehaviour
    {
        const int LivePriority = 10;
        const int IdlePriority = 0;

        readonly Dictionary<StageShot, CinemachineCamera> _shots = new Dictionary<StageShot, CinemachineCamera>();

        public Camera OutputCamera { get; private set; }
        public CinemachineBrain Brain { get; private set; }
        public StageShot CurrentShot { get; private set; }
        public IReadOnlyDictionary<StageShot, CinemachineCamera> Shots => _shots;

        public event Action<StageShot> ShotChanged;

        internal void Initialize(Camera outputCamera, CinemachineBrain brain)
        {
            OutputCamera = outputCamera;
            Brain = brain;
        }

        internal void Register(StageShot shot, CinemachineCamera camera)
        {
            _shots[shot] = camera;
            camera.Priority.Enabled = true;
            camera.Priority.Value = IdlePriority;
        }

        public bool HasShot(StageShot shot) => _shots.ContainsKey(shot);

        /// <summary>
        /// True when the brain is showing <paramref name="shot"/>'s camera now. After <see cref="Cut"/>
        /// it turns true at the brain's next LateUpdate, before the output camera renders that
        /// frame. For timing a cut to the frame it is seen in (#187). No allocation.
        /// </summary>
        public bool IsOnAir(StageShot shot) =>
            Brain != null && _shots.TryGetValue(shot, out var camera) && ReferenceEquals(Brain.ActiveVirtualCamera, camera);

        // 등록하지 않은 구도를 고르면 아무것도 바꾸지 않고 false를 돌려준다. 송출 중에 예외를 던지지 않는다.
        public bool Cut(StageShot shot)
        {
            if (!_shots.TryGetValue(shot, out var target))
            {
                Debug.LogWarning($"[Stage] no camera for shot {shot}");
                return false;
            }
            foreach (var pair in _shots)
                pair.Value.Priority.Value = pair.Key == shot ? LivePriority : IdlePriority;
            target.Prioritize();
            var changed = CurrentShot != shot;
            CurrentShot = shot;
            if (changed) ShotChanged?.Invoke(shot);
            return true;
        }

        // 다음 구도로 넘긴다. 운영자 콘솔은 구도마다 버튼과 키(1, 2, 3)로 Cut을 직접 부른다.
        public StageShot CutToNext()
        {
            var values = (StageShot[])Enum.GetValues(typeof(StageShot));
            var index = Array.IndexOf(values, CurrentShot);
            for (var i = 1; i <= values.Length; i++)
            {
                var next = values[(index + i) % values.Length];
                if (_shots.ContainsKey(next))
                {
                    Cut(next);
                    break;
                }
            }
            return CurrentShot;
        }
    }
}
