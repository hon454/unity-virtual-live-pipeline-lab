using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VirtualLive.Stage;

namespace VirtualLive.Tests
{
    // 양면 툰 재질의 뒷면을 림 없는 서브메시로 나눈다(#31).
    public sealed class ToonBackFacesTests
    {
        readonly List<Object> _objects = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        Material Toon(CullMode cull, bool rim, bool transparent = false)
        {
            var shader = ToonMaterialConverter.ToonShader;
            if (shader == null) Assert.Ignore($"{ToonMaterialConverter.ToonShaderName} not installed");
            var m = new Material(shader) { name = "Cloth" };
            m.SetFloat("_CullMode", (float)cull);
            m.SetFloat("_RimLight", rim ? 1f : 0f);
            m.SetFloat("_TransparentEnabled", transparent ? 1f : 0f);
            ToonMaterialConverter.SetOutline(m, 1.5f, Color.black, 1f);
            _objects.Add(m);
            return m;
        }

        // 서브메시 둘(삼각형 하나씩)인 메시와 그 렌더러.
        MeshRenderer Renderer(params Material[] materials)
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one },
                subMeshCount = 2,
            };
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 1, 3, 2 }, 1);
            var go = new GameObject("Avatar");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            _objects.Add(mesh);
            _objects.Add(go);
            return renderer;
        }

        [Test]
        public void NeedsSplit_OnlyDoubleSidedOpaqueWithRim()
        {
            Assert.That(ToonBackFaces.NeedsSplit(Toon(CullMode.Off, rim: true)), Is.True);
            Assert.That(ToonBackFaces.NeedsSplit(Toon(CullMode.Back, rim: true)), Is.False, "front faces only");
            Assert.That(ToonBackFaces.NeedsSplit(Toon(CullMode.Off, rim: false)), Is.False, "no rim to leak");
            Assert.That(ToonBackFaces.NeedsSplit(Toon(CullMode.Off, rim: true, transparent: true)), Is.False, "eyes keep the author rim");
            Assert.That(ToonBackFaces.NeedsSplit(null), Is.False);
        }

        [Test]
        public void Split_AddsReversedSubmeshWithRimlessCopy()
        {
            var cloth = Toon(CullMode.Off, rim: true);
            var skin = Toon(CullMode.Back, rim: true);
            var renderer = Renderer(skin, cloth);
            var owned = new List<Object>();

            var added = ToonBackFaces.Split(renderer, new Dictionary<Material, Material>(), owned);
            _objects.AddRange(owned);

            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(added, Is.EqualTo(1));
            Assert.That(mesh.subMeshCount, Is.EqualTo(3));
            Assert.That(mesh.GetTriangles(2), Is.EqualTo(new[] { 1, 2, 3 }), "same triangle, other winding");
            Assert.That(mesh.GetTriangles(1), Is.EqualTo(new[] { 1, 3, 2 }), "front submesh unchanged");
            var materials = renderer.sharedMaterials;
            Assert.That(materials.Length, Is.EqualTo(3));
            Assert.That(materials[0], Is.SameAs(skin));
            Assert.That(materials[1], Is.SameAs(cloth));
            var back = materials[2];
            Assert.That(owned, Is.EqualTo(new[] { back }));
            Assert.That(ToonBackFaces.IsBackFaceMaterial(back), Is.True);
            Assert.That(cloth.GetFloat("_CullMode"), Is.EqualTo((float)CullMode.Back));
            Assert.That(cloth.GetFloat("_RimLight"), Is.EqualTo(1f), "front keeps the rim");
            Assert.That(ToonMaterialConverter.HasOutline(cloth), Is.True, "front keeps the outline");
            Assert.That(back.GetFloat("_CullMode"), Is.EqualTo((float)CullMode.Back));
            Assert.That(back.GetFloat("_RimLight"), Is.Zero);
            Assert.That(ToonMaterialConverter.HasOutline(back), Is.False, "outline drawn once, by the front");
            Assert.That(back.GetTexture("_MainTex"), Is.SameAs(cloth.GetTexture("_MainTex")));
            Assert.That(skin.GetFloat("_RimLight"), Is.EqualTo(1f));
        }

        [Test]
        public void Split_SharedMaterial_KeepsOneBackCopy_AndSplitsEveryRenderer()
        {
            var cloth = Toon(CullMode.Off, rim: true);
            var first = Renderer(cloth, Toon(CullMode.Back, rim: true));
            var second = Renderer(Toon(CullMode.Back, rim: true), cloth);
            var copies = new Dictionary<Material, Material>();
            var owned = new List<Object>();

            Assert.That(ToonBackFaces.Split(first, copies, owned), Is.EqualTo(1));
            // 첫 렌더러가 cloth를 이미 Back으로 바꿨지만, 둘째 렌더러의 cloth 서브메시도 뒷면을 얻어야 한다.
            Assert.That(ToonBackFaces.Split(second, copies, owned), Is.EqualTo(1));
            _objects.AddRange(owned);

            Assert.That(owned.Count, Is.EqualTo(1));
            Assert.That(first.sharedMaterials.Last(), Is.SameAs(owned[0]));
            Assert.That(second.sharedMaterials.Last(), Is.SameAs(owned[0]));
            Assert.That(second.GetComponent<MeshFilter>().sharedMesh.GetTriangles(2), Is.EqualTo(new[] { 1, 2, 3 }));
        }

        [Test]
        public void Split_NothingToSplit_LeavesRendererAlone()
        {
            var renderer = Renderer(Toon(CullMode.Back, rim: true), Toon(CullMode.Off, rim: false));
            var owned = new List<Object>();
            Assert.That(ToonBackFaces.Split(renderer, new Dictionary<Material, Material>(), owned), Is.Zero);
            Assert.That(renderer.GetComponent<MeshFilter>().sharedMesh.subMeshCount, Is.EqualTo(2));
            Assert.That(renderer.sharedMaterials.Length, Is.EqualTo(2));
            Assert.That(owned, Is.Empty);
        }
    }
}
