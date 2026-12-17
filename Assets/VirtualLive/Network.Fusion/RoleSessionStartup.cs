using System;
using System.IO;
using UnityEngine;
using VirtualLive.Network;
using VirtualLive.Stage;

namespace VirtualLive.Network.Roles
{
    /// <summary>
    /// Attaches a <see cref="RoleSession"/> to the scene's stage when a role was asked for: the
    /// command line (<c>--role operator|director --session NAME</c>, a player build) or the
    /// launcher's request file (<c>Logs/demo-role.json</c>, the editor). Runs after the scene's
    /// Awake and before its Start, so the director's stage gets the remote input before it builds.
    /// Without a request it does nothing and the stage runs as it does without the network. The
    /// stage, console and input code never reference this assembly.
    /// </summary>
    public static class RoleSessionStartup
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachToStage()
        {
            if (!RoleSessionRequest.TryResolve(Environment.GetCommandLineArgs(), EditorRequestPath(), out var request, out var problem))
            {
                if (problem != null) Debug.LogWarning(problem);
                return;
            }
            var stage = UnityEngine.Object.FindFirstObjectByType<StageBootstrap>();
            if (stage == null)
            {
                Debug.LogWarning($"[RoleSession] no StageBootstrap in the scene; ignoring the request ({request})");
                return;
            }
            RoleSession.Attach(stage, request);
        }

        /// <summary>The launcher's request file in the editor (project/Logs), none in a player.</summary>
        public static string EditorRequestPath() => Application.isEditor
            ? Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", RoleSessionRequest.FileName)
            : null;
    }
}
