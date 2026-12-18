using System.IO;
using UnityEngine;

namespace VirtualLive.Stage
{
    // 정해 둔 카메라 구도. ADR-0002의 "카메라 구도 2~3개"다.
    public enum StageShot
    {
        Wide = 0,
        TwoShot = 1,
        LowAngle = 2,
    }

    // 무대에 세우는 아바타 한 명. 파일은 Tools/fetch_avatars.py가 받는다.
    public readonly struct StageAvatarSpec
    {
        public readonly string Name;
        public readonly string FileName;
        public readonly float UniformScale;
        public readonly float X;

        public StageAvatarSpec(string name, string fileName, float uniformScale, float x)
        {
            Name = name;
            FileName = fileName;
            UniformScale = uniformScale;
            X = x;
        }
    }

    // 조명이 비추는 무리(#133). URP 렌더링 레이어로 나눈다.
    public enum StageLightGroup
    {
        Character = 0, // 아바타 렌더러만
        Set = 1,       // 바닥, 단, 배경 벽, 빛 막대만
    }

    public readonly struct StageLightSpec
    {
        public readonly string Name;
        public readonly LightType Type;
        public readonly Vector3 Position;
        public readonly Vector3 Target;
        public readonly Color Color;
        public readonly float Intensity;
        public readonly float Range;
        public readonly float SpotAngle;
        public readonly LightShadows Shadows;
        public readonly StageLightGroup Group;

        // 디렉셔널 조명은 위치에서 목표로 가는 방향만 쓰고 range와 spotAngle은 무시한다.
        public StageLightSpec(string name, LightType type, Vector3 position, Vector3 target, Color color, float intensity,
            float range, float spotAngle, LightShadows shadows, StageLightGroup group)
        {
            Name = name;
            Type = type;
            Position = position;
            Target = target;
            Color = color;
            Intensity = intensity;
            Range = range;
            SpotAngle = spotAngle;
            Shadows = shadows;
            Group = group;
        }
    }

    public readonly struct StageShotSpec
    {
        public readonly StageShot Shot;
        public readonly Vector3 Position;
        public readonly Vector3 LookAt;
        public readonly float FieldOfView;

        public StageShotSpec(StageShot shot, Vector3 position, Vector3 lookAt, float fieldOfView)
        {
            Shot = shot;
            Position = position;
            LookAt = lookAt;
            FieldOfView = fieldOfView;
        }
    }

    // 무대의 모든 고정 값. 빌더는 이 값만 읽으므로 몇 번을 만들어도 같은 무대가 된다.
    // 좌표: 아바타는 원점 근처에서 +Z(관객 쪽)를 본다. 카메라는 +Z 쪽에서 -Z를 본다. 화면 왼쪽이 +X다.
    public static class StageLayout
    {
        public const string RootName = "VirtualLiveStage";
        public const string FetchCommand = "python3 Tools/fetch_avatars.py";
        public const string DefaultAvatarDirectory = "Avatars/Downloaded"; // Application.dataPath 기준
        // 빌드한 앱에는 아바타가 들어 있지 않다(재배포 조건이 분명하지 않은 샘플). 앱을 띄울 때 이 인자로 폴더를 준다.
        public const string AvatarDirectoryArgument = "-avatarDirectory";

        /// <summary>
        /// The avatar folder: the value after <see cref="AvatarDirectoryArgument"/> in the command line,
        /// else <see cref="DefaultAvatarDirectory"/> under <paramref name="dataPath"/>.
        /// </summary>
        public static string ResolveAvatarDirectory(string[] args, string dataPath)
        {
            if (args != null)
                for (var i = 0; i + 1 < args.Length; i++)
                    if (args[i] == AvatarDirectoryArgument && !string.IsNullOrEmpty(args[i + 1]))
                        return args[i + 1];
            return Path.Combine(dataPath, DefaultAvatarDirectory);
        }

