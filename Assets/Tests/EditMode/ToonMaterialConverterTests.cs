using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VirtualLive.Stage;
using VRM10.MToon10;

namespace VirtualLive.Tests
{
    // MToon10 → Unity Toon Shader 변환 식과 재질 쓰기(#131).
    public sealed class ToonMaterialConverterTests
    {
        static readonly float[] Toonies = { 0f, 0.3f, 0.7f, 0.95f };
        static readonly float[] Shifts = { -1f, -0.5f, 0f, 0.4f };

        [Test]
        public void ShadeEdge_MatchesMToonLitShare_ForMainLight()
        {
            foreach (var toony in Toonies)
            foreach (var shift in Shifts)
            {
                var edge = ToonMaterialConverter.ShadeEdgeFromMToon(toony, shift);
                for (var n = -1f; n <= 1.0001f; n += 0.05f)
                {
                    var mtoon = ToonMaterialConverter.MToonLitShare(n, toony, shift);
                    var uts = ToonMaterialConverter.UtsLitShare(n, edge);
                    Assert.That(uts, Is.EqualTo(mtoon).Within(1e-4f), $"toony {toony} shift {shift} N·L {n}");
                }
            }
        }

        [Test]
        public void ShadeEdge_FullyToony_IsHardEdgeAtShift()
        {
            var edge = ToonMaterialConverter.ShadeEdgeFromMToon(1f, -0.2f);
            Assert.That(edge.Feather, Is.EqualTo(ToonMaterialConverter.MinFeather));
            // MToon: lit when N·L ≥ 0.2, i.e. half Lambert ≥ 0.6.
            Assert.That(edge.Step, Is.EqualTo(0.6f).Within(1e-6f));
            Assert.That(ToonMaterialConverter.UtsLitShare(0.21f, edge), Is.EqualTo(1f));
            Assert.That(ToonMaterialConverter.UtsLitShare(0.19f, edge), Is.EqualTo(0f));
        }

