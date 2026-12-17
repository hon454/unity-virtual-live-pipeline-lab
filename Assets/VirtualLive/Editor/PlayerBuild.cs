using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VirtualLive.Stage;
using VRM10.MToon10;

namespace VirtualLive.Editor
{
    // 맥용 플레이어 빌드(#30).
    // batch 모드: -executeMethod VirtualLive.Editor.PlayerBuild.BuildMac
    //
    // 무대는 셰이더를 이름으로 찾는다(UniVRM은 MToon10, ToonMaterialConverter는 Toon/Toon). 빌드는 빌드에 든 에셋이
    // 참조하는 셰이더만, 그것도 그 재질들이 쓰는 shader_feature 키워드 조합만 넣는다. 저장소에는 두 셰이더를 참조하는
    // 에셋이 없으므로, 알파 모드마다 "불러올 때 만들어지는 재질과 키워드가 같은 재질"을 Resources에 둔다.
    // 이 재질들은 화면에 쓰이지 않고 셰이더 변형을 빌드에 남기는 일만 한다.
    // 세트 재질(URP Lit)도 같다. 플레이어에서는 기본 도형에 URP 재질이 붙지 않으므로, 에디터의 URP 기본 재질을 복제한
    // 틀(StageLit)을 두고 무대가 그 틀로 세트 재질을 만든다. 빛 막대의 발광 변형(StageLitLightBar)도 함께 둔다.
    public static class PlayerBuild
    {
        public const string KeepDirectory = "Assets/VirtualLive/Stage/Resources/ShaderKeep";
        public const string KeepResourcesPath = "ShaderKeep";
        public const string MacOutputPath = "Builds/macOS/VirtualLive.app";

        public static string ToonKeepName(MToon10AlphaMode alpha) => $"Toon_{alpha}";
        public static string MToonKeepName(MToon10AlphaMode alpha) => $"MToon10_{alpha}";
        public const string StageLitName = "StageLit";
        public const string StageLitLightBarName = "StageLitLightBar";

        static IEnumerable<MToon10AlphaMode> AlphaModes => Enum.GetValues(typeof(MToon10AlphaMode)).Cast<MToon10AlphaMode>();

        /// <summary>
        /// An MToon10 material as UniVRM makes it for one alpha mode, outline on (the stage avatars
        /// have outlines). Keywords come from <see cref="MToon10Context.Validate"/>.
        /// </summary>
        public static Material NewMToon(MToon10AlphaMode alpha)
        {
            var shader = Shader.Find(ToonMaterialConverter.MToon10ShaderName);
            if (shader == null) throw new InvalidOperationException($"shader {ToonMaterialConverter.MToon10ShaderName} not found");
            var material = new Material(shader);
            new MToon10Context(material)
            {
                AlphaMode = alpha,
                OutlineWidthMode = MToon10OutlineMode.World,
                OutlineWidthFactor = 0.001f,
            }.Validate();
            return material;
        }

        [MenuItem("VirtualLive/Build/Write Shader Keep Materials")]
        public static void WriteShaderKeepMaterials()
        {
            Directory.CreateDirectory(KeepDirectory);
            foreach (var alpha in AlphaModes)
            {
                var material = NewMToon(alpha);
                SaveKeep(material, MToonKeepName(alpha));
                if (!ToonMaterialConverter.Convert(material))
                    throw new InvalidOperationException($"could not convert {alpha} to {ToonMaterialConverter.ToonShaderName}");
                SaveKeep(material, ToonKeepName(alpha));
                UnityEngine.Object.DestroyImmediate(material);
            }
            var lit = NewStageLit();
            SaveKeep(lit, StageLitName);
            StageBuilder.SetLightBar(lit);
            // URP는 재질 에셋을 가져올 때 _EMISSION을 GI 플래그(RealtimeDirectEmission)로 다시 정한다. 무대의 빛 막대는
            // 런타임 재질이라 플래그 None에 키워드만 켜지만, 에셋으로 남기는 이 재질은 플래그를 켜야 키워드가 남는다.
            lit.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeDirectEmission;
            SaveKeep(lit, StageLitLightBarName);
            UnityEngine.Object.DestroyImmediate(lit);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Build] wrote shader keep materials in {KeepDirectory}");
        }

