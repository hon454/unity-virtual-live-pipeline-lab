using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using VirtualLive.Editor;
using VirtualLive.Stage;

namespace VirtualLive.Tests
{
    // 맥용 빌드 준비(#30): 빌드 장면, 셰이더 변형을 남기는 재질, 아바타 폴더 인자.
    public sealed class PlayerBuildTests
    {
        [Test]
        public void BuildScenes_AreTheStageSceneOnly()
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            Assert.That(scenes, Is.EqualTo(new[] { StageEditorSetup.ScenePath }));
        }

        // 불러올 때 만들어지는 재질의 셰이더와 키워드가 Resources의 재질과 같아야 빌드에 그 변형이 들어간다.
        // 변환기의 키워드를 바꾸면 이 테스트가 깨진다. 메뉴 VirtualLive/Build/Write Shader Keep Materials로 다시 쓴다.
        [Test]
        public void ShaderKeepMaterials_MatchWhatLoadingMakes()
        {
            Assert.That(PlayerBuild.ShaderKeepProblems(), Is.Empty);
        }

        [Test]
        public void AvatarDirectory_ComesFromArgument()
        {
            var args = new[] { "/Applications/VirtualLive.app/Contents/MacOS/VirtualLive", StageLayout.AvatarDirectoryArgument, "/tmp/avatars" };
            Assert.That(StageLayout.ResolveAvatarDirectory(args, "/data"), Is.EqualTo("/tmp/avatars"));
        }

        [Test]
        public void AvatarDirectory_WithoutArgument_IsUnderDataPath()
        {
            var expected = Path.Combine("/data", StageLayout.DefaultAvatarDirectory);
            Assert.That(StageLayout.ResolveAvatarDirectory(new[] { "app" }, "/data"), Is.EqualTo(expected));
            Assert.That(StageLayout.ResolveAvatarDirectory(new[] { "app", StageLayout.AvatarDirectoryArgument }, "/data"), Is.EqualTo(expected));
            Assert.That(StageLayout.ResolveAvatarDirectory(null, "/data"), Is.EqualTo(expected));
        }
    }
}