        // #7 결정(2026-12-16 다시 엶): VRoid AvatarSample A(1.558 m)와 C(1.767 m). 키가 21 cm 달라
        // 스케일을 걸지 않는다. 화면 왼쪽(+X)에 키 큰 C를 세운다. 간격 1.7 m는 두 사람의 팔 길이(T자세 폭 평균 약 1.66 m)만큼이다.
        public static readonly StageAvatarSpec[] Avatars =
        {
            new StageAvatarSpec("SampleA", "AvatarSample_A.vrm", 1.00f, -0.85f),
            new StageAvatarSpec("SampleC", "AvatarSample_C.vrm", 1.00f, 0.85f),
        };

        // 렌더링 레이어(#133). 이름은 ProjectSettings/TagManager.asset의 m_RenderingLayers에 같은 순서로 있다.
        // 캐릭터 조명은 아바타 렌더러만, 세트 조명은 세트 렌더러만 비춘다. 환경광(AmbientColor)은 레이어를 따르지 않아 둘 다에 닿는다.
        // Unity Toon Shader 0.16.1은 URP의 _LIGHT_LAYERS 키워드로 주광과 추가 조명 모두 레이어를 맞춰 본다.
        public const int CharacterRenderingLayer = 1;
        public const int SetRenderingLayer = 2;
        public static uint CharacterLayerMask => 1u << CharacterRenderingLayer;
        public static uint SetLayerMask => 1u << SetRenderingLayer;
        public static uint LayerMask(StageLightGroup group) =>
            group == StageLightGroup.Character ? CharacterLayerMask : SetLayerMask;

        // 툰 캐릭터 기준 조명(#126). 모두 캐릭터 조명이라 아바타만 비춘다(#133). 캐릭터 주광(KeyLight) 하나가 얼굴과 몸의 명암을 정한다.
        // - KeyLight: 오른쪽 앞 위에서 오는 디렉셔널 조명. 세기 1.0, 흰빛에 가까운 색이라 툰 재질 텍스처가
        //   만든 색 그대로 밝은 면이 된다. 거리 감쇠와 원뿔 가장자리가 없어서 안무가 무대 뒤(중심에서 1.9 m,
        //   짧은 클립 처음 약 9초)나 앞으로 옮겨 가도 같은 밝기다. 캐릭터 조명 중 그림자는 이 조명만 드리운다(툰 셰이더의
        //   그림자 단계). 바닥에 지는 아바타 그림자는 세트 조명 FloorPool이 맡는다.
        // - FillLight: 왼쪽 앞의 약한 스폿. 주광 그림자 쪽에 푸른 기를 조금 얹는 만큼이다. 무대 뒤까지 닿게
        //   멀리 두고 원뿔을 넓혔다.
        // - RimLightLeft·Right: 뒤에서 어깨와 머리 윤곽만 세운다. 정면에는 거의 닿지 않는다. RimLightLeft는 주광과 같은
        //   +x 쪽(화면 왼쪽), RimLightRight는 반대쪽이다. Unity Toon Shader는 추가 조명을 림이 아니라 명암 단계로 그려
        //   윤곽이 거의 서지 않으므로, 두 색을 툰 재질의 림(주광 쪽, 반대쪽)으로도 옮긴다(ToonMaterialConverter, #134).
        //   Unity Toon Shader는 추가 조명을 그림자색에도 더해 뒤에서 오는 이 스폿도 정면을 밝힌다. 거리 감쇠라 안무 첫머리처럼
        //   무대 뒤에 서면 두 배쯤 세지고, 셰이더 림과 겹친 화소가 블룸 임계를 넘었다. 그래서 세기를 #134의 절반(10 → 5, 7 → 3.5)으로
        //   낮췄다(#137). 윤곽은 셰이더 림이 그리므로 화면은 거의 같다. StageTests가 무대 뒤 자세에서도 임계 밑인지 본다.
        // 이전의 BackLight(뒤 위)는 림 두 개와 겹쳐 머리와 어깨를 하얗게 날렸고, 키(스폿)는 무대 중심만
        // 비춰 무대 뒤에 선 아바타가 거의 검게 보였다(M2 시연 obs.mp4 첫 몇 초).
        public static readonly Color RimKeySideColor = new Color(0.45f, 0.75f, 1.00f);
        public static readonly Color RimShadowSideColor = new Color(1.00f, 0.70f, 0.90f);

