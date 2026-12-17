using System.Collections.Generic;
using UniVRM10;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Retarget;

namespace VirtualLive.Stage
{
    /// <summary>
    /// Drives every target avatar's VRM expressions and look-at from the face of the frame the
    /// retargeter applied (<see cref="HumanoidRetargeter.LastFrame"/>, ARCHITECTURE.md "표정").
    /// Runs in <c>Update</c> after the retargeter; UniVRM applies the weights in its LateUpdate
    /// (11000) of the same frame.
    /// <para>
    /// A face counts while new, unfilled frames with <see cref="FaceFrame.HasData"/> keep coming.
    /// <see cref="HoldSeconds"/> after the last one (face lost, filled frames, input stopped) the
    /// expressions blend to neutral over <see cref="BlendSeconds"/>; a returning face blends back in
    /// over the same time. Until a face is seen, and again once the blend to neutral has finished,
    /// the expressions are not touched at all, so inputs without a face (BVH, MVN, VMC) leave them
    /// alone. No allocation and no exception per frame (invariant 5).
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class StageFaceExpressions : MonoBehaviour
    {
        /// <summary>After the retargeter's Update (100), before UniVRM's LateUpdate (11000).</summary>
        public const int ExecutionOrder = HumanoidRetargeter.ExecutionOrder + 100;

        /// <summary>How long the last face holds before blending to neutral.</summary>
        public const float HoldSeconds = 0.25f;

        /// <summary>Blend time to neutral and back.</summary>
        public const float BlendSeconds = 0.3f;

        sealed class Target
        {
            public Vrm10Instance Instance;
            public readonly ExpressionKey[] Keys = new ExpressionKey[FaceExpressionMap.Count];
            public readonly bool[] Has = new bool[FaceExpressionMap.Count];
        }

        readonly List<Target> _targets = new List<Target>();
        readonly float[] _live = new float[FaceExpressionMap.Count];
        float _liveYaw, _livePitch;
        int _seenAppliedCount = -1;
        double _lastFaceTime = double.NegativeInfinity;
        double _lastTickTime = double.NaN;
        bool _touching;

        /// <summary>The retargeter whose applied frames are read. Defaults to the one on this GameObject.</summary>
        public HumanoidRetargeter Retargeter { get; set; }

        /// <summary>0 = neutral, 1 = the live face. Moves over <see cref="BlendSeconds"/>.</summary>
        public float Presence { get; private set; }

        /// <summary>True while this component writes expression weights (a face was seen and has not faded out).</summary>
        public bool IsDriving => _touching;

        public int TargetCount => _targets.Count;

        /// <summary>
        /// Adds an avatar. Its expressions are looked up once; presets it lacks are skipped. Returns
        /// false when it has no runtime.
        /// </summary>
        public bool AddTarget(Vrm10Instance instance)
        {
            if (instance == null) return false;
            var runtime = instance.Runtime;
            if (runtime?.Expression == null) return false;
            RemoveTarget(instance);
            var target = new Target { Instance = instance };
            var keys = runtime.Expression.ExpressionKeys;
            for (var e = 0; e < FaceExpressionMap.Count; e++)
            {
                var key = ExpressionKey.CreateFromPreset(FaceExpressionMap.Presets[e]);
                target.Keys[e] = key;
                for (var k = 0; k < keys.Count; k++)
                {
                    if (!keys[k].Equals(key)) continue;
                    target.Has[e] = true;
                    break;
                }
            }
            _targets.Add(target);
            return true;
        }

        public void RemoveTarget(Vrm10Instance instance)
        {
            for (var i = _targets.Count - 1; i >= 0; i--)
                if (_targets[i].Instance == instance) _targets.RemoveAt(i);
        }

        public void ClearTargets() => _targets.Clear();

        /// <summary>Whether the avatar has the preset this component would drive.</summary>
        public bool Drives(Vrm10Instance instance, FaceExpression expression)
        {
            foreach (var t in _targets)
                if (t.Instance == instance) return t.Has[(int)expression];
            return false;
        }

        void Awake()
        {
            if (Retargeter == null) Retargeter = GetComponent<HumanoidRetargeter>();
        }

        void Update() => Tick(MotionClock.Seconds);

        /// <summary>One step at time <paramref name="now"/> (seconds, <see cref="MotionClock"/>). Update calls it.</summary>
        public void Tick(double now)
        {
            var dt = double.IsNaN(_lastTickTime) ? 0.0 : now - _lastTickTime;
            if (dt < 0.0 || double.IsNaN(dt) || double.IsInfinity(dt)) dt = 0.0;
            _lastTickTime = now;

            var retargeter = Retargeter;
            if (retargeter != null && retargeter.AppliedFrameCount != _seenAppliedCount)
            {
                _seenAppliedCount = retargeter.AppliedFrameCount;
                var frame = retargeter.LastFrame;
                if (!frame.IsFilled && frame.Face.HasData)
                {
                    FaceExpressionMap.Map(frame.Face.BlendShapes, _live);
                    FaceExpressionMap.Gaze(frame.Face.Gaze, out _liveYaw, out _livePitch);
                    _lastFaceTime = now;
                    _touching = true;
                }
            }
            if (!_touching) return; // 얼굴을 본 적이 없거나 무표정까지 다 옮겼다: 표정을 건드리지 않는다

            var target = now - _lastFaceTime <= HoldSeconds ? 1f : 0f;
            Presence = Mathf.MoveTowards(Presence, target, (float)(dt / BlendSeconds));
            Write(Presence);
            if (Presence <= 0f && target <= 0f) _touching = false; // 0을 쓴 뒤로는 손을 뗀다
        }

        void Write(float presence)
        {
            for (var i = _targets.Count - 1; i >= 0; i--)
            {
                var t = _targets[i];
                if (t.Instance == null)
                {
                    _targets.RemoveAt(i); // 무대를 다시 만들어 파괴된 아바타
                    continue;
                }
                var runtime = t.Instance.Runtime;
                var expression = runtime.Expression;
                for (var e = 0; e < FaceExpressionMap.Count; e++)
                    if (t.Has[e]) expression.SetWeight(t.Keys[e], _live[e] * presence);
                runtime.LookAt.SetYawPitchManually(_liveYaw * presence, _livePitch * presence);
            }
        }
    }
}
