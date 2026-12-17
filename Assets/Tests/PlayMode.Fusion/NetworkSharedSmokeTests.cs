using System;
using System.Collections;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using UnityEngine;
using UnityEngine.TestTools;

namespace VirtualLive.Tests
{
    // Photon 서버에 Shared 모드로 붙는지 확인한다. App ID가 필요하다.
    // 로컬 PhotonAppSettings.asset에 App ID가 없으면 건너뛴다(Ignored).
    public sealed class NetworkSharedSmokeTests
    {
        const int FramesToRun = 30;
        const float TimeoutSeconds = 30f;

        [UnityTest]
        public IEnumerator NetworkRunner_ConnectsInSharedMode_AndTicks()
        {
            var found = PhotonAppSettings.TryGetGlobal(out var settings);
            if (!found) { settings = PhotonAppSettings.Global; found = settings != null; }
            var appId = found ? settings.AppSettings.AppIdFusion : null;
            if (string.IsNullOrWhiteSpace(appId))
                Assert.Ignore($"PhotonAppSettings에 Fusion App ID가 없어 건너뛴다. (설정 파일 찾음: {found}, 길이: {appId?.Length ?? 0})");

            var go = new GameObject("SharedSmokeTestRunner");
            var runner = go.AddComponent<NetworkRunner>();

            Task<StartGameResult> start = runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Shared,
                SessionName = "SharedSmoke-" + Guid.NewGuid().ToString("N").Substring(0, 8),
                PlayerCount = 2,
            });

            var waited = 0f;
            while (!start.IsCompleted && waited < TimeoutSeconds)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            var completed = start.IsCompleted;
            var ok = completed && start.Result.Ok;
            var reason = completed ? start.Result.ShutdownReason.ToString() : "timeout";
            var isShared = runner.IsRunning && runner.GameMode == GameMode.Shared;

            var firstTick = runner.Tick;
            if (ok)
                for (var i = 0; i < FramesToRun; i++) yield return null;
            var ticked = ok && (int)runner.Tick > (int)firstTick;

            // 실패해도 러너를 정리하려고 단언은 종료 뒤에 한다.
            var shutdown = runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
            if (go != null) UnityEngine.Object.Destroy(go);

            Assert.That(completed, Is.True, $"Shared 모드 연결이 {TimeoutSeconds}초 안에 끝나지 않았다");
            Assert.That(ok, Is.True, $"StartGame failed: {reason}");
            Assert.That(isShared, Is.True, "Shared 모드로 실행 중이 아니다");
            Assert.That(ticked, Is.True, "simulation did not advance");
        }
    }
}
