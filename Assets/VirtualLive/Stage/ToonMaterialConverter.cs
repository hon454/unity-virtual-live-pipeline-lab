using UnityEngine;
using UnityEngine.Rendering;
using VRM10.MToon10;

namespace VirtualLive.Stage
{
    // MToon10 재질을 같은 인스턴스 그대로 Unity Toon Shader(UTS3, "Toon/Toon") 재질로 바꾼다(#131).
    // 값은 MToon10Context(UniVRM 공개 API)로 읽고 근사로 옮긴다. 두 셰이더에 변환기가 없어 식을 여기서 정한다.
    // - 기본색, 그림자색, 텍스처, 노멀 맵, 발광, 컬링, 알파 모드(불투명, 컷아웃, 반투명)와 렌더 큐는 그대로 옮긴다.
    // - 그림자 경계: MToon의 밝은 몫 linearstep(-1 + toony, 1 - toony, N·L + shift)를 UTS의 half Lambert
    //   h = 0.5 N·L + 0.5에 대한 Step·Feather로 바꾼다. 주광에서는 두 식이 같은 값을 낸다(EditMode 테스트).
    // - 외곽선: MToon 월드 단위(미터)를 UTS 법선 방향 외곽선(_Outline_Width, 1/1000 단위)으로. 화면 단위는 근사.
    // - 림: 불투명·컷아웃 재질은 무대 림 조명 두 색을 UTS 림 둘(주광 쪽, 반대쪽)로 그린다(#134, 아래 StageRim).
    //   반투명 재질(눈)은 MToon fresnel 지수를 UTS RimLight_Power로 옮긴다(지수 8 → 0, 1 → 1). lift와 림 텍스처는 옮기지 않는다.
    // - MToon에 없는 값은 무대 기준값(아래 상수)을 쓴다.
    // 셰이더를 찾지 못하면 재질을 MToon10 그대로 두고 false를 돌려준다.
    public static class ToonMaterialConverter
    {
        public const string ToonShaderName = "Toon/Toon";
        public const string MToon10ShaderName = "VRM10/Universal Render Pipeline/MToon10";
        // UTS 외곽선 패스의 LightMode. 재질마다 SetShaderPassEnabled로 켜고 끈다.
        public const string OutlinePass = "SRPDefaultUnlit";

        // UTS가 0으로 나누지 않게 둔 Feather 최솟값(셰이더 속성 범위의 아래 끝).
        public const float MinFeather = 0.0001f;
        // 둘째 그림자 단계: MToon은 그림자색이 하나다. 원작에 없는 셋째 명암을 만들지 않도록 둘째 그림자색을
        // 첫째와 같게 두고, 경계를 half Lambert 0(빛 반대편 끝)에 둔다.
        public const float SecondShadeStep = 0f;
        // 빛 상한(_Is_Filter_LightColor): 주광 색을 1로 자른다. 얼굴과 흰 옷이 하얗게 날아가지 않게 하는 이유라 켠다.
        public const bool LimitLightIntensity = true;
        // 환경광(_GI_Intensity, 0~1)을 끝까지 켠다(#134). UTS는 환경광을 색 텍스처 없이 envColor × 밝기(envColor)로 더해
        // 무대의 어두운 환경광(StageLayout.AmbientColor, 0.11)에서는 확산 몫이 약 0.03에 그친다. 더해지는 것은 대부분
        // 스치는 각도의 환경 반사(EnvironmentSmoothness)라 그림자 쪽 윤곽이 조금 들리고, 명암 단계(Step·Feather)는 그대로다.
        public const float AmbientIntensity = 1f;
        // UTS 환경광 안의 환경 반사 매끈함(_Smoothness). UTS 기본값을 그대로 적어 둔다. 0이면 환경광이 거의 0이 된다.
        public const float EnvironmentSmoothness = 0.5f;
        // 무대 림(#134). 무대의 림 스폿은 UTS에서 명암 단계로만 더해져 윤곽이 서지 않고(빛 상한을 꺼도 화소가 같다),
        // 그래서 림 조명 두 색에 이 몫을 곱해 셰이더 림으로 그린다. 주광 쪽 윤곽은 RimKeySideColor(RimLightLeft),
        // 반대쪽은 RimShadowSideColor(RimLightRight). 주광 색을 곱하지 않고, 경계를 흐리지 않는다(툰 림).
        // 아바타 HDR이 블룸 임계(선형 1.781) 밑에 남는 만큼이다. 무대 뒤 안무 첫머리 자세에서도 가장 밝은 화소가
        // 1.67이다(StageTests, #137. 기본 자세 p99.9는 1.31~1.34).
        public const float StageRimShare = 0.6f;
        public const float StageRimPower = 0.55f;
        public const float StageRimInsideMask = 0.5f;
        public static Color StageRimKeySide => Share(StageLayout.RimKeySideColor);
        public static Color StageRimShadowSide => Share(StageLayout.RimShadowSideColor);

