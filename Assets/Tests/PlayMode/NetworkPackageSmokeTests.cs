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

            var firstTick = runner.Tick;
            for (var i = 0; i < FramesToRun; i++) yield return null;
            Assert.That((int)runner.Tick, Is.GreaterThan((int)firstTick), "simulation did not advance");

            var shutdown = runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
            if (go != null) Object.Destroy(go);
        }
    }
}
