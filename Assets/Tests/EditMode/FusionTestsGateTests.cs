using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Editor;

namespace VirtualLive.Tests
{
    // Fusion SDK 없이도 데모와 나머지 테스트가 컴파일되는지 지킨다(#57).
    public sealed class FusionTestsGateTests
    {
        const string PlayModeDir = "Assets/Tests/PlayMode";
        const string FusionDir = "Assets/Tests/PlayMode.Fusion";
        const string RoleSessionDir = "Assets/VirtualLive/Network.Fusion";

        [Serializable]
        sealed class AsmdefJson
        {
            public string[] references = Array.Empty<string>();
            public string[] precompiledReferences = Array.Empty<string>();
            public string[] defineConstraints = Array.Empty<string>();
        }

        static AsmdefJson ReadAsmdef(string path) => JsonUtility.FromJson<AsmdefJson>(File.ReadAllText(path));

        static bool FusionLoaded() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Fusion.Unity");

        [Test]
        public void PlayModeAssembly_DoesNotReferenceFusion()
        {
            var asmdef = ReadAsmdef(Path.Combine(PlayModeDir, "Tests.PlayMode.asmdef"));
            Assert.That(asmdef.references.Concat(asmdef.precompiledReferences),
                Has.None.StartsWith("Fusion"), "move Fusion tests to " + FusionDir);
            var users = Directory.GetFiles(PlayModeDir, "*.cs", SearchOption.AllDirectories)
                .Where(f => File.ReadAllLines(f).Any(l => l.TrimStart().StartsWith("using Fusion")));
            Assert.That(users, Is.Empty, "move Fusion tests to " + FusionDir);
        }

        [Test]
        public void FusionAssembly_CompilesOnlyWithGateDefine()
        {
            var asmdef = ReadAsmdef(Path.Combine(FusionDir, "Tests.PlayMode.Fusion.asmdef"));
            Assert.That(asmdef.defineConstraints, Does.Contain(FusionTestsGate.Define));
            Assert.That(Path.GetDirectoryName(FusionTestsGate.ResponseFile), Is.EqualTo(FusionDir));
        }

        // 역할 세션(#186)도 같은 게이트로만 컴파일된다.
        [Test]
        public void RoleSessionAssembly_CompilesOnlyWithGateDefine()
        {
            var asmdef = ReadAsmdef(Path.Combine(RoleSessionDir, "VirtualLive.Network.Fusion.asmdef"));
            Assert.That(asmdef.defineConstraints, Does.Contain(FusionTestsGate.Define));
            Assert.That(Path.GetDirectoryName(FusionTestsGate.RuntimeResponseFile), Is.EqualTo(RoleSessionDir));
            Assert.That(FusionTestsGate.ResponseFiles, Is.EquivalentTo(new[] { FusionTestsGate.ResponseFile, FusionTestsGate.RuntimeResponseFile }));
        }

        // 무대·콘솔·입력과 그 아래 어셈블리는 Fusion도 역할 세션 어셈블리도 모른다. 참조는 역할 세션 → 무대 한 방향이다.
        [TestCase("Input"), TestCase("Cleanup"), TestCase("Retarget"), TestCase("Stage"), TestCase("Output"),
         TestCase("Console"), TestCase("Network")]
        public void StageSideAssemblies_DoNotReferenceFusion(string area)
        {
            var dir = Path.Combine("Assets/VirtualLive", area);
            var asmdef = ReadAsmdef(Path.Combine(dir, $"VirtualLive.{area}.asmdef"));
            var fusion = asmdef.references.Concat(asmdef.precompiledReferences)
                .Where(r => r.StartsWith("Fusion") || r.StartsWith("Photon") || r == "VirtualLive.Network.Fusion");
            Assert.That(fusion, Is.Empty);
            var users = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => File.ReadAllLines(f).Any(l => l.TrimStart().StartsWith("using Fusion") ||
                                                          l.TrimStart().StartsWith("using VirtualLive.Network.Roles")));
            Assert.That(users, Is.Empty);
        }

        [Test]
        public void ResponseFiles_ExistOnlyWithSdk()
        {
            foreach (var file in FusionTestsGate.ResponseFiles)
            {
                if (FusionLoaded())
                    Assert.That(File.ReadAllText(file), Does.Contain("-define:" + FusionTestsGate.Define), file);
                else
                    Assert.That(File.Exists(file), Is.False, $"SDK is missing but {file} remains: delete it");
            }
        }
    }
}
