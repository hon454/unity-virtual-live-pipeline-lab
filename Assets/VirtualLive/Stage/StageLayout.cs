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

    public readonly struct StageLightSpec
    {
        public readonly string Name;
        public readonly Vector3 Position;
        public readonly Vector3 Target;
        public readonly Color Color;
        public readonly float Intensity;
        public readonly float Range;
        public readonly float SpotAngle;
        public readonly LightShadows Shadows;

        public StageLightSpec(string name, Vector3 position, Vector3 target, Color color, float intensity,
            float range, float spotAngle, LightShadows shadows)
        {
            Name = name;
            Position = position;
            Target = target;
            Color = color;
            Intensity = intensity;
            Range = range;
            SpotAngle = spotAngle;
            Shadows = shadows;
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

        // #7 결정(2026-12-16 다시 엶): VRoid AvatarSample A(1.558 m)와 C(1.767 m). 키가 21 cm 달라
        // 스케일을 걸지 않는다. 화면 왼쪽(+X)에 키 큰 C를 세운다. 간격 1.7 m는 두 사람의 팔 길이(T자세 폭 평균 약 1.66 m)만큼이다.
        public static readonly StageAvatarSpec[] Avatars =
        {
            new StageAvatarSpec("SampleA", "AvatarSample_A.vrm", 1.00f, -0.85f),
            new StageAvatarSpec("SampleC", "AvatarSample_C.vrm", 1.00f, 0.85f),
        };

        // 3점 조명(키, 필, 백)과 림 라이트. 그림자는 키 라이트만 드리운다.
        public static readonly StageLightSpec[] Lights =
        {
            new StageLightSpec("KeyLight", new Vector3(3.4f, 3.2f, 2.8f), new Vector3(0f, 0.9f, 0f),
                new Color(1.00f, 0.92f, 0.82f), 20f, 14f, 55f, LightShadows.Soft),
            new StageLightSpec("FillLight", new Vector3(-3.2f, 1.8f, 3.4f), new Vector3(0f, 1.0f, 0f),
                new Color(0.70f, 0.80f, 1.00f), 10f, 12f, 70f, LightShadows.None),
            new StageLightSpec("BackLight", new Vector3(0f, 4.2f, -3.0f), new Vector3(0f, 1.2f, 0.3f),
                new Color(1.00f, 0.82f, 0.62f), 30f, 12f, 55f, LightShadows.None),
            new StageLightSpec("RimLightLeft", new Vector3(3.0f, 2.4f, -2.4f), new Vector3(0.85f, 1.2f, 0f),
                new Color(0.45f, 0.75f, 1.00f), 44f, 10f, 32f, LightShadows.None),
            new StageLightSpec("RimLightRight", new Vector3(-3.0f, 2.4f, -2.4f), new Vector3(-0.85f, 1.2f, 0f),
                new Color(1.00f, 0.62f, 0.88f), 24f, 10f, 32f, LightShadows.None),
        };

        // 배경 벽을 비추는 색 조명. 3점 조명과 따로 두고 그림자는 없다.
        public static readonly StageLightSpec BackdropWash = new StageLightSpec("BackdropWash",
            new Vector3(0f, 0.2f, -2.2f), new Vector3(0f, 3.2f, -4.4f),
            new Color(0.35f, 0.22f, 1.00f), 40f, 8f, 110f, LightShadows.None);

        public static readonly StageShotSpec[] Shots =
        {
            new StageShotSpec(StageShot.Wide, new Vector3(0f, 1.45f, 5.6f), new Vector3(0f, 1.05f, 0f), 30f),
            new StageShotSpec(StageShot.TwoShot, new Vector3(0f, 1.4f, 2.8f), new Vector3(0f, 1.2f, 0f), 36f),
            new StageShotSpec(StageShot.LowAngle, new Vector3(0.9f, 0.5f, 3.2f), new Vector3(-0.1f, 1.15f, 0f), 38f),
        };

        public const StageShot FirstShot = StageShot.Wide;

        public static readonly Color AmbientColor = new Color(0.11f, 0.11f, 0.13f);
        public static readonly Color BackgroundColor = new Color(0.015f, 0.015f, 0.025f);
        public static readonly Color FloorColor = new Color(0.07f, 0.07f, 0.08f);
        public static readonly Color PlatformColor = new Color(0.22f, 0.22f, 0.24f);
        public static readonly Color BackdropColor = new Color(0.05f, 0.05f, 0.08f);
        public static readonly Color LightBarColor = new Color(0.10f, 0.30f, 1.0f);
        public const float LightBarIntensity = 1.8f; // HDR 배수. 블룸이 걸리는 밝기다.

        // 원래 외곽선이 없는 MToon 재질에만 거는 기준선 외곽선(월드 단위, 미터).
        public const float OutlineWidth = 0.0015f;
        public static readonly Color OutlineColor = new Color(0.08f, 0.06f, 0.08f);
    }
}
