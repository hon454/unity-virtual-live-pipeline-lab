using System.Collections;
using System.Threading.Tasks;
using Fusion;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using UnityEngine;
using UnityEngine.TestTools;

namespace VirtualLive.Tests
{
    // Photon Fusion 2가 이 에디터 버전에서 NetworkRunner를 띄우고 틱을 돌리는지 확인한다.
    // Single 모드라 Photon 서버나 App ID 없이 돈다.
    public sealed class NetworkPackageSmokeTests
    {
        const int FramesToRun = 30;
        const float TickTimeout = 3f;

        [UnityTest]
        public IEnumerator NetworkRunner_StartsInSingleMode_AndTicks()
        {
            var go = new GameObject("SmokeTestRunner");
            var runner = go.AddComponent<NetworkRunner>();

            Task<StartGameResult> start = runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "SmokeTest",
            });
            while (!start.IsCompleted) yield return null;

            Assert.That(start.Result.Ok, Is.True, $"StartGame failed: {start.Result.ShutdownReason}");
            Assert.That(runner.IsRunning, Is.True);

            // 프레임 수가 아니라 시간으로 기다린다. batch 모드는 프레임 제한이 없어 30프레임이 한 틱(1/60초)보다
            // 짧을 수 있다(앞 테스트가 무거우면 그 뒤 프레임이 아주 빠르다, #187).
            var firstTick = runner.Tick;
            var started = Time.realtimeSinceStartup;
            var frames = 0;
            while (frames < FramesToRun || ((int)runner.Tick <= (int)firstTick && Time.realtimeSinceStartup - started < TickTimeout))
            {
                frames++;
                yield return null;
            }
            Debug.Log($"[NetworkPackageSmokeTests] tick {firstTick} -> {runner.Tick} after {frames} frames, {(Time.realtimeSinceStartup - started) * 1000f:F1} ms");
            Assert.That((int)runner.Tick, Is.GreaterThan((int)firstTick), "simulation did not advance");

            var shutdown = runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
            if (go != null) Object.Destroy(go);
        }
    }
}
