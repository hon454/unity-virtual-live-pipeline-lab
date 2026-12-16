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

        StageBootstrap NewBootstrap()
        {
            _host = new GameObject("StageBootstrapTest");
            var bootstrap = _host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            return bootstrap;
        }

        IEnumerator BuildOrIgnore(StageBootstrap bootstrap)
        {
            if (StageLayout.Avatars.Any(a => !File.Exists(Path.Combine(bootstrap.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            for (var i = 0; i < SettleFrames; i++) yield return null;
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
        public IEnumerator Stage_TwoAvatars_StandSideBySide_WithDecidedScale()
        {
            var bootstrap = NewBootstrap();
            yield return BuildOrIgnore(bootstrap);

            var avatars = bootstrap.Rig.Avatars;
            Assert.That(avatars.Select(a => a.Spec.FileName),
                Is.EqualTo(new[] { "VRM1_Constraint_Twist_Sample.vrm", "Seed-san.vrm" }));
            var seed = avatars.Single(a => a.Spec.FileName == "Seed-san.vrm");
            Assert.That(seed.Instance.transform.localScale, Is.EqualTo(Vector3.one * 0.85f));
            var twist = avatars.Single(a => a.Spec.FileName == "VRM1_Constraint_Twist_Sample.vrm");
            Assert.That(twist.Instance.transform.localScale, Is.EqualTo(Vector3.one));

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

            // 3점 조명과 림 라이트, 키 라이트 그림자
            var names = rig.Lights.Select(l => l.name).ToArray();
            Assert.That(names, Does.Contain("KeyLight").And.Contain("FillLight").And.Contain("BackLight"));
            Assert.That(names.Any(n => n.StartsWith("RimLight")), Is.True);
            Assert.That(rig.Lights.Single(l => l.name == "KeyLight").shadows, Is.Not.EqualTo(LightShadows.None));
            var urp = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            Assert.That(urp.supportsAdditionalLightShadows, Is.True, "spot key light needs additional light shadows");

            // URP 포스트 프로세싱
            var profile = rig.PostProcessVolume.sharedProfile;
            Assert.That(profile.TryGet(out Tonemapping tonemapping) && tonemapping.active && tonemapping.mode.value != TonemappingMode.None);
            Assert.That(profile.TryGet(out Bloom bloom) && bloom.active && bloom.intensity.value > 0f);
            Assert.That(profile.TryGet(out ColorAdjustments color) && color.active);
            Assert.That(rig.Director.OutputCamera.GetUniversalAdditionalCameraData().renderPostProcessing, Is.True);

            // MToon 외곽선: 렌더러 패스가 있고, 아바타마다 외곽선 재질이 있다.
            Assert.That(StageBuilder.HasOutlineFeature(), Is.True, "run menu VirtualLive/Stage/Add MToon Outline Feature");
            foreach (var a in rig.Avatars)
            {
                Assert.That(a.OutlinedMaterials, Is.GreaterThan(0), a.Spec.Name);
                Debug.Log($"[StageTest] {a.Spec.Name}: MToon {a.MToonMaterials}, outlined {a.OutlinedMaterials}, other {a.OtherMaterials}");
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

        // 에디터는 셰이더를 비동기로 컴파일하고 그동안 하늘색 대체 셰이더로 그린다. 구도마다 한 번씩 그려 컴파일을 일으키고 끝나기를 기다린다.
        static IEnumerator WaitForShaders(Camera camera)
        {
#if UNITY_EDITOR
            var director = camera.GetComponentInParent<StageCameraDirector>();
            var rt = new RenderTexture(64, 36, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = rt;
            foreach (var spec in StageLayout.Shots)
            {
                director.Cut(spec.Shot);
                yield return null;
                yield return null;
                camera.Render();
            }
            camera.targetTexture = null;
            Object.Destroy(rt);
            var deadline = Time.realtimeSinceStartup + 60f;
            while (UnityEditor.ShaderUtil.anythingCompiling && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(UnityEditor.ShaderUtil.anythingCompiling, Is.False, "shaders still compiling after 60 s");
#endif
            yield return null;
        }

        static (float center, float corner) RenderPng(Camera camera, string path)
        {
            const int width = 1280, height = 720;
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var previousTarget = camera.targetTexture;
            camera.targetTexture = rt;
            camera.Render();
            camera.targetTexture = previousTarget;

            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            File.WriteAllBytes(path, tex.EncodeToPNG());

            float Luma(int x0, int y0, int w, int h)
            {
                var px = tex.GetPixels(x0, y0, w, h);
                return px.Average(c => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b);
            }
            var center = Luma(width / 2 - 160, height / 2 - 120, 320, 240);
            var corner = Luma(0, height - 60, 120, 60);
            Object.Destroy(tex);
            Object.Destroy(rt);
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
                sb.AppendLine($"avatar {a.Spec.Name} mtoon={a.MToonMaterials} outlined={a.OutlinedMaterials} other={a.OtherMaterials}");
            return sb.ToString();
        }
    }
}
