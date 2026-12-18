using System;
using UnityEngine;

namespace VirtualLive.Input
{
    /// <summary>
    /// Finite checks and quaternion helpers that the adapters, cleanup, retargeting, output and stage
    /// share (#242). Every assembly that handles a <see cref="MotionFrame"/> already references
    /// <c>VirtualLive.Input</c>, so this is the one place they live and no adapter references another.
    /// Pure math: no allocation, no engine calls, no exceptions.
    /// </summary>
    public static class MotionMath
    {
        /// <summary>
        /// A quaternion whose squared length is below this is "almost zero": it names no rotation and
        /// is not normalized. Every copy used 1e-8 except the webcam converter's 1e-12. The webcam only
        /// normalizes products of unit quaternions, a rotation matrix of an orthonormal basis, a half
        /// rotation (w + 1 with w ≥ 0) and a swing whose 1 + dot is at least 1e-6, so the smallest squared
        /// length it can reach from finite input is about 2e-6. Both thresholds sit far below that, and
        /// one value (1e-8, about 1e-4 in length) changes no output.
        /// </summary>
        public const double NearZeroSqrLength = 1e-8;

        public static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        public static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        public static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

        public static bool IsFinite(Quaternion q) => IsFinite(q.x) && IsFinite(q.y) && IsFinite(q.z) && IsFinite(q.w);

        /// <summary>
        /// Unit quaternion along <paramref name="q"/>. False, with identity in <paramref name="result"/>,
        /// when <paramref name="q"/> has a NaN or infinite part or is almost zero. The length is summed in
        /// double, so a finite quaternion with large parts still normalizes.
        /// </summary>
        public static bool TryNormalize(Quaternion q, out Quaternion result)
        {
            result = Quaternion.identity;
            var sq = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (!IsFinite(sq) || sq < NearZeroSqrLength) return false;
            var inv = (float)(1.0 / Math.Sqrt(sq));
            result = new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
            return true;
        }

        /// <summary>Normalizes <paramref name="q"/> in place; leaves it as it was and returns false when it cannot.</summary>
        public static bool TryNormalize(ref Quaternion q)
        {
            if (!TryNormalize(q, out var result)) return false;
            q = result;
            return true;
        }

        /// <summary>Unit quaternion along <paramref name="q"/>, or identity when it cannot be normalized.</summary>
        public static Quaternion Normalize(Quaternion q) => TryNormalize(q, out var r) ? r : Quaternion.identity;

        /// <summary>Whether <paramref name="q"/> can be normalized (finite and not almost zero).</summary>
        public static bool CanNormalize(Quaternion q) => TryNormalize(q, out _);

        /// <summary>Inverse of a unit quaternion.</summary>
        public static Quaternion Conjugate(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
    }
}
