using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Compilation;

namespace VirtualLive.Editor
{
    // Photon Fusion SDK는 저장소에 없다. SDK가 없는 체크아웃에서도 나머지 코드와 테스트가 컴파일되도록
    // Fusion을 쓰는 어셈블리(역할 세션 VirtualLive.Network.Fusion, 테스트 Tests.PlayMode.Fusion)는
    // Define이 있을 때만 컴파일한다. 그 심볼은 각 어셈블리 폴더의 csc.rsp(커밋 안 함)에만 있다.
    // 에디터가 뜰 때 Fusion.Unity 어셈블리가 있는데 파일이 없거나 내용이 다르면 이 클래스가 다시 쓰고
    // 다시 컴파일을 요청한다. 다음 실행부터 두 어셈블리가 들어간다.
    // 심볼 이름을 바꾼 까닭(#186): 예전 게이트는 테스트 폴더에만 VIRTUALLIVE_FUSION_SDK를 썼다. 그 파일만 있는
    // 체크아웃에서 테스트가 컴파일되고 역할 세션이 빠지면 컴파일 오류로 이 클래스가 돌지 못한다. 새 심볼은 옛 파일에
    // 없으므로 그런 체크아웃에서는 두 어셈블리가 모두 빠져 컴파일이 성공하고, 이 클래스가 두 파일을 새로 쓴다.
    // 어셈블리 사이의 참조를 바꾸면 심볼 이름을 다시 바꾼다.
    // 플레이어 설정의 심볼을 쓰지 않는 까닭: 그 설정은 커밋되므로 SDK 유무에 따라 바꾸면 작업 트리가 더러워진다.
    // SDK를 지울 때는 csc.rsp도 손으로 지운다. 남아 있으면 Fusion 어셈블리가 컴파일 오류를 내 이 클래스가 돌지 못한다.
    [InitializeOnLoad]
    public static class FusionTestsGate
    {
        public const string Define = "VIRTUALLIVE_FUSION_SDK2";

        /// <summary>The define the gate wrote before #186 (test folder only). Kept to recognize old files.</summary>
        public const string PreviousDefine = "VIRTUALLIVE_FUSION_SDK";

        public const string ResponseFile = "Assets/Tests/PlayMode.Fusion/csc.rsp";
        public const string RuntimeResponseFile = "Assets/VirtualLive/Network.Fusion/csc.rsp";

        /// <summary>Every gated assembly's response file.</summary>
        public static readonly string[] ResponseFiles = { RuntimeResponseFile, ResponseFile };

        /// <summary>What each response file holds.</summary>
        public static readonly string Content = $"-define:{Define}\n";

        const string FusionAssembly = "Fusion.Unity";

        static FusionTestsGate()
        {
            if (!SdkPresent()) return;
            if (!WriteResponseFiles(ResponseFiles)) return;
            AssetDatabase.Refresh();
            CompilationPipeline.RequestScriptCompilation();
        }

        /// <summary>
        /// Writes <see cref="Content"/> to every path that is missing or holds something else (an
        /// older gate's define). Returns true when it wrote any. Public for tests.
        /// </summary>
        public static bool WriteResponseFiles(IEnumerable<string> paths)
        {
            var wrote = false;
            foreach (var file in paths)
            {
                if (File.Exists(file) && File.ReadAllText(file) == Content) continue;
                File.WriteAllText(file, Content);
                wrote = true;
            }
            return wrote;
        }

        static bool SdkPresent() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == FusionAssembly);
    }
}