        public static readonly StageLightSpec[] Lights =
        {
            new StageLightSpec("KeyLight", LightType.Directional, new Vector3(2.0f, 4.0f, 4.5f), new Vector3(0f, 1.0f, 0f),
                new Color(1.00f, 0.97f, 0.93f), 1.0f, 0f, 0f, LightShadows.Soft, StageLightGroup.Character),
            new StageLightSpec("FillLight", LightType.Spot, new Vector3(-3.6f, 2.0f, 5.0f), new Vector3(0f, 1.0f, -0.8f),
                new Color(0.70f, 0.80f, 1.00f), 3f, 16f, 80f, LightShadows.None, StageLightGroup.Character),
            new StageLightSpec("RimLightLeft", LightType.Spot, new Vector3(3.0f, 3.0f, -4.0f), new Vector3(0.85f, 1.3f, -0.8f),
                RimKeySideColor, 5f, 12f, 50f, LightShadows.None, StageLightGroup.Character),
            new StageLightSpec("RimLightRight", LightType.Spot, new Vector3(-3.0f, 3.0f, -4.0f), new Vector3(-0.85f, 1.3f, -0.8f),
                RimShadowSideColor, 3.5f, 12f, 50f, LightShadows.None, StageLightGroup.Character),
        };

        // 세트 조명(#133). 세트 렌더러만 비추고 아바타에는 닿지 않는다.
        // - FloorPool: 주광과 같은 쪽(오른쪽 앞 위)에서 단 가운데를 비추는 스폿. 단 위에 빛 웅덩이를 만들고 가장자리와
        //   바닥은 어둡게 남긴다. 바닥의 아바타 그림자를 드리운다. 비추는 것은 세트지만 그림자는 아바타만 드리우게
        //   그림자 레이어를 Character로 둔다(빌더). 주광과 같은 방위라 그림자가 몸의 명암과 같은 쪽으로 진다.
        //   높이는 주광보다 가파르다(바닥에서 약 65°). #133에는 주광 자리(2, 4, 4.5, 약 35°)에 두었더니 머리 그림자가
        //   단 뒤 끝(z = -2.5)을 넘어 뒷벽 아래 바닥에 검은 얼룩으로 떨어졌다. 지금은 가운데 선 아바타의 머리 그림자가
        //   발에서 약 0.7 m 뒤에서 끝나 단 위에 남는다(#137, StageTests). 목표까지 거리가 전과 같아(약 7 m) 웅덩이 밝기도 같다.
        // - BackdropWash: 단 뒤 바닥에서 배경 벽을 올려 비추는 보라 조명. 그림자는 없다. M5 다듬기(#254)에 세기를 40 → 60으로 올려
        //   아바타 뒤 벽의 보라 번짐을 넓혔다. 세트 조명이라 아바타 밝기(블룸 임계)에는 닿지 않는다.
        public static readonly StageLightSpec[] SetLights =
        {
            new StageLightSpec("FloorPool", LightType.Spot, new Vector3(1.0f, 6.5f, 1.9f), new Vector3(0f, 0f, -0.9f),
                new Color(1.00f, 0.95f, 0.90f), 70f, 14f, 38f, LightShadows.Soft, StageLightGroup.Set),
            new StageLightSpec("BackdropWash", LightType.Spot, new Vector3(0f, 0.2f, -2.2f), new Vector3(0f, 3.2f, -4.4f),
                new Color(0.35f, 0.22f, 1.00f), 60f, 8f, 110f, LightShadows.None, StageLightGroup.Set),
        };

