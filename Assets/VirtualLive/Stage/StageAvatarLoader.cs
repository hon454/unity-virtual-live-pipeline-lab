using System.Linq;
using System.Threading.Tasks;
using UniGLTF;
using UniVRM10;

namespace VirtualLive.Stage
{
    // 무대 아바타를 불러오는 한 길(#131). 무대(StageBootstrap)와 아바타 테스트가 함께 쓴다.
    // UniVRM이 MToon10 재질을 만든 직후, 같은 재질을 Unity Toon Shader로 바꾼다(ToonMaterialConverter).
    // 재질을 한 번만 만들고 UniVRM이 그 재질을 소유·정리하며, 표정 런타임이 생기기 전이라 표정의 재질 바인딩도
    // 바뀐 재질을 본다. 아바타 파일은 바꾸지 않는다.
    public static class StageAvatarLoader
    {
        public static Task<Vrm10Instance> LoadAsync(string path) =>
            Vrm10.LoadPathAsync(path, canLoadVrm0X: true, materialGenerator: new ToonMaterialDescriptorGenerator());
    }

    /// <summary>
    /// URP VRM 1.0 material generator whose MToon materials end as Unity Toon Shader materials:
    /// UniVRM's own MToon descriptor runs first (textures, values, validation), then one more action
    /// converts the material in place. Other materials are left to UniVRM.
    /// </summary>
    public sealed class ToonMaterialDescriptorGenerator : IMaterialDescriptorGenerator
    {
        readonly UrpVrm10MaterialDescriptorGenerator _inner = new UrpVrm10MaterialDescriptorGenerator();

        public MaterialDescriptor Get(GltfData data, int i)
        {
            var d = _inner.Get(data, i);
            if (d.Shader == null || d.Shader.name != ToonMaterialConverter.MToon10ShaderName) return d;
            var actions = d.Actions.Append(m => ToonMaterialConverter.Convert(m)).ToList();
            return new MaterialDescriptor(d.Name, d.Shader, d.RenderQueue, d.TextureSlots, d.FloatValues, d.Colors,
                d.Vectors, actions, d.AsyncActions);
        }

        public MaterialDescriptor GetGltfDefault(string materialName = null) => _inner.GetGltfDefault(materialName);
    }
}
