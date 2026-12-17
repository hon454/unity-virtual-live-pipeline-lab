using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Klak.Syphon;
using VirtualLive.Console;
using VirtualLive.Output;
using VirtualLive.Stage;

namespace VirtualLive.Editor
{
    // 무대에 필요한 프로젝트 설정과 장면을 코드로 만든다. 여러 번 실행해도 결과가 같다.
    // batch 모드: -executeMethod VirtualLive.Editor.StageEditorSetup.SetupAll
    public static class StageEditorSetup
    {
        public const string ScenePath = "Assets/Scenes/Stage.unity";
        public const string SyphonResourcesPath = "Packages/jp.keijiro.klak.syphon/Internal/SyphonResources.asset";

        [MenuItem("VirtualLive/Stage/Setup All")]
        public static void SetupAll()
        {
            CreateStageScene();
        }

        // StageBootstrap, 송출(StageOutput), 운영자 콘솔(OperatorConsole), 입력 고르기(MotionInputSelector)가 붙은 GameObject 하나만 있는 장면. 무대 내용은 Play할 때 코드가 만든다.
        // StageOutput에는 패키지의 SyphonResources를 넣는다. 빌드에 Syphon 블릿 셰이더가 들어가게 하려는 것이다.
        [MenuItem("VirtualLive/Stage/Create Stage Scene")]
        public static void CreateStageScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("StageBootstrap");
            go.AddComponent<StageBootstrap>();
            var output = go.AddComponent<StageOutput>();
            output.SyphonResources = AssetDatabase.LoadAssetAtPath<SyphonResources>(SyphonResourcesPath);
            if (output.SyphonResources == null) Debug.LogError($"[StageSetup] {SyphonResourcesPath} not found");
            go.AddComponent<OperatorConsole>();
            go.AddComponent<MotionInputSelector>();
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[StageSetup] wrote {ScenePath}");
        }
    }
}