        // 에디터에서 기본 도형에 붙는 URP 기본 재질(URP Lit)에 세트 값과 키워드를 넣은 것.
        static Material NewStageLit()
        {
            var probe = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var material = new Material(probe.GetComponent<MeshRenderer>().sharedMaterial);
            UnityEngine.Object.DestroyImmediate(probe);
            StageBuilder.SetLit(material, Color.black, 0f);
            return material;
        }

        // 텍스처는 비운다. 변환기가 넣는 Texture2D.whiteTexture는 에셋이 아니어서 저장할 수 없고, 키워드에는 영향이 없다.
        // 같은 경로에 이미 있으면 내용만 덮어 GUID를 지킨다.
        static void SaveKeep(Material source, string name)
        {
            var copy = new Material(source) { name = name };
            foreach (var property in copy.GetTexturePropertyNames()) copy.SetTexture(property, null);
            var path = $"{KeepDirectory}/{name}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(copy, path);
                return;
            }
            EditorUtility.CopySerialized(copy, existing);
            existing.name = name;
            EditorUtility.SetDirty(existing);
            UnityEngine.Object.DestroyImmediate(copy);
        }

        /// <summary>
        /// Differences between the keep materials and what loading would make now. Empty when the build
        /// keeps every shader variant the stage avatars use.
        /// </summary>
        public static List<string> ShaderKeepProblems()
        {
            var problems = new List<string>();
            foreach (var alpha in AlphaModes)
            {
                var expected = NewMToon(alpha);
                Check(problems, MToonKeepName(alpha), expected);
                ToonMaterialConverter.Convert(expected);
                Check(problems, ToonKeepName(alpha), expected);
                UnityEngine.Object.DestroyImmediate(expected);
            }
            var lit = NewStageLit();
            Check(problems, StageLitName, lit);
            StageBuilder.SetLightBar(lit);
            Check(problems, StageLitLightBarName, lit);
            UnityEngine.Object.DestroyImmediate(lit);
            if (Resources.Load<Material>(StageBuilder.LitTemplateResource) == null)
                problems.Add($"{StageBuilder.LitTemplateResource}: the stage set template is missing");
            return problems;
        }

        static void Check(List<string> problems, string name, Material expected)
        {
            var keep = Resources.Load<Material>($"{KeepResourcesPath}/{name}");
            if (keep == null)
            {
                problems.Add($"{name}: missing in {KeepDirectory}");
                return;
            }
            if (keep.shader == null || keep.shader.name != expected.shader.name)
            {
                problems.Add($"{name}: shader {keep.shader?.name} is not {expected.shader.name}");
                return;
            }
            var want = string.Join(" ", expected.shaderKeywords.OrderBy(k => k, StringComparer.Ordinal));
            var have = string.Join(" ", keep.shaderKeywords.OrderBy(k => k, StringComparer.Ordinal));
            if (want != have) problems.Add($"{name}: keywords [{have}] are not [{want}]");
        }

        [MenuItem("VirtualLive/Build/Build macOS Player")]
        public static void BuildMac()
        {
            var problems = ShaderKeepProblems();
            if (problems.Count > 0)
            {
                Fail("shader keep materials are stale; run VirtualLive/Build/Write Shader Keep Materials:\n  " +
                     string.Join("\n  ", problems));
                return;
            }

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0)
            {
                Fail("no enabled scene in the build settings");
                return;
            }

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = MacOutputPath,
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.None,
            });
            var summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                Fail($"build {summary.result}: {summary.totalErrors} errors");
                return;
            }
            Debug.Log($"[Build] wrote {MacOutputPath} ({summary.totalSize / (1024 * 1024)} MiB, {summary.totalTime.TotalSeconds:F0} s)");
        }

        static void Fail(string message)
        {
            Debug.LogError($"[Build] {message}");
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
    }
}
