using UnityEngine;

namespace VirtualLive.Retarget
{
    /// <summary>
    /// The size of one avatar's head around its head bone, read once in the T-pose it was loaded in
    /// (ARCHITECTURE.md "리타기팅" 손 위치, #231), in its root's local units. <see cref="HandPlacement"/>
    /// keeps the hands off the face with it: the region within <see cref="HalfWidth"/> of the head bone
    /// sideways and from <see cref="Below"/> under it to <see cref="Above"/> over it.
    /// </summary>
    public readonly struct HeadShape
    {
        public HeadShape(float halfWidth, float below, float above)
        {
            HalfWidth = halfWidth;
            Below = below;
            Above = above;
        }

        /// <summary>Widest sideways reach of the head (hair fixed to the head included) from the head bone.</summary>
        public float HalfWidth { get; }

        /// <summary>From the head bone down to the lowest point of the head (the chin).</summary>
        public float Below { get; }

        /// <summary>From the head bone up to the top of the head.</summary>
        public float Above { get; }

        /// <summary>Finite, with a head at least 1 cm wide and tall.</summary>
        public bool IsValid => IsFinite(HalfWidth) && IsFinite(Below) && IsFinite(Above) &&
                               HalfWidth >= 0.005f && Below + Above >= 0.01f;

        /// <summary>
        /// The source head on <see cref="NormalizedHumanoidRig"/> (an adult about 1.7 m tall): 8 cm to
        /// either side with the hair, the chin 5 cm under the head bone (1.47 m), the top 18 cm over it.
        /// </summary>
        public static HeadShape Source => new HeadShape(0.08f, 0.05f, 0.18f);

        /// <summary>The head scaled by a uniform factor (a root scaled in the world).</summary>
        public HeadShape Scaled(float k) => new HeadShape(HalfWidth * k, Below * k, Above * k);

        public override string ToString() => $"half width {HalfWidth:0.000}, below {Below:0.000}, above {Above:0.000}";

        static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
    }
}
