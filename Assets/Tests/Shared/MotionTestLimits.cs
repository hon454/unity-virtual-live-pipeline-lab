namespace VirtualLive.Tests
{
    /// <summary>여러 테스트가 같은 기준으로 쓰는 동작 상한.</summary>
    public static class MotionTestLimits
    {
        /// <summary>30 fps 한 프레임에 허용하는 뼈 회전 변화(도). 클린업과 웹캠 테스트가 이 값으로 튐을 판정한다.</summary>
        public const float StepLimit = 20f;
    }
}
