using System.Collections;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using UniVRM10;
using UnityEngine;
using UnityEngine.TestTools;

namespace VirtualLive.Tests
{
    // UniVRM이 이 에디터 버전과 URP에서 VRM 파일을 런타임에 불러오는지 확인한다.
    // 샘플은 저장소에 없으므로 먼저 `python3 Tools/fetch_avatars.py`로 받는다. 없으면 건너뛴다.
    public sealed class AvatarPackageSmokeTests
    {
        const int FramesToRun = 30;

        static readonly HumanBodyBones[] RequiredBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightFoot,
        };

        [UnityTest]
        public IEnumerator Vrm10_LoadsSeedSan_AsHumanoidWithUrpMaterials()
        {
            var path = Path.GetFullPath("Assets/Avatars/Downloaded/Seed-san.vrm");
            if (!File.Exists(path))
                Assert.Ignore("Seed-san.vrm not downloaded: run `python3 Tools/fetch_avatars.py`");

            Task<Vrm10Instance> load = Vrm10.LoadPathAsync(path, canLoadVrm0X: true);
            while (!load.IsCompleted) yield return null;
            Assert.That(load.IsFaulted, Is.False, load.Exception?.ToString());

            var vrm = load.Result;
            Assert.That(vrm, Is.Not.Null, "LoadPathAsync returned null");

            var animator = vrm.GetComponent<Animator>();
            Assert.That(animator, Is.Not.Null);
            Assert.That(animator.avatar, Is.Not.Null);
            Assert.That(animator.avatar.isValid && animator.avatar.isHuman, Is.True, "not a valid humanoid avatar");
            foreach (var bone in RequiredBones)
                Assert.That(animator.GetBoneTransform(bone), Is.Not.Null, $"missing bone {bone}");

            var renderers = vrm.GetComponentsInChildren<Renderer>();
            Assert.That(renderers, Is.Not.Empty);
            foreach (var r in renderers)
            foreach (var m in r.sharedMaterials)
            {
                Assert.That(m, Is.Not.Null, $"{r.name} has a null material");
                Assert.That(m.shader.name, Is.Not.EqualTo("Hidden/InternalErrorShader"), $"{r.name}/{m.name} shader failed");
                Assert.That(m.shader.isSupported, Is.True, $"{r.name}/{m.name} shader {m.shader.name} unsupported");
            }

            // 스프링 본과 표정 런타임이 몇 프레임 돌아도 에러를 내지 않는지 본다.
            for (var i = 0; i < FramesToRun; i++) yield return null;

            var head = animator.GetBoneTransform(HumanBodyBones.Head).position.y;
            var foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y;
            Debug.Log($"[AvatarSmoke] Seed-san head-to-foot {head - foot:F3} m, " +
                      $"renderers {renderers.Length}, shader {renderers[0].sharedMaterial.shader.name}");

            Object.Destroy(vrm.gameObject);
        }
    }
}