        static Color Share(Color light) =>
            new Color(light.r * StageRimShare, light.g * StageRimShare, light.b * StageRimShare, 1f);
        // MToon 화면 단위 외곽선을 월드 단위로 옮길 때 쓰는 화면 세로 높이(미터). 무대 구도에서 아바타 한 명 반쯤이다.
        public const float ScreenOutlineReferenceHeight = 2f;

        static Shader _toonShader;
        static bool _warned;

        public static Shader ToonShader => _toonShader != null ? _toonShader : _toonShader = Shader.Find(ToonShaderName);

        public readonly struct ShadeEdge
        {
            public readonly float Step;
            public readonly float Feather;

            public ShadeEdge(float step, float feather)
            {
                Step = step;
                Feather = feather;
            }
        }

        /// <summary>
        /// MToon shadingToony/shadingShift to UTS BaseColor_Step/BaseShade_Feather. MToon lit share is
        /// linearstep(-1 + t, 1 - t, n + s); UTS shadow mask is saturate((step - h) / feather) with
        /// h = 0.5 n + 0.5. Lit when h ≥ 1 - (t + s) / 2, shade when h ≤ (t - s) / 2. Step is not
        /// clamped: UTS uses it as is for the main light (additional lights saturate it).
        /// </summary>
        public static ShadeEdge ShadeEdgeFromMToon(float shadingToony, float shadingShift)
        {
            var t = Mathf.Clamp01(shadingToony);
            return new ShadeEdge(1f - (t + shadingShift) * 0.5f, Mathf.Max(MinFeather, 1f - t));
        }

        /// <summary>MToon lit share (1 lit, 0 shade) for N·L, as the MToon10 shader computes it.</summary>
        public static float MToonLitShare(float nDotL, float shadingToony, float shadingShift)
        {
            var a = -1f + shadingToony;
            var b = 1f - shadingToony;
            var x = nDotL + shadingShift;
            if (b - a <= 1e-6f) return x >= a ? 1f : 0f;
            return Mathf.Clamp01((x - a) / (b - a));
        }

        /// <summary>UTS lit share (1 - shadow mask) for N·L, as the UTS main light computes it.</summary>
        public static float UtsLitShare(float nDotL, ShadeEdge edge)
        {
            var h = 0.5f * nDotL + 0.5f;
            return 1f - Mathf.Clamp01((edge.Step - h) / edge.Feather);
        }

        /// <summary>
        /// MToon rim fresnel exponent to UTS RimLight_Power, where UTS raises the rim area to
        /// exp2(lerp(3, 0, power)): exponent 8 is power 0, exponent 1 is power 1.
        /// </summary>
        public static float RimPowerFromFresnel(float fresnelPower) =>
            Mathf.Clamp01(1f - Mathf.Log(Mathf.Max(fresnelPower, 1e-4f), 2f) / 3f);

        /// <summary>
        /// MToon outline width to UTS _Outline_Width (object units / 1000, along the normal). World
        /// mode is meters; screen mode is a share of the screen height, taken at
        /// <see cref="ScreenOutlineReferenceHeight"/>. None or zero gives 0.
        /// </summary>
        public static float OutlineWidthFromMToon(MToon10OutlineMode mode, float widthFactor)
        {
            if (widthFactor <= 0f) return 0f;
            switch (mode)
            {
                case MToon10OutlineMode.World: return widthFactor * 1000f;
                case MToon10OutlineMode.Screen: return widthFactor * ScreenOutlineReferenceHeight * 1000f;
                default: return 0f;
            }
        }

        public static bool IsToon(Material material) => material != null && material.shader != null && material.shader.name == ToonShaderName;

