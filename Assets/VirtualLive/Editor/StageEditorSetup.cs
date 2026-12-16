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
            AddOutlineFeature();
            CreateStageScene();
        }

        // 품질 단계마다 쓰는 URP 렌더러에 MToon 외곽선 패스를 하나씩 붙인다. 이미 있으면 그대로 둔다.
        [MenuItem("VirtualLive/Stage/Add MToon Outline Feature")]
        public static void AddOutlineFeature()
        {
            var assets = Enumerable.Range(0, QualitySettings.count)
                .Select(QualitySettings.GetRenderPipelineAssetAt)
                .Append(GraphicsSettings.defaultRenderPipeline)
                .OfType<UniversalRenderPipelineAsset>()
                .Distinct();
            foreach (var urp in assets)
            foreach (var data in urp.rendererDataList.ToArray())
            {
                if (data == null || data.rendererFeatures.Any(f => f is MToonOutlineRenderFeature)) continue;
                var feature = ScriptableObject.CreateInstance<MToonOutlineRenderFeature>();
                feature.name = nameof(MToonOutlineRenderFeature);
                AssetDatabase.AddObjectToAsset(feature, data);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

                var so = new SerializedObject(data);
                var features = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                features.arraySize++;
                features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
                map.arraySize++;
                map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
                so.ApplyModifiedProperties();
                data.SetDirty();
                EditorUtility.SetDirty(data);
                Debug.Log($"[StageSetup] added MToonOutlineRenderFeature to {AssetDatabase.GetAssetPath(data)}");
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
