using System;
using UnityEngine;

namespace VirtualLive.Cleanup
{
    /// <summary>
    /// Parameters of the per-bone One Euro filter in <see cref="MotionCleanup"/> (ARCHITECTURE.md
    /// "클린업"). Speeds are in degrees per second, cutoffs in Hz. The defaults come from running the
    /// filter over the default dance clip with the sender's 2° jitter fault (PR #77 description).
    /// </summary>
    [Serializable]
    public struct OneEuroSettings
    {
        /// <summary>Cutoff when the bone is still. Lower removes more jitter and lags slow moves more.</summary>
        [Tooltip("멈춘 관절의 컷오프(Hz). 낮을수록 떨림을 더 줄이고 느린 움직임이 더 늦는다")]
        public float MinCutoff;

        /// <summary>Cutoff added per degree/second of angular speed. Higher lags fast moves less.</summary>
        [Tooltip("각속도 1 °/s마다 더하는 컷오프(Hz). 높을수록 빠른 동작이 덜 늦고 떨림이 더 남는다")]
        public float Beta;

        /// <summary>Cutoff of the angular speed estimate itself.</summary>
        [Tooltip("각속도 추정의 컷오프(Hz)")]
        public float DerivativeCutoff;

        public const float DefaultMinCutoff = 1f;
        public const float DefaultBeta = 0.01f;
        public const float DefaultDerivativeCutoff = 1f;

        public static OneEuroSettings Default => new OneEuroSettings
        {
            MinCutoff = DefaultMinCutoff,
            Beta = DefaultBeta,
            DerivativeCutoff = DefaultDerivativeCutoff,
        };

        /// <summary>
        /// The same settings with every unusable value (NaN, infinite, cutoff not above 0, negative
        /// beta) replaced by its default.
        /// </summary>
        public OneEuroSettings Sanitized()
        {
            return new OneEuroSettings
            {
                MinCutoff = Positive(MinCutoff) ? MinCutoff : DefaultMinCutoff,
                Beta = IsFinite(Beta) && Beta >= 0f ? Beta : DefaultBeta,
                DerivativeCutoff = Positive(DerivativeCutoff) ? DerivativeCutoff : DefaultDerivativeCutoff,
            };
        }

        static bool Positive(float f) => IsFinite(f) && f > 0f;

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
    }
}
