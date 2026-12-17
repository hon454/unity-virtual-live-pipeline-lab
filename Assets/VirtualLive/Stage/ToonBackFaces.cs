using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VirtualLive.Stage
{
    // 양면 툰 재질의 뒷면을 림 없이 그린다(#31).
    // Unity Toon Shader 0.16.1의 림 식 abs(1 - N·V)는 뒷면에서 법선을 뒤집지 않아 N·V < 0이 되고, 값이 1을 넘어
    // 면 전체가 무대 림 색(연보라)이 된다. 림 세기나 마스크 값으로는 없앨 수 없고, 재질을 통째로 바꾸면 안 된다:
    // VRoid 아바타는 옷 전체가 양면 재질 하나에 묶여 있어 림을 끄면 옷의 림이 모두 사라지고, 뒷면을 버리면 후드 안과
    // 소매 끝에 구멍이 난다. 그래서 양면 재질을 둘로 나눈다.
    // - 앞면: 원래 재질을 컬링 Back으로. 림과 외곽선은 그대로다.
    // - 뒷면: 같은 삼각형을 거꾸로 감은 서브메시를 메시 끝에 더하고, 림과 외곽선을 끈 재질 복사본을 붙인다.
    // 두 서브메시가 같은 삼각형이라 화소마다 둘 중 하나만 그려진다. 그림자는 둘 다 드리워 전의 양면 그림자와 같다.
    // 불러온 직후 한 번만 한다. 메시는 UniVRM이 아바타마다 만든 런타임 메시이고, 아바타 파일은 건드리지 않는다.
    public static class ToonBackFaces
    {
        public const string BackFaceSuffix = " (BackFaces)";

        /// <summary>
        /// True for an opaque or cutout UTS material drawn on both sides with the rim on: the
        /// materials whose back faces turn into rim color.
        /// </summary>
        public static bool NeedsSplit(Material material) =>
            ToonMaterialConverter.IsToon(material)
            && Mathf.Approximately(material.GetFloat("_CullMode"), (float)CullMode.Off)
            && material.GetFloat("_RimLight") > 0.5f
            && material.GetFloat("_TransparentEnabled") < 0.5f;

        /// <summary>True for a back-face copy made by <see cref="Split"/>.</summary>
        public static bool IsBackFaceMaterial(Material material) =>
            material != null && material.name.EndsWith(BackFaceSuffix);

        /// <summary>
        /// Splits every double-sided rim material of <paramref name="renderer"/> into a front
        /// (the material, now culling back faces) and a back (a reversed-winding copy of its
        /// submesh with a rim-less material copy). New materials go to <paramref name="owned"/>; the
        /// same front material keeps one back copy through <paramref name="backCopies"/>. Returns
        /// the number of submeshes added. Leaves the renderer alone when its mesh is not readable or
        /// its materials do not match its submeshes one to one.
        /// </summary>
        public static int Split(Renderer renderer, Dictionary<Material, Material> backCopies, List<Object> owned)
        {
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            if (mesh == null) return 0;
            var materials = renderer.sharedMaterials;
            var targets = new List<int>();
            for (var i = 0; i < materials.Length; i++)
                if (materials[i] != null && (backCopies.ContainsKey(materials[i]) || NeedsSplit(materials[i])))
                    targets.Add(i);
            if (targets.Count == 0) return 0;
            if (!mesh.isReadable || materials.Length != mesh.subMeshCount)
            {
                Debug.LogWarning($"[Toon] {renderer.name}: back faces of double-sided materials keep the rim " +
                                 $"(mesh readable {mesh.isReadable}, {materials.Length} materials, {mesh.subMeshCount} submeshes)");
                return 0;
            }

            var added = 0;
            var newMaterials = new List<Material>(materials);
            foreach (var index in targets)
            {
                if (mesh.GetTopology(index) != MeshTopology.Triangles) continue;
                var front = materials[index];
                if (!backCopies.TryGetValue(front, out var back))
                {
                    back = new Material(front) { name = front.name + BackFaceSuffix };
                    back.SetFloat("_CullMode", (float)CullMode.Back);
                    back.SetFloat("_RimLight", 0f);
                    back.SetShaderPassEnabled(ToonMaterialConverter.OutlinePass, false); // 외곽선은 앞면 재질이 그린다
                    front.SetFloat("_CullMode", (float)CullMode.Back);
                    backCopies.Add(front, back);
                    owned.Add(back);
                }

                var triangles = mesh.GetTriangles(index, true);
                for (var t = 0; t < triangles.Length; t += 3)
                    (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);
                var sub = mesh.subMeshCount;
                mesh.subMeshCount = sub + 1;
                mesh.SetTriangles(triangles, sub, false, 0);
                newMaterials.Add(back);
                added++;
            }
            renderer.sharedMaterials = newMaterials.ToArray();
            return added;
        }
    }
}
