using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UniVRM10;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 코드로 만드는 무대(#8). 아바타는 `python3 Tools/fetch_avatars.py`로 받는다. 없으면 무대 테스트는 건너뛴다.
    // 렌더 결과: Logs/stage/<구도>.png (1280x720, 고정 카메라).
    public sealed class StageTests
    {
        const string OutputDir = "Logs/stage";
        const int SettleFrames = 10;

        GameObject _host;

        [TearDown]
        public void TearDown()
        {
            if (_host != null) Object.Destroy(_host);
        }

        StageBootstrap NewBootstrap(IMotionSource source = null)
        {
            _host = new GameObject("StageBootstrapTest");
            var bootstrap = _host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            // 장면에서 입력 고르기가 넣는 기본 입력(bvh)을 넣는다. 39600 대신 비어 있는 포트를 연다
            bootstrap.OpenDefaultMotion = MotionInputSelector.Find(MotionInputSelector.DefaultInput).Open;
            bootstrap.MotionPort = PlayModeTestSupport.FreeUdpPort();
            if (source != null) bootstrap.MotionSource = source;
            return bootstrap;
        }

        // 녹화 고정값의 한 프레임을 틱마다 거듭 넣어 그 자세로 세운다. 클린업 스무딩이 따라잡을 만큼 기다린다.
        const int HoldTicks = 30;

        static IEnumerator HoldFrame(PlayModeTestSupport.SteppedSource source, int frameIndex)
        {
            var frames = PlayModeTestSupport.LoadRecordingFrames(PlayModeTestSupport.RetargetRecordingPath);
            var frame = frames.OrderBy(f => f.Key).ElementAt(frameIndex).Value;
            for (var i = 0; i < HoldTicks; i++)
            {
                source.Push(frame);
                yield return null;
            }
        }

        IEnumerator BuildOrIgnore(StageBootstrap bootstrap)
        {
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            // 첫 프레임 전에는 무대가 아바타를 그리지 않는다(#204). 입력 없이 조명과 구도를 재는 테스트를 위해
            // T자세 프레임 하나를 입혀 아바타를 세운다. 입력을 넣는 테스트는 그 뒤 자기 프레임으로 덮는다.
            if (!bootstrap.Retargeter.HasPose) bootstrap.Retargeter.Apply(TPoseFrame());
            for (var i = 0; i < SettleFrames; i++) yield return null;
        }

        // 모든 뼈가 단위 회전이고 엉덩이가 정규화 리그의 선 높이인 표준 프레임(정규화 리그의 T자세).
        static MotionFrame TPoseFrame()
        {
            var frame = new MotionFrame { SourceId = "stage-test-tpose" };
            for (var i = 0; i < MotionFrame.BoneCount; i++) frame.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
            frame.HipsPosition = new Vector3(0f, NormalizedHumanoidRig.HipsHeight, 0f);
            return frame;
        }

        [UnityTest]
        public IEnumerator Stage_MissingAvatars_LogsFetchCommandAndStopsWithoutException()
        {
            var bootstrap = NewBootstrap();
            var empty = Path.Combine(Application.temporaryCachePath, "stage-test-empty");
            Directory.CreateDirectory(empty);
            bootstrap.AvatarDirectory = empty;

            LogAssert.Expect(LogType.Warning, new Regex(Regex.Escape(StageLayout.FetchCommand)));
            yield return bootstrap.Build();

            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.MissingAvatars));
            Assert.That(bootstrap.Rig, Is.Null);
            Assert.That(Object.FindObjectsByType<Vrm10Instance>(FindObjectsInactive.Include, FindObjectsSortMode.None), Is.Empty);
        }

        [UnityTest]
        public IEnumerator Stage_BuildTwice_ProducesSameStage()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var first = Describe(bootstrap.Rig);

            yield return BuildOrIgnore(bootstrap);
            var second = Describe(bootstrap.Rig);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(Object.FindObjectsByType<StageCameraDirector>(FindObjectsSortMode.None).Length, Is.EqualTo(1), "old stage left behind");
            Debug.Log("[StageTest] layout\n" + second);
        }

        [UnityTest]
        public IEnumerator Stage_TwoAvatars_StandSideBySide_WithoutScale()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);

            var avatars = bootstrap.Rig.Avatars;
            Assert.That(avatars.Select(a => a.Spec.FileName),
                Is.EqualTo(new[] { "AvatarSample_A.vrm", "AvatarSample_C.vrm" }));
            // 키 차이(1.558 m 대 1.767 m)가 체형 차이를 만들므로 스케일을 걸지 않는다.
            foreach (var a in avatars)
                Assert.That(a.Instance.transform.localScale, Is.EqualTo(Vector3.one), a.Spec.Name);

            // 나란히: 같은 깊이, 같은 높이에서 좌우로 떨어져 정면을 본다.
            var a0 = avatars[0].Instance.transform.position;
            var a1 = avatars[1].Instance.transform.position;
            Assert.That(Mathf.Abs(a0.z - a1.z), Is.LessThan(0.01f));
            Assert.That(Mathf.Abs(a0.y - a1.y), Is.LessThan(0.01f));
            Assert.That(Mathf.Abs(a0.x - a1.x), Is.GreaterThan(1.0f));
            foreach (var a in avatars)
                Assert.That(Vector3.Angle(a.Instance.transform.forward, Vector3.forward), Is.LessThan(1f));
        }

        [UnityTest]
        public IEnumerator Stage_Director_CutsBetweenFixedShots()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var director = bootstrap.Director;
            Assert.That(director.Shots.Count, Is.InRange(2, 3));

            var changes = 0;
            director.ShotChanged += _ => changes++;
            foreach (var spec in StageLayout.Shots.Reverse())
            {
                Assert.That(director.Cut(spec.Shot), Is.True);
                yield return null;
                yield return null;
                Assert.That(director.CurrentShot, Is.EqualTo(spec.Shot));
                Assert.That(director.Brain.ActiveVirtualCamera, Is.SameAs(director.Shots[spec.Shot]));
                // 블렌드 없이 컷이므로 출력 카메라가 곧바로 그 구도의 자리에 있다.
                Assert.That(Vector3.Distance(director.OutputCamera.transform.position, spec.Position), Is.LessThan(0.001f));
            }
            Assert.That(changes, Is.EqualTo(StageLayout.Shots.Length));
            Assert.That(director.CutToNext(), Is.Not.EqualTo(StageLayout.Shots.Reverse().Last().Shot));
        }

        [UnityTest]
        public IEnumerator Stage_VisualBaseline_IsPresent()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;

            // 툰 기준 조명(#126): 디렉셔널 주광 하나가 명암과 그림자를 정하고, 필과 림은 그림자를 드리우지 않는다.
            var names = rig.Lights.Select(l => l.name).ToArray();
            Assert.That(names, Does.Contain("KeyLight").And.Contain("FillLight"));
            Assert.That(names.Count(n => n.StartsWith("RimLight")), Is.EqualTo(2));
            var key = rig.Lights.Single(l => l.name == "KeyLight");
            Assert.That(key.type, Is.EqualTo(LightType.Directional));
            Assert.That(key.shadows, Is.Not.EqualTo(LightShadows.None));
            Assert.That(RenderSettings.sun, Is.SameAs(key));
            Assert.That(rig.Lights.Count(l => l.type == LightType.Directional), Is.EqualTo(1));
            var urp = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            Assert.That(urp.supportsMainLightShadows, Is.True, "directional key light needs main light shadows");

            // 조명 레이어(#133): 캐릭터 조명은 아바타 렌더러만, 세트 조명은 세트 렌더러만 비춘다. 그림자는 캐릭터 조명 중
            // 주광만, 세트 조명 중 FloorPool만 드리우고, 둘 다 아바타만 그림자를 드리운다(그림자 레이어 Character).
            Assert.That(urp.useRenderingLayers, Is.True, "URP rendering layers must be on to split character and set lights");
            var floorPool = rig.Lights.Single(l => l.name == "FloorPool");
            Assert.That(rig.Lights.Where(l => l.shadows != LightShadows.None), Is.EquivalentTo(new[] { key, floorPool }));
            foreach (var spec in StageLayout.Lights.Concat(StageLayout.SetLights))
            {
                var light = rig.Lights.Single(l => l.name == spec.Name);
                var data = light.GetComponent<UniversalAdditionalLightData>();
                Assert.That((uint)data.renderingLayers, Is.EqualTo(StageLayout.LayerMask(spec.Group)), $"{spec.Name} lights");
                if (light.shadows != LightShadows.None)
                    Assert.That((uint)light.renderingLayerMask, Is.EqualTo(StageLayout.CharacterLayerMask), $"{spec.Name} shadow casters");
            }
            Assert.That(StageLayout.Lights.All(l => l.Group == StageLightGroup.Character));
            Assert.That(StageLayout.SetLights.All(l => l.Group == StageLightGroup.Set));
            var setRenderers = rig.Root.transform.Find("Set").GetComponentsInChildren<Renderer>(true);
            Assert.That(setRenderers.Length, Is.GreaterThan(3));
            foreach (var r in setRenderers)
                Assert.That(r.renderingLayerMask, Is.EqualTo(StageLayout.SetLayerMask), $"set renderer {r.name}");
            foreach (var r in rig.Avatars.SelectMany(a => a.Instance.GetComponentsInChildren<Renderer>(true)))
                Assert.That(r.renderingLayerMask, Is.EqualTo(StageLayout.CharacterLayerMask), $"avatar renderer {r.name}");

            // URP 포스트 프로세싱: 톤매핑을 끄고, 블룸은 빛 막대(HDR 발광)에 걸린다.
            var profile = rig.PostProcessVolume.sharedProfile;
            Assert.That(profile.TryGet(out Tonemapping tonemapping), Is.True);
            Assert.That(tonemapping.mode.overrideState && tonemapping.mode.value == TonemappingMode.None, Is.True);
            Assert.That(profile.TryGet(out Bloom bloom) && bloom.active && bloom.intensity.value > 0f);
            var lightBar = StageLayout.LightBarColor * StageLayout.LightBarIntensity;
            Assert.That(lightBar.maxColorComponent, Is.GreaterThan(Mathf.GammaToLinearSpace(bloom.threshold.value)));
            Assert.That(rig.Director.OutputCamera.GetUniversalAdditionalCameraData().renderPostProcessing, Is.True);

            // 툰 셰이더(#131): 아바타 재질이 모두 Unity Toon Shader로 바뀌었고, 외곽선 패스가 켜진 재질이 있다.
            // UTS 외곽선은 URP Depth Priming이 꺼져 있어야 보인다.
            Assert.That(StageBuilder.DepthPrimingIsOff(), Is.True, "URP depth priming hides Unity Toon Shader outlines");
            foreach (var a in rig.Avatars)
            {
                Assert.That(a.ToonMaterials, Is.GreaterThan(0), a.Spec.Name);
                Assert.That(a.OtherMaterials, Is.Zero, $"{a.Spec.Name}: materials not converted to {ToonMaterialConverter.ToonShaderName}");
                Assert.That(a.OutlinedMaterials, Is.GreaterThan(0), a.Spec.Name);
                foreach (var m in a.Instance.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials))
                    Assert.That(m.shader.isSupported, Is.True, $"{a.Spec.Name}/{m.name}: {m.shader.name} unsupported");
                // 표정이 MToon 속성 이름으로 재질 값을 바꾸면 UTS 이름으로 다시 이어야 한다. 무대 아바타에는 그런 표정이 없다.
                var materialBinds = a.Instance.Vrm.Expression.Clips
                    .Sum(c => c.Clip.MaterialColorBindings.Length + c.Clip.MaterialUVBindings.Length);
                Assert.That(materialBinds, Is.Zero, $"{a.Spec.Name}: expressions bind MToon material values; map them to UTS names");
                Debug.Log($"[StageTest] {a.Spec.Name}: toon {a.ToonMaterials}, outlined {a.OutlinedMaterials}, other {a.OtherMaterials}, " +
                          $"back-face submeshes {a.BackFaceSubmeshes}");

                // 양면 재질의 뒷면(#31): 림을 켠 양면 재질이 남지 않고, 뒷면 서브메시는 앞면 재질의 림 없는 복사본으로 그린다.
                Assert.That(a.BackFaceSubmeshes, Is.GreaterThan(0), $"{a.Spec.Name}: VRoid samples have double-sided rim materials");
                var backFaces = 0;
                foreach (var r in a.Instance.GetComponentsInChildren<Renderer>(true))
                {
                    var materials = r.sharedMaterials;
                    foreach (var m in materials)
                        Assert.That(ToonBackFaces.NeedsSplit(m), Is.False, $"{a.Spec.Name}/{r.name}/{m.name}: back faces still take the rim");
                    foreach (var m in materials.Where(ToonBackFaces.IsBackFaceMaterial))
                    {
                        backFaces++;
                        Assert.That(m.GetFloat("_RimLight"), Is.Zero, $"{m.name} rim");
                        Assert.That(m.GetFloat("_CullMode"), Is.EqualTo((float)CullMode.Back), $"{m.name} cull");
                        Assert.That(m.GetShaderPassEnabled(ToonMaterialConverter.OutlinePass), Is.False, $"{m.name} outline");
                    }
                }
                Assert.That(backFaces, Is.EqualTo(a.BackFaceSubmeshes), a.Spec.Name);
            }
        }

        // 구도(#31): 팔을 위나 옆으로 뻗어도 TwoShot과 Wide에서 손끝이 화면 안에 남는다. 발은 재기만 한다. 앞으로 걸어
        // 나오면 투샷은 정강이 아래를 자른다(두 클립 전체에서 #31 전 24.8%, 후 15.7%. Wide도 1.9%).
        // 고정값 녹화(짧은 클립, 30프레임마다)의 모든 프레임을 하나씩 HoldFrame으로 세운다(클린업과 발 고정을 거친다). 손끝은 끝마디 뼈를 가운데 마디에서
        // 끝마디로 가는 방향으로 그 길이의 1.2배만큼 늘린 점, 발은 Soles의 점이다. 화면 비율은 송출과 같은 16:9로 둔다.
        const float FrameMargin = 0.02f;
        static readonly StageShot[] FullBodyShots = { StageShot.Wide, StageShot.TwoShot };

        [UnityTest]
        public IEnumerator Stage_FullBodyShots_KeepFingertipsInFrame()
        {
            var source = new PlayModeTestSupport.SteppedSource("stage-test");
            var bootstrap = NewBootstrap(source);
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            var camera = rig.Director.OutputCamera;
            var frameCount = PlayModeTestSupport.LoadRecordingFrames(PlayModeTestSupport.RetargetRecordingPath).Count;
            var worst = FullBodyShots.ToDictionary(s => s, s => (top: float.MinValue, left: float.MaxValue, right: float.MinValue, feet: float.MaxValue));

            for (var index = 0; index < frameCount; index++)
            {
                yield return HoldFrame(source, index);
                foreach (var shot in FullBodyShots)
                {
                    rig.Director.Cut(shot);
                    for (var i = 0; i < 2; i++) yield return null; // 같은 자세로 컷이 LateUpdate에 반영되기를 기다린다
                    camera.aspect = 16f / 9f;
                    var w = worst[shot];
                    foreach (var a in rig.Avatars)
                    {
                        var animator = a.Instance.GetComponent<Animator>();
                        foreach (var tip in Fingertips(animator))
                        {
                            var v = camera.WorldToViewportPoint(tip);
                            w = (Mathf.Max(w.top, v.y), Mathf.Min(w.left, v.x), Mathf.Max(w.right, v.x), w.feet);
                            Assert.That(v.y, Is.LessThan(1f - FrameMargin), $"{shot} frame index {index} {a.Spec.Name}: fingertip above the frame");
                            Assert.That(v.x, Is.InRange(FrameMargin, 1f - FrameMargin), $"{shot} frame index {index} {a.Spec.Name}: fingertip off the side");
                        }
                        var feet = Soles(animator).Min(p => camera.WorldToViewportPoint(p).y);
                        w = (w.top, w.left, w.right, Mathf.Min(w.feet, feet));
                    }
                    worst[shot] = w;
                    camera.ResetAspect();
                }
            }
            foreach (var shot in FullBodyShots)
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[StageTest] {0} over {1} frames: fingertips up to {2:0.000} of the height, x {3:0.000}..{4:0.000}; feet down to {5:0.000}",
                    shot, frameCount, worst[shot].top, worst[shot].left, worst[shot].right, worst[shot].feet));
            rig.Director.Cut(StageLayout.FirstShot);
        }

        static readonly (HumanBodyBones middle, HumanBodyBones distal)[] FingerBones =
        {
            (HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal),
            (HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal),
            (HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal),
            (HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal),
            (HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal),
            (HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal),
            (HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal),
            (HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal),
            (HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal),
            (HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal),
        };

        // 발바닥 점: 발목 뼈에서 8 cm 아래, 발가락 뼈에서 3 cm 아래. 스킨 메시 bounds는 자세를 따라가지 않아 쓰지 않는다.
        static System.Collections.Generic.IEnumerable<Vector3> Soles(Animator animator)
        {
            yield return animator.GetBoneTransform(HumanBodyBones.LeftFoot).position + Vector3.down * 0.08f;
            yield return animator.GetBoneTransform(HumanBodyBones.RightFoot).position + Vector3.down * 0.08f;
            yield return animator.GetBoneTransform(HumanBodyBones.LeftToes).position + Vector3.down * 0.03f;
            yield return animator.GetBoneTransform(HumanBodyBones.RightToes).position + Vector3.down * 0.03f;
        }

        static System.Collections.Generic.IEnumerable<Vector3> Fingertips(Animator animator)
        {
            foreach (var (middle, distal) in FingerBones)
            {
                var m = animator.GetBoneTransform(middle).position;
                var d = animator.GetBoneTransform(distal).position;
                yield return d + (d - m) * 1.2f;
            }
        }

        [UnityTest]
        public IEnumerator Stage_RendersFixedCameraPng()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var director = bootstrap.Director;
            Directory.CreateDirectory(OutputDir);
            yield return WaitForShaders(director.OutputCamera);

            foreach (var spec in StageLayout.Shots)
            {
                director.Cut(spec.Shot);
                for (var i = 0; i < 3; i++) yield return null;
                var path = Path.Combine(OutputDir, $"{spec.Shot}.png");
                var (center, corner) = RenderPng(director.OutputCamera, path);
                Debug.Log($"[StageTest] {path}: center luma {center:0.000}, corner luma {corner:0.000}");
                Assert.That(center, Is.GreaterThan(corner + 0.02f), $"{spec.Shot}: stage looks empty");
            }
            director.Cut(StageLayout.FirstShot);
        }

        // 기록용 렌더(PlayModeTestSupport.ReadCamera)는 실제 화면처럼 블룸까지 그린다(#141).
        // 8비트 텍스처에 바로 그리면 중간 버퍼도 8비트가 되어 1을 넘는 밝기가 블룸 전에 잘리고, 블룸을 꺼도 화면이 같다.
        [UnityTest]
        public IEnumerator Stage_EvidenceRender_KeepsBloom()
        {
            const int width = 960, height = 540;
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            var camera = rig.Director.OutputCamera;
            yield return WaitForShaders(camera);
            rig.Director.Cut(StageShot.Wide);
            for (var i = 0; i < 3; i++) yield return null;

            Assert.That(rig.PostProcessVolume.sharedProfile.TryGet(out Bloom bloom), Is.True);
            var on = PlayModeTestSupport.ReadCamera(camera, width, height);
            bloom.active = false;
            var off = PlayModeTestSupport.ReadCamera(camera, width, height);
            bloom.active = true;

            var a = on.GetPixels32();
            var b = off.GetPixels32();
            Object.Destroy(on);
            Object.Destroy(off);
            var changed = a.Zip(b, (p, q) => Mathf.Max(Mathf.Abs(p.r - q.r), Mathf.Max(Mathf.Abs(p.g - q.g), Mathf.Abs(p.b - q.b))))
                .Count(d => d > 8);
            var share = (float)changed / a.Length;
            Debug.Log($"[StageTest] Wide: bloom changes {share:P1} of evidence pixels by more than 8/255");
            Assert.That(share, Is.GreaterThan(0.05f), "evidence render clips HDR before bloom");
        }

        // 하얗게 날아간 아바타 화소(세 채널 모두 1.0 이상)의 상한(#31). 톤매핑이 없어 화면에서 1.0이 잘리는 경계다.
        // #31 전후에 잰 값은 구도와 자세마다 0.45~0.71%로 눈에 띄지 않는다. 조명이나 림을 바꿔 두 배를 넘으면 실패한다.
        // 한 채널만 넘는 화소(피부와 흰 옷의 빨강, 약 10~15%)는 색이 조금 바뀔 뿐이라 기록만 한다.
        const float MaxClippedWhite = 0.015f;

        // 블룸은 톤매핑 전 HDR 색에서 임계를 넘는 픽셀만 번지게 한다(URP는 임계를 감마 값으로 받아 선형으로 바꾼다).
        // 아바타만 포스트 프로세싱 없이 HDR로 그려, 얼굴과 흰 옷을 포함한 아바타 픽셀이 임계 밑에 있는지 본다.
        [UnityTest]
        public IEnumerator Stage_AvatarBrightness_StaysBelowBloomThreshold()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            yield return WaitForShaders(rig.Director.OutputCamera);

            Assert.That(rig.PostProcessVolume.sharedProfile.TryGet(out Bloom bloom), Is.True);
            var threshold = Mathf.GammaToLinearSpace(bloom.threshold.value);
            foreach (var spec in StageLayout.Shots)
            {
                rig.Director.Cut(spec.Shot);
                for (var i = 0; i < 3; i++) yield return null;
                var stats = AvatarHdr(rig);
                Debug.Log($"[StageTest] {spec.Shot} avatar HDR max channel: {stats}, bloom threshold (linear) {threshold:0.000}");
                Assert.That(stats.P999, Is.LessThan(threshold), $"{spec.Shot}: avatar pixels reach bloom");
                Assert.That(stats.ClippedWhite, Is.LessThan(MaxClippedWhite), $"{spec.Shot}: avatar pixels clip to white");
            }
            rig.Director.Cut(StageLayout.FirstShot);
        }

        // 조명 레이어(#133): 세트 조명을 꺼도 아바타 픽셀이 그대로이고, 캐릭터 조명을 꺼도 세트 픽셀이 그대로다.
        // 세트 조명은 세트를 실제로 밝힌다(꺼진 쪽보다 밝다).
        [UnityTest]
        public IEnumerator Stage_LightLayers_KeepCharacterAndSetLightingApart()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            yield return WaitForShaders(rig.Director.OutputCamera);
            rig.Director.Cut(StageShot.Wide);
            for (var i = 0; i < 3; i++) yield return null;

            var characterLights = rig.Lights.Where(l => StageLayout.Lights.Any(s => s.Name == l.name)).ToArray();
            var setLights = rig.Lights.Except(characterLights).ToArray();
            Assert.That(characterLights.Length, Is.EqualTo(StageLayout.Lights.Length));
            Assert.That(setLights.Length, Is.EqualTo(StageLayout.SetLights.Length));

            var avatarOn = AvatarHdr(rig);
            var setOn = SetHdr(rig);
            foreach (var l in setLights) l.enabled = false;
            var avatarNoSetLights = AvatarHdr(rig);
            var setNoSetLights = SetHdr(rig);
            foreach (var l in setLights) l.enabled = true;
            foreach (var l in characterLights) l.enabled = false;
            var setNoCharacterLights = SetHdr(rig);
            foreach (var l in characterLights) l.enabled = true;

            Debug.Log($"[StageTest] avatar HDR: all lights {avatarOn}; set lights off {avatarNoSetLights}");
            Debug.Log($"[StageTest] set HDR: all lights {setOn}; character lights off {setNoCharacterLights}; set lights off {setNoSetLights}");
            Assert.That(avatarNoSetLights.Mean, Is.EqualTo(avatarOn.Mean).Within(0.002f), "set lights reach the avatars");
            Assert.That(avatarNoSetLights.P999, Is.EqualTo(avatarOn.P999).Within(0.002f), "set lights reach the avatars");
            Assert.That(setNoCharacterLights.Mean, Is.EqualTo(setOn.Mean).Within(0.002f), "character lights reach the set");
            Assert.That(setNoCharacterLights.P99, Is.EqualTo(setOn.P99).Within(0.002f), "character lights reach the set");
            // 꺼진 쪽은 어두운 픽셀이 세는 문턱 밑으로 빠져 평균끼리는 비교할 수 없다. 픽셀 값의 합(빛의 양)을 본다.
            // 빛 막대의 발광(선형 약 3)이 합의 상당 부분이라 문턱은 낮게 둔다.
            Assert.That(setOn.Total, Is.GreaterThan(setNoSetLights.Total * 1.1f), "set lights barely light the set");
        }

        // 안무 첫머리에 아바타는 무대 중심보다 1.9 m 뒤에 선다(짧은 클립 시퀀스 0~280, M2 시연 obs.mp4 첫 몇 초).
        // 그 깊이에서도 주광이 닿아 중심에 섰을 때만큼 밝아야 한다.
        public const float DanceStartDepth = -1.9f;

        [UnityTest]
        public IEnumerator Stage_AvatarsAtDanceStartDepth_AreLitLikeAtCenter()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            yield return WaitForShaders(rig.Director.OutputCamera);
            rig.Director.Cut(StageShot.Wide);
            for (var i = 0; i < 3; i++) yield return null;

            var center = AvatarHdr(rig);
            foreach (var a in rig.Avatars) a.Instance.transform.position += new Vector3(0f, 0f, DanceStartDepth);
            for (var i = 0; i < 3; i++) yield return null;
            var back = AvatarHdr(rig);
            foreach (var a in rig.Avatars) a.Instance.transform.position -= new Vector3(0f, 0f, DanceStartDepth);

            var ratio = back.Mean / center.Mean;
            Debug.Log($"[StageTest] avatar HDR at center: {center}; at z {DanceStartDepth}: {back}; mean ratio {ratio:0.00}");
            Assert.That(ratio, Is.GreaterThan(0.8f), "avatars at the back of the stage fall out of the key light");
        }

        // 안무 첫머리 자세(#137). 아바타가 무대 중심보다 약 1.9 m 뒤, 뒤쪽 림 스폿 가까이 선다. 림 스폿은 거리 감쇠라
        // 이 자리에서 두 배쯤 세다. 위 고정 구도 테스트는 기본 자세의 p99.9를 보지만, 여기서는 실제 안무 프레임
        // (EvidenceCaptureTests의 기록과 같은 프레임)에서 구도마다 가장 밝은 화소까지 블룸 임계 밑인지 본다.
        [UnityTest]
        public IEnumerator Stage_AvatarsAtDanceStart_StayBelowBloomThreshold()
        {
            var source = new PlayModeTestSupport.SteppedSource("stage-test");
            var bootstrap = NewBootstrap(source);
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            yield return WaitForShaders(rig.Director.OutputCamera);
            yield return HoldFrame(source, EvidenceCaptureTests.DanceStartFrameIndex);
            foreach (var a in rig.Avatars)
            {
                var hips = a.Instance.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips).position;
                Assert.That(hips.z, Is.LessThan(DanceStartDepth + 0.5f), $"{a.Spec.Name} is not at the back of the stage ({hips})");
            }

            Assert.That(rig.PostProcessVolume.sharedProfile.TryGet(out Bloom bloom), Is.True);
            var threshold = Mathf.GammaToLinearSpace(bloom.threshold.value);
            foreach (var spec in StageLayout.Shots)
            {
                rig.Director.Cut(spec.Shot);
                for (var i = 0; i < 3; i++) yield return null;
                var stats = AvatarHdr(rig);
                Debug.Log($"[StageTest] dance start {spec.Shot} avatar HDR max channel: {stats}, bloom threshold (linear) {threshold:0.000}");
                Assert.That(stats.Max, Is.LessThan(threshold), $"{spec.Shot}: avatar pixels at the back of the stage reach bloom");
                Assert.That(stats.ClippedWhite, Is.LessThan(MaxClippedWhite), $"{spec.Shot}: avatar pixels at the back of the stage clip to white");
            }
            rig.Director.Cut(StageLayout.FirstShot);
        }

        // 머리 그림자(#137). 세트 조명 FloorPool이 드리우는 아바타 그림자는 단 위에 떨어져야 한다. 단 밖에 떨어지면
        // 와이드와 투샷에서 뒷벽 아래 바닥에 머리 모양의 검은 얼룩이 된다. 조명에서 아바타 머리 위(가장 높은 점)를 지나는
        // 선이 단 윗면과 만나는 점이 단 반지름 안인지, 기본 자세와 Evidence 고정 프레임(조금 뒤에 선다)에서 본다.
        [UnityTest]
        public IEnumerator Stage_FloorPoolHeadShadows_LandOnPlatform()
        {
            var source = new PlayModeTestSupport.SteppedSource("stage-test");
            var bootstrap = NewBootstrap(source);
            yield return BuildOrIgnore(bootstrap);
            var rig = bootstrap.Rig;
            var pool = rig.Lights.Single(l => l.name == "FloorPool").transform.position;
            var platform = rig.Root.transform.Find("Set/Platform").GetComponent<Renderer>().bounds;

            void AssertOnPlatform(string pose)
            {
                foreach (var a in rig.Avatars)
                {
                    var height = a.Instance.GetComponentsInChildren<SkinnedMeshRenderer>(true).Max(r => r.bounds.max.y);
                    var head = a.Instance.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head).position;
                    var top = new Vector3(head.x, height, head.z);
                    var ray = top - pool;
                    var hit = pool + ray * ((platform.max.y - pool.y) / ray.y);
                    var fromCenter = new Vector2(hit.x - platform.center.x, hit.z - platform.center.z).magnitude;
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[StageTest] {0} {1}: head top ({2:0.00}, {3:0.00}, {4:0.00}) shadow ({5:0.00}, {6:0.00}), {7:0.00} m from center, platform radius {8:0.00}",
                        pose, a.Spec.Name, top.x, top.y, top.z, hit.x, hit.z, fromCenter, platform.extents.x));
                    Assert.That(fromCenter, Is.LessThan(platform.extents.x), $"{pose} {a.Spec.Name}: head shadow falls off the platform");
                }
            }

            AssertOnPlatform("rest pose");
            yield return HoldFrame(source, EvidenceCaptureTests.PolishFrameIndex);
            AssertOnPlatform($"frame index {EvidenceCaptureTests.PolishFrameIndex}");
        }

        readonly struct HdrStats
        {
            public readonly int Pixels;
            public readonly float Mean, P99, P999, Max;
            // 톤매핑이 없어 화면에서 1.0을 넘는 값은 잘린다(#31). White는 세 채널이 모두 1.0 이상이라 하얗게 날아간
            // 화소의 몫, AnyChannel은 한 채널이라도 1.0을 넘어 그 채널이 잘린(색이 조금 바뀐) 화소의 몫이다.
            public readonly float ClippedWhite, ClippedAnyChannel;

            public HdrStats(int pixels, float mean, float p99, float p999, float max, float clippedWhite, float clippedAnyChannel)
            {
                Pixels = pixels;
                ClippedWhite = clippedWhite;
                ClippedAnyChannel = clippedAnyChannel;
                Mean = mean;
                P99 = p99;
                P999 = p999;
                Max = max;
            }

            public float Total => Mean * Pixels;

            public override string ToString() => string.Format(CultureInfo.InvariantCulture,
                "pixels {0}, mean {1:0.000}, p99 {2:0.000}, p99.9 {3:0.000}, max {4:0.000}, clipped white {5:0.00%}, any channel {6:0.00%}",
                Pixels, Mean, P99, P999, Max, ClippedWhite, ClippedAnyChannel);
        }

        // 출력 카메라로 아바타만 그린 HDR 픽셀의 최대 채널 값(조명 결과, 포스트 프로세싱 전) 분포.
        static HdrStats AvatarHdr(StageRig rig) => Hdr(rig, avatarsOnly: true);

        // 같은 방법으로 아바타를 빼고(세트만) 그린 분포. 빛 막대의 발광도 들어간다.
        static HdrStats SetHdr(StageRig rig) => Hdr(rig, avatarsOnly: false);

        static HdrStats Hdr(StageRig rig, bool avatarsOnly)
        {
            const int probeLayer = 31, width = 960, height = 540;
            var camera = rig.Director.OutputCamera;
            var data = camera.GetUniversalAdditionalCameraData();
            var layers = rig.Avatars.SelectMany(a => a.Instance.GetComponentsInChildren<Renderer>(true))
                .Select(r => (r.gameObject, r.gameObject.layer)).Distinct().ToArray();
            var (mask, post, background) = (camera.cullingMask, data.renderPostProcessing, camera.backgroundColor);
            foreach (var (go, _) in layers) go.layer = probeLayer;
            camera.cullingMask = avatarsOnly ? 1 << probeLayer : mask & ~(1 << probeLayer);
            data.renderPostProcessing = false;
            camera.backgroundColor = Color.clear;

            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGBHalf);
            camera.targetTexture = rt;
            camera.Render();
            camera.targetTexture = null;
            var active = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(rt);

            foreach (var (go, layer) in layers) go.layer = layer;
            camera.cullingMask = mask;
            data.renderPostProcessing = post;
            camera.backgroundColor = background;

            var pixels = tex.GetPixels().Where(c => Mathf.Max(c.r, Mathf.Max(c.g, c.b)) > 0.002f).ToArray();
            var values = pixels.Select(c => Mathf.Max(c.r, Mathf.Max(c.g, c.b))).OrderBy(v => v).ToArray();
            Object.Destroy(tex);
            Assert.That(values.Length, Is.GreaterThan(1000), avatarsOnly ? "avatars not in view" : "set not in view");
            float At(float q) => values[Mathf.Min(values.Length - 1, (int)(q * values.Length))];
            var white = (float)pixels.Count(c => Mathf.Min(c.r, Mathf.Min(c.g, c.b)) >= 1f) / pixels.Length;
            var anyChannel = (float)values.Count(v => v > 1f) / values.Length;
            return new HdrStats(values.Length, values.Average(), At(0.99f), At(0.999f), values[values.Length - 1], white, anyChannel);
        }

        // 구도마다 한 번씩 그려 셰이더 컴파일을 일으키고, 끝나기를 기다린다.
        static IEnumerator WaitForShaders(Camera camera)
        {
            var director = camera.GetComponentInParent<StageCameraDirector>();
            foreach (var spec in StageLayout.Shots)
            {
                director.Cut(spec.Shot);
                yield return null;
                yield return null;
                PlayModeTestSupport.RenderScratch(camera);
            }
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));
        }

        static (float center, float corner) RenderPng(Camera camera, string path)
        {
            const int width = 1280, height = 720;
            var tex = PlayModeTestSupport.ReadCamera(camera, width, height);
            PlayModeTestSupport.SavePng(tex, path);
            var center = PlayModeTestSupport.Luma(tex, width / 2 - 160, height / 2 - 120, 320, 240);
            var corner = PlayModeTestSupport.Luma(tex, 0, height - 60, 120, 60);
            Object.Destroy(tex);
            return (center, corner);
        }

        // 무대 계층을 위치, 회전, 크기, 조명 값으로 적는다. 아바타는 루트만 적는다(내부는 파일이 정한다).
        static string Describe(StageRig rig)
        {
            var sb = new StringBuilder();
            void Walk(Transform t, int depth)
            {
                var p = t.localPosition; var r = t.localEulerAngles; var s = t.localScale;
                sb.Append(' ', depth * 2).Append(t.name)
                    .Append(string.Format(CultureInfo.InvariantCulture,
                        " p({0:0.000},{1:0.000},{2:0.000}) r({3:0.0},{4:0.0},{5:0.0}) s({6:0.000},{7:0.000},{8:0.000})",
                        p.x, p.y, p.z, r.x, r.y, r.z, s.x, s.y, s.z));
                if (t.TryGetComponent<Light>(out var light))
                    sb.Append(string.Format(CultureInfo.InvariantCulture, " light {0} {1:0.00} {2} {3}",
                        light.type, light.intensity, light.shadows, light.color));
                sb.AppendLine();
                if (t.GetComponent<Vrm10Instance>() != null) return;
                foreach (Transform child in t) Walk(child, depth + 1);
            }
            Walk(rig.Root.transform, 0);
            foreach (var c in rig.PostProcessVolume.sharedProfile.components)
                sb.AppendLine($"volume {c.GetType().Name} active={c.active}");
            foreach (var a in rig.Avatars)
                sb.AppendLine($"avatar {a.Spec.Name} toon={a.ToonMaterials} outlined={a.OutlinedMaterials} other={a.OtherMaterials}");
            return sb.ToString();
        }
    }
}
