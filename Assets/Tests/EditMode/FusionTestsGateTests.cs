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
                    Assert.That(File.ReadAllText(file), Is.EqualTo(FusionTestsGate.Content), file);
                else
                    Assert.That(File.Exists(file), Is.False, $"SDK is missing but {file} remains: delete it");
            }
        }

        // 옛 게이트(#186 전)는 테스트 폴더에만 옛 심볼을 썼다. 그 파일만 있는 체크아웃에서 테스트 어셈블리만
        // 컴파일되면 역할 세션 참조가 없어 컴파일 오류가 나고 게이트가 돌지 못한다. 두 어셈블리가 옛 심볼로는
        // 컴파일되지 않고, 게이트가 옛 파일을 새로 쓰는지 본다.
        [Test]
        public void OldTestResponseFileAlone_CompilesNeitherAssembly_AndIsRewritten()
        {
            Assert.That(FusionTestsGate.Define, Is.Not.EqualTo(FusionTestsGate.PreviousDefine));
            foreach (var asmdefPath in new[]
                     {
                         Path.Combine(FusionDir, "Tests.PlayMode.Fusion.asmdef"),
                         Path.Combine(RoleSessionDir, "VirtualLive.Network.Fusion.asmdef"),
                     })
            {
                var constraints = ReadAsmdef(asmdefPath).defineConstraints;
                Assert.That(constraints, Does.Contain(FusionTestsGate.Define), asmdefPath);
                Assert.That(constraints, Does.Not.Contain(FusionTestsGate.PreviousDefine), asmdefPath);
            }

            var dir = Path.Combine(Path.GetTempPath(), "vl-gate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var test = Path.Combine(dir, "test.rsp");
                var runtime = Path.Combine(dir, "runtime.rsp");
                File.WriteAllText(test, $"-define:{FusionTestsGate.PreviousDefine}\n");

                Assert.That(FusionTestsGate.WriteResponseFiles(new[] { runtime, test }), Is.True);
                Assert.That(File.ReadAllText(test), Is.EqualTo(FusionTestsGate.Content), "the old file is rewritten");
                Assert.That(File.ReadAllText(runtime), Is.EqualTo(FusionTestsGate.Content), "the missing file is made");
                Assert.That(FusionTestsGate.WriteResponseFiles(new[] { runtime, test }), Is.False,
                    "up to date: no rewrite, no recompilation");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        // RPC(PoseRelay)는 Fusion 위버가 짜 넣는다. 위버는 이 목록의 어셈블리만 처리한다(App ID 없이 잡는다).
        [Test]
        public void FusionWeaver_ProcessesTheRoleSessionAssembly()
        {
            const string config = "Assets/Photon/Fusion/Resources/NetworkProjectConfig.fusion";
            if (!File.Exists(config)) Assert.Ignore($"{config} is not in this checkout");
            var text = File.ReadAllText(config);
            var start = text.IndexOf("\"AssembliesToWeave\"", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "AssembliesToWeave missing");
            var end = text.IndexOf(']', start);
            Assert.That(text.Substring(start, end - start), Does.Contain("\"VirtualLive.Network.Fusion\""));
        }
    }
}
