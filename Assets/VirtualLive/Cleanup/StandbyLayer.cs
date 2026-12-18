using UnityEngine;
using VirtualLive.Input;
using static VirtualLive.Input.MotionMath;

namespace VirtualLive.Cleanup
{
    /// <summary>
    /// The standby layer of <see cref="MotionCleanup"/> (#183, split out in #246): the operator's
    /// request to show the standby pose instead of the input, laid over what cleanup (or the
    /// pass-through) gives. It keeps what the stage shows, blends from that into the standby pose over
    /// <see cref="MotionCleanup.StandbyBlendSeconds"/> when switched on, and back over that times the
    /// share of the standby pose still shown when switched off (#236). It also owns the standby pose
    /// itself, which untracked bones rest in (ADR-0005). No allocation per frame.
    /// </summary>
    sealed class StandbyLayer
    {
        const int BoneCount = MotionFrame.BoneCount;

        // 대기 자세: 팔을 내린 차렷. 나머지 뼈는 T 자세(단위 회전)다. 정규화 프레임은 +Z를 보고 왼팔이 -X를
        // 가리키므로, 위팔을 Z축으로 돌려 내린다(왼쪽 +, 오른쪽 -). 엉덩이의 x, z는 넘어갈 때의 값을, 높이는
        // 선 자세의 높이(StandbyHipsHeight)를 쓴다.
        static readonly Quaternion[] s_pose = BuildPose();

        static Quaternion[] BuildPose()
        {
            var pose = new Quaternion[BoneCount];
            for (var i = 0; i < BoneCount; i++) pose[i] = Quaternion.identity;
            pose[(int)HumanBodyBones.LeftUpperArm] = Quaternion.AngleAxis(MotionCleanup.StandbyArmDownDegrees, Vector3.forward);
            pose[(int)HumanBodyBones.RightUpperArm] = Quaternion.AngleAxis(-MotionCleanup.StandbyArmDownDegrees, Vector3.forward);
            return pose;
        }

        /// <summary>The standby pose's rotation for bone index <paramref name="bone"/> (0 to BoneCount - 1).</summary>
        public static Quaternion Rotation(int bone) => s_pose[bone];

        // 무대에 보인 자세: 내보낸 프레임마다, 쓸 수 있는 뼈와 엉덩이만 덮어쓴다(리타기터가 신뢰도 0인 뼈는
        // 그대로 두는 것과 같다). 대기 자세는 여기서 섞어 나가고, 새 프레임이 없는 틱에는 이것을 다시 낸다.
        readonly MotionFrame _stage = new MotionFrame();
        bool _hasStage;
        bool _on;
        float _mix;   // 0 = 입력, 1 = 대기 자세
        float _from;
        float _to;
        bool _fading;
        double _start = double.NaN;
        double _lastNow;
        bool _captureHips;
        bool _hasHips;
        Vector3 _hips;

        /// <summary>See <see cref="MotionCleanup.Standby"/>.</summary>
        public bool On
        {
            get => _on;
            set
            {
                if (_on == value) return;
                _on = value;
                // 입력 쪽에 다 돌아와 있었다면 엉덩이 위치를 다음 읽기에서 새로 잡는다. 섞는 도중이면 이전 값을 지켜 튀지 않는다.
                if (value && _mix <= 0f) _captureHips = true;
                _from = _mix;
                _to = value ? 1f : 0f;
                _fading = true;
                _start = double.NaN; // starts at the next read
            }
        }

        /// <summary>How much of the standby pose the output shows: 0 = the input, 1 = the standby pose.</summary>
        public float Weight => _mix;

