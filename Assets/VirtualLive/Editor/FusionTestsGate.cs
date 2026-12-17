using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Compilation;

namespace VirtualLive.Editor
{
    // Photon Fusion SDK는 저장소에 없다. SDK가 없는 체크아웃에서도 나머지 코드와 테스트가 컴파일되도록
    // Fusion을 쓰는 어셈블리(역할 세션 VirtualLive.Network.Fusion, 테스트 Tests.PlayMode.Fusion)는
    // VIRTUALLIVE_FUSION_SDK가 있을 때만 컴파일한다. 그 심볼은 각 어셈블리 폴더의 csc.rsp(커밋 안 함)에만 있다.
    // 에디터가 뜰 때 Fusion.Unity 어셈블리가 있는데 파일이 없으면 이 클래스가 만들고 다시 컴파일을 요청한다.
    // 다음 실행부터 두 어셈블리가 들어간다.
    // 플레이어 설정의 심볼을 쓰지 않는 까닭: 그 설정은 커밋되므로 SDK 유무에 따라 바꾸면 작업 트리가 더러워진다.
    // SDK를 지울 때는 csc.rsp도 손으로 지운다. 남아 있으면 Fusion 어셈블리가 컴파일 오류를 내 이 클래스가 돌지 못한다.
    [InitializeOnLoad]
    public static class FusionTestsGate
    {
        public const string Define = "VIRTUALLIVE_FUSION_SDK";
        public const string ResponseFile = "Assets/Tests/PlayMode.Fusion/csc.rsp";
        public const string RuntimeResponseFile = "Assets/VirtualLive/Network.Fusion/csc.rsp";

        /// <summary>Every gated assembly's response file.</summary>
        public static readonly string[] ResponseFiles = { RuntimeResponseFile, ResponseFile };

        const string FusionAssembly = "Fusion.Unity";

        static FusionTestsGate()
        {
            if (!SdkPresent()) return;
            var wrote = false;
            foreach (var file in ResponseFiles)
            {
                if (File.Exists(file)) continue;
                File.WriteAllText(file, $"-define:{Define}\n");
                wrote = true;
            }
            if (!wrote) return;
            AssetDatabase.Refresh();
            CompilationPipeline.RequestScriptCompilation();
        }

        static bool SdkPresent() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == FusionAssembly);
    }
}