        /// <summary>
        /// Rewrites an MToon10 material in place as a UTS material. Returns false (material
        /// unchanged) when it is not MToon10 or the UTS shader is missing.
        /// </summary>
        public static bool Convert(Material material)
        {
            if (material == null || material.shader == null || material.shader.name != MToon10ShaderName) return false;
            var shader = ToonShader;
            if (shader == null)
            {
                if (!_warned)
                    Debug.LogWarning($"[Toon] shader {ToonShaderName} not found (package com.unity.toonshader); avatars keep MToon10.");
                _warned = true;
                return false;
            }

            // 셰이더를 바꾸기 전에 MToon 값을 모두 읽는다.
            var m = new MToon10Context(material);
            var alpha = m.AlphaMode;
            var cutoff = m.AlphaCutoff;
            var zWrite = alpha != MToon10AlphaMode.Transparent || m.TransparentWithZWriteMode == MToon10TransparentWithZWriteMode.On;
            var doubleSided = m.DoubleSidedMode == MToon10DoubleSidedMode.On;
            var queue = material.renderQueue;
            var baseColor = m.BaseColorFactorSrgb;
            var baseTex = m.BaseColorTexture;
            var scale = m.TextureScale;
            var offset = m.TextureOffset;
            var shadeColor = m.ShadeColorFactorSrgb;
            var shadeTex = m.ShadeColorTexture;
            var normalTex = m.NormalTexture;
            var normalScale = m.NormalTextureScale;
            var edge = ShadeEdgeFromMToon(m.ShadingToonyFactor, m.ShadingShiftFactor);
            var emission = m.EmissiveFactorLinear;
            var emissionTex = m.EmissiveTexture;
            var matcapColor = m.MatcapColorFactorSrgb;
            var matcapTex = m.MatcapTexture;
            var rimColor = m.ParametricRimColorFactorSrgb;
            var rimPower = RimPowerFromFresnel(m.ParametricRimFresnelPowerFactor);
            var rimLit = m.RimLightingMixFactor >= 0.5f ? 1f : 0f;
            var outlineWidth = alpha == MToon10AlphaMode.Transparent ? 0f : OutlineWidthFromMToon(m.OutlineWidthMode, m.OutlineWidthFactor);
            var outlineTex = m.OutlineWidthMultiplyTexture;
            var outlineColor = m.OutlineColorFactorSrgb;
            var outlineLit = m.OutlineLightingMixFactor >= 0.5f ? 1f : 0f;

            material.shaderKeywords = new string[0];
            material.shader = shader;
            material.SetFloat("_AutoRenderQueue", 0f);
            material.SetFloat("_utsTechnique", 0f); // ThreeColorToon(Step·Feather)
            material.SetFloat("_StencilMode", 0f);

            // 기본색과 텍스처
            material.SetColor("_BaseColor", baseColor);
            material.SetColor("_Color", baseColor);
            material.SetTexture("_MainTex", baseTex);
            material.SetTexture("_BaseMap", baseTex);
            material.SetTextureScale("_MainTex", scale);
            material.SetTextureOffset("_MainTex", offset);
            material.SetFloat("_Is_LightColor_Base", 1f);

            // 그림자색 두 단계(둘째는 첫째와 같다)
            material.SetColor("_1st_ShadeColor", shadeColor);
            material.SetTexture("_1st_ShadeMap", shadeTex != null ? shadeTex : Texture2D.whiteTexture);
            material.SetFloat("_Use_BaseAs1st", 0f);
            material.SetColor("_2nd_ShadeColor", shadeColor);
            material.SetFloat("_Use_1stAs2nd", 1f);
            material.SetFloat("_Is_LightColor_1st_Shade", 1f);
            material.SetFloat("_Is_LightColor_2nd_Shade", 1f);
            SetEdge(material, edge);
            material.SetFloat("_Set_SystemShadowsToBase", 1f); // MToon도 주광 그림자를 밝은 몫에 곱한다
            material.SetFloat("_Is_Filter_LightColor", LimitLightIntensity ? 1f : 0f);
            material.SetFloat("_GI_Intensity", AmbientIntensity);
            material.SetFloat("_Smoothness", EnvironmentSmoothness);

            // 노멀 맵
            material.SetTexture("_NormalMap", normalTex);
            material.SetFloat("_BumpScale", normalScale);
            material.SetFloat("_Is_NormalMapToBase", normalTex != null ? 1f : 0f);

            // 하이라이트는 MToon에 없다
            material.SetColor("_HighColor", Color.black);

            // 림과 matcap
            if (alpha == MToon10AlphaMode.Transparent) SetAuthorRim(material, rimColor, rimPower, rimLit);
            else SetStageRim(material, rimColor);
            var matcapOn = matcapTex != null && matcapColor.maxColorComponent > 0f;
            material.SetFloat("_MatCap", matcapOn ? 1f : 0f);
            material.SetTexture("_MatCap_Sampler", matcapTex);
            material.SetColor("_MatCapColor", matcapColor);
            material.SetFloat("_Is_BlendAddToMatCap", 1f);
            material.SetFloat("_Is_LightColor_MatCap", rimLit);

            // 발광
            material.SetFloat("_EMISSIVE", 0f);
            material.EnableKeyword("_EMISSIVE_SIMPLE");
            material.SetTexture("_Emissive_Tex", emissionTex != null ? emissionTex : Texture2D.whiteTexture);
            material.SetColor("_Emissive_Color", emission);

            // 알파 모드와 렌더 상태
            material.SetFloat("_CullMode", doubleSided ? (float)CullMode.Off : (float)CullMode.Back);
            SetAlpha(material, alpha, cutoff, zWrite);
            material.renderQueue = queue;

            // 외곽선(법선 방향, 앞면을 지우고 뒷면을 그린다)
            SetOutline(material, outlineWidth, outlineColor, outlineLit);
            material.SetTexture("_Outline_Sampler", outlineTex != null ? outlineTex : Texture2D.whiteTexture);
            return true;
        }

