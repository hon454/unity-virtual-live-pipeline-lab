using System.Collections.Generic;
using System.Linq;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace VirtualLive.Stage
{
    // 무대에서 만든 오브젝트. 아바타는 StageBootstrap이 불러와 채운다.
    public sealed class StageRig
    {
        public GameObject Root;
        public StageCameraDirector Director;
        public StageLateUpdate LateStep;
        public Volume PostProcessVolume;
        public readonly List<Light> Lights = new List<Light>();
        public readonly List<StageAvatar> Avatars = new List<StageAvatar>();
    }

    public sealed class StageAvatar
    {
        public StageAvatarSpec Spec;
        public UniVRM10.Vrm10Instance Instance;
        public int ToonMaterials;   // Unity Toon Shader 재질(불러올 때 MToon10에서 바꾼 것)
        public int OutlinedMaterials;
        public int OtherMaterials;
        public int BackFaceSubmeshes; // 양면 재질의 뒷면을 림 없이 그리려고 더한 서브메시(ToonBackFaces, #31)
    }

    // 런타임에 만든 재질과 프로필을 무대와 함께 정리한다.
    sealed class StageRuntimeAssets : MonoBehaviour
    {
        public readonly List<Object> Owned = new List<Object>();

        void OnDestroy()
        {
            foreach (var o in Owned)
                if (o != null) Destroy(o);
        }
    }

    // 무대(바닥, 배경, 조명, 포스트 프로세싱, 카메라)를 StageLayout 값만으로 만든다. 장면 파일을 쓰지 않는다.
    public static class StageBuilder
    {
        public static StageRig BuildEnvironment(Transform parent)
        {
            var rig = new StageRig { Root = new GameObject(StageLayout.RootName) };
            rig.Root.transform.SetParent(parent, false);
            var assets = rig.Root.AddComponent<StageRuntimeAssets>();

            ApplyRenderSettings();
            BuildSet(rig.Root.transform, assets);
            BuildLights(rig);
            rig.PostProcessVolume = BuildVolume(rig.Root.transform, assets);
            rig.Director = BuildCameras(rig.Root.transform);
            rig.LateStep = rig.Root.AddComponent<StageLateUpdate>();
            rig.LateStep.Initialize(rig);
            var avatars = new GameObject("Avatars");
            avatars.transform.SetParent(rig.Root.transform, false);
            return rig;
        }

        static void ApplyRenderSettings()
        {
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = StageLayout.AmbientColor;
            RenderSettings.fog = false;
            RenderSettings.sun = null;
        }

        // 무대 모델링 없이 기본 도형만 쓴다(ADR-0002): 바닥, 원형 단, 배경 벽, 블룸이 걸리는 빛 막대.
        // 세트 렌더러는 모두 Set 렌더링 레이어에 두어 세트 조명만 받는다(#133).
        static void BuildSet(Transform root, StageRuntimeAssets assets)
        {
            var set = new GameObject("Set").transform;
            set.SetParent(root, false);

            var floor = Primitive(PrimitiveType.Plane, "Floor", set, assets, StageLayout.FloorColor, 0.35f);
            floor.transform.localScale = new Vector3(3f, 1f, 3f);

            var platform = Primitive(PrimitiveType.Cylinder, "Platform", set, assets, StageLayout.PlatformColor, 0.55f);
            platform.transform.localPosition = new Vector3(0f, -0.045f, 0f);
            platform.transform.localScale = new Vector3(5f, 0.05f, 5f);
            Object.Destroy(platform.GetComponent<Collider>());

            var backdrop = Primitive(PrimitiveType.Cube, "Backdrop", set, assets, StageLayout.BackdropColor, 0.1f);
            backdrop.transform.localPosition = new Vector3(0f, 3f, -4.5f);
            backdrop.transform.localScale = new Vector3(18f, 6f, 0.2f);

            const int barCount = 7;
            var barMaterial = NewLit(assets, Color.black, 0.2f);
            SetLightBar(barMaterial);
            for (var i = 0; i < barCount; i++)
            {
                var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bar.name = $"LightBar{i}";
                bar.transform.SetParent(set, false);
                bar.transform.localPosition = new Vector3((i - (barCount - 1) * 0.5f) * 1.6f, 2.6f, -4.35f);
                bar.transform.localScale = new Vector3(0.06f, 4.2f, 0.06f);
                var r = bar.GetComponent<MeshRenderer>();
                r.sharedMaterial = barMaterial;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.renderingLayerMask = StageLayout.SetLayerMask;
                Object.Destroy(bar.GetComponent<Collider>());
            }
        }

        static GameObject Primitive(PrimitiveType type, string name, Transform parent, StageRuntimeAssets assets,
            Color color, float smoothness)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = NewLit(assets, color, smoothness);
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
            r.renderingLayerMask = StageLayout.SetLayerMask;
            return go;
        }

        // 세트 재질의 틀(URP Lit). 에디터에서 기본 도형에 붙는 URP 기본 재질을 복제해 Resources에 둔 것이다(#30).
        // 플레이어에서는 기본 도형에 URP 재질이 붙지 않아(빌트인 기본 재질) 화면이 마젠타가 되므로 틀을 Resources에서 읽는다.
        // 틀이 없으면(에디터에서 아직 쓰지 않았을 때) 예전처럼 기본 도형의 재질을 복제한다. Shader.Find에 기대지 않는다.
        public const string LitTemplateResource = "ShaderKeep/StageLit";

        static Material NewLit(StageRuntimeAssets assets, Color color, float smoothness)
        {
            var template = Resources.Load<Material>(LitTemplateResource);
            Material material;
            if (template != null) material = new Material(template);
            else
            {
                var probe = GameObject.CreatePrimitive(PrimitiveType.Quad);
                material = new Material(probe.GetComponent<MeshRenderer>().sharedMaterial);
                Object.DestroyImmediate(probe);
            }
            SetLit(material, color, smoothness);
            assets.Owned.Add(material);
            return material;
        }

        /// <summary>Set values and keywords of a stage set material (URP Lit).</summary>
        public static void SetLit(Material material, Color color, float smoothness)
        {
            material.name = "StageLit";
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_Metallic", 0f);
            // 환경 반사를 끈다(#133). 하늘 상자가 없어도 기본 반사가 매끈한 바닥과 단에 비스듬히 비쳐, 조명과 상관없이
            // 세트 전체가 고르게 푸른 회색으로 보였다(PR #129 검증 메모의 "고르게 회색"의 대부분). 이제 세트의 밝기는 세트 조명이 정한다.
            material.SetFloat("_EnvironmentReflections", 0f);
            material.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        }

        /// <summary>Turns a stage set material into a light bar material (emission, no GI).</summary>
        public static void SetLightBar(Material material)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", StageLayout.LightBarColor * StageLayout.LightBarIntensity);
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        }

        // 조명마다 비추는 렌더링 레이어를 정한다(#133). 캐릭터 조명은 Character, 세트 조명은 Set 레이어만 비춘다.
        // 세트 조명의 그림자는 아바타만 드리우게 그림자 레이어를 Character로 따로 둔다.
        static void BuildLights(StageRig rig)
        {
            var lights = new GameObject("Lights").transform;
            lights.SetParent(rig.Root.transform, false);
            foreach (var spec in StageLayout.Lights.Concat(StageLayout.SetLights))
            {
                var go = new GameObject(spec.Name);
                go.transform.SetParent(lights, false);
                go.transform.localPosition = spec.Position;
                go.transform.localRotation = Quaternion.LookRotation(spec.Target - spec.Position);
                var light = go.AddComponent<Light>();
                light.type = spec.Type;
                light.color = spec.Color;
                light.intensity = spec.Intensity;
                light.range = spec.Range;
                light.spotAngle = spec.SpotAngle;
                light.innerSpotAngle = spec.SpotAngle * 0.6f;
                light.shadows = spec.Shadows;
                light.shadowStrength = 1f;
                light.renderMode = LightRenderMode.ForcePixel;
                if (spec.Type == LightType.Directional) RenderSettings.sun = light; // URP의 주광(메인 라이트)
                var data = go.AddComponent<UniversalAdditionalLightData>();
                data.renderingLayers = StageLayout.LayerMask(spec.Group);
                if (spec.Shadows != LightShadows.None && spec.Group != StageLightGroup.Character)
                {
                    data.customShadowLayers = true;
                    data.shadowRenderingLayers = StageLayout.CharacterLayerMask;
                }
                if (spec.Shadows != LightShadows.None && spec.Type != LightType.Directional)
                {
                    data.additionalLightsShadowResolutionTier = UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierHigh;
                    light.shadowBias = 0.02f;
                    light.shadowNormalBias = 0.3f;
                }
                rig.Lights.Add(light);
            }
        }

        // URP 포스트 프로세싱(#126, 툰 캐릭터 기준): 톤매핑 없음, 빛 막대에 가장 세게 걸리는 블룸, 약한 비네트.
        // M5 다듬기(#254)에 블룸 세기 0.8 → 1.0, 비네트 0.2 → 0.32(부드러움 0.45 → 0.5)로 올렸다. 블룸 임계는 그대로다. URP 블룸은 임계의 절반부터 조금씩 걸려 아바타의 밝은 곳에도 약하게 닿는다(ARCHITECTURE "무대").
        // 툰 재질(Unity Toon Shader, 원래 MToon)은 세기 1의 흰 주광 아래에서 텍스처 색이 그대로 화면 색이 되도록 그린 재질이다. 톤매핑(ACES)과
        // 대비·채도·색온도 보정은 그 색과 명암 단계를 바꾸므로 끈다. 아바타의 가장 밝은 픽셀(얼굴, 흰 옷)은
        // 선형 1.4~1.7(StageTests 측정, StageLayout.BloomThreshold 주석)이고, 블룸 임계는 그보다 높게, 빛 막대(LightBarIntensity)보다 낮게 둔다.
        static Volume BuildVolume(Transform root, StageRuntimeAssets assets)
        {
            var go = new GameObject("PostProcess");
            go.transform.SetParent(root, false);
            var volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "StageProfile";
            assets.Owned.Add(profile);

            // 기본 볼륨 프로필이 다른 톤매핑을 걸어도 이 무대에서는 끈다.
            var tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.None);

            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.Override(StageLayout.BloomThreshold);
            bloom.intensity.Override(1.0f);
            bloom.scatter.Override(0.7f);

            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.32f);
            vignette.smoothness.Override(0.5f);

            volume.sharedProfile = profile;
            return volume;
        }

        static StageCameraDirector BuildCameras(Transform root)
        {
            var cameras = new GameObject("Cameras").transform;
            cameras.SetParent(root, false);

            var outputGo = new GameObject("StageCamera");
            outputGo.transform.SetParent(cameras, false);
            var camera = outputGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = StageLayout.BackgroundColor;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 60f;
            camera.allowHDR = true;
            var cameraData = outputGo.AddComponent<UniversalAdditionalCameraData>();
            cameraData.renderPostProcessing = true;
            cameraData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            cameraData.renderShadows = true;
            var brain = outputGo.AddComponent<CinemachineBrain>();
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);
            // 카메라는 아바타별 보정 다음에 StageLateUpdate가 갱신한다. 브레인 스스로는 UniVRM(11000)보다 먼저 돈다.
            brain.UpdateMethod = CinemachineBrain.UpdateMethods.ManualUpdate;

            var director = cameras.gameObject.AddComponent<StageCameraDirector>();
            director.Initialize(camera, brain);
            foreach (var spec in StageLayout.Shots)
            {
                var go = new GameObject($"Shot_{spec.Shot}");
                go.transform.SetParent(cameras, false);
                go.transform.localPosition = spec.Position;
                go.transform.localRotation = Quaternion.LookRotation(spec.LookAt - spec.Position);
                var vcam = go.AddComponent<CinemachineCamera>();
                var lens = LensSettings.Default;
                lens.FieldOfView = spec.FieldOfView;
                lens.NearClipPlane = camera.nearClipPlane;
                lens.FarClipPlane = camera.farClipPlane;
                vcam.Lens = lens;
                director.Register(spec.Shot, vcam);
            }
            director.Cut(StageLayout.FirstShot);
            return director;
        }

        // 아바타 렌더러를 Character 렌더링 레이어에 두고, 아바타 재질을 세어 보고, 외곽선이 없는 툰 재질(반투명 제외)에만 기준선 외곽선을 건다.
        // 끝으로 양면 툰 재질의 뒷면을 림 없는 서브메시로 나눈다(ToonBackFaces). 나눈 뒷면 재질은 세지 않는다.
        // 재질은 StageAvatarLoader가 불러오면서 Unity Toon Shader로 바꿔 두었다. 런타임 재질 인스턴스만 바꾸고
        // 아바타 파일은 건드리지 않는다.
        public static void ApplyAvatarLook(StageAvatar avatar)
        {
            var seen = new HashSet<Material>();
            foreach (var renderer in avatar.Instance.GetComponentsInChildren<Renderer>(true))
            {
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.renderingLayerMask = StageLayout.CharacterLayerMask; // 캐릭터 조명만 받는다(#133)
                renderer.receiveShadows = true;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null || !seen.Add(material)) continue;
                    if (!ToonMaterialConverter.IsToon(material))
                    {
                        avatar.OtherMaterials++;
                        continue;
                    }
                    avatar.ToonMaterials++;
                    var transparent = material.GetFloat("_TransparentEnabled") > 0.5f;
                    if (!transparent && !ToonMaterialConverter.HasOutline(material))
                        ToonMaterialConverter.SetOutline(material, StageLayout.OutlineWidth * 1000f, StageLayout.OutlineColor, 1f);
                    if (ToonMaterialConverter.HasOutline(material)) avatar.OutlinedMaterials++;
                }
            }

            var owned = avatar.Instance.gameObject.AddComponent<StageRuntimeAssets>().Owned; // 뒷면 재질은 아바타와 함께 정리한다
            var backCopies = new Dictionary<Material, Material>();
            foreach (var renderer in avatar.Instance.GetComponentsInChildren<Renderer>(true))
                avatar.BackFaceSubmeshes += ToonBackFaces.Split(renderer, backCopies, owned);
        }

        // UTS 외곽선은 URP Depth Priming이 켜져 있으면 보이지 않는다(UTS Known issues). 렌더러마다 꺼져 있는지 본다.
        public static bool DepthPrimingIsOff()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)) return false;
            foreach (var data in urp.rendererDataList)
                if (data is UniversalRendererData universal && universal.depthPrimingMode != DepthPrimingMode.Disabled)
                    return false;
            return true;
        }
    }
}