        [Test]
        public void RimPower_MapsFresnelExponent()
        {
            Assert.That(ToonMaterialConverter.RimPowerFromFresnel(8f), Is.EqualTo(0f).Within(1e-5f));
            Assert.That(ToonMaterialConverter.RimPowerFromFresnel(1f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(ToonMaterialConverter.RimPowerFromFresnel(2f), Is.EqualTo(2f / 3f).Within(1e-5f));
            Assert.That(ToonMaterialConverter.RimPowerFromFresnel(16f), Is.EqualTo(0f), "clamped");
            // UTS raises the rim area to exp2(lerp(3, 0, power)); that exponent is the MToon one.
            var p = ToonMaterialConverter.RimPowerFromFresnel(4f);
            Assert.That(Mathf.Pow(2f, Mathf.Lerp(3f, 0f, p)), Is.EqualTo(4f).Within(1e-4f));
        }

        [Test]
        public void OutlineWidth_WorldMetersBecomeUtsUnits()
        {
            Assert.That(ToonMaterialConverter.OutlineWidthFromMToon(MToon10OutlineMode.World, 0.00075f), Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(ToonMaterialConverter.OutlineWidthFromMToon(MToon10OutlineMode.Screen, 0.001f),
                Is.EqualTo(ToonMaterialConverter.ScreenOutlineReferenceHeight).Within(1e-5f));
            Assert.That(ToonMaterialConverter.OutlineWidthFromMToon(MToon10OutlineMode.None, 0.01f), Is.Zero);
            Assert.That(ToonMaterialConverter.OutlineWidthFromMToon(MToon10OutlineMode.World, 0f), Is.Zero);
        }

        static void AssertColor(Color actual, Color expected)
        {
            for (var i = 0; i < 4; i++)
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1e-4f), $"{actual} vs {expected}");
        }

        static Material NewMToon(MToon10AlphaMode alpha)
        {
            var shader = Shader.Find(ToonMaterialConverter.MToon10ShaderName);
            Assert.That(shader, Is.Not.Null);
            var material = new Material(shader) { name = "probe" };
            var m = new MToon10Context(material)
            {
                AlphaMode = alpha,
                AlphaCutoff = 0.4f,
                DoubleSidedMode = MToon10DoubleSidedMode.On,
                BaseColorFactorSrgb = new Color(1f, 0.9f, 0.8f, 1f),
                ShadeColorFactorSrgb = new Color(0.7f, 0.5f, 0.5f, 1f),
                ShadingToonyFactor = 0.9f,
                ShadingShiftFactor = -0.1f,
                ParametricRimColorFactorSrgb = new Color(0.2f, 0.2f, 0.3f),
                ParametricRimFresnelPowerFactor = 2f,
                RimLightingMixFactor = 1f,
                OutlineWidthMode = MToon10OutlineMode.World,
                OutlineWidthFactor = 0.002f,
                OutlineColorFactorSrgb = new Color(0.1f, 0.05f, 0.05f),
                OutlineLightingMixFactor = 1f,
                TextureScale = new Vector2(2f, 1f),
                TextureOffset = new Vector2(0.5f, 0f),
            };
            m.Validate();
            return material;
        }

        [Test]
        public void Convert_CutoutMaterial_BecomesUtsWithSameLook()
        {
            var material = NewMToon(MToon10AlphaMode.Cutout);
            var queue = material.renderQueue;
            try
            {
                Assert.That(ToonMaterialConverter.Convert(material), Is.True);
                Assert.That(material.shader.name, Is.EqualTo(ToonMaterialConverter.ToonShaderName));
                Assert.That(material.shader.isSupported, Is.True);
                Assert.That(material.name, Is.EqualTo("probe"), "expression bindings find materials by name");
                Assert.That(material.renderQueue, Is.EqualTo(queue));
                AssertColor(material.GetColor("_BaseColor"), new Color(1f, 0.9f, 0.8f, 1f));
                AssertColor(material.GetColor("_1st_ShadeColor"), new Color(0.7f, 0.5f, 0.5f, 1f));
                AssertColor(material.GetColor("_2nd_ShadeColor"), material.GetColor("_1st_ShadeColor"));
                Assert.That(material.GetTextureScale("_MainTex"), Is.EqualTo(new Vector2(2f, 1f)));
                Assert.That(material.GetTextureOffset("_MainTex"), Is.EqualTo(new Vector2(0.5f, 0f)));

                var edge = ToonMaterialConverter.ShadeEdgeFromMToon(0.9f, -0.1f);
                Assert.That(material.GetFloat("_BaseColor_Step"), Is.EqualTo(edge.Step).Within(1e-6f));
                Assert.That(material.GetFloat("_BaseShade_Feather"), Is.EqualTo(edge.Feather).Within(1e-6f));
                Assert.That(material.GetFloat("_ShadeColor_Step"), Is.EqualTo(ToonMaterialConverter.SecondShadeStep));
                Assert.That(material.GetFloat("_Is_Filter_LightColor"), Is.EqualTo(1f), "light limit on");

                // 컷아웃: 기본 텍스처 알파 0.4 밑을 자르고, 남은 곳은 불투명하게 쓴다.
                Assert.That(material.IsKeywordEnabled("_IS_CLIPPING_TRANSMODE"), Is.True);
                Assert.That(material.IsKeywordEnabled("_IS_CLIPPING_OFF"), Is.False);
                Assert.That(material.GetFloat("_Clipping_Level"), Is.EqualTo(0.1f).Within(1e-6f));
                Assert.That(material.GetFloat("_Tweak_transparency"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_ZWriteMode"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_CullMode"), Is.EqualTo((float)CullMode.Off));

                Assert.That(material.GetFloat("_RimLight"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_RimLight_Power"), Is.EqualTo(2f / 3f).Within(1e-5f));

                Assert.That(ToonMaterialConverter.HasOutline(material), Is.True);
                Assert.That(material.GetFloat("_Outline_Width"), Is.EqualTo(2f).Within(1e-5f));
                AssertColor(material.GetColor("_Outline_Color"), new Color(0.1f, 0.05f, 0.05f, 1f));
                Assert.That(material.IsKeywordEnabled("_OUTLINE_NML"), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void Convert_TransparentMaterial_BlendsWithoutClippingOrOutline()
        {
            var material = NewMToon(MToon10AlphaMode.Transparent);
            var queue = material.renderQueue;
            try
            {
                Assert.That(ToonMaterialConverter.Convert(material), Is.True);
                Assert.That(material.renderQueue, Is.EqualTo(queue));
                Assert.That(material.renderQueue, Is.GreaterThanOrEqualTo((int)RenderQueue.Transparent));
                Assert.That(material.GetFloat("_TransparentEnabled"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_Clipping_Level"), Is.EqualTo(1f), "alpha + 1 never clips");
                Assert.That(material.GetFloat("_Tweak_transparency"), Is.EqualTo(0f), "output alpha is texture alpha");
                Assert.That(material.GetFloat("_ZWriteMode"), Is.EqualTo(0f));
                Assert.That(material.GetTag("RenderType", false), Is.EqualTo("Transparent"));
                Assert.That(ToonMaterialConverter.HasOutline(material), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void Convert_OpaqueMaterial_HasNoClipping()
        {
            var material = NewMToon(MToon10AlphaMode.Opaque);
            try
            {
                Assert.That(ToonMaterialConverter.Convert(material), Is.True);
                Assert.That(material.IsKeywordEnabled("_IS_CLIPPING_OFF"), Is.True);
                Assert.That(material.IsKeywordEnabled("_IS_OUTLINE_CLIPPING_NO"), Is.True);
                Assert.That(material.GetTag("RenderType", false), Is.EqualTo("Opaque"));
                Assert.That(ToonMaterialConverter.Convert(material), Is.False, "already converted");
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }
    }
}
