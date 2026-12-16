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

        [Test]
        public void ResponseFile_ExistsOnlyWithSdk()
        {
            if (FusionLoaded())
                Assert.That(File.ReadAllText(FusionTestsGate.ResponseFile), Does.Contain("-define:" + FusionTestsGate.Define));
            else
                Assert.That(File.Exists(FusionTestsGate.ResponseFile), Is.False,
                    $"SDK is missing but {FusionTestsGate.ResponseFile} remains: delete it");
        }
    }
}
