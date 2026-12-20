using System;

namespace VirtualLive.Tests
{
    /// <summary>
    /// GC.Alloc 프로파일러 표본 수를 센다(<c>Is.Not.AllocatingGCMemory</c>와 같은 기록, #267). 0이 아닌 상한과 비교할 때
    /// 쓴다. 할당이 없음 자체는 <c>Assert.That(() =&gt; …, Is.Not.AllocatingGCMemory())</c>로 단언한다.
    /// </summary>
    public static class GcAllocCounter
    {
        /// <summary>Fusion 2.1.4가 RPC 한 번에 남기는 GC.Alloc 표본의 상한. Fusion RPC는 SDK 안에서 할당해 0이 아니다(#267).</summary>
        public const int FusionRpcAllocSamples = 2;

        /// <summary><paramref name="action"/>을 한 번 돌리는 동안 이 스레드에 남은 GC.Alloc 표본 수.</summary>
        public static int Samples(Action action)
        {
            var recorder = UnityEngine.Profiling.Recorder.Get("GC.Alloc");
            recorder.enabled = false;
            recorder.FilterToCurrentThread();
            recorder.enabled = true;
            try { action(); }
            finally { recorder.enabled = false; }
            return recorder.sampleBlockCount;
        }
    }
}
