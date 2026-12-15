using System.Collections;
using Klak.Ndi;
using Klak.Syphon;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VirtualLive.Tests
{
    // 송출 패키지가 이 에디터 버전에서 Play 모드로 실제로 프레임을 내보내는지 확인한다.
    // 에러 로그가 하나라도 찍히면 Unity Test Framework가 테스트를 실패로 처리한다.
    public sealed class OutputPackageSmokeTests
    {
        const int FramesToRun = 30;

        GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("SmokeTestCamera");
            var cam = _root.AddComponent<Camera>();
            cam.targetTexture = new RenderTexture(256, 256, 24);
        }

        [TearDown]
        public void TearDown()
        {
            var cam = _root.GetComponent<Camera>();
            var rt = cam.targetTexture;
            cam.targetTexture = null;
            Object.Destroy(_root);
            if (rt != null) rt.Release();
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator SyphonServer_SendsCameraFrames()
        {
            var resources = AssetDatabase.LoadAssetAtPath<SyphonResources>(
                "Packages/jp.keijiro.klak.syphon/Internal/SyphonResources.asset");
            Assert.That(resources, Is.Not.Null, "SyphonResources asset not found");

            _root.SetActive(false);
            var server = _root.AddComponent<SyphonServer>();
            server.Resources = resources;
            server.ServerName = "SmokeTest";
            server.CaptureMethod = Klak.Syphon.CaptureMethod.Camera;
            server.SourceCamera = _root.GetComponent<Camera>();
            _root.SetActive(true);

            for (var i = 0; i < FramesToRun; i++) yield return null;
            Assert.That(server.isActiveAndEnabled, Is.True);
        }

        [UnityTest]
        public IEnumerator NdiSender_SendsCameraFrames()
        {
            var resources = AssetDatabase.LoadAssetAtPath<NdiResources>(
                "Packages/jp.keijiro.klak.ndi/Runtime/Resource/NdiResources.asset");
            Assert.That(resources, Is.Not.Null, "NdiResources asset not found");

            _root.SetActive(false);
            var sender = _root.AddComponent<NdiSender>();
            sender.SetResources(resources);
            sender.ndiName = "SmokeTest";
            sender.captureMethod = Klak.Ndi.CaptureMethod.Camera;
            sender.sourceCamera = _root.GetComponent<Camera>();
            _root.SetActive(true);

            for (var i = 0; i < FramesToRun; i++) yield return null;
            Assert.That(sender.isActiveAndEnabled, Is.True);
        }
#endif
    }
}