        // TwoShot은 #31에 0.7 m 물러서고(z 3.0 → 3.7) 조금 높여(카메라 y 1.3 → 1.4, 보는 점 1.05 → 1.15) 팔을 위나 옆으로
        // 뻗어도 손끝이 화면 안에 남게 했다. 전에는 두 클립 6652프레임 중 6.0%에서 손끝이 잘렸다(위로 화면 높이의 최대 115%).
        // 지금은 손끝이 화면 높이의 최대 약 95%다. StageTests가 고정값 녹화의 모든 프레임에서 본다. 두 사람이 무대 앞으로 걸어
        // 나오면 발은 전처럼 잘린다(전 24.8%, 후 15.7%). 발까지 늘 담으려면 Wide보다 넓어져 투샷이 아니게 된다.
        // Wide는 M5 다듬기(#254)에 조금 물러서고 높였다(z 5.0 → 5.6, y 1.4 → 1.6, 보는 점을 무대 안쪽 0.3 m로). 전에는 화면 세로가
        // 무대 중심에서 2.68 m로 TwoShot(2.40 m)과 거의 같았다. 지금은 약 2.9 m라 단 앞 가장자리와 빛 막대 아래 끝까지 들어오는
        // 여는 구도가 된다. 화각 29°는 맨 바깥 빛 막대(x ±4.8 m)가 화면 가장자리에 조각으로 걸리지 않게 고른 값이다.
        // LowAngle은 올려다보는 구도라 팔을 위로 뻗으면 손끝이 잘린다(2.7%). 그대로 두었다.
        public static readonly StageShotSpec[] Shots =
        {
            new StageShotSpec(StageShot.Wide, new Vector3(0f, 1.6f, 5.6f), new Vector3(0f, 1.15f, -0.3f), 29f),
            new StageShotSpec(StageShot.TwoShot, new Vector3(0f, 1.4f, 3.7f), new Vector3(0f, 1.15f, 0f), 36f),
            new StageShotSpec(StageShot.LowAngle, new Vector3(0.9f, 0.5f, 3.2f), new Vector3(-0.1f, 1.15f, 0f), 38f),
        };

        public const StageShot FirstShot = StageShot.Wide;

        public static readonly Color AmbientColor = new Color(0.11f, 0.11f, 0.13f);
        public static readonly Color BackgroundColor = new Color(0.015f, 0.015f, 0.025f);
        // 세트 색은 #126 전 값으로 되돌렸다(#133). #126은 디렉셔널 주광이 세트까지 고르게 비춰 색을 어둡게 눌렀는데,
        // 이제 주광이 세트에 닿지 않으므로 세트의 밝기와 대비는 세트 조명이 정한다. 단은 FloorPool 아래에서만 밝다.
        public static readonly Color FloorColor = new Color(0.07f, 0.07f, 0.08f);
        public static readonly Color PlatformColor = new Color(0.22f, 0.22f, 0.24f);
        public static readonly Color BackdropColor = new Color(0.05f, 0.05f, 0.08f);
        public static readonly Color LightBarColor = new Color(0.05f, 0.15f, 1.0f); // 톤매핑이 없어 × 3.0의 파랑만 1을 넘기고 청록으로 보이지 않게(#131)
        public const float LightBarIntensity = 3.0f; // HDR 배수. 블룸이 걸리는 밝기다.

        // 블룸 임계(URP는 감마 값으로 받는다. 1.3은 선형 1.781). 아바타의 가장 밝은 픽셀보다 높고 빛 막대(파랑 채널
        // 선형 3.0)보다 낮다. 아바타 HDR(StageTests, #137 측정)은 기본 자세 구도별 p99.9 1.31~1.34, 최댓값 1.42~1.45이고,
        // 무대 뒤에 서는 안무 첫머리 자세에서 p99.9 1.37~1.44, 최댓값 1.53~1.67이다(실행마다 조금 다르다). StageTests가 둘 다 임계 밑인지 본다.
        public const float BloomThreshold = 1.3f;

        // 원래 외곽선이 없는 툰 재질에만 거는 기준선 외곽선(월드 단위, 미터).
        public const float OutlineWidth = 0.0015f;
        public static readonly Color OutlineColor = new Color(0.08f, 0.06f, 0.08f);
    }
}