        /// <summary>
        /// Lays the layer over one read. <paramref name="fresh"/> is whether the read below gave a frame,
        /// now in <paramref name="destination"/>. Returns whether <paramref name="destination"/> holds a
        /// frame to show, like <see cref="MotionCleanup.TryRead"/>.
        /// </summary>
        public bool Apply(bool fresh, double now, MotionFrame destination)
        {
            if (fresh) TrackStage(destination);
            if (!_on && !_fading) return fresh;
            if (!_hasStage) return false; // 아직 아무것도 보이지 않았다: 섞을 자세가 없다
            if (!fresh && !_fading) return false; // 대기 자세에 머물러 있다: 새로 보일 것이 없다
            if (IsFinite(now)) _lastNow = now;
            else now = _lastNow;
            if (_captureHips)
            {
                _captureHips = false;
                _hasHips = IsFinite(_stage.HipsPosition);
                // x, z는 보이던 자리, 높이는 선 자세(#196): 웅크린 채 눌러도 편 다리가 바닥을 뚫지 않는다.
                if (_hasHips) _hips = new Vector3(_stage.HipsPosition.x, MotionCleanup.StandbyHipsHeight, _stage.HipsPosition.z);
            }
            Step(now);
            destination.CopyFrom(_stage);
            if (!fresh) destination.IsFilled = true; // 새 프레임이 없어 보인 자세를 다시 냈다
            Blend(destination, _mix, _hasHips, _hips);
            return true;
        }

        // Keeps in _stage what the stage shows after this frame: the retargeter applies a bone only
        // when its confidence is positive and its rotation usable, and the hips only when finite.
        void TrackStage(MotionFrame shown)
        {
            for (var i = 0; i < BoneCount; i++)
            {
                var rotation = shown.BoneRotations[i];
                var confidence = shown.BoneConfidence[i];
                if (!(confidence > 0f) || !TryNormalize(ref rotation)) continue;
                _stage.BoneRotations[i] = rotation;
                _stage.BoneConfidence[i] = Mathf.Min(confidence, 1f);
            }
            if (IsFinite(shown.HipsPosition)) _stage.HipsPosition = shown.HipsPosition;
            _stage.UntrackedBones = shown.UntrackedBones;
            _stage.HipsPositionUntracked = shown.HipsPositionUntracked;
            _stage.SourceId = shown.SourceId;
            _stage.Sequence = shown.Sequence;
            _stage.SourceTime = shown.SourceTime;
            _stage.ReceiveTime = shown.ReceiveTime;
            _stage.IsFilled = shown.IsFilled;
            _stage.Face.CopyFrom(shown.Face);
            _hasStage = true;
        }

        void Step(double now)
        {
            if (!_fading) return;
            if (double.IsNaN(_start)) _start = now;
            // 켤 때는 늘 1초. 끌 때는 남은 몫에 비례해 다 넘어간 데서 1초, 반쯤에서 0.5초다(#236).
            var seconds = _to > 0f ? MotionCleanup.StandbyBlendSeconds : MotionCleanup.StandbyBlendSeconds * _from;
            var weight = BlendCurve.Smoothstep(_start, now, seconds);
            _mix = Mathf.Lerp(_from, _to, weight);
            if (weight < 1f) return;
            _fading = false;
            _start = double.NaN;
            _mix = _to;
        }

        // destination holds what the stage shows (_stage). Slerps every bone toward the standby pose
        // and lerps the hips toward the standby hips (held x, z; standing height). A bone the stage never
        // got starts at the T-pose (identity), where the avatar's rig rests.
        static void Blend(MotionFrame destination, float mix, bool hasHips, Vector3 hips)
        {
            if (!(mix > 0f)) return;
            for (var i = 0; i < BoneCount; i++)
            {
                var from = destination.BoneConfidence[i] > 0f ? destination.BoneRotations[i] : Quaternion.identity;
                destination.BoneRotations[i] = mix >= 1f ? s_pose[i] : Quaternion.Slerp(from, s_pose[i], mix);
                if (!(destination.BoneConfidence[i] > 0f)) destination.BoneConfidence[i] = 1f;
            }
            if (hasHips) destination.HipsPosition = Vector3.LerpUnclamped(destination.HipsPosition, hips, mix);
        }
    }
}
