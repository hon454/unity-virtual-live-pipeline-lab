using UniVRM10;
using UnityEngine;
using VirtualLive.Retarget;

namespace VirtualLive.Stage
{
    /// <summary>
    /// Reads an avatar's <see cref="HeadShape"/> from its meshes once, in the T-pose it was loaded in
    /// (ARCHITECTURE.md "리타기팅" 손 위치, #231): the vertices skinned mostly to the head bone (the face
    /// and the hair fixed to the head; hair on its own bones is left out), in the avatar root's space
    /// around the head bone. Allocates (a baked copy of each mesh); call it at load, not per frame.
    /// </summary>
    public static class AvatarHeadMeasure
    {
        public static HeadShape Measure(Vrm10Instance instance)
        {
            var rig = instance != null ? instance.Runtime?.ControlRig : null;
            if (rig == null || !rig.Bones.TryGetValue(HumanBodyBones.Head, out var bone) || bone.ControlTarget == null) return default;
            var head = bone.ControlTarget; // 실제 뼈(메시가 가리키는 쪽)
            var root = instance.transform;
            var center = root.InverseTransformPoint(head.position);
            float width = 0f, below = 0f, above = 0f;
            var found = false;
            var baked = new Mesh();
            foreach (var renderer in instance.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                var mesh = renderer.sharedMesh;
                var bones = renderer.bones;
                if (mesh == null || bones == null) continue;
                var headIndex = System.Array.IndexOf(bones, head);
                if (headIndex < 0) continue;
                var weights = mesh.boneWeights; // 가장 무거운 뼈가 boneIndex0
                if (weights.Length != mesh.vertexCount) continue;
                renderer.BakeMesh(baked, false);
                var vertices = baked.vertices;
                for (var v = 0; v < vertices.Length; v++)
                {
                    if (weights[v].boneIndex0 != headIndex) continue;
                    var p = root.InverseTransformPoint(renderer.transform.TransformPoint(vertices[v])) - center;
                    width = Mathf.Max(width, Mathf.Abs(p.x));
                    below = Mathf.Max(below, -p.y);
                    above = Mathf.Max(above, p.y);
                    found = true;
                }
            }
            Object.Destroy(baked);
            return found ? new HeadShape(width, below, above) : default;
        }
    }
}
