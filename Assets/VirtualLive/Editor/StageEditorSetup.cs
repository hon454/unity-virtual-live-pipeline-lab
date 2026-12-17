using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Klak.Syphon;
using VirtualLive.Console;
using VirtualLive.Output;
using VirtualLive.Stage;
using VRM10.MToon10;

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
            RemoveOutlineFeature();
            CreateStageScene();
        }

        // 아바타가 Unity Toon Shader로 바뀐 뒤(#131) 외곽선은 셰이더 안의 패스가 그린다. MToon 외곽선 렌더러 기능이
        // 렌더러에 남아 있으면 떼어 낸다. 없으면 그대로 둔다.
        [MenuItem("VirtualLive/Stage/Remove MToon Outline Feature")]
        public static void RemoveOutlineFeature()
        {
            var assets = Enumerable.Range(0, QualitySettings.count)
                .Select(QualitySettings.GetRenderPipelineAssetAt)
                .Append(GraphicsSettings.defaultRenderPipeline)
                .OfType<UniversalRenderPipelineAsset>()
                .Distinct();
            foreach (var urp in assets)
            foreach (var data in urp.rendererDataList.ToArray())
            {
                if (data == null) continue;
                var so = new SerializedObject(data);
                var features = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                var removed = false;
                for (var i = features.arraySize - 1; i >= 0; i--)
                {
                    var feature = features.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (!(feature is MToonOutlineRenderFeature)) continue;
                    features.GetArrayElementAtIndex(i).objectReferenceValue = null;
                    features.DeleteArrayElementAtIndex(i);
                    map.DeleteArrayElementAtIndex(i);
                    AssetDatabase.RemoveObjectFromAsset(feature);
                    Object.DestroyImmediate(feature, true);
                    removed = true;
                }
                if (!removed) continue;
                so.ApplyModifiedProperties();
                data.SetDirty();
                EditorUtility.SetDirty(data);
                Debug.Log($"[StageSetup] removed MToonOutlineRenderFeature from {AssetDatabase.GetAssetPath(data)}");
            }
            AssetDatabase.SaveAssets();
        }

        // StageBootstrap, 송출(StageOutput), 운영자 콘솔(OperatorConsole)이 붙은 GameObject 하나만 있는 장면. 무대 내용은 Play할 때 코드가 만든다.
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
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[StageSetup] wrote {ScenePath}");
        }
    }
}