        // MToon 림을 그대로: 방향 마스크 없이 fresnel 하나.
        static void SetAuthorRim(Material material, Color rimColor, float rimPower, float rimLit)
        {
            material.SetFloat("_RimLight", rimColor.maxColorComponent > 0f ? 1f : 0f);
            material.SetColor("_RimLightColor", rimColor);
            material.SetFloat("_RimLight_Power", rimPower);
            material.SetFloat("_RimLight_InsideMask", MinFeather);
            material.SetFloat("_RimLight_FeatherOff", 0f);
            material.SetFloat("_Is_LightColor_RimLight", rimLit);
            material.SetFloat("_LightDirection_MaskOn", 0f);
            material.SetFloat("_Add_Antipodean_RimLight", 0f);
        }

        /// <summary>
        /// Stage rim: the key-side rim takes <see cref="StageRimKeySide"/> and the far side
        /// <see cref="StageRimShadowSide"/>, split by the key light's half Lambert. The author's MToon rim
        /// color stays as a floor per channel (A·C rims are grey 0.07 or off).
        /// </summary>
        public static void SetStageRim(Material material, Color authorRimColor)
        {
            var key = StageRimKeySide;
            material.SetFloat("_RimLight", 1f);
            material.SetColor("_RimLightColor", new Color(
                Mathf.Max(key.r, authorRimColor.r), Mathf.Max(key.g, authorRimColor.g), Mathf.Max(key.b, authorRimColor.b), 1f));
            material.SetFloat("_RimLight_Power", StageRimPower);
            material.SetFloat("_RimLight_InsideMask", StageRimInsideMask);
            material.SetFloat("_RimLight_FeatherOff", 1f);
            material.SetFloat("_Is_LightColor_RimLight", 0f);
            material.SetFloat("_LightDirection_MaskOn", 1f);
            material.SetFloat("_Tweak_LightDirection_MaskLevel", 0f);
            material.SetFloat("_Add_Antipodean_RimLight", 1f);
            material.SetColor("_Ap_RimLightColor", StageRimShadowSide);
            material.SetFloat("_Ap_RimLight_Power", StageRimPower);
            material.SetFloat("_Ap_RimLight_FeatherOff", 1f);
            material.SetFloat("_Is_LightColor_Ap_RimLight", 0f);
        }

        static void SetEdge(Material material, ShadeEdge edge)
        {
            // UTS 인스펙터가 하는 대로 같은 뜻의 두 이름에 함께 쓴다.
            material.SetFloat("_BaseColor_Step", edge.Step);
            material.SetFloat("_BaseShade_Feather", edge.Feather);
            material.SetFloat("_1st_ShadeColor_Step", edge.Step);
            material.SetFloat("_1st_ShadeColor_Feather", edge.Feather);
            material.SetFloat("_ShadeColor_Step", SecondShadeStep);
            material.SetFloat("_1st2nd_Shades_Feather", MinFeather);
            material.SetFloat("_2nd_ShadeColor_Step", SecondShadeStep);
            material.SetFloat("_2nd_ShadeColor_Feather", MinFeather);
        }

        // UTS의 앞 패스는 늘 SrcAlpha 블렌드다. 컷아웃과 반투명은 TRANSMODE(기본 텍스처 알파로 자르기)로,
        // 컷아웃은 출력 알파를 1로 올리고(_Tweak_transparency 1), 반투명은 자르지 않는다(_Clipping_Level 1).
        static void SetAlpha(Material material, MToon10AlphaMode alpha, float cutoff, bool zWrite)
        {
            var clipping = alpha != MToon10AlphaMode.Opaque;
            material.SetFloat("_TransparentEnabled", alpha == MToon10AlphaMode.Transparent ? 1f : 0f);
            material.SetFloat("_ClippingMode", clipping ? 2f : 0f);
            material.SetFloat("_IsBaseMapAlphaAsClippingMask", 1f);
            material.SetFloat("_Inverse_Clipping", 0f);
            material.SetFloat("_Clipping_Level", alpha == MToon10AlphaMode.Transparent ? 1f : alpha == MToon10AlphaMode.Cutout ? 0.5f - cutoff : 0f);
            material.SetFloat("_Tweak_transparency", alpha == MToon10AlphaMode.Transparent ? 0f : 1f);
            material.SetFloat("_ZWriteMode", zWrite ? 1f : 0f);
            material.SetFloat("_ZOverDrawMode", alpha == MToon10AlphaMode.Transparent ? 1f : 0f);
            material.SetFloat("_SrcBlend", alpha == MToon10AlphaMode.Transparent ? (float)BlendMode.SrcAlpha : (float)BlendMode.One);
            material.SetFloat("_DstBlend", alpha == MToon10AlphaMode.Transparent ? (float)BlendMode.OneMinusSrcAlpha : (float)BlendMode.Zero);
            material.SetFloat("_ZWrite", zWrite ? 1f : 0f);
            SetKeyword(material, "_IS_CLIPPING_OFF", !clipping);
            SetKeyword(material, "_IS_CLIPPING_MODE", false);
            SetKeyword(material, "_IS_CLIPPING_TRANSMODE", clipping);
            SetKeyword(material, "_IS_OUTLINE_CLIPPING_NO", !clipping);
            SetKeyword(material, "_IS_OUTLINE_CLIPPING_YES", clipping);
            material.SetOverrideTag("RenderType",
                alpha == MToon10AlphaMode.Transparent ? "Transparent" : clipping ? "TransparentCutout" : "Opaque");
            material.SetOverrideTag("IgnoreProjection", alpha == MToon10AlphaMode.Transparent ? "True" : "False");
        }

        /// <summary>
        /// Sets the UTS outline (normal direction). Width is in UTS units (meters × 1000); 0 turns the
        /// outline pass off. Lit outlines take the light color like MToon's lighting mix.
        /// </summary>
        public static void SetOutline(Material material, float width, Color color, float lit)
        {
            material.SetFloat("_OUTLINE", 0f);
            material.EnableKeyword("_OUTLINE_NML");
            material.DisableKeyword("_OUTLINE_POS");
            material.SetFloat("_Outline_Width", width);
            material.SetColor("_Outline_Color", color);
            material.SetFloat("_Is_LightColor_Outline", lit);
            material.SetFloat("_Is_BlendBaseColor", 0f);
            material.SetFloat("_Is_OutlineTex", 0f);
            material.SetFloat("_SRPDefaultUnlitColMode", (float)CullMode.Front);
            material.SetFloat("_SPRDefaultUnlitColorMask", 15f);
            material.SetShaderPassEnabled(OutlinePass, width > 0f);
        }

        /// <summary>True when the UTS outline pass is on and has a width.</summary>
        public static bool HasOutline(Material material) =>
            IsToon(material) && material.GetShaderPassEnabled(OutlinePass) && material.GetFloat("_Outline_Width") > 0f;

        static void SetKeyword(Material material, string keyword, bool on)
        {
            if (on) material.EnableKeyword(keyword);
            else material.DisableKeyword(keyword);
        }
    }
}
